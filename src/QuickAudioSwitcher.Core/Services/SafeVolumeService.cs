using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public record SafeVolumeCappedEventArgs(
        string DeviceId,
        string DeviceName,
        float PreviousVolume,
        float CappedVolume);

    /// <summary>
    /// F-1 Safe Volume Guard: caps newly connected personal audio devices (headphones, headsets, Bluetooth earbuds)
    /// above a safe threshold after <see cref="VolumeMemory"/> and driver stabilization have settled.
    /// Never caps devices that were already connected at app startup, and respects manual user volume raises
    /// or <see cref="UndoCap"/> for the remainder of the connection session.
    /// </summary>
    public sealed class SafeVolumeService : IDisposable
    {
        /// <summary>Runs after VolumeMemory's 2000ms stabilization pass so remembered volumes settle first.</summary>
        public static readonly TimeSpan StabilizationDelay = TimeSpan.FromMilliseconds(2400);

        private const float VolumeComparisonMargin = 0.005f;
        private const float ManualRaiseMargin = 0.01f;

        private readonly IAudioDeviceService _devices;
        private readonly SettingsManager _settingsManager;
        private readonly ILicenseService? _license;
        private readonly Action<TimeSpan, Action> _schedule;
        private readonly Func<DateTime> _clock;
        private readonly object _lock = new();

        private HashSet<string> _knownRenderIds = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _userBypassedIds = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _lastCappedVolume = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _lastObservedVolume = new(StringComparer.OrdinalIgnoreCase);

        private bool _started;
        private volatile bool _disposed;

        public event EventHandler<SafeVolumeCappedEventArgs>? VolumeCapped;

        public SafeVolumeService(
            IAudioDeviceService devices,
            SettingsManager settingsManager,
            ILicenseService? license = null,
            Action<TimeSpan, Action>? schedule = null,
            Func<DateTime>? clock = null)
        {
            _devices = devices ?? throw new ArgumentNullException(nameof(devices));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _license = license;
            _clock = clock ?? (() => DateTime.Now);
            _schedule = schedule ?? ((delay, action) =>
                Task.Delay(delay).ContinueWith(_ => action(), TaskScheduler.Default));
        }

        public void Start()
        {
            lock (_lock)
            {
                if (_started || _disposed) return;
                _started = true;

                // Record already-connected playback devices so we NEVER cap them at startup.
                var active = _devices.GetActiveDevices(EDataFlow.eRender);
                _knownRenderIds = new HashSet<string>(active.Select(d => d.Id), StringComparer.OrdinalIgnoreCase);
                foreach (var dev in active)
                {
                    _lastObservedVolume[dev.Id] = dev.MasterVolume;
                }
            }

            _devices.DevicesChanged += OnDevicesChanged;
            _devices.DeviceVolumeChanged += OnVolumeChanged;
        }

        public void UndoCap(string deviceId, float previousVolume)
        {
            if (_disposed || string.IsNullOrWhiteSpace(deviceId)) return;

            float target = Math.Clamp(previousVolume, 0f, 1f);
            lock (_lock)
            {
                _userBypassedIds.Add(deviceId);
                _lastCappedVolume.Remove(deviceId);
                _lastObservedVolume[deviceId] = target;
            }

            try
            {
                using (VolumeRampGuard.Begin(deviceId))
                {
                    _devices.SetMasterVolume(deviceId, target);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[SafeVolume] UndoCap failed", ex);
            }
        }

        /// <summary>
        /// Evaluates a single playback device against Safe Volume rules and caps its volume if needed.
        /// Public for unit tests.
        /// </summary>
        public void EvaluateDevice(string deviceId)
        {
            if (_disposed || string.IsNullOrWhiteSpace(deviceId)) return;

            try
            {
                var settings = _settingsManager.CurrentSettings;
                var sv = settings.SafeVolume;
                if (sv == null || !sv.Enabled) return;

                lock (_lock)
                {
                    if (_userBypassedIds.Contains(deviceId)) return;
                }

                var dev = _devices.GetActiveDevices(EDataFlow.eRender)
                    .FirstOrDefault(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase));
                if (dev == null) return;

                if (!DeviceKinds.IsPersonalAudio(dev)) return;

                if (!TryResolveCapLinear(settings, sv, dev.Id, out float capLinear)) return;

                if (dev.MasterVolume <= capLinear + VolumeComparisonMargin) return;

                float previousVolume = dev.MasterVolume;
                using (VolumeRampGuard.Begin(dev.Id))
                {
                    _devices.SetMasterVolume(dev.Id, capLinear);
                }

                lock (_lock)
                {
                    _lastCappedVolume[dev.Id] = capLinear;
                    _lastObservedVolume[dev.Id] = capLinear;
                }

                string displayName = !string.IsNullOrWhiteSpace(dev.CustomAlias)
                    ? dev.CustomAlias
                    : (!string.IsNullOrWhiteSpace(dev.DisplayName) ? dev.DisplayName : dev.Name);

                VolumeCapped?.Invoke(this, new SafeVolumeCappedEventArgs(dev.Id, displayName, previousVolume, capLinear));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[SafeVolume] EvaluateDevice failed", ex);
            }
        }

        private bool TryResolveCapLinear(AppSettings settings, SafeVolumeSettings sv, string deviceId, out float capLinear)
        {
            capLinear = 0f;
            bool isPro = _license == null || _license.IsPro;

            int capPercent = sv.CapPercent;

            if (isPro)
            {
                if (sv.ExemptDeviceIds != null &&
                    sv.ExemptDeviceIds.Any(id => string.Equals(id, deviceId, StringComparison.OrdinalIgnoreCase)))
                {
                    return false;
                }

                if (TryGetPerDeviceCap(sv.PerDeviceCapPercent, deviceId, out int perDeviceCap))
                {
                    capPercent = perDeviceCap;
                }

                if (sv.NightModeEnabled && IsNightTime(settings))
                {
                    capPercent = Math.Min(capPercent, sv.NightModeCapPercent);
                }
            }

            capLinear = Math.Clamp(capPercent, 1, 100) / 100f;
            return true;
        }

        private static bool TryGetPerDeviceCap(Dictionary<string, int>? map, string deviceId, out int cap)
        {
            cap = 0;
            if (map == null || map.Count == 0) return false;
            if (map.TryGetValue(deviceId, out cap)) return true;

            foreach (var kvp in map)
            {
                if (string.Equals(kvp.Key, deviceId, StringComparison.OrdinalIgnoreCase))
                {
                    cap = kvp.Value;
                    return true;
                }
            }

            return false;
        }

        private bool IsNightTime(AppSettings settings)
        {
            int hour = _clock().Hour;
            var nm = settings.General?.NightMode;
            if (nm != null && nm.Enabled)
            {
                return nm.StartHour > nm.EndHour
                    ? hour >= nm.StartHour || hour < nm.EndHour
                    : hour >= nm.StartHour && hour < nm.EndHour;
            }

            // Default overnight window when SafeVolume.NightModeEnabled is active: 23:00 - 06:00
            return hour >= 23 || hour < 6;
        }

        private void OnDevicesChanged(object? sender, EventArgs e)
        {
            if (_disposed) return;

            List<string> appeared;
            lock (_lock)
            {
                var active = _devices.GetActiveDevices(EDataFlow.eRender);
                var nowIds = new HashSet<string>(active.Select(d => d.Id), StringComparer.OrdinalIgnoreCase);

                appeared = nowIds.Where(id => !_knownRenderIds.Contains(id)).ToList();
                var disappeared = _knownRenderIds.Where(id => !nowIds.Contains(id)).ToList();

                _knownRenderIds = nowIds;

                // Clear per-session bypass state when a device disconnects so reconnecting re-enables protection.
                foreach (var id in disappeared)
                {
                    _userBypassedIds.Remove(id);
                    _lastCappedVolume.Remove(id);
                    _lastObservedVolume.Remove(id);
                }

                foreach (var dev in active)
                {
                    if (appeared.Contains(dev.Id, StringComparer.OrdinalIgnoreCase))
                    {
                        _userBypassedIds.Remove(dev.Id);
                        _lastCappedVolume.Remove(dev.Id);
                        _lastObservedVolume[dev.Id] = dev.MasterVolume;
                    }
                }
            }

            foreach (var id in appeared)
            {
                string captured = id;
                _schedule(StabilizationDelay, () =>
                {
                    if (!_disposed)
                    {
                        EvaluateDevice(captured);
                    }
                });
            }
        }

        private void OnVolumeChanged(object? sender, (string DeviceId, float Volume, bool IsMuted) e)
        {
            if (_disposed || string.IsNullOrWhiteSpace(e.DeviceId)) return;
            if (VolumeRampGuard.IsRamping(e.DeviceId)) return;

            lock (_lock)
            {
                bool hasCapped = _lastCappedVolume.TryGetValue(e.DeviceId, out float cappedVol);
                if (!hasCapped && !_knownRenderIds.Contains(e.DeviceId)) return;

                if (hasCapped && e.Volume > cappedVol + ManualRaiseMargin)
                {
                    _userBypassedIds.Add(e.DeviceId);
                }
                else if (_lastObservedVolume.TryGetValue(e.DeviceId, out float prevVol) &&
                         e.Volume > prevVol + ManualRaiseMargin)
                {
                    _userBypassedIds.Add(e.DeviceId);
                }

                _lastObservedVolume[e.DeviceId] = e.Volume;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _devices.DevicesChanged -= OnDevicesChanged;
            _devices.DeviceVolumeChanged -= OnVolumeChanged;
        }
    }
}
