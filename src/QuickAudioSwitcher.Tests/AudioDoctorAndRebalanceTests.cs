using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Tests.Harness;
using QuickAudioSwitcher.Tests.Mocks;

namespace QuickAudioSwitcher.Tests.Suites
{
    public sealed class AudioDoctorAndRebalanceTests : ITestSuite
    {
        public string Name => "AudioDoctorAndRebalance";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("Test_AudioDoctor_CleanHealthySystem_ReturnsZeroIssuesAndFastScan", Test_AudioDoctor_CleanHealthySystem_ReturnsZeroIssuesAndFastScan);
            registry.Add("Test_AudioDoctor_NoDeviceSource_ReturnsEmptyReportGracefully", Test_AudioDoctor_NoDeviceSource_ReturnsEmptyReportGracefully);
            registry.Add("Test_AudioDoctor_DetectsAndFixes_BluetoothHandsFreeMuffled", Test_AudioDoctor_DetectsAndFixes_BluetoothHandsFreeMuffled);
            registry.Add("Test_AudioDoctor_DetectsAndFixes_BluetoothHandsFreeCaptureOnly", Test_AudioDoctor_DetectsAndFixes_BluetoothHandsFreeCaptureOnly);
            registry.Add("Test_AudioDoctor_DetectsAndFixes_ControllerOrDisplayHijack", Test_AudioDoctor_DetectsAndFixes_ControllerOrDisplayHijack);
            registry.Add("Test_AudioDoctor_ControllerSignaturesAndUsbHeadsetNotFalsePositive", Test_AudioDoctor_ControllerSignaturesAndUsbHeadsetNotFalsePositive);
            registry.Add("Test_AudioDoctor_DetectsAndFixes_MicMutedOrTooLow", Test_AudioDoctor_DetectsAndFixes_MicMutedOrTooLow);
            registry.Add("Test_AudioDoctor_MicRestore_HonorsMicLockLevelPercent", Test_AudioDoctor_MicRestore_HonorsMicLockLevelPercent);
            registry.Add("Test_AudioDoctor_DetectsAndFixes_HeadphoneVolumeUnsafe", Test_AudioDoctor_DetectsAndFixes_HeadphoneVolumeUnsafe);
            registry.Add("Test_AudioDoctor_DetectsAndFixes_DefaultRolesDesynced", Test_AudioDoctor_DetectsAndFixes_DefaultRolesDesynced);
            registry.Add("Test_AudioDoctor_FixAll_MultipleIssuesAndIdempotency", Test_AudioDoctor_FixAll_MultipleIssuesAndIdempotency);
            registry.Add("Test_Rebalance_PerAppOutputRouting_IsFree_WhileProFeaturesRemainGated", Test_Rebalance_PerAppOutputRouting_IsFree_WhileProFeaturesRemainGated);
            registry.Add("Test_Rebalance_AudioRoutingService_RouteAndPersist_WorksOnFreeTier", Test_Rebalance_AudioRoutingService_RouteAndPersist_WorksOnFreeTier);
        }

        private static AudioDeviceInfo Render(
            string id,
            string name,
            float volume = 0.65f,
            bool muted = false,
            bool isDefaultConsole = false,
            bool isDefaultComms = false,
            bool isBluetooth = false) =>
            new(id, name, name, EDataFlow.eRender, DeviceState.Active, isDefaultConsole, isDefaultComms, volume, muted, false, null, isBluetooth ? "Headphones" : "Speaker", IsBluetooth: isBluetooth);

        private static AudioDeviceInfo Capture(
            string id,
            string name,
            float volume = 0.80f,
            bool muted = false,
            bool isDefaultConsole = false,
            bool isDefaultComms = false,
            bool isBluetooth = false) =>
            new(id, name, name, EDataFlow.eCapture, DeviceState.Active, isDefaultConsole, isDefaultComms, volume, muted, false, null, "Microphone", IsBluetooth: isBluetooth);

        private void Test_AudioDoctor_CleanHealthySystem_ReturnsZeroIssuesAndFastScan()
        {
            var devices = new MockAudioDeviceService();
            devices.AddDevice(Render("{hp-a2dp}", "WH-1000XM5 Stereo", volume: 0.70f, isDefaultConsole: true, isDefaultComms: true, isBluetooth: true));
            devices.AddDevice(Capture("{usb-mic}", "Blue Yeti USB Mic", volume: 0.80f, muted: false, isDefaultConsole: true, isDefaultComms: true));

            var settings = new AppSettings();
            var doctor = new AudioDoctorService(
                deviceService: devices,
                getSettings: () => settings);

            var report = doctor.Scan();
            Assert.IsTrue(report.IsHealthy, "Clean setup must report zero issues");
            Assert.AreEqual(0, report.Issues.Count);
            Assert.AreEqual(AudioDoctorService.TotalChecksCount, report.ChecksRun);
            Assert.IsTrue(report.ElapsedMs < 300, $"Audio Doctor Scan must complete in <300ms (was {report.ElapsedMs}ms)");
        }

        private void Test_AudioDoctor_NoDeviceSource_ReturnsEmptyReportGracefully()
        {
            var doctor = new AudioDoctorService();
            var report = doctor.Scan();
            Assert.IsTrue(report.IsHealthy);
            Assert.AreEqual(0, report.ChecksRun);
            Assert.AreEqual(0, report.Issues.Count);
        }

        private void Test_AudioDoctor_DetectsAndFixes_BluetoothHandsFreeMuffled()
        {
            var devices = new MockAudioDeviceService();
            devices.AddDevice(Render("{bt-hfp}", "WH-1000XM5 Hands-Free AG Audio", volume: 0.60f, isDefaultConsole: true, isDefaultComms: true, isBluetooth: true));
            devices.AddDevice(Render("{bt-a2dp}", "WH-1000XM5 Stereo", volume: 0.60f, isBluetooth: true));
            devices.AddDevice(Capture("{bt-mic}", "Headset (WH-1000XM5 Hands-Free)", volume: 0.80f, isDefaultConsole: true, isDefaultComms: true, isBluetooth: true));
            devices.AddDevice(Capture("{usb-mic}", "Blue Yeti USB Mic", volume: 0.80f));

            var settings = new AppSettings();
            settings.SoundLab.BluetoothStereoGuardEnabled = false;
            settings.General.EnableBluetoothHfpMitigation = false;

            int saves = 0;
            var doctor = new AudioDoctorService(
                deviceService: devices,
                getSettings: () => settings,
                saveSettings: () => saves++);

            var report = doctor.Scan();
            var btIssue = report.Issues.FirstOrDefault(i => i.Kind == AudioDoctorIssueKind.BluetoothHandsFreeMuffled);
            Assert.NotNull(btIssue, "Bluetooth Hands-Free muffled mode must be detected");
            Assert.AreEqual(AudioDoctorSeverity.Critical, btIssue!.Severity);

            var fix = doctor.FixIssue(btIssue);
            Assert.IsTrue(fix.Fixed, "FixIssue must restore Bluetooth stereo mode");
            Assert.AreEqual("{bt-a2dp}", devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id, "Render must switch to A2DP stereo");
            Assert.AreEqual("{usb-mic}", devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)?.Id, "Capture must switch to non-BT mic");
            Assert.IsTrue(settings.SoundLab.BluetoothStereoGuardEnabled, "BluetoothStereoGuardEnabled must be enabled");
            Assert.IsTrue(settings.General.EnableBluetoothHfpMitigation, "EnableBluetoothHfpMitigation must be enabled");
            Assert.IsTrue(saves >= 1, "Settings must be persisted");

            var after = doctor.Scan();
            Assert.IsFalse(after.Issues.Any(i => i.Kind == AudioDoctorIssueKind.BluetoothHandsFreeMuffled), "Re-scan must not report fixed BT HFP issue");

            var secondFix = doctor.FixIssue(btIssue);
            Assert.IsFalse(secondFix.Fixed, "Second FixIssue call must be idempotent");
        }

        private void Test_AudioDoctor_DetectsAndFixes_BluetoothHandsFreeCaptureOnly()
        {
            var devices = new MockAudioDeviceService();
            devices.AddDevice(Render("{bt-a2dp}", "AirPods Pro Stereo", volume: 0.65f, isDefaultConsole: true, isDefaultComms: true, isBluetooth: true));
            devices.AddDevice(Capture("{bt-mic}", "Headset (AirPods Pro Hands-Free AG Audio)", volume: 0.80f, isDefaultConsole: true, isDefaultComms: true, isBluetooth: true));
            devices.AddDevice(Capture("{laptop-mic}", "Realtek Microphone Array", volume: 0.80f));

            var settings = new AppSettings();
            settings.SoundLab.BluetoothStereoGuardEnabled = false;
            var doctor = new AudioDoctorService(deviceService: devices, getSettings: () => settings);

            var report = doctor.Scan();
            var btIssue = report.Issues.Single(i => i.Kind == AudioDoctorIssueKind.BluetoothHandsFreeMuffled);
            Assert.IsTrue(doctor.FixIssue(btIssue).Fixed);
            Assert.AreEqual("{bt-a2dp}", devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id);
            Assert.AreEqual("{laptop-mic}", devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)?.Id);
            Assert.IsTrue(settings.SoundLab.BluetoothStereoGuardEnabled);
            Assert.IsTrue(doctor.Scan().IsHealthy);
        }

        private void Test_AudioDoctor_DetectsAndFixes_ControllerOrDisplayHijack()
        {
            var devices = new MockAudioDeviceService();
            devices.AddDevice(Render("{ps5}", "Wireless Controller (DualSense)", volume: 0.70f, isDefaultConsole: true, isDefaultComms: true));
            devices.AddDevice(Render("{speakers}", "Speakers (Realtek High Definition Audio)", volume: 0.60f));
            devices.AddDevice(Capture("{mic}", "USB Microphone", volume: 0.80f, isDefaultConsole: true, isDefaultComms: true));

            var settings = new AppSettings();
            settings.General.PreventAutoHijack = false;
            int saves = 0;

            var doctor = new AudioDoctorService(
                deviceService: devices,
                getSettings: () => settings,
                saveSettings: () => saves++);

            var report = doctor.Scan();
            var hijack = report.Issues.FirstOrDefault(i => i.Kind == AudioDoctorIssueKind.ControllerOrDisplayHijack);
            Assert.NotNull(hijack, "DualSense controller hijack must be detected");
            Assert.AreEqual("{speakers}", hijack!.RecommendedDeviceId);

            var fix = doctor.FixIssue(hijack);
            Assert.IsTrue(fix.Fixed);
            Assert.AreEqual("{speakers}", devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id);
            Assert.IsTrue(settings.General.PreventAutoHijack, "PreventAutoHijack must be enabled");
            Assert.IsTrue(saves >= 1);

            Assert.IsTrue(doctor.Scan().IsHealthy, "Re-scan must be healthy after fixing hijack");
            Assert.IsFalse(doctor.FixIssue(hijack).Fixed, "Second FixIssue must be idempotent");
        }

        private void Test_AudioDoctor_ControllerSignaturesAndUsbHeadsetNotFalsePositive()
        {
            string[] hijackedNames =
            [
                "Headset Earphone (DualSense)",
                "Speakers (Xbox Controller)",
                "NVIDIA High Definition Audio",
                "AMD Display Audio",
                "Intel(R) Display Audio",
                "LG ULTRAWIDE (HDMI)"
            ];

            foreach (var badName in hijackedNames)
            {
                var devices = new MockAudioDeviceService();
                devices.AddDevice(Render("{bad}", badName, volume: 0.50f, isDefaultConsole: true, isDefaultComms: true));
                devices.AddDevice(Render("{real}", "Desk Speakers", volume: 0.50f));
                var doctor = new AudioDoctorService(deviceService: devices, getSettings: () => new AppSettings());
                Assert.IsTrue(
                    doctor.Scan().Issues.Any(i => i.Kind == AudioDoctorIssueKind.ControllerOrDisplayHijack),
                    $"Expected hijack detection for '{badName}'");
            }

            // Hardware ID match (054c / 045e)
            var idDevices = new MockAudioDeviceService();
            idDevices.AddDevice(Render("USB\\VID_054C&PID_0CE6", "Generic Endpoint", volume: 0.50f, isDefaultConsole: true, isDefaultComms: true));
            idDevices.AddDevice(Render("{real}", "Desk Speakers", volume: 0.50f));
            var idDoctor = new AudioDoctorService(deviceService: idDevices, getSettings: () => new AppSettings());
            Assert.IsTrue(idDoctor.Scan().Issues.Any(i => i.Kind == AudioDoctorIssueKind.ControllerOrDisplayHijack));

            // Real USB headset/DAC must NOT be flagged as controller hijack
            var usbDevices = new MockAudioDeviceService();
            usbDevices.AddDevice(Render("{usb-dac}", "Headphones (USB Audio Device)", volume: 0.65f, isDefaultConsole: true, isDefaultComms: true));
            usbDevices.AddDevice(Render("{real}", "Desk Speakers", volume: 0.50f));
            var settingsWithPattern = new AppSettings();
            settingsWithPattern.Devices.BlockedAutoHijackPatterns.Add("*tv*");
            var usbDoctor = new AudioDoctorService(deviceService: usbDevices, getSettings: () => settingsWithPattern);
            Assert.IsFalse(
                usbDoctor.Scan().Issues.Any(i => i.Kind == AudioDoctorIssueKind.ControllerOrDisplayHijack),
                "Legitimate USB Audio Device headphones must not trigger false-positive hijack");
        }

        private void Test_AudioDoctor_DetectsAndFixes_MicMutedOrTooLow()
        {
            // Case 1: Muted mic
            var devices = new MockAudioDeviceService();
            devices.AddDevice(Render("{spk}", "Desk Speakers", volume: 0.60f, isDefaultConsole: true, isDefaultComms: true));
            devices.AddDevice(Capture("{mic}", "USB Mic", volume: 0.50f, muted: true, isDefaultConsole: true, isDefaultComms: true));
            var doctor = new AudioDoctorService(deviceService: devices, getSettings: () => new AppSettings());

            var mutedIssue = doctor.Scan().Issues.Single(i => i.Kind == AudioDoctorIssueKind.MicMutedOrTooLow);
            Assert.AreEqual(AudioDoctorSeverity.Critical, mutedIssue.Severity);
            Assert.IsTrue(doctor.FixIssue(mutedIssue).Fixed);
            var fixedMic = devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)!;
            Assert.IsFalse(fixedMic.IsMuted, "Mic must be unmuted");
            Assert.AreApproximatelyEqual(0.75f, fixedMic.MasterVolume, 0.01f, "Default restored mic level must be 75%");
            Assert.IsTrue(doctor.Scan().IsHealthy);

            // Case 2: Low mic (< 0.35)
            devices.SetMasterVolume("{mic}", 0.20f);
            var lowIssue = doctor.Scan().Issues.Single(i => i.Kind == AudioDoctorIssueKind.MicMutedOrTooLow);
            Assert.AreEqual(AudioDoctorSeverity.Warning, lowIssue.Severity);
            Assert.IsTrue(doctor.FixIssue(lowIssue).Fixed);
            Assert.AreApproximatelyEqual(0.75f, devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)!.MasterVolume, 0.01f);
            Assert.IsTrue(doctor.Scan().IsHealthy);

            // Case 3: Boundary at 0.35 must be healthy
            devices.SetMasterVolume("{mic}", 0.35f);
            Assert.IsTrue(doctor.Scan().IsHealthy, "Mic at exactly 35% must not be flagged");
        }

        private void Test_AudioDoctor_MicRestore_HonorsMicLockLevelPercent()
        {
            var devices = new MockAudioDeviceService();
            devices.AddDevice(Render("{spk}", "Desk Speakers", volume: 0.60f, isDefaultConsole: true, isDefaultComms: true));
            devices.AddDevice(Capture("{mic}", "Shure MV7", volume: 0.15f, muted: false, isDefaultConsole: true, isDefaultComms: true));
            var settings = new AppSettings();
            settings.Devices.MicLockEnabled = true;
            settings.Devices.MicLockLevelPercent = 88;

            var doctor = new AudioDoctorService(deviceService: devices, getSettings: () => settings);
            var issue = doctor.Scan().Issues.Single(i => i.Kind == AudioDoctorIssueKind.MicMutedOrTooLow);
            Assert.IsTrue(doctor.FixIssue(issue).Fixed);
            Assert.AreApproximatelyEqual(0.88f, devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)!.MasterVolume, 0.01f);
        }

        private void Test_AudioDoctor_DetectsAndFixes_HeadphoneVolumeUnsafe()
        {
            var devices = new MockAudioDeviceService();
            devices.AddDevice(Render("{hp}", "Sony Headphones", volume: 0.94f, isDefaultConsole: true, isDefaultComms: true));
            devices.AddDevice(Capture("{mic}", "USB Mic", volume: 0.80f, isDefaultConsole: true, isDefaultComms: true));

            var settings = new AppSettings();
            settings.HearingSafety.EnableMaxVolumeCap = false;
            int saves = 0;

            var doctor = new AudioDoctorService(
                deviceService: devices,
                getSettings: () => settings,
                saveSettings: () => saves++);

            var issue = doctor.Scan().Issues.Single(i => i.Kind == AudioDoctorIssueKind.HeadphoneVolumeUnsafe);
            Assert.AreEqual(AudioDoctorSeverity.Warning, issue.Severity);

            Assert.IsTrue(doctor.FixIssue(issue).Fixed);
            Assert.AreApproximatelyEqual(0.80f, devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)!.MasterVolume, 0.01f, "Unsafe headphones must clamp to 80%");
            Assert.IsTrue(settings.HearingSafety.EnableMaxVolumeCap, "Hearing Safety cap must be enabled");
            Assert.AreEqual(85, settings.HearingSafety.MaxVolumeCapPercent, "Hearing Safety cap must be set to 85%");
            Assert.IsTrue(saves >= 1);
            Assert.IsTrue(doctor.Scan().IsHealthy, "Re-scan must be healthy after enabling safe cap");
            Assert.IsFalse(doctor.FixIssue(issue).Fixed, "Second FixIssue must be idempotent");

            // Non-headphone speakers above 85% must NOT be flagged
            var spkDevices = new MockAudioDeviceService();
            spkDevices.AddDevice(Render("{spk}", "Realtek Desk Speakers", volume: 0.95f, isDefaultConsole: true, isDefaultComms: true));
            var spkDoctor = new AudioDoctorService(deviceService: spkDevices, getSettings: () => new AppSettings());
            Assert.IsTrue(spkDoctor.Scan().IsHealthy, "Desk speakers above 85% must not trigger headphone volume warning");
        }

        private void Test_AudioDoctor_DetectsAndFixes_DefaultRolesDesynced()
        {
            var devices = new MockAudioDeviceService();
            devices.AddDevice(Render("{spk}", "Desk Speakers", volume: 0.60f, isDefaultConsole: true, isDefaultComms: false));
            devices.AddDevice(Render("{other}", "Studio Monitors", volume: 0.60f, isDefaultConsole: false, isDefaultComms: true));

            var doctor = new AudioDoctorService(deviceService: devices, getSettings: () => new AppSettings());
            var issue = doctor.Scan().Issues.Single(i => i.Kind == AudioDoctorIssueKind.DefaultRolesDesynced);
            Assert.AreEqual(AudioDoctorSeverity.Info, issue.Severity);

            var fix = doctor.FixIssue(issue);
            Assert.IsTrue(fix.Fixed);
            Assert.AreEqual("{spk}", devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id);
            Assert.AreEqual("{spk}", devices.GetDefaultDevice(EDataFlow.eRender, ERole.eCommunications)?.Id);
            Assert.IsTrue(doctor.Scan().IsHealthy);
            Assert.IsFalse(doctor.FixIssue(issue).Fixed, "Second FixIssue must be idempotent");
        }

        private void Test_AudioDoctor_FixAll_MultipleIssuesAndIdempotency()
        {
            var devices = new MockAudioDeviceService();
            devices.AddDevice(Render("{hdmi}", "NVIDIA High Definition Audio", volume: 0.60f, isDefaultConsole: true, isDefaultComms: false));
            devices.AddDevice(Render("{hp}", "WH-1000XM5 Headphones", volume: 0.95f, isDefaultConsole: false, isDefaultComms: true, isBluetooth: true));
            devices.AddDevice(Capture("{bt-mic}", "WH-1000XM5 Hands-Free AG Audio", volume: 0.10f, muted: true, isDefaultConsole: true, isDefaultComms: true, isBluetooth: true));
            devices.AddDevice(Capture("{usb-mic}", "Blue Yeti USB Mic", volume: 0.80f));

            var settings = new AppSettings();
            settings.SoundLab.BluetoothStereoGuardEnabled = false;
            settings.General.EnableBluetoothHfpMitigation = false;
            settings.General.PreventAutoHijack = false;
            settings.HearingSafety.EnableMaxVolumeCap = false;

            var doctor = new AudioDoctorService(deviceService: devices, getSettings: () => settings);
            var report = doctor.Scan();
            Assert.IsTrue(report.Issues.Count >= 4, $"Expected at least 4 simultaneous issues, found {report.Issues.Count}");

            var results = doctor.FixAll(report);
            Assert.AreEqual(report.Issues.Count, results.Count, "FixAll must return one result per reported issue");
            Assert.IsTrue(results.Any(r => r.Fixed), "FixAll must fix detected issues");

            var after = doctor.Scan();
            // Switching off HDMI to Bluetooth headphones (>85% with cap disabled) can surface HeadphoneVolumeUnsafe
            // once the real headphone becomes default; a second pass clears any newly exposed issue.
            if (!after.IsHealthy)
            {
                var pass2 = doctor.FixAll(after);
                Assert.IsTrue(pass2.All(r => r.Fixed));
                after = doctor.Scan();
            }

            Assert.IsTrue(after.IsHealthy, $"System must be healthy after FixAll, remaining: {string.Join(", ", after.Issues.Select(i => i.Kind))}");
            Assert.AreEqual(0, doctor.FixAll(after).Count, "FixAll on healthy report must return empty list");
        }

        private void Test_Rebalance_PerAppOutputRouting_IsFree_WhileProFeaturesRemainGated()
        {
            var free = new MockLicenseService(LicenseStatus.Free);
            var pro = new MockLicenseService(LicenseStatus.ProLifetime);

            Assert.IsTrue(Enum.IsDefined(typeof(FreeFeature), FreeFeature.PerAppOutputRouting));
            Assert.IsTrue(ProFeatureGating.AllFreeFeatures.Contains(FreeFeature.PerAppOutputRouting));
            Assert.IsTrue(ProFeatureGating.HasAccess(free, FreeFeature.PerAppOutputRouting));
            Assert.IsTrue(ProFeatureGating.HasAccess(free, ProFeature.PerAppOutputRouting));
            Assert.IsTrue(ProFeatureGating.HasAccess(free, ProFeature.PerAppMixer));
            Assert.IsTrue(ProFeatureGating.HasAccess(null, ProFeature.PerAppOutputRouting));
            Assert.IsTrue(ProFeatureGating.HasAccess(null, ProFeature.PerAppMixer));

            // Pro pillars MUST remain gated on Free and open on Pro
            ProFeature[] gatedProFeatures =
            [
                ProFeature.AutoSwitchRules,
                ProFeature.AutoSwitchProfiles,
                ProFeature.CallAutoDucking,
                ProFeature.ChatMix,
                ProFeature.PreferredDevicePriority,
                ProFeature.SoundscapeStudio,
                ProFeature.AudioScenesAndSoundboard,
                ProFeature.DeskVisuals,
                ProFeature.AudioStudio,
                ProFeature.SoundLabCompressor
            ];

            foreach (var pf in gatedProFeatures)
            {
                Assert.IsFalse(ProFeatureGating.HasAccess(free, pf), $"ProFeature.{pf} must remain gated on Free");
                Assert.IsTrue(ProFeatureGating.HasAccess(pro, pf), $"ProFeature.{pf} must be unlocked on Pro");
            }
        }

        private void Test_Rebalance_AudioRoutingService_RouteAndPersist_WorksOnFreeTier()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_v55_routing_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsMgr = new SettingsManager(tempDir);
                var freeLicense = new MockLicenseService(LicenseStatus.Free);
                var wrapper = new MockAudioPolicyConfigWrapper();
                var sessions = new MockAudioSessionService();
                var devices = new MockAudioDeviceService();
                var tree = new MockProcessTreeProvider();

                devices.AddDevice(Render("{spk}", "Desk Speakers", isDefaultConsole: true, isDefaultComms: true));
                devices.AddDevice(Render("{hp}", "Headphones"));
                sessions.AddSession("spotify", 4242, "spotify.exe");

                using (var routing = new AudioRoutingService(wrapper, sessions, devices, tree, settingsMgr, freeLicense))
                {
                    routing.RouteProcess("spotify", "{hp}", persist: true);
                    Assert.AreEqual("{hp}", wrapper.GetPersistedDefaultAudioEndpoint(4242, ERole.eMultimedia), "RouteProcess must apply on Free tier");
                    Assert.AreEqual("{hp}", routing.GetProcessRoute("spotify"));
                }

                // Verify persisted per-app route reloads cleanly on Free tier
                var reloadedSettings = new SettingsManager(tempDir);
                using (var reloadedRouting = new AudioRoutingService(wrapper, sessions, devices, tree, reloadedSettings, freeLicense))
                {
                    Assert.AreEqual("{hp}", reloadedRouting.GetProcessRoute("spotify"), "Persisted per-app route must reload on Free tier");
                    reloadedRouting.UnrouteProcess("spotify", persist: true);
                    Assert.IsNull(reloadedRouting.GetProcessRoute("spotify"));
                }
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }
}
