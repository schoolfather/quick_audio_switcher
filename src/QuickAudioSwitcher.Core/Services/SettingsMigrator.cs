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
        public const int CurrentSchema = 4;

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
            if (string.IsNullOrWhiteSpace(settings.General.Language))
                settings.General.Language = "en-US";
            if (string.IsNullOrWhiteSpace(settings.General.Theme))
                settings.General.Theme = "System";

            settings.Osd ??= new OsdSettings();
            settings.DynamicIsland ??= new DynamicIslandSettings();
            settings.DynamicIsland.CalendarNotes ??= [];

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
            settings.Hotkeys.CycleOutputDevices ??= new(["Ctrl", "Alt"], "Q", true);
            settings.Hotkeys.CycleInputDevices ??= new(["Ctrl", "Alt"], "W", true);
            settings.Hotkeys.ToggleGlobalMicMute ??= new(["Alt"], "M", true);
            settings.Hotkeys.SwapPreviousPlayback ??= new(["Ctrl", "Alt"], "D", true);
            settings.Hotkeys.FocusMode ??= new(["Ctrl", "Alt"], "F", true);
            settings.Hotkeys.CommandPalette ??= new(["Ctrl", "Alt"], "P", true);
            settings.Hotkeys.RadialWheel ??= new(["Ctrl", "Alt"], "R", true);
            settings.Hotkeys.GameChatPriority ??= new(["Ctrl", "Alt"], "G", false);
            settings.Hotkeys.IslandQuickSwitch ??= new(["Ctrl", "Alt"], "A", true);
            settings.Hotkeys.PushToTalk ??= new PushToTalkSettings();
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
        }

        /// <returns>true if anything changed and the settings should be saved.</returns>
        public static bool Migrate(AppSettings settings, string? configDirectory = null, string? settingsFilePath = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            // (1) Always normalize non-null defaults first
            NormalizeNonNullDefaults(settings);

            bool hasLegacyExt = HasLegacyExtensionData(settings);
            if (settings.SchemaVersion >= CurrentSchema && !hasLegacyExt)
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
