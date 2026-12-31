using System;
using System.IO;
using System.Text.Json;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public sealed record CloudSyncResult(bool Success, string Direction, string FilePath, string? ErrorMessage = null);

    /// <summary>
    /// Zero-server Pro Cloud Sync backed by OneDrive or any user-selected cloud folder (Google Drive, Dropbox, iCloud).
    /// Always sanitizes secrets (LocalApiToken) and license state before writing.
    /// </summary>
    public sealed class CloudSyncService
    {
        public const string SyncFileName = "soundbar-sync.json";

        public static string? ResolveDefaultOneDriveFolder()
        {
            string? oneDrive = Environment.GetEnvironmentVariable("OneDriveConsumer")
                               ?? Environment.GetEnvironmentVariable("OneDrive");
            if (string.IsNullOrWhiteSpace(oneDrive) || !Directory.Exists(oneDrive))
                return null;
            return Path.Combine(oneDrive, "Apps", "SoundBar");
        }

        public string? ResolveEffectiveFolder(AppSettings settings)
        {
            string? configured = settings?.CloudSync?.SyncFolderPath;
            if (!string.IsNullOrWhiteSpace(configured))
                return configured;
            return ResolveDefaultOneDriveFolder();
        }

        public CloudSyncResult PushToCloud(AppSettings settings, string? folderOverride = null)
        {
            string? folder = folderOverride ?? ResolveEffectiveFolder(settings);
            if (string.IsNullOrWhiteSpace(folder))
            {
                return new CloudSyncResult(false, "Push", "", "No cloud sync folder available.");
            }

            try
            {
                Directory.CreateDirectory(folder);
                string filePath = Path.Combine(folder, SyncFileName);
                string json = SettingsMigrator.ExportSanitizedJson(settings);
                AtomicFile.WriteAllText(filePath, json);
                settings.CloudSync.LastSyncedUtc = DateTime.UtcNow;
                return new CloudSyncResult(true, "Push", filePath);
            }
            catch (Exception ex)
            {
                return new CloudSyncResult(false, "Push", folder, ex.Message);
            }
        }

        public CloudSyncResult PullFromCloud(AppSettings target, string? folderOverride = null)
        {
            string? folder = folderOverride ?? ResolveEffectiveFolder(target);
            if (string.IsNullOrWhiteSpace(folder))
            {
                return new CloudSyncResult(false, "Pull", "", "No cloud sync folder available.");
            }

            string filePath = Path.Combine(folder, SyncFileName);
            if (!File.Exists(filePath))
            {
                return new CloudSyncResult(false, "Pull", filePath, "Remote sync file does not exist.");
            }

            try
            {
                string json = File.ReadAllText(filePath);
                var incoming = JsonSerializer.Deserialize<AppSettings>(json);
                if (incoming == null)
                {
                    return new CloudSyncResult(false, "Pull", filePath, "Invalid sync JSON payload.");
                }

                SettingsMigrator.NormalizeNonNullDefaults(incoming);
                // Preserve local secrets & license entitlement
                target.Profiles = incoming.Profiles;
                target.AutoSwitchRules = incoming.AutoSwitchRules;
                target.Devices = incoming.Devices;
                target.Hotkeys = incoming.Hotkeys;
                target.Dsp = incoming.Dsp;
                target.CustomTheme = incoming.CustomTheme;
                target.CloudSync.LastSyncedUtc = DateTime.UtcNow;
                return new CloudSyncResult(true, "Pull", filePath);
            }
            catch (Exception ex)
            {
                return new CloudSyncResult(false, "Pull", filePath, ex.Message);
            }
        }
    }
}
