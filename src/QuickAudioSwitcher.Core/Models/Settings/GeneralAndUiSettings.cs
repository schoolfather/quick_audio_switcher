using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuickAudioSwitcher.Core.Models
{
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
        private int _opacityPercent = 95;
        public int OpacityPercent
        {
            get => _opacityPercent;
            set => _opacityPercent = Math.Clamp(value, 40, 100);
        }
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

    /// <summary>SoundBar v6.0 Pro custom theme accent override (defaults to Cyan #22D3EE).</summary>
    public class CustomThemeSettings
    {
        public bool Enabled { get; set; } = false;
        public string AccentHex { get; set; } = "#22D3EE";
    }
}
