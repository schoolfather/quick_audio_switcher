using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Pro: when a new playback device appears (Bluetooth headphones connect, a USB headset is plugged in) make it
    /// the default output after a short stabilization window (500ms USB / 800ms Bluetooth); when that device goes away
    /// again, return to the device that was in use before.
    /// </summary>
    public sealed class DeviceConnectAutoSwitcher : IDisposable
    {
        private static readonly string[] ControllerKeywords =
            ["controller", "dualsense", "dualshock", "xbox", "gamepad", "wireless controller"];

        private readonly IAudioDeviceService _devices;
        private readonly SettingsManager _settingsManager;
        private readonly ILicenseService? _license;
        private readonly Action<Action> _dispatch;
        private readonly Action<TimeSpan, Action>? _schedule;
        private readonly bool _useStabilizationDelay;
        private readonly object _lock = new();

        private HashSet<string> _known = new(StringComparer.OrdinalIgnoreCase);
        private string? _lastKnownDefaultId;
        private string? _switchedToId;
        private string? _returnToId;
        private bool _started;
        private bool _disposed;

        /// <summary>Raised after an automatic switch: Connected=true when switching to a new device, false when returning.</summary>
        public event EventHandler<(AudioDeviceInfo Device, bool Connected)>? Switched;

        public DeviceConnectAutoSwitcher(IAudioDeviceService devices, SettingsManager settingsManager,
            ILicenseService? license = null, Action<Action>? dispatch = null, Action<TimeSpan, Action>? schedule = null)
        {
            _devices = devices ?? throw new ArgumentNullException(nameof(devices));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _license = license;
            _dispatch = dispatch ?? (a => a());
            _schedule = schedule;
            // Production (dispatch == null) uses 500ms/800ms stabilization; explicit synchronous test dispatch runs immediately unless schedule is supplied.
            _useStabilizationDelay = schedule != null || dispatch == null;
        }

        public bool IsEnabled =>
            _settingsManager.CurrentSettings.Devices.AutoSwitchOnConnect && (_license == null || _license.IsPro);

        public void Start()
        {
            lock (_lock)
            {
                if (_started) return;
                _started = true;
                _known = ActiveIds();
                _lastKnownDefaultId = _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id;
            }
            _devices.DevicesChanged += OnDevicesChanged;
            _devices.DefaultDeviceChanged += OnDefaultDeviceChanged;
        }

        private HashSet<string> ActiveIds() =>
            new(_devices.GetActiveDevices(EDataFlow.eRender).Select(d => d.Id), StringComparer.OrdinalIgnoreCase);

        private void OnDevicesChanged(object? sender, EventArgs e) => _dispatch(Evaluate);

        private void OnDefaultDeviceChanged(object? sender, (string DeviceId, ERole Role) e)
        {
            if (e.Role != ERole.eMultimedia) return;
            _dispatch(() =>
            {
                lock (_lock)
                {
                    if (!_known.Contains(e.DeviceId)) return;
                    _lastKnownDefaultId = e.DeviceId;

                    bool switchedStillPresent = _switchedToId != null && ActiveIds().Contains(_switchedToId);
                    if (switchedStillPresent && !string.Equals(e.DeviceId, _switchedToId, StringComparison.OrdinalIgnoreCase))
                    {
                        _switchedToId = null;
                        _returnToId = null;
                    }
                }
            });
        }

        /// <summary>Re-reads devices and applies the connect/disconnect rules. Public for tests.</summary>
        public void Evaluate()
        {
            AudioDeviceInfo? switchTo = null;
            AudioDeviceInfo? returnTo = null;
            string? pendingReturnId = null;

            lock (_lock)
            {
                var active = _devices.GetActiveDevices(EDataFlow.eRender).ToList();
                var ids = new HashSet<string>(active.Select(d => d.Id), StringComparer.OrdinalIgnoreCase);
                var added = ids.Where(id => !_known.Contains(id)).ToList();
                var removed = _known.Where(id => !ids.Contains(id)).ToList();
                _known = ids;

                if (!IsEnabled)
                {
                    _lastKnownDefaultId = _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id;
                    return;
                }

                // 1. The device we switched to went away: go back to what was used before.
                if (_switchedToId != null && removed.Any(id => string.Equals(id, _switchedToId, StringComparison.OrdinalIgnoreCase)))
                {
                    returnTo = active.FirstOrDefault(d => string.Equals(d.Id, _returnToId, StringComparison.OrdinalIgnoreCase));
                    _switchedToId = null;
                    _returnToId = null;
                }

                // 2. A new eligible device appeared: switch to it after stabilization.
                var candidate = active.FirstOrDefault(d => added.Any(id => string.Equals(id, d.Id, StringComparison.OrdinalIgnoreCase)) && IsEligible(d));
                if (candidate != null)
                {
                    pendingReturnId = returnTo?.Id ?? _lastKnownDefaultId;
                    if (string.Equals(pendingReturnId, candidate.Id, StringComparison.OrdinalIgnoreCase)) pendingReturnId = null;
                    switchTo = candidate;
                    returnTo = null;
                }
            }

            if (switchTo != null)
            {
                var targetDevice = switchTo;
                string? savedReturn = pendingReturnId;
                int stabilizationMs = IsBluetoothAudio(targetDevice) ? 800 : 500;

                async Task PerformConnectSwitchAsync()
                {
                    try
                    {
                        if (_disposed || !IsEnabled) return;
                        // Verify device is still active after stabilization window
                        var stillActive = _devices.GetActiveDevices(EDataFlow.eRender)
                            .FirstOrDefault(d => string.Equals(d.Id, targetDevice.Id, StringComparison.OrdinalIgnoreCase));
                        if (stillActive == null) return;

                        var current = _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);
                        bool alreadyDefault = string.Equals(current?.Id, stillActive.Id, StringComparison.OrdinalIgnoreCase);
                        bool ok = true;

                        if (!alreadyDefault)
                        {
                            bool linkComms = _settingsManager.CurrentSettings.Devices.KeepCommunicationsLinked;
                            var result = await DeviceSwitch.SetOutputAsync(_devices, stillActive.Id, linkComms).ConfigureAwait(false);
                            ok = result.Success;
                        }

                        if (ok)
                        {
                            lock (_lock)
                            {
                                _switchedToId = stillActive.Id;
                                _returnToId = savedReturn;
                                _lastKnownDefaultId = stillActive.Id;
                            }
                            Switched?.Invoke(this, (stillActive, true));
                        }
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogSwallowed(ex);
                    }
                }

                if (_useStabilizationDelay)
                {
                    if (_schedule != null)
                    {
                        _schedule(TimeSpan.FromMilliseconds(stabilizationMs), () => _ = PerformConnectSwitchAsync());
                    }
                    else
                    {
                        _ = Task.Delay(stabilizationMs).ContinueWith(_ => PerformConnectSwitchAsync(), TaskScheduler.Default).Unwrap();
                    }
                }
                else
                {
                    _ = PerformConnectSwitchAsync();
                }
                return;
            }

            if (returnTo != null)
            {
                var targetReturn = returnTo;
                _ = PerformReturnSwitchAsync(targetReturn);
            }

            lock (_lock)
            {
                _lastKnownDefaultId = _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id;
            }
        }

        private async Task PerformReturnSwitchAsync(AudioDeviceInfo returnTo)
        {
            try
            {
                if (_disposed || !IsEnabled) return;
                var current = _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);
                bool ok = true;
                if (!string.Equals(current?.Id, returnTo.Id, StringComparison.OrdinalIgnoreCase))
                {
                    bool linkComms = _settingsManager.CurrentSettings.Devices.KeepCommunicationsLinked;
                    var result = await DeviceSwitch.SetOutputAsync(_devices, returnTo.Id, linkComms).ConfigureAwait(false);
                    ok = result.Success;
                }
                if (ok)
                {
                    Switched?.Invoke(this, (returnTo, false));
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private static bool IsBluetoothAudio(AudioDeviceInfo device)
        {
            if (device.IsBluetooth) return true;
            string inst = device.InstanceId ?? "";
            return inst.Contains("BTHENUM", StringComparison.OrdinalIgnoreCase) ||
                   inst.Contains("BTHLEDevice", StringComparison.OrdinalIgnoreCase);
        }

        private bool IsEligible(AudioDeviceInfo device)
        {
            if (device.IsHidden) return false;
            var devices = _settingsManager.CurrentSettings.Devices;
            if (devices.HiddenDeviceIds.Any(id => string.Equals(id, device.Id, StringComparison.OrdinalIgnoreCase))) return false;
            if (devices.BlockedAutoHijackDeviceIds.Any(id => string.Equals(id, device.Id, StringComparison.OrdinalIgnoreCase))) return false;
            string name = (device.Name + " " + device.DisplayName).ToLowerInvariant();
            return !ControllerKeywords.Any(name.Contains);
        }

        public void Dispose()
        {
            _disposed = true;
            _devices.DevicesChanged -= OnDevicesChanged;
            _devices.DefaultDeviceChanged -= OnDefaultDeviceChanged;
        }
    }
}
