using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using QuickAudioSwitcher.Core.Interop;

namespace QuickAudioSwitcher.Core.Services.DualOutput
{
    /// <summary>
    /// 100% user-mode WASAPI shared-mode Dual Output engine:
    /// Primary (eRender) Loopback + Silent Render Client workaround ->
    /// <see cref="AdaptiveDriftResampler"/> -> Secondary (eRender) Render Client.
    /// Uses MMCSS "Pro Audio" priority on an MTA worker thread and consumes 0% CPU when stopped.
    /// Never opens eCapture on any device (avoids Bluetooth HFP degradation).
    /// </summary>
    public sealed class DualOutputEngine : IDualOutputEngine
    {
        private const int WaitTimeoutMs = 10;
        private const long LoopbackBufferDurationHns = 500_000; // 50 ms
        private const long SilentRenderBufferDurationHns = 300_000; // 30 ms
        private const long SecondaryRenderBufferDurationHns = 250_000; // 25 ms
        private const int StopJoinTimeoutMs = 400;

        private readonly object _lock = new();
        private readonly Func<string, string, CancellationToken, Action<DualOutputTelemetrySnapshot>, DualOutputStoppedEventArgs>? _customLoop;

        private volatile DualOutputState _state = DualOutputState.Stopped;
        private volatile string? _primaryDeviceId;
        private volatile string? _secondaryDeviceId;
        private double _syncDelayOffsetMs;
        private volatile float _secondaryVolume = 1.0f;
        private volatile AdaptiveDriftResampler? _activeResampler;
        private volatile Dsp.SoundBarDspEngine? _dspEngine;

        /// <summary>Optional zero-GC Rust DSP engine applied to the secondary render stream when EQ is enabled.</summary>
        public Dsp.SoundBarDspEngine? DspEngine
        {
            get => _dspEngine;
            set => _dspEngine = value;
        }

        private CancellationTokenSource? _cts;
        private ManualResetEvent? _cancelEvent;
        private Thread? _workerThread;
        private DualOutputTelemetrySnapshot _lastTelemetry;
        private bool _disposed;

        public event EventHandler<DualOutputStoppedEventArgs>? Stopped;

        public DualOutputEngine()
        {
        }

        /// <summary>
        /// Testing constructor allowing deterministic simulation of device invalidation and lifecycle teardown
        /// without requiring physical hardware unplugging.
        /// </summary>
        public DualOutputEngine(
            Func<string, string, CancellationToken, Action<DualOutputTelemetrySnapshot>, DualOutputStoppedEventArgs> customLoop)
        {
            _customLoop = customLoop ?? throw new ArgumentNullException(nameof(customLoop));
        }

        public DualOutputState State => _state;
        public bool IsRunning => _state == DualOutputState.Running;
        public string? PrimaryDeviceId => _primaryDeviceId;
        public string? SecondaryDeviceId => _secondaryDeviceId;

        public double SyncDelayOffsetMs
        {
            get => Volatile.Read(ref _syncDelayOffsetMs);
            set
            {
                double clamped = Math.Clamp(double.IsFinite(value) ? value : 0.0,
                    AdaptiveDriftResampler.MinSyncDelayOffsetMs,
                    AdaptiveDriftResampler.MaxSyncDelayOffsetMs);
                Volatile.Write(ref _syncDelayOffsetMs, clamped);
                _activeResampler?.SetSyncDelayOffsetMs(clamped);
            }
        }

        public float SecondaryVolume
        {
            get => _secondaryVolume;
            set
            {
                float clamped = Math.Clamp(float.IsFinite(value) ? value : 0f, 0f, 1f);
                _secondaryVolume = clamped;
                _activeResampler?.SetSecondaryVolume(clamped);
            }
        }

        /// <summary>
        /// Validates that a Primary/Secondary device ID pair is non-empty and distinct.
        /// </summary>
        public static void ValidateDevicePair(string primaryDeviceId, string secondaryDeviceId)
        {
            if (string.IsNullOrWhiteSpace(primaryDeviceId))
                throw new ArgumentException("Primary device ID must not be empty.", nameof(primaryDeviceId));
            if (string.IsNullOrWhiteSpace(secondaryDeviceId))
                throw new ArgumentException("Secondary device ID must not be empty.", nameof(secondaryDeviceId));

            if (string.Equals(primaryDeviceId.Trim(), secondaryDeviceId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Primary and Secondary render device IDs must be different.", nameof(secondaryDeviceId));
            }
        }

        /// <summary>
        /// Enumerates active Windows <see cref="EDataFlow.eRender"/> endpoints with their mix format metadata.
        /// Never queries <see cref="EDataFlow.eCapture"/>.
        /// </summary>
        public static DualOutputDeviceEndpoint[] ListActiveRenderEndpoints()
        {
            var results = new List<DualOutputDeviceEndpoint>();
            IMMDeviceEnumerator? enumerator = null;
            IMMDeviceCollection? collection = null;
            var hijackGuard = new DeviceHijackGuard();

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                int hr = enumerator.EnumAudioEndpoints(EDataFlow.eRender, DeviceState.Active, out collection);
                if (!AudioHResults.IsSuccess(hr) || collection == null)
                {
                    return [];
                }

                hr = collection.GetCount(out uint count);
                if (!AudioHResults.IsSuccess(hr))
                {
                    return [];
                }

                for (uint i = 0; i < count; i++)
                {
                    IMMDevice? device = null;
                    IPropertyStore? store = null;
                    IAudioClient? client = null;
                    IntPtr fmtPtr = IntPtr.Zero;

                    try
                    {
                        if (!AudioHResults.IsSuccess(collection.Item(i, out device)) || device == null)
                            continue;

                        if (!AudioHResults.IsSuccess(device.GetId(out string id)) || string.IsNullOrWhiteSpace(id))
                            continue;

                        string friendlyName = id;
                        string? instanceId = null;
                        string? enumName = null;

                        if (AudioHResults.IsSuccess(device.OpenPropertyStore(StorageAccessMode.STGM_READ, out store)) && store != null)
                        {
                            friendlyName = ReadStringProperty(store, PropertyKeys.PKEY_Device_FriendlyName) ?? id;
                            instanceId = ReadStringProperty(store, PropertyKeys.PKEY_Device_InstanceId);
                            enumName = ReadStringProperty(store, PropertyKeys.PKEY_Device_EnumeratorName);
                        }

                        int sampleRate = 0;
                        int channels = 0;
                        Guid iidClient = WasapiDualOutputInterop.IID_IAudioClient;
                        if (AudioHResults.IsSuccess(device.Activate(ref iidClient, ClsCtx.CLSCTX_ALL, IntPtr.Zero, out object clientObj)) &&
                            clientObj is IAudioClient audioClient)
                        {
                            client = audioClient;
                            if (AudioHResults.IsSuccess(client.GetMixFormat(out fmtPtr)) && fmtPtr != IntPtr.Zero)
                            {
                                var fmt = Marshal.PtrToStructure<WAVEFORMATEX>(fmtPtr);
                                sampleRate = (int)fmt.nSamplesPerSec;
                                channels = fmt.nChannels;
                            }
                        }

                        bool isBt = hijackGuard.IsBluetoothDevice(id, friendlyName, instanceId, enumName);
                        results.Add(new DualOutputDeviceEndpoint(id, friendlyName, isBt, sampleRate, channels, instanceId));
                    }
                    finally
                    {
                        if (fmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fmtPtr);
                        ComHelper.SafeRelease(ref client);
                        ComHelper.SafeRelease(ref store);
                        ComHelper.SafeRelease(ref device);
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[DualOutput] Enumerate active render endpoints failed", ex);
            }
            finally
            {
                ComHelper.SafeRelease(ref collection);
                ComHelper.SafeRelease(ref enumerator);
            }

            return results.ToArray();
        }

        public bool Start(
            string primaryDeviceId,
            string secondaryDeviceId,
            double syncDelayOffsetMs = 0.0,
            float secondaryVolume = 1.0f)
        {
            ValidateDevicePair(primaryDeviceId, secondaryDeviceId);

            double clampedOffset = Math.Clamp(double.IsFinite(syncDelayOffsetMs) ? syncDelayOffsetMs : 0.0,
                AdaptiveDriftResampler.MinSyncDelayOffsetMs,
                AdaptiveDriftResampler.MaxSyncDelayOffsetMs);
            float clampedVol = Math.Clamp(float.IsFinite(secondaryVolume) ? secondaryVolume : 1.0f, 0f, 1f);

            lock (_lock)
            {
                if (_disposed) return false;
                if (_state == DualOutputState.Running || _state == DualOutputState.Starting)
                {
                    StopInternalLocked("Restarting dual output engine");
                }

                _primaryDeviceId = primaryDeviceId.Trim();
                _secondaryDeviceId = secondaryDeviceId.Trim();
                Volatile.Write(ref _syncDelayOffsetMs, clampedOffset);
                _secondaryVolume = clampedVol;
                _lastTelemetry = default;
                _state = DualOutputState.Starting;

                var cts = new CancellationTokenSource();
                var cancelEvent = new ManualResetEvent(false);
                _cts = cts;
                _cancelEvent = cancelEvent;

                string pId = _primaryDeviceId;
                string sId = _secondaryDeviceId;
                var thread = new Thread(() => WorkerEntry(pId, sId, clampedOffset, clampedVol, cts.Token, cancelEvent))
                {
                    Name = "SoundBar-DualOutput",
                    IsBackground = true,
                    Priority = ThreadPriority.Highest
                };
                thread.SetApartmentState(ApartmentState.MTA);
                _workerThread = thread;
                thread.Start();
            }

            // Wait for worker to transition out of Starting (max 1500 ms for Bluetooth wakeups).
            var spin = new SpinWait();
            int deadline = Environment.TickCount + 1500;
            while (_state == DualOutputState.Starting && unchecked(deadline - Environment.TickCount) > 0)
            {
                spin.SpinOnce();
            }

            return _state == DualOutputState.Running;
        }

        public void Stop(string reason = "Stopped by user")
        {
            DualOutputStoppedEventArgs? args = null;
            lock (_lock)
            {
                if (_workerThread == null && _state == DualOutputState.Stopped)
                {
                    return;
                }
                args = StopInternalLocked(reason);
            }

            if (args != null)
            {
                RaiseStopped(args);
            }
        }

        public DualOutputTelemetrySnapshot GetTelemetry()
        {
            var resampler = _activeResampler;
            if (resampler != null)
            {
                var snap = resampler.GetTelemetry();
                _lastTelemetry = snap;
                return snap;
            }
            return _lastTelemetry;
        }

        public void Dispose()
        {
            DualOutputStoppedEventArgs? args = null;
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                args = StopInternalLocked("Engine disposed");
            }

            if (args != null)
            {
                RaiseStopped(args);
            }
        }

        private DualOutputStoppedEventArgs? StopInternalLocked(string reason)
        {
            var cts = _cts;
            var cancelEvent = _cancelEvent;
            var thread = _workerThread;

            _cts = null;
            _cancelEvent = null;
            _workerThread = null;

            bool wasActive = thread != null || _state != DualOutputState.Stopped;

            try { cts?.Cancel(); }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { cancelEvent?.Set(); }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            if (thread != null && thread.IsAlive && Thread.CurrentThread != thread)
            {
                thread.Join(StopJoinTimeoutMs);
            }

            _activeResampler = null;
            _primaryDeviceId = null;
            _secondaryDeviceId = null;
            _state = DualOutputState.Stopped;

            ComHelper.SafeDispose(cancelEvent);
            ComHelper.SafeDispose(cts);

            return wasActive ? new DualOutputStoppedEventArgs(reason) : null;
        }

        private void WorkerEntry(
            string primaryId,
            string secondaryId,
            double syncDelayOffsetMs,
            float secondaryVolume,
            CancellationToken token,
            ManualResetEvent cancelEvent)
        {
            DualOutputStoppedEventArgs stopArgs;
            bool userCanceled = false;

            if (_customLoop != null)
            {
                _state = DualOutputState.Running;
                try
                {
                    stopArgs = _customLoop(primaryId, secondaryId, token, snap => _lastTelemetry = snap);
                    userCanceled = token.IsCancellationRequested;
                }
                catch (Exception ex)
                {
                    stopArgs = new DualOutputStoppedEventArgs($"Error: {ex.Message}", false, ex.HResult);
                }
            }
            else
            {
                IntPtr mmcssHandle = WasapiDualOutputInterop.TryEnableProAudioPriority(out _);
                try
                {
                    stopArgs = RunWasapiLoop(primaryId, secondaryId, syncDelayOffsetMs, secondaryVolume, token, cancelEvent);
                    userCanceled = token.IsCancellationRequested;
                }
                catch (Exception ex)
                {
                    stopArgs = new DualOutputStoppedEventArgs($"Unhandled WASAPI error: {ex.Message}", false, ex.HResult);
                }
                finally
                {
                    WasapiDualOutputInterop.RevertMmThreadPriority(mmcssHandle);
                }
            }

            bool raiseHere = false;
            lock (_lock)
            {
                if (_activeResampler != null)
                {
                    _lastTelemetry = _activeResampler.GetTelemetry();
                    _activeResampler = null;
                }

                if (!userCanceled)
                {
                    // Check if we're still the current worker (not already torn down by Stop()).
                    if (_workerThread == Thread.CurrentThread)
                    {
                        _workerThread = null;
                        var oldCts = _cts;
                        var oldEvt = _cancelEvent;
                        _cts = null;
                        _cancelEvent = null;
                        ComHelper.SafeDispose(oldEvt);
                        ComHelper.SafeDispose(oldCts);

                        _primaryDeviceId = null;
                        _secondaryDeviceId = null;
                        _state = stopArgs.DeviceInvalidated ? DualOutputState.Faulted : DualOutputState.Stopped;
                        raiseHere = true;
                    }
                }
            }

            if (raiseHere)
            {
                RaiseStopped(stopArgs);
            }
        }

        private DualOutputStoppedEventArgs RunWasapiLoop(
            string primaryId,
            string secondaryId,
            double syncDelayOffsetMs,
            float secondaryVolume,
            CancellationToken token,
            ManualResetEvent cancelEvent)
        {
            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? primaryDevice = null;
            IMMDevice? secondaryDevice = null;

            IAudioClient? loopbackClient = null;
            IAudioCaptureClient? captureClient = null;
            IntPtr loopbackFmtPtr = IntPtr.Zero;

            IAudioClient? silentClient = null;
            IAudioRenderClient? silentRenderClient = null;
            IntPtr silentFmtPtr = IntPtr.Zero;

            IAudioClient? secondaryClient = null;
            IAudioRenderClient? secondaryRenderClient = null;
            IntPtr secondaryFmtPtr = IntPtr.Zero;

            AutoResetEvent? renderEvent = null;

            bool loopbackStarted = false;
            bool silentStarted = false;
            bool secondaryStarted = false;

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();

                int hr = enumerator.GetDevice(primaryId, out primaryDevice);
                if (!AudioHResults.IsSuccess(hr) || primaryDevice == null)
                {
                    return new DualOutputStoppedEventArgs(
                        $"Failed to open primary render endpoint (0x{hr:X8}).",
                        WasapiDualOutputInterop.IsDeviceInvalidated(hr),
                        hr,
                        primaryId);
                }

                hr = enumerator.GetDevice(secondaryId, out secondaryDevice);
                if (!AudioHResults.IsSuccess(hr) || secondaryDevice == null)
                {
                    return new DualOutputStoppedEventArgs(
                        $"Failed to open secondary render endpoint (0x{hr:X8}).",
                        WasapiDualOutputInterop.IsDeviceInvalidated(hr),
                        hr,
                        secondaryId);
                }

                Guid iidClient = WasapiDualOutputInterop.IID_IAudioClient;
                Guid iidCapture = WasapiDualOutputInterop.IID_IAudioCaptureClient;
                Guid iidRender = WasapiDualOutputInterop.IID_IAudioRenderClient;

                // 1) Primary Loopback Capture Client (eRender device + AUDCLNT_STREAMFLAGS_LOOPBACK).
                hr = primaryDevice.Activate(ref iidClient, ClsCtx.CLSCTX_ALL, IntPtr.Zero, out object loopObj);
                if (!AudioHResults.IsSuccess(hr) || loopObj is not IAudioClient lClient)
                {
                    return new DualOutputStoppedEventArgs(
                        $"Failed to activate primary loopback client (0x{hr:X8}).",
                        WasapiDualOutputInterop.IsDeviceInvalidated(hr),
                        hr,
                        primaryId);
                }
                loopbackClient = lClient;

                hr = loopbackClient.GetMixFormat(out loopbackFmtPtr);
                if (!AudioHResults.IsSuccess(hr) || !WasapiDualOutputInterop.TryClassifyFormat(loopbackFmtPtr, out WAVEFORMATEX loopFmt, out DualOutputSampleFormat loopSampleFmt))
                {
                    return new DualOutputStoppedEventArgs(
                        $"Unsupported primary mix format (0x{hr:X8}).",
                        WasapiDualOutputInterop.IsDeviceInvalidated(hr),
                        hr,
                        primaryId);
                }

                hr = loopbackClient.Initialize(
                    WasapiDualOutputInterop.AUDCLNT_SHAREMODE_SHARED,
                    WasapiDualOutputInterop.AUDCLNT_STREAMFLAGS_LOOPBACK | WasapiDualOutputInterop.AUDCLNT_STREAMFLAGS_NOPERSIST,
                    LoopbackBufferDurationHns,
                    0,
                    loopbackFmtPtr,
                    IntPtr.Zero);
                if (!AudioHResults.IsSuccess(hr))
                {
                    return new DualOutputStoppedEventArgs(
                        $"Failed to initialize primary loopback client (0x{hr:X8}).",
                        WasapiDualOutputInterop.IsDeviceInvalidated(hr),
                        hr,
                        primaryId);
                }

                hr = loopbackClient.GetService(ref iidCapture, out object capObj);
                if (!AudioHResults.IsSuccess(hr) || capObj is not IAudioCaptureClient cClient)
                {
                    return new DualOutputStoppedEventArgs(
                        $"Failed to get primary IAudioCaptureClient (0x{hr:X8}).",
                        WasapiDualOutputInterop.IsDeviceInvalidated(hr),
                        hr,
                        primaryId);
                }
                captureClient = cClient;

                // 2) Primary Silent Render Client workaround (prevents loopback stall during silence, matching OBS win-wasapi.cpp).
                hr = primaryDevice.Activate(ref iidClient, ClsCtx.CLSCTX_ALL, IntPtr.Zero, out object silentObj);
                if (!AudioHResults.IsSuccess(hr) || silentObj is not IAudioClient sClient)
                {
                    return new DualOutputStoppedEventArgs(
                        $"Failed to activate primary silent render client (0x{hr:X8}).",
                        WasapiDualOutputInterop.IsDeviceInvalidated(hr),
                        hr,
                        primaryId);
                }
                silentClient = sClient;

                hr = silentClient.GetMixFormat(out silentFmtPtr);
                if (!AudioHResults.IsSuccess(hr) || silentFmtPtr == IntPtr.Zero)
                {
                    return new DualOutputStoppedEventArgs(
                        $"Failed to get primary silent render mix format (0x{hr:X8}).",
                        WasapiDualOutputInterop.IsDeviceInvalidated(hr),
                        hr,
                        primaryId);
                }

                hr = silentClient.Initialize(
                    WasapiDualOutputInterop.AUDCLNT_SHAREMODE_SHARED,
                    WasapiDualOutputInterop.AUDCLNT_STREAMFLAGS_NOPERSIST,
                    SilentRenderBufferDurationHns,
                    0,
                    silentFmtPtr,
                    IntPtr.Zero);
                if (!AudioHResults.IsSuccess(hr))
                {
                    return new DualOutputStoppedEventArgs(
                        $"Failed to initialize primary silent render client (0x{hr:X8}).",
                        WasapiDualOutputInterop.IsDeviceInvalidated(hr),
                        hr,
                        primaryId);
                }

                hr = silentClient.GetBufferSize(out uint silentBufferFrames);
                if (!AudioHResults.IsSuccess(hr))
                {
                    return new DualOutputStoppedEventArgs($"Failed to get silent buffer size (0x{hr:X8}).", WasapiDualOutputInterop.IsDeviceInvalidated(hr), hr, primaryId);
                }

                hr = silentClient.GetService(ref iidRender, out object srObj);
                if (!AudioHResults.IsSuccess(hr) || srObj is not IAudioRenderClient srClient)
                {
                    return new DualOutputStoppedEventArgs($"Failed to get primary silent IAudioRenderClient (0x{hr:X8}).", WasapiDualOutputInterop.IsDeviceInvalidated(hr), hr, primaryId);
                }
                silentRenderClient = srClient;

                // Pre-fill silent render buffer with silence before Start().
                if (silentBufferFrames > 0 && AudioHResults.IsSuccess(silentRenderClient.GetBuffer(silentBufferFrames, out _)))
                {
                    silentRenderClient.ReleaseBuffer(silentBufferFrames, WasapiDualOutputInterop.AUDCLNT_BUFFERFLAGS_SILENT);
                }

                // 3) Secondary Render Client (eRender device, event-driven with 10 ms fallback timeout).
                hr = secondaryDevice.Activate(ref iidClient, ClsCtx.CLSCTX_ALL, IntPtr.Zero, out object secObj);
                if (!AudioHResults.IsSuccess(hr) || secObj is not IAudioClient rClient)
                {
                    return new DualOutputStoppedEventArgs(
                        $"Failed to activate secondary render client (0x{hr:X8}).",
                        WasapiDualOutputInterop.IsDeviceInvalidated(hr),
                        hr,
                        secondaryId);
                }
                secondaryClient = rClient;

                hr = secondaryClient.GetMixFormat(out secondaryFmtPtr);
                if (!AudioHResults.IsSuccess(hr) || !WasapiDualOutputInterop.TryClassifyFormat(secondaryFmtPtr, out WAVEFORMATEX secFmt, out DualOutputSampleFormat secSampleFmt))
                {
                    return new DualOutputStoppedEventArgs(
                        $"Unsupported secondary mix format (0x{hr:X8}).",
                        WasapiDualOutputInterop.IsDeviceInvalidated(hr),
                        hr,
                        secondaryId);
                }

                renderEvent = new AutoResetEvent(false);
                bool eventDriven = false;
                hr = secondaryClient.Initialize(
                    WasapiDualOutputInterop.AUDCLNT_SHAREMODE_SHARED,
                    WasapiDualOutputInterop.AUDCLNT_STREAMFLAGS_EVENTCALLBACK | WasapiDualOutputInterop.AUDCLNT_STREAMFLAGS_NOPERSIST,
                    SecondaryRenderBufferDurationHns,
                    0,
                    secondaryFmtPtr,
                    IntPtr.Zero);

                if (AudioHResults.IsSuccess(hr))
                {
                    int evtHr = secondaryClient.SetEventHandle(renderEvent.SafeWaitHandle.DangerousGetHandle());
                    eventDriven = AudioHResults.IsSuccess(evtHr);
                }
                else
                {
                    // Fallback to polling mode for drivers that reject event-callback shared streams.
                    ComHelper.SafeRelease(ref secondaryClient);
                    hr = secondaryDevice.Activate(ref iidClient, ClsCtx.CLSCTX_ALL, IntPtr.Zero, out object secFallbackObj);
                    if (!AudioHResults.IsSuccess(hr) || secFallbackObj is not IAudioClient rFallback)
                    {
                        return new DualOutputStoppedEventArgs(
                            $"Failed to re-activate secondary render client (0x{hr:X8}).",
                            WasapiDualOutputInterop.IsDeviceInvalidated(hr),
                            hr,
                            secondaryId);
                    }
                    secondaryClient = rFallback;
                    hr = secondaryClient.Initialize(
                        WasapiDualOutputInterop.AUDCLNT_SHAREMODE_SHARED,
                        WasapiDualOutputInterop.AUDCLNT_STREAMFLAGS_NOPERSIST,
                        SecondaryRenderBufferDurationHns,
                        0,
                        secondaryFmtPtr,
                        IntPtr.Zero);
                    if (!AudioHResults.IsSuccess(hr))
                    {
                        return new DualOutputStoppedEventArgs(
                            $"Failed to initialize secondary render client (0x{hr:X8}).",
                            WasapiDualOutputInterop.IsDeviceInvalidated(hr),
                            hr,
                            secondaryId);
                    }
                }

                hr = secondaryClient.GetBufferSize(out uint secBufferFrames);
                if (!AudioHResults.IsSuccess(hr) || secBufferFrames == 0)
                {
                    return new DualOutputStoppedEventArgs($"Failed to get secondary buffer size (0x{hr:X8}).", WasapiDualOutputInterop.IsDeviceInvalidated(hr), hr, secondaryId);
                }

                hr = secondaryClient.GetService(ref iidRender, out object sRenderObj);
                if (!AudioHResults.IsSuccess(hr) || sRenderObj is not IAudioRenderClient secRender)
                {
                    return new DualOutputStoppedEventArgs($"Failed to get secondary IAudioRenderClient (0x{hr:X8}).", WasapiDualOutputInterop.IsDeviceInvalidated(hr), hr, secondaryId);
                }
                secondaryRenderClient = secRender;

                // Pre-allocate DSP resampler and scratch buffers (ZERO allocations inside hot loop).
                // Leave resampler in priming mode so real loopback fill reaches TargetFillMs + drain
                // before Secondary begins consuming (eliminates cold-start deficit & -500 ppm ramp).
                var resampler = new AdaptiveDriftResampler(
                    inputSampleRate: (int)loopFmt.nSamplesPerSec,
                    inputChannels: loopFmt.nChannels,
                    outputSampleRate: (int)secFmt.nSamplesPerSec,
                    outputChannels: secFmt.nChannels,
                    syncDelayOffsetMs: syncDelayOffsetMs,
                    secondaryVolume: secondaryVolume);
                _activeResampler = resampler;

                int maxCaptureScratchFrames = Math.Max(4096, (int)(loopFmt.nSamplesPerSec / 10));
                float[] captureScratch = new float[maxCaptureScratchFrames * loopFmt.nChannels];
                float[] renderScratch = new float[(int)secBufferFrames * secFmt.nChannels];
                WaitHandle[] waitHandles = eventDriven ? [cancelEvent, renderEvent] : [cancelEvent];

                // Pre-fill secondary buffer with silence so Start() begins cleanly.
                if (AudioHResults.IsSuccess(secondaryRenderClient.GetBuffer(secBufferFrames, out _)))
                {
                    secondaryRenderClient.ReleaseBuffer(secBufferFrames, WasapiDualOutputInterop.AUDCLNT_BUFFERFLAGS_SILENT);
                }

                // Start Silent Render Client first, then Loopback, then Secondary.
                hr = silentClient.Start();
                if (!AudioHResults.IsSuccess(hr))
                {
                    return new DualOutputStoppedEventArgs($"Failed to start silent render client (0x{hr:X8}).", WasapiDualOutputInterop.IsDeviceInvalidated(hr), hr, primaryId);
                }
                silentStarted = true;

                hr = loopbackClient.Start();
                if (!AudioHResults.IsSuccess(hr))
                {
                    return new DualOutputStoppedEventArgs($"Failed to start primary loopback client (0x{hr:X8}).", WasapiDualOutputInterop.IsDeviceInvalidated(hr), hr, primaryId);
                }
                loopbackStarted = true;

                hr = secondaryClient.Start();
                if (!AudioHResults.IsSuccess(hr))
                {
                    return new DualOutputStoppedEventArgs($"Failed to start secondary render client (0x{hr:X8}).", WasapiDualOutputInterop.IsDeviceInvalidated(hr), hr, secondaryId);
                }
                secondaryStarted = true;

                _state = DualOutputState.Running;

                // Hot audio loop (zero allocations).
                while (!token.IsCancellationRequested)
                {
                    int waitIdx = WaitHandle.WaitAny(waitHandles, WaitTimeoutMs);
                    if (waitIdx == 0 || token.IsCancellationRequested)
                    {
                        break;
                    }

                    // A) Top up Primary Silent Render Client to prevent loopback stall during silence.
                    hr = silentClient.GetCurrentPadding(out uint silentPadding);
                    if (!AudioHResults.IsSuccess(hr))
                    {
                        return new DualOutputStoppedEventArgs($"Silent render padding failed (0x{hr:X8}).", WasapiDualOutputInterop.IsDeviceInvalidated(hr), hr, primaryId);
                    }
                    uint silentAvail = silentBufferFrames > silentPadding ? silentBufferFrames - silentPadding : 0;
                    if (silentAvail > 0)
                    {
                        hr = silentRenderClient.GetBuffer(silentAvail, out _);
                        if (!AudioHResults.IsSuccess(hr))
                        {
                            return new DualOutputStoppedEventArgs($"Silent render GetBuffer failed (0x{hr:X8}).", WasapiDualOutputInterop.IsDeviceInvalidated(hr), hr, primaryId);
                        }
                        hr = silentRenderClient.ReleaseBuffer(silentAvail, WasapiDualOutputInterop.AUDCLNT_BUFFERFLAGS_SILENT);
                        if (!AudioHResults.IsSuccess(hr))
                        {
                            return new DualOutputStoppedEventArgs($"Silent render ReleaseBuffer failed (0x{hr:X8}).", WasapiDualOutputInterop.IsDeviceInvalidated(hr), hr, primaryId);
                        }
                    }

                    // B) Drain all queued packets from Primary Loopback.
                    hr = captureClient.GetNextPacketSize(out uint packetFrames);
                    if (!AudioHResults.IsSuccess(hr))
                    {
                        return new DualOutputStoppedEventArgs($"Loopback GetNextPacketSize failed (0x{hr:X8}).", WasapiDualOutputInterop.IsDeviceInvalidated(hr), hr, primaryId);
                    }

                    while (packetFrames > 0)
                    {
                        hr = captureClient.GetBuffer(out IntPtr capData, out uint framesToRead, out uint flags, out _, out _);
                        if (!AudioHResults.IsSuccess(hr))
                        {
                            return new DualOutputStoppedEventArgs($"Loopback GetBuffer failed (0x{hr:X8}).", WasapiDualOutputInterop.IsDeviceInvalidated(hr), hr, primaryId);
                        }

                        try
                        {
                            if (framesToRead > 0)
                            {
                                if ((flags & WasapiDualOutputInterop.AUDCLNT_BUFFERFLAGS_SILENT) != 0 || capData == IntPtr.Zero)
                                {
                                    resampler.PushSilence((int)framesToRead);
                                }
                                else
                                {
                                    int offsetFrames = 0;
                                    while (offsetFrames < (int)framesToRead)
                                    {
                                        int chunk = Math.Min((int)framesToRead - offsetFrames, maxCaptureScratchFrames);
                                        ConvertFromNativeToFloat(
                                            capData,
                                            offsetFrames,
                                            chunk,
                                            loopFmt.nChannels,
                                            loopFmt.nBlockAlign,
                                            loopSampleFmt,
                                            captureScratch);
                                        resampler.PushInput(captureScratch.AsSpan(0, chunk * loopFmt.nChannels), chunk);
                                        offsetFrames += chunk;
                                    }
                                }
                            }
                        }
                        finally
                        {
                            captureClient.ReleaseBuffer(framesToRead);
                        }

                        hr = captureClient.GetNextPacketSize(out packetFrames);
                        if (!AudioHResults.IsSuccess(hr))
                        {
                            return new DualOutputStoppedEventArgs($"Loopback GetNextPacketSize failed (0x{hr:X8}).", WasapiDualOutputInterop.IsDeviceInvalidated(hr), hr, primaryId);
                        }
                    }

                    // C) Pull resampled audio and write to Secondary Render Client.
                    hr = secondaryClient.GetCurrentPadding(out uint secPadding);
                    if (!AudioHResults.IsSuccess(hr))
                    {
                        return new DualOutputStoppedEventArgs($"Secondary GetCurrentPadding failed (0x{hr:X8}).", WasapiDualOutputInterop.IsDeviceInvalidated(hr), hr, secondaryId);
                    }

                    uint secAvail = secBufferFrames > secPadding ? secBufferFrames - secPadding : 0;
                    if (secAvail > 0)
                    {
                        hr = secondaryRenderClient.GetBuffer(secAvail, out IntPtr renderData);
                        if (!AudioHResults.IsSuccess(hr))
                        {
                            return new DualOutputStoppedEventArgs($"Secondary GetBuffer failed (0x{hr:X8}).", WasapiDualOutputInterop.IsDeviceInvalidated(hr), hr, secondaryId);
                        }

                        try
                        {
                            int framesToWrite = (int)secAvail;
                            int samplesToWrite = framesToWrite * secFmt.nChannels;
                            resampler.PullOutput(renderScratch.AsSpan(0, samplesToWrite), framesToWrite);
                            var dsp = _dspEngine;
                            if (dsp != null && dsp.EqEnabled)
                            {
                                dsp.ProcessOutputInterleaved(renderScratch, framesToWrite);
                            }
                            ConvertFromFloatToNative(
                                renderScratch,
                                framesToWrite,
                                secFmt.nChannels,
                                secFmt.nBlockAlign,
                                secSampleFmt,
                                renderData);
                        }
                        finally
                        {
                            secondaryRenderClient.ReleaseBuffer(secAvail, 0);
                        }
                    }
                }

                return new DualOutputStoppedEventArgs("Stopped cleanly");
            }
            finally
            {
                if (secondaryStarted && secondaryClient != null)
                {
                    try { secondaryClient.Stop(); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                }
                if (loopbackStarted && loopbackClient != null)
                {
                    try { loopbackClient.Stop(); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                }
                if (silentStarted && silentClient != null)
                {
                    try { silentClient.Stop(); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                }

                if (secondaryFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(secondaryFmtPtr);
                if (silentFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(silentFmtPtr);
                if (loopbackFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(loopbackFmtPtr);

                ComHelper.SafeRelease(ref secondaryRenderClient);
                ComHelper.SafeRelease(ref secondaryClient);
                ComHelper.SafeRelease(ref silentRenderClient);
                ComHelper.SafeRelease(ref silentClient);
                ComHelper.SafeRelease(ref captureClient);
                ComHelper.SafeRelease(ref loopbackClient);
                ComHelper.SafeRelease(ref secondaryDevice);
                ComHelper.SafeRelease(ref primaryDevice);
                ComHelper.SafeRelease(ref enumerator);

                ComHelper.SafeDispose(renderEvent);
            }
        }

        private static unsafe void ConvertFromNativeToFloat(
            IntPtr srcPtr,
            int frameOffset,
            int frames,
            int channels,
            int blockAlign,
            DualOutputSampleFormat format,
            float[] dst)
        {
            byte* pBase = (byte*)srcPtr + (frameOffset * blockAlign);
            int totalSamples = frames * channels;

            switch (format)
            {
                case DualOutputSampleFormat.Float32:
                {
                    float* fPtr = (float*)pBase;
                    for (int i = 0; i < totalSamples; i++) dst[i] = fPtr[i];
                    break;
                }
                case DualOutputSampleFormat.Int16:
                {
                    short* sPtr = (short*)pBase;
                    const float inv = 1.0f / 32768.0f;
                    for (int i = 0; i < totalSamples; i++) dst[i] = sPtr[i] * inv;
                    break;
                }
                case DualOutputSampleFormat.Int24:
                {
                    const float inv = 1.0f / 8388608.0f;
                    for (int i = 0; i < totalSamples; i++)
                    {
                        byte* p = pBase + (i * 3);
                        int val = p[0] | (p[1] << 8) | ((sbyte)p[2] << 16);
                        dst[i] = val * inv;
                    }
                    break;
                }
                case DualOutputSampleFormat.Int32:
                {
                    int* iPtr = (int*)pBase;
                    const float inv = 1.0f / 2147483648.0f;
                    for (int i = 0; i < totalSamples; i++) dst[i] = iPtr[i] * inv;
                    break;
                }
            }
        }

        private static unsafe void ConvertFromFloatToNative(
            float[] src,
            int frames,
            int channels,
            int blockAlign,
            DualOutputSampleFormat format,
            IntPtr dstPtr)
        {
            _ = blockAlign;
            byte* pBase = (byte*)dstPtr;
            int totalSamples = frames * channels;

            switch (format)
            {
                case DualOutputSampleFormat.Float32:
                {
                    float* fPtr = (float*)pBase;
                    for (int i = 0; i < totalSamples; i++) fPtr[i] = src[i];
                    break;
                }
                case DualOutputSampleFormat.Int16:
                {
                    short* sPtr = (short*)pBase;
                    for (int i = 0; i < totalSamples; i++)
                    {
                        float s = Math.Clamp(src[i], -1.0f, 1.0f);
                        sPtr[i] = (short)Math.Clamp((int)MathF.Round(s * 32767.0f), short.MinValue, short.MaxValue);
                    }
                    break;
                }
                case DualOutputSampleFormat.Int24:
                {
                    for (int i = 0; i < totalSamples; i++)
                    {
                        float s = Math.Clamp(src[i], -1.0f, 1.0f);
                        int val = Math.Clamp((int)MathF.Round(s * 8388607.0f), -8388608, 8388607);
                        byte* p = pBase + (i * 3);
                        p[0] = (byte)(val & 0xFF);
                        p[1] = (byte)((val >> 8) & 0xFF);
                        p[2] = (byte)((val >> 16) & 0xFF);
                    }
                    break;
                }
                case DualOutputSampleFormat.Int32:
                {
                    int* iPtr = (int*)pBase;
                    for (int i = 0; i < totalSamples; i++)
                    {
                        float s = Math.Clamp(src[i], -1.0f, 1.0f);
                        iPtr[i] = (int)Math.Clamp(Math.Round(s * 2147483647.0), int.MinValue, int.MaxValue);
                    }
                    break;
                }
            }
        }

        private static string? ReadStringProperty(IPropertyStore store, PROPERTYKEY key)
        {
            PROPVARIANT pv = default;
            try
            {
                if (AudioHResults.IsSuccess(store.GetValue(ref key, out pv)))
                {
                    return pv.GetString();
                }
            }
            catch
            {
                // Ignore property read errors on individual endpoints.
            }
            finally
            {
                Ole32.PropVariantClear(ref pv);
            }
            return null;
        }

        private void RaiseStopped(DualOutputStoppedEventArgs args)
        {
            try
            {
                Stopped?.Invoke(this, args);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[DualOutput] Stopped subscriber error", ex);
            }
        }
    }
}
