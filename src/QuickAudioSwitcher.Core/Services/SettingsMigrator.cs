using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Upgrades settings written by older versions. Idempotent: safe to run on every startup.
    /// (1) Normalizes null sections first so no consumer ever hits NRE.
    /// (2) Backs up pre-migration settings.json (keeping last 3).
    /// (3) Maps legacy keys from LegacyExtensionData.
    /// (4) Clears LegacyExtensionData and stamps SchemaVersion = CurrentSchema (4).
    /// </summary>
    public static class SettingsMigrator
    {
        public const int CurrentSchema = 5;

        public sealed record ImportDiffPreview(
            int ChangedSectionsCount,
            IReadOnlyList<string> ChangedSections,
            IReadOnlyList<string> MissingDeviceIds);

        private static readonly JsonSerializerOptions LegacyJsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        /// <summary>Ensures no top-level or nested settings section/collection is null.</summary>
        public static void NormalizeNonNullDefaults(AppSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            settings.General ??= new GeneralSettings();
            settings.General.NightMode ??= new NightModeSettings();
            settings.General.DistinctUsageDays ??= [];
            settings.General.HiddenMixerApps ??= [];
            settings.General.PinnedMixerApps ??= [];
            if (string.IsNullOrWhiteSpace(settings.General.Language))
                settings.General.Language = "en-US";
            if (string.IsNullOrWhiteSpace(settings.General.Theme))
                settings.General.Theme = "System";

            settings.Osd ??= new OsdSettings();
            settings.UiSounds ??= new UiSoundSettings();
            settings.DynamicIsland ??= new DynamicIslandSettings();
            settings.DynamicIsland.CalendarNotes ??= [];
            settings.DynamicIsland.CalendarTasks ??= [];
            settings.DynamicIsland.Pomodoro ??= new PomodoroSessionState();
            if (string.IsNullOrWhiteSpace(settings.DynamicIsland.FloatingMode))
                settings.DynamicIsland.FloatingMode = settings.DynamicIsland.Enabled ? "Island" : (settings.Osd.Enabled ? "ClassicOsd" : "Off");
            if (string.IsNullOrWhiteSpace(settings.General.GlassPreset))
                settings.General.GlassPreset = "GraphiteMint";
            if (string.IsNullOrWhiteSpace(settings.General.PopupOpenMode))
                settings.General.PopupOpenMode = "RememberLast";
            if (string.IsNullOrWhiteSpace(settings.General.PresentationPrivacyMode))
                settings.General.PresentationPrivacyMode = "Off";
            if (string.IsNullOrWhiteSpace(settings.General.QasWindowControlsPlacement))
                settings.General.QasWindowControlsPlacement = "RightWindowsDefault";
            settings.VisualMigration ??= new VisualMigrationState();
            settings.ChatMix ??= new ChatMixSettings();
            settings.ChatMix.PerGameProfiles ??= [];
            settings.DesktopStudio ??= new DesktopStudioSettings();
            settings.DesktopStudio.PinnedDockApps ??= [];
            settings.LocalMetrics ??= new LocalFunnelMetricsData();

            settings.Devices ??= new DevicesSettings();
            settings.Devices.FavoriteRenderDeviceIds ??= [];
            settings.Devices.FavoriteCaptureDeviceIds ??= [];
            settings.Devices.HiddenDeviceIds ??= [];
            settings.Devices.DeviceMetadata ??= [];
            settings.Devices.RememberedVolumes ??= [];
            settings.Devices.DeviceVolumeCaps ??= [];
            settings.Devices.BlockedAutoHijackDeviceIds ??= [];
            settings.Devices.BlockedAutoHijackPatterns ??= [];

            settings.Hotkeys ??= new HotkeysSettings();
            settings.Hotkeys.OpenFlyout ??= new(["Win", "Alt"], "V", true);
            settings.Hotkeys.OpenIsland ??= new([], "", false);
            settings.Hotkeys.CycleOutputDevices ??= new(["Ctrl", "Alt"], "Q", true);
            if (string.IsNullOrWhiteSpace(settings.Hotkeys.CycleOutputScope))
                settings.Hotkeys.CycleOutputScope = "All";
            settings.Hotkeys.CycleFavoriteOutputDevices ??= new([], "", false);
            settings.Hotkeys.CycleInputDevices ??= new(["Ctrl", "Alt"], "W", false);
            settings.Hotkeys.ToggleGlobalMicMute ??= new(["Alt"], "M", true);
            settings.Hotkeys.ToggleMasterMute ??= new([], "", false);
            settings.Hotkeys.SwapPreviousPlayback ??= new(["Ctrl", "Alt"], "D", false);
            settings.Hotkeys.FocusMode ??= new(["Ctrl", "Alt"], "F", false);
            settings.Hotkeys.CommandPalette ??= new(["Ctrl", "Alt"], "P", false);
            settings.Hotkeys.RadialWheel ??= new(["Ctrl", "Alt"], "R", false);
            settings.Hotkeys.GameChatPriority ??= new(["Ctrl", "Alt"], "G", false);
            settings.Hotkeys.IslandQuickSwitch ??= new(["Ctrl", "Alt"], "A", false);
            settings.Hotkeys.TogglePomodoro ??= new([], "", false);
            settings.Hotkeys.ToggleSelectedMedia ??= new([], "", false);
            settings.Hotkeys.FocusActiveApp ??= new([], "", false);
            settings.Hotkeys.PushToTalk ??= new PushToTalkSettings();
            settings.Hotkeys.PushToTalk.HoldKey ??= new([], "", false);
            if (string.IsNullOrWhiteSpace(settings.Hotkeys.PushToTalk.Mode))
                settings.Hotkeys.PushToTalk.Mode = settings.Hotkeys.PushToTalk.Enabled ? "PushToTalk" : "Off";
            settings.Hotkeys.FocusedAppVolumeScroll ??= new FocusedAppVolumeScrollSettings();
            settings.Hotkeys.FocusedAppVolumeScroll.Modifiers ??= ["Alt"];
            settings.Hotkeys.FocusedAppMute ??= new(["Ctrl", "Alt"], "M", true);
            settings.Hotkeys.FocusedAppRouteNextDevice ??= new(["Ctrl", "Alt"], "S", true);
            settings.Hotkeys.PinnedAppShortcuts ??= [];

            settings.Profiles ??= [];
            foreach (var p in settings.Profiles)
            {
                if (p == null) continue;
                p.AppVolumeOverrides ??= [];
                p.AppMuteOverrides ??= [];
                p.AppRoutingOverrides ??= [];
            }

            settings.AutoSwitchRules ??= [];
            foreach (var r in settings.AutoSwitchRules)
            {
                if (r == null) continue;
                r.Triggers ??= new RuleTriggers();
                r.Triggers.ProcessNames ??= [];
                r.Actions ??= new RuleActions();
                r.Actions.DuckOtherApps ??= [];
                r.RevertOnExit ??= new RuleRevert();
            }

            settings.PerAppMemory ??= [];
            settings.SmartDucking ??= new SmartDuckingSettings();
            settings.SafeVolume ??= new SafeVolumeSettings();
            settings.SafeVolume.PerDeviceCapPercent ??= [];
            settings.SafeVolume.ExemptDeviceIds ??= [];

            settings.License ??= new LicenseSettings();
            settings.License.ProFeatureFreeUsesUsed ??= [];

            settings.Soundscape ??= new SoundscapeSettings();
            settings.Soundscape.FavoriteCombos ??= [];
            settings.Soundscape.TaskHeadline ??= "";

            settings.SleepTimer ??= new SleepTimerSettings();

            settings.HearingSafety ??= new HearingSafetySettings();
            settings.HearingSafety.PreferredOutputDeviceIds ??= [];

            settings.MeetingMode ??= new MeetingModeSettings();
            settings.MeetingMode.MeetingProfileId ??= "";
            settings.MeetingMode.CustomCallApps ??= [];
            settings.MeetingMode.IgnoredProcesses ??= MeetingModeSettings.CreateDefaultIgnoredProcesses();

            if (settings.AudioScenes == null || settings.AudioScenes.Count == 0)
            {
                settings.AudioScenes = AppSettings.CreateDefaultAudioScenes();
            }
            else
            {
                foreach (var scene in settings.AudioScenes)
                {
                    if (scene == null) continue;
                    scene.Id ??= "";
                    scene.Name ??= "";
                    scene.Icon ??= "Speaker";
                    scene.SoundMode ??= "Off";
                }
            }

            if (settings.SoundboardPads == null || settings.SoundboardPads.Count == 0)
            {
                settings.SoundboardPads = AppSettings.CreateDefaultSoundboardPads();
            }
            else
            {
                foreach (var pad in settings.SoundboardPads)
                {
                    if (pad == null) continue;
                    pad.Id ??= "";
                    pad.Name ??= "";
                    pad.FilePath ??= "";
                }
            }

            settings.DeskVisuals ??= new DeskVisualsSettings();
            if (string.IsNullOrWhiteSpace(settings.DeskVisuals.EdgeVisualizerPosition))
                settings.DeskVisuals.EdgeVisualizerPosition = "Bottom";
        }

        /// <returns>true if anything changed and the settings should be saved.</returns>
        public static bool Migrate(AppSettings settings, string? configDirectory = null, string? settingsFilePath = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            // (1) Always normalize non-null defaults first
            NormalizeNonNullDefaults(settings);

            bool hasLegacyExt = HasLegacyExtensionData(settings);
            bool needsV4FloatingPass = settings.VisualMigration.HasAppliedV4GlassOnce
                && !settings.VisualMigration.RevertedToClassic
                && !settings.VisualMigration.HasAppliedV4FloatingGlass;
            bool hasNonDefaultLegacyCallSettings =
                settings.SmartDucking.Enabled
                || !settings.Devices.AutoPauseMusicOnCall
                || !settings.Devices.AutoResumeMusicAfterCall
                || !settings.Soundscape.PauseDuringCalls
                || settings.SoundLab.CallDuckingTargetPercent != 15;
            bool needsMeetingMigration = !settings.MeetingMode.HasMigratedLegacyCallSettings
                && (settings.SchemaVersion < CurrentSchema || hasNonDefaultLegacyCallSettings);
            if (settings.SchemaVersion >= CurrentSchema && !hasLegacyExt && !needsV4FloatingPass && !needsMeetingMigration)
            {
                return false;
            }

            int oldVersion = settings.SchemaVersion;

            // (2) Backup pre-migration file (keep last 3)
            if (oldVersion < CurrentSchema && !string.IsNullOrWhiteSpace(settingsFilePath) && File.Exists(settingsFilePath))
            {
                BackupBeforeMigration(configDirectory ?? Path.GetDirectoryName(settingsFilePath) ?? ".", settingsFilePath, oldVersion);
            }

            // (3) Map legacy keys from LegacyExtensionData
            MapLegacyRootExtensionData(settings);
            MapLegacyHotkeyExtensionData(settings.Hotkeys);
            foreach (var profile in settings.Profiles)
            {
                if (profile != null) MapLegacyProfileExtensionData(profile);
            }

            // v1.0 legacy language fix: v1/v2.0 persisted vi-VN on first run unconditionally
            if (oldVersion <= 1 && string.Equals(settings.General.Language, "vi-VN", StringComparison.OrdinalIgnoreCase))
            {
                settings.General.Language = "System";
            }

            if (string.IsNullOrWhiteSpace(settings.General.Language))
            {
                settings.General.Language = "en-US";
            }

            // v4 -> v5 (Decision 3B): Snapshot pre-v4 visual state once, activate standard Graphite-Mint glass once,
            // preserve all devices, profiles, rules, entitlement, and dual legacy playback hotkeys.
            if (oldVersion < 5 || needsV4FloatingPass)
            {
                ApplyV5Migration3B(settings);
            }

            if (needsMeetingMigration)
            {
                MigrateLegacyCallSettingsToMeetingMode(settings);
            }

            // (4) Clear LegacyExtensionData and stamp SchemaVersion = CurrentSchema
            settings.LegacyExtensionData = null;
            settings.Hotkeys.LegacyExtensionData = null;
            foreach (var profile in settings.Profiles)
            {
                if (profile != null) profile.LegacyExtensionData = null;
            }

            settings.SchemaVersion = CurrentSchema;
            return true;
        }

        private static void ApplyV5Migration3B(AppSettings settings)
        {
            // 1. Capture pre-v4 visual snapshot and apply Graphite-Mint Glass once
            if (!settings.VisualMigration.HasAppliedV4GlassOnce)
            {
                settings.VisualMigration.PreV4Snapshot ??= new PreV4VisualSnapshot(
                    Theme: settings.General.Theme,
                    VisualStyle: settings.DynamicIsland.VisualStyle,
                    IslandEnabled: settings.DynamicIsland.Enabled,
                    ClassicOsdEnabled: settings.Osd.Enabled,
                    UseEdgeNotchStyle: settings.DynamicIsland.UseEdgeNotchStyle,
                    AccentTheme: settings.DynamicIsland.AccentTheme,
                    IsFlyoutCompactMode: settings.General.IsFlyoutCompactMode);

                settings.General.GlassPreset = "GraphiteMint";
                settings.DynamicIsland.VisualStyle = "glass";
                settings.DynamicIsland.UseEdgeNotchStyle = false;
                settings.DynamicIsland.TopOffsetDip = 8;
                settings.DynamicIsland.AccentTheme = "GraphiteMint";
                settings.DynamicIsland.FloatingMode = settings.DynamicIsland.Enabled
                    ? "Island"
                    : (settings.Osd.Enabled ? "ClassicOsd" : "Off");
                settings.VisualMigration.HasAppliedV4GlassOnce = true;
                settings.VisualMigration.HasAppliedV4FloatingGlass = true;
                settings.VisualMigration.RevertedToClassic = false;
            }
            else if (!settings.VisualMigration.RevertedToClassic && !settings.VisualMigration.HasAppliedV4FloatingGlass)
            {
                settings.General.GlassPreset = "GraphiteMint";
                settings.DynamicIsland.VisualStyle = "glass";
                settings.DynamicIsland.UseEdgeNotchStyle = false;
                settings.DynamicIsland.TopOffsetDip = 8;
                settings.DynamicIsland.AccentTheme = "GraphiteMint";
                settings.VisualMigration.HasAppliedV4FloatingGlass = true;
            }

            // 2. Migrate legacy 1-line CalendarNotes into structured CalendarTasks without data loss
            if (settings.DynamicIsland.CalendarNotes.Count > 0 && settings.DynamicIsland.CalendarTasks.Count == 0)
            {
                foreach (var kvp in settings.DynamicIsland.CalendarNotes)
                {
                    if (string.IsNullOrWhiteSpace(kvp.Key) || string.IsNullOrWhiteSpace(kvp.Value)) continue;
                    settings.DynamicIsland.CalendarTasks.Add(new CalendarTaskItem(
                        Id: $"migrated-{kvp.Key}",
                        DateIso: kvp.Key.Trim(),
                        Title: kvp.Value.Trim()));
                }
            }

            // 3. Preserve dual legacy playback-switch hotkeys (All vs Favorites)
            if (settings.Hotkeys.IslandQuickSwitch is { Enabled: true } favLegacy &&
                !string.IsNullOrWhiteSpace(favLegacy.Key) &&
                string.IsNullOrWhiteSpace(settings.Hotkeys.CycleFavoriteOutputDevices.Key))
            {
                settings.Hotkeys.CycleFavoriteOutputDevices = new HotkeyBinding(
                    new List<string>(favLegacy.Modifiers ?? []),
                    favLegacy.Key,
                    true);
            }
        }

        private static void MigrateLegacyCallSettingsToMeetingMode(AppSettings settings)
        {
            var mm = settings.MeetingMode;
            if (mm.HasMigratedLegacyCallSettings) return;

            var devices = settings.Devices;
            var ducking = settings.SmartDucking;
            var soundLab = settings.SoundLab;
            var soundscape = settings.Soundscape;

            if (ducking.Enabled)
            {
                mm.Enabled = true;
                mm.MediaAction = MeetingMediaAction.DuckToPercent;
            }
            else if (devices.AutoPauseMusicOnCall)
            {
                mm.Enabled = true;
                mm.MediaAction = MeetingMediaAction.PauseMusic;
            }
            else
            {
                mm.Enabled = false;
                mm.MediaAction = MeetingMediaAction.PauseMusic;
            }

            mm.AutoResumeAfterCall = devices.AutoResumeMusicAfterCall;
            mm.PauseFocusSoundscape = soundscape.PauseDuringCalls;

            int legacyDuckPercent = soundLab.CallDuckingTargetPercent != 15
                ? soundLab.CallDuckingTargetPercent
                : (ducking.Enabled ? ducking.DuckedVolumePercent : soundLab.CallDuckingTargetPercent);
            mm.DuckTargetPercent = Math.Clamp(legacyDuckPercent, 0, 100);

            mm.HasMigratedLegacyCallSettings = true;
        }

        /// <summary>
        /// Decision 3B: Restores pre-v4 visual appearance across restarts without touching mic levels, devices, profiles, or rules.
        /// </summary>
        public static bool RevertVisualUpgrade3B(AppSettings settings)
        {
            if (settings?.VisualMigration?.PreV4Snapshot == null) return false;
            var snap = settings.VisualMigration.PreV4Snapshot;

            settings.General.Theme = snap.Theme;
            settings.General.GlassPreset = "SequoiaDark";
            settings.General.IsFlyoutCompactMode = snap.IsFlyoutCompactMode;
            settings.DynamicIsland.VisualStyle = snap.VisualStyle;
            settings.DynamicIsland.Enabled = snap.IslandEnabled;
            settings.DynamicIsland.UseEdgeNotchStyle = snap.UseEdgeNotchStyle;
            settings.DynamicIsland.AccentTheme = snap.AccentTheme;
            settings.DynamicIsland.FloatingMode = snap.IslandEnabled ? "Island" : (snap.ClassicOsdEnabled ? "ClassicOsd" : "Off");
            settings.Osd.Enabled = snap.ClassicOsdEnabled;
            settings.VisualMigration.RevertedToClassic = true;
            return true;
        }

        /// <summary>Scoped Reset: resets only Floating UI (Island, OSD, Popup, Desktop Studio) while preserving hotkeys, devices, profiles, and rules.</summary>
        public static void ResetFloatingUiOnly(AppSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            var preservedTasks = settings.DynamicIsland.CalendarTasks;
            var preservedNotes = settings.DynamicIsland.CalendarNotes;
            settings.Osd = new OsdSettings();
            settings.DynamicIsland = new DynamicIslandSettings
            {
                CalendarTasks = preservedTasks,
                CalendarNotes = preservedNotes
            };
            settings.DesktopStudio = new DesktopStudioSettings();
            settings.General.GlassPreset = "GraphiteMint";
            settings.General.PopupOpenMode = "RememberLast";
            settings.General.IsFlyoutCompactMode = false;
            settings.General.PresentationPrivacyMode = "Off";
        }

        /// <summary>Exports settings JSON with secrets (LocalApiToken) and license metadata stripped (PDF 2 p.9).</summary>
        public static string ExportSanitizedJson(AppSettings settings)
        {
            var json = JsonSerializer.Serialize(settings);
            var clone = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            clone.LocalApiToken = "";
            clone.License = new LicenseSettings();
            return JsonSerializer.Serialize(clone, new JsonSerializerOptions { WriteIndented = true });
        }

        /// <summary>Summarizes what will change and which device IDs are missing on this PC before committing an import.</summary>
        public static ImportDiffPreview PreviewImportDiff(
            AppSettings current,
            AppSettings incoming,
            IReadOnlyList<AudioDeviceInfo> liveDevices)
        {
            NormalizeNonNullDefaults(current);
            NormalizeNonNullDefaults(incoming);

            var changed = new List<string>();
            if (JsonSerializer.Serialize(current.General) != JsonSerializer.Serialize(incoming.General)) changed.Add("General");
            if (JsonSerializer.Serialize(current.DynamicIsland) != JsonSerializer.Serialize(incoming.DynamicIsland) ||
                JsonSerializer.Serialize(current.Osd) != JsonSerializer.Serialize(incoming.Osd)) changed.Add("FloatingUI");
            if (JsonSerializer.Serialize(current.Hotkeys) != JsonSerializer.Serialize(incoming.Hotkeys)) changed.Add("Hotkeys");
            if (JsonSerializer.Serialize(current.Devices) != JsonSerializer.Serialize(incoming.Devices)) changed.Add("Devices");
            if (JsonSerializer.Serialize(current.Profiles) != JsonSerializer.Serialize(incoming.Profiles)) changed.Add("Profiles");
            if (JsonSerializer.Serialize(current.AutoSwitchRules) != JsonSerializer.Serialize(incoming.AutoSwitchRules)) changed.Add("Rules");

            var liveIds = new HashSet<string>(liveDevices.Select(d => d.Id), StringComparer.OrdinalIgnoreCase);
            var referencedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in incoming.Devices.FavoriteRenderDeviceIds) if (!string.IsNullOrWhiteSpace(id)) referencedIds.Add(id);
            foreach (var id in incoming.Devices.FavoriteCaptureDeviceIds) if (!string.IsNullOrWhiteSpace(id)) referencedIds.Add(id);
            if (!string.IsNullOrWhiteSpace(incoming.Devices.PinnedPlaybackDeviceId)) referencedIds.Add(incoming.Devices.PinnedPlaybackDeviceId);
            if (!string.IsNullOrWhiteSpace(incoming.Devices.PinnedCaptureDeviceId)) referencedIds.Add(incoming.Devices.PinnedCaptureDeviceId);
            foreach (var p in incoming.Profiles)
            {
                if (!string.IsNullOrWhiteSpace(p.RenderDeviceId)) referencedIds.Add(p.RenderDeviceId);
                if (!string.IsNullOrWhiteSpace(p.CaptureDeviceId)) referencedIds.Add(p.CaptureDeviceId);
            }

            var missing = referencedIds.Where(id => !liveIds.Contains(id)).OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();
            return new ImportDiffPreview(changed.Count, changed, missing);
        }

        private static bool HasLegacyExtensionData(AppSettings settings)
        {
            if (settings.LegacyExtensionData is { Count: > 0 }) return true;
            if (settings.Hotkeys?.LegacyExtensionData is { Count: > 0 }) return true;
            if (settings.Profiles != null && settings.Profiles.Any(p => p?.LegacyExtensionData is { Count: > 0 })) return true;
            return false;
        }

        private static void MapLegacyRootExtensionData(AppSettings settings)
        {
            var ext = settings.LegacyExtensionData;
            if (ext == null || ext.Count == 0) return;

            if (TryGetExtension(ext, "Automation", out var autoElem) && autoElem.ValueKind == JsonValueKind.Object)
            {
                if (autoElem.TryGetProperty("Rules", out var rulesElem) || autoElem.TryGetProperty("rules", out rulesElem))
                {
                    try
                    {
                        var rules = JsonSerializer.Deserialize<List<AutoSwitchRule>>(rulesElem.GetRawText(), LegacyJsonOptions);
                        if (rules is { Count: > 0 } && settings.AutoSwitchRules.Count == 0)
                        {
                            settings.AutoSwitchRules = rules;
                        }
                    }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                }
            }
        }

        private static void MapLegacyHotkeyExtensionData(HotkeysSettings hotkeys)
        {
            var ext = hotkeys.LegacyExtensionData;
            if (ext == null || ext.Count == 0) return;

            if (TryDeserializeExtension<HotkeyBinding>(ext, "CyclePlaybackDevice", out var cp) && cp != null)
                hotkeys.CycleOutputDevices = cp;
            if (TryDeserializeExtension<HotkeyBinding>(ext, "CycleCaptureDevice", out var cc) && cc != null)
                hotkeys.CycleInputDevices = cc;
            if (TryDeserializeExtension<HotkeyBinding>(ext, "ToggleMicMute", out var tm) && tm != null)
                hotkeys.ToggleGlobalMicMute = tm;
        }

        private static void MapLegacyProfileExtensionData(AudioProfile profile)
        {
            var ext = profile.LegacyExtensionData;
            if (ext == null || ext.Count == 0) return;

            if (string.IsNullOrEmpty(profile.RenderDeviceId))
            {
                if (TryGetStringExtension(ext, "PlaybackDeviceId", out var pd) && !string.IsNullOrEmpty(pd))
                    profile.RenderDeviceId = pd;
                else if (TryGetStringExtension(ext, "DefaultRenderDeviceId", out var dr) && !string.IsNullOrEmpty(dr))
                    profile.RenderDeviceId = dr;
            }

            if (string.IsNullOrEmpty(profile.CaptureDeviceId))
            {
                if (TryGetStringExtension(ext, "DefaultCaptureDeviceId", out var dc) && !string.IsNullOrEmpty(dc))
                    profile.CaptureDeviceId = dc;
            }

            if (TryGetIntExtension(ext, "PlaybackVolume", out int pv))
                profile.DefaultOutputVolume = pv;
            else if (TryGetIntExtension(ext, "MasterRenderVolume", out int mrv))
                profile.DefaultOutputVolume = mrv;

            if (TryGetIntExtension(ext, "CaptureVolume", out int cv))
                profile.DefaultMicVolume = cv;
            else if (TryGetIntExtension(ext, "MasterCaptureVolume", out int mcv))
                profile.DefaultMicVolume = mcv;

            if (TryGetBoolExtension(ext, "IsCaptureMuted", out bool muted))
                profile.ForceMicUnmute = !muted;
        }

        private static void BackupBeforeMigration(string dir, string settingsFilePath, int oldVersion)
        {
            try
            {
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string backupPath = Path.Combine(dir, $"settings.v{oldVersion}.bak.json");
                File.Copy(settingsFilePath, backupPath, overwrite: true);

                // Keep last 3 migration backups
                var backups = Directory.GetFiles(dir, "settings.v*.bak.json")
                    .Select(p => new FileInfo(p))
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Skip(3)
                    .ToList();

                foreach (var stale in backups)
                {
                    try { stale.Delete(); } catch { }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private static bool TryGetExtension(Dictionary<string, JsonElement> ext, string key, out JsonElement value)
        {
            foreach (var kvp in ext)
            {
                if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    value = kvp.Value;
                    return true;
                }
            }
            value = default;
            return false;
        }

        private static bool TryDeserializeExtension<T>(Dictionary<string, JsonElement> ext, string key, out T? result)
        {
            result = default;
            if (!TryGetExtension(ext, key, out var elem)) return false;
            try
            {
                result = JsonSerializer.Deserialize<T>(elem.GetRawText(), LegacyJsonOptions);
                return result != null;
            }
            catch { return false; }
        }

        private static bool TryGetStringExtension(Dictionary<string, JsonElement> ext, string key, out string? result)
        {
            result = null;
            if (!TryGetExtension(ext, key, out var elem) || elem.ValueKind != JsonValueKind.String) return false;
            result = elem.GetString();
            return true;
        }

        private static bool TryGetIntExtension(Dictionary<string, JsonElement> ext, string key, out int result)
        {
            result = 0;
            if (!TryGetExtension(ext, key, out var elem) || elem.ValueKind != JsonValueKind.Number) return false;
            return elem.TryGetInt32(out result);
        }

        private static bool TryGetBoolExtension(Dictionary<string, JsonElement> ext, string key, out bool result)
        {
            result = false;
            if (!TryGetExtension(ext, key, out var elem)) return false;
            if (elem.ValueKind == JsonValueKind.True) { result = true; return true; }
            if (elem.ValueKind == JsonValueKind.False) { result = false; return true; }
            return false;
        }
    }
}
