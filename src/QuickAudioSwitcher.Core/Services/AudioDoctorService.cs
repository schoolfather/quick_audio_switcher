using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Detects and auto-fixes the 5 most common Windows audio issues:
    /// Bluetooth Hands-Free muffled mode, controller/display hijack, muted/low mic,
    /// unsafe headphone volume without Hearing Safety cap, and desynced default playback roles.
    /// Designed to be non-blocking (&lt;300 ms) and fully testable via optional injected delegates.
    /// </summary>
    public sealed class AudioDoctorService : IAudioDoctorService
    {
        public const int TotalChecksCount = 5;
        public const float LowMicVolumeThreshold = 0.35f;
        public const float DefaultRestoredMicVolume = 0.75f;
        public const float UnsafeHeadphoneVolumeThreshold = 0.85f;
        public const float ClampedHeadphoneVolume = 0.80f;
        public const int DefaultHearingSafetyCapPercent = 85;

        private static readonly string[] HandsFreeRenderKeywords =
        [
            "hands-free", "handsfree", "ag audio", "headset (hands-free", "hfp"
        ];

        private static readonly string[] ControllerKeywords =
        [
            "054c", "045e", "dualsense", "wireless controller", "xbox controller", "xbox"
        ];

        private static readonly string[] DisplayAudioKeywords =
        [
            "nvidia high definition audio",
            "nvidia display audio",
            "amd high definition audio",
            "amd display audio",
            "intel(r) display audio",
            "intel display audio",
            "displayport",
            "hdmi"
        ];

        private static readonly string[] HeadphoneKeywords =
        [
            "headphone", "headphones", "headset", "earphone", "earphones",
            "earbud", "earbuds", "airpods", "buds", "wh-", "wf-"
        ];

        private static readonly string[] PreferredExternalMicKeywords =
        [
            "usb", "yeti", "shure", "blue", "elgato", "rode", "hyperx", "razer",
            "fifine", "audio-technica", "condenser", "external", "webcam", "podcast"
        ];

        private static readonly string[] PreferredOutputKeywords =
        [
            "headphone", "headphones", "headset", "speakers", "speaker", "realtek", "dac", "airpods"
        ];

        private readonly IAudioDeviceService? _deviceService;
        private readonly SettingsManager? _settingsManager;
        private readonly HearingSafetyService? _hearingSafetyService;
        private readonly Func<EDataFlow, ERole, AudioDeviceInfo?> _getDefaultDevice;
        private readonly Func<EDataFlow, IReadOnlyList<AudioDeviceInfo>> _getActiveDevices;
        private readonly Action<string, EDataFlow, bool> _setDefaultDevice;
        private readonly Action<string, ERole> _setDefaultDeviceRole;
        private readonly Action<string, float> _setMasterVolume;
        private readonly Action<string, bool> _setMasterMute;
        private readonly Action _saveSettings;
        private readonly Func<AppSettings> _getSettings;
        private readonly bool _hasDeviceSource;

        public AudioDoctorService(
            IAudioDeviceService? deviceService = null,
            SettingsManager? settingsManager = null,
            HearingSafetyService? hearingSafetyService = null,
            Func<EDataFlow, ERole, AudioDeviceInfo?>? getDefaultDevice = null,
            Func<EDataFlow, IReadOnlyList<AudioDeviceInfo>>? getActiveDevices = null,
            Action<string, EDataFlow, bool>? setDefaultDevice = null,
            Action<string, ERole>? setDefaultDeviceRole = null,
            Action<string, float>? setMasterVolume = null,
            Action<string, bool>? setMasterMute = null,
            Action? saveSettings = null,
            Func<AppSettings>? getSettings = null)
        {
            _deviceService = deviceService;
            _settingsManager = settingsManager;
            _hearingSafetyService = hearingSafetyService;
            _hasDeviceSource = deviceService != null || getDefaultDevice != null || getActiveDevices != null;

            _getDefaultDevice = getDefaultDevice ?? ((flow, role) =>
                _deviceService?.GetDefaultDevice(flow, role));

            _getActiveDevices = getActiveDevices ?? (flow =>
                _deviceService != null ? _deviceService.GetActiveDevices(flow) : Array.Empty<AudioDeviceInfo>());

            _setDefaultDevice = setDefaultDevice ?? ((deviceId, flow, linkComms) =>
            {
                if (_deviceService == null) return;
                if (flow == EDataFlow.eRender)
                    DeviceSwitch.SetOutput(_deviceService, deviceId, linkComms);
                else
                    DeviceSwitch.SetInput(_deviceService, deviceId);
            });

            _setDefaultDeviceRole = setDefaultDeviceRole ?? ((deviceId, role) =>
            {
                if (_deviceService == null) return;
                DeviceSwitch.SetRoleDirect(_deviceService, deviceId, role);
            });

            _setMasterVolume = setMasterVolume ?? ((deviceId, volume) =>
                _deviceService?.SetMasterVolume(deviceId, Math.Clamp(volume, 0f, 1f)));

            _setMasterMute = setMasterMute ?? ((deviceId, muted) =>
                _deviceService?.SetMasterMute(deviceId, muted));

            _getSettings = getSettings ?? (() => _settingsManager?.CurrentSettings ?? new AppSettings());

            _saveSettings = saveSettings ?? (() =>
            {
                if (_settingsManager == null) return;
                try
                {
                    _settingsManager.SaveSettings(_settingsManager.CurrentSettings);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            });
        }

        public AudioDoctorReport Scan()
        {
            var sw = Stopwatch.StartNew();
            if (!_hasDeviceSource)
            {
                sw.Stop();
                return new AudioDoctorReport(DateTime.UtcNow, 0, sw.ElapsedMilliseconds, Array.Empty<AudioDoctorIssue>());
            }

            var issues = new List<AudioDoctorIssue>(TotalChecksCount);
            AppSettings settings;
            IReadOnlyList<AudioDeviceInfo> renderDevices;
            IReadOnlyList<AudioDeviceInfo> captureDevices;
            AudioDeviceInfo? defaultRenderMultimedia;
            AudioDeviceInfo? defaultRenderComms;
            AudioDeviceInfo? defaultCapture;

            try
            {
                settings = _getSettings();
                renderDevices = SafeGetActive(EDataFlow.eRender);
                captureDevices = SafeGetActive(EDataFlow.eCapture);
                defaultRenderMultimedia = SafeGetDefault(EDataFlow.eRender, ERole.eMultimedia)
                                       ?? SafeGetDefault(EDataFlow.eRender, ERole.eConsole);
                defaultRenderComms = SafeGetDefault(EDataFlow.eRender, ERole.eCommunications);
                defaultCapture = SafeGetDefault(EDataFlow.eCapture, ERole.eCommunications)
                              ?? SafeGetDefault(EDataFlow.eCapture, ERole.eConsole);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                sw.Stop();
                return new AudioDoctorReport(DateTime.UtcNow, 0, sw.ElapsedMilliseconds, Array.Empty<AudioDoctorIssue>());
            }

            // 1. Bluetooth Hands-Free (muffled mono audio)
            var btIssue = DetectBluetoothHandsFree(defaultRenderMultimedia, defaultCapture, renderDevices, captureDevices, settings);
            if (btIssue != null) issues.Add(btIssue);

            // 2. Controller or Display (HDMI/DP) audio hijack
            var hijackIssue = DetectControllerOrDisplayHijack(defaultRenderMultimedia, renderDevices, settings);
            if (hijackIssue != null) issues.Add(hijackIssue);

            // 3. Default microphone muted or too quiet
            var micIssue = DetectMicMutedOrTooLow(defaultCapture, settings);
            if (micIssue != null) issues.Add(micIssue);

            // 4. Headphone/Bluetooth volume unsafe with Hearing Safety cap disabled
            var volumeIssue = DetectHeadphoneVolumeUnsafe(defaultRenderMultimedia, settings);
            if (volumeIssue != null) issues.Add(volumeIssue);

            // 5. Default playback roles desynced (eMultimedia != eCommunications)
            var roleIssue = DetectDefaultRolesDesynced(defaultRenderMultimedia, defaultRenderComms);
            if (roleIssue != null) issues.Add(roleIssue);

            sw.Stop();
            return new AudioDoctorReport(DateTime.UtcNow, TotalChecksCount, sw.ElapsedMilliseconds, issues);
        }

        public AudioDoctorFixResult FixIssue(AudioDoctorIssue issue)
        {
            if (issue == null)
            {
                return new AudioDoctorFixResult(AudioDoctorIssueKind.DefaultRolesDesynced, false, "No issue provided.");
            }

            try
            {
                return issue.Kind switch
                {
                    AudioDoctorIssueKind.BluetoothHandsFreeMuffled => FixBluetoothHandsFree(issue),
                    AudioDoctorIssueKind.ControllerOrDisplayHijack => FixControllerOrDisplayHijack(issue),
                    AudioDoctorIssueKind.MicMutedOrTooLow => FixMicMutedOrTooLow(issue),
                    AudioDoctorIssueKind.HeadphoneVolumeUnsafe => FixHeadphoneVolumeUnsafe(issue),
                    AudioDoctorIssueKind.DefaultRolesDesynced => FixDefaultRolesDesynced(issue),
                    _ => new AudioDoctorFixResult(issue.Kind, false, "Unsupported issue kind.")
                };
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError($"[AudioDoctor] FixIssue failed for {issue.Kind}", ex);
                return new AudioDoctorFixResult(issue.Kind, false, ex.Message);
            }
        }

        public IReadOnlyList<AudioDoctorFixResult> FixAll(AudioDoctorReport report)
        {
            if (report == null || report.Issues.Count == 0)
            {
                return Array.Empty<AudioDoctorFixResult>();
            }

            var results = new List<AudioDoctorFixResult>(report.Issues.Count);
            foreach (var issue in report.Issues)
            {
                results.Add(FixIssue(issue));
            }
            return results;
        }

        private AudioDoctorIssue? DetectBluetoothHandsFree(
            AudioDeviceInfo? defaultRender,
            AudioDeviceInfo? defaultCapture,
            IReadOnlyList<AudioDeviceInfo> renderDevices,
            IReadOnlyList<AudioDeviceInfo> captureDevices,
            AppSettings settings)
        {
            bool renderIsHfp = defaultRender != null && IsHandsFreeRenderDevice(defaultRender);
            bool captureIsHfp = defaultCapture != null && BluetoothStereoGuardService.IsBluetoothHandsFreeMic(defaultCapture);

            if (!renderIsHfp && !captureIsHfp)
                return null;

            AudioDeviceInfo? a2dpRender = renderIsHfp
                ? SelectBestA2dpStereoRender(defaultRender!, renderDevices)
                : null;

            AudioDeviceInfo? fallbackMic = captureIsHfp
                ? SelectBestNonBluetoothMic(defaultRender, captureDevices, settings)
                : null;

            // Only report when there is an actionable switch available (guarantees idempotent FixIssue/FixAll).
            if (a2dpRender == null && fallbackMic == null)
                return null;

            string affectedName = renderIsHfp
                ? FriendlyName(defaultRender!)
                : FriendlyName(defaultCapture!);

            string? affectedId = renderIsHfp ? defaultRender!.Id : defaultCapture!.Id;
            AudioDeviceInfo? recommended = a2dpRender ?? fallbackMic;

            string detail = (a2dpRender != null, fallbackMic != null) switch
            {
                (true, true) => $"'{affectedName}' is stuck in muffled Hands-Free mode. Switch playback to '{FriendlyName(a2dpRender!)}' and mic to '{FriendlyName(fallbackMic!)}', and enable Bluetooth Stereo Guard.",
                (true, false) => $"'{FriendlyName(defaultRender!)}' is using Hands-Free mono output. Switch playback to '{FriendlyName(a2dpRender!)}' and enable Bluetooth Stereo Guard.",
                _ => $"Bluetooth mic '{FriendlyName(defaultCapture!)}' can force muffled Hands-Free audio. Switch mic to '{FriendlyName(fallbackMic!)}' and enable Bluetooth Stereo Guard."
            };

            return new AudioDoctorIssue(
                Kind: AudioDoctorIssueKind.BluetoothHandsFreeMuffled,
                Severity: AudioDoctorSeverity.Critical,
                Title: "Bluetooth Hands-Free muffled mode",
                Detail: detail,
                FixLabel: "Restore Stereo",
                AffectedDeviceId: affectedId,
                AffectedDeviceName: affectedName,
                RecommendedDeviceId: recommended?.Id,
                RecommendedDeviceName: recommended != null ? FriendlyName(recommended) : null);
        }

        private AudioDoctorIssue? DetectControllerOrDisplayHijack(
            AudioDeviceInfo? defaultRender,
            IReadOnlyList<AudioDeviceInfo> renderDevices,
            AppSettings settings)
        {
            if (defaultRender == null)
                return null;

            if (!IsControllerOrDisplayHijackDevice(defaultRender, settings))
                return null;

            var bestSpeakerOrHeadphone = SelectBestRealRenderDevice(defaultRender.Id, renderDevices, settings);
            if (bestSpeakerOrHeadphone == null)
                return null;

            string affectedName = FriendlyName(defaultRender);
            string recommendedName = FriendlyName(bestSpeakerOrHeadphone);

            return new AudioDoctorIssue(
                Kind: AudioDoctorIssueKind.ControllerOrDisplayHijack,
                Severity: AudioDoctorSeverity.Warning,
                Title: "Playback hijacked by controller or display",
                Detail: $"Default output is '{affectedName}'. Switch back to '{recommendedName}' and enable Auto-Hijack Guard.",
                FixLabel: "Switch Back",
                AffectedDeviceId: defaultRender.Id,
                AffectedDeviceName: affectedName,
                RecommendedDeviceId: bestSpeakerOrHeadphone.Id,
                RecommendedDeviceName: recommendedName);
        }

        private AudioDoctorIssue? DetectMicMutedOrTooLow(AudioDeviceInfo? defaultCapture, AppSettings settings)
        {
            if (defaultCapture == null)
                return null;

            bool isMuted = defaultCapture.IsMuted;
            bool isTooLow = defaultCapture.MasterVolume < LowMicVolumeThreshold;

            if (!isMuted && !isTooLow)
                return null;

            string micName = FriendlyName(defaultCapture);
            int currentPct = (int)Math.Round(Math.Clamp(defaultCapture.MasterVolume, 0f, 1f) * 100f);
            int targetPct = ResolveRestoredMicVolumePercent(settings);

            string detail = isMuted
                ? $"Default mic '{micName}' is muted. Unmute and set level to {targetPct}%."
                : $"Default mic '{micName}' is very quiet ({currentPct}%). Restore level to {targetPct}%.";

            return new AudioDoctorIssue(
                Kind: AudioDoctorIssueKind.MicMutedOrTooLow,
                Severity: isMuted ? AudioDoctorSeverity.Critical : AudioDoctorSeverity.Warning,
                Title: isMuted ? "Microphone is muted" : "Microphone volume is too low",
                Detail: detail,
                FixLabel: isMuted ? "Unmute Mic" : "Restore Mic",
                AffectedDeviceId: defaultCapture.Id,
                AffectedDeviceName: micName,
                RecommendedDeviceId: defaultCapture.Id,
                RecommendedDeviceName: micName);
        }

        private AudioDoctorIssue? DetectHeadphoneVolumeUnsafe(AudioDeviceInfo? defaultRender, AppSettings settings)
        {
            if (defaultRender == null)
                return null;

            if (settings.HearingSafety?.EnableMaxVolumeCap == true)
                return null;

            if (!IsHeadphoneOrBluetoothOutput(defaultRender))
                return null;

            if (defaultRender.MasterVolume <= UnsafeHeadphoneVolumeThreshold)
                return null;

            string deviceName = FriendlyName(defaultRender);
            int currentPct = (int)Math.Round(Math.Clamp(defaultRender.MasterVolume, 0f, 1f) * 100f);

            return new AudioDoctorIssue(
                Kind: AudioDoctorIssueKind.HeadphoneVolumeUnsafe,
                Severity: AudioDoctorSeverity.Warning,
                Title: "Headphone volume above safe limit",
                Detail: $"'{deviceName}' is at {currentPct}% with Hearing Safety cap disabled. Lower to 80% and enable an 85% cap.",
                FixLabel: "Enable Safe Cap",
                AffectedDeviceId: defaultRender.Id,
                AffectedDeviceName: deviceName,
                RecommendedDeviceId: defaultRender.Id,
                RecommendedDeviceName: deviceName);
        }

        private AudioDoctorIssue? DetectDefaultRolesDesynced(
            AudioDeviceInfo? defaultRenderMultimedia,
            AudioDeviceInfo? defaultRenderComms)
        {
            if (defaultRenderMultimedia == null || defaultRenderComms == null)
                return null;

            if (string.Equals(defaultRenderMultimedia.Id, defaultRenderComms.Id, StringComparison.OrdinalIgnoreCase))
                return null;

            string mediaName = FriendlyName(defaultRenderMultimedia);
            string commsName = FriendlyName(defaultRenderComms);

            return new AudioDoctorIssue(
                Kind: AudioDoctorIssueKind.DefaultRolesDesynced,
                Severity: AudioDoctorSeverity.Info,
                Title: "Default and call outputs are out of sync",
                Detail: $"Media uses '{mediaName}' while calls use '{commsName}'. Align communications output to '{mediaName}'.",
                FixLabel: "Align Outputs",
                AffectedDeviceId: defaultRenderComms.Id,
                AffectedDeviceName: commsName,
                RecommendedDeviceId: defaultRenderMultimedia.Id,
                RecommendedDeviceName: mediaName);
        }

        private AudioDoctorFixResult FixBluetoothHandsFree(AudioDoctorIssue issue)
        {
            var settings = _getSettings();
            var renderDevices = SafeGetActive(EDataFlow.eRender);
            var captureDevices = SafeGetActive(EDataFlow.eCapture);
            var defaultRender = SafeGetDefault(EDataFlow.eRender, ERole.eMultimedia)
                             ?? SafeGetDefault(EDataFlow.eRender, ERole.eConsole);
            var defaultCapture = SafeGetDefault(EDataFlow.eCapture, ERole.eCommunications)
                              ?? SafeGetDefault(EDataFlow.eCapture, ERole.eConsole);

            var actions = new List<string>();
            bool changedAny = false;

            if (defaultCapture != null && BluetoothStereoGuardService.IsBluetoothHandsFreeMic(defaultCapture))
            {
                var fallbackMic = SelectBestNonBluetoothMic(defaultRender, captureDevices, settings);
                if (fallbackMic != null)
                {
                    _setDefaultDevice(fallbackMic.Id, EDataFlow.eCapture, true);
                    actions.Add($"mic -> {FriendlyName(fallbackMic)}");
                    changedAny = true;
                }
            }

            if (defaultRender != null && IsHandsFreeRenderDevice(defaultRender))
            {
                var a2dpRender = SelectBestA2dpStereoRender(defaultRender, renderDevices);
                if (a2dpRender != null)
                {
                    _setDefaultDevice(a2dpRender.Id, EDataFlow.eRender, true);
                    actions.Add($"output -> {FriendlyName(a2dpRender)}");
                    changedAny = true;
                }
            }

            bool settingsChanged = false;
            if (!settings.SoundLab.BluetoothStereoGuardEnabled)
            {
                settings.SoundLab.BluetoothStereoGuardEnabled = true;
                settingsChanged = true;
            }
            if (!settings.General.EnableBluetoothHfpMitigation)
            {
                settings.General.EnableBluetoothHfpMitigation = true;
                settingsChanged = true;
            }
            if (settingsChanged)
            {
                _saveSettings();
                actions.Add("Bluetooth Stereo Guard enabled");
                changedAny = true;
            }

            string summary = changedAny
                ? $"Bluetooth stereo restored ({string.Join(", ", actions)})."
                : "Bluetooth stereo already healthy.";
            return new AudioDoctorFixResult(AudioDoctorIssueKind.BluetoothHandsFreeMuffled, changedAny, summary);
        }

        private AudioDoctorFixResult FixControllerOrDisplayHijack(AudioDoctorIssue issue)
        {
            var settings = _getSettings();
            var renderDevices = SafeGetActive(EDataFlow.eRender);
            var defaultRender = SafeGetDefault(EDataFlow.eRender, ERole.eMultimedia)
                             ?? SafeGetDefault(EDataFlow.eRender, ERole.eConsole);

            AudioDeviceInfo? target = null;
            if (!string.IsNullOrWhiteSpace(issue.RecommendedDeviceId))
            {
                target = renderDevices.FirstOrDefault(d =>
                    string.Equals(d.Id, issue.RecommendedDeviceId, StringComparison.OrdinalIgnoreCase) &&
                    !IsControllerOrDisplayHijackDevice(d, settings));
            }
            target ??= SelectBestRealRenderDevice(defaultRender?.Id ?? string.Empty, renderDevices, settings);

            bool changedAny = false;
            var actions = new List<string>();

            if (target != null && (defaultRender == null || !string.Equals(defaultRender.Id, target.Id, StringComparison.OrdinalIgnoreCase)))
            {
                _setDefaultDevice(target.Id, EDataFlow.eRender, true);
                actions.Add($"output -> {FriendlyName(target)}");
                changedAny = true;
            }

            if (!settings.General.PreventAutoHijack)
            {
                settings.General.PreventAutoHijack = true;
                _saveSettings();
                actions.Add("Auto-Hijack Guard enabled");
                changedAny = true;
            }

            string summary = changedAny
                ? $"Playback restored ({string.Join(", ", actions)})."
                : "No hijack fix needed.";
            return new AudioDoctorFixResult(AudioDoctorIssueKind.ControllerOrDisplayHijack, changedAny, summary);
        }

        private AudioDoctorFixResult FixMicMutedOrTooLow(AudioDoctorIssue issue)
        {
            var settings = _getSettings();
            var defaultCapture = SafeGetDefault(EDataFlow.eCapture, ERole.eCommunications)
                              ?? SafeGetDefault(EDataFlow.eCapture, ERole.eConsole);

            string? targetId = defaultCapture?.Id ?? issue.AffectedDeviceId;
            if (string.IsNullOrWhiteSpace(targetId))
            {
                return new AudioDoctorFixResult(AudioDoctorIssueKind.MicMutedOrTooLow, false, "No active microphone found.");
            }

            bool isMuted = defaultCapture?.IsMuted ?? false;
            float currentVol = defaultCapture?.MasterVolume ?? 0f;
            int targetPct = ResolveRestoredMicVolumePercent(settings);
            float targetVol = targetPct / 100f;

            bool changedAny = false;
            if (isMuted)
            {
                _setMasterMute(targetId, false);
                changedAny = true;
            }
            if (currentVol < LowMicVolumeThreshold || isMuted)
            {
                _setMasterVolume(targetId, targetVol);
                changedAny = true;
            }

            string micName = defaultCapture != null ? FriendlyName(defaultCapture) : (issue.AffectedDeviceName ?? targetId);
            string summary = changedAny
                ? $"'{micName}' unmuted and restored to {targetPct}%."
                : $"'{micName}' is already unmuted at safe level.";
            return new AudioDoctorFixResult(AudioDoctorIssueKind.MicMutedOrTooLow, changedAny, summary);
        }

        private AudioDoctorFixResult FixHeadphoneVolumeUnsafe(AudioDoctorIssue issue)
        {
            var settings = _getSettings();
            var defaultRender = SafeGetDefault(EDataFlow.eRender, ERole.eMultimedia)
                             ?? SafeGetDefault(EDataFlow.eRender, ERole.eConsole);

            string? targetId = defaultRender?.Id ?? issue.AffectedDeviceId;
            bool changedAny = false;

            if (!string.IsNullOrWhiteSpace(targetId) && (defaultRender == null || defaultRender.MasterVolume > ClampedHeadphoneVolume + 0.001f))
            {
                _setMasterVolume(targetId, ClampedHeadphoneVolume);
                changedAny = true;
            }

            settings.HearingSafety ??= new HearingSafetySettings();
            if (!settings.HearingSafety.EnableMaxVolumeCap || settings.HearingSafety.MaxVolumeCapPercent != DefaultHearingSafetyCapPercent)
            {
                settings.HearingSafety.EnableMaxVolumeCap = true;
                settings.HearingSafety.MaxVolumeCapPercent = DefaultHearingSafetyCapPercent;
                _saveSettings();
                changedAny = true;
            }

            _hearingSafetyService?.EnforceCurrentDefaultVolume();

            string devName = defaultRender != null ? FriendlyName(defaultRender) : (issue.AffectedDeviceName ?? "headphones");
            string summary = changedAny
                ? $"'{devName}' lowered to 80% and Hearing Safety cap enabled at 85%."
                : "Hearing Safety cap already enabled.";
            return new AudioDoctorFixResult(AudioDoctorIssueKind.HeadphoneVolumeUnsafe, changedAny, summary);
        }

        private AudioDoctorFixResult FixDefaultRolesDesynced(AudioDoctorIssue issue)
        {
            var defaultRenderMultimedia = SafeGetDefault(EDataFlow.eRender, ERole.eMultimedia)
                                       ?? SafeGetDefault(EDataFlow.eRender, ERole.eConsole);
            var defaultRenderComms = SafeGetDefault(EDataFlow.eRender, ERole.eCommunications);

            string? targetId = defaultRenderMultimedia?.Id ?? issue.RecommendedDeviceId;
            if (string.IsNullOrWhiteSpace(targetId))
            {
                return new AudioDoctorFixResult(AudioDoctorIssueKind.DefaultRolesDesynced, false, "No default playback device found.");
            }

            if (defaultRenderComms != null && string.Equals(defaultRenderComms.Id, targetId, StringComparison.OrdinalIgnoreCase))
            {
                return new AudioDoctorFixResult(AudioDoctorIssueKind.DefaultRolesDesynced, false, "Default playback roles are already aligned.");
            }

            _setDefaultDeviceRole(targetId, ERole.eCommunications);

            string name = defaultRenderMultimedia != null ? FriendlyName(defaultRenderMultimedia) : (issue.RecommendedDeviceName ?? targetId);
            return new AudioDoctorFixResult(
                AudioDoctorIssueKind.DefaultRolesDesynced,
                true,
                $"Aligned communications output to '{name}'.");
        }

        private AudioDeviceInfo? SafeGetDefault(EDataFlow flow, ERole role)
        {
            try
            {
                return _getDefaultDevice(flow, role);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return null;
            }
        }

        private IReadOnlyList<AudioDeviceInfo> SafeGetActive(EDataFlow flow)
        {
            try
            {
                return _getActiveDevices(flow) ?? Array.Empty<AudioDeviceInfo>();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return Array.Empty<AudioDeviceInfo>();
            }
        }

        private static int ResolveRestoredMicVolumePercent(AppSettings settings)
        {
            if (settings.Devices.MicLockEnabled && settings.Devices.MicLockLevelPercent > 0)
            {
                return Math.Clamp(settings.Devices.MicLockLevelPercent, 35, 100);
            }
            return (int)Math.Round(DefaultRestoredMicVolume * 100f);
        }

        private static bool IsHandsFreeRenderDevice(AudioDeviceInfo device)
        {
            string text = $"{device.Name} {device.DisplayName} {device.InterfaceName} {device.DeviceDescription}";
            foreach (var kw in HandsFreeRenderKeywords)
            {
                if (text.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static AudioDeviceInfo? SelectBestA2dpStereoRender(AudioDeviceInfo hfpRender, IReadOnlyList<AudioDeviceInfo> renderDevices)
        {
            var candidates = renderDevices
                .Where(d => !string.Equals(d.Id, hfpRender.Id, StringComparison.OrdinalIgnoreCase)
                         && !IsHandsFreeRenderDevice(d)
                         && BluetoothStereoGuardService.IsBluetoothRenderDevice(d))
                .ToList();

            if (candidates.Count == 0)
                return null;

            string baseToken = ExtractDeviceBaseToken(FriendlyName(hfpRender));
            if (!string.IsNullOrEmpty(baseToken))
            {
                var matchingPair = candidates.FirstOrDefault(d =>
                    FriendlyName(d).IndexOf(baseToken, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    d.Name.IndexOf(baseToken, StringComparison.OrdinalIgnoreCase) >= 0);
                if (matchingPair != null)
                    return matchingPair;
            }

            return candidates[0];
        }

        private static AudioDeviceInfo? SelectBestNonBluetoothMic(
            AudioDeviceInfo? defaultRender,
            IReadOnlyList<AudioDeviceInfo> captureDevices,
            AppSettings settings)
        {
            var nonBtMics = captureDevices
                .Where(d => !BluetoothStereoGuardService.IsBluetoothHandsFreeMic(d))
                .ToList();

            if (nonBtMics.Count == 0)
                return null;

            if (defaultRender != null &&
                settings.SoundLab.PerHeadphoneFallbackMicMap.TryGetValue(defaultRender.Id, out var perHeadphoneId) &&
                !string.IsNullOrWhiteSpace(perHeadphoneId))
            {
                var match = nonBtMics.FirstOrDefault(d => string.Equals(d.Id, perHeadphoneId, StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }

            if (!string.IsNullOrWhiteSpace(settings.SoundLab.PreferredFallbackMicId))
            {
                var match = nonBtMics.FirstOrDefault(d => string.Equals(d.Id, settings.SoundLab.PreferredFallbackMicId, StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }

            var external = nonBtMics.FirstOrDefault(d =>
            {
                string text = $"{d.Name} {d.DisplayName} {d.InterfaceName}";
                return PreferredExternalMicKeywords.Any(kw => text.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0);
            });

            return external ?? nonBtMics[0];
        }

        private static bool IsControllerOrDisplayHijackDevice(AudioDeviceInfo device, AppSettings settings)
        {
            // Reuse DeviceHijackGuard for user-configured blocked IDs, metadata, and wildcard patterns.
            var clone = new AppSettings
            {
                General = new GeneralSettings { PreventAutoHijack = true },
                Devices = new DevicesSettings
                {
                    BlockedAutoHijackDeviceIds = new List<string>(settings.Devices.BlockedAutoHijackDeviceIds),
                    BlockedAutoHijackPatterns = new List<string>(settings.Devices.BlockedAutoHijackPatterns),
                    DeviceMetadata = new Dictionary<string, DeviceMetadata>(settings.Devices.DeviceMetadata, StringComparer.OrdinalIgnoreCase)
                }
            };

            string text = $"{device.Id} {device.Name} {device.DisplayName} {device.InterfaceName} {device.DeviceDescription}";
            foreach (var kw in ControllerKeywords)
            {
                if (text.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }

            foreach (var kw in DisplayAudioKeywords)
            {
                if (text.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }

            // Honor explicit user blocklist / metadata via DeviceHijackGuard without false-positiving real USB DACs/headsets.
            bool explicitlyBlockedById =
                clone.Devices.BlockedAutoHijackDeviceIds.Any(id => string.Equals(id, device.Id, StringComparison.OrdinalIgnoreCase)) ||
                (clone.Devices.DeviceMetadata.TryGetValue(device.Id, out var meta) && meta.PreventAutoHijack);

            if (explicitlyBlockedById)
            {
                using var guard = new DeviceHijackGuard(clone);
                return guard.IsBlockedEndpoint(device.Id, device.Name) || guard.IsBlockedEndpoint(device.Id, device.DisplayName);
            }

            foreach (var rawPattern in clone.Devices.BlockedAutoHijackPatterns)
            {
                string clean = rawPattern?.Trim().Trim('*') ?? string.Empty;
                if (clean.Length > 0 && text.IndexOf(clean, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }

            return false;
        }

        private static AudioDeviceInfo? SelectBestRealRenderDevice(
            string excludedDeviceId,
            IReadOnlyList<AudioDeviceInfo> renderDevices,
            AppSettings settings)
        {
            var realDevices = renderDevices
                .Where(d => !string.Equals(d.Id, excludedDeviceId, StringComparison.OrdinalIgnoreCase)
                         && !IsControllerOrDisplayHijackDevice(d, settings)
                         && !IsHandsFreeRenderDevice(d))
                .ToList();

            if (realDevices.Count == 0)
                return null;

            if (!string.IsNullOrWhiteSpace(settings.Devices.PinnedPlaybackDeviceId))
            {
                var pinned = realDevices.FirstOrDefault(d => string.Equals(d.Id, settings.Devices.PinnedPlaybackDeviceId, StringComparison.OrdinalIgnoreCase));
                if (pinned != null) return pinned;
            }

            if (settings.HearingSafety?.PreferredOutputDeviceIds is { Count: > 0 } preferredList)
            {
                foreach (var prefId in preferredList)
                {
                    var match = realDevices.FirstOrDefault(d => string.Equals(d.Id, prefId, StringComparison.OrdinalIgnoreCase));
                    if (match != null) return match;
                }
            }

            if (settings.Devices.FavoriteRenderDeviceIds is { Count: > 0 } favorites)
            {
                foreach (var favId in favorites)
                {
                    var match = realDevices.FirstOrDefault(d => string.Equals(d.Id, favId, StringComparison.OrdinalIgnoreCase));
                    if (match != null) return match;
                }
            }

            var preferred = realDevices.FirstOrDefault(d =>
            {
                string text = $"{d.Name} {d.DisplayName} {d.InterfaceName}";
                return PreferredOutputKeywords.Any(kw => text.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0);
            });

            return preferred ?? realDevices[0];
        }

        private static bool IsHeadphoneOrBluetoothOutput(AudioDeviceInfo device)
        {
            if (BluetoothStereoGuardService.IsBluetoothRenderDevice(device))
                return true;

            string text = $"{device.Name} {device.DisplayName} {device.InterfaceName} {device.DeviceDescription} {device.CustomIcon}";
            foreach (var kw in HeadphoneKeywords)
            {
                if (text.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static string ExtractDeviceBaseToken(string friendlyName)
        {
            if (string.IsNullOrWhiteSpace(friendlyName))
                return string.Empty;

            int parenIdx = friendlyName.IndexOf('(');
            string head = parenIdx > 0 ? friendlyName[..parenIdx].Trim() : friendlyName.Trim();
            foreach (var marker in new[] { "Hands-Free AG Audio", "Hands-Free", "HandsFree", "AG Audio", "Headset", "Stereo" })
            {
                int idx = head.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                    head = head.Remove(idx, marker.Length).Trim();
            }
            return head.Trim('-', ' ');
        }

        private static string FriendlyName(AudioDeviceInfo device) =>
            string.IsNullOrWhiteSpace(device.DisplayName) ? device.Name : device.DisplayName;
    }
}
