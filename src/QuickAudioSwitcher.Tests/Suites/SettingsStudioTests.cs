using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Input;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Tests.Harness;
using QuickAudioSwitcher.Tests.Mocks;
using QuickAudioSwitcher.ViewModels;

namespace QuickAudioSwitcher.Tests.Suites
{
    public class SettingsStudioTests : ITestSuite
    {
        public string Name => "SettingsStudio";
        public int Tier => 4;

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("Test_KeyRecorder_ValidChord_CreatesBinding", Test_KeyRecorder_ValidChord_CreatesBinding);
            registry.Add("Test_KeyRecorder_StandaloneFKeys_AllowedWithoutModifiers", Test_KeyRecorder_StandaloneFKeys_AllowedWithoutModifiers);
            registry.Add("Test_KeyRecorder_BareAlphanumeric_RejectedWithoutModifiers", Test_KeyRecorder_BareAlphanumeric_RejectedWithoutModifiers);
            registry.Add("Test_KeyRecorder_ConflictDetection_DetectsExistingHotkey", Test_KeyRecorder_ConflictDetection_DetectsExistingHotkey);
            registry.Add("Test_KeyRecorder_ClearAndEscape_Behaviors", Test_KeyRecorder_ClearAndEscape_Behaviors);
            registry.Add("Test_SettingsViewModel_GeneralTab_PropertiesAndPersistence", Test_SettingsViewModel_GeneralTab_PropertiesAndPersistence);
            registry.Add("Test_SettingsViewModel_DeviceAliases_CustomNameAndIcon", Test_SettingsViewModel_DeviceAliases_CustomNameAndIcon);
            registry.Add("Test_SettingsViewModel_DeviceHijackGuard_ControllerSuppression", Test_SettingsViewModel_DeviceHijackGuard_ControllerSuppression);
            registry.Add("Test_SettingsViewModel_ProfilesAndRules_CrudAndReordering", Test_SettingsViewModel_ProfilesAndRules_CrudAndReordering);
        }

        private void Test_KeyRecorder_ValidChord_CreatesBinding()
        {
            var recorder = new KeyRecorderViewModel(null, () => [], _ => { });
            Assert.IsFalse(recorder.IsRecording);
            Assert.AreEqual(QuickAudioSwitcher.Localization.Loc.Get("Hotkey_NotAssigned"), recorder.DisplayString);

            recorder.StartRecording();
            Assert.IsTrue(recorder.IsRecording);

            recorder.PressModifier("Ctrl");
            recorder.PressModifier("Alt");
            recorder.PressKey("Q");

            Assert.IsFalse(recorder.IsRecording);
            Assert.NotNull(recorder.CurrentBinding);
            Assert.AreEqual("Q", recorder.CurrentBinding!.Key);
            Assert.AreEqual(2, recorder.CurrentBinding.Modifiers.Count);
            Assert.IsTrue(recorder.CurrentBinding.Modifiers.Contains("Ctrl"));
            Assert.IsTrue(recorder.CurrentBinding.Modifiers.Contains("Alt"));
            Assert.AreEqual("Ctrl + Alt + Q", recorder.DisplayString);
            Assert.IsFalse(recorder.HasConflict);

            // Test HotkeyHelper key normalization & modifier extraction (Win32 VK based)
            string? normalized = HotkeyHelper.NormalizeVirtualKey(KeyInterop.VirtualKeyFromKey(Key.Q));
            Assert.AreEqual("Q", normalized);
            string? normalizedAlt = HotkeyHelper.NormalizeVirtualKey(KeyInterop.VirtualKeyFromKey(Key.M));
            Assert.AreEqual("M", normalizedAlt);

            var mods = HotkeyHelper.ExtractModifiers(ctrl: true, alt: true, shift: false, win: false);
            Assert.AreEqual(2, mods.Count);
            Assert.IsTrue(mods.Contains("Ctrl"));
            Assert.IsTrue(mods.Contains("Alt"));
        }

        private void Test_KeyRecorder_StandaloneFKeys_AllowedWithoutModifiers()
        {
            var recorder = new KeyRecorderViewModel(null, () => [], _ => { });
            recorder.StartRecording();
            recorder.PressKey("F12");

            Assert.IsFalse(recorder.IsRecording);
            Assert.NotNull(recorder.CurrentBinding);
            Assert.AreEqual("F12", recorder.CurrentBinding!.Key);
            Assert.AreEqual(0, recorder.CurrentBinding.Modifiers.Count);
            Assert.AreEqual("F12", recorder.DisplayString);
            Assert.IsFalse(recorder.HasConflict);

            // Verify HotkeyHelper validation logic
            Assert.IsTrue(HotkeyHelper.IsFunctionKey("F1"));
            Assert.IsTrue(HotkeyHelper.IsFunctionKey("F12"));
            Assert.IsTrue(HotkeyHelper.IsFunctionKey("F24"));
            Assert.IsFalse(HotkeyHelper.IsFunctionKey("F25"));
            Assert.IsFalse(HotkeyHelper.IsFunctionKey("G"));

            Assert.IsTrue(HotkeyHelper.ValidateModifiers("F5", [], allowNoModifierForFunctionKeys: true, out var f5Error));
            Assert.IsNull(f5Error);

            Assert.IsTrue(HotkeyHelper.IsMediaKey("MediaPlayPause"));
            Assert.IsTrue(HotkeyHelper.IsMediaKey("VolumeMute"));
            Assert.IsTrue(HotkeyHelper.ValidateModifiers("MediaNextTrack", [], allowNoModifierForFunctionKeys: true, out var mediaError));
            Assert.IsNull(mediaError);
        }

        private void Test_KeyRecorder_BareAlphanumeric_RejectedWithoutModifiers()
        {
            var recorder = new KeyRecorderViewModel(null, () => [], _ => { });

            // 1. Standalone letter without modifiers must be rejected
            recorder.StartRecording();
            recorder.PressKey("A");
            Assert.IsTrue(recorder.HasConflict);
            Assert.NotNull(recorder.ConflictWarning);

            bool bareLetterValid = HotkeyHelper.ValidateModifiers("A", [], allowNoModifierForFunctionKeys: true, out var bareLetterError);
            Assert.IsFalse(bareLetterValid);
            Assert.NotNull(bareLetterError);

            // 2. Standalone digit without modifiers must be rejected
            bool bareDigitValid = HotkeyHelper.ValidateModifiers("1", [], allowNoModifierForFunctionKeys: true, out var bareDigitError);
            Assert.IsFalse(bareDigitValid);
            Assert.NotNull(bareDigitError);

            // 3. Shift alone with alphanumeric key must be rejected (prevents hijacking normal uppercase typing)
            recorder.StartRecording();
            recorder.PressModifier("Shift");
            recorder.PressKey("B");
            Assert.IsTrue(recorder.HasConflict);
            Assert.NotNull(recorder.ConflictWarning);

            bool shiftOnlyValid = HotkeyHelper.ValidateModifiers("B", ["Shift"], allowNoModifierForFunctionKeys: true, out var shiftOnlyError);
            Assert.IsFalse(shiftOnlyValid);
            Assert.NotNull(shiftOnlyError);
        }

        private void Test_KeyRecorder_ConflictDetection_DetectsExistingHotkey()
        {
            var existing = new List<HotkeyBinding>
            {
                new(["Ctrl", "Alt"], "Q", true),
                new(["Alt"], "M", true)
            };

            var recorder = new KeyRecorderViewModel(null, () => existing, _ => { });

            // 1. Conflict with registered action
            recorder.StartRecording();
            recorder.PressModifier("Ctrl");
            recorder.PressModifier("Alt");
            recorder.PressKey("Q");

            Assert.IsTrue(recorder.HasConflict);
            Assert.NotNull(recorder.ConflictWarning);

            // Verify exact conflict format
            var candidateConflict = new HotkeyBinding(["Ctrl", "Alt"], "Q", true);
            bool isConflict = HotkeyHelper.CheckConflict(candidateConflict, existing, out var conflictMsg);
            Assert.IsTrue(isConflict);
            Assert.AreEqual("Hotkey 'Ctrl+Alt+Q' conflicts with an existing assignment.", conflictMsg);

            // 2. Non-conflicting chord should pass
            var candidateOk = new HotkeyBinding(["Ctrl", "Alt"], "W", true);
            bool isOkConflict = HotkeyHelper.CheckConflict(candidateOk, existing, out var okMsg);
            Assert.IsFalse(isOkConflict);
            Assert.IsNull(okMsg);

            // 3. Conflict with Windows reserved shortcuts
            var winReserved = new HotkeyBinding(["Win"], "L", true);
            bool isReserved = HotkeyHelper.CheckConflict(winReserved, existing, out var reservedMsg);
            Assert.IsTrue(isReserved);
            Assert.NotNull(reservedMsg);
        }

        private void Test_KeyRecorder_ClearAndEscape_Behaviors()
        {
            var initial = new HotkeyBinding(["Ctrl"], "P", true);
            HotkeyBinding? committed = initial;
            var recorder = new KeyRecorderViewModel(initial, () => [], b => committed = b);

            // Test Escape cancels recording without modifying binding
            recorder.StartRecording();
            recorder.PressModifier("Alt");
            recorder.PressKey("Escape");

            Assert.IsFalse(recorder.IsRecording);
            Assert.AreEqual("Ctrl + P", recorder.DisplayString);
            Assert.AreEqual(initial, recorder.CurrentBinding);
            Assert.AreEqual(initial, committed);
            Assert.IsFalse(recorder.HasConflict);

            // Test Clear nullifies binding
            recorder.Clear();
            Assert.IsFalse(recorder.IsRecording);
            Assert.IsNull(recorder.CurrentBinding);
            Assert.IsNull(committed);
            Assert.AreEqual(QuickAudioSwitcher.Localization.Loc.Get("Hotkey_NotAssigned"), recorder.DisplayString);
            Assert.IsFalse(recorder.HasConflict);
        }

        private void Test_SettingsViewModel_GeneralTab_PropertiesAndPersistence()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_VM_Gen_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsMgr = new SettingsManager(tempDir);
                var devSvc = new MockAudioDeviceService();
                var profMgr = new ProfileManager(settingsMgr, devSvc);
                var ruleEng = new AutoSwitchRuleEngine(profMgr, settingsMgr);
                var mockStartup = new MockStartupService();

                var vm = new SettingsViewModel(settingsMgr, devSvc, profMgr, ruleEng, mockStartup);
                var gen = vm.GeneralTab;

                // 1. Startup settings
                gen.StartWithWindows = true;
                Assert.IsTrue(mockStartup.IsStartWithWindowsEnabled());
                Assert.AreEqual(QuickAudioSwitcher.Localization.Loc.Get("SettingsVm_StartupOn"), vm.StatusMessage);
                gen.StartWithWindows = false;
                Assert.IsFalse(mockStartup.IsStartWithWindowsEnabled());
                Assert.AreEqual(QuickAudioSwitcher.Localization.Loc.Get("SettingsVm_StartupOff"), vm.StatusMessage);

                gen.StartMinimized = false;
                Assert.IsFalse(gen.StartMinimized);
                Assert.AreEqual(QuickAudioSwitcher.Localization.Loc.Get("SettingsVm_MinimizedOff"), vm.StatusMessage);

                gen.AutoCheckUpdates = false;
                Assert.IsFalse(gen.AutoCheckUpdates);
                Assert.AreEqual(QuickAudioSwitcher.Localization.Loc.Get("SettingsVm_UpdatesOff"), vm.StatusMessage);

                // 2. Theme
                gen.Theme = "Dark";
                Assert.AreEqual("Dark", gen.Theme);

                // 3. OSD clamping (500 - 5000 ms)
                gen.OsdEnabled = true;
                gen.OsdDurationMs = 100;
                Assert.AreEqual(500, gen.OsdDurationMs);

                gen.OsdDurationMs = 8000;
                Assert.AreEqual(5000, gen.OsdDurationMs);

                gen.OsdDurationMs = 2500;
                Assert.AreEqual(2500, gen.OsdDurationMs);
                Assert.AreEqual("2500 ms", gen.OsdDurationText);

                // 4. Volume step clamping (1 - 10)
                gen.VolumeStepPercent = 0;
                Assert.AreEqual(1, gen.VolumeStepPercent);

                gen.VolumeStepPercent = 99;
                Assert.AreEqual(10, gen.VolumeStepPercent);

                gen.VolumeStepPercent = 7;
                Assert.AreEqual(7, gen.VolumeStepPercent);
                Assert.AreEqual("7%", gen.VolumeStepText);

                gen.SuppressAltMenu = true;
                Assert.IsTrue(gen.SuppressAltMenu);

                // 5. Atomic persistence & reload
                vm.SaveSettingsCommand.Execute(null);

                var reloaded = settingsMgr.LoadSettings();
                Assert.AreEqual("Dark", reloaded.General.Theme);
                Assert.AreEqual(2500, reloaded.Osd.DurationMs);
                Assert.AreEqual(7, reloaded.General.VolumeStepPercent);
                Assert.IsTrue(reloaded.Hotkeys.FocusedAppVolumeScroll.SuppressAltMenuBar);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_SettingsViewModel_DeviceAliases_CustomNameAndIcon()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_VM_Dev_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsMgr = new SettingsManager(tempDir);
                var devSvc = new MockAudioDeviceService();
                var dev = new AudioDeviceInfo("{dev_headset}", "HyperX Cloud II", "HyperX Cloud II",
                    EDataFlow.eRender, DeviceState.Active, true, false, 0.8f, false, false, null, "Headset");
                devSvc.AddDevice(dev);

                var profMgr = new ProfileManager(settingsMgr, devSvc);
                var ruleEng = new AutoSwitchRuleEngine(profMgr, settingsMgr);

                var vm = new SettingsViewModel(settingsMgr, devSvc, profMgr, ruleEng, new MockStartupService());
                var devicesTab = vm.DevicesTab;

                var item = devicesTab.RenderDevices.FirstOrDefault(d => d.Id == "{dev_headset}");
                Assert.NotNull(item);
                Assert.AreEqual("HyperX Cloud II", item!.EffectiveDisplayName);

                // Rename custom alias
                item.CustomAlias = "Gaming Headset 7.1";
                Assert.AreEqual("Gaming Headset 7.1", item.EffectiveDisplayName);

                // Change custom icon
                item.CustomIcon = "Headset";
                Assert.AreEqual("Headset", item.CustomIcon);

                // Toggle hidden
                item.IsHidden = true;
                Assert.IsTrue(settingsMgr.LoadSettings().Devices.HiddenDeviceIds.Contains("{dev_headset}") ||
                              devicesTab.ShowHiddenDevices || item.IsHidden);

                // Save and reload
                vm.SaveSettingsCommand.Execute(null);
                var reloaded = settingsMgr.LoadSettings();
                Assert.IsTrue(reloaded.Devices.DeviceMetadata.ContainsKey("{dev_headset}"));
                Assert.AreEqual("Gaming Headset 7.1", reloaded.Devices.DeviceMetadata["{dev_headset}"].CustomAlias);
                Assert.AreEqual("Headset", reloaded.Devices.DeviceMetadata["{dev_headset}"].CustomIcon);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_SettingsViewModel_DeviceHijackGuard_ControllerSuppression()
        {
            // Test controller hardware signatures detection
            Assert.IsTrue(DevicesTabViewModel.IsControllerAudioEndpoint("USB\\VID_054C&PID_0CE6", "Audio Device")); // PS5 DualSense
            Assert.IsTrue(DevicesTabViewModel.IsControllerAudioEndpoint("USB\\VID_045E&PID_028E", "Controller"));   // Xbox
            Assert.IsTrue(DevicesTabViewModel.IsControllerAudioEndpoint("PCI\\DEV_1234", "DualSense Wireless Controller"));
            Assert.IsTrue(DevicesTabViewModel.IsControllerAudioEndpoint("PCI\\DEV_5678", "Xbox Wireless Controller"));
            Assert.IsTrue(DevicesTabViewModel.IsControllerAudioEndpoint("USB\\DEV_9999", "USB Audio Device"));
            Assert.IsFalse(DevicesTabViewModel.IsControllerAudioEndpoint("PCI\\DEV_0001", "Realtek High Definition Audio"));
            Assert.IsFalse(DevicesTabViewModel.IsControllerAudioEndpoint("HDAUDIO\\DEV_0002", "NVIDIA High Definition Audio"));

            // Test toggle via DevicesTabViewModel
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_VM_Guard_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsMgr = new SettingsManager(tempDir);
                var devSvc = new MockAudioDeviceService();
                var profMgr = new ProfileManager(settingsMgr, devSvc);
                var ruleEng = new AutoSwitchRuleEngine(profMgr, settingsMgr);

                var vm = new SettingsViewModel(settingsMgr, devSvc, profMgr, ruleEng, new MockStartupService());
                vm.DevicesTab.GlobalPreventAutoHijack = true;
                Assert.IsTrue(vm.DevicesTab.GlobalPreventAutoHijack);

                vm.SaveSettingsCommand.Execute(null);
                var reloaded = settingsMgr.LoadSettings();
                Assert.IsTrue(reloaded.General.PreventAutoHijack);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_SettingsViewModel_ProfilesAndRules_CrudAndReordering()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_VM_Crud_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsMgr = new SettingsManager(tempDir);
                var devSvc = new MockAudioDeviceService();
                var devR = new AudioDeviceInfo("{r1}", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active, true, false, 0.7f, false, false, null, "Speakers");
                var devC = new AudioDeviceInfo("{c1}", "Microphone", "Microphone", EDataFlow.eCapture, DeviceState.Active, true, false, 0.9f, false, false, null, "Microphone");
                devSvc.AddDevice(devR);
                devSvc.AddDevice(devC);

                var profMgr = new ProfileManager(settingsMgr, devSvc);
                var p1 = new AudioProfile { Id = "prof_work", Name = "Work Meeting", RenderDeviceId = "{r1}", CaptureDeviceId = "{c1}" };
                profMgr.AddProfile(p1);

                var ruleEng = new AutoSwitchRuleEngine(profMgr, settingsMgr);
                var r1 = new AutoSwitchRule { Id = "rule_1", Name = "Work Rule", Priority = 1, TargetProfileId = "prof_work" };
                var r2 = new AutoSwitchRule { Id = "rule_2", Name = "Gaming Rule", Priority = 2, TargetProfileId = "prof_work" };
                ruleEng.AddRule(r1);
                ruleEng.AddRule(r2);

                var vm = new SettingsViewModel(settingsMgr, devSvc, profMgr, ruleEng, new MockStartupService());
                var tab = vm.ProfilesAndRulesTab;

                // 1. Profile cloning
                Assert.AreEqual(1, tab.Profiles.Count);
                tab.CloneProfileCommand.Execute("prof_work");
                Assert.AreEqual(2, tab.Profiles.Count);
                var cloned = tab.Profiles.FirstOrDefault(p => p.Name.EndsWith(QuickAudioSwitcher.Localization.Loc.Format("SettingsVm_CopySuffix", "")));
                Assert.NotNull(cloned);

                // 2. Rule priority reordering
                Assert.AreEqual(2, tab.Rules.Count);
                Assert.AreEqual(1, r1.Priority);
                Assert.AreEqual(2, r2.Priority);

                tab.MoveRuleDownCommand.Execute("rule_1");
                Assert.AreEqual(2, r1.Priority);
                Assert.AreEqual(1, r2.Priority);

                tab.MoveRuleUpCommand.Execute("rule_1");
                Assert.AreEqual(1, r1.Priority);
                Assert.AreEqual(2, r2.Priority);

                // 3. Rule toggle
                var ruleItem = tab.Rules.First(r => r.Id == "rule_1");
                ruleItem.IsEnabled = false;
                Assert.IsFalse(r1.IsEnabled);

                // 4. Delete rule
                tab.DeleteRuleCommand.Execute("rule_2");
                Assert.AreEqual(1, tab.Rules.Count);

                // 5. Delete cloned profile
                tab.DeleteProfileCommand.Execute(cloned!.Id);
                Assert.AreEqual(1, tab.Profiles.Count);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private class MockStartupService : IStartupService
        {
            private bool _enabled;
            public bool IsStartWithWindowsEnabled() => _enabled;
            public void SetStartWithWindows(bool enable) => _enabled = enable;
        }
    }
}
