using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public class SettingsManager
    {
        private static readonly JsonSerializerOptions SchemaVersionJsonOptions = new()
        {
            Converters = { new FlexibleSchemaVersionConverter() }
        };

        private static readonly object _fileLock = new();
        private static SettingsManager? _instance;
        public static SettingsManager Instance => _instance ??= new SettingsManager();

        private readonly string _configDirectory;
        private readonly string _settingsFilePath;
        private readonly string _backupFilePath;

        private volatile AppSettings _cachedSettings = new();

        public AppSettings CurrentSettings => _cachedSettings;

        public void ResetToDefaults()
        {
            var target = _cachedSettings;
            var defaults = new AppSettings();
            lock (target)
            {
                foreach (var prop in typeof(AppSettings).GetProperties())
                {
                    if (!prop.CanRead || !prop.CanWrite) continue;
                    if (prop.Name is nameof(AppSettings.License) or nameof(AppSettings.SchemaVersion) or nameof(AppSettings.LegacyExtensionData)) continue;
                    prop.SetValue(target, prop.GetValue(defaults));
                }
            }
            SaveSettings(target);
        }

        public event EventHandler<AppSettings>? SettingsChanged;

        public Task SaveSettingsAsync(AppSettings settings)
        {
            _cachedSettings = settings;
            return Task.Run(() => SaveSettings(settings));
        }

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        public string ConfigDirectory => _configDirectory;
        public string SettingsFilePath => _settingsFilePath;

        public SettingsManager(string? configDirectory = null)
        {
            if (string.IsNullOrWhiteSpace(configDirectory))
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                _configDirectory = Path.Combine(localAppData, "QuickAudioSwitcher", "Config");
            }
            else
            {
                _configDirectory = configDirectory;
            }

            _settingsFilePath = Path.Combine(_configDirectory, "settings.json");
            _backupFilePath = Path.Combine(_configDirectory, "settings.json.bak");

            _cachedSettings = LoadSettings();
        }

        public void ExportTo(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Path is required", nameof(path));
            string json;
            lock (_cachedSettings)
            {
                json = JsonSerializer.Serialize(_cachedSettings, JsonOptions);
            }
            var copy = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            copy.License = new LicenseSettings();
            copy.LocalApiToken = string.Empty;
            AtomicFile.WriteAllText(path, JsonSerializer.Serialize(copy, JsonOptions));
        }

        public void ImportFrom(string path)
        {
            AppSettings? imported;
            try
            {
                imported = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions);
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException("Not a valid Quick Audio Switcher settings file.", ex);
            }
            if (imported == null || (imported.General == null && imported.Hotkeys == null && imported.Devices == null))
            {
                throw new InvalidDataException("Not a valid Quick Audio Switcher settings file.");
            }
            SettingsMigrator.Migrate(imported);

            var target = _cachedSettings;
            lock (target)
            {
                foreach (var prop in typeof(AppSettings).GetProperties())
                {
                    if (!prop.CanRead || !prop.CanWrite) continue;
                    if (prop.Name is nameof(AppSettings.License) or nameof(AppSettings.LegacyExtensionData)) continue;
                    var value = prop.GetValue(imported);
                    if (value != null) prop.SetValue(target, value);
                }
            }
            SaveSettings(target);
        }

        public AppSettings LoadSettings()
        {
            lock (_fileLock)
            {
                AppSettings? loaded = null;

                if (File.Exists(_settingsFilePath))
                {
                    loaded = TryLoadFileWithRecovery(_settingsFilePath, quarantineOnUnparseable: true);
                }

                if (loaded == null && File.Exists(_backupFilePath))
                {
                    loaded = TryLoadFileWithRecovery(_backupFilePath, quarantineOnUnparseable: false);
                }

                loaded ??= new AppSettings();
                SettingsMigrator.Migrate(loaded, _configDirectory, _settingsFilePath);
                _cachedSettings = loaded;
                return loaded;
            }
        }

        private AppSettings? TryLoadFileWithRecovery(string path, bool quarantineOnUnparseable)
        {
            string json;
            try
            {
                json = File.ReadAllText(path);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError($"[SettingsManager] Failed to read {path}", ex);
                return null;
            }

            try
            {
                var direct = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (direct != null) return direct;
            }
            catch (JsonException ex)
            {
                DiagnosticLogger.Instance.LogWarning($"[SettingsManager] Full JSON parse failed ({ex.Message}); attempting per-section recovery.");
                var partial = TryParsePerSection(json);
                if (partial != null) return partial;

                if (quarantineOnUnparseable)
                {
                    QuarantineCorruptFile(path);
                }
                return null;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError($"[SettingsManager] Unexpected error loading {path}", ex);
                return null;
            }

            return null;
        }

        private static AppSettings? TryParsePerSection(string json)
        {
            JsonObject? root;
            try
            {
                root = JsonNode.Parse(json) as JsonObject;
            }
            catch
            {
                return null;
            }

            if (root == null) return null;

            var result = new AppSettings();
            bool recoveredAny = false;

            foreach (var prop in typeof(AppSettings).GetProperties())
            {
                if (!prop.CanWrite || prop.Name == nameof(AppSettings.LegacyExtensionData)) continue;
                JsonNode? node = FindPropertyCaseInsensitive(root, prop.Name);
                if (node == null) continue;

                try
                {
                    if (prop.Name == nameof(AppSettings.SchemaVersion))
                    {
                        var val = JsonSerializer.Deserialize<int>(node.ToJsonString(), SchemaVersionJsonOptions);
                        result.SchemaVersion = val;
                        recoveredAny = true;
                    }
                    else
                    {
                        var value = node.Deserialize(prop.PropertyType, JsonOptions);
                        if (value != null)
                        {
                            prop.SetValue(result, value);
                            recoveredAny = true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogWarning($"[SettingsManager] Skipping corrupt settings section '{prop.Name}': {ex.Message}");
                }
            }

            return recoveredAny ? result : null;
        }

        private static JsonNode? FindPropertyCaseInsensitive(JsonObject obj, string name)
        {
            foreach (var kvp in obj)
            {
                if (string.Equals(kvp.Key, name, StringComparison.OrdinalIgnoreCase))
                    return kvp.Value;
            }
            return null;
        }

        private void QuarantineCorruptFile(string path)
        {
            try
            {
                string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                string corruptPath = Path.Combine(_configDirectory, $"settings.corrupt-{stamp}.json");
                File.Move(path, corruptPath, overwrite: true);
                DiagnosticLogger.Instance.LogWarning($"[SettingsManager] Renamed unparseable settings file to {Path.GetFileName(corruptPath)}");
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        /// <summary>
        /// Atomic Write via WriteThrough temp file + Flush(true) + File.Replace/File.Move (even on first save).
        /// </summary>
        public void SaveSettings(AppSettings settings)
        {
            lock (_fileLock)
            {
                _cachedSettings = settings;

                string json;
                lock (settings)
                {
                    json = JsonSerializer.Serialize(settings, JsonOptions);
                }

                AtomicFile.WriteAllText(_settingsFilePath, json, _backupFilePath);
            }

            try
            {
                SettingsChanged?.Invoke(this, settings);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[SettingsManager] SettingsChanged subscriber error", ex);
            }
        }
    }
}
