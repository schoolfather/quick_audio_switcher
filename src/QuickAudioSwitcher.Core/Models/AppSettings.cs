using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuickAudioSwitcher.Core.Models
{
    /// <summary>
    /// Accepts both integer schema versions (v4+) and legacy string versions ("1.0.0", "2.1.0", "3.4.3").
    /// </summary>
    public sealed class FlexibleSchemaVersionConverter : JsonConverter<int>
    {
        public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num))
                return num;

            if (reader.TokenType == JsonTokenType.String)
            {
                string? s = reader.GetString();
                if (int.TryParse(s, out int parsedInt)) return parsedInt;
                if (Version.TryParse(s, out var v))
                {
                    if (v.Major <= 1) return 1;
                    if (v.Major == 2) return 2;
                    return 3;
                }
            }
            return 0;
        }

        public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options)
        {
            writer.WriteNumberValue(value);
        }
    }

    public class AppSettings
    {
        [JsonConverter(typeof(FlexibleSchemaVersionConverter))]
        public int SchemaVersion { get; set; } = QuickAudioSwitcher.Core.Services.SettingsMigrator.CurrentSchema;
        public GeneralSettings General { get; set; } = new();
        public OsdSettings Osd { get; set; } = new();
        public DynamicIslandSettings DynamicIsland { get; set; } = new();
        public DevicesSettings Devices { get; set; } = new();
        public HotkeysSettings Hotkeys { get; set; } = new();
        public List<AudioProfile> Profiles { get; set; } = [];
        public List<AutoSwitchRule> AutoSwitchRules { get; set; } = [];
        public Dictionary<string, AppMemoryEntry> PerAppMemory { get; set; } = [];
        public SmartDuckingSettings SmartDucking { get; set; } = new();
        public SafeVolumeSettings SafeVolume { get; set; } = new();
        public LicenseSettings License { get; set; } = new();
        public bool IsLocalApiEnabled { get; set; } = false;
        public int LocalApiPort { get; set; } = 49152;

        private string? _localApiToken;
        public string? LocalApiToken
        {
            get
            {
                if (string.IsNullOrWhiteSpace(_localApiToken))
                {
                    _localApiToken = GenerateApiToken();
                }
                return _localApiToken;
            }
            set => _localApiToken = value;
        }

        public static string GenerateApiToken()
        {
            byte[] bytes = new byte[32];
            System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? LegacyExtensionData { get; set; }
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

    public class AutomationSettings
    {
        public bool Enabled { get; set; } = true;
        public List<AutoSwitchRule> Rules { get; set; } = [];
    }

    public class LicenseSettings
    {
        public bool IsTrialStarted { get; set; } = false;
        public DateTime? TrialStartDateUtc { get; set; } = null;
        public int TrialDurationDays { get; set; } = 3;
        /// <summary>When the "free Pro month is over, 3 days left of the offer" apology was shown (null = not yet).</summary>
        public DateTime? PromoEndNoticeShownUtc { get; set; } = null;
        /// <summary>The day the free Pro programme ends for everyone (fixed on the first run of the version that ended it).</summary>
        public DateTime? FreeProEndsUtc { get; set; } = null;
        /// <summary>The one-time "try Pro free for 30 days" prompt was already shown.</summary>
        public bool TrialOfferShown { get; set; } = false;
        public int SuccessfulActionsCount { get; set; } = 0;
        public bool HasPromptedStoreReview { get; set; } = false;
        /// <summary>First time this install ran; used to delay the review prompt until the user has lived with the app.</summary>
        public DateTime? FirstRunUtc { get; set; } = null;
        /// <summary>Soft Pro paywall: tracks free trial uses consumed per ProFeature name.</summary>
        public Dictionary<string, int> ProFeatureFreeUsesUsed { get; set; } = [];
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

    public class GeneralSettings
    {
        /// <summary>First-run welcome (language, theme, key shortcuts, autostart) has been shown.</summary>
        public bool HasCompletedOnboarding { get; set; } = false;
        public bool StartWithWindows { get; set; } = true;
        public bool StartMinimized { get; set; } = true;
        public bool AutoCheckUpdates { get; set; } = true;
        public bool RunElevatedCompanion { get; set; } = false;
        public string Language { get; set; } = "en-US";
        public string Theme { get; set; } = "System";
        /// <summary>What a double-click on the tray icon does; see <c>TrayDoubleClickAction</c>.</summary>
        public string TrayDoubleClickAction { get; set; } = "CycleOutput";
        public int VolumeStepPercent { get; set; } = 2;
        public double LogarithmicCurveExponent { get; set; } = 2.0;
        public bool PreventAutoHijack { get; set; } = false;
        public bool EnableBluetoothHfpMitigation { get; set; } = true;
        public string? PreferredCaptureDeviceId { get; set; } = null;
        public bool AutoMuteOnLock { get; set; } = true;
        public bool RestoreMicOnUnlock { get; set; } = true;
        public bool PlayChimeOnMuteToggle { get; set; } = true;
        public bool EnableDynamicTrayIcon { get; set; } = true;
        public bool ShowMicMuteBadgeOnTray { get; set; } = true;
        public bool EnableFluentAudioGlow { get; set; } = true;
        public bool PauseGlowOnBatterySaver { get; set; } = true;
        public bool IsFlyoutCompactMode { get; set; } = false;
        public bool EnableSpatialAudioToggle { get; set; } = true;
        public int DeviceSwitchCount { get; set; } = 0;
        public bool HasPromptedStartupAfterFirstSwitch { get; set; } = false;
        public bool HasDismissedRatingPrompt { get; set; } = false;
        /// <summary>Distinct calendar days (yyyy-MM-dd) the user has launched or used the app.</summary>
        public List<string> DistinctUsageDays { get; set; } = [];
        /// <summary>UTC timestamp of the last Microsoft Store rating prompt (60-day cooldown).</summary>
        public DateTime? LastReviewPromptUtc { get; set; } = null;
        /// <summary>True if the previous session ended unexpectedly (used to suppress Store rating prompts).</summary>
        public bool LastSessionCrashed { get; set; } = false;
        /// <summary>Set false on startup and true on clean exit so the next launch detects an unclean crash.</summary>
        public bool SessionCleanExit { get; set; } = true;
        /// <summary>Pro (F-3): always show audio format badge (e.g. 24-bit · 48 kHz · 2ch) on Flyout rows.</summary>
        public bool AlwaysShowAudioFormat { get; set; } = false;
        public NightModeSettings NightMode { get; set; } = new();
    }

    public class NightModeSettings
    {
        public bool Enabled { get; set; } = false;
        public int StartHour { get; set; } = 23;
        public int EndHour { get; set; } = 6;
        public int NightMaxVolumePercent { get; set; } = 60;
        public bool AutoSwitchToHeadphones { get; set; } = true;

        public bool IsNightTime()
        {
            if (!Enabled) return false;
            int currentHour = DateTime.Now.Hour;
            if (StartHour > EndHour)
            {
                // Overnight span (e.g. 23 to 6)
                return currentHour >= StartHour || currentHour < EndHour;
            }
            return currentHour >= StartHour && currentHour < EndHour;
        }
    }

    public class OsdSettings
    {
        public bool Enabled { get; set; } = true;
        public string Position { get; set; } = "TopLeft";
        public int MonitorIndex { get; set; } = 0;
        public int DurationMs { get; set; } = 1500;
        public bool SuppressInFullscreenExclusive { get; set; } = true;
        public bool PlayAudioCueOnSwitch { get; set; } = true;
        public bool ShowMicStatusPill { get; set; } = true;
        public Point2D? MicPillPosition { get; set; } = null;
        public bool MicPillClickThrough { get; set; } = false;
        public bool MicPillCollapsed { get; set; } = false;
        private double _micPillScale = 1.0;
        public double MicPillScale
        {
            get => _micPillScale;
            set => _micPillScale = double.IsNaN(value) ? 1.0 : Math.Clamp(value, 0.75, 1.40);
        }
        public int SafeHearingLimitPercent { get; set; } = 80;
    }

    /// <summary>
    /// Pro: the Dynamic Island replaces the classic OSD card with a pill at the top of the screen that grows to show
    /// volume / device / mic changes and (optionally) the track that is playing, with media controls on hover.
    /// </summary>
    public class DynamicIslandSettings
    {
        public bool Enabled { get; set; } = true;
        /// <summary>Keep a small pill with the current track while something is playing.</summary>
        public bool ShowNowPlaying { get; set; } = true;
        /// <summary>Show an orange dot / "Zoom is using the microphone" while an app is recording.</summary>
        public bool ShowMicInUse { get; set; } = true;
        /// <summary>Keep a small resting pill (device icon + volume) on screen when nothing else is shown.</summary>
        public bool ShowRest { get; set; } = true;
        /// <summary>A thin bar under the resting pill that moves with the sound that is playing (30 fps while visible).</summary>
        public bool ShowLevelMeter { get; set; } = false;
        /// <summary>Announce a change of the default playback / recording device (also when Windows or another app made it).</summary>
        public bool NoticeDeviceChange { get; set; } = true;
        /// <summary>How long a notice stays before the island shrinks back (1.5 - 5 s).</summary>
        public double NoticeSeconds
        {
            get => _noticeSeconds;
            set => _noticeSeconds = double.IsNaN(value) ? 2.5 : Math.Clamp(value, 1.5, 5.0);
        }
        private double _noticeSeconds = 2.5;
        /// <summary>Announce a device being connected (with a "Use now" button) or the device in use being unplugged.</summary>
        public bool NoticePlugUnplug { get; set; } = true;
        /// <summary>"Primary" or "Cursor" (the screen the pointer is on when the island appears).</summary>
        public string ScreenMode { get; set; } = "Primary";
        /// <summary>Gap between the top of the work area and the island, in DIPs.</summary>
        public double TopOffsetDip { get; set; } = 6;
        /// <summary>Use the edge notch style (top-edge flared contour) instead of a floating pill.</summary>
        public bool UseEdgeNotchStyle { get; set; } = true;
        /// <summary>Look of the island shell: "glass" (smoked glass with accent tint) or "minimal" (solid black, white bars, bold clock).</summary>
        public string VisualStyle { get; set; } = "glass";
        /// <summary>Default expanded tab ("Devices" / Audio, "Controls", "Calendar", "Media").</summary>
        public string DefaultExpandedTab { get; set; } = "Devices";
        /// <summary>Notch behavior mode: "fixed", "smart", or "peek".</summary>
        public string NotchMode { get; set; } = "fixed";
        /// <summary>Horizontal offset in DIPs from top-center (allows sliding the Island away from browser tabs).</summary>
        public double HorizontalOffset { get; set; } = 0.0;
        /// <summary>Music player layout mode: "classic" or "compact".</summary>
        public string MediaLayout { get; set; } = "classic";
        /// <summary>Show blurred album art ambient glow behind the notch when playing media.</summary>
        public bool AmbienceGlowEnabled { get; set; } = true;
        /// <summary>Start the monthly calendar grid on Monday instead of Sunday.</summary>
        public bool CalendarMondayFirst { get; set; } = true;
        /// <summary>Quick 1-line day notes stored on the Dynamic Island calendar, keyed by yyyy-MM-dd.</summary>
        public Dictionary<string, string> CalendarNotes { get; set; } = [];
        /// <summary>Pro Surface: dock a vertical Bloom Edge Notch along the left or right screen edge.</summary>
        public bool SideEdgeNotchEnabled { get; set; } = false;
        /// <summary>Which vertical screen edge the Side Edge Notch docks to ("Left" or "Right").</summary>
        public string SideEdgePosition { get; set; } = "Left";
        /// <summary>Pro Surface: show the floating Streamer Glass Audio HUD overlay.</summary>
        public bool StreamerGlassHudEnabled { get; set; } = false;
        /// <summary>Allow mouse clicks to pass through the Streamer Glass HUD overlay.</summary>
        public bool StreamerHudClickThrough { get; set; } = false;
        /// <summary>Custom saved position of the Streamer Glass HUD; null = default bottom-right corner.</summary>
        public Point2D? StreamerHudPosition { get; set; } = null;
        /// <summary>Whether the Streamer Glass HUD is collapsed to a compact single-row mini bar.</summary>
        public bool StreamerHudCollapsed { get; set; } = false;
        private double _streamerHudScale = 1.0;
        /// <summary>Visual scale factor for the Streamer Glass HUD (0.75 - 1.40, default 1.0).</summary>
        public double StreamerHudScale
        {
            get => _streamerHudScale;
            set => _streamerHudScale = double.IsNaN(value) ? 1.0 : Math.Clamp(value, 0.75, 1.40);
        }
        /// <summary>Pro Surface: show the Taskbar Spectrum Dock visualizer.</summary>
        public bool TaskbarSpectrumDockEnabled { get; set; } = false;
        /// <summary>Pro Surface: overlay subtle rounded corners at the four screen corners.</summary>
        public bool RoundedScreenCornersEnabled { get; set; } = false;
        /// <summary>Open the expanded Dynamic Island panel automatically after hovering on the pill (160ms dwell).</summary>
        public bool OpenOnHover { get; set; } = true;
        /// <summary>Dynamic Island &amp; Pro Surfaces accent theme key ("ObsidianBlue", "AdaptiveAlbum", "CyberpunkNeon", "EmeraldMatrix", "SunsetGold").</summary>
        public string AccentTheme { get; set; } = "ObsidianBlue";
        /// <summary>One-time hint shown on Audio tab Compact view telling the user they can click Audio again to expand.</summary>
        public bool AudioTabDetailHintShown { get; set; } = false;
        /// <summary>Remember whether the Audio tab was last expanded to the full device list.</summary>
        public bool RememberAudioTabExpanded { get; set; } = false;
        /// <summary>Last expanded state of the Audio tab when RememberAudioTabExpanded is enabled.</summary>
        public bool LastAudioTabExpanded { get; set; } = false;
    }

    public record Point2D(int X, int Y);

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
        public string CustomAlias { get; set; } = "";
        public string CustomIcon { get; set; } = "Speaker";
        public bool PreventAutoHijack { get; set; } = false;
    }

    public class HotkeysSettings
    {
        public HotkeyBinding OpenFlyout { get; set; } = new(["Win", "Alt"], "V", true);
        public HotkeyBinding CycleOutputDevices { get; set; } = new(["Ctrl", "Alt"], "Q", true);
        public HotkeyBinding CycleInputDevices { get; set; } = new(["Ctrl", "Alt"], "W", true);
        public HotkeyBinding ToggleGlobalMicMute { get; set; } = new(["Alt"], "M", true);
        /// <summary>Flip between the current and the previously used playback device ("Alt+Tab for audio").</summary>
        public HotkeyBinding SwapPreviousPlayback { get; set; } = new(["Ctrl", "Alt"], "D", true);
        /// <summary>Pro: mute every app except the one in front; press again to restore.</summary>
        public HotkeyBinding FocusMode { get; set; } = new(["Ctrl", "Alt"], "F", true);
        /// <summary>Pro: type-to-switch command palette.</summary>
        public HotkeyBinding CommandPalette { get; set; } = new(["Ctrl", "Alt"], "P", true);
        /// <summary>Pro: hold to show the radial wheel at the pointer, release to choose.</summary>
        public HotkeyBinding RadialWheel { get; set; } = new(["Ctrl", "Alt"], "R", true);
        /// <summary>Pro: switch to the next favourite playback device and announce it on the island.</summary>
        public HotkeyBinding GameChatPriority { get; set; } = new(["Ctrl", "Alt"], "G", false);
        public HotkeyBinding IslandQuickSwitch { get; set; } = new(["Ctrl", "Alt"], "A", true);
        public PushToTalkSettings PushToTalk { get; set; } = new();
        public FocusedAppVolumeScrollSettings FocusedAppVolumeScroll { get; set; } = new();
        public HotkeyBinding FocusedAppMute { get; set; } = new(["Ctrl", "Alt"], "M", true);
        public HotkeyBinding FocusedAppRouteNextDevice { get; set; } = new(["Ctrl", "Alt"], "S", true);
        public List<PinnedAppShortcut> PinnedAppShortcuts { get; set; } = [];

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? LegacyExtensionData { get; set; }
    }

    public record HotkeyBinding(List<string> Modifiers, string Key, bool Enabled)
    {
        public override string ToString() => Modifiers != null && Modifiers.Count > 0
            ? $"{string.Join(" + ", Modifiers)} + {Key}"
            : Key;
    }

    public class PushToTalkSettings
    {
        public bool Enabled { get; set; } = false;
        public string TriggerKey { get; set; } = "Capital";
        public string Mode { get; set; } = "RawInput";
        public bool SuppressKey { get; set; } = true;
        public bool PlayChime { get; set; } = true;
    }

    public class FocusedAppVolumeScrollSettings
    {
        public bool Enabled { get; set; } = true;
        public List<string> Modifiers { get; set; } = ["Alt"];
        public bool UseMouseWheel { get; set; } = true;
        public bool SuppressAltMenuBar { get; set; } = true;
    }

    public class PinnedAppShortcut
    {
        public string ProcessName { get; set; } = "";
        public HotkeyBinding VolumeUp { get; set; } = new(["Ctrl", "Alt"], "Up", true);
        public HotkeyBinding VolumeDown { get; set; } = new(["Ctrl", "Alt"], "Down", true);
        public HotkeyBinding ToggleMute { get; set; } = new(["Ctrl", "Alt"], "Right", true);
    }

    public class AudioProfile
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Icon { get; set; } = "Speaker";
        public string RenderDeviceId { get; set; } = "";
        public string CaptureDeviceId { get; set; } = "";
        public string FallbackRenderDeviceId { get; set; } = "";
        public string FallbackCaptureDeviceId { get; set; } = "";
        public int DefaultOutputVolume { get; set; } = 70;
        public int DefaultMicVolume { get; set; } = 90;
        public bool ForceMicUnmute { get; set; } = true;
        public bool IsPlaybackMuted { get; set; } = false;
        public Dictionary<string, int> AppVolumeOverrides { get; set; } = [];
        public Dictionary<string, bool> AppMuteOverrides { get; set; } = [];
        public Dictionary<string, string> AppRoutingOverrides { get; set; } = [];
        public HotkeyBinding? Hotkey { get; set; }
        public bool IsDefault { get; set; } = false;

        [JsonIgnore]
        public string Description { get; set; } = "";

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? LegacyExtensionData { get; set; }
    }

    public enum AutoSwitchTriggerType
    {
        ProcessLaunch = 0,
        ForegroundFocus = 1,
        MicActive = 2,
        /// <summary>Active every day between Triggers.TimeStartHour and Triggers.TimeEndHour (may wrap midnight).</summary>
        TimeOfDay = 3,
        GameMode = 4
    }

    public class AutoSwitchRule
    {
        public bool IsGameMode { get; set; }
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public int Priority { get; set; } = 1;
        public RuleTriggers Triggers { get; set; } = new();
        public RuleActions Actions { get; set; } = new();
        public RuleRevert RevertOnExit { get; set; } = new();

        // Semantic convenience aliases for Phase 2 API consistency
        [JsonIgnore]
        public bool IsEnabled
        {
            get => Enabled;
            set => Enabled = value;
        }

        [JsonIgnore]
        public string ProcessName
        {
            get => Triggers.ProcessNames.FirstOrDefault() ?? string.Empty;
            set
            {
                Triggers.ProcessNames.Clear();
                if (!string.IsNullOrWhiteSpace(value))
                    Triggers.ProcessNames.Add(value.Trim());
            }
        }

        [JsonIgnore]
        public AutoSwitchTriggerType TriggerType
        {
            get => IsGameMode ? AutoSwitchTriggerType.GameMode : Triggers.TriggerOnMicActive
                ? AutoSwitchTriggerType.MicActive
                : Triggers.UseTimeWindow
                    ? AutoSwitchTriggerType.TimeOfDay
                    : AutoSwitchTriggerType.ForegroundFocus;
            set
            {
                IsGameMode = value == AutoSwitchTriggerType.GameMode;
                Triggers.TriggerOnMicActive = (value == AutoSwitchTriggerType.MicActive);
                Triggers.UseTimeWindow = (value == AutoSwitchTriggerType.TimeOfDay);
            }
        }

        [JsonIgnore]
        public string TargetProfileId
        {
            get => Actions.ApplyProfileId;
            set => Actions.ApplyProfileId = value;
        }

        [JsonIgnore]
        public bool DuckBackgroundApps
        {
            get => Actions.DuckOtherApps != null && Actions.DuckOtherApps.Count > 0;
            set
            {
                if (!value && Actions.DuckOtherApps != null) Actions.DuckOtherApps.Clear();
            }
        }

        [JsonIgnore]
        public int DuckingVolumeReductionPercent
        {
            get => Actions.DuckOtherApps.FirstOrDefault()?.TargetVolumePercent ?? 20;
            set
            {
                if (Actions.DuckOtherApps.Count > 0)
                {
                    var first = Actions.DuckOtherApps[0];
                    Actions.DuckOtherApps[0] = new AppDuckingSetting(first.ProcessName, value);
                }
            }
        }

        [JsonIgnore]
        public List<string> TargetProcesses
        {
            get => Triggers.ProcessNames;
            set => Triggers.ProcessNames = value ?? [];
        }

        [JsonIgnore]
        public bool EnableCooldown
        {
            get => RevertOnExit.Enabled;
            set => RevertOnExit.Enabled = value;
        }

        [JsonIgnore]
        public double CooldownSeconds
        {
            get => RevertOnExit.CooldownSeconds;
            set => RevertOnExit.CooldownSeconds = (int)Math.Round(value);
        }
    }

    public class RuleTriggers
    {
        public List<string> ProcessNames { get; set; } = [];
        public bool TriggerOnMicActive { get; set; } = false;

        /// <summary>Time-of-day trigger: active from TimeStartHour (inclusive) to TimeEndHour (exclusive), every day.</summary>
        public bool UseTimeWindow { get; set; } = false;
        public int TimeStartHour { get; set; } = 9;
        public int TimeEndHour { get; set; } = 18;

        /// <summary>True when <paramref name="now"/> falls inside the window. Start == End means all day.</summary>
        public bool IsInTimeWindow(DateTime now)
        {
            int start = Math.Clamp(TimeStartHour, 0, 23);
            int end = Math.Clamp(TimeEndHour, 0, 23);
            int hour = now.Hour;
            if (start == end) return true;
            return start < end ? hour >= start && hour < end : hour >= start || hour < end;
        }
    }

    public class RuleActions
    {
        public string ApplyProfileId { get; set; } = "";
        public List<AppDuckingSetting> DuckOtherApps { get; set; } = [];
        /// <summary>Focus: mute the Windows system sounds (notification dings) while the rule is active.</summary>
        public bool MuteSystemSounds { get; set; } = false;
    }

    public record AppDuckingSetting(string ProcessName, int TargetVolumePercent);

    public class RuleRevert
    {
        public bool Enabled { get; set; } = true;
        public int CooldownSeconds { get; set; } = 5;
        public string FallbackProfileId { get; set; } = "previous";
    }

    public record AppMemoryEntry(int LastVolumePercent, string PreferredRenderDeviceId);
}
