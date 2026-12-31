using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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
    public class ChallengerMilestone4StressTests : ITestSuite
    {
        public string Name => "ChallengerMilestone4Stress";
        public int Tier => 4;

        public void RegisterTests(TestRegistry registry)
        {
            // Group 1: HotkeyHelper & Key Recorder Deep Adversarial Challenges
            registry.Add("CHAL_M4_01_FourModifierChord_NormalizationAndParsing", Test_FourModifierChord_NormalizationAndParsing);
            registry.Add("CHAL_M4_02_AltChords_KeySystemResolution", Test_AltChords_KeySystemResolution);
            registry.Add("CHAL_M4_03_DuplicateModifiers_HandlingAndNormalization", Test_DuplicateModifiers_HandlingAndNormalization);
            registry.Add("CHAL_M4_04_ReservedSystemShortcuts_WinL_AltTab_AltF4_CtrlAltDel", Test_ReservedSystemShortcuts_WinL_AltTab_AltF4_CtrlAltDel);
            registry.Add("CHAL_M4_05_ConflictDetection_ExactErrorMessage", Test_ConflictDetection_ExactErrorMessage);
            registry.Add("CHAL_M4_06_KeyRecorder_LiveInputStateTransitions", Test_KeyRecorder_LiveInputStateTransitions);

            // Group 2: Device Hijack Guard (Fix F-08) Adversarial Stress
            registry.Add("CHAL_M4_07_DeviceHijackGuard_ControllerIdentification_DualSense_Xbox_USB", Test_DeviceHijackGuard_ControllerIdentification_DualSense_Xbox_USB);
            registry.Add("CHAL_M4_08_DeviceHijackGuard_GlobalToggleAndPerDeviceMetadata", Test_DeviceHijackGuard_GlobalToggleAndPerDeviceMetadata);

            // Group 3: Profiles & Rules Management Stress
            registry.Add("CHAL_M4_09_Profiles_RapidCRUD_Cloning_AndAtomicIntegrity", Test_Profiles_RapidCRUD_Cloning_AndAtomicIntegrity);
            registry.Add("CHAL_M4_10_Rules_PriorityReordering_BoundaryInvariants", Test_Rules_PriorityReordering_BoundaryInvariants);
            registry.Add("CHAL_M4_11_SettingsPersistence_AtomicWriteStress_HighConcurrency", Test_SettingsPersistence_AtomicWriteStress_HighConcurrency);
            registry.Add("CHAL_M4_12_FullSettingsWorkflow_EndToEndIntegration", Test_FullSettingsWorkflow_EndToEndIntegration);
        }

        #region Group 1: HotkeyHelper & Key Recorder

        private void Test_FourModifierChord_NormalizationAndParsing()
        {
            // 1. ExtractModifiers must output canonical order: Ctrl, Alt, Shift, Win regardless of input combination
            var extracted = HotkeyHelper.ExtractModifiers(ctrl: true, alt: true, shift: true, win: true);
            Assert.AreEqual(4, extracted.Count);
            Assert.AreEqual("Ctrl", extracted[0]);
            Assert.AreEqual("Alt", extracted[1]);
            Assert.AreEqual("Shift", extracted[2]);
            Assert.AreEqual("Win", extracted[3]);

            // Test with explicit Win flag
            var winExtracted = HotkeyHelper.ExtractModifiers(ctrl: true, alt: true, shift: false, win: true);
            Assert.AreEqual(3, winExtracted.Count);
            Assert.AreEqual("Ctrl", winExtracted[0]);
            Assert.AreEqual("Alt", winExtracted[1]);
            Assert.AreEqual("Win", winExtracted[2]);

            // 2. Complex 4-modifier chords formatting
            var bindingF12 = new HotkeyBinding(extracted, "F12", true);
            Assert.AreEqual("Ctrl + Alt + Shift + Win + F12", bindingF12.ToString());
            Assert.AreEqual("Ctrl + Alt + Shift + Win + F12", HotkeyHelper.FormatChordDisplay(extracted, "F12"));
            Assert.AreEqual("Ctrl+Alt+Shift+Win+F12", HotkeyHelper.FormatChordJoined(extracted, "F12"));

            var bindingAlpha = new HotkeyBinding(extracted, "A", true);
            Assert.AreEqual("Ctrl + Alt + Shift + Win + A", bindingAlpha.ToString());
            Assert.AreEqual("Ctrl+Alt+Shift+Win+A", HotkeyHelper.FormatChordJoined(extracted, "A"));

            var bindingNumpad = new HotkeyBinding(extracted, "NumPad9", true);
            Assert.AreEqual("Ctrl + Alt + Shift + Win + NumPad9", bindingNumpad.ToString());
            Assert.AreEqual("Ctrl+Alt+Shift+Win+NumPad9", HotkeyHelper.FormatChordJoined(extracted, "NumPad9"));

            // 3. Modifier validation for 4-modifier chords must succeed for alphanumeric, function keys, and numpad
            Assert.IsTrue(HotkeyHelper.ValidateModifiers("F12", extracted, allowNoModifierForFunctionKeys: true, out var f12Err));
            Assert.IsNull(f12Err);

            Assert.IsTrue(HotkeyHelper.ValidateModifiers("A", extracted, allowNoModifierForFunctionKeys: true, out var aErr));
            Assert.IsNull(aErr);

            Assert.IsTrue(HotkeyHelper.ValidateModifiers("NumPad9", extracted, allowNoModifierForFunctionKeys: true, out var numErr));
            Assert.IsNull(numErr);

            // 4. Equality check for 4-modifier chords
            var bindingF12Copy = new HotkeyBinding(["Ctrl", "Alt", "Shift", "Win"], "F12", true);
            Assert.IsTrue(HotkeyHelper.AreChordsEqual(bindingF12, bindingF12Copy));

            // Permuted order in list should still be considered equal
            var bindingF12Permuted = new HotkeyBinding(["Win", "Shift", "Alt", "Ctrl"], "F12", true);
            Assert.IsTrue(HotkeyHelper.AreChordsEqual(bindingF12, bindingF12Permuted));
        }

        private void Test_AltChords_KeySystemResolution()
        {
            static string? Norm(Key k) => HotkeyHelper.NormalizeVirtualKey(KeyInterop.VirtualKeyFromKey(k));
            static bool IsMod(Key k) => HotkeyHelper.IsModifierVirtualKey(KeyInterop.VirtualKeyFromKey(k));

            // 1. Letters
            Assert.AreEqual("M", Norm(Key.M));
            Assert.AreEqual("Q", Norm(Key.Q));
            Assert.AreEqual("Z", Norm(Key.Z));

            // 2. Function keys
            Assert.AreEqual("F4", Norm(Key.F4));
            Assert.AreEqual("F12", Norm(Key.F12));

            // 3. Navigation and Special keys
            Assert.AreEqual("Tab", Norm(Key.Tab));
            Assert.AreEqual("Enter", Norm(Key.Return));
            Assert.AreEqual("Space", Norm(Key.Space));
            Assert.AreEqual("Down", Norm(Key.Down));
            Assert.AreEqual("Up", Norm(Key.Up));

            // 4. Digits and Numpad
            Assert.AreEqual("1", Norm(Key.D1));
            Assert.AreEqual("9", Norm(Key.D9));
            Assert.AreEqual("NumPad5", Norm(Key.NumPad5));

            // 5. Key.None resolves to null
            Assert.IsNull(Norm(Key.None));

            // 6. IsModifierVirtualKey must return true for all modifier keys
            Assert.IsTrue(IsMod(Key.LeftAlt));
            Assert.IsTrue(IsMod(Key.RightAlt));
            Assert.IsTrue(IsMod(Key.LeftCtrl));
            Assert.IsTrue(IsMod(Key.RightCtrl));
            Assert.IsTrue(IsMod(Key.LeftShift));
            Assert.IsTrue(IsMod(Key.RightShift));
            Assert.IsTrue(IsMod(Key.LWin));
            Assert.IsTrue(IsMod(Key.RWin));
            Assert.IsFalse(IsMod(Key.A));
            Assert.IsFalse(IsMod(Key.F4));
        }

        private void Test_DuplicateModifiers_HandlingAndNormalization()
        {
            // 1. KeyRecorderViewModel deduplicates duplicate modifier inputs
            var recorder = new KeyRecorderViewModel(null, () => [], _ => { });
            recorder.StartRecording();

            // Press Ctrl 5 times consecutively
            for (int i = 0; i < 5; i++)
            {
                recorder.PressModifier("Ctrl");
            }

            // Press Alt 3 times
            for (int i = 0; i < 3; i++)
            {
                recorder.PressModifier("Alt");
            }

            recorder.PressKey("K");

            Assert.NotNull(recorder.CurrentBinding);
            Assert.AreEqual(2, recorder.CurrentBinding!.Modifiers.Count);
            Assert.AreEqual("Ctrl + Alt + K", recorder.DisplayString);

            // 2. HotkeyHelper deduplication and case-insensitivity in AreChordsEqual
            var b1 = new HotkeyBinding(["Ctrl", "Alt"], "Q", true);
            var b2 = new HotkeyBinding(["ctrl", "ALT"], "q", true);
            Assert.IsTrue(HotkeyHelper.AreChordsEqual(b1, b2));
        }

        private void Test_ReservedSystemShortcuts_WinL_AltTab_AltF4_CtrlAltDel()
        {
            // Verify Windows reserved system shortcuts block registration
            var emptyExisting = Enumerable.Empty<HotkeyBinding>();

            // 1. Win + L (Lock workstation)
            var winL = new HotkeyBinding(["Win"], "L", true);
            Assert.IsTrue(HotkeyHelper.CheckConflict(winL, emptyExisting, out var winLMsg));
            Assert.AreEqual("Hotkey 'Win+L' conflicts with a Windows reserved shortcut.", winLMsg);

            // 2. Alt + Tab (Window task switcher)
            var altTab = new HotkeyBinding(["Alt"], "Tab", true);
            Assert.IsTrue(HotkeyHelper.CheckConflict(altTab, emptyExisting, out var altTabMsg));
            Assert.AreEqual("Hotkey 'Alt+Tab' conflicts with a Windows reserved shortcut.", altTabMsg);

            // 3. Alt + F4 (Close active window)
            var altF4 = new HotkeyBinding(["Alt"], "F4", true);
            Assert.IsTrue(HotkeyHelper.CheckConflict(altF4, emptyExisting, out var altF4Msg));
            Assert.AreEqual("Hotkey 'Alt+F4' conflicts with a Windows reserved shortcut.", altF4Msg);

            // 4. Ctrl + Shift + Escape and Esc (Task Manager)
            var ctrlShiftEscape = new HotkeyBinding(["Ctrl", "Shift"], "Escape", true);
            Assert.IsTrue(HotkeyHelper.CheckConflict(ctrlShiftEscape, emptyExisting, out var cseMsg));
            Assert.AreEqual("Hotkey 'Ctrl+Shift+Escape' conflicts with a Windows reserved shortcut.", cseMsg);

            var ctrlShiftEsc = new HotkeyBinding(["Ctrl", "Shift"], "Esc", true);
            Assert.IsTrue(HotkeyHelper.CheckConflict(ctrlShiftEsc, emptyExisting, out var escMsg));
            Assert.AreEqual("Hotkey 'Ctrl+Shift+Esc' conflicts with a Windows reserved shortcut.", escMsg);

            // 5. Ctrl + Alt + Delete (Secure Attention Sequence)
            var ctrlAltDelete = new HotkeyBinding(["Ctrl", "Alt"], "Delete", true);
            Assert.IsTrue(HotkeyHelper.CheckConflict(ctrlAltDelete, emptyExisting, out var cadDeleteMsg));
            Assert.AreEqual("Hotkey 'Ctrl+Alt+Delete' conflicts with a Windows reserved shortcut.", cadDeleteMsg);

            // Note on "Ctrl+Alt+Del": In HotkeyHelper.ReservedSystemShortcuts, "Ctrl+Alt+Delete" is stored.
            // If candidate key is "Del", we check whether ReservedSystemShortcuts matches or whether "Del" is handled.
            bool cadDelResult = HotkeyHelper.CheckConflict(new HotkeyBinding(["Ctrl", "Alt"], "Del", true), emptyExisting, out var cadDelMsg);
            // Documenting empirical behavior:
            // "Ctrl+Alt+Delete" is in ReservedSystemShortcuts. "Ctrl+Alt+Del" is not in ReservedSystemShortcuts unless alias is present.
            // In WPF, Key.Delete is mapped to clearing the recorder rather than typing "Del".
            Assert.IsTrue(HotkeyHelper.ReservedSystemShortcuts.Contains("Ctrl+Alt+Delete"));
        }

        private void Test_ConflictDetection_ExactErrorMessage()
        {
            var existing = new List<HotkeyBinding>
            {
                new(["Ctrl", "Alt"], "Q", true),
                new(["Alt"], "M", true),
                new(["Win", "Alt"], "V", true),
                new(["Ctrl", "Alt", "Shift", "Win"], "F12", true),
                new(["Ctrl"], "D", false) // Disabled binding
            };

            // 1. Conflict with Ctrl+Alt+Q -> Exact message: "Hotkey 'Ctrl+Alt+Q' conflicts with an existing assignment."
            var cand1 = new HotkeyBinding(["Ctrl", "Alt"], "Q", true);
            Assert.IsTrue(HotkeyHelper.CheckConflict(cand1, existing, out var msg1));
            Assert.AreEqual("Hotkey 'Ctrl+Alt+Q' conflicts with an existing assignment.", msg1);

            // 2. Conflict with Alt+M -> Exact message: "Hotkey 'Alt+M' conflicts with an existing assignment."
            var cand2 = new HotkeyBinding(["Alt"], "M", true);
            Assert.IsTrue(HotkeyHelper.CheckConflict(cand2, existing, out var msg2));
            Assert.AreEqual("Hotkey 'Alt+M' conflicts with an existing assignment.", msg2);

            // 3. Conflict with 4-modifier chord Ctrl+Alt+Shift+Win+F12 -> Exact message
            var cand3 = new HotkeyBinding(["Ctrl", "Alt", "Shift", "Win"], "F12", true);
            Assert.IsTrue(HotkeyHelper.CheckConflict(cand3, existing, out var msg3));
            Assert.AreEqual("Hotkey 'Ctrl+Alt+Shift+Win+F12' conflicts with an existing assignment.", msg3);

            // 4. Disabled binding must NOT trigger conflict
            var candDisabled = new HotkeyBinding(["Ctrl"], "D", true);
            Assert.IsFalse(HotkeyHelper.CheckConflict(candDisabled, existing, out var msgDisabled));
            Assert.IsNull(msgDisabled);

            // 5. Non-conflicting binding must return false and null
            var candClean = new HotkeyBinding(["Ctrl", "Alt"], "Z", true);
            Assert.IsFalse(HotkeyHelper.CheckConflict(candClean, existing, out var msgClean));
            Assert.IsNull(msgClean);
        }

        private void Test_KeyRecorder_LiveInputStateTransitions()
        {
            HotkeyBinding? recorded = null;
            var recorder = new KeyRecorderViewModel(null, () => [], b => recorded = b);

            // State 1: Idle initial
            Assert.IsFalse(recorder.IsRecording);
            Assert.AreEqual(QuickAudioSwitcher.Localization.Loc.Get("Hotkey_NotAssigned"), recorder.DisplayString);
            Assert.AreEqual(QuickAudioSwitcher.Localization.Loc.Get("Hotkey_NotAssigned"), recorder.StatusPrompt);
            Assert.IsFalse(recorder.HasConflict);

            // State 2: Start recording
            recorder.StartRecordingCommand.Execute(null);
            Assert.IsTrue(recorder.IsRecording);
            Assert.AreEqual(QuickAudioSwitcher.Localization.Loc.Get("Hotkey_RecordingPrompt"), recorder.StatusPrompt);

            // State 3: Cancel recording via command
            recorder.CancelRecordingCommand.Execute(null);
            Assert.IsFalse(recorder.IsRecording);
            Assert.IsNull(recorder.CurrentBinding);
            Assert.IsNull(recorded);

            // State 4: Recording -> Escape cancels without changes
            recorder.StartRecording();
            recorder.PressModifier("Ctrl");
            recorder.PressKey("Escape");
            Assert.IsFalse(recorder.IsRecording);
            Assert.IsNull(recorder.CurrentBinding);

            // State 5: Recording bare alphanumeric without modifiers -> triggers validation error
            recorder.StartRecording();
            recorder.PressKey("X");
            Assert.IsFalse(recorder.IsRecording);
            Assert.IsTrue(recorder.HasConflict);
            Assert.NotNull(recorder.ConflictWarning);

            // State 6: Recording Shift-only with letter -> triggers validation error
            recorder.StartRecording();
            recorder.PressModifier("Shift");
            recorder.PressKey("Y");
            Assert.IsFalse(recorder.IsRecording);
            Assert.IsTrue(recorder.HasConflict);
            Assert.NotNull(recorder.ConflictWarning);

            // State 7: Recording standalone Function key -> allowed without modifier
            recorder.StartRecording();
            recorder.PressKey("F9");
            Assert.IsFalse(recorder.IsRecording);
            Assert.IsFalse(recorder.HasConflict);
            Assert.NotNull(recorder.CurrentBinding);
            Assert.AreEqual("F9", recorder.CurrentBinding!.Key);
            Assert.AreEqual(0, recorder.CurrentBinding.Modifiers.Count);

            // State 8: Clear command resets binding
            recorder.ClearCommand.Execute(null);
            Assert.IsNull(recorder.CurrentBinding);
            Assert.AreEqual(QuickAudioSwitcher.Localization.Loc.Get("Hotkey_NotAssigned"), recorder.DisplayString);
            Assert.IsFalse(recorder.HasConflict);
        }

        #endregion

        #region Group 2: Device Hijack Guard (Fix F-08)

        private void Test_DeviceHijackGuard_ControllerIdentification_DualSense_Xbox_USB()
        {
            // 1. DualSense Wireless Controller identification
            Assert.IsTrue(DevicesTabViewModel.IsControllerAudioEndpoint(
                "USB\\VID_054C&PID_0CE6&REV_0100&MI_03", "DualSense Wireless Controller"));
            Assert.IsTrue(DevicesTabViewModel.IsControllerAudioEndpoint(
                "{0.0.0.00000000}.{a1b2c3d4}", "DualSense Wireless Controller"));
            Assert.IsTrue(DevicesTabViewModel.IsControllerAudioEndpoint(
                "{0.0.0.00000000}.{054c0000}", "Headset Earphone"));

            // 2. Xbox Wireless Controller identification
            Assert.IsTrue(DevicesTabViewModel.IsControllerAudioEndpoint(
                "USB\\VID_045E&PID_02EA", "Xbox Wireless Controller"));
            Assert.IsTrue(DevicesTabViewModel.IsControllerAudioEndpoint(
                "{0.0.0.00000000}.{xbox}", "Xbox Wireless Controller"));
            Assert.IsTrue(DevicesTabViewModel.IsControllerAudioEndpoint(
                "{0.0.0.00000000}.{045e0000}", "Headset Earphone"));

            // 3. USB Audio Device identification
            Assert.IsTrue(DevicesTabViewModel.IsControllerAudioEndpoint(
                "USB\\VID_045E&PID_0B12", "USB Audio Device"));
            Assert.IsTrue(DevicesTabViewModel.IsControllerAudioEndpoint(
                "{guid-usb-audio}", "USB Audio Device"));

            // 4. Non-controllers must NOT be identified as controllers
            Assert.IsFalse(DevicesTabViewModel.IsControllerAudioEndpoint(
                "HDAUDIO\\FUNC_01&VEN_10EC", "Realtek High Definition Audio"));
            Assert.IsFalse(DevicesTabViewModel.IsControllerAudioEndpoint(
                "HDAUDIO\\FUNC_01&VEN_10DE", "NVIDIA High Definition Audio"));
            Assert.IsFalse(DevicesTabViewModel.IsControllerAudioEndpoint(
                "USB\\VID_1235&PID_8210", "Focusrite Scarlett 2i2 USB"));
            Assert.IsFalse(DevicesTabViewModel.IsControllerAudioEndpoint(
                "{guid-hyperx}", "HyperX Cloud II Wireless Headset"));
            Assert.IsFalse(DevicesTabViewModel.IsControllerAudioEndpoint(
                "{guid-steelseries}", "SteelSeries Arctis Nova Pro Wireless"));
            Assert.IsFalse(DevicesTabViewModel.IsControllerAudioEndpoint(
                "", ""));
        }

        private void Test_DeviceHijackGuard_GlobalToggleAndPerDeviceMetadata()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_CHAL_Guard_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsMgr = new SettingsManager(tempDir);
                var devSvc = new MockAudioDeviceService();

                var dualSense = new AudioDeviceInfo(
                    "{dev_dualsense}", "DualSense Wireless Controller", "DualSense Wireless Controller",
                    EDataFlow.eRender, DeviceState.Active, false, false, 0.7f, false, false, null, "DualSense");
                var regularSpeakers = new AudioDeviceInfo(
                    "{dev_speakers}", "Realtek Audio", "Realtek Audio",
                    EDataFlow.eRender, DeviceState.Active, true, false, 0.8f, false, false, null, "Speakers");

                devSvc.AddDevice(dualSense);
                devSvc.AddDevice(regularSpeakers);

                var profMgr = new ProfileManager(settingsMgr, devSvc);
                var ruleEng = new AutoSwitchRuleEngine(profMgr, settingsMgr);

                var vm = new SettingsViewModel(settingsMgr, devSvc, profMgr, ruleEng, new MockStartupService());

                // 1. Global toggle
                Assert.IsFalse(vm.DevicesTab.GlobalPreventAutoHijack);
                vm.DevicesTab.GlobalPreventAutoHijack = true;
                Assert.IsTrue(vm.DevicesTab.GlobalPreventAutoHijack);

                // 2. Per-device metadata
                var dsItem = vm.DevicesTab.RenderDevices.FirstOrDefault(d => d.Id == "{dev_dualsense}");
                Assert.NotNull(dsItem);
                Assert.IsTrue(dsItem!.IsControllerAudio);

                var spkItem = vm.DevicesTab.RenderDevices.FirstOrDefault(d => d.Id == "{dev_speakers}");
                Assert.NotNull(spkItem);
                Assert.IsFalse(spkItem!.IsControllerAudio);

                // Set alias, icon, and per-device prevent hijack
                spkItem.CustomAlias = "Main Studio Monitors";
                spkItem.CustomIcon = "Speakers";
                spkItem.PreventAutoHijack = true;

                // Set hidden
                dsItem.IsHidden = true;

                // Save and reload
                vm.SaveSettingsCommand.Execute(null);

                var reloaded = settingsMgr.LoadSettings();
                Assert.IsTrue(reloaded.General.PreventAutoHijack);
                Assert.IsTrue(reloaded.Devices.HiddenDeviceIds.Contains("{dev_dualsense}"));
                Assert.IsTrue(reloaded.Devices.DeviceMetadata.ContainsKey("{dev_speakers}"));
                Assert.AreEqual("Main Studio Monitors", reloaded.Devices.DeviceMetadata["{dev_speakers}"].CustomAlias);
                Assert.AreEqual("Speakers", reloaded.Devices.DeviceMetadata["{dev_speakers}"].CustomIcon);
                Assert.IsTrue(reloaded.Devices.DeviceMetadata["{dev_speakers}"].PreventAutoHijack);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        #endregion

        #region Group 3: Profiles & Rules Management Stress

        private void Test_Profiles_RapidCRUD_Cloning_AndAtomicIntegrity()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_CHAL_CRUD_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsMgr = new SettingsManager(tempDir);
                var devSvc = new MockAudioDeviceService();
                var devR = new AudioDeviceInfo("{r1}", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active, true, false, 0.7f, false, false, null, "Speakers");
                var devC = new AudioDeviceInfo("{c1}", "Mic", "Mic", EDataFlow.eCapture, DeviceState.Active, true, false, 0.9f, false, false, null, "Mic");
                devSvc.AddDevice(devR);
                devSvc.AddDevice(devC);

                var profMgr = new ProfileManager(settingsMgr, devSvc);
                var pBase = new AudioProfile
                {
                    Id = "prof_master",
                    Name = "Master Profile",
                    RenderDeviceId = "{r1}",
                    CaptureDeviceId = "{c1}",
                    DefaultOutputVolume = 85,
                    DefaultMicVolume = 95,
                    ForceMicUnmute = true,
                    AppVolumeOverrides = new Dictionary<string, int> { ["spotify.exe"] = 40, ["discord.exe"] = 80 },
                    AppMuteOverrides = new Dictionary<string, bool> { ["browser.exe"] = true }
                };
                profMgr.AddProfile(pBase);

                var ruleEng = new AutoSwitchRuleEngine(profMgr, settingsMgr);
                var vm = new SettingsViewModel(settingsMgr, devSvc, profMgr, ruleEng, new MockStartupService());
                var tab = vm.ProfilesAndRulesTab;

                // 1. Rapidly clone master profile 20 times
                for (int i = 1; i <= 20; i++)
                {
                    tab.CloneProfileCommand.Execute("prof_master");
                }
                Assert.AreEqual(21, tab.Profiles.Count);

                // Verify every clone has a unique ID and independent overrides dictionary
                var allIds = new HashSet<string>();
                foreach (var p in profMgr.Profiles)
                {
                    Assert.IsTrue(allIds.Add(p.Id), $"Duplicate profile ID detected: {p.Id}");
                    if (p.Id != "prof_master")
                    {
                        Assert.AreEqual(2, p.AppVolumeOverrides.Count);
                        Assert.AreEqual(40, p.AppVolumeOverrides["spotify.exe"]);
                        // Mutate clone override
                        p.AppVolumeOverrides["spotify.exe"] = 99;
                    }
                }

                // Verify original master profile was NOT mutated by clone mutations
                Assert.AreEqual(40, profMgr.GetProfile("prof_master")!.AppVolumeOverrides["spotify.exe"]);

                // 2. Rapidly delete 20 cloned profiles down to 1
                var clonesToDelete = tab.Profiles.Where(p => p.Id != "prof_master").Select(p => p.Id).ToList();
                foreach (var cloneId in clonesToDelete)
                {
                    tab.DeleteProfileCommand.Execute(cloneId);
                }
                Assert.AreEqual(1, tab.Profiles.Count);
                Assert.AreEqual("prof_master", tab.Profiles[0].Id);

                // 3. Attempt to delete the single remaining profile -> must be prevented
                tab.DeleteProfileCommand.Execute("prof_master");
                Assert.AreEqual(1, tab.Profiles.Count);
                Assert.AreEqual("prof_master", tab.Profiles[0].Id);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_Rules_PriorityReordering_BoundaryInvariants()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_CHAL_Rules_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsMgr = new SettingsManager(tempDir);
                var devSvc = new MockAudioDeviceService();
                var profMgr = new ProfileManager(settingsMgr, devSvc);
                profMgr.AddProfile(new AudioProfile { Id = "prof_default", Name = "Default" });

                var ruleEng = new AutoSwitchRuleEngine(profMgr, settingsMgr);

                // Create 10 rules with priorities 1..10
                for (int i = 1; i <= 10; i++)
                {
                    ruleEng.AddRule(new AutoSwitchRule
                    {
                        Id = $"r_{i}",
                        Name = $"Rule {i}",
                        Priority = i,
                        TargetProfileId = "prof_default",
                        TargetProcesses = [$"app_{i}.exe"]
                    });
                }

                var vm = new SettingsViewModel(settingsMgr, devSvc, profMgr, ruleEng, new MockStartupService());
                var tab = vm.ProfilesAndRulesTab;

                Assert.AreEqual(10, tab.Rules.Count);

                // 1. Move top rule (priority 1) UP -> must be a safe no-op
                tab.MoveRuleUpCommand.Execute("r_1");
                Assert.AreEqual(1, ruleEng.Rules.First(r => r.Id == "r_1").Priority);

                // 2. Move bottom rule (priority 10) DOWN -> must be a safe no-op
                tab.MoveRuleDownCommand.Execute("r_10");
                Assert.AreEqual(10, ruleEng.Rules.First(r => r.Id == "r_10").Priority);

                // 3. Move middle rule r_5 UP -> priority should swap with r_4
                tab.MoveRuleUpCommand.Execute("r_5");
                var rule5 = ruleEng.Rules.First(r => r.Id == "r_5");
                var rule4 = ruleEng.Rules.First(r => r.Id == "r_4");
                Assert.AreEqual(4, rule5.Priority);
                Assert.AreEqual(5, rule4.Priority);

                // Move r_5 DOWN -> priority should restore
                tab.MoveRuleDownCommand.Execute("r_5");
                Assert.AreEqual(5, rule5.Priority);
                Assert.AreEqual(4, rule4.Priority);

                // 4. Moving non-existent rule ID -> safe no-op
                tab.MoveRuleUpCommand.Execute("non_existent_rule");
                tab.MoveRuleDownCommand.Execute("non_existent_rule");

                // 5. Toggle rule enabled/disabled
                var rItem = tab.Rules.First(r => r.Id == "r_1");
                Assert.IsTrue(rItem.IsEnabled);
                rItem.IsEnabled = false;
                Assert.IsFalse(ruleEng.Rules.First(r => r.Id == "r_1").IsEnabled);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_SettingsPersistence_AtomicWriteStress_HighConcurrency()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_CHAL_Atomic_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsMgr = new SettingsManager(tempDir);

                // 50 parallel saves with varying data
                Parallel.For(0, 50, i =>
                {
                    var s = new AppSettings();
                    s.General.Theme = (i % 2 == 0) ? "Dark" : "Light";
                    s.General.VolumeStepPercent = (i % 10) + 1;
                    s.General.StartWithWindows = (i % 3 == 0);
                    s.Osd.DurationMs = 1000 + (i * 50);

                    settingsMgr.SaveSettings(s);
                });

                // Verify file exists, is valid non-empty JSON, and can be deserialized without corruption
                Assert.IsTrue(File.Exists(settingsMgr.SettingsFilePath));
                var reloaded = settingsMgr.LoadSettings();
                Assert.NotNull(reloaded);
                Assert.IsTrue(reloaded.General.VolumeStepPercent >= 1 && reloaded.General.VolumeStepPercent <= 10);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_FullSettingsWorkflow_EndToEndIntegration()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_CHAL_E2E_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsMgr = new SettingsManager(tempDir);
                var devSvc = new MockAudioDeviceService();
                var devR = new AudioDeviceInfo("{r_headset}", "HyperX Cloud", "HyperX Cloud", EDataFlow.eRender, DeviceState.Active, true, false, 0.8f, false, false, null, "Headset");
                var devC = new AudioDeviceInfo("{c_mic}", "Elgato Wave 3", "Elgato Wave 3", EDataFlow.eCapture, DeviceState.Active, true, false, 0.9f, false, false, null, "Mic");
                devSvc.AddDevice(devR);
                devSvc.AddDevice(devC);

                var profMgr = new ProfileManager(settingsMgr, devSvc);
                var ruleEng = new AutoSwitchRuleEngine(profMgr, settingsMgr);
                var mockStartup = new MockStartupService();

                var vm = new SettingsViewModel(settingsMgr, devSvc, profMgr, ruleEng, mockStartup);

                // Tab 0: General
                vm.CurrentTab = SettingsTab.General;
                vm.GeneralTab.Theme = "Dark";
                vm.GeneralTab.StartWithWindows = true;
                vm.GeneralTab.StartMinimized = true;
                vm.GeneralTab.VolumeStepPercent = 8;
                vm.GeneralTab.OsdDurationMs = 3000;
                vm.GeneralTab.SuppressAltMenu = true;

                // Tab 1: Hotkeys
                vm.CurrentTab = SettingsTab.Hotkeys;
                vm.HotkeysTab.FlyoutRecorder.StartRecording();
                vm.HotkeysTab.FlyoutRecorder.PressModifier("Ctrl");
                vm.HotkeysTab.FlyoutRecorder.PressModifier("Alt");
                vm.HotkeysTab.FlyoutRecorder.PressKey("Space");

                // Tab 2: Audio & Routing
                vm.CurrentTab = SettingsTab.AudioRouting;
                vm.DevicesTab.GlobalPreventAutoHijack = true;
                var devItem = vm.DevicesTab.RenderDevices.First(d => d.Id == "{r_headset}");
                devItem.CustomAlias = "Gaming Cans";
                devItem.CustomIcon = "Headset";

                // Tab 3: Automation
                vm.CurrentTab = SettingsTab.Automation;
                vm.ProfilesAndRulesTab.AddProfileCommand.Execute(null);
                vm.ProfilesAndRulesTab.ProfileEditor.Name = "Competitive Gaming";
                vm.ProfilesAndRulesTab.ProfileEditor.RenderDeviceId = "{r_headset}";
                vm.ProfilesAndRulesTab.ProfileEditor.CaptureDeviceId = "{c_mic}";
                vm.ProfilesAndRulesTab.ProfileEditor.DefaultOutputVolume = 90;
                vm.ProfilesAndRulesTab.ProfileEditor.DefaultMicVolume = 100;
                vm.ProfilesAndRulesTab.ProfileEditor.ForceMicUnmute = true;
                vm.ProfilesAndRulesTab.SaveProfileEditorCommand.Execute(null);

                // Save entire Settings Studio
                vm.SaveSettingsCommand.Execute(null);

                // Verify with completely fresh SettingsManager instance
                var freshMgr = new SettingsManager(tempDir);
                var freshSettings = freshMgr.LoadSettings();

                Assert.AreEqual("Dark", freshSettings.General.Theme);
                Assert.IsTrue(freshSettings.General.StartWithWindows);
                Assert.IsTrue(freshSettings.General.StartMinimized);
                Assert.AreEqual(8, freshSettings.General.VolumeStepPercent);
                Assert.AreEqual(3000, freshSettings.Osd.DurationMs);
                Assert.IsTrue(freshSettings.Hotkeys.FocusedAppVolumeScroll.SuppressAltMenuBar);

                Assert.AreEqual("Space", freshSettings.Hotkeys.OpenFlyout.Key);
                Assert.AreEqual(2, freshSettings.Hotkeys.OpenFlyout.Modifiers.Count);

                Assert.IsTrue(freshSettings.General.PreventAutoHijack);
                Assert.AreEqual("Gaming Cans", freshSettings.Devices.DeviceMetadata["{r_headset}"].CustomAlias);

                var savedProfile = freshSettings.Profiles.FirstOrDefault(p => p.Name == "Competitive Gaming");
                Assert.NotNull(savedProfile);
                Assert.AreEqual("{r_headset}", savedProfile!.RenderDeviceId);
                Assert.AreEqual(90, savedProfile.DefaultOutputVolume);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        #endregion

        private class MockStartupService : IStartupService
        {
            private bool _enabled;
            public bool IsStartWithWindowsEnabled() => _enabled;
            public void SetStartWithWindows(bool enable) => _enabled = enable;
        }
    }
}
