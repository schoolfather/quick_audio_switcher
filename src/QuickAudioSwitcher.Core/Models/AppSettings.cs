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
        public DspSettings Dsp { get; set; } = new();
        public CloudSyncSettings CloudSync { get; set; } = new();
        public CustomThemeSettings CustomTheme { get; set; } = new();
        public LocalFunnelMetricsData LocalMetrics { get; set; } = new();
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
}
