using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public sealed class AudioDeviceService : IAudioDeviceService, IMMNotificationClient
    {
        public static readonly Guid QasUiEventContext = new("7B4E6D20-9C41-4F7D-8B6A-3E1F2A8C9D01");

        private readonly SettingsManager _settingsManager;
        private readonly IDeviceHijackGuard _hijackGuard;
        private readonly IBluetoothBatteryService? _batteryService;
        private readonly object _enumeratorLock = new();
        private IMMDeviceEnumerator? _enumerator;
        private readonly ConcurrentDictionary<string, VolumeCallbackWrapper> _volumeCallbacks = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, IAudioMeterInformation> _endpointMeters = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, int> _peakConsumerCounts = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, AudioFormatInfo?> _formatCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, (float Volume, bool IsMuted)> _lastKnownVolume = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, string> _deviceNameCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<EDataFlow, IReadOnlyList<AudioDeviceInfo>> _cachedDevices = new();
        private readonly object _deviceTrackerLock = new();
        private string? _lastUserPlaybackDeviceId;
        private string? _lastUserCaptureDeviceId;
        private string? _lastUserNonBluetoothCaptureDeviceId;
        // Unbounded command channel: writes, switches, and COM disposals are NEVER dropped (H-2).
        private readonly Channel<Action> _commandChannel = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions { SingleReader = true });
        // Bounded read channel: speculative reads, meter activation, and format lookups may drop oldest under pressure.
        // Dropped items invoke their optional callback so awaited callers (e.g. GetDeviceFormatAsync) never hang forever.
        private readonly Channel<(Action Work, Action? OnDropped)> _readChannel = Channel.CreateBounded<(Action Work, Action? OnDropped)>(
            new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            static dropped => dropped.OnDropped?.Invoke());
        private readonly ConcurrentDictionary<string, float> _peakCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, float> _stereoBalanceCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly ManualResetEventSlim _peakActiveSignal = new(false);
        private int _totalPeakConsumers;
        private int _metersVersion;
        private readonly object _rescanLock = new();
        private readonly TrailingDebouncer _refreshDebouncer;
        private readonly CancellationTokenSource _globalCts = new();
        private readonly object _initLock = new();
        private Task? _initTask;
        private Task? _bgCommandTask;
        private Task? _bgReadTask;
        private Task? _bgPeakTask;
        private volatile bool _disposed;

        public event EventHandler? DevicesChanged;
        public event EventHandler<(string DeviceId, float Volume, bool IsMuted)>? DeviceVolumeChanged;
        public event EventHandler<(string DeviceId, ERole Role)>? DefaultDeviceChanged;
        public event EventHandler<(string Operation, string DeviceId, int HResult)>? DeviceOperationFailed;

        public AudioDeviceService(SettingsManager? settingsManager = null, IDeviceHijackGuard? hijackGuard = null, IBluetoothBatteryService? batteryService = null)
        {
            _settingsManager = settingsManager ?? new SettingsManager();
            _hijackGuard = hijackGuard ?? new DeviceHijackGuard(_settingsManager, this);
            _batteryService = batteryService;
            if (_batteryService != null)
            {
                _batteryService.BatteryLevelChanged += OnBatteryLevelChanged;
            }

            _refreshDebouncer = new TrailingDebouncer(EnqueueRefreshWork, quietPeriodMs: 150, maxLatencyMs: 400);
            _bgCommandTask = Task.Run(BackgroundCommandLoop);
            _bgReadTask = Task.Run(BackgroundReadLoop);
            _bgPeakTask = Task.Run(BackgroundPeakLoop);

            // Start async MTA initialization immediately without blocking the caller/UI thread (H-2).
            _ = InitializeAsync();
        }

        private void OnBatteryLevelChanged(object? sender, (string DeviceName, int BatteryPercent) e) => RaiseDevicesChanged();

        public Task InitializeAsync()
        {
            lock (_initLock)
            {
                if (_initTask != null) return _initTask;
                _initTask = Task.Run(InitializeMtaInternal);
                return _initTask;
            }
        }

        private void InitializeMtaInternal()
        {
            if (_disposed) return;
            try
            {
                var enumerator = EnsureEnumerator();
                if (enumerator == null) return;

                InitializeDefaultDeviceTrackers();

                var renderRes = EnumerateActiveDevicesDirect(EDataFlow.eRender);
                ApplyEnumerationResult(EDataFlow.eRender, renderRes);

                var captureRes = EnumerateActiveDevicesDirect(EDataFlow.eCapture);
                ApplyEnumerationResult(EDataFlow.eCapture, captureRes);

                RaiseDevicesChanged();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDeviceService] InitializeMtaInternal failed", ex);
            }
        }

        private IMMDeviceEnumerator? EnsureEnumerator()
        {
            if (_disposed) return null;
            lock (_enumeratorLock)
            {
                if (_enumerator != null) return _enumerator;
                try
                {
                    var created = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                    created.RegisterEndpointNotificationCallback(this);
                    _enumerator = created;
                    return _enumerator;
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogError("[AudioDeviceService] Failed to create MMDeviceEnumerator", ex);
                    return null;
                }
            }
        }

        /// <summary>Ref-counted peak monitoring: wakes BackgroundPeakLoop when count > 0 and releases COM meters when count == 0 (C-1/H-2).</summary>
        public void StartEndpointPeakMonitoring(string deviceId)
        {
            if (_disposed || string.IsNullOrEmpty(deviceId)) return;
            int deviceCount = _peakConsumerCounts.AddOrUpdate(deviceId, 1, (_, c) => c + 1);
            int total = Interlocked.Increment(ref _totalPeakConsumers);
            if (total > 0)
            {
                _peakActiveSignal.Set();
            }
            if (deviceCount == 1 && !_endpointMeters.ContainsKey(deviceId))
            {
                _readChannel.Writer.TryWrite((() => EnsureMeterRegistered(deviceId), null));
            }
        }

        public void StopEndpointPeakMonitoring(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return;
            bool decremented = false;
            int remaining = _peakConsumerCounts.AddOrUpdate(
                deviceId,
                0,
                (_, c) =>
                {
                    if (c > 0)
                    {
                        decremented = true;
                        return c - 1;
                    }
                    return 0;
                });
            if (remaining <= 0)
            {
                _peakConsumerCounts.TryRemove(deviceId, out _);
                _peakCache.TryRemove(deviceId, out _);
                if (_endpointMeters.TryRemove(deviceId, out var meter))
                {
                    Interlocked.Increment(ref _metersVersion);
                    _commandChannel.Writer.TryWrite(() => ComHelper.SafeRelease(meter));
                }
            }

            if (decremented && Interlocked.Decrement(ref _totalPeakConsumers) <= 0)
            {
                Interlocked.Exchange(ref _totalPeakConsumers, 0);
                try { _peakActiveSignal.Reset(); } catch (ObjectDisposedException) { }
            }
        }

        /// <summary>Zero-alloc batch read of cached endpoint peak levels matching <paramref name="deviceIds"/> into <paramref name="peaks"/>.</summary>
        public int CopyPeakSnapshot(IReadOnlyList<string> deviceIds, Span<float> peaks)
        {
            if (deviceIds == null || peaks.IsEmpty) return 0;
            int count = Math.Min(deviceIds.Count, peaks.Length);
            for (int i = 0; i < count; i++)
            {
                string id = deviceIds[i];
                peaks[i] = !string.IsNullOrEmpty(id) && _peakCache.TryGetValue(id, out float peak) ? peak : 0f;
            }
            return count;
        }

        /// <summary>Lazy read of PKEY_AudioEngine_DeviceFormat (WAVEFORMATEX/EXTENSIBLE) via _readChannel, cached per device (F-3).</summary>
        public async Task<AudioFormatInfo?> GetDeviceFormatAsync(string deviceId, CancellationToken ct = default)
        {
            if (_disposed || string.IsNullOrWhiteSpace(deviceId))
                return null;

            if (_formatCache.TryGetValue(deviceId, out var cached))
                return cached;

            var tcs = new TaskCompletionSource<AudioFormatInfo?>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            CancellationTokenRegistration disposeReg = default;
            try
            {
                disposeReg = _globalCts.Token.Register(() => tcs.TrySetResult(null));
            }
            catch (ObjectDisposedException)
            {
                return null;
            }

            using (disposeReg)
            {
                bool written = _readChannel.Writer.TryWrite((() =>
                {
                    if (ct.IsCancellationRequested || _disposed)
                    {
                        tcs.TrySetResult(null);
                        return;
                    }

                    try
                    {
                        var parsed = ReadDeviceFormatDirect(deviceId);
                        _formatCache[deviceId] = parsed;
                        tcs.TrySetResult(parsed);
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogSwallowed(ex);
                        tcs.TrySetResult(null);
                    }
                }, () => tcs.TrySetResult(null)));

                if (!written)
                    return null;

                return await tcs.Task.ConfigureAwait(false);
            }
        }

        private AudioFormatInfo? ReadDeviceFormatDirect(string deviceId)
        {
            var enumerator = EnsureEnumerator();
            if (enumerator == null) return null;

            IMMDevice? device = null;
            IPropertyStore? store = null;
            try
            {
                if (enumerator.GetDevice(deviceId, out device) != 0 || device == null) return null;
                if (device.OpenPropertyStore(StorageAccessMode.STGM_READ, out store) != 0 || store == null) return null;

                PROPERTYKEY key = PropertyKeys.PKEY_AudioEngine_DeviceFormat;
                if (store.GetValue(ref key, out var pv) == 0)
                {
                    try
                    {
                        byte[]? blob = pv.GetBlob();
                        if (blob != null)
                        {
                            return AudioFormatParser.ParseWaveFormatEx(blob);
                        }
                    }
                    finally
                    {
                        Ole32.PropVariantClear(ref pv);
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
            finally
            {
                ComHelper.SafeRelease(ref store);
                ComHelper.SafeRelease(ref device);
            }

            return null;
        }

        /// <summary>
        /// Live peak level (0..1) of an endpoint from its IAudioMeterInformation. Reads on STA return cached value
        /// instantly (O(1)) without blocking the UI thread on COM calls.
        /// </summary>
        public float GetDevicePeak(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return 0f;
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                if (_totalPeakConsumers > 0 && !_endpointMeters.ContainsKey(deviceId))
                {
                    _readChannel.Writer.TryWrite((() => EnsureMeterRegistered(deviceId), null));
                }
                return _peakCache.TryGetValue(deviceId, out var peak) ? peak : 0f;
            }
            return GetDevicePeakDirect(deviceId);
        }

        private float GetDevicePeakDirect(string deviceId)
        {
            try
            {
                if (!_endpointMeters.TryGetValue(deviceId, out var meter))
                {
                    var enumerator = EnsureEnumerator();
                    if (enumerator == null || enumerator.GetDevice(deviceId, out var device) != 0 || device == null) return 0f;
                    try
                    {
                        Guid iid = typeof(IAudioMeterInformation).GUID;
                        int hr = device.Activate(ref iid, ClsCtx.CLSCTX_ALL, IntPtr.Zero, out object meterObj);
                        if (!AudioHResults.IsSuccess(hr) || meterObj is not IAudioMeterInformation activated) return 0f;
                        if (_endpointMeters.TryAdd(deviceId, activated))
                        {
                            Interlocked.Increment(ref _metersVersion);
                            meter = activated;
                        }
                        else
                        {
                            // Race loss: release the duplicate COM RCW immediately (H-2)
                            ComHelper.SafeRelease(activated);
                            if (!_endpointMeters.TryGetValue(deviceId, out meter)) return 0f;
                        }
                    }
                    finally
                    {
                        ComHelper.SafeRelease(device);
                    }
                }

                return meter.GetPeakValue(out float peak) == 0 ? Math.Clamp(peak, 0f, 1f) : 0f;
            }
            catch (Exception ex)
            {
                if (_endpointMeters.TryRemove(deviceId, out var stale))
                {
                    Interlocked.Increment(ref _metersVersion);
                    ComHelper.SafeRelease(stale);
                }
                _peakCache.TryRemove(deviceId, out _);
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return 0f;
            }
        }

        private void EnsureMeterRegistered(string deviceId)
        {
            if (_disposed || string.IsNullOrEmpty(deviceId) || _endpointMeters.ContainsKey(deviceId)) return;
            try
            {
                var enumerator = EnsureEnumerator();
                if (enumerator == null || enumerator.GetDevice(deviceId, out var device) != 0 || device == null) return;
                try
                {
                    Guid iid = typeof(IAudioMeterInformation).GUID;
                    int hr = device.Activate(ref iid, ClsCtx.CLSCTX_ALL, IntPtr.Zero, out object meterObj);
                    if (AudioHResults.IsSuccess(hr) && meterObj is IAudioMeterInformation activated)
                    {
                        if (_endpointMeters.TryAdd(deviceId, activated))
                        {
                            Interlocked.Increment(ref _metersVersion);
                        }
                        else
                        {
                            ComHelper.SafeRelease(activated);
                        }
                    }
                }
                finally
                {
                    ComHelper.SafeRelease(device);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private async Task BackgroundPeakLoop()
        {
            var ct = _globalCts.Token;
            var meterSnapshot = new List<KeyValuePair<string, IAudioMeterInformation>>(8);
            int seenMetersVersion = -1;

            while (!ct.IsCancellationRequested && !_disposed)
            {
                try
                {
                    // Sleep with 0% CPU when no UI/service has active peak monitoring (C-1)
                    _peakActiveSignal.Wait(ct);

                    await Task.Delay(33, ct).ConfigureAwait(false); // ~30fps only while active
                    if (ct.IsCancellationRequested || _disposed || Volatile.Read(ref _totalPeakConsumers) <= 0)
                        continue;

                    int currentVersion = Volatile.Read(ref _metersVersion);
                    if (currentVersion != seenMetersVersion)
                    {
                        meterSnapshot.Clear();
                        foreach (var entry in _endpointMeters)
                        {
                            meterSnapshot.Add(entry);
                        }
                        seenMetersVersion = currentVersion;
                    }

                    for (int i = 0; i < meterSnapshot.Count; i++)
                    {
                        if (ct.IsCancellationRequested || _disposed) break;
                        var kvp = meterSnapshot[i];
                        try
                        {
                            if (kvp.Value.GetPeakValue(out float peak) == 0)
                                _peakCache[kvp.Key] = Math.Clamp(peak, 0f, 1f);
                        }
                        catch
                        {
                            _peakCache.TryRemove(kvp.Key, out _);
                            if (_endpointMeters.TryRemove(kvp.Key, out var stale))
                            {
                                Interlocked.Increment(ref _metersVersion);
                                ComHelper.SafeRelease(stale);
                            }
                        }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
        }

        private async Task BackgroundCommandLoop()
        {
            var ct = _globalCts.Token;
            try
            {
                while (await _commandChannel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
                {
                    while (_commandChannel.Reader.TryRead(out var work))
                    {
                        if (ct.IsCancellationRequested) return;
                        try
                        {
                            work();
                        }
                        catch (OperationCanceledException) { return; }
                        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private async Task BackgroundReadLoop()
        {
            var ct = _globalCts.Token;
            try
            {
                while (await _readChannel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
                {
                    while (_readChannel.Reader.TryRead(out var item))
                    {
                        if (ct.IsCancellationRequested)
                        {
                            item.OnDropped?.Invoke();
                            return;
                        }
                        try
                        {
                            item.Work();
                        }
                        catch (OperationCanceledException) { return; }
                        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private void EnsureVolumeCallbackRegistered(IMMDevice device, string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId) || _volumeCallbacks.ContainsKey(deviceId)) return;

            try
            {
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                int hr = device.Activate(ref iid, ClsCtx.CLSCTX_ALL, IntPtr.Zero, out object epVolObj);
                if (AudioHResults.IsSuccess(hr) && epVolObj != null)
                {
                    var epVol = (IAudioEndpointVolume)epVolObj;
                    var wrapper = new VolumeCallbackWrapper(deviceId, epVol, this);
                    if (!_volumeCallbacks.TryAdd(deviceId, wrapper))
                    {
                        wrapper.Dispose();
                    }
                }
            }
            catch (System.Exception swallowedEx8)
            {
                QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx8);
                // Device might not support endpoint volume or is being initialized
            }
        }

        private void EnsureVolumeCallbackRegistered(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId) || _volumeCallbacks.ContainsKey(deviceId)) return;

            try
            {
                var enumerator = EnsureEnumerator();
                if (enumerator == null) return;
                int hr = enumerator.GetDevice(deviceId, out var device);
                if (AudioHResults.IsSuccess(hr) && device != null)
                {
                    try
                    {
                        EnsureVolumeCallbackRegistered(device, deviceId);
                    }
                    finally
                    {
                        ComHelper.SafeRelease(device);
                    }
                }
            }
            catch (System.Exception swallowedEx1) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx1); }
        }

        private void InitializeDefaultDeviceTrackers()
        {
            try
            {
                var enumerator = EnsureEnumerator();
                if (enumerator == null) return;

                if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out var renderDev) == 0 && renderDev != null)
                {
                    try
                    {
                        if (renderDev.GetId(out string id) == 0)
                        {
                            lock (_deviceTrackerLock) { _lastUserPlaybackDeviceId = id; }
                            EnsureVolumeCallbackRegistered(renderDev, id);
                            ExtractDeviceFriendlyName(renderDev, id);
                        }
                    }
                    finally
                    {
                        ComHelper.SafeRelease(renderDev);
                    }
                }

                if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, ERole.eCommunications, out var captureDev) == 0 && captureDev != null)
                {
                    try
                    {
                        if (captureDev.GetId(out string id) == 0)
                        {
                            string name = ExtractDeviceFriendlyName(captureDev, id);
                            lock (_deviceTrackerLock)
                            {
                                _lastUserCaptureDeviceId = id;
                                if (!_hijackGuard.IsBluetoothDevice(id, name))
                                {
                                    _lastUserNonBluetoothCaptureDeviceId = id;
                                }
                            }
                            EnsureVolumeCallbackRegistered(captureDev, id);
                        }
                    }
                    finally
                    {
                        ComHelper.SafeRelease(captureDev);
                    }
                }
            }
            catch (System.Exception swallowedEx9)
            {
                QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx9);
            }
        }

        public IReadOnlyList<AudioDeviceInfo> GetActiveDevices(EDataFlow dataFlow)
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                QueueBackgroundRefresh();
                return _cachedDevices.TryGetValue(dataFlow, out var cached) ? cached : Array.Empty<AudioDeviceInfo>();
            }
            var res = EnumerateActiveDevicesDirect(dataFlow);
            ApplyEnumerationResult(dataFlow, res);
            return _cachedDevices.TryGetValue(dataFlow, out var current) ? current : Array.Empty<AudioDeviceInfo>();
        }

        private void QueueBackgroundRefresh()
        {
            if (_disposed) return;
            _refreshDebouncer.Trigger();
        }

        private void EnqueueRefreshWork()
        {
            if (_disposed) return;
            _readChannel.Writer.TryWrite((() =>
            {
                if (_disposed) return;
                try
                {
                    bool renderChanged = ApplyEnumerationResult(EDataFlow.eRender, EnumerateActiveDevicesDirect(EDataFlow.eRender));
                    bool captureChanged = ApplyEnumerationResult(EDataFlow.eCapture, EnumerateActiveDevicesDirect(EDataFlow.eCapture));
                    if (renderChanged || captureChanged)
                    {
                        RaiseDevicesChanged();
                    }
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }, null));
        }

        /// <summary>
        /// C-2: Updates cache whenever Succeeded == true (including Count == 0!), preserves cache on COM error,
        /// and returns true only when the device ID set or default flags actually changed.
        /// </summary>
        public bool ApplyEnumerationResult(EDataFlow flow, DeviceEnumResult result)
        {
            if (!result.Succeeded) return false;

            _cachedDevices.TryGetValue(flow, out var previous);
            _cachedDevices[flow] = result.Devices;

            if (previous == null) return true;
            if (previous.Count != result.Devices.Count) return true;

            var prevMap = previous.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var d in result.Devices)
            {
                if (!prevMap.TryGetValue(d.Id, out var old)) return true;
                if (old.IsDefaultConsole != d.IsDefaultConsole ||
                    old.IsDefaultCommunications != d.IsDefaultCommunications ||
                    old.IsHidden != d.IsHidden ||
                    !string.Equals(old.DisplayName, d.DisplayName, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private DeviceEnumResult EnumerateActiveDevicesDirect(EDataFlow dataFlow)
        {
            var result = new List<AudioDeviceInfo>();
            var enumerator = EnsureEnumerator();
            if (enumerator == null)
            {
                return new DeviceEnumResult(Array.Empty<AudioDeviceInfo>(), false, AudioHResults.E_FAIL);
            }

            try
            {
                int hr = enumerator.EnumAudioEndpoints(dataFlow, DeviceState.Active, out var collection);
                if (!AudioHResults.IsSuccess(hr) || collection == null)
                {
                    return new DeviceEnumResult(Array.Empty<AudioDeviceInfo>(), false, hr);
                }

                string? defaultConsoleId = GetDefaultDeviceId(dataFlow, ERole.eConsole);
                string? defaultCommsId = GetDefaultDeviceId(dataFlow, ERole.eCommunications);
                var settings = _settingsManager.CurrentSettings;

                try
                {
                    hr = collection.GetCount(out uint count);
                    if (!AudioHResults.IsSuccess(hr))
                    {
                        return new DeviceEnumResult(Array.Empty<AudioDeviceInfo>(), false, hr);
                    }

                    var rawList = new List<(string Id, string Name, EDataFlow Flow, DeviceState State, bool IsDefConsole, bool IsDefComms, float Volume, bool IsMuted, bool IsBluetooth, string? InstanceId, string? InterfaceName, string? DeviceDesc)>();

                    for (uint i = 0; i < count; i++)
                    {
                        hr = collection.Item(i, out var device);
                        if (!AudioHResults.IsSuccess(hr) || device == null) continue;

                        try
                        {
                            if (device.GetId(out string devId) != 0 || string.IsNullOrEmpty(devId))
                                continue;

                            EnsureVolumeCallbackRegistered(device, devId);

                            device.GetState(out var state);
                            string friendlyName = ExtractDeviceFriendlyName(device, devId);

                            string? instanceId = null;
                            string? enumeratorName = null;
                            string? interfaceName = null;
                            string? deviceDesc = null;
                            try
                            {
                                if (device.OpenPropertyStore(StorageAccessMode.STGM_READ, out var store) == 0 && store != null)
                                {
                                    try
                                    {
                                        PROPERTYKEY instanceKey = PropertyKeys.PKEY_Device_InstanceId;
                                        if (store.GetValue(ref instanceKey, out var pvInstance) == 0)
                                        {
                                            try { instanceId = pvInstance.GetString(); }
                                            finally { Ole32.PropVariantClear(ref pvInstance); }
                                        }

                                        PROPERTYKEY enumKey = PropertyKeys.PKEY_Device_EnumeratorName;
                                        if (store.GetValue(ref enumKey, out var pvEnum) == 0)
                                        {
                                            try { enumeratorName = pvEnum.GetString(); }
                                            finally { Ole32.PropVariantClear(ref pvEnum); }
                                        }

                                        PROPERTYKEY ifaceKey = PropertyKeys.PKEY_DeviceInterface_FriendlyName;
                                        if (store.GetValue(ref ifaceKey, out var pvIface) == 0)
                                        {
                                            try { interfaceName = pvIface.GetString(); }
                                            finally { Ole32.PropVariantClear(ref pvIface); }
                                        }

                                        PROPERTYKEY descKey = PropertyKeys.PKEY_Device_DeviceDesc;
                                        if (store.GetValue(ref descKey, out var pvDesc) == 0)
                                        {
                                            try { deviceDesc = pvDesc.GetString(); }
                                            finally { Ole32.PropVariantClear(ref pvDesc); }
                                        }
                                    }
                                    finally
                                    {
                                        ComHelper.SafeRelease(store);
                                    }
                                }
                            }
                            catch (System.Exception swallowedEx2) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx2); }

                            bool isBluetooth = _hijackGuard.IsBluetoothDevice(devId, friendlyName, instanceId, enumeratorName);

                            GetDeviceVolumeAndMute(devId, device, out float masterVolume, out bool isMuted);

                            bool isConsole = string.Equals(devId, defaultConsoleId, StringComparison.OrdinalIgnoreCase);
                            bool isComms = string.Equals(devId, defaultCommsId, StringComparison.OrdinalIgnoreCase);

                            rawList.Add((devId, friendlyName, dataFlow, state, isConsole, isComms, masterVolume, isMuted, isBluetooth, instanceId, interfaceName, deviceDesc));
                        }
                        finally
                        {
                            ComHelper.SafeRelease(device);
                        }
                    }

                    // H-9: Apply CustomAlias FIRST, then disambiguate duplicate display names with (1)/(2).
                    var baseLabels = new List<(string BaseLabel, DeviceMetadata? Meta, (string Id, string Name, EDataFlow Flow, DeviceState State, bool IsDefConsole, bool IsDefComms, float Volume, bool IsMuted, bool IsBluetooth, string? InstanceId, string? InterfaceName, string? DeviceDesc) Item)>(rawList.Count);
                    foreach (var item in rawList)
                    {
                        settings.Devices.DeviceMetadata.TryGetValue(item.Id, out var meta);
                        string baseLabel = !string.IsNullOrWhiteSpace(meta?.CustomAlias) ? meta!.CustomAlias : item.Name;
                        baseLabels.Add((baseLabel, meta, item));
                    }

                    var labelCounts = baseLabels.GroupBy(x => x.BaseLabel, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
                    var labelTracker = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                    foreach (var entry in baseLabels)
                    {
                        var item = entry.Item;
                        var meta = entry.Meta;
                        bool isHidden = settings.Devices.HiddenDeviceIds.Contains(item.Id);

                        string displayName;
                        if (labelCounts.TryGetValue(entry.BaseLabel, out int cnt) && cnt > 1)
                        {
                            int currentIdx = labelTracker.GetValueOrDefault(entry.BaseLabel, 0) + 1;
                            labelTracker[entry.BaseLabel] = currentIdx;
                            displayName = $"{entry.BaseLabel} ({currentIdx})";
                        }
                        else
                        {
                            displayName = entry.BaseLabel;
                        }

                        string customIcon = !string.IsNullOrWhiteSpace(meta?.CustomIcon)
                            ? meta.CustomIcon
                            : (item.Flow == EDataFlow.eCapture ? "Microphone" : "Speaker");

                        int? batteryLevel = item.IsBluetooth ? _batteryService?.GetCachedBatteryLevel(item.Name) : null;

                        result.Add(new AudioDeviceInfo(
                            Id: item.Id,
                            Name: item.Name,
                            DisplayName: displayName,
                            DataFlow: item.Flow,
                            State: item.State,
                            IsDefaultConsole: item.IsDefConsole,
                            IsDefaultCommunications: item.IsDefComms,
                            MasterVolume: item.Volume,
                            IsMuted: item.IsMuted,
                            IsHidden: isHidden,
                            CustomAlias: meta?.CustomAlias,
                            CustomIcon: customIcon,
                            IsBluetooth: item.IsBluetooth,
                            InstanceId: item.InstanceId,
                            BatteryLevelPercent: batteryLevel,
                            InterfaceName: item.InterfaceName,
                            DeviceDescription: item.DeviceDesc
                        ));
                    }
                }
                finally
                {
                    ComHelper.SafeRelease(collection);
                }

                return new DeviceEnumResult(result, true, AudioHResults.S_OK);
            }
            catch (COMException comEx)
            {
                DiagnosticLogger.Instance.LogError($"AudioDeviceService: EnumerateActiveDevices COM error (hr=0x{comEx.HResult:X8}) for {dataFlow}", comEx);
                return new DeviceEnumResult(Array.Empty<AudioDeviceInfo>(), false, comEx.HResult);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError($"AudioDeviceService: EnumerateActiveDevices error for {dataFlow}", ex);
                return new DeviceEnumResult(Array.Empty<AudioDeviceInfo>(), false, ex.HResult);
            }
        }

        public AudioDeviceInfo? GetDefaultDevice(EDataFlow dataFlow, ERole role = ERole.eMultimedia)
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                var cachedList = GetActiveDevices(dataFlow);
                if (role == ERole.eCommunications)
                {
                    var comms = cachedList.FirstOrDefault(d => d.IsDefaultCommunications);
                    if (comms != null) return comms;
                }
                return cachedList.FirstOrDefault(d => d.IsDefaultConsole) ?? cachedList.FirstOrDefault();
            }

            string? defId = GetDefaultDeviceId(dataFlow, role);
            if (string.IsNullOrEmpty(defId)) return null;

            var activeList = GetActiveDevices(dataFlow);
            return activeList.FirstOrDefault(d => string.Equals(d.Id, defId, StringComparison.OrdinalIgnoreCase));
        }

        private string? GetDefaultDeviceId(EDataFlow dataFlow, ERole role)
        {
            var enumerator = EnsureEnumerator();
            if (enumerator == null) return null;

            int hr = enumerator.GetDefaultAudioEndpoint(dataFlow, role, out var dev);
            if (!AudioHResults.IsSuccess(hr) || dev == null) return null;

            try
            {
                if (dev.GetId(out string id) == 0)
                {
                    return id;
                }
            }
            catch (System.Exception swallowedEx10)
            {
                QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx10);
            }
            finally
            {
                ComHelper.SafeRelease(dev);
            }
            return null;
        }

        private long _lastDefaultSetTicks;

        public DateTime LastDefaultSetByAppUtc => new(System.Threading.Interlocked.Read(ref _lastDefaultSetTicks), DateTimeKind.Utc);

        /// <summary>
        /// H-3 &amp; H-10: Atomically switches default device roles on a single PolicyConfigClient with snapshot rollback.
        /// Fires DefaultDeviceChanged/DevicesChanged ONLY after COM succeeds; fires DeviceOperationFailed on failure.
        /// </summary>
        public Task<DeviceSwitchResult> SetDefaultDeviceRolesAsync(string deviceId, EDataFlow flow, bool linkCommunications = true)
        {
            if (string.IsNullOrWhiteSpace(deviceId))
                return Task.FromResult(new DeviceSwitchResult(false, null, AudioHResults.E_INVALIDARG, false));

            if (_disposed)
                return Task.FromResult(new DeviceSwitchResult(false, null, AudioHResults.E_FAIL, false));

            var tcs = new TaskCompletionSource<DeviceSwitchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _commandChannel.Writer.TryWrite(() =>
            {
                var result = ExecuteAtomicRoleSwitch(deviceId, flow, linkCommunications);
                tcs.TrySetResult(result);
            });
            return tcs.Task;
        }

        private DeviceSwitchResult ExecuteAtomicRoleSwitch(string deviceId, EDataFlow flow, bool linkCommunications)
        {
            Interlocked.Exchange(ref _lastDefaultSetTicks, DateTime.UtcNow.Ticks);

            var targetRoles = flow == EDataFlow.eRender
                ? (linkCommunications
                    ? new[] { ERole.eConsole, ERole.eMultimedia, ERole.eCommunications }
                    : new[] { ERole.eConsole, ERole.eMultimedia })
                : new[] { ERole.eCommunications, ERole.eConsole };

            var previousIds = new Dictionary<ERole, string?>();
            foreach (var r in targetRoles)
            {
                previousIds[r] = GetDefaultDeviceId(flow, r);
            }

            IPolicyConfig? policyConfig = null;
            var appliedRoles = new List<ERole>();
            try
            {
                var client = new PolicyConfigClient();
                policyConfig = client as IPolicyConfig;
                if (policyConfig == null)
                {
                    RaiseDeviceOperationFailed("SetDefaultDevice", deviceId, AudioHResults.E_NOINTERFACE);
                    return new DeviceSwitchResult(false, targetRoles[0], AudioHResults.E_NOINTERFACE, false);
                }

                foreach (var r in targetRoles)
                {
                    int hr = policyConfig.SetDefaultEndpoint(deviceId, r);
                    if (hr < 0)
                    {
                        DiagnosticLogger.Instance.LogWarning($"[AudioDeviceService] SetDefaultEndpoint({r}) failed 0x{hr:X8} for {deviceId}; rolling back {appliedRoles.Count} role(s).");
                        bool rolledBack = true;
                        for (int i = appliedRoles.Count - 1; i >= 0; i--)
                        {
                            var prevRole = appliedRoles[i];
                            if (previousIds.TryGetValue(prevRole, out var prevId) && !string.IsNullOrEmpty(prevId))
                            {
                                int rbHr = policyConfig.SetDefaultEndpoint(prevId, prevRole);
                                if (rbHr < 0) rolledBack = false;
                            }
                        }
                        RaiseDeviceOperationFailed("SetDefaultDevice", deviceId, hr);
                        return new DeviceSwitchResult(false, r, hr, rolledBack && appliedRoles.Count > 0);
                    }
                    appliedRoles.Add(r);
                }
            }
            catch (COMException comEx)
            {
                DiagnosticLogger.Instance.LogError($"[AudioDeviceService] Atomic role switch COM error (hr=0x{comEx.HResult:X8})", comEx);
                RaiseDeviceOperationFailed("SetDefaultDevice", deviceId, comEx.HResult);
                return new DeviceSwitchResult(false, null, comEx.HResult, false);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDeviceService] Atomic role switch error", ex);
                RaiseDeviceOperationFailed("SetDefaultDevice", deviceId, ex.HResult);
                return new DeviceSwitchResult(false, null, ex.HResult, false);
            }
            finally
            {
                ComHelper.SafeRelease(ref policyConfig);
            }

            // Update preferred tracking & fire events ONLY after COM succeeded (H-3/H-10)
            if (flow == EDataFlow.eRender)
            {
                lock (_deviceTrackerLock) { _lastUserPlaybackDeviceId = deviceId; }
            }
            else
            {
                string friendly = GetFriendlyName(deviceId);
                lock (_deviceTrackerLock)
                {
                    _lastUserCaptureDeviceId = deviceId;
                    if (!_hijackGuard.IsBluetoothDevice(deviceId, friendly))
                    {
                        _lastUserNonBluetoothCaptureDeviceId = deviceId;
                    }
                }
            }

            RaiseDefaultDeviceChanged(deviceId, targetRoles[0]);
            QueueBackgroundRefresh();
            return new DeviceSwitchResult(true, null, AudioHResults.S_OK, false);
        }

        public void SetDefaultDevice(string deviceId, ERole role = ERole.eMultimedia)
        {
            Interlocked.Exchange(ref _lastDefaultSetTicks, DateTime.UtcNow.Ticks);
            if (string.IsNullOrWhiteSpace(deviceId))
                throw new ArgumentException("Device ID cannot be null or empty.", nameof(deviceId));

            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                _commandChannel.Writer.TryWrite(() => SetDefaultDeviceInternal(deviceId, role));
                return;
            }

            SetDefaultDeviceInternal(deviceId, role);
        }

        private void SetDefaultDeviceInternal(string deviceId, ERole role)
        {
            try
            {
                var client = new PolicyConfigClient();
                if (client is not IPolicyConfig policyConfig) return;

                try
                {
                    int hr;
                    if (role == ERole.eMultimedia)
                    {
                        hr = policyConfig.SetDefaultEndpoint(deviceId, ERole.eConsole);
                        if (hr < 0)
                        {
                            RaiseDeviceOperationFailed("SetDefaultDevice", deviceId, hr);
                            return;
                        }
                        hr = policyConfig.SetDefaultEndpoint(deviceId, ERole.eMultimedia);
                        if (hr < 0)
                        {
                            RaiseDeviceOperationFailed("SetDefaultDevice", deviceId, hr);
                            return;
                        }
                    }
                    else
                    {
                        hr = policyConfig.SetDefaultEndpoint(deviceId, role);
                        if (hr < 0)
                        {
                            RaiseDeviceOperationFailed("SetDefaultDevice", deviceId, hr);
                            return;
                        }
                    }

                    if (IsRenderDevice(deviceId))
                    {
                        lock (_deviceTrackerLock) { _lastUserPlaybackDeviceId = deviceId; }
                    }
                    else
                    {
                        string friendly = GetFriendlyName(deviceId);
                        lock (_deviceTrackerLock)
                        {
                            _lastUserCaptureDeviceId = deviceId;
                            if (!_hijackGuard.IsBluetoothDevice(deviceId, friendly))
                            {
                                _lastUserNonBluetoothCaptureDeviceId = deviceId;
                            }
                        }
                    }

                    RaiseDefaultDeviceChanged(deviceId, role);
                    QueueBackgroundRefresh();
                }
                finally
                {
                    ComHelper.SafeRelease(policyConfig);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                RaiseDeviceOperationFailed("SetDefaultDevice", deviceId, ex.HResult);
            }
        }

        private bool IsRenderDevice(string deviceId)
        {
            try
            {
                var list = GetActiveDevices(EDataFlow.eRender);
                return list.Any(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception swallowedEx3) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx3); }
            return true;
        }

        public void SetMasterVolume(string deviceId, float volumeLinear)
        {
            if (string.IsNullOrEmpty(deviceId)) return;
            float clamped = Math.Clamp(volumeLinear, 0.0f, 1.0f);

            bool isMuted = false;
            if (_lastKnownVolume.TryGetValue(deviceId, out var last))
            {
                isMuted = last.IsMuted;
                if (clamped > 0.0001f && isMuted) isMuted = false;
            }
            _lastKnownVolume[deviceId] = (clamped, isMuted);
            RaiseDeviceVolumeChanged(deviceId, clamped, isMuted);

            _commandChannel.Writer.TryWrite(() =>
            {
                ExecuteOnEndpointVolume(deviceId, "SetMasterVolume", (epVol) =>
                {
                    Guid eventContext = QasUiEventContext;
                    int hr = epVol.SetMasterVolumeLevelScalar(clamped, ref eventContext);
                    if (hr < 0)
                    {
                        RaiseDeviceOperationFailed("SetMasterVolume", deviceId, hr);
                        return;
                    }
                    if (clamped > 0.0001f)
                    {
                        if (epVol.GetMute(out bool wasMuted) == 0 && wasMuted)
                        {
                            epVol.SetMute(false, ref eventContext);
                        }
                    }
                    epVol.GetMute(out bool actualMuted);
                    _lastKnownVolume[deviceId] = (clamped, actualMuted);
                });
            });
        }

        public float GetStereoBalance(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return 0f;
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                if (!_stereoBalanceCache.ContainsKey(deviceId))
                {
                    _readChannel.Writer.TryWrite((() => ReadStereoBalanceDirect(deviceId), null));
                }
                return _stereoBalanceCache.TryGetValue(deviceId, out var cached) ? cached : 0f;
            }

            return ReadStereoBalanceDirect(deviceId);
        }

        private float ReadStereoBalanceDirect(string deviceId)
        {
            float balance = _stereoBalanceCache.TryGetValue(deviceId, out var cached) ? cached : 0f;
            try
            {
                ExecuteOnEndpointVolume(deviceId, "GetStereoBalance", (epVol) =>
                {
                    if (epVol.GetChannelCount(out uint channelCount) != 0 || channelCount < 2) return;
                    if (epVol.GetChannelVolumeLevelScalar(0, out float left) != 0) return;
                    if (epVol.GetChannelVolumeLevelScalar(1, out float right) != 0) return;

                    float maxChannel = Math.Max(left, right);
                    if (maxChannel > 0.0001f)
                    {
                        balance = Math.Clamp((right - left) / maxChannel, -1f, 1f);
                        _stereoBalanceCache[deviceId] = balance;
                    }
                });
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
            return balance;
        }

        public void SetStereoBalance(string deviceId, float balance)
        {
            if (string.IsNullOrEmpty(deviceId)) return;
            float clamped = float.IsNaN(balance) ? 0f : Math.Clamp(balance, -1f, 1f);
            _stereoBalanceCache[deviceId] = clamped;

            _commandChannel.Writer.TryWrite(() =>
            {
                ExecuteOnEndpointVolume(deviceId, "SetStereoBalance", (epVol) =>
                {
                    if (epVol.GetChannelCount(out uint channelCount) != 0 || channelCount < 2) return;

                    float master = 1f;
                    if (epVol.GetMasterVolumeLevelScalar(out float actualMaster) == 0)
                    {
                        master = Math.Clamp(actualMaster, 0f, 1f);
                    }
                    else if (_lastKnownVolume.TryGetValue(deviceId, out var known))
                    {
                        master = Math.Clamp(known.Volume, 0f, 1f);
                    }

                    float leftScalar = Math.Clamp(master * (clamped <= 0f ? 1f : 1f - clamped), 0f, 1f);
                    float rightScalar = Math.Clamp(master * (clamped >= 0f ? 1f : 1f + clamped), 0f, 1f);

                    Guid eventContext = QasUiEventContext;
                    epVol.SetChannelVolumeLevelScalar(0, leftScalar, ref eventContext);
                    epVol.SetChannelVolumeLevelScalar(1, rightScalar, ref eventContext);
                });
            });
        }

        public void SetMasterMute(string deviceId, bool isMuted)
        {
            if (string.IsNullOrEmpty(deviceId)) return;
            float vol = 0.5f;
            if (_lastKnownVolume.TryGetValue(deviceId, out var last))
            {
                vol = last.Volume;
            }
            _lastKnownVolume[deviceId] = (vol, isMuted);
            RaiseDeviceVolumeChanged(deviceId, vol, isMuted);

            _commandChannel.Writer.TryWrite(() =>
            {
                ExecuteOnEndpointVolume(deviceId, "SetMasterMute", (epVol) =>
                {
                    Guid eventContext = QasUiEventContext;
                    int hr = epVol.SetMute(isMuted, ref eventContext);
                    if (hr < 0)
                    {
                        RaiseDeviceOperationFailed("SetMasterMute", deviceId, hr);
                        return;
                    }
                    epVol.GetMasterVolumeLevelScalar(out float actualVol);
                    _lastKnownVolume[deviceId] = (actualVol, isMuted);
                });
            });
        }

        public bool ToggleMasterMute(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return false;
            bool newMute = true;
            float vol = 0.5f;
            if (_lastKnownVolume.TryGetValue(deviceId, out var last))
            {
                newMute = !last.IsMuted;
                vol = last.Volume;
            }
            _lastKnownVolume[deviceId] = (vol, newMute);
            RaiseDeviceVolumeChanged(deviceId, vol, newMute);

            _commandChannel.Writer.TryWrite(() =>
            {
                ExecuteOnEndpointVolume(deviceId, "ToggleMasterMute", (epVol) =>
                {
                    Guid eventContext = Guid.Empty;
                    int hr = epVol.SetMute(newMute, ref eventContext);
                    if (hr < 0)
                    {
                        RaiseDeviceOperationFailed("ToggleMasterMute", deviceId, hr);
                        return;
                    }
                    epVol.GetMasterVolumeLevelScalar(out float actualVol);
                    _lastKnownVolume[deviceId] = (actualVol, newMute);
                });
            });
            return newMute;
        }

        public bool ToggleDefaultMicMute()
        {
            var mic = GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                   ?? GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole)
                   ?? GetDefaultDevice(EDataFlow.eCapture, ERole.eMultimedia);

            if (mic != null)
            {
                return ToggleMasterMute(mic.Id);
            }
            return false;
        }

        public void SetDeviceAlias(string deviceId, string? alias)
        {
            var settings = _settingsManager.CurrentSettings;
            if (!settings.Devices.DeviceMetadata.TryGetValue(deviceId, out var meta))
            {
                meta = new DeviceMetadata();
                settings.Devices.DeviceMetadata[deviceId] = meta;
            }

            meta.CustomAlias = alias ?? "";
            _settingsManager.SaveSettings(settings);
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }

        public void SetDeviceHidden(string deviceId, bool isHidden)
        {
            var settings = _settingsManager.CurrentSettings;
            if (isHidden)
            {
                if (!settings.Devices.HiddenDeviceIds.Contains(deviceId))
                {
                    settings.Devices.HiddenDeviceIds.Add(deviceId);
                }
            }
            else
            {
                settings.Devices.HiddenDeviceIds.Remove(deviceId);
            }

            _settingsManager.SaveSettings(settings);
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }

        private void ExecuteOnEndpointVolume(string deviceId, string operation, Action<IAudioEndpointVolume> action)
        {
            if (_volumeCallbacks.TryGetValue(deviceId, out var wrapper) && wrapper.EndpointVolume is { } cachedEp)
            {
                try
                {
                    action(cachedEp);
                    return;
                }
                catch (COMException ex) when (AudioHResults.IsDeviceInvalidated(ex))
                {
                    if (_volumeCallbacks.TryRemove(deviceId, out var stale)) stale.Dispose();
                    RaiseDeviceOperationFailed(operation, deviceId, ex.HResult);
                    RaiseDevicesChanged();
                    return;
                }
                catch (InvalidComObjectException)
                {
                    _volumeCallbacks.TryRemove(deviceId, out _);
                }
            }

            var enumerator = EnsureEnumerator();
            if (enumerator == null)
            {
                RaiseDeviceOperationFailed(operation, deviceId, AudioHResults.E_FAIL);
                return;
            }

            int hr = enumerator.GetDevice(deviceId, out var device);
            if (!AudioHResults.IsSuccess(hr) || device == null)
            {
                RaiseDeviceOperationFailed(operation, deviceId, hr);
                RaiseDevicesChanged();
                return;
            }

            try
            {
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                hr = device.Activate(ref iid, ClsCtx.CLSCTX_ALL, IntPtr.Zero, out object epVolObj);
                if (!AudioHResults.IsSuccess(hr) || epVolObj == null)
                {
                    DiagnosticLogger.Instance.LogWarning($"[AudioDeviceService] Activate(IAudioEndpointVolume) failed 0x{hr:X8} for {deviceId}");
                    RaiseDeviceOperationFailed(operation, deviceId, hr);
                    return;
                }

                try
                {
                    var epVol = (IAudioEndpointVolume)epVolObj;
                    action(epVol);
                }
                finally
                {
                    ComHelper.SafeRelease(epVolObj);
                }
            }
            catch (COMException ex) when (AudioHResults.IsDeviceInvalidated(ex))
            {
                RaiseDeviceOperationFailed(operation, deviceId, ex.HResult);
                RaiseDevicesChanged();
            }
            finally
            {
                ComHelper.SafeRelease(device);
            }
        }

        private string ExtractDeviceFriendlyName(IMMDevice device, string fallbackId)
        {
            string friendlyName = fallbackId;
            try
            {
                if (device.OpenPropertyStore(StorageAccessMode.STGM_READ, out var store) == 0 && store != null)
                {
                    try
                    {
                        PROPERTYKEY key = PropertyKeys.PKEY_Device_FriendlyName;
                        if (store.GetValue(ref key, out var pv) == 0)
                        {
                            try
                            {
                                string? name = pv.GetString();
                                if (!string.IsNullOrWhiteSpace(name))
                                {
                                    friendlyName = name;
                                }
                                else
                                {
                                    PROPERTYKEY fallbackKey = PropertyKeys.PKEY_DeviceInterface_FriendlyName;
                                    if (store.GetValue(ref fallbackKey, out var pvFallback) == 0)
                                    {
                                        try
                                        {
                                            string? fbName = pvFallback.GetString();
                                            if (!string.IsNullOrWhiteSpace(fbName))
                                            {
                                                friendlyName = fbName;
                                            }
                                        }
                                        finally
                                        {
                                            Ole32.PropVariantClear(ref pvFallback);
                                        }
                                    }
                                }
                            }
                            finally
                            {
                                Ole32.PropVariantClear(ref pv);
                            }
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(store);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AudioDeviceService] Failed to extract device friendly name: {ex.Message}");
            }

            _deviceNameCache[fallbackId] = friendlyName;
            return friendlyName;
        }

        private string GetFriendlyName(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId))
                return string.Empty;

            if (_deviceNameCache.TryGetValue(deviceId, out var cached))
                return cached;

            // Never perform synchronous COM on the UI STA thread.
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                foreach (var list in _cachedDevices.Values)
                {
                    var match = list.FirstOrDefault(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase));
                    if (match != null && !string.IsNullOrWhiteSpace(match.Name))
                    {
                        _deviceNameCache[deviceId] = match.Name;
                        return match.Name;
                    }
                }
                _readChannel.Writer.TryWrite((() => GetFriendlyName(deviceId), null));
                return deviceId;
            }

            try
            {
                var enumerator = EnsureEnumerator();
                if (enumerator != null && enumerator.GetDevice(deviceId, out var dev) == 0 && dev != null)
                {
                    try
                    {
                        return ExtractDeviceFriendlyName(dev, deviceId);
                    }
                    finally
                    {
                        ComHelper.SafeRelease(dev);
                    }
                }
            }
            catch (System.Exception swallowedEx4) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx4); }

            return deviceId;
        }

        private void RaiseDeviceOperationFailed(string operation, string deviceId, int hresult)
        {
            try
            {
                DeviceOperationFailed?.Invoke(this, (operation, deviceId, hresult));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDeviceService] DeviceOperationFailed subscriber error", ex);
            }
        }

        private void RaiseDevicesChanged()
        {
            try
            {
                DevicesChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDeviceService] DevicesChanged subscriber error", ex);
            }
        }

        private void RaiseDefaultDeviceChanged(string deviceId, ERole role)
        {
            try
            {
                DefaultDeviceChanged?.Invoke(this, (deviceId, role));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDeviceService] DefaultDeviceChanged subscriber error", ex);
            }
        }

        private void RaiseDeviceVolumeChanged(string deviceId, float volume, bool isMuted)
        {
            try
            {
                DeviceVolumeChanged?.Invoke(this, (deviceId, volume, isMuted));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDeviceService] DeviceVolumeChanged subscriber error", ex);
            }
        }

        /// <summary>
        /// Reads the endpoint level. If the read fails (transient COM error while the endpoint is busy) the last known
        /// value is used — never a made-up 100%, which used to snap the flyout slider (and the real volume) to max.
        /// </summary>
        private void GetDeviceVolumeAndMute(string deviceId, IMMDevice device, out float volume, out bool isMuted)
        {
            var last = _lastKnownVolume.TryGetValue(deviceId, out var known) ? known : (Volume: 0f, IsMuted: false);
            volume = last.Volume;
            isMuted = last.IsMuted;
            bool readVolume = false;
            int hrActivate = 0, hrGet = 0;
            string? error = null;

            // 1. Preferred: the endpoint volume object already held for change notifications (same one writes use).
            if (_volumeCallbacks.TryGetValue(deviceId, out var wrapper) && wrapper.EndpointVolume is { } cachedEp)
            {
                try
                {
                    hrGet = cachedEp.GetMasterVolumeLevelScalar(out float cachedVol);
                    if (hrGet == 0)
                    {
                        volume = cachedVol;
                        readVolume = true;
                        if (cachedEp.GetMute(out bool cachedMuted) == 0) isMuted = cachedMuted;
                    }
                }
                catch (Exception ex)
                {
                    error = "cached: " + ex.GetType().Name + " " + ex.Message;
                }
            }

            // 2. Fallback: activate a fresh IAudioEndpointVolume on this device.
            if (!readVolume)
            {
                try
                {
                    Guid iid = typeof(IAudioEndpointVolume).GUID;
                    hrActivate = device.Activate(ref iid, ClsCtx.CLSCTX_ALL, IntPtr.Zero, out object epVolObj);
                    if (hrActivate == 0 && epVolObj != null)
                    {
                        try
                        {
                            var epVol = (IAudioEndpointVolume)epVolObj;
                            hrGet = epVol.GetMasterVolumeLevelScalar(out float vol);
                            if (hrGet == 0)
                            {
                                volume = vol;
                                readVolume = true;
                            }
                            if (epVol.GetMute(out bool muted) == 0)
                            {
                                isMuted = muted;
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(epVolObj);
                        }
                    }
                }
                catch (System.Exception swallowedEx11)
                {
                    error = (error == null ? "" : error + "; ") + swallowedEx11.GetType().Name + " " + swallowedEx11.Message;
                }
            }

            if (readVolume) _lastKnownVolume[deviceId] = (volume, isMuted);
            else DiagnosticLogger.Instance.LogWarning(
                $"[AudioDeviceService] Volume read failed for {deviceId} (Activate hr=0x{hrActivate:X8}, Get hr=0x{hrGet:X8}, thread={Environment.CurrentManagedThreadId}, apt={Thread.CurrentThread.GetApartmentState()}{(error != null ? ", " + error : "")}); using last known {volume:P0}");
        }

        #region IMMNotificationClient

        public int OnDeviceStateChanged(string pwstrDeviceId, DeviceState dwNewState)
        {
            try
            {
                if (_disposed || string.IsNullOrEmpty(pwstrDeviceId))
                    return AudioHResults.S_OK;

                if (dwNewState != DeviceState.Active)
                {
                    if (_volumeCallbacks.TryRemove(pwstrDeviceId, out var wrapper) && wrapper != null)
                    {
                        _commandChannel.Writer.TryWrite(wrapper.Dispose);
                    }
                    if (_endpointMeters.TryRemove(pwstrDeviceId, out var meter) && meter != null)
                    {
                        Interlocked.Increment(ref _metersVersion);
                        _commandChannel.Writer.TryWrite(() => ComHelper.SafeRelease(meter));
                    }
                    _deviceNameCache.TryRemove(pwstrDeviceId, out _);
                    _lastKnownVolume.TryRemove(pwstrDeviceId, out _);
                    _formatCache.TryRemove(pwstrDeviceId, out _);
                    _peakCache.TryRemove(pwstrDeviceId, out _);
                    _stereoBalanceCache.TryRemove(pwstrDeviceId, out _);
                }
                QueueBackgroundRefresh();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDeviceService] OnDeviceStateChanged error", ex);
            }
            return AudioHResults.S_OK;
        }

        public int OnDeviceAdded(string pwstrDeviceId)
        {
            try
            {
                if (_disposed || string.IsNullOrEmpty(pwstrDeviceId))
                    return AudioHResults.S_OK;

                _commandChannel.Writer.TryWrite(() =>
                {
                    if (_disposed) return;
                    EnsureVolumeCallbackRegistered(pwstrDeviceId);
                    GetFriendlyName(pwstrDeviceId);
                    QueueBackgroundRefresh();
                });
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDeviceService] OnDeviceAdded error", ex);
            }
            return AudioHResults.S_OK;
        }

        public int OnDeviceRemoved(string pwstrDeviceId)
        {
            try
            {
                if (_disposed || string.IsNullOrEmpty(pwstrDeviceId))
                    return AudioHResults.S_OK;

                if (_volumeCallbacks.TryRemove(pwstrDeviceId, out var wrapper) && wrapper != null)
                {
                    _commandChannel.Writer.TryWrite(wrapper.Dispose);
                }
                if (_endpointMeters.TryRemove(pwstrDeviceId, out var meter) && meter != null)
                {
                    Interlocked.Increment(ref _metersVersion);
                    _commandChannel.Writer.TryWrite(() => ComHelper.SafeRelease(meter));
                }
                _deviceNameCache.TryRemove(pwstrDeviceId, out _);
                _lastKnownVolume.TryRemove(pwstrDeviceId, out _);
                _formatCache.TryRemove(pwstrDeviceId, out _);
                _peakCache.TryRemove(pwstrDeviceId, out _);
                _stereoBalanceCache.TryRemove(pwstrDeviceId, out _);
                QueueBackgroundRefresh();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDeviceService] OnDeviceRemoved error", ex);
            }
            return AudioHResults.S_OK;
        }

        public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string pwstrDefaultDeviceId)
        {
            try
            {
                if (_disposed)
                    return AudioHResults.S_OK;

                // Offload all COM work, hijack checks, and event fan-out off the WASAPI RPC callback thread.
                _commandChannel.Writer.TryWrite(() => HandleDefaultDeviceChangedBackground(flow, role, pwstrDefaultDeviceId));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDeviceService] OnDefaultDeviceChanged error", ex);
            }
            return AudioHResults.S_OK;
        }

        private void HandleDefaultDeviceChangedBackground(EDataFlow flow, ERole role, string? pwstrDefaultDeviceId)
        {
            try
            {
                if (_disposed) return;

                if (string.IsNullOrEmpty(pwstrDefaultDeviceId))
                {
                    QueueBackgroundRefresh();
                    RaiseDevicesChanged();
                    return;
                }

                string? expectedId;
                lock (_deviceTrackerLock)
                {
                    expectedId = flow == EDataFlow.eRender ? _lastUserPlaybackDeviceId : _lastUserCaptureDeviceId;
                }

                // Fix F-07: Bluetooth HFP capture mitigation
                if (flow == EDataFlow.eCapture)
                {
                    // User override respect: if the default change was intentionally initiated by the user, do not mitigate
                    if (!string.IsNullOrEmpty(expectedId) &&
                        string.Equals(pwstrDefaultDeviceId, expectedId, StringComparison.OrdinalIgnoreCase))
                    {
                        string friendly = GetFriendlyName(pwstrDefaultDeviceId);
                        lock (_deviceTrackerLock)
                        {
                            _lastUserCaptureDeviceId = pwstrDefaultDeviceId;
                            if (!_hijackGuard.IsBluetoothDevice(pwstrDefaultDeviceId, friendly))
                            {
                                _lastUserNonBluetoothCaptureDeviceId = pwstrDefaultDeviceId;
                            }
                        }
                        RaiseDefaultDeviceChanged(pwstrDefaultDeviceId, role);
                        QueueBackgroundRefresh();
                        RaiseDevicesChanged();
                        return;
                    }

                    string devName = GetFriendlyName(pwstrDefaultDeviceId);
                    if (_hijackGuard.IsBluetoothDevice(pwstrDefaultDeviceId, devName))
                    {
                        var settings = _settingsManager.CurrentSettings;
                        if (settings.General.EnableBluetoothHfpMitigation)
                        {
                            var activeCaptures = GetActiveDevices(EDataFlow.eCapture);
                            string? preferredId = _hijackGuard.ResolvePreferredCaptureDevice(
                                settings.General.PreferredCaptureDeviceId,
                                _lastUserNonBluetoothCaptureDeviceId,
                                activeCaptures);

                            if (!string.IsNullOrEmpty(preferredId) &&
                                !string.Equals(preferredId, pwstrDefaultDeviceId, StringComparison.OrdinalIgnoreCase))
                            {
                                Task.Run(() =>
                                {
                                    try
                                    {
                                        _hijackGuard.MitigateBluetoothHfp(
                                            flow,
                                            pwstrDefaultDeviceId,
                                            devName,
                                            preferredId,
                                            (id, r) => SetDefaultDevice(id, r));
                                    }
                                    catch (Exception ex)
                                    {
                                        DiagnosticLogger.Instance.LogError("[AudioDeviceService] BT HFP mitigation error", ex);
                                    }
                                });
                                return;
                            }
                        }
                    }
                    else
                    {
                        lock (_deviceTrackerLock)
                        {
                            _lastUserNonBluetoothCaptureDeviceId = pwstrDefaultDeviceId;
                        }
                    }
                }

                // Fix F-08 & COM-02: Device Hijack Guard (DualSense, Xbox, HDMI/DP, blocked list, legacy metadata)
                bool handled = _hijackGuard.HandleDefaultDeviceChanged(
                    flow,
                    role,
                    pwstrDefaultDeviceId,
                    expectedId,
                    (id, r) => Task.Run(() => SetDefaultDevice(id, r)));

                if (handled)
                {
                    return;
                }

                string? captureName = flow == EDataFlow.eCapture ? GetFriendlyName(pwstrDefaultDeviceId) : null;
                lock (_deviceTrackerLock)
                {
                    if (flow == EDataFlow.eRender)
                    {
                        _lastUserPlaybackDeviceId = pwstrDefaultDeviceId;
                    }
                    else if (flow == EDataFlow.eCapture)
                    {
                        _lastUserCaptureDeviceId = pwstrDefaultDeviceId;
                        if (!_hijackGuard.IsBluetoothDevice(pwstrDefaultDeviceId, captureName ?? pwstrDefaultDeviceId))
                        {
                            _lastUserNonBluetoothCaptureDeviceId = pwstrDefaultDeviceId;
                        }
                    }
                }

                RaiseDefaultDeviceChanged(pwstrDefaultDeviceId, role);
                QueueBackgroundRefresh();
                RaiseDevicesChanged();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDeviceService] HandleDefaultDeviceChangedBackground error", ex);
            }
        }

        public int OnPropertyValueChanged(string pwstrDeviceId, PROPERTYKEY key)
        {
            try
            {
                if (_disposed || string.IsNullOrEmpty(pwstrDeviceId)) return AudioHResults.S_OK;

                // F-3: Invalidate cached audio format when Windows changes the device's mix format.
                if (key.fmtid == PropertyKeys.PKEY_AudioEngine_DeviceFormat.fmtid &&
                    key.pid == PropertyKeys.PKEY_AudioEngine_DeviceFormat.pid)
                {
                    _formatCache.TryRemove(pwstrDeviceId, out _);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDeviceService] OnPropertyValueChanged error", ex);
            }
            return AudioHResults.S_OK;
        }

        #endregion

        /// <summary>
        /// After sleep, a Remote Desktop switch or an audio service restart the old subscriptions may be dead and the cached
        /// list stale: drop them all, recreate MMDeviceEnumerator on RPC/service failure with backoff, and read afresh.
        /// Non-blocking on STA: enqueues work to _commandChannel.
        /// </summary>
        public void Rescan()
        {
            if (_disposed) return;
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                _commandChannel.Writer.TryWrite(RescanInternal);
                return;
            }
            RescanInternal();
        }

        private void RescanInternal()
        {
            if (_disposed) return;

            Task? initTask;
            lock (_initLock) { initTask = _initTask; }
            if (initTask is { IsCompleted: false })
            {
                try { initTask.Wait(TimeSpan.FromMilliseconds(1500)); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }

            if (_disposed) return;

            bool raiseChanged = false;
            lock (_rescanLock)
            {
                if (_disposed) return;
                try
                {
                    foreach (var kvp in _volumeCallbacks.ToArray())
                    {
                        if (_volumeCallbacks.TryRemove(kvp.Key, out var wrapper))
                            wrapper.Dispose();
                    }
                    foreach (var kvp in _endpointMeters.ToArray())
                    {
                        if (_endpointMeters.TryRemove(kvp.Key, out var meter))
                        {
                            Interlocked.Increment(ref _metersVersion);
                            ComHelper.SafeRelease(meter);
                        }
                    }
                    _peakCache.Clear();
                    _stereoBalanceCache.Clear();
                    _deviceNameCache.Clear();
                    _formatCache.Clear();

                    bool reconnected = false;
                    int[] backoffs = [250, 500, 1000];
                    for (int attempt = 0; attempt <= backoffs.Length; attempt++)
                    {
                        if (_disposed) return;
                        try
                        {
                            var enumerator = EnsureEnumerator();
                            if (enumerator != null)
                            {
                                try { enumerator.UnregisterEndpointNotificationCallback(this); }
                                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

                                int regHr = enumerator.RegisterEndpointNotificationCallback(this);
                                if (regHr == AudioHResults.RPC_E_DISCONNECTED ||
                                    regHr == AudioHResults.AUDCLNT_E_SERVICE_NOT_RUNNING ||
                                    regHr == AudioHResults.RPC_S_SERVER_UNAVAILABLE ||
                                    regHr == AudioHResults.RPC_E_SERVER_DIED)
                                {
                                    RecreateEnumeratorLocked();
                                    if (attempt < backoffs.Length) { Thread.Sleep(backoffs[attempt]); continue; }
                                }
                            }

                            if (_disposed) return;
                            InitializeDefaultDeviceTrackers();
                            var renderRes = EnumerateActiveDevicesDirect(EDataFlow.eRender);
                            var captureRes = EnumerateActiveDevicesDirect(EDataFlow.eCapture);

                            if ((!renderRes.Succeeded && IsAudioServiceRestartHr(renderRes.HResult)) ||
                                (!captureRes.Succeeded && IsAudioServiceRestartHr(captureRes.HResult)))
                            {
                                RecreateEnumeratorLocked();
                                if (attempt < backoffs.Length) { Thread.Sleep(backoffs[attempt]); continue; }
                            }

                            if (_disposed) return;
                            ApplyEnumerationResult(EDataFlow.eRender, renderRes);
                            ApplyEnumerationResult(EDataFlow.eCapture, captureRes);
                            reconnected = true;
                            break;
                        }
                        catch (COMException comEx) when (IsAudioServiceRestartHr(comEx.HResult) && attempt < backoffs.Length)
                        {
                            DiagnosticLogger.Instance.LogWarning($"[AudioDeviceService] Rescan COM disconnect (hr=0x{comEx.HResult:X8}), recreating enumerator (attempt {attempt + 1})");
                            RecreateEnumeratorLocked();
                            Thread.Sleep(backoffs[attempt]);
                        }
                    }

                    DiagnosticLogger.Instance.LogInfo($"[AudioDeviceService] Rescan done (reconnected={reconnected})");
                    raiseChanged = !_disposed;
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogError("[AudioDeviceService] Rescan failed", ex);
                    raiseChanged = !_disposed;
                }
            }

            if (raiseChanged) RaiseDevicesChanged();
        }

        private static bool IsAudioServiceRestartHr(int hr) =>
            hr == AudioHResults.RPC_E_DISCONNECTED ||
            hr == AudioHResults.AUDCLNT_E_SERVICE_NOT_RUNNING ||
            hr == AudioHResults.RPC_S_SERVER_UNAVAILABLE ||
            hr == AudioHResults.RPC_E_SERVER_DIED;

        private void RecreateEnumeratorLocked()
        {
            lock (_enumeratorLock)
            {
                if (_enumerator != null)
                {
                    try { _enumerator.UnregisterEndpointNotificationCallback(this); } catch { }
                    ComHelper.SafeRelease(ref _enumerator);
                }
            }
            EnsureEnumerator();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_batteryService != null)
            {
                _batteryService.BatteryLevelChanged -= OnBatteryLevelChanged;
            }

            _refreshDebouncer.Dispose();

            try
            {
                _globalCts.Cancel();
                _peakActiveSignal.Set(); // wake BackgroundPeakLoop so it observes cancellation
            }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            _commandChannel.Writer.TryComplete();
            _readChannel.Writer.TryComplete();
            while (_readChannel.Reader.TryRead(out var pendingRead))
            {
                pendingRead.OnDropped?.Invoke();
            }

            if (_hijackGuard is IDisposable disposable)
            {
                disposable.Dispose();
            }

            // Never unregister/release MTA COM RCWs on the STA UI thread or while background tasks are active.
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                _ = Task.Run(TeardownComOnMta);
            }
            else
            {
                TeardownComOnMta();
            }
        }

        private void TeardownComOnMta()
        {
            try
            {
                var bgTasks = new List<Task>(4);
                lock (_initLock)
                {
                    if (_initTask != null) bgTasks.Add(_initTask);
                }
                if (_bgCommandTask != null) bgTasks.Add(_bgCommandTask);
                if (_bgReadTask != null) bgTasks.Add(_bgReadTask);
                if (_bgPeakTask != null) bgTasks.Add(_bgPeakTask);

                if (bgTasks.Count > 0)
                {
                    try { Task.WhenAll(bgTasks).Wait(TimeSpan.FromSeconds(2)); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                }

                lock (_rescanLock)
                {
                    lock (_enumeratorLock)
                    {
                        if (_enumerator != null)
                        {
                            try { _enumerator.UnregisterEndpointNotificationCallback(this); }
                            catch (Exception swallowedEx5) { DiagnosticLogger.Instance.LogSwallowed(swallowedEx5); }
                            ComHelper.SafeRelease(ref _enumerator);
                        }
                    }

                    foreach (var kvp in _volumeCallbacks.ToArray())
                    {
                        if (_volumeCallbacks.TryRemove(kvp.Key, out var wrapper))
                            wrapper.Dispose();
                    }

                    foreach (var kvp in _endpointMeters.ToArray())
                    {
                        if (_endpointMeters.TryRemove(kvp.Key, out var meter))
                        {
                            Interlocked.Increment(ref _metersVersion);
                            ComHelper.SafeRelease(meter);
                        }
                    }

                    _peakConsumerCounts.Clear();
                    _peakCache.Clear();
                    _stereoBalanceCache.Clear();
                    _formatCache.Clear();
                    _lastKnownVolume.Clear();
                }
            }
            finally
            {
                try { _peakActiveSignal.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                try { _globalCts.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
        }

        private sealed class VolumeCallbackWrapper : IAudioEndpointVolumeCallback, IDisposable
        {
            private readonly string _deviceId;
            private readonly IAudioEndpointVolume _epVol;
            public IAudioEndpointVolume? EndpointVolume => _disposed ? null : _epVol;
            private readonly AudioDeviceService _service;
            private bool _disposed;

            public VolumeCallbackWrapper(string deviceId, IAudioEndpointVolume epVol, AudioDeviceService service)
            {
                _deviceId = deviceId;
                _epVol = epVol;
                _service = service;
                _epVol.RegisterControlChangeNotify(this);
            }

            public int OnNotify(IntPtr pNotify)
            {
                try
                {
                    if (_disposed || _service._disposed) return AudioHResults.S_OK;
                    var notification = AudioVolumeNotificationParser.Parse(pNotify);
                    _service._lastKnownVolume[_deviceId] = (notification.MasterVolume, notification.IsMuted);
                    // Ignore self-originated notifications carrying QasUiEventContext to prevent slider bounce-back;
                    // optimistic UI + RaiseDeviceVolumeChanged already ran when SetMasterVolume/SetMasterMute was called.
                    if (notification.EventContext != QasUiEventContext)
                    {
                        Task.Run(() => _service.RaiseDeviceVolumeChanged(_deviceId, notification.MasterVolume, notification.IsMuted));
                    }
                }
                catch (System.Exception swallowedEx12)
                {
                    QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogError("[AudioDeviceService] VolumeCallbackWrapper.OnNotify error", swallowedEx12);
                }
                return AudioHResults.S_OK;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                try
                {
                    _epVol.UnregisterControlChangeNotify(this);
                }
                catch (System.Exception swallowedEx6) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx6); }
                try
                {
                    Marshal.ReleaseComObject(_epVol);
                }
                catch (System.Exception swallowedEx7) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx7); }
            }
        }
    }
}
