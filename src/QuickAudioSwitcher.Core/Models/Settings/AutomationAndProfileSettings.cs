using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuickAudioSwitcher.Core.Models
{
    public class AutomationSettings
    {
        public bool Enabled { get; set; } = true;
        public List<AutoSwitchRule> Rules { get; set; } = [];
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
        /// <summary>Per-device direct activation hotkeys (deviceId -> HotkeyBinding, e.g. Alt+1 Speakers, Alt+2 Headset).</summary>
        public Dictionary<string, HotkeyBinding> PerDeviceHotkeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Optional XInput gamepad chord shortcuts (Pro).</summary>
        public GamepadShortcutsSettings GamepadShortcuts { get; set; } = new();

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? LegacyExtensionData { get; set; }
    }

    public class GamepadShortcutsSettings
    {
        public bool Enabled { get; set; } = false;
        public string VolumeUpChord { get; set; } = "Back+DPadUp";
        public string VolumeDownChord { get; set; } = "Back+DPadDown";
        public string ToggleMicMuteChord { get; set; } = "Back+X";
        public string CycleOutputChord { get; set; } = "Back+Y";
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
        /// <summary>Optional Rust DSP EQ preset ID applied automatically when this profile activates (Pro).</summary>
        public string? EqPresetId { get; set; } = null;
        /// <summary>Optional AI Mic RNNoise override applied when this profile activates (Pro).</summary>
        public bool? EnableAiMicDenoise { get; set; } = null;
        /// <summary>Optional Windows pointer speed (1..20; 10 = standard 6/11 1:1) applied while profile is active.</summary>
        public int? WindowsMouseSpeed1To20 { get; set; } = null;
        /// <summary>Optional Windows Enhance Pointer Precision override while profile is active.</summary>
        public bool? DisableMouseAcceleration { get; set; } = null;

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

    public enum MeetingMediaAction
    {
        PauseMusic = 0,
        DuckToPercent = 1,
        MuteMedia = 2
    }

    /// <summary>Unified Meeting Mode Pro settings replacing fragmented Call Autopilot and Smart Ducking controls.</summary>
    public class MeetingModeSettings
    {
        private int _duckTargetPercent = 10;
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
}
