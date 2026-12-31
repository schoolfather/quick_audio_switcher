using System;
using System.Runtime.InteropServices;
using System.Threading;
using QuickAudioSwitcher.Core.Interop;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Optional 100% user-mode WASAPI shared-mode low-latency Capture -> Render sidetone monitor.
    /// Zero kernel drivers. Always starts disabled (0% CPU when off) and degrades gracefully if no audio endpoints exist.
    /// </summary>
    public sealed class MicSidetoneService : IDisposable
    {
        private const uint CLSCTX_ALL = 0x17;
        private const int AUDCLNT_SHAREMODE_SHARED = 0;
        private const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;
        private const ushort WAVE_FORMAT_IEEE_FLOAT = 3;
        private const ushort WAVE_FORMAT_EXTENSIBLE = 0xFFFE;
        private static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new("00000003-0000-0010-8000-00AA00389B71");

        private readonly SettingsManager? _settingsManager;
        private readonly object _lock = new();

        private volatile bool _isEnabled;
        private volatile int _volumePercent = 50;
        private volatile int _noiseGatePercent = 15;
        private CancellationTokenSource? _cts;
        private Thread? _workerThread;
        private bool _disposed;
        private volatile Dsp.SoundBarDspEngine? _dspEngine;

        /// <summary>Optional zero-GC Rust DSP engine for 48 kHz RNNoise AI mic noise suppression.</summary>
        public Dsp.SoundBarDspEngine? DspEngine
        {
            get => _dspEngine;
            set => _dspEngine = value;
        }

        public event EventHandler<bool>? EnabledChanged;

        public MicSidetoneService(SettingsManager? settingsManager = null)
        {
            _settingsManager = settingsManager;
            if (_settingsManager != null)
            {
                var lab = _settingsManager.CurrentSettings.SoundLab;
                _volumePercent = Math.Clamp(lab.MicSidetoneVolumePercent, 0, 100);
                _noiseGatePercent = Math.Clamp(lab.MicNoiseGatePercent, 0, 80);
                // Always start false on launch (0% CPU and zero unexpected feedback on boot)
                lab.MicSidetoneEnabled = false;
            }
        }

        public bool IsEnabled => _isEnabled;

        public int VolumePercent
        {
            get => _volumePercent;
            set
            {
                int clamped = Math.Clamp(value, 0, 100);
                _volumePercent = clamped;
                if (_settingsManager != null)
                {
                    _settingsManager.CurrentSettings.SoundLab.MicSidetoneVolumePercent = clamped;
                }
            }
        }

        public int NoiseGatePercent
        {
            get => _noiseGatePercent;
            set
            {
                int clamped = Math.Clamp(value, 0, 80);
                _noiseGatePercent = clamped;
                if (_settingsManager != null)
                {
                    _settingsManager.CurrentSettings.SoundLab.MicNoiseGatePercent = clamped;
                }
            }
        }

        /// <summary>
        /// Pure DSP helper: applies an ~80Hz first-order high-pass filter (removes DC offset &amp; desk rumble)
        /// followed by an RMS noise gate and output gain with safe [-0.98, 0.98] limiting.
        /// </summary>
        public static void ApplyNoiseGateAndHighPass(
            Span<float> samples,
            float gain,
            float gateThreshold,
            ref float prevIn,
            ref float prevOut)
        {
            if (samples.IsEmpty) return;

            // 1st-order high-pass filter coefficient for ~80Hz at 48kHz: alpha = 1 / (1 + 2*pi*80/48000) ≈ 0.9896
            const float alpha = 0.9896f;
            float clampedGain = Math.Clamp(gain, 0f, 2f);
            float threshold = Math.Clamp(gateThreshold, 0f, 1f);

            double sumSquares = 0.0;
            for (int i = 0; i < samples.Length; i++)
            {
                float x = samples[i];
                if (float.IsNaN(x) || float.IsInfinity(x)) x = 0f;

                float y = alpha * (prevOut + x - prevIn);
                prevIn = x;
                prevOut = y;
                samples[i] = y;
                sumSquares += (double)y * y;
            }

            float rms = (float)Math.Sqrt(sumSquares / samples.Length);
            if (rms < threshold)
            {
                samples.Clear();
                return;
            }

            for (int i = 0; i < samples.Length; i++)
            {
                samples[i] = Math.Clamp(samples[i] * clampedGain, -0.98f, 0.98f);
            }
        }

        /// <summary>
        /// Pure linear resampler for mono IEEE float PCM buffers (e.g. 44.1kHz &lt;-&gt; 48kHz).
        /// Preserves exact start/end sample continuity and keeps all output values bounded by input samples.
        /// </summary>
        public static int ResampleLinear(ReadOnlySpan<float> input, int inRate, Span<float> output, int outRate)
        {
            if (input.IsEmpty || output.IsEmpty || inRate <= 0 || outRate <= 0)
            {
                return 0;
            }

            if (inRate == outRate)
            {
                int copyCount = Math.Min(input.Length, output.Length);
                input.Slice(0, copyCount).CopyTo(output);
                return copyCount;
            }

            int targetFrames = (int)Math.Round((double)input.Length * outRate / inRate);
            int outCount = Math.Clamp(targetFrames, 1, output.Length);

            if (outCount == 1 || input.Length == 1)
            {
                output.Slice(0, outCount).Fill(input[0]);
                return outCount;
            }

            double step = (double)(input.Length - 1) / (outCount - 1);
            output[0] = input[0];
            int lastOut = outCount - 1;
            int lastIn = input.Length - 1;
            for (int i = 1; i < lastOut; i++)
            {
                double pos = i * step;
                int idx = (int)pos;
                if (idx >= lastIn)
                {
                    output[i] = input[lastIn];
                }
                else
                {
                    float frac = (float)(pos - idx);
                    output[i] = input[idx] + (input[idx + 1] - input[idx]) * frac;
                }
            }
            output[lastOut] = input[lastIn];
            return outCount;
        }

        public bool SetEnabled(bool enabled)
        {
            lock (_lock)
            {
                if (_disposed) return false;
                if (_isEnabled == enabled) return _isEnabled;

                if (enabled)
                {
                    StartLoopLocked();
                }
                else
                {
                    StopLoopLocked();
                }

                if (_settingsManager != null)
                {
                    _settingsManager.CurrentSettings.SoundLab.MicSidetoneEnabled = _isEnabled;
                }
            }

            RaiseEnabledChanged(_isEnabled);
            return _isEnabled;
        }

        private void StartLoopLocked()
        {
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _isEnabled = true;

            _workerThread = new Thread(() => RunSidetoneLoop(token))
            {
                Name = "SoundBar-MicSidetone",
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal
            };
            _workerThread.SetApartmentState(ApartmentState.MTA);
            _workerThread.Start();
        }

        private void StopLoopLocked()
        {
            _isEnabled = false;
            var cts = _cts;
            var thread = _workerThread;
            _cts = null;
            _workerThread = null;

            try { cts?.Cancel(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            if (thread != null && thread.IsAlive && thread != Thread.CurrentThread)
            {
                try { thread.Join(500); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }

            cts?.Dispose();
        }

        private void RunSidetoneLoop(CancellationToken ct)
        {
            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? captureDevice = null;
            IMMDevice? renderDevice = null;
            IAudioClient? captureClient = null;
            IAudioClient? renderClient = null;
            IAudioCaptureClient? captureService = null;
            IAudioRenderClient? renderService = null;
            IntPtr captureFormatPtr = IntPtr.Zero;
            IntPtr renderFormatPtr = IntPtr.Zero;

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, ERole.eCommunications, out captureDevice) != 0 || captureDevice == null)
                {
                    if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, ERole.eConsole, out captureDevice) != 0 || captureDevice == null)
                    {
                        DiagnosticLogger.Instance.LogInfo("[MicSidetone] No active capture device available.");
                        return;
                    }
                }

                if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out renderDevice) != 0 || renderDevice == null)
                {
                    DiagnosticLogger.Instance.LogInfo("[MicSidetone] No active render device available.");
                    return;
                }

                Guid audioClientIid = typeof(IAudioClient).GUID;
                if (captureDevice.Activate(ref audioClientIid, CLSCTX_ALL, IntPtr.Zero, out object capObj) != 0 || capObj is not IAudioClient capAudio)
                {
                    return;
                }
                captureClient = capAudio;

                if (renderDevice.Activate(ref audioClientIid, CLSCTX_ALL, IntPtr.Zero, out object renObj) != 0 || renObj is not IAudioClient renAudio)
                {
                    return;
                }
                renderClient = renAudio;

                if (captureClient.GetMixFormat(out captureFormatPtr) != 0 || captureFormatPtr == IntPtr.Zero) return;
                if (renderClient.GetMixFormat(out renderFormatPtr) != 0 || renderFormatPtr == IntPtr.Zero) return;

                var capFmt = Marshal.PtrToStructure<WAVEFORMATEX>(captureFormatPtr);
                var renFmt = Marshal.PtrToStructure<WAVEFORMATEX>(renderFormatPtr);

                if (!IsIeeeFloatFormat(captureFormatPtr, capFmt) || !IsIeeeFloatFormat(renderFormatPtr, renFmt))
                {
                    DiagnosticLogger.Instance.LogInfo("[MicSidetone] Non-float WASAPI mix format; sidetone skipped safely.");
                    return;
                }

                const long hnsBufferDuration = 200_000; // 20ms shared-mode low-latency buffer
                if (captureClient.Initialize(AUDCLNT_SHAREMODE_SHARED, 0, hnsBufferDuration, 0, captureFormatPtr, IntPtr.Zero) != 0) return;
                if (renderClient.Initialize(AUDCLNT_SHAREMODE_SHARED, 0, hnsBufferDuration, 0, renderFormatPtr, IntPtr.Zero) != 0) return;

                if (renderClient.GetBufferSize(out uint renderBufferFrames) != 0 || renderBufferFrames == 0) return;

                Guid capSvcIid = typeof(IAudioCaptureClient).GUID;
                Guid renSvcIid = typeof(IAudioRenderClient).GUID;
                if (captureClient.GetService(ref capSvcIid, out object capSvcObj) != 0 || capSvcObj is not IAudioCaptureClient capSvc) return;
                captureService = capSvc;

                if (renderClient.GetService(ref renSvcIid, out object renSvcObj) != 0 || renSvcObj is not IAudioRenderClient renSvc) return;
                renderService = renSvc;

                if (captureClient.Start() != 0) return;
                if (renderClient.Start() != 0) return;

                int capChannels = Math.Max(1, (int)capFmt.nChannels);
                int renChannels = Math.Max(1, (int)renFmt.nChannels);
                int capRate = (int)capFmt.nSamplesPerSec;
                int renRate = (int)renFmt.nSamplesPerSec;
                float[] monoBuffer = new float[4096];
                float[] resampleBuffer = new float[4096];
                float prevIn = 0f;
                float prevOut = 0f;
                float[] rnnoiseFrame = new float[Interop.SoundBarDspNative.DenoiseFrameSize];
                int rnnoiseFill = 0;

                while (!ct.IsCancellationRequested)
                {
                    if (captureService.GetNextPacketSize(out uint packetFrames) != 0) break;

                    if (packetFrames == 0)
                    {
                        Thread.Sleep(5);
                        continue;
                    }

                    while (packetFrames > 0 && !ct.IsCancellationRequested)
                    {
                        if (captureService.GetBuffer(out IntPtr dataPtr, out uint numFrames, out uint flags, out _, out _) != 0)
                        {
                            break;
                        }

                        try
                        {
                            int framesToProcess = (int)numFrames;
                            if (framesToProcess > monoBuffer.Length)
                            {
                                monoBuffer = new float[framesToProcess];
                            }

                            var monoSpan = monoBuffer.AsSpan(0, framesToProcess);
                            if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0 || dataPtr == IntPtr.Zero)
                            {
                                monoSpan.Clear();
                            }
                            else
                            {
                                unsafe
                                {
                                    float* src = (float*)dataPtr;
                                    for (int f = 0; f < framesToProcess; f++)
                                    {
                                        float sum = 0f;
                                        int baseIdx = f * capChannels;
                                        for (int c = 0; c < capChannels; c++)
                                        {
                                            sum += src[baseIdx + c];
                                        }
                                        monoSpan[f] = sum / capChannels;
                                    }
                                }
                            }

                            float gain = _volumePercent / 100f;
                            // Map 0..80% noise gate slider to 0..0.12 RMS threshold
                            float gateThreshold = (_noiseGatePercent / 100f) * 0.15f;
                            var dsp = _dspEngine;
                            if (dsp != null && dsp.AiMicDenoiseEnabled && capRate == 48000)
                            {
                                int offset = 0;
                                while (offset < monoSpan.Length)
                                {
                                    int take = Math.Min(rnnoiseFrame.Length - rnnoiseFill, monoSpan.Length - offset);
                                    monoSpan.Slice(offset, take).CopyTo(rnnoiseFrame.AsSpan(rnnoiseFill, take));
                                    rnnoiseFill += take;
                                    if (rnnoiseFill == rnnoiseFrame.Length)
                                    {
                                        dsp.ProcessMicFrame48k(rnnoiseFrame, gateThreshold);
                                        rnnoiseFrame.AsSpan(0, take).CopyTo(monoSpan.Slice(offset, take));
                                        rnnoiseFill = 0;
                                    }
                                    offset += take;
                                }
                            }
                            ApplyNoiseGateAndHighPass(monoSpan, gain, gateThreshold, ref prevIn, ref prevOut);

                            ReadOnlySpan<float> renderSource = monoSpan;
                            if (capRate > 0 && renRate > 0 && capRate != renRate)
                            {
                                int needed = Math.Max(1, (int)Math.Ceiling((double)framesToProcess * renRate / capRate) + 4);
                                if (needed > resampleBuffer.Length)
                                {
                                    resampleBuffer = new float[needed];
                                }
                                int resampledCount = ResampleLinear(monoSpan, capRate, resampleBuffer.AsSpan(), renRate);
                                renderSource = resampleBuffer.AsSpan(0, resampledCount);
                            }

                            if (renderClient.GetCurrentPadding(out uint paddingFrames) == 0)
                            {
                                uint availableFrames = renderBufferFrames > paddingFrames ? renderBufferFrames - paddingFrames : 0;
                                uint writeFrames = Math.Min((uint)renderSource.Length, availableFrames);
                                if (writeFrames > 0 && renderService.GetBuffer(writeFrames, out IntPtr outPtr) == 0)
                                {
                                    try
                                    {
                                        unsafe
                                        {
                                            float* dst = (float*)outPtr;
                                            for (int f = 0; f < writeFrames; f++)
                                            {
                                                float sample = renderSource[f];
                                                int baseIdx = f * renChannels;
                                                for (int c = 0; c < renChannels; c++)
                                                {
                                                    dst[baseIdx + c] = sample;
                                                }
                                            }
                                        }
                                    }
                                    finally
                                    {
                                        renderService.ReleaseBuffer(writeFrames, 0);
                                    }
                                }
                            }
                        }
                        finally
                        {
                            captureService.ReleaseBuffer(numFrames);
                        }

                        if (captureService.GetNextPacketSize(out packetFrames) != 0) break;
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[MicSidetone] Sidetone audio loop stopped due to error", ex);
            }
            finally
            {
                try { captureClient?.Stop(); } catch { }
                try { renderClient?.Stop(); } catch { }

                if (captureFormatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(captureFormatPtr);
                if (renderFormatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(renderFormatPtr);

                SafeReleaseCom(captureService);
                SafeReleaseCom(renderService);
                SafeReleaseCom(captureClient);
                SafeReleaseCom(renderClient);
                SafeReleaseCom(captureDevice);
                SafeReleaseCom(renderDevice);
                SafeReleaseCom(enumerator);

                bool notifyDisabled = false;
                lock (_lock)
                {
                    if (_isEnabled && !ct.IsCancellationRequested)
                    {
                        _isEnabled = false;
                        if (_settingsManager != null)
                        {
                            _settingsManager.CurrentSettings.SoundLab.MicSidetoneEnabled = false;
                        }
                        notifyDisabled = true;
                    }
                }

                if (notifyDisabled)
                {
                    RaiseEnabledChanged(false);
                }
            }
        }

        private void RaiseEnabledChanged(bool enabled)
        {
            try
            {
                EnabledChanged?.Invoke(this, enabled);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[MicSidetone] EnabledChanged subscriber error", ex);
            }
        }

        private static bool IsIeeeFloatFormat(IntPtr fmtPtr, WAVEFORMATEX fmt)
        {
            if (fmt.wFormatTag == WAVE_FORMAT_IEEE_FLOAT && fmt.wBitsPerSample == 32)
            {
                return true;
            }
            if (fmt.wFormatTag == WAVE_FORMAT_EXTENSIBLE && fmt.wBitsPerSample == 32 && fmt.cbSize >= 22)
            {
                var ext = Marshal.PtrToStructure<WAVEFORMATEXTENSIBLE>(fmtPtr);
                return ext.SubFormat == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
            }
            return false;
        }

        private static void SafeReleaseCom(object? obj)
        {
            if (obj != null && Marshal.IsComObject(obj))
            {
                try { Marshal.ReleaseComObject(obj); } catch { }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                StopLoopLocked();
            }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WAVEFORMATEXTENSIBLE
        {
            public WAVEFORMATEX Format;
            public ushort wValidBitsPerSample;
            public uint dwChannelMask;
            public Guid SubFormat;
        }

        [ComImport]
        [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            [PreserveSig]
            int Initialize(int ShareMode, uint StreamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr AudioSessionGuid);

            [PreserveSig]
            int GetBufferSize(out uint pNumBufferFrames);

            [PreserveSig]
            int GetStreamLatency(out long phnsLatency);

            [PreserveSig]
            int GetCurrentPadding(out uint pNumPaddingFrames);

            [PreserveSig]
            int IsFormatSupported(int ShareMode, IntPtr pFormat, out IntPtr ppClosestMatch);

            [PreserveSig]
            int GetMixFormat(out IntPtr ppDeviceFormat);

            [PreserveSig]
            int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);

            [PreserveSig]
            int Start();

            [PreserveSig]
            int Stop();

            [PreserveSig]
            int Reset();

            [PreserveSig]
            int SetEventHandle(IntPtr eventHandle);

            [PreserveSig]
            int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        }

        [ComImport]
        [Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            [PreserveSig]
            int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);

            [PreserveSig]
            int ReleaseBuffer(uint NumFramesRead);

            [PreserveSig]
            int GetNextPacketSize(out uint pNumFramesInNextPacket);
        }

        [ComImport]
        [Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioRenderClient
        {
            [PreserveSig]
            int GetBuffer(uint NumFramesRequested, out IntPtr ppData);

            [PreserveSig]
            int ReleaseBuffer(uint NumFramesWritten, uint dwFlags);
        }
    }
}
