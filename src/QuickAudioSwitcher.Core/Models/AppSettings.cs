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
        public UiSoundSettings UiSounds { get; set; } = new();
        public DynamicIslandSettings DynamicIsland { get; set; } = new();
        public DevicesSettings Devices { get; set; } = new();
        public HotkeysSettings Hotkeys { get; set; } = new();
        public List<AudioProfile> Profiles { get; set; } = [];
        public List<AutoSwitchRule> AutoSwitchRules { get; set; } = [];
        public Dictionary<string, AppMemoryEntry> PerAppMemory { get; set; } = [];
        public SmartDuckingSettings SmartDucking { get; set; } = new();
        public SafeVolumeSettings SafeVolume { get; set; } = new();
        public LicenseSettings License { get; set; } = new();
        public VisualMigrationState VisualMigration { get; set; } = new();
        public ChatMixSettings ChatMix { get; set; } = new();
        public DesktopStudioSettings DesktopStudio { get; set; } = new();
        public SoundLabSettings SoundLab { get; set; } = new();
        public SoundscapeSettings Soundscape { get; set; } = new();
        public SleepTimerSettings SleepTimer { get; set; } = new();
        public HearingSafetySettings HearingSafety { get; set; } = new();
        public MeetingModeSettings MeetingMode { get; set; } = new();
        public DualOutputSettings DualOutput { get; set; } = new();
        public List<AudioSceneItem> AudioScenes { get; set; } = CreateDefaultAudioScenes();
        public List<SoundboardPadItem> SoundboardPads { get; set; } = CreateDefaultSoundboardPads();
        private double _soundboardMasterVolume = 0.8;
        public double SoundboardMasterVolume
        {
            get => _soundboardMasterVolume;
            set => _soundboardMasterVolume = double.IsNaN(value) ? 0.8 : Math.Clamp(value, 0.0, 1.0);
        }
        public DeskVisualsSettings DeskVisuals { get; set; } = new();
        public LocalFunnelMetricsData LocalMetrics { get; set; } = new();

        public static List<AudioSceneItem> CreateDefaultAudioScenes() =>
        [
            new AudioSceneItem { Id = "scene_deep_work", Name = "Deep Work", Icon = "BrainCircuit", SoundMode = "Off", MicLockEnabled = false },
            new AudioSceneItem { Id = "scene_on_air", Name = "On-Air Stream", Icon = "MicOn", SoundMode = "PodcastVoice", MicLockEnabled = true },
            new AudioSceneItem { Id = "scene_fps_gaming", Name = "FPS Gaming", Icon = "Games", SoundMode = "FpsGaming", MicLockEnabled = false },
            new AudioSceneItem { Id = "scene_meeting", Name = "Meeting", Icon = "Video", SoundMode = "PodcastVoice", MicLockEnabled = true }
        ];

        public static List<SoundboardPadItem> CreateDefaultSoundboardPads() =>
        [
            new SoundboardPadItem { Id = "pad_1", Name = "Pad 1", Volume = 0.85 },
            new SoundboardPadItem { Id = "pad_2", Name = "Pad 2", Volume = 0.85 },
            new SoundboardPadItem { Id = "pad_3", Name = "Pad 3", Volume = 0.85 },
            new SoundboardPadItem { Id = "pad_4", Name = "Pad 4", Volume = 0.85 },
            new SoundboardPadItem { Id = "pad_5", Name = "Pad 5", Volume = 0.85 },
            new SoundboardPadItem { Id = "pad_6", Name = "Pad 6", Volume = 0.85 },
            new SoundboardPadItem { Id = "pad_7", Name = "Pad 7", Volume = 0.85 },
            new SoundboardPadItem { Id = "pad_8", Name = "Pad 8", Volume = 0.85 }
        ];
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
        /// <summary>v5.4.0.0 versioned trial start timestamp (UTC ticks).</summary>
        public long? V540TrialStartUtcTicks { get; set; } = null;
        /// <summary>v5.4.0.0 versioned trial length in days (14 for returning beta users, 7 for new installs).</summary>
        public int V540TrialDays { get; set; } = 0;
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
        /// <summary>Interactive 4-step Flyout tour guide has been completed or dismissed.</summary>
        public bool HasCompletedFlyoutTour { get; set; } = false;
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
        /// <summary>v4 Glass preset: "GraphiteMint" (default, Free), "SequoiaDark" (Free), "SequoiaLight" (Free), "TahoeLiquidGlass" (Pro).</summary>
        public string GlassPreset { get; set; } = "GraphiteMint";
        /// <summary>v5.2.0: macOS 26 Tahoe Liquid Glass material style: "Clear" | "Tinted".</summary>
        public string LiquidGlassStyle { get; set; } = "Clear";
        /// <summary>v4 Reduce Motion override: "System" | "On" | "Off".</summary>
        public string ReduceMotionOverride { get; set; } = "System";
        /// <summary>v4 Reduce Transparency override: "System" | "On" | "Off".</summary>
        public string ReduceTransparencyOverride { get; set; } = "System";
        /// <summary>v4 Popup open mode: "Compact" | "Full" | "RememberLast".</summary>
        public string PopupOpenMode { get; set; } = "RememberLast";
        /// <summary>v4 Presentation privacy mode: "Off" | "NeutralPill" | "HideAllOverlays".</summary>
        public string PresentationPrivacyMode { get; set; } = "Off";
        /// <summary>v4 QAS-owned window caption controls: "RightWindowsDefault" | "LeftMacDots".</summary>
        public string QasWindowControlsPlacement { get; set; } = "RightWindowsDefault";
        private List<string> _hiddenMixerApps = [];
        /// <summary>v5.0.1: Process names / group keys hidden from the Flyout Per-App Mixer (case-insensitive).</summary>
        public List<string> HiddenMixerApps
        {
            get => _hiddenMixerApps;
            set => _hiddenMixerApps = value ?? [];
        }
        private List<string> _pinnedMixerApps = [];
        /// <summary>v5.2.3: Process names / group keys pinned to the top of the Flyout Per-App Mixer (case-insensitive).</summary>
        public List<string> PinnedMixerApps
        {
            get => _pinnedMixerApps;
            set => _pinnedMixerApps = value ?? [];
        }
        /// <summary>v5.0.1: Play a subtle audio chime when switching the default output device.</summary>
        public bool PlayDeviceSwitchChime { get; set; } = true;
        /// <summary>v5.0.1: Keep the Mic-Mute OSD pill visible until unmuted or dismissed.</summary>
        public bool PersistentMicMuteBanner { get; set; } = false;
        /// <summary>v5.0.1: Adjust master volume by scrolling the mouse wheel over the SoundBar tray icon.</summary>
        public bool TrayScrollVolumeEnabled { get; set; } = true;
        /// <summary>v5.4.0: Enable subtle UI feedback sounds (clicks, chimes, confirmations).</summary>
        public bool EnableUiSounds { get; set; } = true;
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

    /// <summary>Sounds the Dynamic Island plays when buttons are pressed (separate from Pomodoro chime &amp; Speaker Test).</summary>
    public class UiSoundSettings
    {
        public bool Enabled { get; set; } = false;
        public bool PomodoroChimeEnabled { get; set; } = true;
        private int _volume = 40;
        /// <summary>0-100; perceptual curve is applied when playing.</summary>
        public int Volume
        {
            get => _volume;
            set => _volume = Math.Clamp(value, 0, 100);
        }
        /// <summary>Stay silent while OBS is streaming or recording, so clicks never reach the stream.</summary>
        public bool MuteWhenStreaming { get; set; } = true;
        /// <summary>Stay silent during calls (a communications-role audio session is active).</summary>
        public bool MuteInCalls { get; set; } = true;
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
        public double TopOffsetDip { get; set; } = 8;
        /// <summary>Use the edge notch style (top-edge flared contour) instead of a floating glass card.</summary>
        public bool UseEdgeNotchStyle { get; set; } = false;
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
        /// <summary>Quick 1-line day notes stored on the Dynamic Island calendar, keyed by yyyy-MM-dd (migrated to CalendarTasks in v5).</summary>
        public Dictionary<string, string> CalendarNotes { get; set; } = [];
        /// <summary>v4 structured calendar tasks displayed in Week/Month views and linkable to Pomodoro.</summary>
        public List<CalendarTaskItem> CalendarTasks { get; set; } = [];
        /// <summary>v4 wake-safe Pomodoro session state (stores EndTimeUtc so Sleep/Wake recalculates accurately).</summary>
        public PomodoroSessionState Pomodoro { get; set; } = new();
        /// <summary>v4 single selector for floating indicator mode: "Island" | "ClassicOsd" | "Off".</summary>
        public string FloatingMode { get; set; } = "Island";
        /// <summary>v4 explicit monitor device name when ScreenMode == "Selected".</summary>
        public string? SelectedMonitorDeviceName { get; set; } = null;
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
        /// <summary>Dynamic Island &amp; Pro Surfaces accent theme key ("GraphiteMint", "ObsidianBlue", "AdaptiveAlbum", "CyberpunkNeon", "EmeraldMatrix", "SunsetGold").</summary>
        public string AccentTheme { get; set; } = "GraphiteMint";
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
        /// <summary>v4 dedicated hotkey to open Dynamic Island independently from the right-corner popup.</summary>
        public HotkeyBinding OpenIsland { get; set; } = new([], "", false);
        public HotkeyBinding CycleOutputDevices { get; set; } = new(["Ctrl", "Alt"], "Q", true);
        /// <summary>v4 scope for CycleOutputDevices: "All" | "Favorites".</summary>
        public string CycleOutputScope { get; set; } = "All";
        /// <summary>v4 secondary binding preserved when upgrading users who had separate All and Favorites keys.</summary>
        public HotkeyBinding CycleFavoriteOutputDevices { get; set; } = new([], "", false);
        public HotkeyBinding CycleInputDevices { get; set; } = new(["Ctrl", "Alt"], "W", false);
        public HotkeyBinding ToggleGlobalMicMute { get; set; } = new(["Alt"], "M", true);
        /// <summary>v4 explicit hotkey for toggling system master mute.</summary>
        public HotkeyBinding ToggleMasterMute { get; set; } = new([], "", false);
        /// <summary>Flip between the current and the previously used playback device ("Alt+Tab for audio").</summary>
        public HotkeyBinding SwapPreviousPlayback { get; set; } = new(["Ctrl", "Alt"], "D", false);
        /// <summary>Pro: mute every app except the one in front; press again to restore.</summary>
        public HotkeyBinding FocusMode { get; set; } = new(["Ctrl", "Alt"], "F", false);
        /// <summary>Type-to-switch Spotlight command palette.</summary>
        public HotkeyBinding CommandPalette { get; set; } = new(["Ctrl", "Alt"], "P", false);
        /// <summary>Pro: hold to show the radial wheel at the pointer, release to choose.</summary>
        public HotkeyBinding RadialWheel { get; set; } = new(["Ctrl", "Alt"], "R", false);
        /// <summary>Legacy/Pro: game chat priority toggle.</summary>
        public HotkeyBinding GameChatPriority { get; set; } = new(["Ctrl", "Alt"], "G", false);
        public HotkeyBinding IslandQuickSwitch { get; set; } = new(["Ctrl", "Alt"], "A", false);
        /// <summary>v4 optional media/timer hotkeys (unbound by default).</summary>
        public HotkeyBinding TogglePomodoro { get; set; } = new([], "", false);
        public HotkeyBinding ToggleSelectedMedia { get; set; } = new([], "", false);
        /// <summary>v5.0.1 (Pro): Cycle the routed output device of the current foreground application.</summary>
        public HotkeyBinding? CycleForegroundAppOutput { get; set; } = null;
        /// <summary>v5.2.3: Toggle Soft Focus (15% duck for other apps) on the current foreground application.</summary>
        public HotkeyBinding FocusActiveApp { get; set; } = new([], "", false);
        /// <summary>v4 temporary global hotkey suspension toggle (recoverable via mouse from Tray menu).</summary>
        public bool GlobalHotkeysSuspended { get; set; } = false;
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
        /// <summary>Mode: "Off" | "CoughMute" | "PushToTalk" (legacy "RawInput" maps to PushToTalk when Enabled).</summary>
        public string Mode { get; set; } = "Off";
        public HotkeyBinding HoldKey { get; set; } = new([], "", false);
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

    /// <summary>v4 3B Upgrade snapshot so "Revert UI" restores the pre-v4 visual configuration across restarts.</summary>
    public class VisualMigrationState
    {
        public bool HasAppliedV4GlassOnce { get; set; } = false;
        public bool HasAppliedV4FloatingGlass { get; set; } = false;
        public bool RevertedToClassic { get; set; } = false;
        public PreV4VisualSnapshot? PreV4Snapshot { get; set; } = null;
    }

    public record PreV4VisualSnapshot(
        string Theme,
        string VisualStyle,
        bool IslandEnabled,
        bool ClassicOsdEnabled,
        bool UseEdgeNotchStyle,
        string AccentTheme,
        bool IsFlyoutCompactMode);

    public record CalendarTaskItem(
        string Id,
        string DateIso,
        string Title,
        string? StartTimeHm = null,
        int? FocusMinutes = null,
        bool IsCompleted = false);

    public class PomodoroSessionState
    {
        public int DurationSeconds { get; set; } = 25 * 60;
        public int PausedRemainingSeconds { get; set; } = 0;
        public DateTime? EndTimeUtc { get; set; } = null;
        public bool IsRunning { get; set; } = false;
        public bool IsBreak { get; set; } = false;
        public int CompletedCycles { get; set; } = 0;
        public string? ActiveTaskId { get; set; } = null;
        public string? ActiveTaskTitle { get; set; } = null;
        public bool MuteChime { get; set; } = false;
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

    public class DesktopStudioSettings
    {
        public bool MacGlassDockEnabled { get; set; } = false;
        public string DockEdge { get; set; } = "Bottom"; // Bottom | Left | Right
        public bool DockSmartHide { get; set; } = true;
        public bool DockMagnificationEnabled { get; set; } = true;
        public double DockOpacity { get; set; } = 0.85;
        public List<string> PinnedDockApps { get; set; } = [];
        public bool MacTopMenuBarEnabled { get; set; } = false;
        public bool TopMenuBarReserveAppBar { get; set; } = true;
        public bool TopMenuBarAutoHide { get; set; } = false;
        /// <summary>Desktop Studio monitor target mode: "Primary" | "Cursor" | "Specific".</summary>
        public string MonitorMode { get; set; } = "Primary";
        public string? TargetMonitorDeviceName { get; set; } = null;
    }

    /// <summary>Strictly local, privacy-preserving funnel counters (never sent over the network).</summary>
    public class LocalFunnelMetricsData
    {
        public int DeviceSwitchesCompleted { get; set; } = 0;
        public int PreMeetingChecksOpened { get; set; } = 0;
        public int PreMeetingChecksCompleted { get; set; } = 0;
        public int ChatMixAdjustments { get; set; } = 0;
        public int ProPreviewsStarted { get; set; } = 0;
        public DateTime? FirstActivatedUtc { get; set; } = null;
        public DateTime? LastActiveDayUtc { get; set; } = null;
    }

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
        public bool ShowSyncedLyrics { get; set; } = true;
        public bool FloatingLyricsPillEnabled { get; set; } = false;
        public bool FloatingLyricsClickThrough { get; set; } = false;
        public double? FloatingLyricsLeft { get; set; } = null;
        public double? FloatingLyricsTop { get; set; } = null;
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

    /// <summary>v5.4.0 1-Click Audio Scene preset item (Pro).</summary>
    public class AudioSceneItem
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Icon { get; set; } = "Speaker";
        public string? OutputDeviceId { get; set; } = null;
        public string? InputDeviceId { get; set; } = null;
        public string SoundMode { get; set; } = "Off";
        public string? SoundscapeComboId { get; set; } = null;
        public bool? MicLockEnabled { get; set; } = null;
        public HotkeyBinding? Hotkey { get; set; } = null;
    }

    /// <summary>v5.4.0 Mini Streamer Soundboard pad item (Pro).</summary>
    public class SoundboardPadItem
    {
        private double _volume = 0.85;

        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string FilePath { get; set; } = "";

        public double Volume
        {
            get => _volume;
            set => _volume = double.IsNaN(value) || double.IsInfinity(value) ? 0.85 : Math.Clamp(value, 0.0, 1.0);
        }

        public HotkeyBinding? Hotkey { get; set; } = null;
    }

    /// <summary>v5.4.0 Desk Visuals settings (Mini Now Playing Pill &amp; Edge Visualizer, Pro).</summary>
    public class DeskVisualsSettings
    {
        public bool EnableMiniNowPlayingPill { get; set; } = false;
        public double? MiniPillLeft { get; set; } = null;
        public double? MiniPillTop { get; set; } = null;
        public bool EnableEdgeVisualizer { get; set; } = false;
        /// <summary>"Bottom" | "Top"</summary>
        public string EdgeVisualizerPosition { get; set; } = "Bottom";
    }

    public enum MeetingMediaAction
    {
        PauseMusic = 0,
        DuckToPercent = 1,
        MuteMedia = 2
    }

    /// <summary>Unified Meeting Mode Pro settings replacing fragmented Call Autopilot and Smart Ducking controls.</summary>
    public class MeetingModeSettings
    {
        private int _duckTargetPercent = 15;
        private List<string> _customCallApps = [];
        private List<string> _ignoredProcesses = CreateDefaultIgnoredProcesses();

        public bool Enabled { get; set; } = true;
        public MeetingMediaAction MediaAction { get; set; } = MeetingMediaAction.PauseMusic;

        public int DuckTargetPercent
        {
            get => _duckTargetPercent;
            set => _duckTargetPercent = Math.Clamp(value, 0, 100);
        }

        public bool AutoResumeAfterCall { get; set; } = true;
        public bool SwitchToMeetingProfile { get; set; } = false;
        public string MeetingProfileId { get; set; } = "";
        public bool AutoLockMicLevel { get; set; } = false;
        public bool PauseFocusSoundscape { get; set; } = true;
        public bool IncludeGameVoiceChat { get; set; } = false;
        public bool HasMigratedLegacyCallSettings { get; set; } = false;

        public List<string> CustomCallApps
        {
            get => _customCallApps;
            set => _customCallApps = value ?? [];
        }

        public List<string> IgnoredProcesses
        {
            get => _ignoredProcesses;
            set => _ignoredProcesses = value ?? CreateDefaultIgnoredProcesses();
        }

        public static List<string> CreateDefaultIgnoredProcesses() =>
        [
            "obs64",
            "obs32",
            "nvcontainer",
            "nvidia broadcast",
            "audacity",
            "soundrecorder",
            "speechruntime"
        ];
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
