using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services.Ui
{
    /// <summary>
    /// Plays the island's UI sounds through a short-lived shared-mode WASAPI stream on the default output device.
    /// <para>
    /// The stream opens on the first sound and closes ~2 s after the last one, so the app costs nothing while idle.
    /// All COM work happens on a private MTA thread; <see cref="Play"/> only enqueues a request and returns.
    /// If the device changes or the audio service restarts, the stream is dropped and reopened by the next sound.
    /// </para>
    /// </summary>
    public sealed class UiSoundService : IDisposable
    {
        private const int IdleCloseMs = 2000;
        private const int RetryAfterFailureMs = 15000;

        private readonly Func<UiSoundSettings?> _getSettings;
        private readonly Func<bool>? _isSuppressed;
        private readonly UiSoundRateLimiter _limiter = new();
        private readonly ConcurrentQueue<(UiSound Sound, float Gain)> _queue = new();
        private readonly object _threadGate = new();
        private readonly AutoResetEvent _wake = new(false);
        private Thread? _thread;
        private volatile bool _disposed;
        private long _retryNotBeforeMs;
        private volatile bool _streamOpen;

        /// <summary>True while the WASAPI stream is open (for diagnostics and tests).</summary>
        public bool IsStreamOpen => _streamOpen;
        /// <summary>True after a failed open, until the retry delay passes (no audio device, exclusive-mode app, …).</summary>
        public bool IsBackingOff => Environment.TickCount64 < Interlocked.Read(ref _retryNotBeforeMs);

        /// <param name="getSettings">Reads the current settings each time (so changes apply immediately).</param>
        /// <param name="isSuppressed">Returns true while sounds must stay silent (OBS live, call in progress, …).</param>
        public UiSoundService(Func<UiSoundSettings?> getSettings, Func<bool>? isSuppressed = null)
        {
            _getSettings = getSettings;
            _isSuppressed = isSuppressed;
        }

        /// <summary>Gain (0..1) for a volume setting in percent. Perceptual curve, so 40 % is a quiet click, not half the loudness.</summary>
        public static float GainFor(int volumePercent)
        {
            double v = Math.Clamp(volumePercent, 0, 100) / 100.0;
            return (float)(v * v);
        }

        /// <summary>Plays a sound if sounds are enabled, not suppressed and not rate-limited. Never blocks, never throws.</summary>
        public void Play(UiSound sound)
        {
            if (_disposed) return;
            try
            {
                var s = _getSettings();
                if (s is not { Enabled: true }) return;
                float gain = GainFor(s.Volume);
                if (gain <= 0f) return;
                if (_isSuppressed?.Invoke() == true) return;
                if (!_limiter.TryAcquire(sound, Environment.TickCount64)) return;
                if (Environment.TickCount64 < Interlocked.Read(ref _retryNotBeforeMs)) return;

                _queue.Enqueue((sound, gain));
                EnsureThread();
                _wake.Set();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void EnsureThread()
        {
            lock (_threadGate)
            {
                if (_thread is { IsAlive: true }) return;
                _thread = new Thread(Run) { IsBackground = true, Name = "UiSoundOutput" };
                _thread.SetApartmentState(ApartmentState.MTA);
                _thread.Start();
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _wake.Set();
            Thread? t;
            lock (_threadGate) t = _thread;
            t?.Join(500);
        }

        // ------------------------------------------------------------------ output thread

        private void Run()
        {
            IAudioClient? client = null;
            IAudioRenderClient? render = null;
            IntPtr formatPtr = IntPtr.Zero;
            IntPtr evt = IntPtr.Zero;
            bool started = false;
            try
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out var device) != 0 || device == null)
                    throw new InvalidOperationException("No default output device");

                Guid iid = typeof(IAudioClient).GUID;
                if (device.Activate(ref iid, 0x17, IntPtr.Zero, out object obj) != 0 || obj is not IAudioClient ac)
                    throw new InvalidOperationException("IAudioClient unavailable");
                client = ac;

                if (client.GetMixFormat(out formatPtr) != 0 || formatPtr == IntPtr.Zero)
                    throw new InvalidOperationException("No mix format");

                var wf = Marshal.PtrToStructure<WaveFormatEx>(formatPtr);
                int sampleRate = wf.nSamplesPerSec;
                int channels = Math.Max(1, (int)wf.nChannels);
                bool isFloat = wf.wFormatTag == 3 || (wf.wFormatTag == 0xFFFE && wf.wBitsPerSample == 32 && IsFloatSubFormat(formatPtr));
                bool isPcm16 = !isFloat && wf.wBitsPerSample == 16;
                if (!isFloat && !isPcm16) throw new NotSupportedException("Unsupported mix format");

                evt = CreateEvent(IntPtr.Zero, false, false, null);
                Guid session = Guid.Empty;
                // Event-driven shared mode with the engine's default period (~10 ms).
                int hr = client.Initialize(0, 0x00040000, 0, 0, formatPtr, ref session);
                if (hr < 0) throw new COMException("Initialize failed", hr);
                if (client.SetEventHandle(evt) < 0) throw new InvalidOperationException("SetEventHandle failed");
                if (client.GetBufferSize(out uint bufferFrames) < 0) throw new InvalidOperationException("GetBufferSize failed");

                Guid iidRender = typeof(IAudioRenderClient).GUID;
                if (client.GetService(ref iidRender, out object rc) != 0 || rc is not IAudioRenderClient r)
                    throw new InvalidOperationException("IAudioRenderClient unavailable");
                render = r;

                // Prime the buffer with silence so Start() cannot underrun.
                if (render.GetBuffer(bufferFrames, out IntPtr first) == 0)
                    render.ReleaseBuffer(bufferFrames, 2 /* AUDCLNT_BUFFERFLAGS_SILENT */);
                if (client.Start() < 0) throw new InvalidOperationException("Start failed");
                started = true;
                _streamOpen = true;

                var mixer = new UiSoundMixer();
                var scratch = new float[(int)bufferFrames * channels];
                long lastActiveMs = Environment.TickCount64;

                while (!_disposed)
                {
                    while (_queue.TryDequeue(out var req))
                    {
                        mixer.Play(UiSoundBank.Get(req.Sound, sampleRate), req.Gain);
                        lastActiveMs = Environment.TickCount64;
                    }

                    if (WaitForSingleObject(evt, 100) != 0)
                    {
                        // Timed out: no buffer request in 100 ms. Treat a stalled stream as a failure unless we are just idle.
                        if (Environment.TickCount64 - lastActiveMs > IdleCloseMs && mixer.ActiveVoices == 0) break;
                        continue;
                    }

                    int hrPad = client.GetCurrentPadding(out uint padding);
                    if (hrPad < 0) throw new COMException("Device invalidated", hrPad);
                    uint frames = bufferFrames - padding;
                    if (frames > 0)
                    {
                        var span = scratch.AsSpan(0, (int)frames * channels);
                        bool audible = mixer.Render(span, channels);
                        int hrGet = render.GetBuffer(frames, out IntPtr data);
                        if (hrGet < 0) throw new COMException("GetBuffer failed", hrGet);

                        if (!audible)
                        {
                            render.ReleaseBuffer(frames, 2);
                        }
                        else
                        {
                            if (isFloat) Marshal.Copy(scratch, 0, data, span.Length);
                            else WritePcm16(span, data);
                            render.ReleaseBuffer(frames, 0);
                            lastActiveMs = Environment.TickCount64;
                        }
                    }

                    if (mixer.ActiveVoices == 0 && _queue.IsEmpty && Environment.TickCount64 - lastActiveMs > IdleCloseMs) break;

                    // Nothing queued and nothing playing: sleep until a request wakes us or the next buffer event.
                }
            }
            catch (Exception ex)
            {
                // Device removed, service restarted, exclusive-mode app, unsupported format…: stay silent and retry later.
                DiagnosticLogger.Instance.LogSwallowed(ex);
                Interlocked.Exchange(ref _retryNotBeforeMs, Environment.TickCount64 + RetryAfterFailureMs);
                while (_queue.TryDequeue(out _)) { }
            }
            finally
            {
                _streamOpen = false;
                try { if (started) client?.Stop(); } catch { }
                if (formatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(formatPtr);
                if (evt != IntPtr.Zero) CloseHandle(evt);
                if (render != null) try { Marshal.ReleaseComObject(render); } catch { }
                if (client != null) try { Marshal.ReleaseComObject(client); } catch { }
            }

            // A sound queued while the stream was closing would otherwise be lost.
            if (!_disposed && !_queue.IsEmpty && Environment.TickCount64 >= Interlocked.Read(ref _retryNotBeforeMs))
            {
                lock (_threadGate) { _thread = null; }
                EnsureThread();
            }
        }

        private static void WritePcm16(ReadOnlySpan<float> src, IntPtr dst)
        {
            var tmp = new short[src.Length];
            for (int i = 0; i < src.Length; i++)
                tmp[i] = (short)Math.Clamp((int)(src[i] * 32767f), short.MinValue, short.MaxValue);
            Marshal.Copy(tmp, 0, dst, tmp.Length);
        }

        /// <summary>WAVE_FORMAT_EXTENSIBLE: SubFormat GUID sits at byte 24; KSDATAFORMAT_SUBTYPE_IEEE_FLOAT starts with 0x00000003.</summary>
        private static bool IsFloatSubFormat(IntPtr fmt) => Marshal.ReadInt32(fmt, 24) == 3;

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

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateEvent(IntPtr attrs, bool manualReset, bool initialState, string? name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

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
        [Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioRenderClient
        {
            [PreserveSig] int GetBuffer(uint numFramesRequested, out IntPtr ppData);
            [PreserveSig] int ReleaseBuffer(uint numFramesWritten, uint flags);
        }
    }
}
