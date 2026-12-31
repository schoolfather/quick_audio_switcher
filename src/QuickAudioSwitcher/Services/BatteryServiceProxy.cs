using System;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Services
{
    /// <summary>
    /// Breaks the circular dependency between <see cref="AudioDeviceService"/> and <see cref="BluetoothBatteryService"/>
    /// so battery polling stays idle until a Bluetooth audio endpoint is active.
    /// </summary>
    internal sealed class BatteryServiceProxy : IBluetoothBatteryService
    {
        private IBluetoothBatteryService? _inner;

        public event EventHandler<(string DeviceName, int BatteryLevel)>? BatteryLevelChanged;

        public void Attach(IBluetoothBatteryService inner)
        {
            _inner = inner;
            _inner.BatteryLevelChanged += OnInnerBatteryLevelChanged;
        }

        public void Detach()
        {
            if (_inner != null)
            {
                _inner.BatteryLevelChanged -= OnInnerBatteryLevelChanged;
                _inner = null;
            }
        }

        private void OnInnerBatteryLevelChanged(object? sender, (string DeviceName, int BatteryLevel) e)
            => BatteryLevelChanged?.Invoke(sender, e);

        public int? GetCachedBatteryLevel(string deviceName) => _inner?.GetCachedBatteryLevel(deviceName);
        public Task<int?> RefreshBatteryLevelAsync(string deviceName) => _inner?.RefreshBatteryLevelAsync(deviceName) ?? Task.FromResult<int?>(null);
        public Task RefreshAllAsync() => _inner?.RefreshAllAsync() ?? Task.CompletedTask;
        public void StartMonitoring(TimeSpan interval) => _inner?.StartMonitoring(interval);
        public void StopMonitoring() => _inner?.StopMonitoring();
        public void Dispose() => Detach();
    }
}
