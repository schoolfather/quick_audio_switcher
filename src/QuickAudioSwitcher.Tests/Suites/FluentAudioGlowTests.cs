using System;
using System.Collections.Generic;
using System.Text.Json;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Tests.Harness;
using QuickAudioSwitcher.Tests.Mocks;
using QuickAudioSwitcher.ViewModels;

namespace QuickAudioSwitcher.Tests.Suites
{
    public class FluentAudioGlowTests : ITestSuite
    {
        public string Name => "FluentAudioGlow";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("Test_FluentAudioGlow_AppSettings_DefaultsAndSerialization", Test_FluentAudioGlow_AppSettings_DefaultsAndSerialization);
            registry.Add("Test_FluentAudioGlow_DeviceViewModel_PeakAndMasterVolume", Test_FluentAudioGlow_DeviceViewModel_PeakAndMasterVolume);
            registry.Add("Test_FluentAudioGlow_FlyoutViewModel_UpdatePeakMeters_PropagatesToDevices", Test_FluentAudioGlow_FlyoutViewModel_UpdatePeakMeters_PropagatesToDevices);
            registry.Add("Test_FluentAudioGlow_FlyoutViewModel_SetMasterVolume_InvokesDeviceService", Test_FluentAudioGlow_FlyoutViewModel_SetMasterVolume_InvokesDeviceService);
            registry.Add("Test_FluentAudioGlow_Win32Native_IsBatterySaverActive_ExecutesSafely", Test_FluentAudioGlow_Win32Native_IsBatterySaverActive_ExecutesSafely);
            registry.Add("Test_FluentAudioGlow_SettingsViewModel_TogglesAndModelSync", Test_FluentAudioGlow_SettingsViewModel_TogglesAndModelSync);
        }

        private void Test_FluentAudioGlow_AppSettings_DefaultsAndSerialization()
        {
            var settings = new AppSettings();
            Assert.IsTrue(settings.General.EnableFluentAudioGlow, "EnableFluentAudioGlow should default to true");
            Assert.IsTrue(settings.General.PauseGlowOnBatterySaver, "PauseGlowOnBatterySaver should default to true");

            string json = JsonSerializer.Serialize(settings);
            var deserialized = JsonSerializer.Deserialize<AppSettings>(json);

            Assert.NotNull(deserialized, "Deserialized settings must not be null");
            if (deserialized != null)
            {
                Assert.IsTrue(deserialized.General.EnableFluentAudioGlow, "Deserialized EnableFluentAudioGlow must be true");
                Assert.IsTrue(deserialized.General.PauseGlowOnBatterySaver, "Deserialized PauseGlowOnBatterySaver must be true");
            }

            settings.General.EnableFluentAudioGlow = false;
            settings.General.PauseGlowOnBatterySaver = false;
            string jsonDisabled = JsonSerializer.Serialize(settings);
            var deserializedDisabled = JsonSerializer.Deserialize<AppSettings>(jsonDisabled);
            Assert.NotNull(deserializedDisabled, "Deserialized disabled settings must not be null");
            if (deserializedDisabled != null)
            {
                Assert.IsFalse(deserializedDisabled.General.EnableFluentAudioGlow, "Deserialized EnableFluentAudioGlow must be false");
                Assert.IsFalse(deserializedDisabled.General.PauseGlowOnBatterySaver, "Deserialized PauseGlowOnBatterySaver must be false");
            }
        }

        private void Test_FluentAudioGlow_DeviceViewModel_PeakAndMasterVolume()
        {
            var vm = new DeviceViewModel
            {
                Id = "dev-1",
                DisplayName = "Headphones",
                MasterVolume = 0.5f,
                PeakValue = 0.0f
            };

            bool masterVolumePercentChanged = false;
            bool peakValueChanged = false;

            vm.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(DeviceViewModel.MasterVolumePercent)) masterVolumePercentChanged = true;
                if (e.PropertyName == nameof(DeviceViewModel.PeakValue)) peakValueChanged = true;
            };

            vm.PeakValue = 0.85f;
            Assert.IsTrue(peakValueChanged, "PeakValue change must fire PropertyChanged");
            Assert.AreEqual(0.85f, vm.PeakValue, "PeakValue must match assigned value");

            vm.MasterVolumePercent = 80;
            Assert.IsTrue(masterVolumePercentChanged, "MasterVolumePercent change must fire PropertyChanged");
            Assert.AreEqual(80, (int)Math.Round(vm.MasterVolumePercent), "MasterVolumePercent roundtrip must match");
        }

        private void Test_FluentAudioGlow_FlyoutViewModel_UpdatePeakMeters_PropagatesToDevices()
        {
            var mockDevService = new MockAudioDeviceService();
            var mockSessionService = new MockAudioSessionService();
            var mockRouting = new AudioRoutingService(sessionService: mockSessionService, deviceService: mockDevService);

            var defaultDev = new AudioDeviceInfo(
                "dev-default",
                "Speakers (Default)",
                "Speakers",
                EDataFlow.eRender,
                DeviceState.Active,
                true,
                false,
                0.8f,
                false,
                false,
                null,
                null);

            mockDevService.AddDevice(defaultDev);

            mockSessionService.AddSession("spotify.exe", 1234, "Spotify", 0.7f, false);
            mockSessionService.SetSessionPeakValue("spotify.exe", 0.75f);

            var flyoutVm = new FlyoutViewModel(mockDevService, mockSessionService, mockRouting, dispatcher: a => a());
            flyoutVm.Refresh();

            Assert.AreEqual(1, flyoutVm.Sessions.Count, "Must have 1 active session");
            Assert.AreEqual(1, flyoutVm.OutputDevices.Count, "Must have 1 output device");

            flyoutVm.UpdatePeakMeters();

            var sessionVm = flyoutVm.Sessions[0];
            Assert.AreEqual(0.75f, sessionVm.PeakValue, "Session PeakValue must be updated to 0.75");

            var outputDevVm = flyoutVm.OutputDevices[0];
            Assert.IsTrue(outputDevVm.IsDefaultConsole, "Device must be default console");
            Assert.AreEqual(0.75f, outputDevVm.PeakValue, "Default device PeakValue must reflect highest session peak");
        }

        private void Test_FluentAudioGlow_FlyoutViewModel_SetMasterVolume_InvokesDeviceService()
        {
            var mockDevService = new MockAudioDeviceService();
            var mockSessionService = new MockAudioSessionService();
            var mockRouting = new AudioRoutingService(sessionService: mockSessionService, deviceService: mockDevService);

            var dev = new AudioDeviceInfo(
                "dev-speakers",
                "Speakers",
                "Speakers",
                EDataFlow.eRender,
                DeviceState.Active,
                true,
                false,
                0.5f,
                false,
                false,
                null,
                null);
            mockDevService.AddDevice(dev);

            var flyoutVm = new FlyoutViewModel(mockDevService, mockSessionService, mockRouting, dispatcher: a => a());
            flyoutVm.SetMasterVolume("dev-speakers", 0.95f);

            var updated = System.Linq.Enumerable.FirstOrDefault(mockDevService.GetActiveDevices(EDataFlow.eRender), d => d.Id == "dev-speakers");
            Assert.NotNull(updated, "Device must exist");
            Assert.AreEqual(0.95f, updated!.MasterVolume, "Master volume must be updated on device service");
        }

        private void Test_FluentAudioGlow_Win32Native_IsBatterySaverActive_ExecutesSafely()
        {
            bool isSaver = Win32Native.IsBatterySaverActive();
            // Critical assertion is that calling it does not crash or throw unhandled exceptions.
            Assert.IsTrue(isSaver == true || isSaver == false, "Must return valid boolean without throwing");
        }

        private void Test_FluentAudioGlow_SettingsViewModel_TogglesAndModelSync()
        {
            var settings = new AppSettings();
            int changeCount = 0;
            var mockStartup = new MockStartupService();
            var vm = new GeneralTabViewModel(settings, mockStartup, () => changeCount++);

            Assert.IsTrue(vm.EnableFluentAudioGlow, "EnableFluentAudioGlow should initially be true");
            Assert.IsTrue(vm.PauseGlowOnBatterySaver, "PauseGlowOnBatterySaver should initially be true");

            vm.EnableFluentAudioGlow = false;
            Assert.IsFalse(settings.General.EnableFluentAudioGlow, "Setting model should reflect false");
            Assert.AreEqual(1, changeCount, "Change callback must have been triggered");

            vm.PauseGlowOnBatterySaver = false;
            Assert.IsFalse(settings.General.PauseGlowOnBatterySaver, "Setting model should reflect false");
            Assert.AreEqual(2, changeCount, "Change callback must have been triggered again");

            var targetSettings = new AppSettings();
            vm.ApplyToModel(targetSettings);
            Assert.IsFalse(targetSettings.General.EnableFluentAudioGlow, "Applied model must have EnableFluentAudioGlow false");
            Assert.IsFalse(targetSettings.General.PauseGlowOnBatterySaver, "Applied model must have PauseGlowOnBatterySaver false");
        }

        private class MockStartupService : IStartupService
        {
            public bool IsStartWithWindowsEnabled() => false;
            public void SetStartWithWindows(bool enable) { }
        }
    }
}
