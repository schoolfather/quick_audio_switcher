using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Localization;
using QuickAudioSwitcher.Tests.Harness;
using QuickAudioSwitcher.Tests.Mocks;
using QuickAudioSwitcher.ViewModels;

namespace QuickAudioSwitcher.Tests.Suites
{
    public class V34UiTests : ITestSuite
    {
        public string Name => "V34UiTests";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            // SettingsViewModel - Integrations Tab Tests
            registry.Add("Test_Settings_IntegrationsTab_Navigation", () => RunInSta(Test_Settings_IntegrationsTab_Navigation));
            registry.Add("Test_Settings_IntegrationsTab_PropertyChangeAndPersistence", () => RunInSta(Test_Settings_IntegrationsTab_PropertyChangeAndPersistence));
            registry.Add("Test_Settings_IntegrationsTab_PortClamping", () => RunInSta(Test_Settings_IntegrationsTab_PortClamping));
            registry.Add("Test_Settings_IntegrationsTab_GenerateNewTokenCommand", () => RunInSta(Test_Settings_IntegrationsTab_GenerateNewTokenCommand));
            registry.Add("Test_Settings_IntegrationsTab_TokenDisplayText_MaskedVsUnmasked", () => RunInSta(Test_Settings_IntegrationsTab_TokenDisplayText_MaskedVsUnmasked));
            registry.Add("Test_Settings_IntegrationsTab_LocalApiStatusText_Formatting", () => RunInSta(Test_Settings_IntegrationsTab_LocalApiStatusText_Formatting));
            registry.Add("Test_Settings_IntegrationsTab_DiscardChanges_RestoresIntegrationsState", () => RunInSta(Test_Settings_IntegrationsTab_DiscardChanges_RestoresIntegrationsState));

            // FlyoutViewModel - ChatMix Tests
            registry.Add("Test_Flyout_ChatMix_HasChatMix_Injection", Test_Flyout_ChatMix_HasChatMix_Injection);
            registry.Add("Test_Flyout_ChatMix_SettingBalance_ForwardsToEngine", Test_Flyout_ChatMix_SettingBalance_ForwardsToEngine);
            registry.Add("Test_Flyout_ChatMix_ResetChatMix_RestoresBalanceToZero", Test_Flyout_ChatMix_ResetChatMix_RestoresBalanceToZero);
            registry.Add("Test_Flyout_ChatMix_ChatMixText_Formatting", Test_Flyout_ChatMix_ChatMixText_Formatting);
            registry.Add("Test_Flyout_ChatMix_ExternalBalanceChanged_UpdatesViewModel", Test_Flyout_ChatMix_ExternalBalanceChanged_UpdatesViewModel);
            registry.Add("Test_Flyout_ChatMix_Dispose_UnsubscribesGracefully", Test_Flyout_ChatMix_Dispose_UnsubscribesGracefully);
        }

        private static void RunInSta(Action action)
        {
            Exception? error = null;
            var t = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            if (error != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            }
        }

        private (SettingsViewModel vm, SettingsManager mgr, string tempDir) CreateSettingsVmRig()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_V34Ui_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var settingsMgr = new SettingsManager(tempDir);
            var devSvc = new MockAudioDeviceService();
            var profMgr = new ProfileManager(settingsMgr, devSvc);
            var ruleEng = new AutoSwitchRuleEngine(profMgr, settingsMgr);
            var mockStartup = new MockStartupService();

            var vm = new SettingsViewModel(settingsMgr, devSvc, profMgr, ruleEng, mockStartup);
            return (vm, settingsMgr, tempDir);
        }

        private (FlyoutViewModel vm, ChatMixEngine engine, MockAudioSessionService sessions) CreateFlyoutVmRig(bool injectChatMix = true)
        {
            var devSvc = new MockAudioDeviceService();
            devSvc.AddDevice(new AudioDeviceInfo("dev_out", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active, true, false, 0.8f, false, false, null, null));
            devSvc.AddDevice(new AudioDeviceInfo("dev_in", "Mic", "Mic", EDataFlow.eCapture, DeviceState.Active, true, false, 0.7f, false, false, null, null));

            var sessionSvc = new MockAudioSessionService();
            sessionSvc.AddSession("game.exe", 1001, "game", volume: 0.8f);
            sessionSvc.AddSession("discord.exe", 2002, "discord", volume: 0.9f);

            var mockPolicy = new MockAudioPolicyConfigWrapper();
            var mockTree = new MockProcessTreeProvider();
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_FlyoutChatMix_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var settingsMgr = new SettingsManager(tempDir);
            var routingSvc = new AudioRoutingService(mockPolicy, sessionSvc, devSvc, mockTree, settingsMgr);

            var settings = settingsMgr.CurrentSettings;
            ChatMixEngine? engine = injectChatMix ? new ChatMixEngine(sessionSvc, settings) : null;

            var flyoutVm = new FlyoutViewModel(
                devSvc,
                sessionSvc,
                routingSvc,
                licenseService: null,
                spatialAudioService: null,
                settings: settings,
                dispatcher: a => a(), // Run synchronously in unit tests
                chatMixEngine: engine);

            return (flyoutVm, engine!, sessionSvc);
        }

        #region SettingsViewModel Integrations Tab Tests

        private void Test_Settings_IntegrationsTab_Navigation()
        {
            var (vm, mgr, tempDir) = CreateSettingsVmRig();
            try
            {
                // Default tab is General
                Assert.AreEqual(SettingsTab.General, vm.CurrentTab);
                Assert.IsTrue(vm.IsGeneralTabActive);
                Assert.IsFalse(vm.IsIntegrationsTabActive);

                var changedProps = new List<string>();
                vm.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName != null) changedProps.Add(e.PropertyName);
                };

                // Direct property navigation
                vm.CurrentTab = SettingsTab.Integrations;
                Assert.AreEqual(SettingsTab.Integrations, vm.CurrentTab);
                Assert.IsTrue(vm.IsIntegrationsTabActive);
                Assert.IsFalse(vm.IsGeneralTabActive);
                Assert.IsTrue(changedProps.Contains(nameof(SettingsViewModel.CurrentTab)));
                Assert.IsTrue(changedProps.Contains(nameof(SettingsViewModel.IsIntegrationsTabActive)));

                // Navigation via SwitchTabCommand using Enum
                vm.CurrentTab = SettingsTab.General;
                vm.SwitchTabCommand.Execute(SettingsTab.Integrations);
                Assert.AreEqual(SettingsTab.Integrations, vm.CurrentTab);
                Assert.IsTrue(vm.IsIntegrationsTabActive);

                // Navigation via SwitchTabCommand using integer index (4)
                vm.CurrentTab = SettingsTab.General;
                vm.SwitchTabCommand.Execute(4);
                Assert.AreEqual(SettingsTab.Integrations, vm.CurrentTab);
                Assert.IsTrue(vm.IsIntegrationsTabActive);

                // Navigation via SwitchTabCommand using string parameter
                vm.CurrentTab = SettingsTab.General;
                vm.SwitchTabCommand.Execute("Integrations");
                Assert.AreEqual(SettingsTab.Integrations, vm.CurrentTab);
                Assert.IsTrue(vm.IsIntegrationsTabActive);
            }
            finally
            {
                vm.Dispose();
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_Settings_IntegrationsTab_PropertyChangeAndPersistence()
        {
            var (vm, mgr, tempDir) = CreateSettingsVmRig();
            try
            {
                // Check defaults
                Assert.IsFalse(vm.IsLocalApiEnabled, "IsLocalApiEnabled should default to false");
                Assert.AreEqual(49152, vm.LocalApiPort, "LocalApiPort should default to 49152");

                var changedProps = new List<string>();
                vm.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName != null) changedProps.Add(e.PropertyName);
                };

                // Modify properties
                vm.IsLocalApiEnabled = true;
                Assert.IsTrue(vm.IsLocalApiEnabled);
                Assert.IsTrue(changedProps.Contains(nameof(SettingsViewModel.IsLocalApiEnabled)));
                Assert.IsTrue(changedProps.Contains(nameof(SettingsViewModel.LocalApiStatusText)));

                vm.LocalApiPort = 50200;
                Assert.AreEqual(50200, vm.LocalApiPort);
                Assert.IsTrue(changedProps.Contains(nameof(SettingsViewModel.LocalApiPort)));

                // Save settings
                vm.SaveSettingsCommand.Execute(null);

                // Reload settings and verify persistence
                var reloaded = mgr.LoadSettings();
                Assert.IsTrue(reloaded.IsLocalApiEnabled, "Saved settings must have IsLocalApiEnabled = true");
                Assert.AreEqual(50200, reloaded.LocalApiPort, "Saved settings must have LocalApiPort = 50200");
            }
            finally
            {
                vm.Dispose();
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_Settings_IntegrationsTab_PortClamping()
        {
            var (vm, mgr, tempDir) = CreateSettingsVmRig();
            try
            {
                // Port < 1024 must clamp to 1024
                vm.LocalApiPort = 80;
                Assert.AreEqual(1024, vm.LocalApiPort, "Port < 1024 must clamp to 1024");

                // Port > 65535 must clamp to 65535
                vm.LocalApiPort = 70000;
                Assert.AreEqual(65535, vm.LocalApiPort, "Port > 65535 must clamp to 65535");

                // Valid port within range
                vm.LocalApiPort = 8080;
                Assert.AreEqual(8080, vm.LocalApiPort, "Valid port 8080 should be accepted");
            }
            finally
            {
                vm.Dispose();
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_Settings_IntegrationsTab_GenerateNewTokenCommand()
        {
            var (vm, mgr, tempDir) = CreateSettingsVmRig();
            try
            {
                string initialToken = vm.LocalApiToken;
                Assert.IsFalse(string.IsNullOrWhiteSpace(initialToken), "Initial token should be auto-initialized");
                Assert.AreEqual(64, initialToken.Length, "Initial token must be 64 characters hex (32 random bytes)");

                // Execute token regeneration command
                vm.GenerateNewTokenCommand.Execute(null);

                string newToken = vm.LocalApiToken;
                Assert.IsFalse(string.IsNullOrWhiteSpace(newToken));
                Assert.AreEqual(64, newToken.Length, "Generated token must be 64 characters long");
                Assert.AreNotEqual(initialToken, newToken, "GenerateNewTokenCommand must generate a fresh token");

                // Verify valid hex token: 64 hex digits
                Assert.IsTrue(Regex.IsMatch(newToken, "^[0-9a-fA-F]{64}$"), "Token must contain only hex characters");

                // Verify persistence in SettingsManager
                var reloaded = mgr.LoadSettings();
                Assert.AreEqual(newToken, reloaded.LocalApiToken, "New token must be saved to settings file");
            }
            finally
            {
                vm.Dispose();
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_Settings_IntegrationsTab_TokenDisplayText_MaskedVsUnmasked()
        {
            var (vm, mgr, tempDir) = CreateSettingsVmRig();
            try
            {
                Assert.IsFalse(vm.IsTokenRevealed, "Token should be masked by default");
                string token = vm.LocalApiToken;
                Assert.AreEqual(64, token.Length);

                // In masked state, display text is bullets (capped at 32 for UI fit)
                string maskedText = vm.TokenDisplayText;
                Assert.AreEqual(32, maskedText.Length, "Masked token display text length must be capped at 32 bullets");
                Assert.IsTrue(maskedText.All(c => c == '\u2022' || c == '\u25CF'), "Masked token display text must only contain bullet characters");
                Assert.AreNotEqual(token, maskedText, "Masked text must not reveal raw token");

                // Toggle reveal command
                vm.ToggleTokenRevealCommand.Execute(null);
                Assert.IsTrue(vm.IsTokenRevealed, "IsTokenRevealed must be true after toggle");
                Assert.AreEqual(token, vm.TokenDisplayText, "Unmasked display text must match raw token");

                // Toggle hide command
                vm.ToggleTokenRevealCommand.Execute(null);
                Assert.IsFalse(vm.IsTokenRevealed, "IsTokenRevealed must be false after second toggle");
                Assert.AreEqual(maskedText, vm.TokenDisplayText, "Display text must return to masked bullets");

                // Invariant: AppSettings auto-generates a token if set to empty/whitespace
                vm.LocalApiToken = "";
                Assert.IsFalse(string.IsNullOrWhiteSpace(vm.LocalApiToken), "AppSettings must auto-generate a valid token when cleared");
                Assert.AreEqual(32, vm.TokenDisplayText.Length, "TokenDisplayText should reflect the auto-generated secure token");
            }
            finally
            {
                vm.Dispose();
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_Settings_IntegrationsTab_LocalApiStatusText_Formatting()
        {
            var (vm, mgr, tempDir) = CreateSettingsVmRig();
            try
            {
                // When disabled: shows stopped message
                vm.IsLocalApiEnabled = false;
                string stoppedText = vm.LocalApiStatusText;
                Assert.AreEqual(Loc.Get("Settings_LocalApiStatusStopped"), stoppedText);

                // When enabled: shows running message with port number
                vm.IsLocalApiEnabled = true;
                vm.LocalApiPort = 49152;
                string runningText = vm.LocalApiStatusText;
                Assert.AreEqual(Loc.Format("Settings_LocalApiStatusRunning", 49152), runningText);
                Assert.IsTrue(runningText.Contains("49152"), "Running status text must include the port number");

                // Changing port updates status text
                vm.LocalApiPort = 55555;
                Assert.IsTrue(vm.LocalApiStatusText.Contains("55555"), "Status text must update when port changes");
            }
            finally
            {
                vm.Dispose();
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_Settings_IntegrationsTab_DiscardChanges_RestoresIntegrationsState()
        {
            var (vm, mgr, tempDir) = CreateSettingsVmRig();
            try
            {
                vm.IsTokenRevealed = true;
                Assert.IsTrue(vm.IsTokenRevealed);

                vm.DiscardChangesCommand.Execute(null);
                Assert.IsFalse(vm.IsTokenRevealed, "DiscardChangesCommand must reset IsTokenRevealed to false");
            }
            finally
            {
                vm.Dispose();
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        #endregion

        #region FlyoutViewModel ChatMix Tests

        private void Test_Flyout_ChatMix_HasChatMix_Injection()
        {
            // Case 1: When engine is null
            var (flyoutNoEngine, _, _) = CreateFlyoutVmRig(injectChatMix: false);
            try
            {
                Assert.IsFalse(flyoutNoEngine.HasChatMix, "HasChatMix must be false when IChatMixEngine is null");
                Assert.AreEqual(0.0f, flyoutNoEngine.ChatMixBalance, "ChatMixBalance should default to 0.0f");
                Assert.AreEqual(100, flyoutNoEngine.ChatMixGamePercent);
                Assert.AreEqual(100, flyoutNoEngine.ChatMixChatPercent);
                Assert.AreEqual("🎮 100% · 100% 🎧", flyoutNoEngine.ChatMixText);
            }
            finally
            {
                flyoutNoEngine.Dispose();
            }

            // Case 2: When engine is injected
            var (flyoutWithEngine, engine, _) = CreateFlyoutVmRig(injectChatMix: true);
            try
            {
                Assert.IsTrue(flyoutWithEngine.HasChatMix, "HasChatMix must be true when IChatMixEngine is injected");
                Assert.AreEqual(0.0f, flyoutWithEngine.ChatMixBalance, "Initial balance must be 0.0f");
                Assert.AreEqual(100, flyoutWithEngine.ChatMixGamePercent);
                Assert.AreEqual(100, flyoutWithEngine.ChatMixChatPercent);
                Assert.AreEqual("🎮 100% · 100% 🎧", flyoutWithEngine.ChatMixText);
            }
            finally
            {
                flyoutWithEngine.Dispose();
                engine.Dispose();
            }
        }

        private void Test_Flyout_ChatMix_SettingBalance_ForwardsToEngine()
        {
            var (flyout, engine, _) = CreateFlyoutVmRig(injectChatMix: true);
            try
            {
                var changedProps = new List<string>();
                flyout.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName != null) changedProps.Add(e.PropertyName);
                };

                // Move towards Game (-0.5f)
                flyout.ChatMixBalance = -0.5f;
                Assert.AreApproximatelyEqual(-0.5f, engine.Balance, 1e-3f, "Engine balance must be updated when FlyoutViewModel.ChatMixBalance is set");
                Assert.AreApproximatelyEqual(-0.5f, flyout.ChatMixBalance, 1e-3f);
                Assert.IsTrue(changedProps.Contains(nameof(FlyoutViewModel.ChatMixBalance)));
                Assert.IsTrue(changedProps.Contains(nameof(FlyoutViewModel.ChatMixGamePercent)));
                Assert.IsTrue(changedProps.Contains(nameof(FlyoutViewModel.ChatMixChatPercent)));
                Assert.IsTrue(changedProps.Contains(nameof(FlyoutViewModel.ChatMixText)));

                // Move towards Chat (+0.7f)
                changedProps.Clear();
                flyout.ChatMixBalance = 0.7f;
                Assert.AreApproximatelyEqual(0.7f, engine.Balance, 1e-3f, "Engine balance must track positive balance");
                Assert.AreApproximatelyEqual(0.7f, flyout.ChatMixBalance, 1e-3f);
                Assert.IsTrue(changedProps.Contains(nameof(FlyoutViewModel.ChatMixBalance)));
            }
            finally
            {
                flyout.Dispose();
                engine.Dispose();
            }
        }

        private void Test_Flyout_ChatMix_ResetChatMix_RestoresBalanceToZero()
        {
            var (flyout, engine, _) = CreateFlyoutVmRig(injectChatMix: true);
            try
            {
                // Bias heavily towards chat
                flyout.ChatMixBalance = 0.85f;
                Assert.AreApproximatelyEqual(0.85f, engine.Balance, 1e-3f);
                Assert.AreNotEqual(0.0f, flyout.ChatMixBalance);

                // Call ResetChatMix()
                flyout.ResetChatMix();

                Assert.AreEqual(0.0f, engine.Balance, "Engine balance must be 0.0f after Reset()");
                Assert.AreEqual(0.0f, flyout.ChatMixBalance, "Flyout balance must be 0.0f after ResetChatMix()");
                Assert.AreEqual(100, flyout.ChatMixGamePercent, "Game percent must be 100% after reset");
                Assert.AreEqual(100, flyout.ChatMixChatPercent, "Chat percent must be 100% after reset");
                Assert.AreEqual("🎮 100% · 100% 🎧", flyout.ChatMixText);
            }
            finally
            {
                flyout.Dispose();
                engine.Dispose();
            }
        }

        private void Test_Flyout_ChatMix_ChatMixText_Formatting()
        {
            var (flyout, engine, _) = CreateFlyoutVmRig(injectChatMix: true);
            try
            {
                // 1. Center (0.0f) -> Game 100%, Chat 100%
                flyout.ChatMixBalance = 0.0f;
                Assert.AreEqual(100, flyout.ChatMixGamePercent);
                Assert.AreEqual(100, flyout.ChatMixChatPercent);
                Assert.AreEqual("🎮 100% · 100% 🎧", flyout.ChatMixText);

                // 2. Left bias (-0.5f) -> Game 100%, Chat (1 - 0.5)^3 = 0.125 -> 12% (via Banker's Rounding Math.Round(12.5) == 12)
                flyout.ChatMixBalance = -0.5f;
                Assert.AreEqual(100, flyout.ChatMixGamePercent);
                Assert.AreEqual(12, flyout.ChatMixChatPercent);
                Assert.AreEqual("🎮 100% · 12% 🎧", flyout.ChatMixText);

                // 3. Full left bias (-1.0f) -> Game 100%, Chat 0%
                flyout.ChatMixBalance = -1.0f;
                Assert.AreEqual(100, flyout.ChatMixGamePercent);
                Assert.AreEqual(0, flyout.ChatMixChatPercent);
                Assert.AreEqual("🎮 100% · 0% 🎧", flyout.ChatMixText);

                // 4. Right bias (+0.5f) -> Game (1 - 0.5)^3 = 0.125 -> 12%, Chat 100%
                flyout.ChatMixBalance = 0.5f;
                Assert.AreEqual(12, flyout.ChatMixGamePercent);
                Assert.AreEqual(100, flyout.ChatMixChatPercent);
                Assert.AreEqual("🎮 12% · 100% 🎧", flyout.ChatMixText);

                // 5. Full right bias (+1.0f) -> Game 0%, Chat 100%
                flyout.ChatMixBalance = 1.0f;
                Assert.AreEqual(0, flyout.ChatMixGamePercent);
                Assert.AreEqual(100, flyout.ChatMixChatPercent);
                Assert.AreEqual("🎮 0% · 100% 🎧", flyout.ChatMixText);
            }
            finally
            {
                flyout.Dispose();
                engine.Dispose();
            }
        }

        private void Test_Flyout_ChatMix_ExternalBalanceChanged_UpdatesViewModel()
        {
            var (flyout, engine, _) = CreateFlyoutVmRig(injectChatMix: true);
            try
            {
                var changedProps = new List<string>();
                flyout.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName != null) changedProps.Add(e.PropertyName);
                };

                // Trigger external balance change via engine directly
                engine.SetBalance(-0.4f);

                Assert.AreApproximatelyEqual(-0.4f, flyout.ChatMixBalance, 1e-3f, "FlyoutViewModel must update balance from engine event");
                Assert.IsTrue(changedProps.Contains(nameof(FlyoutViewModel.ChatMixBalance)));
                Assert.IsTrue(changedProps.Contains(nameof(FlyoutViewModel.ChatMixText)));

                // Trigger Nudge
                changedProps.Clear();
                engine.Nudge(0.2f);
                Assert.AreApproximatelyEqual(-0.2f, flyout.ChatMixBalance, 1e-3f);
                Assert.IsTrue(changedProps.Contains(nameof(FlyoutViewModel.ChatMixBalance)));
            }
            finally
            {
                flyout.Dispose();
                engine.Dispose();
            }
        }

        private void Test_Flyout_ChatMix_Dispose_UnsubscribesGracefully()
        {
            var (flyout, engine, _) = CreateFlyoutVmRig(injectChatMix: true);
            int notifications = 0;
            flyout.PropertyChanged += (s, e) => notifications++;

            flyout.Dispose();

            // Modifying engine balance after flyout dispose must not invoke handler on disposed VM
            engine.SetBalance(0.6f);
            Assert.AreEqual(0, notifications, "Disposed FlyoutViewModel should not receive property notifications from engine");
            engine.Dispose();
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
