using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuickAudioSwitcher.Core.Models
{
    public class DevicesSettings
    {
        public List<string> FavoriteRenderDeviceIds { get; set; } = [];
        public List<string> FavoriteCaptureDeviceIds { get; set; } = [];
        public List<string> HiddenDeviceIds { get; set; } = [];
        public Dictionary<string, DeviceMetadata> DeviceMetadata { get; set; } = [];

        /// <summary>Pro: switch to newly connected playback devices and return to the previous one when they disconnect.</summary>
        public bool AutoSwitchOnConnect { get; set; } = true;

        /// <summary>Pro: pause the playing media when the output device in use disappears (headphones unplugged, Bluetooth off).</summary>
        public bool PauseMediaOnOutputDisconnect { get; set; } = true;

        /// <summary>Pro: automatically pause playing media when a microphone call begins.</summary>
        public bool AutoPauseMusicOnCall { get; set; } = true;
        /// <summary>Pro: automatically resume media after a call ends (only if paused by Call Autopilot).</summary>
        public bool AutoResumeMusicAfterCall { get; set; } = true;
        /// <summary>Pro: show a low-battery alert with quick fallback switch when the active Bluetooth headset drops below threshold.</summary>
        public bool BluetoothLowBatteryAlertEnabled { get; set; } = true;
        /// <summary>Battery percentage threshold (default 15%) for Bluetooth low-battery alerts.</summary>
        public int BluetoothLowBatteryThresholdPercent { get; set; } = 15;

        /// <summary>Pro: keep the default microphone at <see cref="MicLockLevelPercent"/> (stops apps from auto-lowering it).</summary>
        public bool MicLockEnabled { get; set; } = false;
        public int MicLockLevelPercent { get; set; } = 80;

        /// <summary>
        /// Pro: the playback device that is put back as the default when Windows or a driver switches away from it
        /// by itself. Null = no pin.
        /// </summary>
        public string? PinnedPlaybackDeviceId { get; set; }

        /// <summary>Pro: the microphone put back as the default when Windows or a driver switches away on its own.</summary>
        public string? PinnedCaptureDeviceId { get; set; }

        /// <summary>
        /// When the call (communications) device is the same as the media device, switching output moves both, like
        /// Windows' own "Set default". A separately chosen call device is left alone.
        /// </summary>
        public bool KeepCommunicationsLinked { get; set; } = true;

        /// <summary>
        /// Pro: switching from speakers to headphones fades the volume in over ~1.5 s instead of playing at the speaker
        /// level at once. On by default but only acts after the one-time notice (<see cref="SafeTransitionNoticeShown"/>).
        /// </summary>
        public bool SafeTransitionEnabled { get; set; } = true;
        public bool SafeTransitionNoticeShown { get; set; } = false;

        /// <summary>
        /// Pro: remember each playback device's volume and, when a device reconnects LOUDER than it was (Bluetooth / USB
        /// devices that reset to 100%), bring it back down. Never raises a volume. On by default, but it only starts
        /// acting once the one-time notice about it was shown (<see cref="VolumeMemoryNoticeShown"/>).
        /// </summary>
        public bool RememberVolumeOnReconnect { get; set; } = true;
        public bool VolumeMemoryNoticeShown { get; set; } = false;
        /// <summary>Device id -> last volume (0..1) the user had it at.</summary>
        public Dictionary<string, float> RememberedVolumes { get; set; } = [];

        /// <summary>Pro: device id -> maximum volume in percent (1..99). Devices without an entry have no limit.</summary>
        public Dictionary<string, int> DeviceVolumeCaps { get; set; } = [];

        private List<string> _blockedAutoHijackDeviceIds = [];
        public List<string> BlockedAutoHijackDeviceIds
        {
            get => _blockedAutoHijackDeviceIds;
            set => _blockedAutoHijackDeviceIds = value ?? [];
        }

        private List<string> _blockedAutoHijackPatterns = [];
        public List<string> BlockedAutoHijackPatterns
        {
            get => _blockedAutoHijackPatterns;
            set => _blockedAutoHijackPatterns = value ?? [];
        }
    }

    public class DeviceMetadata
    {
        private int _balancePercent;
        public string CustomAlias { get; set; } = "";
        public string CustomIcon { get; set; } = "Speaker";
        public bool PreventAutoHijack { get; set; } = false;
        /// <summary>Stereo L/R balance in percent (-100 = full left, 0 = centered, +100 = full right).</summary>
        public int BalancePercent
        {
            get => _balancePercent;
            set => _balancePercent = Math.Clamp(value, -100, 100);
        }
    }

    public class SafeVolumeSettings
    {
        private int _capPercent = 35;
        private int _nightModeCapPercent = 25;

        public bool Enabled { get; set; } = true;
        public int CapPercent
        {
            get => _capPercent;
            set => _capPercent = Math.Clamp(value, 10, 80);
        }
        public Dictionary<string, int> PerDeviceCapPercent { get; set; } = [];
        public List<string> ExemptDeviceIds { get; set; } = [];
        public bool NightModeEnabled { get; set; } = false;
        public int NightModeCapPercent
        {
            get => _nightModeCapPercent;
            set => _nightModeCapPercent = Math.Clamp(value, 10, 80);
        }
    }

    public class SmartDuckingSettings
    {
        private List<string> _voiceChatAppNames = ["discord", "zoom", "teams", "slack", "meet", "skype", "webrtc"];
        private List<string> _targetAppNames = [];
        private int _duckedVolumePercent = 20;
        private float _voiceThreshold = 0.03f;
        private int _fadeOutDurationMs = 200;
        private int _silenceCooldownMs = 1500;
        private int _fadeInDurationMs = 500;

        public bool Enabled { get; set; } = false;

        public List<string> VoiceChatAppNames
        {
            get => _voiceChatAppNames;
            set => _voiceChatAppNames = value ?? ["discord", "zoom", "teams", "slack", "meet", "skype", "webrtc"];
        }

        public List<string> TargetAppNames
        {
            get => _targetAppNames;
            set => _targetAppNames = value ?? [];
        }

        public int DuckedVolumePercent
        {
            get => _duckedVolumePercent;
            set => _duckedVolumePercent = Math.Clamp(value, 0, 100);
        }

        public float VoiceThreshold
        {
            get => _voiceThreshold;
            set => _voiceThreshold = float.IsNaN(value) ? 0.03f : Math.Clamp(value, 0.001f, 1.0f);
        }

        public int FadeOutDurationMs
        {
            get => _fadeOutDurationMs;
            set => _fadeOutDurationMs = Math.Max(0, value);
        }

        public int SilenceCooldownMs
        {
            get => _silenceCooldownMs;
            set => _silenceCooldownMs = Math.Max(0, value);
        }

        public int FadeInDurationMs
        {
            get => _fadeInDurationMs;
            set => _fadeInDurationMs = Math.Max(0, value);
        }
    }

    public class ChatMixSettings
    {
        public string? SelectedGameSessionKey { get; set; } = null;
        public string? SelectedVoiceSessionKey { get; set; } = null;
        public List<GameChatMixRule> PerGameProfiles { get; set; } = [];
    }

    public record GameChatMixRule(
        string Id,
        string GameProcessName,
        string VoiceProcessName,
        float Balance,
        string? OutputDeviceId = null,
        string? InputDeviceId = null,
        bool RevertOnExit = true);

    /// <summary>v5.1.1 SoundLab, Bluetooth Stereo Guard, Mic Sidetone, Public Safe Mode, Visualizer &amp; Synced Lyrics settings.</summary>
    public class SoundLabSettings
    {
        private int _nightModeCeilingPercent = 65;
        private int _micSidetoneVolumePercent = 50;
        private int _micNoiseGatePercent = 15;
        private int _callDuckingTargetPercent = 15;
        private List<string> _trustedHomeWifiSsids = [];
        private Dictionary<string, string> _perHeadphoneFallbackMicMap = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, int> _perHeadphoneConnectVolumeMap = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Active Sound Mode preset: "Off" | "Music" | "FpsGaming" | "PodcastVoice" | "NightMode".</summary>
        public string ActiveSoundMode { get; set; } = "Off";

        public int NightModeCeilingPercent
        {
            get => _nightModeCeilingPercent;
            set => _nightModeCeilingPercent = Math.Clamp(value, 20, 95);
        }

        public bool BluetoothStereoGuardEnabled { get; set; } = true;
        public string? PreferredFallbackMicId { get; set; } = null;

        /// <summary>v5.2.2: Show macOS/iPhone Liquid Glass connection card when Bluetooth headphones connect.</summary>
        public bool ShowBluetoothConnectPopup { get; set; } = true;

        /// <summary>v5.2.2: Remembered fallback microphone ID per Bluetooth render device ID.</summary>
        public Dictionary<string, string> PerHeadphoneFallbackMicMap
        {
            get => _perHeadphoneFallbackMicMap;
            set => _perHeadphoneFallbackMicMap = value == null
                ? new(StringComparer.OrdinalIgnoreCase)
                : new(value, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>v5.2.2: Remembered connect volume percentage (1..100) per Bluetooth render device ID.</summary>
        public Dictionary<string, int> PerHeadphoneConnectVolumeMap
        {
            get => _perHeadphoneConnectVolumeMap;
            set => _perHeadphoneConnectVolumeMap = value == null
                ? new(StringComparer.OrdinalIgnoreCase)
                : new(value, StringComparer.OrdinalIgnoreCase);
        }

        public bool MicSidetoneEnabled { get; set; } = false;

        public int MicSidetoneVolumePercent
        {
            get => _micSidetoneVolumePercent;
            set => _micSidetoneVolumePercent = Math.Clamp(value, 0, 100);
        }

        public int MicNoiseGatePercent
        {
            get => _micNoiseGatePercent;
            set => _micNoiseGatePercent = Math.Clamp(value, 0, 80);
        }

        public bool PublicSafeModeEnabled { get; set; } = false;

        public List<string> TrustedHomeWifiSsids
        {
            get => _trustedHomeWifiSsids;
            set => _trustedHomeWifiSsids = value ?? [];
        }

        public bool PublicSafeLockOnMonitorUnplug { get; set; } = true;

        public int CallDuckingTargetPercent
        {
            get => _callDuckingTargetPercent;
            set => _callDuckingTargetPercent = Math.Clamp(value, 0, 100);
        }

        public bool ShowAlbumArtVisualizer { get; set; } = true;
    }

    public class SoundscapeComboItem
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public double RainVolume { get; set; }
        public double BrownVolume { get; set; }
        public double PinkVolume { get; set; }
        public double WarmWindVolume { get; set; }
        public double CafeVolume { get; set; }
        public double Gamma40HzVolume { get; set; }
        public bool EnableOscillation { get; set; }
    }

    /// <summary>v5.4.0 Ambient Focus Soundscape synthesizer settings (Rain &amp; Brown Free; Pink/Wind/Cafe/Gamma40Hz/Oscillation/Combos/Headline Pro).</summary>
    public class SoundscapeSettings
    {
        private double _masterVolume = 0.65;
        private double _rainVolume;
        private double _brownVolume;
        private double _pinkVolume;
        private double _warmWindVolume;
        private double _cafeVolume;
        private double _gamma40HzVolume;
        private List<SoundscapeComboItem> _favoriteCombos = [];

        public bool Enabled { get; set; } = false;
        public double MasterVolume { get => _masterVolume; set => _masterVolume = Clamp01(value, 0.65); }
        public double RainVolume { get => _rainVolume; set => _rainVolume = Clamp01(value, 0.0); }
        public double BrownVolume { get => _brownVolume; set => _brownVolume = Clamp01(value, 0.0); }
        public double PinkVolume { get => _pinkVolume; set => _pinkVolume = Clamp01(value, 0.0); }
        public double WarmWindVolume { get => _warmWindVolume; set => _warmWindVolume = Clamp01(value, 0.0); }
        public double CafeVolume { get => _cafeVolume; set => _cafeVolume = Clamp01(value, 0.0); }
        public double Gamma40HzVolume { get => _gamma40HzVolume; set => _gamma40HzVolume = Clamp01(value, 0.0); }
        public bool EnableOscillation { get; set; } = false;
        public bool PauseDuringCalls { get; set; } = true;
        public string TaskHeadline { get; set; } = "";

        public List<SoundscapeComboItem> FavoriteCombos
        {
            get => _favoriteCombos;
            set => _favoriteCombos = value ?? [];
        }

        private static double Clamp01(double value, double fallback) =>
            double.IsNaN(value) || double.IsInfinity(value) ? fallback : Math.Clamp(value, 0.0, 1.0);
    }

    /// <summary>v5.4.0 Sleep / Pomodoro countdown timer settings.</summary>
    public class SleepTimerSettings
    {
        private int _durationMinutes = 25;
        private int _fadeOutSeconds = 30;

        public int DurationMinutes
        {
            get => _durationMinutes;
            set => _durationMinutes = Math.Clamp(value, 1, 240);
        }

        public int FadeOutSeconds
        {
            get => _fadeOutSeconds;
            set => _fadeOutSeconds = Math.Clamp(value, 0, 120);
        }

        public bool PauseMediaOnFinish { get; set; } = true;
    }

    /// <summary>v5.4.0 Hearing Safety Max Volume Cap (Free) and Preferred Output Device Priority Order (Pro).</summary>
    public class HearingSafetySettings
    {
        private int _maxVolumeCapPercent = 85;
        private List<string> _preferredOutputDeviceIds = [];

        public bool EnableMaxVolumeCap { get; set; } = false;

        public int MaxVolumeCapPercent
        {
            get => _maxVolumeCapPercent;
            set => _maxVolumeCapPercent = Math.Clamp(value, 50, 95);
        }

        public List<string> PreferredOutputDeviceIds
        {
            get => _preferredOutputDeviceIds;
            set => _preferredOutputDeviceIds = value ?? [];
        }
    }

    /// <summary>SoundBar v6.0 Rust Native DSP EQ preset.</summary>
    public class DspEqPreset
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public float[] BandsDb { get; set; } = new float[10];
        public float FootstepBoost { get; set; }
        public float Clarity { get; set; }
        public float BassBoost { get; set; }
        public float DynamicBoost { get; set; }
        public float PreampDb { get; set; }
    }

    /// <summary>SoundBar v6.0 Rust Native DSP (10-band EQ, FxSound macros, nnnoiseless RNNoise AI mic) &amp; Smart Audio Bridge settings.</summary>
    public class DspSettings
    {
        private float[] _customBandsDb = new float[10];
        private int _aiMicGatePercent = 12;

        public bool EqEnabled { get; set; } = false;
        public string ActivePresetId { get; set; } = "Flat";
        public float[] CustomBandsDb
        {
            get => _customBandsDb is { Length: 10 } ? _customBandsDb : (_customBandsDb = new float[10]);
            set => _customBandsDb = value is { Length: 10 } ? value : new float[10];
        }
        public float FootstepBoost { get; set; }
        public float Clarity { get; set; }
        public float BassBoost { get; set; }
        public float DynamicBoost { get; set; }
        public float PreampDb { get; set; }
        public bool AiMicDenoiseEnabled { get; set; } = false;
        public int AiMicGatePercent
        {
            get => _aiMicGatePercent;
            set => _aiMicGatePercent = Math.Clamp(value, 0, 80);
        }
        public bool SyncToEqualizerApo { get; set; } = true;
        public bool UseVirtualAudioBridge { get; set; } = false;
        public string? VirtualRenderBusDeviceId { get; set; }
        public string? VirtualMicInputDeviceId { get; set; }
        public List<DspEqPreset> CustomPresets { get; set; } = [];
    }

    /// <summary>Dual Output Pro settings (simultaneous playback to 2 wired/Bluetooth render endpoints).</summary>
    public class DualOutputSettings
    {
        private double _syncDelayOffsetMs;
        private int _secondaryVolumePercent = 100;

        public string PrimaryDeviceId { get; set; } = "";
        public string SecondaryDeviceId { get; set; } = "";

        public double SyncDelayOffsetMs
        {
            get => _syncDelayOffsetMs;
            set => _syncDelayOffsetMs = Math.Clamp(double.IsFinite(value) ? value : 0.0, 0.0, 400.0);
        }

        public int SecondaryVolumePercent
        {
            get => _secondaryVolumePercent;
            set => _secondaryVolumePercent = Math.Clamp(value, 0, 100);
        }

        /// <summary>Always defaults to false so startup CPU remains 0% unless explicitly opted in.</summary>
        public bool AutoStartOnLaunch { get; set; } = false;
    }
}
