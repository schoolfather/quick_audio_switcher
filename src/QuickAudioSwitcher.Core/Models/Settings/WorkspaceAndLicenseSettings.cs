using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuickAudioSwitcher.Core.Models
{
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

    /// <summary>SoundBar v6.0 zero-server Cloud Sync settings (OneDrive or user-selected cloud folder).</summary>
    public class CloudSyncSettings
    {
        public bool Enabled { get; set; } = false;
        public string? SyncFolderPath { get; set; }
        public DateTime? LastSyncedUtc { get; set; }
    }
}
