using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;
using Windows.Devices.Enumeration;

namespace QuickAudioSwitcher.Core.Services
{
    public interface IBluetoothBatteryService : IDisposable
    {
        int? GetCachedBatteryLevel(string deviceName);
        Task<int?> RefreshBatteryLevelAsync(string deviceName);
        Task RefreshAllAsync();
        void StartMonitoring(TimeSpan interval);
        void StopMonitoring();
        event EventHandler<(string DeviceName, int BatteryLevel)>? BatteryLevelChanged;
    }

    public class BluetoothBatteryService : IBluetoothBatteryService
    {
        private const string BatteryAqsFilter = "System.Devices.BatteryLevel:>=0";
        private const string PropertyBatteryLevel = "System.Devices.BatteryLevel";
        private const string PropertyItemNameDisplay = "System.ItemNameDisplay";
        private static readonly string[] RequestedProperties = [PropertyBatteryLevel, PropertyItemNameDisplay];
        private static readonly TimeSpan MinFallbackInterval = TimeSpan.FromMinutes(5);

        private readonly IAudioDeviceService? _deviceService;
        private readonly ConcurrentDictionary<string, int> _batteryCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, string> _deviceIdToName = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _lock = new();

        private DeviceWatcher? _deviceWatcher;
        private Timer? _pollingTimer;
        private TimeSpan _fallbackInterval = MinFallbackInterval;
        private bool _isMonitoring;
        private bool _isDisposed;

        public event EventHandler<(string DeviceName, int BatteryLevel)>? BatteryLevelChanged;

        public BluetoothBatteryService(IAudioDeviceService? deviceService = null)
        {
            _deviceService = deviceService;
        }

        public int? GetCachedBatteryLevel(string deviceName)
        {
            if (string.IsNullOrWhiteSpace(deviceName)) return null;

            // Direct match
            if (_batteryCache.TryGetValue(deviceName.Trim(), out int level))
            {
                return level;
            }

            // Substring or fuzzy matching (e.g. "WH-1000XM4" matches "Sony WH-1000XM4")
            string target = deviceName.Trim();
            foreach (var kvp in _batteryCache)
            {
                if (target.Contains(kvp.Key, StringComparison.OrdinalIgnoreCase) ||
                    kvp.Key.Contains(target, StringComparison.OrdinalIgnoreCase))
                {
                    return kvp.Value;
                }
            }

            return null;
        }

        public async Task<int?> RefreshBatteryLevelAsync(string deviceName)
        {
            await RefreshAllAsync().ConfigureAwait(false);
            return GetCachedBatteryLevel(deviceName);
        }

        public async Task RefreshAllAsync()
        {
            if (_isDisposed) return;

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                // Query devices that have battery information
                var devices = await DeviceInformation.FindAllAsync(BatteryAqsFilter, RequestedProperties).AsTask(cts.Token).ConfigureAwait(false);

                if (devices != null)
                {
                    foreach (var device in devices)
                    {
                        ProcessDeviceInformation(device);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[BluetoothBatteryService] RefreshAllAsync error: {ex.Message}");
            }

            // Re-evaluate watcher/timer state after refresh (e.g. after system Resume)
            ReconcileWatcherState();
        }

        public void StartMonitoring(TimeSpan interval)
        {
            bool hasDeviceService;
            lock (_lock)
            {
                if (_isDisposed) return;
                StopMonitoringLocked();

                _isMonitoring = true;
                _fallbackInterval = interval > MinFallbackInterval ? interval : MinFallbackInterval;
                hasDeviceService = _deviceService != null;
            }

            if (hasDeviceService)
            {
                _deviceService!.DevicesChanged += OnDevicesChanged;
                if (HasBluetoothAudioDevices())
                {
                    StartWatcherAndFallbackTimer();
                    _ = Task.Run(RefreshAllAsync);
                }
                // Otherwise: 0 timers, 0 watchers until a Bluetooth audio device connects.
            }
            else
            {
                // One-shot discovery; only start watcher + 5-min fallback timer if battery devices exist.
                _ = Task.Run(async () =>
                {
                    await RefreshAllAsync().ConfigureAwait(false);
                });
            }
        }

        public void StopMonitoring()
        {
            if (_deviceService != null)
            {
                _deviceService.DevicesChanged -= OnDevicesChanged;
            }

            lock (_lock)
            {
                StopMonitoringLocked();
            }
        }

        private void OnDevicesChanged(object? sender, EventArgs e)
        {
            if (_isDisposed) return;
            ReconcileWatcherState();
        }

        private bool HasBluetoothAudioDevices()
        {
            if (_deviceService != null)
            {
                try
                {
                    return _deviceService.GetActiveDevices(EDataFlow.eAll).Any(d => d.IsBluetooth);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[BluetoothBatteryService] HasBluetoothAudioDevices error: {ex.Message}");
                    return false;
                }
            }

            return !_batteryCache.IsEmpty;
        }

        private void ReconcileWatcherState()
        {
            bool shouldWatch;
            lock (_lock)
            {
                if (_isDisposed || !_isMonitoring) return;
                shouldWatch = HasBluetoothAudioDevices();
            }

            if (shouldWatch)
            {
                StartWatcherAndFallbackTimer();
            }
            else
            {
                lock (_lock)
                {
                    StopWatcherAndFallbackTimerLocked();
                }
            }
        }

        private void StartWatcherAndFallbackTimer()
        {
            lock (_lock)
            {
                if (_isDisposed || !_isMonitoring) return;

                if (_deviceWatcher == null)
                {
                    try
                    {
                        var watcher = DeviceInformation.CreateWatcher(BatteryAqsFilter, RequestedProperties);
                        watcher.Added += OnWatcherAdded;
                        watcher.Updated += OnWatcherUpdated;
                        watcher.Removed += OnWatcherRemoved;
                        watcher.Start();
                        _deviceWatcher = watcher;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[BluetoothBatteryService] CreateWatcher failed: {ex.Message}");
                    }
                }

                _pollingTimer ??= new Timer(
                    _ => _ = RefreshAllAsync(),
                    null,
                    _fallbackInterval,
                    _fallbackInterval);
            }
        }

        private void StopMonitoringLocked()
        {
            _isMonitoring = false;
            StopWatcherAndFallbackTimerLocked();
        }

        private void StopWatcherAndFallbackTimerLocked()
        {
            if (_deviceWatcher != null)
            {
                var watcher = _deviceWatcher;
                _deviceWatcher = null;
                try
                {
                    watcher.Added -= OnWatcherAdded;
                    watcher.Updated -= OnWatcherUpdated;
                    watcher.Removed -= OnWatcherRemoved;
                    if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
                    {
                        watcher.Stop();
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[BluetoothBatteryService] Stop watcher error: {ex.Message}");
                }
            }

            _pollingTimer?.Dispose();
            _pollingTimer = null;
        }

        private void OnWatcherAdded(DeviceWatcher sender, DeviceInformation args)
        {
            if (_isDisposed) return;
            try
            {
                ProcessDeviceInformation(args);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[BluetoothBatteryService] OnWatcherAdded error: {ex.Message}");
            }
        }

        private void OnWatcherUpdated(DeviceWatcher sender, DeviceInformationUpdate args)
        {
            if (_isDisposed) return;
            try
            {
                if (args.Properties.TryGetValue(PropertyBatteryLevel, out object? rawLevel) && rawLevel != null)
                {
                    string? name = null;
                    if (args.Properties.TryGetValue(PropertyItemNameDisplay, out object? rawName) && rawName is string sName && !string.IsNullOrWhiteSpace(sName))
                    {
                        name = sName.Trim();
                        _deviceIdToName[args.Id] = name;
                    }
                    else
                    {
                        _deviceIdToName.TryGetValue(args.Id, out name);
                    }

                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        UpdateBatteryCache(name, rawLevel);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[BluetoothBatteryService] OnWatcherUpdated error: {ex.Message}");
            }
        }

        private void OnWatcherRemoved(DeviceWatcher sender, DeviceInformationUpdate args)
        {
            if (_isDisposed) return;
            _deviceIdToName.TryRemove(args.Id, out _);
        }

        private void ProcessDeviceInformation(DeviceInformation device)
        {
            if (device.Properties.TryGetValue(PropertyBatteryLevel, out object? rawLevel) && rawLevel != null)
            {
                string name = device.Name;
                if (string.IsNullOrWhiteSpace(name) &&
                    device.Properties.TryGetValue(PropertyItemNameDisplay, out object? rawName) &&
                    rawName is string sName)
                {
                    name = sName;
                }

                if (!string.IsNullOrWhiteSpace(name))
                {
                    string cleanName = name.Trim();
                    _deviceIdToName[device.Id] = cleanName;
                    UpdateBatteryCache(cleanName, rawLevel);
                }
            }
        }

        private void UpdateBatteryCache(string cleanName, object rawLevel)
        {
            int level = Math.Clamp(Convert.ToInt32(rawLevel, System.Globalization.CultureInfo.InvariantCulture), 0, 100);
            int oldLevel = _batteryCache.GetOrAdd(cleanName, -1);
            _batteryCache[cleanName] = level;

            if (oldLevel != level)
            {
                BatteryLevelChanged?.Invoke(this, (cleanName, level));
            }
        }

        public void SetCachedLevelForTesting(string deviceName, int level)
        {
            _batteryCache[deviceName.Trim()] = Math.Clamp(level, 0, 100);
        }

        public void Dispose()
        {
            if (_deviceService != null)
            {
                _deviceService.DevicesChanged -= OnDevicesChanged;
            }

            lock (_lock)
            {
                if (_isDisposed) return;
                _isDisposed = true;
                StopMonitoringLocked();
                _batteryCache.Clear();
                _deviceIdToName.Clear();
            }
            GC.SuppressFinalize(this);
        }
    }
}
