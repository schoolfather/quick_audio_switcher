using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace QuickAudioSwitcher.Services
{
    public sealed record SearchableSettingEntry(
        string Id,
        string PageName,
        string? SubTabName,
        string TargetElementName,
        string DisplayTitle,
        string CategoryLabel,
        string[] Synonyms);

    /// <summary>
    /// Accent-insensitive multilingual (EN/VI/DE/PT-BR) ASCII synonym search index for SoundBar SettingsWindow (5 tabs):
    /// General, Sound &amp; Headphones, Audio &amp; Routing, Automation, Hotkeys.
    /// </summary>
    public sealed class SettingsSearchIndex
    {
        private readonly List<(SearchableSettingEntry Entry, string NormalizedHaystack)> _entries = [];

        public SettingsSearchIndex(IEnumerable<SearchableSettingEntry> entries)
        {
            foreach (var entry in entries)
            {
                var combined = string.Join(" ", new[] { entry.DisplayTitle, entry.CategoryLabel }
                    .Concat(entry.Synonyms ?? Array.Empty<string>()));
                _entries.Add((entry, Normalize(combined)));
            }
        }

        public IReadOnlyList<SearchableSettingEntry> Search(string? query, int maxResults = 10)
        {
            string norm = Normalize(query);
            if (string.IsNullOrEmpty(norm)) return Array.Empty<SearchableSettingEntry>();

            var tokens = norm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return _entries
                .Where(item => tokens.All(t => item.NormalizedHaystack.Contains(t, StringComparison.Ordinal)))
                .OrderByDescending(item => Normalize(item.Entry.DisplayTitle).StartsWith(norm, StringComparison.Ordinal))
                .ThenBy(item => item.Entry.DisplayTitle.Length)
                .Take(maxResults)
                .Select(item => item.Entry)
                .ToList();
        }

        public static string Normalize(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return string.Empty;
            string formD = input.Trim().ToLowerInvariant().Replace('\u0111', 'd').Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(formD.Length);
            foreach (char c in formD)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        public static SettingsSearchIndex CreateDefault() => new(
        [
            new("startup", "NavGeneral", null, "ChkStartWithWindows", "Start with Windows", "General",
                ["startup", "boot", "khoi dong", "mo cung windows", "tray", "khay he thong"]),
            new("tray_scroll_volume", "NavGeneral", null, "ChkTrayScrollVolume", "Scroll Tray Icon for Volume", "General",
                ["tray", "scroll", "wheel", "cuon", "khay", "volume", "am luong", "master"]),
            new("theme", "NavGeneral", null, "CmbTheme", "Appearance & Theme", "General",
                ["theme", "dark", "light", "auto", "chu de", "giao dien", "sang", "toi", "macos"]),
            new("liquid_glass_style", "NavGeneral", null, "CmbLiquidGlassStyle", "Liquid Glass Material", "General",
                ["liquid glass", "glass", "clear", "tinted", "material", "vibrancy", "blur", "kinh", "kinh trong suot", "trong suot", "phu mau", "chat lieu", "tahoe", "macos"]),
            new("language", "NavGeneral", null, "CmbLanguage", "Language (EN / VI / DE / PT-BR)", "General",
                ["language", "ngon ngu", "vietnamese", "tieng viet", "english", "german", "deutsch", "de", "portuguese", "portugues", "brazil", "brasil", "pt-br"]),
            new("ui_sounds", "NavGeneral", null, "ChkEnableUiSounds", "Subtle UI Feedback Sounds", "General",
                ["ui sound", "ui sounds", "click", "tick", "feedback", "tactile", "am thanh", "phan hoi", "giao dien"]),
            new("desk_visuals", "NavGeneral", null, "CmbEdgeVisualizerPosition", "Desk Visuals & Edge Visualizer Position", "General",
                ["desk visuals", "edge visualizer", "mini player", "mini pill", "now playing", "top", "bottom", "reset position", "song nhac vien", "goc lam viec"]),
            new("osd_pill", "NavGeneral", null, "ChkEnableOsd", "macOS Pill OSD", "General",
                ["osd", "pill", "overlay", "thong bao", "am luong", "volume bar", "fullscreen"]),
            new("device_switch_chime", "NavGeneral", null, "ChkPlayDeviceSwitchChime", "Device Switch Chime", "General",
                ["chime", "sound", "am bao", "switch", "chuyen thiet bi", "cue", "audio feedback"]),
            new("persistent_mic_mute", "NavGeneral", null, "ChkPersistentMicMuteBanner", "Persistent Muted Mic Pill", "General",
                ["mic", "mute", "banner", "pill", "persistent", "unmute", "ghim", "tat mic", "bat mic"]),
            new("privacy", "NavGeneral", null, "ChkPresentationPrivacy", "Now Playing & Presentation Privacy", "General",
                ["now playing", "privacy", "rieng tu", "trinh chieu", "screen share", "chia se man hinh", "nhac"]),
            new("album_art_visualizer", "NavGeneral", null, "ChkShowAlbumArtVisualizer", "Album-Art Visualizer & Glow", "General",
                ["visualizer", "album art", "glow", "song nhac", "anh bia", "now playing", "mau sac"]),
            new("synced_lyrics", "NavGeneral", null, "ChkShowSyncedLyrics", "Synced Lyrics & Floating Pill", "General",
                ["lyrics", "loi bai hat", "floating", "pill", "lrclib", "karaoke", "dong bo", "click-through", "xuyen chuot"]),
            new("smart_guard", "NavGeneral", null, "ChkDeviceHijackGuard", "Smart Audio Guard & Hijack Protection", "General",
                ["guard", "hijack", "unplug", "pause on disconnect", "safe fade", "battery alert", "tai nghe", "headphone", "chong chiem", "an toan"]),
            new("audio_doctor", "NavSoundHeadphones", null, "CardAudioDoctor", "Audio Doctor (1-Click Diagnostics)", "Sound & Headphones",
                ["audio doctor", "doctor", "diagnose", "diagnostics", "fix", "repair", "check", "health", "troubleshoot", "bac si am thanh", "chan doan", "sua loi"]),
            new("sound_modes", "NavSoundHeadphones", null, "PanelSoundModes", "Smart Sound Modes, Night Mode & Spatial Audio", "Sound & Headphones",
                ["sound mode", "soundlab", "chat am", "tai nghe", "music", "nhac", "fps", "gaming", "podcast", "night mode", "ban dem", "spatial", "khong gian", "eq", "mmsys"]),
            new("hearing_cap", "NavSoundHeadphones", null, "ChkHearingCap", "Hearing Safety & Connect Volume Cap", "Sound & Headphones",
                ["hearing", "safety", "max volume", "safe volume", "connect cap", "cap", "limit", "ceiling", "ears", "spike", "bao ve thinh giac", "gioi han am luong", "toi da", "50", "95"]),
            new("preferred_priority", "NavSoundHeadphones", null, "PanelPreferredPriority", "Preferred Output Device Priority", "Sound & Headphones",
                ["priority", "preferred", "failover", "order", "backup device", "uu tien", "thu tu", "thiet bi phat", "du phong"]),
            new("bt_stereo_guard", "NavSoundHeadphones", null, "ChkBluetoothStereoGuard", "Bluetooth Hands-Free Stereo Guard", "Sound & Headphones",
                ["bluetooth", "bt", "stereo", "a2dp", "hands-free", "hfp", "ag audio", "fallback mic", "bao ve bluetooth", "nghet tieng"]),
            new("bt_connect_popup", "NavSoundHeadphones", null, "ChkShowBluetoothConnectPopup", "Bluetooth Connect Popup", "Sound & Headphones",
                ["airpods", "the ket noi tai nghe", "bluetooth", "earbuds", "popup", "connect", "connection card", "battery", "liquid glass", "preview", "tai nghe", "pin", "ket noi", "xem thu"]),
            new("mic_sidetone", "NavSoundHeadphones", null, "ChkMicSidetone", "Mic Monitor (Sidetone) & Noise Gate", "Sound & Headphones",
                ["sidetone", "mic monitor", "kiem am", "noise gate", "loc on", "micro", "giong noi", "feedback"]),
            new("devices", "NavAudioRouting", null, "PanelAudioRouting", "Output & Input Devices", "Audio & Routing",
                ["device", "thiet bi", "speaker", "loa", "headset", "tai nghe", "alias", "hide", "an", "favorite", "pin"]),
            new("mic_settings", "NavAudioRouting", null, "ChkMicLock", "Microphone Lock & Input", "Audio & Routing",
                ["mic", "micro", "microphone", "thu am", "input", "khoa mic", "tat mic", "mute"]),
            new("per_app_routing", "NavAudioRouting", null, "CardPerAppRouting", "Per-App Audio Routing (Free)", "Audio & Routing",
                ["routing", "dinh tuyen", "per-app", "ung dung", "mixer", "output", "free"]),
            new("dual_output", "NavAudioRouting", null, "CardDualOutput", "Dual Output — 2 Devices Simultaneously (Pro)", "Audio & Routing",
                ["dual output", "dual audio", "two headphones", "two speakers", "2 tai nghe", "2 loa", "shared audio", "sync offset", "simultaneous", "phat song song", "bluetooth"]),
            new("hidden_mixer_apps", "NavAudioRouting", null, "CardHiddenMixerApps", "Hidden Mixer Apps", "Audio & Routing",
                ["hidden", "hide", "unhide", "restore", "mixer", "app", "an", "bo tron", "khoi phuc"]),
            new("chatmix_ducking", "NavAudioRouting", null, "TxtChatMixApps", "Game / Chat Mix Voice Apps", "Audio & Routing",
                ["chatmix", "game", "chat", "voice apps", "discord", "teams", "zoom", "tron game chat"]),
            new("public_safe_mode", "NavAutomation", null, "ChkPublicSafeMode", "Public Safe Mode & Trusted Wi-Fi", "Automation",
                ["public safe", "an toan cong cong", "wifi", "wi-fi", "ssid", "trusted", "tin cay", "monitor unplug", "rut man hinh", "loa", "mute"]),
            new("profiles_rules", "NavAutomation", null, "PanelAutomation", "Audio Profiles & Auto-Switch Rules", "Automation",
                ["profile", "ho so", "rule", "quy tac", "tu dong", "automation", "game mode", "zalo", "discord"]),
            new("call_autopilot", "NavAutomation", null, "CardMeetingMode", "Meeting Mode (Pro) — Calls & Auto-Ducking", "Automation",
                ["meeting", "meeting mode", "che do hop", "hop", "cuoc hop", "call", "autopilot", "cuoc goi", "pause", "resume", "duck", "ducking", "tu giam nhac", "mute media", "google meet", "teams", "zoom", "discord", "listen-only", "mic lock", "soundscape", "ignore"]),
            new("audio_scenes", "NavAutomation", null, "PanelAudioScenes", "Audio Scenes (1-Click Presets)", "Automation",
                ["scene", "scenes", "audio scene", "preset", "deep work", "on air", "meeting", "fps", "boi canh", "pro"]),
            new("soundboard", "NavAutomation", null, "PanelSoundboard", "Soundboard Clips (.wav / .mp3)", "Automation",
                ["soundboard", "pad", "pads", "clip", "effect", "sfx", "wav", "mp3", "streamer", "am hieu ung", "pro"]),
            new("ptt_mode", "NavHotkeys", null, "CmbPttMode", "Push-to-Talk & Cough Mute Mode", "Hotkeys",
                ["ptt", "push to talk", "push-to-talk", "cough mute", "cough", "hold key", "mic mode", "tam tat mic", "giu de noi", "micro"]),
            new("hotkeys_all", "NavHotkeys", null, "PanelHotkeys", "Global Hotkeys", "Hotkeys",
                ["hotkey", "shortcut", "phim tat", "flyout", "cycle", "mute", "swap", "media", "play", "pause"]),
            new("hotkey_foreground_app", "NavHotkeys", null, "HotkeyCycleForegroundApp", "Cycle Foreground App Output", "Hotkeys",
                ["foreground", "focused", "app", "cycle", "route", "output", "hotkey", "phim tat", "ung dung dang mo", "pro"]),
            new("hotkey_focus_active_app", "NavHotkeys", null, "HotkeyFocusActiveApp", "Focus Active App (15%)", "Hotkeys",
                ["focus", "app", "solo", "duck", "15", "soft focus", "mixer", "hotkey", "phim tat", "tap trung", "am luong", "ung dung dang mo"]),
            new("replay_onboarding", "NavGeneral", null, "BtnReplayOnboarding", "Replay Welcome Onboarding", "General",
                ["onboarding", "welcome", "setup", "first run", "chao mung", "thiet lap ban dau", "huong dan"]),
            new("replay_tour", "NavGeneral", null, "BtnReplayTour", "Replay Interactive Flyout Tour", "General",
                ["tour", "guide", "walkthrough", "flyout", "tutorial", "help", "huong dan", "tour guide", "xem lai"])
        ]);
    }
}
