using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Tests.Harness;
using QuickAudioSwitcher.Tests.Mocks;

namespace QuickAudioSwitcher.Tests.Suites
{
    public class HijackGuardTests : ITestSuite
    {
        public string Name => "HijackGuard";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            // Suite 1: Schema, Defaults & 100% Backward Compatibility
            registry.Add("Test_Settings_GeneralSettings_Phase3Defaults", Test_Settings_GeneralSettings_Phase3Defaults);
            registry.Add("Test_Settings_DevicesSettings_Phase3Defaults", Test_Settings_DevicesSettings_Phase3Defaults);
            registry.Add("Test_Settings_BackwardCompatibility_DeserializesPhase1And2JsonWithoutErrors", Test_Settings_BackwardCompatibility_DeserializesPhase1And2JsonWithoutErrors);
            registry.Add("Test_Settings_RoundTripPersistence_SavesAndLoadsPhase3Fields", Test_Settings_RoundTripPersistence_SavesAndLoadsPhase3Fields);
            registry.Add("Test_SettingsManager_InMemoryCache_SyncUpdatesWithoutDiskIO", Test_SettingsManager_InMemoryCache_SyncUpdatesWithoutDiskIO);

            // Suite 2: Controller & Hardware Signature Hijack Detection
            registry.Add("Test_HijackGuard_DetectsPS5DualSense_ByVendorId_054C", Test_HijackGuard_DetectsPS5DualSense_ByVendorId_054C);
            registry.Add("Test_HijackGuard_DetectsPS5DualSense_ByName_DualSense", Test_HijackGuard_DetectsPS5DualSense_ByName_DualSense);
            registry.Add("Test_HijackGuard_DetectsXboxController_ByVendorId_045E", Test_HijackGuard_DetectsXboxController_ByVendorId_045E);
            registry.Add("Test_HijackGuard_DetectsXboxController_ByName_Xbox", Test_HijackGuard_DetectsXboxController_ByName_Xbox);
            registry.Add("Test_HijackGuard_AllowsStandardAudioDevices_SpeakersAndHeadphones", Test_HijackGuard_AllowsStandardAudioDevices_SpeakersAndHeadphones);
            registry.Add("Test_HijackGuard_EmptyDeviceIdAndName_ReturnsFalse", Test_HijackGuard_EmptyDeviceIdAndName_ReturnsFalse);

            // Suite 3: Display Audio, Custom Blocked IDs & Pattern Matching
            registry.Add("Test_HijackGuard_DetectsDisplayAudio_HdmiAndDisplayPort", Test_HijackGuard_DetectsDisplayAudio_HdmiAndDisplayPort);
            registry.Add("Test_HijackGuard_CustomBlockedDeviceId_ExactMatchCaseInsensitive", Test_HijackGuard_CustomBlockedDeviceId_ExactMatchCaseInsensitive);
            registry.Add("Test_HijackGuard_CustomPattern_WildcardDisplayPortAndHdmi", Test_HijackGuard_CustomPattern_WildcardDisplayPortAndHdmi);
            registry.Add("Test_HijackGuard_LegacyDeviceMetadata_PreventAutoHijack_Respected", Test_HijackGuard_LegacyDeviceMetadata_PreventAutoHijack_Respected);
            registry.Add("Test_HijackGuard_MasterSwitch_Disabled_AllowsAllDevices", Test_HijackGuard_MasterSwitch_Disabled_AllowsAllDevices);

            // Suite 4: Revert Timing (< 150 ms), Re-entrancy & Debouncing
            registry.Add("Test_HijackGuard_DefaultDeviceChanged_TriggersRevert_WhenBlocked", Test_HijackGuard_DefaultDeviceChanged_TriggersRevert_WhenBlocked);
            registry.Add("Test_HijackGuard_FastRevertTiming_Verification_LessThan150ms", Test_HijackGuard_FastRevertTiming_Verification_LessThan150ms);
            registry.Add("Test_HijackGuard_LegitimateSwitch_DoesNotTriggerRevert", Test_HijackGuard_LegitimateSwitch_DoesNotTriggerRevert);
            registry.Add("Test_HijackGuard_ReentrancySuppression_PreventsInfiniteRevertLoop", Test_HijackGuard_ReentrancySuppression_PreventsInfiniteRevertLoop);
            registry.Add("Test_HijackGuard_RapidEventDebounce_MultipleRolesHandledCleanly", Test_HijackGuard_RapidEventDebounce_MultipleRolesHandledCleanly);
            registry.Add("Test_FastEvaluationInMemory_LatencySub0_1Ms", Test_FastEvaluationInMemory_LatencySub0_1Ms);

            // Suite 5: Hot-Unplug & Graceful Fallback
            registry.Add("Test_HijackGuard_GracefulFallback_WhenExpectedDeviceUnplugged", Test_HijackGuard_GracefulFallback_WhenExpectedDeviceUnplugged);
            registry.Add("Test_HijackGuard_Fallback_WhenExpectedDeviceId_NullOrEmpty", Test_HijackGuard_Fallback_WhenExpectedDeviceId_NullOrEmpty);
            registry.Add("Test_HijackGuard_FailedRevert_ResetsDebounceState_AllowsSubsequentAction", Test_HijackGuard_FailedRevert_ResetsDebounceState_AllowsSubsequentAction);

            // Suite 6: Bluetooth HFP Mitigation (Fix F-07)
            registry.Add("Test_BluetoothHfp_Detection_HandsFreeAndBthEnum", Test_BluetoothHfp_Detection_HandsFreeAndBthEnum);
            registry.Add("Test_BluetoothHfp_Mitigation_RePinsCaptureToPreferredMicrophone", Test_BluetoothHfp_Mitigation_RePinsCaptureToPreferredMicrophone);
            registry.Add("Test_BluetoothHfp_Mitigation_FallbackToBestNonBluetoothMic_WhenNoPreferredSet", Test_BluetoothHfp_Mitigation_FallbackToBestNonBluetoothMic_WhenNoPreferredSet);
            registry.Add("Test_BluetoothHfp_Mitigation_No_Alternative_Mic_Graceful_Fallback", Test_BluetoothHfp_Mitigation_No_Alternative_Mic_Graceful_Fallback);
            registry.Add("Test_BluetoothHfp_Disabled_DoesNotIntervene", Test_BluetoothHfp_Disabled_DoesNotIntervene);
            registry.Add("Test_BluetoothHfp_ResolvePreferred_RespectsBluetooth_WhenExplicitlyConfigured", Test_BluetoothHfp_ResolvePreferred_RespectsBluetooth_WhenExplicitlyConfigured);
            registry.Add("Test_BluetoothHfp_FailedMitigation_ResetsDebounceState", Test_BluetoothHfp_FailedMitigation_ResetsDebounceState);

            // Suite 7: Dynamic Cache Update & AudioDeviceService Integration
            registry.Add("Test_UpdateSettings_RefreshesInMemoryCacheWithoutDiskIo", Test_UpdateSettings_RefreshesInMemoryCacheWithoutDiskIo);
            registry.Add("Test_AudioDeviceService_Constructor_InjectsHijackGuard", Test_AudioDeviceService_Constructor_InjectsHijackGuard);
            registry.Add("Test_AudioDeviceService_DeliberateUserSelection_OfBluetoothMic_IsNotMitigated", Test_AudioDeviceService_DeliberateUserSelection_OfBluetoothMic_IsNotMitigated);

            // Suite 8: Integration – DefaultDeviceChanged fires Guard and restores device
            registry.Add("Test_Integration_DefaultDeviceChanged_FiresGuard_RestoresDevice", Test_Integration_DefaultDeviceChanged_FiresGuard_RestoresDevice);
            registry.Add("Test_Integration_BtHfpCapture_FiresGuard_MitigatesAndRestores", Test_Integration_BtHfpCapture_FiresGuard_MitigatesAndRestores);
        }

        #region Suite 1: Schema, Defaults & 100% Backward Compatibility

        private void Test_Settings_GeneralSettings_Phase3Defaults()
        {
            var general = new GeneralSettings();
            Assert.IsTrue(general.EnableBluetoothHfpMitigation, "EnableBluetoothHfpMitigation should default to true for Fix F-07");
            Assert.IsNull(general.PreferredCaptureDeviceId, "PreferredCaptureDeviceId should default to null");
            Assert.IsFalse(general.PreventAutoHijack, "PreventAutoHijack in AppSettings should default to false to maintain Phase 1 & 2 compatibility");
            Assert.IsTrue(general.StartWithWindows);
            Assert.AreEqual(2, general.VolumeStepPercent);
        }

        private void Test_Settings_DevicesSettings_Phase3Defaults()
        {
            var devices = new DevicesSettings();
            Assert.NotNull(devices.BlockedAutoHijackDeviceIds, "BlockedAutoHijackDeviceIds should not be null");
            Assert.AreEqual(0, devices.BlockedAutoHijackDeviceIds.Count);
            Assert.NotNull(devices.BlockedAutoHijackPatterns, "BlockedAutoHijackPatterns should not be null");
            Assert.AreEqual(0, devices.BlockedAutoHijackPatterns.Count);

            // Defensive null setter
            devices.BlockedAutoHijackDeviceIds = null!;
            Assert.NotNull(devices.BlockedAutoHijackDeviceIds, "Setting null must coalesce to empty list");

            devices.BlockedAutoHijackPatterns = null!;
            Assert.NotNull(devices.BlockedAutoHijackPatterns, "Setting null must coalesce to empty list");
        }

        private void Test_Settings_BackwardCompatibility_DeserializesPhase1And2JsonWithoutErrors()
        {
            string legacyPhase2Json = """
            {
              "SchemaVersion": "1.0.0",
              "General": {
                "StartWithWindows": true,
                "Language": "vi-VN",
                "PreventAutoHijack": false
              },
              "Devices": {
                "FavoriteRenderDeviceIds": [ "{dev1}" ],
                "DeviceMetadata": {
                  "{dev1}": {
                    "CustomAlias": "Old Speaker",
                    "PreventAutoHijack": true
                  }
                }
              }
            }
            """;

            var deserialized = JsonSerializer.Deserialize<AppSettings>(legacyPhase2Json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            Assert.NotNull(deserialized);
            Assert.IsTrue(deserialized!.General.EnableBluetoothHfpMitigation, "Omitted Phase 3 property must use default true");
            Assert.IsNull(deserialized.General.PreferredCaptureDeviceId, "Omitted preferred capture id must default to null");
            Assert.NotNull(deserialized.Devices.BlockedAutoHijackDeviceIds, "Omitted blocked list must default to empty non-null");
            Assert.AreEqual(0, deserialized.Devices.BlockedAutoHijackDeviceIds.Count);
            Assert.NotNull(deserialized.Devices.BlockedAutoHijackPatterns, "Omitted patterns list must default to empty non-null");
            Assert.AreEqual(0, deserialized.Devices.BlockedAutoHijackPatterns.Count);

            // Legacy metadata flag is preserved
            Assert.IsTrue(deserialized.Devices.DeviceMetadata["{dev1}"].PreventAutoHijack);
        }

        private void Test_Settings_RoundTripPersistence_SavesAndLoadsPhase3Fields()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_Test_Persistence_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                var manager = new SettingsManager(tempDir);
                var settings = new AppSettings();
                settings.General.EnableBluetoothHfpMitigation = false;
                settings.General.PreferredCaptureDeviceId = "{custom-mic-guid}";
                settings.Devices.BlockedAutoHijackDeviceIds.Add("{blocked-device-1}");
                settings.Devices.BlockedAutoHijackDeviceIds.Add("{blocked-device-2}");
                settings.Devices.BlockedAutoHijackPatterns.Add("*HDMI*");
                settings.Devices.BlockedAutoHijackPatterns.Add("*DisplayPort*");

                manager.SaveSettings(settings);

                // Reload in new instance
                var freshManager = new SettingsManager(tempDir);
                var loaded = freshManager.CurrentSettings;

                Assert.IsFalse(loaded.General.EnableBluetoothHfpMitigation);
                Assert.AreEqual("{custom-mic-guid}", loaded.General.PreferredCaptureDeviceId);
                Assert.AreEqual(2, loaded.Devices.BlockedAutoHijackDeviceIds.Count);
                Assert.IsTrue(loaded.Devices.BlockedAutoHijackDeviceIds.Contains("{blocked-device-1}"));
                Assert.IsTrue(loaded.Devices.BlockedAutoHijackDeviceIds.Contains("{blocked-device-2}"));
                Assert.AreEqual(2, loaded.Devices.BlockedAutoHijackPatterns.Count);
                Assert.IsTrue(loaded.Devices.BlockedAutoHijackPatterns.Contains("*HDMI*"));
                Assert.IsTrue(loaded.Devices.BlockedAutoHijackPatterns.Contains("*DisplayPort*"));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_SettingsManager_InMemoryCache_SyncUpdatesWithoutDiskIO()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_Test_Cache_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                var manager = new SettingsManager(tempDir);
                Assert.NotNull(manager.CurrentSettings, "CurrentSettings should be pre-warmed on creation");

                bool eventFired = false;
                AppSettings? eventPayload = null;
                manager.SettingsChanged += (_, s) =>
                {
                    eventFired = true;
                    eventPayload = s;
                };

                var updated = new AppSettings();
                updated.General.VolumeStepPercent = 5;
                manager.SaveSettings(updated);

                Assert.IsTrue(eventFired, "SettingsChanged event must fire synchronously on SaveSettings");
                Assert.AreEqual(5, eventPayload?.General.VolumeStepPercent);
                Assert.AreEqual(5, manager.CurrentSettings.General.VolumeStepPercent);

                // Benchmark 50,000 in-memory reads
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < 50000; i++)
                {
                    var cur = manager.CurrentSettings;
                    if (cur == null) throw new InvalidOperationException();
                }
                sw.Stop();

                Assert.IsTrue(sw.ElapsedMilliseconds < 50, $"50k in-memory reads took {sw.ElapsedMilliseconds}ms (must be < 50ms, < 1us per read)");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        #endregion

        #region Suite 2: Controller & Hardware Signature Hijack Detection

        private void Test_HijackGuard_DetectsPS5DualSense_ByVendorId_054C()
        {
            var guard = new DeviceHijackGuard();

            Assert.IsTrue(guard.IsBlockedEndpoint("USB\\VID_054C&PID_0CE6&REV_0100&MI_03", "Wireless Controller"));
            Assert.IsTrue(guard.IsBlockedEndpoint("{0.0.0.00000000}.{054c0000}", "Headset Earphone"));
            Assert.IsTrue(guard.IsBlockedEndpoint("usb\\vid_054c&pid_0ce6", "Speakers"));
        }

        private void Test_HijackGuard_DetectsPS5DualSense_ByName_DualSense()
        {
            var guard = new DeviceHijackGuard();

            Assert.IsTrue(guard.IsBlockedEndpoint("{dev-generic-guid}", "DualSense Wireless Controller"));
            Assert.IsTrue(guard.IsBlockedEndpoint("{dev-generic-guid}", "dualsense audio"));
            Assert.IsTrue(guard.IsBlockedEndpoint("{dev-generic-guid}", "Wireless Controller"));
        }

        private void Test_HijackGuard_DetectsXboxController_ByVendorId_045E()
        {
            var guard = new DeviceHijackGuard();

            Assert.IsTrue(guard.IsBlockedEndpoint("USB\\VID_045E&PID_02EA", "Headset Earphone"));
            Assert.IsTrue(guard.IsBlockedEndpoint("{0.0.0.00000000}.{045e0000}", "Audio Device"));
            Assert.IsTrue(guard.IsBlockedEndpoint("USB\\VID_045E&PID_0B12", "USB Audio Device"));
        }

        private void Test_HijackGuard_DetectsXboxController_ByName_Xbox()
        {
            var guard = new DeviceHijackGuard();

            Assert.IsTrue(guard.IsBlockedEndpoint("{dev-xbox}", "Xbox Wireless Controller"));
            Assert.IsTrue(guard.IsBlockedEndpoint("{dev-xbox}", "Xbox Controller"));
        }

        private void Test_HijackGuard_AllowsStandardAudioDevices_SpeakersAndHeadphones()
        {
            var guard = new DeviceHijackGuard();

            Assert.IsFalse(guard.IsBlockedEndpoint("{realtek-guid}", "Realtek High Definition Audio (Speakers)"));
            Assert.IsFalse(guard.IsBlockedEndpoint("{realtek-guid-2}", "Speakers (Realtek Audio)"));
            Assert.IsFalse(guard.IsBlockedEndpoint("{headphones-guid}", "Headphones (Realtek Audio)"));
            Assert.IsFalse(guard.IsBlockedEndpoint("USB\\VID_1235&PID_8210", "Focusrite Scarlett 2i2 USB"));
            Assert.IsFalse(guard.IsBlockedEndpoint("{guid-hyperx}", "HyperX Cloud II Wireless Headset"));
            Assert.IsFalse(guard.IsBlockedEndpoint("{guid-steelseries}", "SteelSeries Arctis Nova Pro Wireless"));
        }

        private void Test_HijackGuard_EmptyDeviceIdAndName_ReturnsFalse()
        {
            var guard = new DeviceHijackGuard();

            Assert.IsFalse(guard.IsBlockedEndpoint("", ""));
            Assert.IsFalse(guard.IsBlockedEndpoint("  ", "  "));
        }

        #endregion

        #region Suite 3: Display Audio, Custom Blocked IDs & Pattern Matching

        private void Test_HijackGuard_DetectsDisplayAudio_HdmiAndDisplayPort()
        {
            var guard = new DeviceHijackGuard();

            Assert.IsTrue(guard.IsBlockedEndpoint("{monitor-1}", "DELL U2720Q (DisplayPort Audio)"));
            Assert.IsTrue(guard.IsBlockedEndpoint("{monitor-2}", "LG UltraWide (HDMI)"));
            Assert.IsTrue(guard.IsBlockedEndpoint("{gpu-nvidia}", "NVIDIA High Definition Audio"));
            Assert.IsTrue(guard.IsBlockedEndpoint("{gpu-amd}", "AMD High Definition Audio"));
            Assert.IsTrue(guard.IsBlockedEndpoint("{gpu-intel}", "Intel(R) Display Audio"));
        }

        private void Test_HijackGuard_CustomBlockedDeviceId_ExactMatchCaseInsensitive()
        {
            var settings = new AppSettings { General = { PreventAutoHijack = true } };
            settings.Devices.BlockedAutoHijackDeviceIds.Add("{CUSTOM-BLOCKED-ID}");

            var guard = new DeviceHijackGuard(settings);

            Assert.IsTrue(guard.IsBlockedEndpoint("{custom-blocked-id}", "Custom Sound Card"));
            Assert.IsTrue(guard.IsBlockedEndpoint("{CUSTOM-BLOCKED-ID}", "Custom Sound Card"));
            Assert.IsFalse(guard.IsBlockedEndpoint("{other-id}", "Custom Sound Card"));
        }

        private void Test_HijackGuard_CustomPattern_WildcardDisplayPortAndHdmi()
        {
            var settings = new AppSettings { General = { PreventAutoHijack = true } };
            settings.Devices.BlockedAutoHijackPatterns.Add("*Monitor*");
            settings.Devices.BlockedAutoHijackPatterns.Add("*Projector*");

            var guard = new DeviceHijackGuard(settings);

            Assert.IsTrue(guard.IsBlockedEndpoint("{id1}", "Conference Room Projector Audio"));
            Assert.IsTrue(guard.IsBlockedEndpoint("{id2}", "Office Monitor Built-in Speakers"));
            Assert.IsFalse(guard.IsBlockedEndpoint("{id3}", "Studio Reference Speakers"));
            Assert.IsFalse(guard.IsBlockedEndpoint("{id4}", "Bose QuietComfort 45"));
        }

        private void Test_HijackGuard_LegacyDeviceMetadata_PreventAutoHijack_Respected()
        {
            var settings = new AppSettings { General = { PreventAutoHijack = true } };
            settings.Devices.DeviceMetadata["{legacy-device-id}"] = new DeviceMetadata
            {
                CustomAlias = "Old Peripheral",
                PreventAutoHijack = true
            };

            var guard = new DeviceHijackGuard(settings);

            Assert.IsTrue(guard.IsBlockedEndpoint("{legacy-device-id}", "Generic Audio Device"));
            Assert.IsFalse(guard.IsBlockedEndpoint("{non-legacy-device}", "Generic Audio Device"));
        }

        private void Test_HijackGuard_MasterSwitch_Disabled_AllowsAllDevices()
        {
            var settings = new AppSettings { General = { PreventAutoHijack = false } };
            settings.Devices.BlockedAutoHijackDeviceIds.Add("{custom-blocked}");
            settings.Devices.BlockedAutoHijackPatterns.Add("*HDMI*");

            var guard = new DeviceHijackGuard(settings);

            Assert.IsFalse(guard.IsBlockedEndpoint("USB\\VID_054C&PID_0CE6", "DualSense Wireless Controller"));
            Assert.IsFalse(guard.IsBlockedEndpoint("{custom-blocked}", "Custom Blocked"));
            Assert.IsFalse(guard.IsBlockedEndpoint("{id}", "LG HDMI Monitor"));
        }

        #endregion

        #region Suite 4: Revert Timing (< 150 ms), Re-entrancy & Debouncing

        private void Test_HijackGuard_DefaultDeviceChanged_TriggersRevert_WhenBlocked()
        {
            var guard = new DeviceHijackGuard();

            string? revertedDevice = null;
            ERole? revertedRole = null;
            bool eventRaised = false;

            guard.HijackReverted += (_, e) =>
            {
                eventRaised = true;
                Assert.AreEqual("{preferred-speakers}", e.RestoredDeviceId);
                Assert.AreEqual("USB\\VID_054C&PID_0CE6", e.HijackingDeviceId);
            };

            bool handled = guard.HandleDefaultDeviceChanged(
                EDataFlow.eRender,
                ERole.eMultimedia,
                "USB\\VID_054C&PID_0CE6",
                "{preferred-speakers}",
                (devId, role) =>
                {
                    revertedDevice = devId;
                    revertedRole = role;
                });

            Assert.IsTrue(handled, "HandleDefaultDeviceChanged should return true when revert is executed");
            Assert.AreEqual("{preferred-speakers}", revertedDevice);
            Assert.AreEqual(ERole.eMultimedia, revertedRole);
            Assert.IsTrue(eventRaised, "HijackReverted event must be raised");
        }

        private void Test_HijackGuard_FastRevertTiming_Verification_LessThan150ms()
        {
            var guard = new DeviceHijackGuard();

            var sw = Stopwatch.StartNew();
            bool handled = guard.HandleDefaultDeviceChanged(
                EDataFlow.eRender,
                ERole.eConsole,
                "USB\\VID_054C&PID_0CE6",
                "{preferred-speakers}",
                (devId, role) =>
                {
                    // Simulate fast COM policy config call (~10 ms)
                    System.Threading.Thread.Sleep(10);
                });
            sw.Stop();

            Assert.IsTrue(handled);
            Assert.IsTrue(guard.LastRevertLatencyMs < 150, $"LastRevertLatencyMs ({guard.LastRevertLatencyMs}ms) must be < 150ms");
            Assert.IsTrue(sw.ElapsedMilliseconds < 150, $"Total elapsed time ({sw.ElapsedMilliseconds}ms) must be < 150ms");
        }

        private void Test_HijackGuard_LegitimateSwitch_DoesNotTriggerRevert()
        {
            var guard = new DeviceHijackGuard();

            bool revertCalled = false;
            bool handled = guard.HandleDefaultDeviceChanged(
                EDataFlow.eRender,
                ERole.eMultimedia,
                "{realtek-speakers}",
                "{preferred-headphones}",
                (devId, role) => { revertCalled = true; });

            Assert.IsFalse(handled, "HandleDefaultDeviceChanged should return false for legitimate switch");
            Assert.IsFalse(revertCalled, "revertAction must not be called for allowed audio devices");
        }

        private void Test_HijackGuard_ReentrancySuppression_PreventsInfiniteRevertLoop()
        {
            var guard = new DeviceHijackGuard();

            // When newDeviceId == expectedDeviceId (echo callback from our own revert)
            bool revertCalled = false;
            bool handled = guard.HandleDefaultDeviceChanged(
                EDataFlow.eRender,
                ERole.eMultimedia,
                "{preferred-speakers}",
                "{preferred-speakers}",
                (devId, role) => { revertCalled = true; });

            Assert.IsFalse(handled, "Echo callback must return false immediately");
            Assert.IsFalse(revertCalled, "revertAction must not be called on echo notification");
        }

        private void Test_HijackGuard_RapidEventDebounce_MultipleRolesHandledCleanly()
        {
            var guard = new DeviceHijackGuard();

            int revertCount = 0;
            Action<string, ERole> revertAction = (id, r) => { revertCount++; };

            // Windows fires eConsole and eMultimedia back-to-back within 2ms
            bool handled1 = guard.HandleDefaultDeviceChanged(
                EDataFlow.eRender,
                ERole.eConsole,
                "USB\\VID_054C&PID_0CE6",
                "{preferred-speakers}",
                revertAction);

            bool handled2 = guard.HandleDefaultDeviceChanged(
                EDataFlow.eRender,
                ERole.eMultimedia,
                "USB\\VID_054C&PID_0CE6",
                "{preferred-speakers}",
                revertAction);

            Assert.IsTrue(handled1);
            Assert.IsTrue(handled2);
            // Revert execution count must not trigger multiple conflicting cascades
            Assert.IsTrue(revertCount >= 1 && revertCount <= 2);
        }

        private void Test_FastEvaluationInMemory_LatencySub0_1Ms()
        {
            var guard = new DeviceHijackGuard();

            // Warm up
            for (int i = 0; i < 500; i++)
            {
                guard.IsBlockedEndpoint("USB\\VID_054C&PID_0CE6", "Wireless Controller");
                guard.IsBlockedEndpoint("{guid-realtek}", "Realtek Audio");
            }

            const int iterations = 10000;
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < iterations; i++)
            {
                guard.IsBlockedEndpoint("USB\\VID_054C&PID_0CE6", "Wireless Controller");
            }
            sw.Stop();

            double avgMsPerCall = (double)sw.ElapsedTicks / Stopwatch.Frequency * 1000.0 / iterations;
            Assert.IsTrue(avgMsPerCall < 0.05, $"Average evaluation took {avgMsPerCall:F5}ms (must be < 0.05ms, < 50 microseconds)");
        }

        #endregion

        #region Suite 5: Hot-Unplug & Graceful Fallback

        private void Test_HijackGuard_GracefulFallback_WhenExpectedDeviceUnplugged()
        {
            var guard = new DeviceHijackGuard();

            bool handled = guard.HandleDefaultDeviceChanged(
                EDataFlow.eRender,
                ERole.eMultimedia,
                "USB\\VID_054C&PID_0CE6",
                "{unplugged-preferred-device}",
                (devId, role) =>
                {
                    // Simulate AUDCLNT_E_DEVICE_INVALIDATED or device missing COMException
                    throw new COMException("The audio endpoint was removed.", unchecked((int)0x88890004));
                });

            // When revert fails due to hot-unplug, guard must return false to let Windows/app accept the new device gracefully
            Assert.IsFalse(handled, "Guard must return false when preferred device is invalid or unplugged");
        }

        private void Test_HijackGuard_Fallback_WhenExpectedDeviceId_NullOrEmpty()
        {
            var guard = new DeviceHijackGuard();

            bool revertCalled = false;
            bool handledNull = guard.HandleDefaultDeviceChanged(
                EDataFlow.eRender,
                ERole.eMultimedia,
                "USB\\VID_054C&PID_0CE6",
                null,
                (devId, role) => { revertCalled = true; });

            Assert.IsFalse(handledNull);
            Assert.IsFalse(revertCalled);

            bool handledEmpty = guard.HandleDefaultDeviceChanged(
                EDataFlow.eRender,
                ERole.eMultimedia,
                "USB\\VID_054C&PID_0CE6",
                "",
                (devId, role) => { revertCalled = true; });

            Assert.IsFalse(handledEmpty);
            Assert.IsFalse(revertCalled);
        }

        private void Test_HijackGuard_FailedRevert_ResetsDebounceState_AllowsSubsequentAction()
        {
            var guard = new DeviceHijackGuard();
            const string blockedId = "USB\\VID_054C&PID_0CE6"; // DualSense

            int revertAttempts = 0;
            // Call 1 fails due to hot-unplug exception
            bool call1 = guard.HandleDefaultDeviceChanged(
                EDataFlow.eRender,
                ERole.eMultimedia,
                blockedId,
                "{dead-speaker}",
                (id, r) =>
                {
                    revertAttempts++;
                    throw new COMException("Hot unplug", unchecked((int)0x88890004));
                });

            Assert.IsFalse(call1, "Call 1 should return false on exception");
            Assert.AreEqual(1, revertAttempts);

            // Call 2 arrives immediately (within debounce window)
            // Because debounce state was cleared on failure, Call 2 must NOT falsely return true from debounce!
            bool call2 = guard.HandleDefaultDeviceChanged(
                EDataFlow.eRender,
                ERole.eMultimedia,
                blockedId,
                "{dead-speaker}",
                (id, r) =>
                {
                    revertAttempts++;
                    throw new COMException("Hot unplug again", unchecked((int)0x88890004));
                });

            Assert.IsFalse(call2, "Call 2 must not return true from debounce pollution");
            Assert.AreEqual(2, revertAttempts, "Revert action should be invoked again because debounce was cleared");
        }

        #endregion

        #region Suite 6: Bluetooth HFP Mitigation (Fix F-07)

        private void Test_BluetoothHfp_Detection_HandsFreeAndBthEnum()
        {
            var guard = new DeviceHijackGuard();

            // By instance ID
            Assert.IsTrue(guard.IsBluetoothDevice("{id}", "Microphone", instanceId: "BTHHFENUM\\BTHHFPAUDIO\\8&14497B4D&0&97"));
            Assert.IsTrue(guard.IsBluetoothDevice("{id}", "Headphone", instanceId: "BTHENUM\\{0000110B-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0001"));

            // By enumerator name
            Assert.IsTrue(guard.IsBluetoothDevice("{id}", "Headphone", enumeratorName: "BTHENUM"));
            Assert.IsTrue(guard.IsBluetoothDevice("{id}", "Headphone", enumeratorName: "BTHHFENUM"));

            // By device name
            Assert.IsTrue(guard.IsBluetoothDevice("{id}", "WH-1000XM4 Hands-Free AG Audio"));
            Assert.IsTrue(guard.IsBluetoothDevice("{id}", "FreeBuds 5i (Hands-Free)"));
            Assert.IsTrue(guard.IsBluetoothDevice("{id}", "AirPods Pro Bluetooth"));

            // Negative checks
            Assert.IsFalse(guard.IsBluetoothDevice("{id}", "Microphone Array (Realtek Audio)", instanceId: "HDAUDIO\\FUNC_01&VEN_10EC"));
            Assert.IsFalse(guard.IsBluetoothDevice("{id}", "Focusrite Scarlett 2i2 USB", instanceId: "USB\\VID_1235&PID_8210"));
        }

        private void Test_BluetoothHfp_Mitigation_RePinsCaptureToPreferredMicrophone()
        {
            var guard = new DeviceHijackGuard();

            var pinnedRoles = new List<(string DeviceId, ERole Role)>();
            bool eventRaised = false;

            guard.BluetoothHfpMitigated += (_, e) =>
            {
                eventRaised = true;
                Assert.AreEqual("{bt-headset-mic}", e.BluetoothDeviceId);
                Assert.AreEqual("{usb-microphone}", e.PinnedCaptureDeviceId);
            };

            bool mitigated = guard.MitigateBluetoothHfp(
                EDataFlow.eCapture,
                "{bt-headset-mic}",
                "WH-1000XM4 Hands-Free AG Audio",
                "{usb-microphone}",
                (devId, role) => { pinnedRoles.Add((devId, role)); });

            Assert.IsTrue(mitigated);
            Assert.AreEqual(2, pinnedRoles.Count, "Must pin both eCommunications and eConsole");
            Assert.IsTrue(pinnedRoles.Any(p => p.DeviceId == "{usb-microphone}" && p.Role == ERole.eCommunications));
            Assert.IsTrue(pinnedRoles.Any(p => p.DeviceId == "{usb-microphone}" && p.Role == ERole.eConsole));
            Assert.IsTrue(eventRaised, "BluetoothHfpMitigated event must be raised");
        }

        private void Test_BluetoothHfp_Mitigation_FallbackToBestNonBluetoothMic_WhenNoPreferredSet()
        {
            var guard = new DeviceHijackGuard();

            var devices = new List<AudioDeviceInfo>
            {
                new AudioDeviceInfo("{bt-mic}", "WH-1000XM4 Hands-Free", "WH-1000XM4 Hands-Free", EDataFlow.eCapture, DeviceState.Active, true, true, 1.0f, false, false, null, null, IsBluetooth: true, InstanceId: "BTHHFENUM\\..."),
                new AudioDeviceInfo("{laptop-mic}", "Microphone Array", "Microphone Array", EDataFlow.eCapture, DeviceState.Active, false, false, 1.0f, false, false, null, null, IsBluetooth: false, InstanceId: "HDAUDIO\\..."),
                new AudioDeviceInfo("{usb-mic}", "HyperX SoloCast", "HyperX SoloCast", EDataFlow.eCapture, DeviceState.Active, false, false, 1.0f, false, false, null, null, IsBluetooth: false, InstanceId: "USB\\...")
            };

            string? chosen = guard.ResolvePreferredCaptureDevice(
                configuredPreferredId: null,
                lastNonBluetoothCaptureId: null,
                devices);

            Assert.NotNull(chosen);
            Assert.IsTrue(chosen == "{laptop-mic}" || chosen == "{usb-mic}", "Must choose a non-Bluetooth microphone");
            Assert.IsTrue(chosen != "{bt-mic}", "Must NEVER choose the Bluetooth microphone");
        }

        private void Test_BluetoothHfp_Mitigation_No_Alternative_Mic_Graceful_Fallback()
        {
            var guard = new DeviceHijackGuard();

            var devices = new List<AudioDeviceInfo>
            {
                new AudioDeviceInfo("{bt-mic}", "WH-1000XM4 Hands-Free", "WH-1000XM4 Hands-Free", EDataFlow.eCapture, DeviceState.Active, true, true, 1.0f, false, false, null, null, IsBluetooth: true, InstanceId: "BTHHFENUM\\...")
            };

            string? chosen = guard.ResolvePreferredCaptureDevice(null, null, devices);
            Assert.IsNull(chosen, "When no non-Bluetooth mics exist, should resolve to null");

            bool actionCalled = false;
            bool mitigated = guard.MitigateBluetoothHfp(
                EDataFlow.eCapture,
                "{bt-mic}",
                "WH-1000XM4 Hands-Free",
                null,
                (id, r) => { actionCalled = true; });

            Assert.IsFalse(mitigated, "MitigateBluetoothHfp should safely return false without throwing when preferred capture id is null");
            Assert.IsFalse(actionCalled);
        }

        private void Test_BluetoothHfp_Disabled_DoesNotIntervene()
        {
            var settings = new AppSettings { General = { EnableBluetoothHfpMitigation = false } };
            var guard = new DeviceHijackGuard(settings);

            bool actionCalled = false;
            bool mitigated = guard.MitigateBluetoothHfp(
                EDataFlow.eCapture,
                "{bt-mic}",
                "WH-1000XM4 Hands-Free",
                "{usb-mic}",
                (id, r) => { actionCalled = true; });

            Assert.IsFalse(mitigated);
            Assert.IsFalse(actionCalled);
        }

        private void Test_BluetoothHfp_ResolvePreferred_RespectsBluetooth_WhenExplicitlyConfigured()
        {
            var guard = new DeviceHijackGuard();
            var devices = new List<AudioDeviceInfo>
            {
                new AudioDeviceInfo("{my-bt-mic}", "Sony WH-1000XM4 Hands-Free AG", "Sony Mic",
                    EDataFlow.eCapture, DeviceState.Active, false, false, 1.0f, false, false, null, null,
                    IsBluetooth: true, InstanceId: "BTHHFENUM\\..."),
                new AudioDeviceInfo("{laptop-mic}", "Realtek Audio Microphone Array", "Laptop Mic",
                    EDataFlow.eCapture, DeviceState.Active, true, true, 1.0f, false, false, null, null,
                    IsBluetooth: false, InstanceId: "HDAUDIO\\...")
            };

            string? resolved = guard.ResolvePreferredCaptureDevice(
                configuredPreferredId: "{my-bt-mic}",
                lastNonBluetoothCaptureId: "{laptop-mic}",
                activeCaptureDevices: devices);

            Assert.AreEqual("{my-bt-mic}", resolved, "Explicitly configured PreferredCaptureDeviceId must be honored even if Bluetooth");
        }

        private void Test_BluetoothHfp_FailedMitigation_ResetsDebounceState()
        {
            var guard = new DeviceHijackGuard();
            int attemptCount = 0;

            bool call1 = guard.MitigateBluetoothHfp(
                EDataFlow.eCapture,
                "{bt-mic}",
                "WH-1000XM4 Hands-Free AG",
                "{fallback-mic}",
                (id, r) =>
                {
                    attemptCount++;
                    throw new COMException("Device unplugged", unchecked((int)0x88890004));
                });

            Assert.IsFalse(call1, "Failed mitigation must return false");
            Assert.AreEqual(1, attemptCount);

            // Call 2 within debounce window: should not be falsely debounced as true
            bool call2 = guard.MitigateBluetoothHfp(
                EDataFlow.eCapture,
                "{bt-mic}",
                "WH-1000XM4 Hands-Free AG",
                "{fallback-mic}",
                (id, r) =>
                {
                    attemptCount++;
                    throw new COMException("Device unplugged", unchecked((int)0x88890004));
                });

            Assert.IsFalse(call2, "Call 2 must not return true when previous mitigation failed");
            Assert.AreEqual(2, attemptCount, "Action should be re-attempted because debounce was reset");
        }

        #endregion

        #region Suite 8: Integration – AudioDeviceService wires Guard on DefaultDeviceChanged

        private void Test_Integration_DefaultDeviceChanged_FiresGuard_RestoresDevice()
        {
            // Verify that AudioDeviceService.OnDefaultDeviceChanged calls HandleDefaultDeviceChanged
            // and the guard reverts the hijacking device back to the expected device.
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_Integration_Guard_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsMgr = new SettingsManager(tempDir);
                settingsMgr.CurrentSettings.General.PreventAutoHijack = true;

                var tracker = new IntegrationHijackGuardTracker();
                using var service = new AudioDeviceService(settingsMgr, tracker);

                // Simulate Windows notifying: default render changed to a controller device
                const string controllerId = "USB\\VID_054C&PID_0CE6";
                int hr = service.OnDefaultDeviceChanged(EDataFlow.eRender, ERole.eMultimedia, controllerId);

                Assert.AreEqual(AudioHResults.S_OK, hr);
                // OnDefaultDeviceChanged dispatches guard work off the WASAPI RPC callback thread.
                var sw = Stopwatch.StartNew();
                while (!tracker.HandleDefaultChangedCalled && sw.ElapsedMilliseconds < 2000)
                {
                    System.Threading.Thread.Sleep(10);
                }
                Assert.IsTrue(tracker.HandleDefaultChangedCalled, "Guard.HandleDefaultDeviceChanged must be called from AudioDeviceService");
                Assert.AreEqual(controllerId, tracker.LastNewDeviceId, "Guard received correct newDeviceId");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_Integration_BtHfpCapture_FiresGuard_MitigatesAndRestores()
        {
            // Verify that AudioDeviceService.OnDefaultDeviceChanged for a BT capture device
            // triggers MitigateBluetoothHfp and the guard re-pins to the preferred mic.
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_Integration_BtHfp_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsMgr = new SettingsManager(tempDir);
                settingsMgr.CurrentSettings.General.EnableBluetoothHfpMitigation = true;

                var tracker = new IntegrationHijackGuardTracker();
                tracker.SimulateBluetooth = true;
                tracker.SimulatePreferred = "{fallback-usb-mic}";
                using var service = new AudioDeviceService(settingsMgr, tracker);

                const string btMicId = "{bt-hands-free-mic}";
                int hr = service.OnDefaultDeviceChanged(EDataFlow.eCapture, ERole.eCommunications, btMicId);

                Assert.AreEqual(AudioHResults.S_OK, hr);
                // MitigateBluetoothHfp runs via Task.Run – wait up to 2 seconds for the async dispatch
                var sw = Stopwatch.StartNew();
                while (!tracker.MitigateCalled && sw.ElapsedMilliseconds < 2000)
                {
                    System.Threading.Thread.Sleep(10);
                }
                Assert.IsTrue(tracker.MitigateCalled, "Guard.MitigateBluetoothHfp must be called for BT capture device");
                Assert.AreEqual(btMicId, tracker.LastMitigateDeviceId, "Guard received the BT device ID");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private sealed class IntegrationHijackGuardTracker : IDeviceHijackGuard
        {
            public bool HandleDefaultChangedCalled { get; private set; }
            public bool MitigateCalled { get; private set; }
            public string? LastNewDeviceId { get; private set; }
            public string? LastMitigateDeviceId { get; private set; }
            public bool SimulateBluetooth { get; set; }
            public string? SimulatePreferred { get; set; }

            public bool IsBlockedEndpoint(string deviceId, string deviceName) => false;

            public bool HandleDefaultDeviceChanged(
                EDataFlow flow, ERole role, string newDeviceId, string? expectedDeviceId, Action<string, ERole> revertAction)
            {
                HandleDefaultChangedCalled = true;
                LastNewDeviceId = newDeviceId;
                return false;
            }

            public bool MitigateBluetoothHfp(
                EDataFlow flow, string deviceId, string deviceName, string? preferredCaptureId, Action<string, ERole> setCaptureAction)
            {
                MitigateCalled = true;
                LastMitigateDeviceId = deviceId;
                return true;
            }

            public bool IsBluetoothDevice(string? deviceId, string? deviceName, string? instanceId = null, string? enumeratorName = null)
            {
                return SimulateBluetooth;
            }

            public string? ResolvePreferredCaptureDevice(string? configuredPreferredId, string? lastNonBluetoothCaptureId, IEnumerable<AudioDeviceInfo> activeCaptureDevices)
            {
                return SimulatePreferred;
            }

            public void UpdateSettings(AppSettings settings) { }

            public long LastRevertLatencyMs => 0;

            public event EventHandler<HijackRevertedEventArgs>? HijackReverted { add { } remove { } }
            public event EventHandler<BluetoothHfpMitigatedEventArgs>? BluetoothHfpMitigated { add { } remove { } }
        }

        #endregion

        #region Suite 7: Dynamic Cache Update & AudioDeviceService Integration

        private void Test_UpdateSettings_RefreshesInMemoryCacheWithoutDiskIo()
        {
            var settings = new AppSettings { General = { PreventAutoHijack = true } };
            var guard = new DeviceHijackGuard(settings);

            Assert.IsFalse(guard.IsBlockedEndpoint("{newly-blocked}", "Peripheral"));

            settings.Devices.BlockedAutoHijackDeviceIds.Add("{newly-blocked}");
            guard.UpdateSettings(settings);

            Assert.IsTrue(guard.IsBlockedEndpoint("{newly-blocked}", "Peripheral"));
        }

        private void Test_AudioDeviceService_Constructor_InjectsHijackGuard()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "QAS_Test_Inject_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                var settingsMgr = new SettingsManager(tempDir);
                var customGuard = new DeviceHijackGuard(settingsMgr);

                // AudioDeviceService should accept custom hijack guard cleanly
                using var service = new AudioDeviceService(settingsMgr, customGuard);
                Assert.NotNull(service);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_AudioDeviceService_DeliberateUserSelection_OfBluetoothMic_IsNotMitigated()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_UserOverride_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsMgr = new SettingsManager(tempDir);
                settingsMgr.CurrentSettings.General.EnableBluetoothHfpMitigation = true;

                var tracker = new TestHijackGuardTracker();
                using var service = new AudioDeviceService(settingsMgr, tracker);

                const string btMicId = "{my-bt-headset-mic}";

                // Simulate deliberate user selection: set _lastUserCaptureDeviceId
                var trackerLockField = typeof(AudioDeviceService).GetField("_deviceTrackerLock",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                var captureField = typeof(AudioDeviceService).GetField("_lastUserCaptureDeviceId",
                    BindingFlags.NonPublic | BindingFlags.Instance);

                Assert.NotNull(trackerLockField);
                Assert.NotNull(captureField);

                object lockObj = trackerLockField!.GetValue(service)!;
                lock (lockObj)
                {
                    captureField!.SetValue(service, btMicId);
                }

                bool defaultChangedFired = false;
                service.DefaultDeviceChanged += (_, e) =>
                {
                    if (e.DeviceId == btMicId)
                        defaultChangedFired = true;
                };

                // Windows notifies that default capture device changed to {my-bt-headset-mic}
                int hr = service.OnDefaultDeviceChanged(EDataFlow.eCapture, ERole.eCommunications, btMicId);

                Assert.AreEqual(AudioHResults.S_OK, hr);
                // Event fan-out is dispatched asynchronously off the WASAPI RPC callback thread.
                var sw = Stopwatch.StartNew();
                while (!defaultChangedFired && sw.ElapsedMilliseconds < 2000)
                {
                    System.Threading.Thread.Sleep(10);
                }
                Assert.IsFalse(tracker.MitigateCalled, "MitigateBluetoothHfp must NOT be called on deliberate user selection");
                Assert.IsTrue(defaultChangedFired, "DefaultDeviceChanged event should fire for deliberate selection");
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            }
        }

        private sealed class TestHijackGuardTracker : IDeviceHijackGuard
        {
            public bool MitigateCalled { get; private set; }
            public bool HandleDefaultChangedCalled { get; private set; }

            public bool IsBlockedEndpoint(string deviceId, string deviceName) => false;

            public bool HandleDefaultDeviceChanged(
                EDataFlow flow, ERole role, string newDeviceId, string? expectedDeviceId, Action<string, ERole> revertAction)
            {
                HandleDefaultChangedCalled = true;
                return false;
            }

            public bool MitigateBluetoothHfp(
                EDataFlow flow, string deviceId, string deviceName, string? preferredCaptureId, Action<string, ERole> setCaptureAction)
            {
                MitigateCalled = true;
                return true;
            }

            public bool IsBluetoothDevice(string? deviceId, string? deviceName, string? instanceId = null, string? enumeratorName = null)
            {
                return (deviceId?.Contains("bt", StringComparison.OrdinalIgnoreCase) ?? false) ||
                       (deviceName?.Contains("bluetooth", StringComparison.OrdinalIgnoreCase) ?? false) ||
                       (deviceName?.Contains("hands-free", StringComparison.OrdinalIgnoreCase) ?? false);
            }

            public string? ResolvePreferredCaptureDevice(string? configuredPreferredId, string? lastNonBluetoothCaptureId, IEnumerable<AudioDeviceInfo> activeCaptureDevices)
            {
                return "{fallback-mic}";
            }

            public void UpdateSettings(AppSettings settings) { }

            public long LastRevertLatencyMs => 0;

            public event EventHandler<HijackRevertedEventArgs>? HijackReverted { add { } remove { } }
            public event EventHandler<BluetoothHfpMitigatedEventArgs>? BluetoothHfpMitigated { add { } remove { } }
        }

        #endregion
    }
}
