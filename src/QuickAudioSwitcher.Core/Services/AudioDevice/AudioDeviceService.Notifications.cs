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
    public sealed partial class AudioDeviceService
    {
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
                    try { _enumerator.UnregisterEndpointNotificationCallback(this); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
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
    }
}
