using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// 24-band logarithmic WASAPI loopback FFT analyzer in pure C#.
    /// Captures system render mix via AUDCLNT_STREAMFLAGS_LOOPBACK (no mic permission required)
    /// ONLY while explicitly started (Music tab visible &amp; Playing). Stops cleanly on pause/hide/lock.
    /// </summary>
    public sealed class LoopbackSpectrumService : IDisposable
    {
        public const int BandCount = 24;
        private const int FftSize = 1024;
        private const int AudclntSharemodeShared = 0;
        private const uint AudclntStreamflagsLoopback = 0x00020000;
        private const uint AudclntBufferFlagsSilent = 0x2;
        private const int AudclntEDeviceInvalidated = unchecked((int)0x88890004);

        private readonly object _lifecycleLock = new();
        private readonly object _dataLock = new();
        private readonly float[] _bands = new float[BandCount];
        private readonly float[] _peaks = new float[BandCount];
        private readonly float[] _ring = new float[FftSize];
        private readonly float[] _hann = new float[FftSize];
        private readonly float[] _fftRe = new float[FftSize];
        private readonly float[] _fftIm = new float[FftSize];

        private int _ringPos;
        private float _agcEnvelope = 0.25f;
        private long _lastNonSilentTicks;
        private CancellationTokenSource? _cts;
        private Task? _workerTask;
        private bool _disposed;

        public bool IsRunning
        {
            get { lock (_lifecycleLock) return _cts != null && !_disposed; }
        }

        /// <summary>True when loopback captured non-silent frames within the last 600ms (false during exclusive-mode or loopback fallback).</summary>
        public bool HasRecentAudio
        {
            get
            {
                long ticks = Interlocked.Read(ref _lastNonSilentTicks);
                if (ticks == 0) return false;
                return (DateTime.UtcNow.Ticks - ticks) < TimeSpan.FromMilliseconds(600).Ticks;
            }
        }

        public LoopbackSpectrumService()
        {
            for (int i = 0; i < FftSize; i++)
            {
                _hann[i] = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (FftSize - 1)));
            }
        }

        public void Start()
        {
            lock (_lifecycleLock)
            {
                if (_disposed || _cts != null) return;
                _cts = new CancellationTokenSource();
                var ct = _cts.Token;
                _workerTask = Task.Factory.StartNew(
                    () => CaptureLoop(ct),
                    ct,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);
            }
        }

        public void Stop()
        {
            CancellationTokenSource? cts;
            lock (_lifecycleLock)
            {
                cts = _cts;
                _cts = null;
                _workerTask = null;
            }
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                cts.Dispose();
            }
            lock (_dataLock)
            {
                Array.Clear(_bands, 0, _bands.Length);
                Array.Clear(_peaks, 0, _peaks.Length);
                Array.Clear(_ring, 0, _ring.Length);
                _ringPos = 0;
                _agcEnvelope = 0.25f;
            }
        }

        /// <summary>Copies current smoothed band levels (0..1) and peak-hold caps (0..1) into caller spans.</summary>
        public void ReadBands(Span<float> levels, Span<float> peaks)
        {
            lock (_dataLock)
            {
                int n = Math.Min(BandCount, Math.Min(levels.Length, peaks.Length));
                for (int i = 0; i < n; i++)
                {
                    levels[i] = _bands[i];
                    peaks[i] = _peaks[i];
                }
            }
        }

        private void CaptureLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                IMMDeviceEnumerator? enumerator = null;
                IMMDevice? device = null;
                IAudioClient? audioClient = null;
                IAudioCaptureClient? captureClient = null;
                IntPtr formatPtr = IntPtr.Zero;

                try
                {
                    enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                    if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out device) != 0 || device == null)
                    {
                        DecayToZero();
                        ct.WaitHandle.WaitOne(250);
                        continue;
                    }

                    Guid iidAudioClient = typeof(IAudioClient).GUID;
                    if (device.Activate(ref iidAudioClient, 0x17, IntPtr.Zero, out object clientObj) != 0 || clientObj is not IAudioClient ac)
                    {
                        DecayToZero();
                        ct.WaitHandle.WaitOne(250);
                        continue;
                    }
                    audioClient = ac;

                    if (audioClient.GetMixFormat(out formatPtr) != 0 || formatPtr == IntPtr.Zero)
                    {
                        DecayToZero();
                        ct.WaitHandle.WaitOne(250);
                        continue;
                    }

                    var wf = Marshal.PtrToStructure<WaveFormatEx>(formatPtr);
                    int sampleRate = Math.Clamp(wf.nSamplesPerSec, 8000, 384000);
                    int channels = Math.Max(1, (int)wf.nChannels);
                    int bitsPerSample = wf.wBitsPerSample;
                    bool isFloat = wf.wFormatTag == 3 || (wf.wFormatTag == 0xFFFE && bitsPerSample == 32);

                    // 40 ms shared-mode loopback buffer (400,000 * 100ns)
                    Guid sessionGuid = Guid.Empty;
                    int hrInit = audioClient.Initialize(AudclntSharemodeShared, AudclntStreamflagsLoopback, 400_000, 0, formatPtr, ref sessionGuid);
                    if (hrInit < 0)
                    {
                        DecayToZero();
                        ct.WaitHandle.WaitOne(250);
                        continue;
                    }

                    Guid iidCapture = typeof(IAudioCaptureClient).GUID;
                    if (audioClient.GetService(ref iidCapture, out object capObj) != 0 || capObj is not IAudioCaptureClient cc)
                    {
                        DecayToZero();
                        ct.WaitHandle.WaitOne(250);
                        continue;
                    }
                    captureClient = cc;

                    if (audioClient.Start() < 0)
                    {
                        DecayToZero();
                        ct.WaitHandle.WaitOne(250);
                        continue;
                    }

                    while (!ct.IsCancellationRequested)
                    {
                        ct.WaitHandle.WaitOne(16);
                        if (ct.IsCancellationRequested) break;

                        bool gotAudio = false;
                        while (!ct.IsCancellationRequested)
                        {
                            int hrNext = captureClient.GetNextPacketSize(out uint packetFrames);
                            if (hrNext == AudclntEDeviceInvalidated) throw new COMException("Device invalidated", hrNext);
                            if (hrNext < 0 || packetFrames == 0) break;

                            int hrGet = captureClient.GetBuffer(out IntPtr dataPtr, out uint numFrames, out uint flags, out _, out _);
                            if (hrGet == AudclntEDeviceInvalidated) throw new COMException("Device invalidated", hrGet);
                            if (hrGet < 0) break;

                            try
                            {
                                if ((flags & AudclntBufferFlagsSilent) == 0 && dataPtr != IntPtr.Zero && numFrames > 0)
                                {
                                    PushFrames(dataPtr, (int)numFrames, channels, bitsPerSample, isFloat);
                                    gotAudio = true;
                                }
                            }
                            finally
                            {
                                captureClient.ReleaseBuffer(numFrames);
                            }
                        }

                        if (gotAudio)
                        {
                            Interlocked.Exchange(ref _lastNonSilentTicks, DateTime.UtcNow.Ticks);
                            ComputeBands(sampleRate);
                        }
                        else
                        {
                            DecayToZero();
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                    DecayToZero();
                    if (!ct.IsCancellationRequested) ct.WaitHandle.WaitOne(250);
                }
                finally
                {
                    try { audioClient?.Stop(); } catch { }
                    if (formatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(formatPtr);
                    ComHelper.SafeRelease(ref captureClient);
                    ComHelper.SafeRelease(ref audioClient);
                    ComHelper.SafeRelease(ref device);
                    ComHelper.SafeRelease(ref enumerator);
                }
            }
        }

        private unsafe void PushFrames(IntPtr dataPtr, int frames, int channels, int bitsPerSample, bool isFloat)
        {
            if (isFloat && bitsPerSample == 32)
            {
                float* src = (float*)dataPtr;
                for (int f = 0; f < frames; f++)
                {
                    float sum = 0f;
                    int baseIdx = f * channels;
                    for (int c = 0; c < channels; c++) sum += src[baseIdx + c];
                    _ring[_ringPos] = sum / channels;
                    _ringPos = (_ringPos + 1) & (FftSize - 1);
                }
            }
            else if (bitsPerSample == 16)
            {
                short* src = (short*)dataPtr;
                const float inv = 1f / 32768f;
                for (int f = 0; f < frames; f++)
                {
                    float sum = 0f;
                    int baseIdx = f * channels;
                    for (int c = 0; c < channels; c++) sum += src[baseIdx + c] * inv;
                    _ring[_ringPos] = sum / channels;
                    _ringPos = (_ringPos + 1) & (FftSize - 1);
                }
            }
        }

        private void ComputeBands(int sampleRate)
        {
            for (int i = 0; i < FftSize; i++)
            {
                int idx = (_ringPos + i) & (FftSize - 1);
                _fftRe[i] = _ring[idx] * _hann[i];
                _fftIm[i] = 0f;
            }

            FftRadix2(_fftRe, _fftIm);

            const float minFreq = 40f;
            float maxFreq = Math.Min(16000f, sampleRate * 0.48f);
            float logMin = MathF.Log(minFreq);
            float logSpan = MathF.Log(maxFreq) - logMin;
            float hzPerBin = (float)sampleRate / FftSize;

            Span<float> raw = stackalloc float[BandCount];
            float frameMax = 0f;

            for (int b = 0; b < BandCount; b++)
            {
                float f0 = MathF.Exp(logMin + logSpan * b / BandCount);
                float f1 = MathF.Exp(logMin + logSpan * (b + 1) / BandCount);
                int k0 = Math.Clamp((int)(f0 / hzPerBin), 1, FftSize / 2 - 1);
                int k1 = Math.Clamp((int)MathF.Ceiling(f1 / hzPerBin), k0 + 1, FftSize / 2);

                float energy = 0f;
                for (int k = k0; k < k1; k++)
                {
                    float mag = MathF.Sqrt(_fftRe[k] * _fftRe[k] + _fftIm[k] * _fftIm[k]) / (FftSize * 0.5f);
                    if (mag > energy) energy = mag;
                }
                // Slight perceptual tilt so highs aren't invisible vs bass
                float tilt = 1f + (b / (float)BandCount) * 1.4f;
                float val = MathF.Sqrt(energy * tilt);
                raw[b] = val;
                if (val > frameMax) frameMax = val;
            }

            // AGC: fast rise, slow release
            _agcEnvelope = frameMax > _agcEnvelope
                ? _agcEnvelope * 0.72f + frameMax * 0.28f
                : Math.Max(0.06f, _agcEnvelope * 0.985f + frameMax * 0.015f);

            float norm = 1f / Math.Max(0.06f, _agcEnvelope * 1.15f);

            lock (_dataLock)
            {
                for (int b = 0; b < BandCount; b++)
                {
                    float target = Math.Clamp(raw[b] * norm, 0f, 1f);
                    // Fast attack, smooth decay
                    _bands[b] = target > _bands[b]
                        ? _bands[b] * 0.25f + target * 0.75f
                        : _bands[b] * 0.80f + target * 0.20f;

                    if (_bands[b] >= _peaks[b])
                        _peaks[b] = _bands[b];
                    else
                        _peaks[b] = Math.Max(_bands[b], _peaks[b] - 0.028f);
                }
            }
        }

        private void DecayToZero()
        {
            lock (_dataLock)
            {
                for (int b = 0; b < BandCount; b++)
                {
                    _bands[b] *= 0.78f;
                    if (_bands[b] < 0.005f) _bands[b] = 0f;
                    _peaks[b] = Math.Max(_bands[b], _peaks[b] - 0.035f);
                }
            }
        }

        private static void FftRadix2(float[] re, float[] im)
        {
            int n = re.Length;
            int j = 0;
            for (int i = 1; i < n; i++)
            {
                int bit = n >> 1;
                while ((j & bit) != 0)
                {
                    j ^= bit;
                    bit >>= 1;
                }
                j ^= bit;
                if (i < j)
                {
                    (re[i], re[j]) = (re[j], re[i]);
                    (im[i], im[j]) = (im[j], im[i]);
                }
            }

            for (int len = 2; len <= n; len <<= 1)
            {
                float ang = -2f * MathF.PI / len;
                float wLenRe = MathF.Cos(ang);
                float wLenIm = MathF.Sin(ang);
                int half = len >> 1;
                for (int i = 0; i < n; i += len)
                {
                    float wRe = 1f, wIm = 0f;
                    for (int k = 0; k < half; k++)
                    {
                        int u = i + k;
                        int v = u + half;
                        float tRe = re[v] * wRe - im[v] * wIm;
                        float tIm = re[v] * wIm + im[v] * wRe;
                        re[v] = re[u] - tRe;
                        im[v] = im[u] - tIm;
                        re[u] += tRe;
                        im[u] += tIm;
                        float nextRe = wRe * wLenRe - wIm * wLenIm;
                        wIm = wRe * wLenIm + wIm * wLenRe;
                        wRe = nextRe;
                    }
                }
            }
        }

        public void Dispose()
        {
            lock (_lifecycleLock)
            {
                if (_disposed) return;
                _disposed = true;
            }
            Stop();
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WaveFormatEx
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public int nSamplesPerSec;
            public int nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [ComImport]
        [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, ref Guid audioSessionGuid);
            [PreserveSig] int GetBufferSize(out uint numBufferFrames);
            [PreserveSig] int GetStreamLatency(out long phnsLatency);
            [PreserveSig] int GetCurrentPadding(out uint numPaddingFrames);
            [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
            [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
            [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr eventHandle);
            [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        }

        [ComImport]
        [Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
            [PreserveSig] int ReleaseBuffer(uint numFramesRead);
            [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
        }
    }
}
