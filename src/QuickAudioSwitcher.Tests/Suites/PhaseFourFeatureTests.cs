using System;
using System.Linq;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Tests.Harness;
using QuickAudioSwitcher.Tests.Mocks;
using QuickAudioSwitcher.ViewModels;

namespace QuickAudioSwitcher.Tests.Suites
{
    /// <summary>v3 Phase 4 features: device swap history, live endpoint meters, custom device icons, new hotkey.</summary>
    public class PhaseFourFeatureTests : ITestSuite
    {
        public string Name => "PhaseFourFeatureTests";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("Test_P4_SwapHistory_ReturnsPreviousAvailableDevice", Test_SwapHistory_Previous);
            registry.Add("Test_P4_SwapHistory_SkipsUnpluggedAndHandlesEmpty", Test_SwapHistory_SkipsUnplugged);
            registry.Add("Test_P4_SwapHistory_FlipsBackAndForth", Test_SwapHistory_FlipsBackAndForth);
            registry.Add("Test_P4_Flyout_PrefersEndpointPeak_AndMetersMic", Test_Flyout_EndpointPeaks);
            registry.Add("Test_P4_Flyout_MutedMicShowsNoLevel", Test_Flyout_MutedMicNoLevel);
            registry.Add("Test_P4_DeviceViewModel_HonorsCustomIcon", Test_DeviceViewModel_CustomIcon);
            registry.Add("Test_P4_Hotkeys_SwapPlaybackHasStatusAndDefault", Test_Hotkeys_SwapStatus);
            registry.Add("Test_P4_AutoConnect_SwitchesToNewDevice_AndReturnsOnDisconnect", Test_AutoConnect_SwitchAndReturn);
            registry.Add("Test_P4_AutoConnect_IgnoresControllersHiddenAndFreeUsers", Test_AutoConnect_Ignores);
            registry.Add("Test_P4_AutoConnect_UserChoiceStopsRevert", Test_AutoConnect_UserTakesOver);
            registry.Add("Test_P4_Backup_ExportImportRoundTrip_KeepsLicense", Test_Backup_RoundTrip);
            registry.Add("Test_P4_Backup_InvalidFileChangesNothing", Test_Backup_Invalid);
            registry.Add("Test_P4_FocusMode_MutesOthers_RestoresOnlyWhatItMuted", Test_FocusMode_Toggle);
            registry.Add("Test_P4_FocusMode_FreeUsersBlocked", Test_FocusMode_Free);
            registry.Add("Test_P4_TimeRule_WindowMath_IncludingMidnight", Test_TimeRule_Window);
            registry.Add("Test_P4_TimeRule_TriggerTypeRoundTrip", Test_TimeRule_TriggerType);
            registry.Add("Test_P4_TimeRule_EngineActivatesAndReverts", Test_TimeRule_Engine);
            registry.Add("Test_P4_Palette_DiacriticInsensitiveMultiWordFilter", Test_Palette_Filter);
            registry.Add("Test_P4_Palette_RankingSelectionAndExecute", Test_Palette_Execute);
        }

        private static CommandPaletteViewModel CreatePalette(Action<string> ran) => new(
        [
            new CommandPaletteItem("Phát qua Loa (Realtek)", "Thiết bị phát · loa tai nghe", Wpf.Ui.Controls.SymbolRegular.Speaker224, () => ran("speakers")),
            new CommandPaletteItem("Play through WH-1000XM5", "Playback device · headphones", Wpf.Ui.Controls.SymbolRegular.Headphones24, () => ran("headphones")),
            new CommandPaletteItem("Activate profile Gaming", "Audio profile", Wpf.Ui.Controls.SymbolRegular.Flash24, () => ran("gaming")),
            new CommandPaletteItem("Mute / unmute microphone", "Action", Wpf.Ui.Controls.SymbolRegular.MicOff24, () => ran("mic")),
        ]);

        private static void Test_Palette_Filter()
        {
            var vm = CreatePalette(_ => { });
            Assert.AreEqual(4, vm.Results.Count, "Empty query shows everything");
            vm.Query = "loa";
            Assert.AreEqual(1, vm.Results.Count);
            Assert.AreEqual("Phát qua Loa (Realtek)", vm.Results[0].Title);
            vm.Query = "phat qua";  // typed without Vietnamese diacritics
            Assert.AreEqual(1, vm.Results.Count, "Diacritic-insensitive");
            vm.Query = "PLAY  wh";   // case + extra spaces, words in any position
            Assert.AreEqual("Play through WH-1000XM5", vm.Results.Single().Title);
            vm.Query = "xyz";
            Assert.IsTrue(vm.HasNoResults);
            Assert.AreEqual("dang dung", CommandPaletteViewModel.Normalize("Đang  dùng"), "đ → d, marks removed, spaces collapsed");
        }

        private static void Test_Palette_Execute()
        {
            string? ran = null;
            var vm = CreatePalette(x => ran = x);
            vm.Query = "mic";
            Assert.AreEqual("Mute / unmute microphone", vm.SelectedItem?.Title, "First result is preselected");
            vm.Query = "a";
            Assert.AreEqual("Activate profile Gaming", vm.Results[0].Title, "Titles starting with the query rank first");
            vm.MoveSelection(+1);
            vm.MoveSelection(+100);
            Assert.AreEqual(vm.Results[^1], vm.SelectedItem, "Selection clamps at the end");
            vm.Query = "gaming";
            Assert.IsTrue(vm.ExecuteSelected());
            Assert.AreEqual("gaming", ran);
            vm.Query = "nothing-matches";
            Assert.IsFalse(vm.ExecuteSelected());
        }

        private static void Test_TimeRule_Window()
        {
            var day = new RuleTriggers { UseTimeWindow = true, TimeStartHour = 9, TimeEndHour = 18 };
            Assert.IsTrue(day.IsInTimeWindow(new DateTime(2026, 11, 4, 9, 0, 0)), "Start hour is inclusive");
            Assert.IsTrue(day.IsInTimeWindow(new DateTime(2026, 11, 4, 17, 59, 0)));
            Assert.IsFalse(day.IsInTimeWindow(new DateTime(2026, 11, 4, 18, 0, 0)), "End hour is exclusive");

            var night = new RuleTriggers { UseTimeWindow = true, TimeStartHour = 22, TimeEndHour = 7 };
            Assert.IsTrue(night.IsInTimeWindow(new DateTime(2026, 11, 4, 23, 30, 0)));
            Assert.IsTrue(night.IsInTimeWindow(new DateTime(2026, 11, 5, 6, 59, 0)), "Wraps past midnight");
            Assert.IsFalse(night.IsInTimeWindow(new DateTime(2026, 11, 5, 12, 0, 0)));

            var allDay = new RuleTriggers { UseTimeWindow = true, TimeStartHour = 8, TimeEndHour = 8 };
            Assert.IsTrue(allDay.IsInTimeWindow(new DateTime(2026, 11, 4, 3, 0, 0)), "Start == end means all day");
        }

        private static void Test_TimeRule_TriggerType()
        {
            var rule = new AutoSwitchRule { TriggerType = AutoSwitchTriggerType.TimeOfDay };
            Assert.IsTrue(rule.Triggers.UseTimeWindow);
            Assert.AreEqual(AutoSwitchTriggerType.TimeOfDay, rule.TriggerType);
            rule.TriggerType = AutoSwitchTriggerType.MicActive;
            Assert.IsFalse(rule.Triggers.UseTimeWindow, "Switching type clears the time flag");
            Assert.AreEqual(AutoSwitchTriggerType.MicActive, rule.TriggerType);

            string json = System.Text.Json.JsonSerializer.Serialize(new AutoSwitchRule
            {
                Triggers = new RuleTriggers { UseTimeWindow = true, TimeStartHour = 22, TimeEndHour = 6 }
            });
            var back = System.Text.Json.JsonSerializer.Deserialize<AutoSwitchRule>(json)!;
            Assert.AreEqual(AutoSwitchTriggerType.TimeOfDay, back.TriggerType, "Persists across save/load");
            Assert.AreEqual(22, back.Triggers.TimeStartHour);
        }

        private static void Test_TimeRule_Engine()
        {
            var pDefault = new AudioProfile { Id = "p_default", Name = "Default" };
            var pWork = new AudioProfile { Id = "p_work", Name = "Work" };
            var profiles = new ProfileManager(initialProfiles: [pDefault, pWork]);
            profiles.ActivateProfile("p_default");

            var rule = new AutoSwitchRule
            {
                Id = "r_work", Priority = 1,
                Triggers = new RuleTriggers { UseTimeWindow = true, TimeStartHour = 9, TimeEndHour = 18 },
                Actions = new RuleActions { ApplyProfileId = "p_work" },
            };
            var now = new DateTime(2026, 11, 4, 10, 0, 0);
            using var engine = new AutoSwitchRuleEngine(profiles, initialRules: [rule]) { Clock = () => now };
            engine.Start();
            Assert.AreEqual("r_work", engine.ActiveRule?.Id, "Inside working hours the rule is active");
            Assert.AreEqual("p_work", profiles.ActiveProfile?.Id);

            now = new DateTime(2026, 11, 4, 19, 0, 0);
            engine.EvaluateRules();
            Assert.IsNull(engine.ActiveRule, "After hours the rule stops");
            Assert.AreEqual("p_default", profiles.ActiveProfile?.Id, "Previous profile is restored");
        }

        private static (MockAudioSessionService sessions, FocusModeController focus) CreateFocus(LicenseStatus license)
        {
            var sessions = new MockAudioSessionService();
            sessions.AddSession("game", 500, "Valorant", 0.8f);
            sessions.AddSession("spotify", 600, "Spotify", 0.5f);
            sessions.AddSession("discord", 700, "Discord", 0.7f, isMuted: true); // user muted it themselves
            var foreground = new MockForegroundWindowResolver { ForegroundProcessId = 500, ForegroundProcessName = "valorant.exe" };
            return (sessions, new FocusModeController(sessions, foreground, new MockLicenseService(license)));
        }

        private static bool Muted(MockAudioSessionService s, string key) => s.GetActiveSessions().Single(x => x.GroupKey == key).IsMuted;

        private static void Test_FocusMode_Toggle()
        {
            var (sessions, focus) = CreateFocus(LicenseStatus.ProLifetime);
            var (result, kept, mutedCount) = focus.Toggle();
            Assert.AreEqual(FocusModeController.Result.Enabled, result);
            Assert.AreEqual("Valorant", kept);
            Assert.AreEqual(1, mutedCount, "Only Spotify needed muting");
            Assert.IsFalse(Muted(sessions, "game"), "Foreground app stays audible");
            Assert.IsTrue(Muted(sessions, "spotify"));

            var (off, _, restored) = focus.Toggle();
            Assert.AreEqual(FocusModeController.Result.Disabled, off);
            Assert.AreEqual(1, restored);
            Assert.IsFalse(Muted(sessions, "spotify"), "Restored");
            Assert.IsTrue(Muted(sessions, "discord"), "An app the user had muted stays muted");
        }

        private static void Test_FocusMode_Free()
        {
            var (sessions, focus) = CreateFocus(LicenseStatus.Free);
            Assert.AreEqual(FocusModeController.Result.NotAllowed, focus.Toggle().Result);
            Assert.IsFalse(Muted(sessions, "spotify"), "Nothing changes for free users");
            Assert.IsFalse(focus.IsActive);
        }

        private static AudioDeviceInfo Render(string id, string name, bool isDefault = false) =>
            new(id, name, name, EDataFlow.eRender, DeviceState.Active, isDefault, isDefault, 0.5f, false, false, null, null);

        private static (MockAudioDeviceService dev, SettingsManager mgr, DeviceConnectAutoSwitcher sw, string dir) CreateSwitcher(LicenseStatus license = LicenseStatus.ProLifetime)
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "qas_p4_" + Guid.NewGuid().ToString("N"));
            var mgr = new SettingsManager(dir);
            var dev = new MockAudioDeviceService();
            dev.AddDevice(Render("{spk}", "Speakers", isDefault: true));
            var sw = new DeviceConnectAutoSwitcher(dev, mgr, new MockLicenseService(license));
            sw.Start();
            return (dev, mgr, sw, dir);
        }

        private static string? DefaultId(MockAudioDeviceService dev) => dev.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id;

        private static void WaitForDefault(MockAudioDeviceService dev, string expectedId, int timeoutMs = 1500)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (DefaultId(dev) != expectedId && sw.ElapsedMilliseconds < timeoutMs)
            {
                System.Threading.Thread.Sleep(25);
            }
        }

        private static void Test_AutoConnect_SwitchAndReturn()
        {
            var (dev, _, sw, _) = CreateSwitcher();
            dev.AddDevice(Render("{tv}", "LG TV"));
            WaitForDefault(dev, "{tv}");
            Assert.AreEqual("{tv}", DefaultId(dev), "New device becomes the default");
            dev.AddDevice(Render("{hp}", "WH-1000XM5"));
            WaitForDefault(dev, "{hp}");
            Assert.AreEqual("{hp}", DefaultId(dev), "Headphones connected -> switch");
            dev.RemoveDevice("{hp}");
            WaitForDefault(dev, "{tv}");
            // The mock (like Windows) falls back to the first device = speakers; we must return to the TV instead.
            Assert.AreEqual("{tv}", DefaultId(dev), "Headphones gone -> back to the TV that was in use, not Windows' pick");
            sw.Dispose();
        }

        private static void Test_AutoConnect_Ignores()
        {
            var (dev, mgr, sw, _) = CreateSwitcher();
            dev.AddDevice(Render("{pad}", "Wireless Controller"));
            Assert.AreEqual("{spk}", DefaultId(dev), "Game controllers never take over");

            mgr.CurrentSettings.Devices.HiddenDeviceIds.Add("{hidden}");
            dev.AddDevice(Render("{hidden}", "Hidden Thing"));
            Assert.AreEqual("{spk}", DefaultId(dev), "Hidden devices are ignored");

            mgr.CurrentSettings.Devices.AutoSwitchOnConnect = false;
            dev.AddDevice(Render("{hp}", "Headphones"));
            Assert.AreEqual("{spk}", DefaultId(dev), "Setting off -> no switch");
            sw.Dispose();

            var (dev2, _, sw2, _) = CreateSwitcher(LicenseStatus.Free);
            dev2.AddDevice(Render("{hp}", "Headphones"));
            Assert.AreEqual("{spk}", DefaultId(dev2), "Pro feature: free users are not switched");
            sw2.Dispose();
        }

        private static void Test_AutoConnect_UserTakesOver()
        {
            var (dev, _, sw, _) = CreateSwitcher();
            dev.AddDevice(Render("{tv}", "LG TV"));
            WaitForDefault(dev, "{tv}");
            dev.SetDefaultDevice("{spk}", ERole.eMultimedia);
            dev.AddDevice(Render("{hp}", "Headphones"));
            WaitForDefault(dev, "{hp}");
            Assert.AreEqual("{hp}", DefaultId(dev));
            dev.SetDefaultDevice("{tv}", ERole.eMultimedia); // user picks the TV while headphones are still connected
            dev.RemoveDevice("{hp}");
            System.Threading.Thread.Sleep(100);
            Assert.AreEqual("{tv}", DefaultId(dev), "After a manual choice we must not revert to speakers");
            sw.Dispose();
        }

        private static void Test_Backup_RoundTrip()
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "qas_p4_backup_" + Guid.NewGuid().ToString("N"));
            string file = System.IO.Path.Combine(dir, "backup.qas.json");
            var mgr = new SettingsManager(dir);
            var s = mgr.CurrentSettings;
            s.General.Theme = "Light";
            s.Profiles = [new AudioProfile { Id = "p1", Name = "Gaming" }];
            s.License.IsTrialStarted = true;
            s.License.TrialStartDateUtc = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
            mgr.SaveSettings(s);
            System.IO.Directory.CreateDirectory(dir);
            mgr.ExportTo(file);

            string exported = System.IO.File.ReadAllText(file);
            Assert.IsFalse(exported.Contains("2026-10-01"), "Trial dates must not be exported");

            // Another PC: different settings, no trial yet
            string dir2 = dir + "_other";
            var other = new SettingsManager(dir2);
            other.CurrentSettings.General.Theme = "Dark";
            var shared = other.CurrentSettings;
            other.ImportFrom(file);
            Assert.IsTrue(ReferenceEquals(shared, other.CurrentSettings), "Import happens in place");
            Assert.AreEqual("Light", other.CurrentSettings.General.Theme);
            Assert.AreEqual("Gaming", other.CurrentSettings.Profiles.Single().Name);
            Assert.IsFalse(other.CurrentSettings.License.IsTrialStarted, "Import must not touch license/trial state");
        }

        private static void Test_Backup_Invalid()
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "qas_p4_bad_" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(dir);
            string file = System.IO.Path.Combine(dir, "bad.json");
            System.IO.File.WriteAllText(file, "{ this is not json");
            var mgr = new SettingsManager(dir);
            mgr.CurrentSettings.General.Theme = "Light";
            bool threw = false;
            try { mgr.ImportFrom(file); }
            catch (System.IO.InvalidDataException) { threw = true; }
            Assert.IsTrue(threw, "Invalid files are rejected with InvalidDataException");
            Assert.AreEqual("Light", mgr.CurrentSettings.General.Theme, "Nothing changed");
        }

        private static void Test_SwapHistory_Previous()
        {
            var h = new DeviceSwapHistory();
            h.Record("{spk}");
            h.Record("{hp}");
            Assert.AreEqual("{spk}", h.GetPrevious("{hp}", ["{spk}", "{hp}", "{tv}"]));
        }

        private static void Test_SwapHistory_SkipsUnplugged()
        {
            var h = new DeviceSwapHistory();
            Assert.IsNull(h.GetPrevious("{hp}", ["{hp}"]), "No history yet");
            h.Record("{tv}");
            h.Record("{spk}");
            h.Record("{hp}");
            // speakers were unplugged: fall back to the next most recent one that still exists
            Assert.AreEqual("{tv}", h.GetPrevious("{hp}", ["{hp}", "{tv}"]));
            Assert.IsNull(h.GetPrevious("{hp}", ["{hp}"]), "Only the current device is available");
            h.Record(null);
            h.Record("  ");
            Assert.AreEqual(3, h.Snapshot().Count, "Blank ids are ignored");
        }

        private static void Test_SwapHistory_FlipsBackAndForth()
        {
            var h = new DeviceSwapHistory();
            var available = new[] { "{spk}", "{hp}" };
            h.Record("{spk}");
            h.Record("{HP}"); // case-insensitive ids
            string? a = h.GetPrevious("{hp}", available);
            Assert.AreEqual("{spk}", a);
            h.Record(a);
            Assert.AreEqual("{HP}", h.GetPrevious("{spk}", available), "Second press goes back");
        }

        private static (MockAudioDeviceService dev, FlyoutViewModel vm) CreateFlyout(bool micMuted = false)
        {
            var dev = new MockAudioDeviceService();
            dev.AddDevice(new AudioDeviceInfo("{spk}", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active,
                true, true, 0.5f, false, false, null, null));
            dev.AddDevice(new AudioDeviceInfo("{mic}", "Mic", "Mic", EDataFlow.eCapture, DeviceState.Active,
                true, true, 0.8f, micMuted, false, null, null));
            var sessions = new MockAudioSessionService();
            sessions.AddSession("app", 100, "App", 0.5f);
            sessions.SetSessionPeakValue("app", 0.2f);
            var vm = new FlyoutViewModel(dev, sessions, new AudioRoutingService(sessionService: sessions, deviceService: dev), dispatcher: a => a());
            vm.Refresh();
            return (dev, vm);
        }

        private static void Test_Flyout_EndpointPeaks()
        {
            var (dev, vm) = CreateFlyout();
            dev.SetDevicePeak("{spk}", 0.9f);
            dev.SetDevicePeak("{mic}", 0.6f);
            vm.UpdatePeakMeters();
            Assert.IsTrue(vm.OutputDevices[0].PeakValue > 0.5f, $"Endpoint meter should win over the 0.2 app peak (got {vm.OutputDevices[0].PeakValue})");
            Assert.IsTrue(vm.InputDevices[0].PeakValue > 0f, "Default microphone gets a live level");
        }

        private static void Test_Flyout_MutedMicNoLevel()
        {
            var (dev, vm) = CreateFlyout(micMuted: true);
            dev.SetDevicePeak("{mic}", 0.6f);
            vm.UpdatePeakMeters();
            Assert.AreEqual(0f, vm.InputDevices[0].PeakValue, "A muted mic must not look live");
        }

        private static void Test_DeviceViewModel_CustomIcon()
        {
            var vm = new DeviceViewModel { DisplayName = "Realtek Audio", DataFlow = EDataFlow.eRender };
            Assert.AreEqual(Wpf.Ui.Controls.SymbolRegular.Speaker224, vm.Symbol, "Automatic icon by default");
            vm.CustomIcon = "Speaker"; // service default = automatic
            Assert.AreEqual(Wpf.Ui.Controls.SymbolRegular.Speaker224, vm.Symbol);
            vm.CustomIcon = "Headset";
            Assert.AreEqual(Wpf.Ui.Controls.SymbolRegular.Headset24, vm.Symbol, "User-chosen icon wins");
            vm.CustomIcon = "TV";
            Assert.AreEqual(Wpf.Ui.Controls.SymbolRegular.DesktopSpeaker24, vm.Symbol);
        }

        private static void Test_Hotkeys_SwapStatus()
        {
            var settings = new HotkeysSettings();
            Assert.AreEqual("Ctrl + Alt + D", settings.SwapPreviousPlayback.ToString());
            using var svc = new GlobalHotkeyService(settings);
            Assert.IsTrue(svc.HotkeyDetails.ContainsKey(GlobalHotkeyService.HOTKEY_NAME_SWAP_PLAYBACK));
            Assert.IsTrue(GlobalHotkeyService.TryParseBinding(settings.SwapPreviousPlayback, out _, out uint vk));
            Assert.AreEqual((uint)'D', vk);
        }
    }
}
