using System;
using System.Collections.Generic;
using System.Linq;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public enum BluetoothHeadphoneKind
    {
        OverEar = 0,
        AirPods = 1,
        Earbuds = 2
    }

    public sealed record BluetoothConnectionSnapshot(
        string DeviceId,
        string DeviceName,
        BluetoothHeadphoneKind Kind,
        int? BatteryPercent,
        bool IsStereoProtected,
        string? ActiveMicId,
        string? ActiveMicName);

    /// <summary>
    /// Bluetooth Hands-Free (HFP/AG Audio) Stereo Guard &amp; Proactive Companion:
    /// Detects newly connected Bluetooth headphones, restores per-headphone connect volume,
    /// proactively routes capture to a per-headphone or best non-Bluetooth microphone via DeviceSwitch.SetInput (H-3)
    /// BEFORE any app triggers muffled 8kHz/16kHz Hands-Free mode, and raises BluetoothHeadphoneConnected.
    /// </summary>
    public sealed class BluetoothStereoGuardService : IDisposable
    {
        private static readonly string[] HandsFreeKeywords =
        [
            "hands-free", "handsfree", "ag audio", "headset (hands-free", "hfp"
        ];

        private static readonly string[] ExternalMicKeywords =
        [
            "usb", "yeti", "shure", "blue", "elgato", "rode", "hyperx", "razer",
            "fifine", "audio-technica", "condenser", "external", "webcam", "podcast"
        ];

        private static readonly string[] EarbudsKeywords =
        [
            "buds", "earbuds", "wf-", "beats fit", "jabra elite", "freebuds"
        ];

        private readonly IAudioDeviceService _deviceService;
        private readonly SettingsManager _settingsManager;
        private readonly Action<Action> _dispatch;
        private readonly object _lock = new();
        private readonly HashSet<string> _knownBtRenderIds = new(StringComparer.OrdinalIgnoreCase);
        private readonly TrailingDebouncer _volumeSaveDebouncer;

        private bool _started;
        private bool _disposed;
        private bool _isStereoProtectedActive;
        private bool _isRestoringVolume;
        private string? _lastNotifiedPairKey;
        private DateTime _lastNotifiedUtc = DateTime.MinValue;

        public event EventHandler<(string BluetoothHeadphoneName, string FallbackMicName)>? StereoProtected;
        public event EventHandler<BluetoothConnectionSnapshot>? BluetoothHeadphoneConnected;

        public BluetoothStereoGuardService(
            IAudioDeviceService deviceService,
            SettingsManager settingsManager,
            Action<Action>? dispatch = null)
        {
            _deviceService = deviceService ?? throw new ArgumentNullException(nameof(deviceService));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _dispatch = dispatch ?? (a => a());
            _volumeSaveDebouncer = new TrailingDebouncer(() =>
            {
                if (_disposed) return;
                try
                {
                    _settingsManager.SaveSettings(_settingsManager.CurrentSettings);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }, quietPeriodMs: 400, maxLatencyMs: 1200);
        }

        public bool IsEnabled => _settingsManager.CurrentSettings.SoundLab.BluetoothStereoGuardEnabled;

        public bool IsStereoProtectedActive
        {
            get { lock (_lock) return _isStereoProtectedActive; }
        }

        public static BluetoothHeadphoneKind ClassifyHeadphoneKind(string? deviceName)
        {
            if (string.IsNullOrWhiteSpace(deviceName))
                return BluetoothHeadphoneKind.OverEar;

            if (deviceName.IndexOf("airpods", StringComparison.OrdinalIgnoreCase) >= 0)
                return BluetoothHeadphoneKind.AirPods;

            foreach (var kw in EarbudsKeywords)
            {
                if (deviceName.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                    return BluetoothHeadphoneKind.Earbuds;
            }

            return BluetoothHeadphoneKind.OverEar;
        }

        public void Start()
        {
            lock (_lock)
            {
                if (_started || _disposed) return;
                _started = true;
            }

            SeedKnownBluetoothRenderDevices();

            _deviceService.DevicesChanged += OnDevicesChanged;
            _deviceService.DefaultDeviceChanged += OnDefaultDeviceChanged;
            _deviceService.DeviceVolumeChanged += OnDeviceVolumeChanged;
            _dispatch(() => Evaluate());
        }

        public void Stop()
        {
            lock (_lock)
            {
                if (!_started) return;
                _started = false;
                _isStereoProtectedActive = false;
                _knownBtRenderIds.Clear();
            }

            _volumeSaveDebouncer.Cancel();
            _deviceService.DevicesChanged -= OnDevicesChanged;
            _deviceService.DefaultDeviceChanged -= OnDefaultDeviceChanged;
            _deviceService.DeviceVolumeChanged -= OnDeviceVolumeChanged;
        }

        private void SeedKnownBluetoothRenderDevices()
        {
            try
            {
                var activeBt = _deviceService.GetActiveDevices(EDataFlow.eRender)
                    .Where(IsBluetoothRenderDevice)
                    .Select(d => d.Id);

                lock (_lock)
                {
                    _knownBtRenderIds.Clear();
                    foreach (var id in activeBt)
                    {
                        if (!string.IsNullOrWhiteSpace(id))
                            _knownBtRenderIds.Add(id);
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        public IReadOnlyList<AudioDeviceInfo> GetNonBluetoothCaptureDevices()
        {
            try
            {
                return _deviceService.GetActiveDevices(EDataFlow.eCapture)
                    .Where(d => !IsBluetoothHandsFreeMic(d))
                    .ToList();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return Array.Empty<AudioDeviceInfo>();
            }
        }

        public void SetPreferredMicForHeadphone(string btDeviceId, string? micId)
        {
            if (string.IsNullOrWhiteSpace(btDeviceId)) return;

            var map = _settingsManager.CurrentSettings.SoundLab.PerHeadphoneFallbackMicMap;
            if (string.IsNullOrWhiteSpace(micId))
            {
                map.Remove(btDeviceId);
            }
            else
            {
                map[btDeviceId] = micId;
            }

            _settingsManager.SaveSettings(_settingsManager.CurrentSettings);
        }

        /// <summary>
        /// Cycles through all active capture devices (non-BT mics first, then BT mic as explicit override),
        /// switches via DeviceSwitch.SetInput (H-3), persists per-headphone choice, and returns the selected mic.
        /// </summary>
        public AudioDeviceInfo? CycleFallbackMicForHeadphone(string btDeviceId)
        {
            if (_disposed || string.IsNullOrWhiteSpace(btDeviceId)) return null;

            IReadOnlyList<AudioDeviceInfo> allMics;
            AudioDeviceInfo? currentCapture;
            try
            {
                allMics = _deviceService.GetActiveDevices(EDataFlow.eCapture);
                currentCapture = _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                              ?? _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return null;
            }

            if (allMics.Count == 0) return null;

            var ordered = allMics.Where(d => !IsBluetoothHandsFreeMic(d))
                .Concat(allMics.Where(IsBluetoothHandsFreeMic))
                .ToList();

            string? currentId = currentCapture?.Id;
            if (string.IsNullOrWhiteSpace(currentId) &&
                _settingsManager.CurrentSettings.SoundLab.PerHeadphoneFallbackMicMap.TryGetValue(btDeviceId, out var savedId))
            {
                currentId = savedId;
            }

            int idx = string.IsNullOrWhiteSpace(currentId)
                ? -1
                : ordered.FindIndex(d => string.Equals(d.Id, currentId, StringComparison.OrdinalIgnoreCase));
            int nextIndex = idx >= 0 ? (idx + 1) % ordered.Count : 0;
            var nextMic = ordered[nextIndex];

            // Persist choice before switching so Evaluate() respects explicit BT mic override.
            SetPreferredMicForHeadphone(btDeviceId, nextMic.Id);

            // H-3: NEVER call _deviceService.SetDefaultDevice directly; always use DeviceSwitch.SetInput
            DeviceSwitch.SetInput(_deviceService, nextMic.Id);

            lock (_lock)
            {
                _isStereoProtectedActive = !IsBluetoothHandsFreeMic(nextMic);
            }

            return nextMic;
        }

        public BluetoothConnectionSnapshot? BuildConnectionSnapshot(string btDeviceId)
        {
            if (_disposed || string.IsNullOrWhiteSpace(btDeviceId)) return null;

            try
            {
                var btDevice = _deviceService.GetActiveDevices(EDataFlow.eRender)
                    .FirstOrDefault(d => string.Equals(d.Id, btDeviceId, StringComparison.OrdinalIgnoreCase));
                if (btDevice == null) return null;

                var activeMic = _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                             ?? _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole);

                string btName = GetFriendlyName(btDevice);
                bool isStereoProtected = activeMic != null && !IsBluetoothHandsFreeMic(activeMic);
                return new BluetoothConnectionSnapshot(
                    DeviceId: btDevice.Id,
                    DeviceName: btName,
                    Kind: ClassifyHeadphoneKind(btName),
                    BatteryPercent: btDevice.BatteryLevelPercent,
                    IsStereoProtected: isStereoProtected,
                    ActiveMicId: activeMic?.Id,
                    ActiveMicName: activeMic != null ? GetFriendlyName(activeMic) : null);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return null;
            }
        }

        /// <summary>
        /// Evaluates current default render &amp; capture endpoints.
        /// Also detects newly connected Bluetooth render devices to proactively restore volume &amp; switch capture.
        /// Returns true if a capture reroute was performed.
        /// </summary>
        public bool Evaluate()
        {
            if (_disposed) return false;

            bool proactivelySwitched = CheckForNewlyConnectedBluetoothDevices();

            if (!IsEnabled)
            {
                lock (_lock) _isStereoProtectedActive = false;
                return proactivelySwitched;
            }

            AudioDeviceInfo? defaultRender;
            AudioDeviceInfo? defaultCapture;
            IReadOnlyList<AudioDeviceInfo> captureDevices;

            try
            {
                defaultRender = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)
                             ?? _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole);
                defaultCapture = _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                              ?? _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole);
                captureDevices = _deviceService.GetActiveDevices(EDataFlow.eCapture);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return proactivelySwitched;
            }

            if (defaultRender == null || !IsBluetoothRenderDevice(defaultRender))
            {
                lock (_lock) _isStereoProtectedActive = false;
                return proactivelySwitched;
            }

            if (defaultCapture == null || !IsBluetoothHandsFreeMic(defaultCapture))
            {
                // Already using a non-Bluetooth mic while on Bluetooth headphones -> Stereo is protected!
                lock (_lock) _isStereoProtectedActive = defaultCapture != null;
                return proactivelySwitched;
            }

            // Respect explicit user override if they deliberately cycled to this Bluetooth mic for this headphone.
            var perHeadphoneMicMap = _settingsManager.CurrentSettings.SoundLab.PerHeadphoneFallbackMicMap;
            if (perHeadphoneMicMap.TryGetValue(defaultRender.Id, out string? explicitMicId) &&
                string.Equals(explicitMicId, defaultCapture.Id, StringComparison.OrdinalIgnoreCase))
            {
                lock (_lock) _isStereoProtectedActive = false;
                return proactivelySwitched;
            }

            var nonBtMics = captureDevices.Where(d => !IsBluetoothHandsFreeMic(d)).ToList();
            if (nonBtMics.Count == 0)
            {
                lock (_lock) _isStereoProtectedActive = false;
                return proactivelySwitched;
            }

            string? preferredId = ResolvePreferredMicId(defaultRender.Id);
            AudioDeviceInfo fallback = SelectBestFallbackMic(nonBtMics, preferredId);

            // H-3: NEVER call _deviceService.SetDefaultDevice directly; always use DeviceSwitch.SetInput
            DeviceSwitch.SetInput(_deviceService, fallback.Id);

            string btName = GetFriendlyName(defaultRender);
            string micName = GetFriendlyName(fallback);

            bool shouldNotify;
            lock (_lock)
            {
                _isStereoProtectedActive = true;
                string pairKey = $"{defaultRender.Id}|{fallback.Id}";
                DateTime now = DateTime.UtcNow;
                shouldNotify = !string.Equals(_lastNotifiedPairKey, pairKey, StringComparison.OrdinalIgnoreCase)
                            || (now - _lastNotifiedUtc).TotalSeconds >= 10;
                if (shouldNotify)
                {
                    _lastNotifiedPairKey = pairKey;
                    _lastNotifiedUtc = now;
                }
            }

            DiagnosticLogger.Instance.LogInfo($"[BluetoothStereoGuard] Protected A2DP stereo for '{btName}' by switching capture to '{micName}'.");

            if (shouldNotify)
            {
                try
                {
                    StereoProtected?.Invoke(this, (btName, micName));
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogError("[BluetoothStereoGuard] StereoProtected subscriber error", ex);
                }
            }

            return true;
        }

        private bool CheckForNewlyConnectedBluetoothDevices()
        {
            List<AudioDeviceInfo> newlyConnected = [];
            try
            {
                var activeBtRenders = _deviceService.GetActiveDevices(EDataFlow.eRender)
                    .Where(IsBluetoothRenderDevice)
                    .ToList();

                var activeIds = new HashSet<string>(
                    activeBtRenders.Where(d => !string.IsNullOrWhiteSpace(d.Id)).Select(d => d.Id),
                    StringComparer.OrdinalIgnoreCase);

                lock (_lock)
                {
                    if (!_started) return false;

                    // Remove disconnected BT devices so future reconnects trigger the companion flow.
                    _knownBtRenderIds.IntersectWith(activeIds);

                    foreach (var bt in activeBtRenders)
                    {
                        if (!string.IsNullOrWhiteSpace(bt.Id) && _knownBtRenderIds.Add(bt.Id))
                        {
                            newlyConnected.Add(bt);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return false;
            }

            bool switchedAny = false;
            foreach (var btDevice in newlyConnected)
            {
                if (HandleBluetoothHeadphoneConnected(btDevice))
                {
                    switchedAny = true;
                }
            }

            return switchedAny;
        }

        private bool HandleBluetoothHeadphoneConnected(AudioDeviceInfo btDevice)
        {
            bool switchedCapture = false;
            var soundLab = _settingsManager.CurrentSettings.SoundLab;

            // 1. Restore remembered connect volume if present (clamped 1..100).
            if (soundLab.PerHeadphoneConnectVolumeMap.TryGetValue(btDevice.Id, out int savedPct))
            {
                int clamped = Math.Clamp(savedPct, 1, 100);
                try
                {
                    _isRestoringVolume = true;
                    _deviceService.SetMasterVolume(btDevice.Id, clamped / 100f);
                    DiagnosticLogger.Instance.LogInfo($"[BluetoothStereoGuard] Restored connect volume {clamped}% for '{GetFriendlyName(btDevice)}'.");
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
                finally
                {
                    _isRestoringVolume = false;
                }
            }

            // 2. Proactively check capture BEFORE any app triggers Hands-Free 8kHz mode.
            AudioDeviceInfo? activeMic = null;
            try
            {
                var captureDevices = _deviceService.GetActiveDevices(EDataFlow.eCapture);
                var currentCapture = _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                                  ?? _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole);
                activeMic = currentCapture;

                if (IsEnabled && captureDevices.Count > 0)
                {
                    AudioDeviceInfo? targetMic = null;

                    if (soundLab.PerHeadphoneFallbackMicMap.TryGetValue(btDevice.Id, out string? perHeadphoneMicId) &&
                        !string.IsNullOrWhiteSpace(perHeadphoneMicId))
                    {
                        targetMic = captureDevices.FirstOrDefault(m =>
                            string.Equals(m.Id, perHeadphoneMicId, StringComparison.OrdinalIgnoreCase));
                    }

                    if (targetMic == null)
                    {
                        var nonBtMics = captureDevices.Where(d => !IsBluetoothHandsFreeMic(d)).ToList();
                        if (nonBtMics.Count > 0)
                        {
                            targetMic = SelectBestFallbackMic(nonBtMics, soundLab.PreferredFallbackMicId);
                        }
                    }

                    if (targetMic != null &&
                        (currentCapture == null || !string.Equals(currentCapture.Id, targetMic.Id, StringComparison.OrdinalIgnoreCase)))
                    {
                        // H-3: NEVER call _deviceService.SetDefaultDevice directly; always use DeviceSwitch.SetInput
                        DeviceSwitch.SetInput(_deviceService, targetMic.Id);
                        activeMic = targetMic;
                        switchedCapture = true;
                        DiagnosticLogger.Instance.LogInfo($"[BluetoothStereoGuard] Proactively routed capture to '{GetFriendlyName(targetMic)}' for '{GetFriendlyName(btDevice)}'.");
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            bool isStereoProtected = activeMic != null && !IsBluetoothHandsFreeMic(activeMic);
            lock (_lock)
            {
                _isStereoProtectedActive = isStereoProtected;
            }

            string btName = GetFriendlyName(btDevice);
            var snapshot = new BluetoothConnectionSnapshot(
                DeviceId: btDevice.Id,
                DeviceName: btName,
                Kind: ClassifyHeadphoneKind(btName),
                BatteryPercent: btDevice.BatteryLevelPercent,
                IsStereoProtected: isStereoProtected,
                ActiveMicId: activeMic?.Id,
                ActiveMicName: activeMic != null ? GetFriendlyName(activeMic) : null);

            try
            {
                BluetoothHeadphoneConnected?.Invoke(this, snapshot);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[BluetoothStereoGuard] BluetoothHeadphoneConnected subscriber error", ex);
            }

            return switchedCapture;
        }

        private string? ResolvePreferredMicId(string btDeviceId)
        {
            var soundLab = _settingsManager.CurrentSettings.SoundLab;
            if (soundLab.PerHeadphoneFallbackMicMap.TryGetValue(btDeviceId, out string? perHeadphoneId) &&
                !string.IsNullOrWhiteSpace(perHeadphoneId))
            {
                return perHeadphoneId;
            }
            return soundLab.PreferredFallbackMicId;
        }

        private static string GetFriendlyName(AudioDeviceInfo device) =>
            string.IsNullOrWhiteSpace(device.DisplayName) ? device.Name : device.DisplayName;

        public static bool IsBluetoothRenderDevice(AudioDeviceInfo device)
        {
            if (device.IsBluetooth) return true;
            string text = $"{device.Name} {device.DisplayName} {device.InterfaceName}";
            return text.IndexOf("bluetooth", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool IsBluetoothHandsFreeMic(AudioDeviceInfo device)
        {
            if (device.IsBluetooth) return true;
            string text = $"{device.Name} {device.DisplayName} {device.InterfaceName} {device.DeviceDescription}";
            foreach (var kw in HandsFreeKeywords)
            {
                if (text.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return text.IndexOf("bluetooth", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static AudioDeviceInfo SelectBestFallbackMic(List<AudioDeviceInfo> nonBtMics, string? preferredId)
        {
            if (!string.IsNullOrWhiteSpace(preferredId))
            {
                var preferred = nonBtMics.FirstOrDefault(m => string.Equals(m.Id, preferredId, StringComparison.OrdinalIgnoreCase));
                if (preferred != null) return preferred;
            }

            var external = nonBtMics.FirstOrDefault(m =>
            {
                string text = $"{m.Name} {m.DisplayName} {m.InterfaceName}";
                return ExternalMicKeywords.Any(kw => text.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0);
            });

            return external ?? nonBtMics[0];
        }

        private void OnDevicesChanged(object? sender, EventArgs e) => _dispatch(() => Evaluate());
        private void OnDefaultDeviceChanged(object? sender, (string DeviceId, ERole Role) e) => _dispatch(() => Evaluate());

        private void OnDeviceVolumeChanged(object? sender, (string DeviceId, float Volume, bool IsMuted) e)
        {
            if (_disposed || _isRestoringVolume || string.IsNullOrWhiteSpace(e.DeviceId)) return;

            bool isKnownBt;
            lock (_lock)
            {
                if (!_started) return;
                isKnownBt = _knownBtRenderIds.Contains(e.DeviceId);
            }

            if (!isKnownBt)
            {
                try
                {
                    var btDev = _deviceService.GetActiveDevices(EDataFlow.eRender)
                        .FirstOrDefault(d => string.Equals(d.Id, e.DeviceId, StringComparison.OrdinalIgnoreCase) && IsBluetoothRenderDevice(d));
                    if (btDev == null) return;
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                    return;
                }
            }

            int pct = Math.Clamp((int)Math.Round(e.Volume * 100f), 1, 100);
            var map = _settingsManager.CurrentSettings.SoundLab.PerHeadphoneConnectVolumeMap;
            if (map.TryGetValue(e.DeviceId, out int existing) && existing == pct)
                return;

            map[e.DeviceId] = pct;
            _volumeSaveDebouncer.Trigger();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            _volumeSaveDebouncer.Dispose();
        }
    }
}
