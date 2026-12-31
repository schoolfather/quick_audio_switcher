using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public class DeviceHijackGuard : IDeviceHijackGuard, IDisposable
    {
        private readonly SettingsManager? _settingsManager;
        private readonly IAudioDeviceService? _deviceService;
        private readonly ILicenseService? _licenseService;
        private readonly EventHandler<AppSettings>? _settingsChangedHandler;
        private readonly object _stateLock = new();

        private HashSet<string> _blockedIds = new(StringComparer.OrdinalIgnoreCase);
        private List<string> _blockedPatterns = [];
        private HashSet<string> _legacyBlockedIds = new(StringComparer.OrdinalIgnoreCase);
        private bool _preventAutoHijack = true;
        private bool _enableBtMitigation = true;

        private long _lastRevertTimestamp;
        private string? _lastRevertedDeviceId;
        private ERole _lastRevertedRole = ERole.eMultimedia;

        private long _lastMitigationTimestamp;
        private string? _lastMitigatedBtDeviceId;

        private readonly ConcurrentDictionary<EDataFlow, string> _inFlightReversions = new();

        public long LastRevertLatencyMs { get; private set; }

        public event EventHandler<HijackRevertedEventArgs>? HijackReverted;
        public event EventHandler<BluetoothHfpMitigatedEventArgs>? BluetoothHfpMitigated;

        // Built-in controller signatures (Sony DualSense, Microsoft Xbox, generic controllers)
        private static readonly string[] BuiltInControllerSignatures =
        [
            "054c",
            "045e",
            "dualsense",
            "wireless controller",
            "xbox controller",
            "xbox",
            "usb audio device"
        ];

        // Built-in display audio signatures (HDMI / DisplayPort without speakers)
        private static readonly string[] BuiltInDisplayAudioSignatures =
        [
            "nvidia high definition audio",
            "amd high definition audio",
            "intel(r) display audio",
            "intel display audio",
            "displayport",
            "hdmi"
        ];

        // Bluetooth hardware & protocol indicators
        private static readonly string[] BluetoothSignatures =
        [
            "bthenum",
            "bthhfenum",
            "bthledevice",
            "bthle",
            "bluetooth",
            "hands-free",
            "handsfree",
            "ag audio",
            "{0000110b",
            "{0000111e",
            "{00001108"
        ];

        public DeviceHijackGuard()
        {
            _preventAutoHijack = true;
            _enableBtMitigation = true;
        }

        public DeviceHijackGuard(AppSettings settings, IAudioDeviceService? deviceService = null, ILicenseService? licenseService = null)
        {
            _deviceService = deviceService;
            _licenseService = licenseService;
            UpdateSettings(settings);
        }

        public DeviceHijackGuard(SettingsManager settingsManager, IAudioDeviceService? deviceService = null, ILicenseService? licenseService = null)
        {
            _settingsManager = settingsManager;
            _deviceService = deviceService;
            _licenseService = licenseService;

            UpdateSettings(_settingsManager.CurrentSettings);
            _settingsChangedHandler = (_, s) => UpdateSettings(s);
            _settingsManager.SettingsChanged += _settingsChangedHandler;
        }

        public void UpdateSettings(AppSettings settings)
        {
            if (settings == null) return;

            lock (_stateLock)
            {
                _preventAutoHijack = settings.General.PreventAutoHijack;
                _enableBtMitigation = settings.General.EnableBluetoothHfpMitigation;

                _blockedIds = new HashSet<string>(settings.Devices.BlockedAutoHijackDeviceIds, StringComparer.OrdinalIgnoreCase);
                _blockedPatterns = new List<string>(settings.Devices.BlockedAutoHijackPatterns);

                _legacyBlockedIds = new HashSet<string>(
                    settings.Devices.DeviceMetadata
                        .Where(kvp => kvp.Value.PreventAutoHijack)
                        .Select(kvp => kvp.Key),
                    StringComparer.OrdinalIgnoreCase);
            }
        }

        public bool IsBlockedEndpoint(string deviceId, string deviceName)
        {
            if (string.IsNullOrWhiteSpace(deviceId) && string.IsNullOrWhiteSpace(deviceName))
                return false;

            lock (_stateLock)
            {
                if (!_preventAutoHijack) return false;

                // 1. Exact ID match (case-insensitive)
                if (!string.IsNullOrWhiteSpace(deviceId))
                {
                    if (_blockedIds.Contains(deviceId) || _legacyBlockedIds.Contains(deviceId))
                        return true;
                }

                string lowerId = deviceId?.ToLowerInvariant() ?? string.Empty;
                string lowerName = deviceName?.ToLowerInvariant() ?? string.Empty;

                // 2. Built-in controller signatures
                foreach (var sig in BuiltInControllerSignatures)
                {
                    if (lowerId.Contains(sig) || lowerName.Contains(sig))
                        return true;
                }

                // 3. Built-in display audio signatures (HDMI / DisplayPort)
                foreach (var sig in BuiltInDisplayAudioSignatures)
                {
                    if (lowerId.Contains(sig) || lowerName.Contains(sig))
                        return true;
                }

                // 4. User-configured patterns (wildcards)
                foreach (var pattern in _blockedPatterns)
                {
                    if (MatchesPattern(lowerId, pattern) || MatchesPattern(lowerName, pattern))
                        return true;
                }

                return false;
            }
        }

        public bool IsBluetoothDevice(string? deviceId, string? deviceName, string? instanceId = null, string? enumeratorName = null)
        {
            if (string.IsNullOrWhiteSpace(deviceId) &&
                string.IsNullOrWhiteSpace(deviceName) &&
                string.IsNullOrWhiteSpace(instanceId) &&
                string.IsNullOrWhiteSpace(enumeratorName))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(enumeratorName) &&
                enumeratorName.StartsWith("BTH", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string lowerInstance = instanceId?.ToLowerInvariant() ?? string.Empty;
            string lowerId = deviceId?.ToLowerInvariant() ?? string.Empty;
            string lowerName = deviceName?.ToLowerInvariant() ?? string.Empty;

            foreach (var sig in BluetoothSignatures)
            {
                if (lowerInstance.Contains(sig) || lowerId.Contains(sig) || lowerName.Contains(sig))
                    return true;
            }

            return false;
        }

        public string? ResolvePreferredCaptureDevice(
            string? configuredPreferredId,
            string? lastNonBluetoothCaptureId,
            IEnumerable<AudioDeviceInfo> activeCaptureDevices)
        {
            if (activeCaptureDevices == null) return null;

            var activeList = activeCaptureDevices
                .Where(d => d.DataFlow == EDataFlow.eCapture && d.State == DeviceState.Active)
                .ToList();

            if (activeList.Count == 0) return null;

            // 1. Configured preferred ID (if active; respect explicit user preference even if Bluetooth)
            if (!string.IsNullOrWhiteSpace(configuredPreferredId))
            {
                var match = activeList.FirstOrDefault(d =>
                    string.Equals(d.Id, configuredPreferredId, StringComparison.OrdinalIgnoreCase));
                if (match != null) return match.Id;
            }

            // 2. Last used non-Bluetooth capture device (if active and not Bluetooth)
            if (!string.IsNullOrWhiteSpace(lastNonBluetoothCaptureId))
            {
                var match = activeList.FirstOrDefault(d =>
                    string.Equals(d.Id, lastNonBluetoothCaptureId, StringComparison.OrdinalIgnoreCase) &&
                    !IsBluetoothDevice(d.Id, d.Name, d.InstanceId));
                if (match != null) return match.Id;
            }

            // 3. First available non-Bluetooth microphone
            var fallback = activeList.FirstOrDefault(d => !IsBluetoothDevice(d.Id, d.Name, d.InstanceId));
            return fallback?.Id;
        }

        public bool MitigateBluetoothHfp(
            EDataFlow flow,
            string deviceId,
            string deviceName,
            string? preferredCaptureId,
            Action<string, ERole> setCaptureAction)
        {
            // v4 Entitlement: Ignoring controller hijack & Bluetooth separate-mic mitigation is Free.

            if (flow != EDataFlow.eCapture)
                return false;

            lock (_stateLock)
            {
                if (!_enableBtMitigation)
                    return false;
            }

            if (!IsBluetoothDevice(deviceId, deviceName))
                return false;

            if (string.IsNullOrEmpty(preferredCaptureId) ||
                string.Equals(preferredCaptureId, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            long now = Stopwatch.GetTimestamp();
            lock (_stateLock)
            {
                // Debounce rapid dual eCommunications / eConsole dispatches (100 ms)
                if (string.Equals(_lastMitigatedBtDeviceId, deviceId, StringComparison.OrdinalIgnoreCase) &&
                    (now - _lastMitigationTimestamp) < (Stopwatch.Frequency / 10))
                {
                    return true;
                }

                _lastMitigatedBtDeviceId = deviceId;
                _lastMitigationTimestamp = now;
            }

            try
            {
                setCaptureAction(preferredCaptureId, ERole.eCommunications);
                setCaptureAction(preferredCaptureId, ERole.eConsole);
                Trace.WriteLine($"[DeviceHijackGuard] BT HFP mitigated: Bluetooth capture '{deviceId}' → preferred '{preferredCaptureId}'");
                BluetoothHfpMitigated?.Invoke(this, new BluetoothHfpMitigatedEventArgs(deviceId, preferredCaptureId));
                return true;
            }
            catch (Exception ex)
            {
                lock (_stateLock)
                {
                    _lastMitigatedBtDeviceId = null;
                    _lastMitigationTimestamp = 0;
                }
                Trace.WriteLine($"[DeviceHijackGuard] BT HFP mitigation failed: {ex.Message}");
                return false;
            }
        }

        public bool HandleDefaultDeviceChanged(
            EDataFlow flow,
            ERole role,
            string newDeviceId,
            string? expectedDeviceId,
            Action<string, ERole> revertAction)
        {
            // v4 Entitlement: Controller auto-hijack suppression is Free.

            lock (_stateLock)
            {
                if (!_preventAutoHijack) return false;
            }

            if (string.IsNullOrEmpty(expectedDeviceId)) return false;
            if (string.Equals(newDeviceId, expectedDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                _inFlightReversions.TryRemove(flow, out _);
                return false;
            }

            string deviceName = ResolveDeviceName(newDeviceId);
            if (!IsBlockedEndpoint(newDeviceId, deviceName)) return false;

            long now = Stopwatch.GetTimestamp();
            lock (_stateLock)
            {
                // Debounce & hysteresis cooldown: coalesce rapid notifications for the same device within 500 ms
                if (string.Equals(_lastRevertedDeviceId, newDeviceId, StringComparison.OrdinalIgnoreCase) &&
                    (now - _lastRevertTimestamp) < (Stopwatch.Frequency / 2))
                {
                    return true;
                }

                // Re-entrancy guard: if a revert is already in flight for this flow to expectedDeviceId
                if (_inFlightReversions.TryGetValue(flow, out var inFlight) &&
                    string.Equals(inFlight, expectedDeviceId, StringComparison.OrdinalIgnoreCase) &&
                    (now - _lastRevertTimestamp) < (Stopwatch.Frequency / 2))
                {
                    return true;
                }

                _lastRevertedDeviceId = newDeviceId;
                _lastRevertedRole = role;
                _lastRevertTimestamp = now;
                _inFlightReversions[flow] = expectedDeviceId;
            }

            var sw = Stopwatch.StartNew();
            try
            {
                revertAction(expectedDeviceId, role);
                sw.Stop();
                long latency = sw.ElapsedMilliseconds;
                LastRevertLatencyMs = latency;
                Trace.WriteLine($"[DeviceHijackGuard] Hijack reverted: blocked '{newDeviceId}' ({ResolveDeviceName(newDeviceId)}) → restored '{expectedDeviceId}' [flow={flow}, role={role}, latency={latency}ms]");
                HijackReverted?.Invoke(this, new HijackRevertedEventArgs(flow, role, newDeviceId, expectedDeviceId, latency));
                return true;
            }
            catch (Exception ex)
            {
                sw.Stop();
                LastRevertLatencyMs = sw.ElapsedMilliseconds;
                lock (_stateLock)
                {
                    _lastRevertedDeviceId = null;
                    _lastRevertedRole = default;
                    _lastRevertTimestamp = 0;
                }
                Trace.WriteLine($"[DeviceHijackGuard] Failed to revert to {expectedDeviceId}: {ex.Message}. Hot-unplug fallback: accepting new device.");
                return false;
            }
            finally
            {
                _inFlightReversions.TryRemove(flow, out _);
            }
        }

        private static bool MatchesPattern(string text, string pattern)
        {
            if (string.IsNullOrWhiteSpace(pattern)) return false;
            string cleanPattern = pattern.Trim().ToLowerInvariant().Trim('*');
            if (string.IsNullOrWhiteSpace(cleanPattern)) return false;
            return text.Contains(cleanPattern, StringComparison.OrdinalIgnoreCase);
        }

        private string ResolveDeviceName(string deviceId)
        {
            if (_deviceService != null)
            {
                try
                {
                    var active = _deviceService.GetActiveDevices(EDataFlow.eAll);
                    var found = active.FirstOrDefault(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase));
                    if (found != null) return found.Name;
                }
                catch (System.Exception swallowedEx1) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx1); }
            }
            return deviceId;
        }

        public void Dispose()
        {
            if (_settingsManager != null && _settingsChangedHandler != null)
            {
                _settingsManager.SettingsChanged -= _settingsChangedHandler;
            }
            GC.SuppressFinalize(this);
        }
    }
}
