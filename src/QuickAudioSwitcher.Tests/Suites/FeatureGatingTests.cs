using System;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Tests.Harness;
using QuickAudioSwitcher.Tests.Mocks;

namespace QuickAudioSwitcher.Tests.Suites
{
    public class FeatureGatingTests : ITestSuite
    {
        public string Name => "FeatureGating";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("Test_FeatureGating_AudioRouting_BlockedWhenFree_AllowedWhenPro", Test_FeatureGating_AudioRouting_BlockedWhenFree_AllowedWhenPro);
            registry.Add("Test_FeatureGating_AutoSwitchRules_BlockedWhenFree_EvaluatesWhenPro", Test_FeatureGating_AutoSwitchRules_BlockedWhenFree_EvaluatesWhenPro);
            registry.Add("Test_FeatureGating_DeviceHijackGuard_BlockedWhenFree_RevertsWhenPro", Test_FeatureGating_DeviceHijackGuard_BlockedWhenFree_RevertsWhenPro);
            registry.Add("Test_FeatureGating_SmartDucking_BlockedWhenFree_StepsWhenPro", Test_FeatureGating_SmartDucking_BlockedWhenFree_StepsWhenPro);
            registry.Add("Test_FeatureGating_ProfileManager_BlockedWhenFree_ActivatesWhenPro", Test_FeatureGating_ProfileManager_BlockedWhenFree_ActivatesWhenPro);
        }

        private void Test_FeatureGating_AudioRouting_BlockedWhenFree_AllowedWhenPro()
        {
            // v4 Entitlement: Manual per-app output routing in Mixer is Free (automated rules remain Pro).
            var mockLicense = new MockLicenseService(LicenseStatus.Free);
            var mockWrapper = new MockAudioPolicyConfigWrapper();
            var mockSession = new MockAudioSessionService();
            var mockDevice = new MockAudioDeviceService();
            var mockTree = new MockProcessTreeProvider();
            mockSession.AddSession("spotify", 2500, "spotify.exe");

            using var routingService = new AudioRoutingService(
                mockWrapper,
                mockSession,
                mockDevice,
                mockTree,
                licenseService: mockLicense);

            routingService.RouteProcess("spotify", "dev_headphones");
            Assert.AreEqual("dev_headphones", mockWrapper.GetPersistedDefaultAudioEndpoint(2500, ERole.eMultimedia), "v4: Manual Per-App Routing must succeed on Free tier");
        }

        private void Test_FeatureGating_AutoSwitchRules_BlockedWhenFree_EvaluatesWhenPro()
        {
            var mockLicense = new MockLicenseService(LicenseStatus.Free);
            var profileA = new AudioProfile { Id = "prof-a", Name = "General" };
            var profileB = new AudioProfile { Id = "prof-b", Name = "Game" };
            var profileManager = new ProfileManager(initialProfiles: [profileA, profileB]);

            var rule = new AutoSwitchRule
            {
                Id = "rule-cs2",
                Name = "CS2 Auto Rule",
                IsEnabled = true,
                ProcessName = "cs2.exe",
                TargetProfileId = "prof-b",
                TriggerType = AutoSwitchTriggerType.ProcessLaunch
            };

            using var ruleEngine = new AutoSwitchRuleEngine(
                profileManager: profileManager,
                initialRules: [rule],
                licenseService: mockLicense);

            ruleEngine.Start();
            ruleEngine.SimulateProcessLaunch("cs2.exe");

            // Free tier: Rule evaluation must be blocked
            Assert.IsNull(ruleEngine.ActiveRule, "AutoSwitchRule must not activate on Free tier");

            // Upgrade to Pro: Rule evaluation activates rule
            mockLicense.SetLicenseStatus(LicenseStatus.ProLifetime);
            ruleEngine.EvaluateRules();

            Assert.NotNull(ruleEngine.ActiveRule, "AutoSwitchRule must activate when user is Pro");
            Assert.AreEqual("rule-cs2", ruleEngine.ActiveRule?.Id, "Active rule ID matches target rule");
        }

        private void Test_FeatureGating_DeviceHijackGuard_BlockedWhenFree_RevertsWhenPro()
        {
            // v4 Entitlement: Ignoring controller auto-hijack is Free.
            var mockLicense = new MockLicenseService(LicenseStatus.Free);
            var settings = new AppSettings();
            settings.General.PreventAutoHijack = true;
            settings.Devices.BlockedAutoHijackDeviceIds.Add("bad-controller-dev");

            var guard = new DeviceHijackGuard(settings, licenseService: mockLicense);

            bool reverted = false;
            Action<string, ERole> revertAction = (devId, role) => reverted = true;

            bool handledFree = guard.HandleDefaultDeviceChanged(
                EDataFlow.eRender,
                ERole.eMultimedia,
                "bad-controller-dev",
                "good-speakers-dev",
                revertAction);

            Assert.IsTrue(handledFree, "v4: DeviceHijackGuard must handle controller hijack on Free tier");
            Assert.IsTrue(reverted, "v4: Revert action must execute on Free tier");
        }

        private void Test_FeatureGating_SmartDucking_BlockedWhenFree_StepsWhenPro()
        {
            var mockLicense = new MockLicenseService(LicenseStatus.Free);
            var mockSession = new MockAudioSessionService();
            var settings = new SmartDuckingSettings
            {
                Enabled = true,
                DuckedVolumePercent = 20
            };

            using var ducking = new SmartDuckingEngine(mockSession, settings: settings, licenseService: mockLicense);
            ducking.Start();

            // On Free tier: Start() sets IsRunning = false
            Assert.IsFalse(ducking.IsRunning, "SmartDuckingEngine must not start running on Free tier");

            // Upgrade to Pro
            mockLicense.SetLicenseStatus(LicenseStatus.ProLifetime);
            ducking.Start();
            Assert.IsTrue(ducking.IsRunning, "SmartDuckingEngine must run when user is Pro");
        }

        private void Test_FeatureGating_ProfileManager_BlockedWhenFree_ActivatesWhenPro()
        {
            // v4 Entitlement: Manual profile activation is Free (automated rule triggers remain Pro).
            var mockLicense = new MockLicenseService(LicenseStatus.Free);
            var profileA = new AudioProfile { Id = "prof-1", Name = "Profile 1" };
            var profileB = new AudioProfile { Id = "prof-2", Name = "Profile 2" };

            var manager = new ProfileManager(initialProfiles: [profileA, profileB], licenseService: mockLicense);

            bool activatedFree = manager.ActivateProfile("prof-2");
            Assert.IsTrue(activatedFree, "v4: Manual profile activation must succeed on Free tier");
            Assert.AreEqual("prof-2", manager.ActiveProfile?.Id, "Active profile should be prof-2");
        }
    }
}
