using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;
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
            // FlyoutViewModel - ChatMix Tests
            registry.Add("Test_Flyout_ChatMix_HasChatMix_Injection", Test_Flyout_ChatMix_HasChatMix_Injection);
            registry.Add("Test_Flyout_ChatMix_SettingBalance_ForwardsToEngine", Test_Flyout_ChatMix_SettingBalance_ForwardsToEngine);
            registry.Add("Test_Flyout_ChatMix_ResetChatMix_RestoresBalanceToZero", Test_Flyout_ChatMix_ResetChatMix_RestoresBalanceToZero);
            registry.Add("Test_Flyout_ChatMix_ChatMixText_Formatting", Test_Flyout_ChatMix_ChatMixText_Formatting);
            registry.Add("Test_Flyout_ChatMix_ExternalBalanceChanged_UpdatesViewModel", Test_Flyout_ChatMix_ExternalBalanceChanged_UpdatesViewModel);
            registry.Add("Test_Flyout_ChatMix_Dispose_UnsubscribesGracefully", Test_Flyout_ChatMix_Dispose_UnsubscribesGracefully);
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
