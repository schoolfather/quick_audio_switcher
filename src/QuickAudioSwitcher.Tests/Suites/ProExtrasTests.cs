using System;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Tests.Harness;
using QuickAudioSwitcher.Tests.Mocks;
using QuickAudioSwitcher.ViewModels;

namespace QuickAudioSwitcher.Tests.Suites
{
    /// <summary>v3.1 Pro extras: pause media when the output disappears, microphone level lock, Dynamic Island settings.</summary>
    public class ProExtrasTests : ITestSuite
    {
        public string Name => "ProExtrasTests";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("Test_P31_Defaults_ExtrasAreSafe", Test_Defaults);
            registry.Add("Test_P31_ViewModel_WritesThroughAndClamps", Test_ViewModel);
            registry.Add("Test_P31_Pause_DefaultOutputRemoved_PausesOnce", Test_Pause_Removed);
            registry.Add("Test_P31_Pause_OtherDeviceOrManualSwitch_DoesNothing", Test_Pause_NotRemoved);
            registry.Add("Test_P31_Pause_FreeUsersAndSettingOff_DoNothing", Test_Pause_Gated);
            registry.Add("Test_P31_MicLock_PutsLevelBack", Test_MicLock_Corrects);
            registry.Add("Test_P31_MicLock_OnlyDefaultMicAndOnlyWhenAllowed", Test_MicLock_Scope);
            registry.Add("Test_P31_MicLock_BacksOffWhenSomethingFightsIt", Test_MicLock_BackOff);
            registry.Add("Test_P31_MicLock_DoesNotChaseAMicThatSnapsToSteps", Test_MicLock_StepSnapping);
            registry.Add("Test_P32_VolumeMemory_LouderReconnect_IsLoweredNeverRaised", Test_VolMem_Restore);
            registry.Add("Test_P32_VolumeMemory_WaitsForNoticeProAndSetting", Test_VolMem_Gated);
            registry.Add("Test_P32_VolumeMemory_RemembersPassivelyAndSkipsMics", Test_VolMem_Remembers);
            registry.Add("Test_P32_Limiter_ClampsAboveCap_OnlyLimitedDevices", Test_Limiter_Clamps);
            registry.Add("Test_P32_Limiter_EnforcesOnStart_FreeUsersExempt", Test_Limiter_StartAndGate);
            registry.Add("Test_P32_Flyout_SliderEndsAtDeviceLimit", Test_Flyout_MaxPercent);
            registry.Add("Test_P32_NowPlaying_PositionExtrapolatesAndClamps", Test_NowPlaying_Position);
            registry.Add("Test_P32_Island_MicInUseIsOnByDefault", Test_Island_Defaults);
            registry.Add("Test_P33_DeviceCycler_VisitsEveryDeviceAndWraps", Test_Cycler);
            registry.Add("Test_P33_TrayAction_UnknownFallsBackToCycleOutput", Test_TrayAction);
            registry.Add("Test_P33_Pin_ExternalChangeIsUndone_AppChoiceIsRespected", Test_Pin_Revert);
            registry.Add("Test_P33_Pin_PinnedDeviceAppearingBecomesDefault", Test_Pin_Appears);
            registry.Add("Test_P33_Pin_GatedAndIgnoresMics", Test_Pin_Gated);
            registry.Add("Test_P33_Pin_BacksOffWhenSomethingKeepsFightingIt", Test_Pin_BackOff);
            registry.Add("Test_P33_AppIcon_ReadsTheIconOfARunningProcess", Test_AppIcon);
            registry.Add("Test_P33_SettingsViewModel_PinIsExclusive_TrayActionRoundTrips", Test_Settings_Pin);
            registry.Add("Test_P40_PeakMonitoring_IsReferenceCounted", Test_Peak_RefCount);
            registry.Add("Test_P40_Ducking_SurvivesTheFlyoutClosing", Test_Peak_DuckingSurvivesFlyout);
            registry.Add("Test_P40_Flyout_BorrowsPeakMeasuringOncePerShow", Test_Peak_FlyoutIdempotent);
            registry.Add("Test_P40_Perf_MicWatcherPollCost", Test_Perf_MicWatcher);
            registry.Add("Test_P40_DuckingLifecycle_RunsOnlyWhileEnabledAndPro", Test_DuckingLifecycle);
            registry.Add("Test_P40_MemoryTrimmer_WaitsWhileBusyThenTrimsOnce", Test_Trimmer);
            registry.Add("Test_P40_MouseHook_ExistsOnlyWhileAltScrollIsOn", Test_MouseHook_Follows);
            registry.Add("Test_P41_MicPin_ExternalChangeUndone_AppChoiceRespected_RenderUntouched", Test_MicPin);
            registry.Add("Test_P41_DeviceSwitch_CommunicationsFollowOnlyWhenLinked", Test_DeviceSwitch);
            registry.Add("Test_P41_Settings_MicRowsCanBePinned", Test_Settings_MicPin);
            registry.Add("Test_P42_EaseOutCubic_ShapeAndClamping", Test_Ease);
            registry.Add("Test_P42_DeviceKinds_HeadphonesVsSpeakers", Test_DeviceKinds);
            registry.Add("Test_P42_SafeTransition_FadesInSpeakersToHeadphones", Test_Safe_Fade);
            registry.Add("Test_P42_SafeTransition_OnlyWhenItShould", Test_Safe_Gating);
            registry.Add("Test_P42_SafeTransition_UserTakesOverStopsTheFade", Test_Safe_UserTakesOver);
            registry.Add("Test_P43_SleepTimer_FadesPausesAndRestoresTheVolume", Test_Sleep_Full);
            registry.Add("Test_P43_SleepTimer_CancelAndTakeOver", Test_Sleep_Cancel);
            registry.Add("Test_P43_SleepTimer_ProGateAndLimits", Test_Sleep_Gate);
            registry.Add("Test_P50_DragAndDrop_RouteToDevice", Test_Drag_RouteToDevice);
            registry.Add("Test_P51_PromoEndNotice_OnlyOnceAndNotForNewInstalls", Test_Promo_End);
            registry.Add("Test_P51_FreeProProgram_CutsTrialAtTheFixedDate", Test_FreePro_Cutoff);
            registry.Add("Test_P52_RadialWheel_SlicesAndDevicePick", Test_Radial);
            registry.Add("Test_P60_IslandPlacement_TopCenterOnAnyScreenAndDpi", Test_IslandPlacement);
            registry.Add("Test_P61_AudioDeviceService_RescanKeepsDevicesAndRaisesChange", Test_Rescan);
            registry.Add("Test_P62_IslandMachine_HoverPeekAndLeave", Test_Island_Hover);
            registry.Add("Test_P62_IslandMachine_NoticeRules", Test_Island_Notice);
            registry.Add("Test_P63_DeviceChangeDetector_PlugUnplugDefault", Test_DeviceChanges);
            registry.Add("Test_P64_IslandSettings_DefaultsLimitsAndPersistence", Test_IslandSettings);
            registry.Add("Test_P65_DeviceNames_DuplicatesGetNumbers", Test_DeviceNames);
            registry.Add("Test_P66_IslandEdgeContour_GeometryAndRimBrush", Test_IslandEdgeContour);
            registry.Add("Test_P66_IslandEdgeNotch_SettingsPersistenceAndFreeLicense", Test_IslandEdgeNotchAndFreeLicense);
            registry.Add("Test_P67_BloomSystemService_TelemetryBrightnessTimerAndFullscreen", Test_BloomSystemServiceAndFullscreen);
            registry.Add("Test_P68_BloomSystemService_WifiNetworksBluetoothAndCoalescedBrightness", Test_BloomWifiBluetoothAndBrightness);
            registry.Add("Test_P69_IslandEdgeContour_VerticalGeometryAndHorizontalRimBrush", Test_IslandVerticalEdgeContour);
            registry.Add("Test_P69_ProSurfaces_SettingsPersistenceAndProGating", Test_ProSurfacesSettingsAndGating);
            registry.Add("Test_V3401_CallAutopilot_AutoPauseAndAutoResume", Test_CallAutopilot_AutoPauseAndResume);
            registry.Add("Test_V3401_SoloFocus_MuteOthersAndRestore", Test_SoloFocus_MuteAndRestore);
            registry.Add("Test_V3401_BluetoothBatteryGuard_ThresholdAndCooldown", Test_BluetoothBatteryGuard_ThresholdAndCooldown);
            registry.Add("Test_V3401_StereoBalance_GetSetAndClamp", Test_StereoBalance_GetSetAndClamp);
            registry.Add("Test_V3401_IslandThemeEngine_FiveThemesAndAdaptiveAlbum", Test_IslandThemeEngine_FiveThemes);
            registry.Add("Test_V3401_DynamicIsland_OpenOnHoverAndAccentThemePersistence", Test_DynamicIsland_OpenOnHoverPersistence);
            registry.Add("Test_V3404_IslandEdgeContour_LiquidGlassBrushes", Test_IslandEdgeContour_LiquidGlassBrushes);
            registry.Add("Test_V3404_IslandThemeEngine_VisualizerGradientBrush", Test_IslandThemeEngine_VisualizerGradientBrush);
        }

        private static AudioDeviceInfo Render(string id, string name, bool isDefault = false) =>
            new(id, name, name, EDataFlow.eRender, DeviceState.Active, isDefault, isDefault, 0.5f, false, false, null, null);

        private static AudioDeviceInfo Mic(string id, string name, float volume, bool isDefault = true) =>
            new(id, name, name, EDataFlow.eCapture, DeviceState.Active, isDefault, isDefault, volume, false, false, null, null);

        private static SettingsManager NewSettings() =>
            new(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "qas_p31_" + Guid.NewGuid().ToString("N")));

        // ------------------------------------------------------------------ settings

        private static void Test_Defaults()
        {
            var s = new AppSettings();
            Assert.IsTrue(s.DynamicIsland.Enabled, "The Bloom Dynamic Island is enabled by default");
            Assert.IsTrue(s.DynamicIsland.UseEdgeNotchStyle, "UseEdgeNotchStyle defaults to true");
            Assert.AreEqual("fixed", s.DynamicIsland.NotchMode, "Default notch mode is fixed");
            Assert.AreEqual("classic", s.DynamicIsland.MediaLayout, "Default media layout is classic");
            Assert.IsTrue(s.DynamicIsland.AmbienceGlowEnabled, "Ambience glow is enabled by default");
            Assert.IsTrue(s.DynamicIsland.CalendarMondayFirst, "Calendar Monday first is enabled by default");
            Assert.IsTrue(s.DynamicIsland.ShowNowPlaying, "Now playing is on once the island is on");
            Assert.IsTrue(s.Devices.PauseMediaOnOutputDisconnect, "Pausing when headphones are pulled is the expected behaviour");
            Assert.IsFalse(s.Devices.MicLockEnabled, "Mic lock changes system state, so it is opt-in");
            Assert.AreEqual(80, s.Devices.MicLockLevelPercent);
        }

        private static void Test_ViewModel()
        {
            var s = new AppSettings();
            s.DynamicIsland.Enabled = false;
            int changes = 0;
            var vm = new ProExtrasViewModel(s, () => changes++);

            vm.IslandEnabled = true;
            vm.IslandShowNowPlaying = false;
            vm.PauseMediaOnOutputDisconnect = false;
            vm.MicLockEnabled = true;
            vm.MicLockLevelPercent = 250;

            Assert.IsTrue(s.DynamicIsland.Enabled);
            Assert.IsFalse(s.DynamicIsland.ShowNowPlaying);
            Assert.IsFalse(s.Devices.PauseMediaOnOutputDisconnect);
            Assert.IsTrue(s.Devices.MicLockEnabled);
            Assert.AreEqual(100, s.Devices.MicLockLevelPercent, "Level is clamped to 1..100");
            Assert.AreEqual("100%", vm.MicLockLevelText);
            Assert.AreEqual(5, changes, "Every change is reported so it gets saved");

            vm.MicLockLevelPercent = 0;
            Assert.AreEqual(1, s.Devices.MicLockLevelPercent, "0% would silence the mic; the minimum is 1%");
        }

        // ------------------------------------------------------------------ pause on disconnect

        private static (MockAudioDeviceService dev, SettingsManager mgr, MediaPauseOnDisconnect pause, Func<int> pauses) CreatePause(
            LicenseStatus license = LicenseStatus.ProLifetime)
        {
            var dev = new MockAudioDeviceService();
            dev.AddDevice(Render("{spk}", "Speakers", isDefault: true));
            dev.AddDevice(Render("{hp}", "Headphones"));
            var mgr = NewSettings();
            int count = 0;
            var pause = new MediaPauseOnDisconnect(dev, mgr, () => count++, new MockLicenseService(license));
            pause.Start();
            return (dev, mgr, pause, () => count);
        }

        private static void Test_Pause_Removed()
        {
            var (dev, _, pause, pauses) = CreatePause();
            dev.SetDefaultDevice("{hp}", ERole.eMultimedia);   // the user is listening on the headphones
            Assert.AreEqual(0, pauses(), "Switching output by hand is not a disconnect");

            dev.RemoveDevice("{hp}");                           // ...and they get unplugged
            Assert.AreEqual(1, pauses(), "Default output vanished -> pause the media");

            dev.RemoveDevice("{ghost}");                        // unrelated churn afterwards
            Assert.AreEqual(1, pauses(), "Pauses once, not on every later device event");
            pause.Dispose();
        }

        private static void Test_Pause_NotRemoved()
        {
            var (dev, _, pause, pauses) = CreatePause();
            dev.RemoveDevice("{hp}");                           // headphones were NOT the default
            Assert.AreEqual(0, pauses(), "A device that was not in use disappearing must not stop the music");

            dev.AddDevice(Render("{tv}", "LG TV"));
            dev.SetDefaultDevice("{tv}", ERole.eMultimedia);
            dev.SetDefaultDevice("{spk}", ERole.eMultimedia);
            Assert.AreEqual(0, pauses(), "Switching between devices that are all still connected never pauses");
            pause.Dispose();
        }

        private static void Test_Pause_Gated()
        {
            var (dev, mgr, pause, pauses) = CreatePause();
            mgr.CurrentSettings.Devices.PauseMediaOnOutputDisconnect = false;
            dev.RemoveDevice("{spk}");
            Assert.AreEqual(0, pauses(), "Setting off -> nothing happens");
            pause.Dispose();

            var (dev2, _, pause2, pauses2) = CreatePause(LicenseStatus.Free);
            dev2.RemoveDevice("{spk}");
            Assert.AreEqual(0, pauses2(), "Pro feature: free users are not affected");
            pause2.Dispose();
        }

        // ------------------------------------------------------------------ volume memory / limiter (v3.2)

        private static AudioDeviceInfo RenderVol(string id, string name, float volume, bool isDefault = false) =>
            new(id, name, name, EDataFlow.eRender, DeviceState.Active, isDefault, isDefault, volume, false, false, null, null);

        private static (MockAudioDeviceService dev, SettingsManager mgr, VolumeMemory mem) CreateMemory(
            LicenseStatus license = LicenseStatus.ProLifetime, bool noticeShown = true)
        {
            var dev = new MockAudioDeviceService();
            dev.AddDevice(RenderVol("{spk}", "Speakers", 0.50f, isDefault: true));
            dev.AddDevice(RenderVol("{hp}", "Headphones", 0.30f));
            var mgr = NewSettings();
            mgr.CurrentSettings.Devices.VolumeMemoryNoticeShown = noticeShown;
            var now = new DateTime(2026, 11, 10, 12, 0, 0, DateTimeKind.Utc);
            // Immediate scheduling: the delayed re-checks run at once.
            var mem = new VolumeMemory(dev, mgr, new MockLicenseService(license), (_, a) => a(), () => now);
            mem.Start();
            return (dev, mgr, mem);
        }

        private static float VolumeOf(MockAudioDeviceService dev, string id) =>
            dev.GetActiveDevices(EDataFlow.eRender).Single(d => d.Id == id).MasterVolume;

        private static void Test_VolMem_Restore()
        {
            var (dev, _, mem) = CreateMemory();
            dev.SetMasterVolume("{hp}", 0.35f);                         // the user's level for the headphones
            dev.RemoveDevice("{hp}");
            dev.AddDevice(RenderVol("{hp}", "Headphones", 1.00f));      // Bluetooth reconnects at 100%
            Assert.AreEqual(0.35f, VolumeOf(dev, "{hp}"), "A device that comes back louder is brought down to what it was");

            dev.RemoveDevice("{hp}");
            dev.AddDevice(RenderVol("{hp}", "Headphones", 0.20f));      // comes back quieter
            Assert.AreEqual(0.20f, VolumeOf(dev, "{hp}"), "Never raises a volume");

            dev.RemoveDevice("{hp}");
            dev.AddDevice(RenderVol("{hp}", "Headphones", 0.36f));      // within the margin
            Assert.AreEqual(0.36f, VolumeOf(dev, "{hp}"), "Differences inside the margin are left alone");
            mem.Dispose();
        }

        private static void Test_VolMem_Gated()
        {
            var (dev, _, mem) = CreateMemory(noticeShown: false);
            dev.RemoveDevice("{hp}");
            dev.AddDevice(RenderVol("{hp}", "Headphones", 1.00f));
            Assert.AreEqual(1.00f, VolumeOf(dev, "{hp}"), "Nothing is touched before the user was told about the feature");
            mem.Dispose();

            var (dev2, _, mem2) = CreateMemory(LicenseStatus.Free);
            dev2.RemoveDevice("{hp}");
            dev2.AddDevice(RenderVol("{hp}", "Headphones", 1.00f));
            Assert.AreEqual(1.00f, VolumeOf(dev2, "{hp}"), "Pro feature: free users are not affected");
            mem2.Dispose();

            var (dev3, mgr3, mem3) = CreateMemory();
            mgr3.CurrentSettings.Devices.RememberVolumeOnReconnect = false;
            dev3.RemoveDevice("{hp}");
            dev3.AddDevice(RenderVol("{hp}", "Headphones", 1.00f));
            Assert.AreEqual(1.00f, VolumeOf(dev3, "{hp}"), "Setting off -> nothing happens");
            mem3.Dispose();
        }

        private static void Test_VolMem_Remembers()
        {
            var (dev, mgr, mem) = CreateMemory(noticeShown: false);     // before the notice it only watches
            dev.AddDevice(Mic("{mic}", "Microphone", 0.60f));
            dev.SetMasterVolume("{hp}", 0.42f);
            dev.SetMasterVolume("{mic}", 0.10f);
            var map = mgr.CurrentSettings.Devices.RememberedVolumes;
            Assert.AreEqual(0.42f, map["{hp}"], "The level the user chose is remembered, even before the notice");
            Assert.IsFalse(map.ContainsKey("{mic}"), "Only playback devices are remembered");
            Assert.AreEqual(0.50f, map["{spk}"], "Devices present at start are seeded");
            mem.Dispose();
        }

        private static (MockAudioDeviceService dev, SettingsManager mgr, DeviceVolumeLimiter lim) CreateLimiter(
            LicenseStatus license = LicenseStatus.ProLifetime, float headphones = 0.30f)
        {
            var dev = new MockAudioDeviceService();
            dev.AddDevice(RenderVol("{spk}", "Speakers", 0.50f, isDefault: true));
            dev.AddDevice(RenderVol("{hp}", "Headphones", headphones));
            var mgr = NewSettings();
            mgr.CurrentSettings.Devices.DeviceVolumeCaps = new() { ["{hp}"] = 60 };
            var lim = new DeviceVolumeLimiter(dev, mgr, new MockLicenseService(license));
            lim.Start();
            return (dev, mgr, lim);
        }

        private static void Test_Limiter_Clamps()
        {
            var (dev, _, lim) = CreateLimiter();
            int limited = 0;
            lim.Limited += (_, _) => limited++;

            dev.SetMasterVolume("{hp}", 0.90f);                         // Windows keys / a slider / a Bluetooth reset
            Assert.AreEqual(0.60f, VolumeOf(dev, "{hp}"), "Above the limit -> brought back to it");
            Assert.AreEqual(1, limited);

            dev.SetMasterVolume("{hp}", 0.55f);
            Assert.AreEqual(0.55f, VolumeOf(dev, "{hp}"), "Below the limit is left alone");

            dev.SetMasterVolume("{spk}", 1.00f);
            Assert.AreEqual(1.00f, VolumeOf(dev, "{spk}"), "Devices without a limit are never touched");
            Assert.AreEqual(1, limited);
            lim.Dispose();
        }

        private static void Test_Limiter_StartAndGate()
        {
            var (dev, _, lim) = CreateLimiter(headphones: 0.95f);       // already too loud when the app starts
            Assert.AreEqual(0.60f, VolumeOf(dev, "{hp}"), "Limits are enforced right away, not only on the next change");
            lim.Dispose();

            var (dev2, _, lim2) = CreateLimiter(LicenseStatus.Free, headphones: 0.95f);
            Assert.AreEqual(0.95f, VolumeOf(dev2, "{hp}"), "Pro feature: free users are not limited");
            lim2.Dispose();

            var (_, mgr3, lim3) = CreateLimiter();
            mgr3.CurrentSettings.Devices.DeviceVolumeCaps = new() { ["{hp}"] = 100, ["{spk}"] = 0 };
            Assert.IsTrue(lim3.GetLimit("{hp}") == null && lim3.GetLimit("{spk}") == null, "100% or an invalid value means no limit");
            lim3.Dispose();
        }

        private static void Test_Flyout_MaxPercent()
        {
            var dev = new MockAudioDeviceService();
            dev.AddDevice(RenderVol("{spk}", "Speakers", 0.50f, isDefault: true));
            dev.AddDevice(RenderVol("{hp}", "Headphones", 0.30f));
            var settings = new AppSettings();
            settings.Devices.DeviceVolumeCaps = new() { ["{hp}"] = 60 };
            var sessions = new MockAudioSessionService();

            var pro = new FlyoutViewModel(dev, sessions, new MockAudioRoutingService(), new MockLicenseService(LicenseStatus.ProLifetime),
                null, settings, dispatcher: a => a());
            pro.Refresh();
            Assert.AreEqual(60.0, pro.OutputDevices.Single(d => d.Id == "{hp}").MaxPercent, "The slider ends at the device's limit");
            Assert.AreEqual(100.0, pro.OutputDevices.Single(d => d.Id == "{spk}").MaxPercent, "Others keep the full range");

            var free = new FlyoutViewModel(dev, sessions, new MockAudioRoutingService(), new MockLicenseService(LicenseStatus.Free),
                null, settings, dispatcher: a => a());
            free.Refresh();
            Assert.AreEqual(100.0, free.OutputDevices.Single(d => d.Id == "{hp}").MaxPercent, "Without Pro the limit is not applied");
        }

        private static void Test_NowPlaying_Position()
        {
            var t0 = new DateTime(2026, 11, 10, 12, 0, 0, DateTimeKind.Utc);
            var playing = new QuickAudioSwitcher.Services.NowPlayingInfo("T", "A", "S", true, true, true,
                null, TimeSpan.FromSeconds(200), TimeSpan.FromSeconds(60), t0, true);
            Assert.AreEqual(TimeSpan.FromSeconds(70), playing.PositionNow(t0.AddSeconds(10)), "A playing track keeps moving");
            Assert.AreEqual(TimeSpan.FromSeconds(200), playing.PositionNow(t0.AddMinutes(10)), "Never past the end of the track");

            var paused = playing with { IsPlaying = false };
            Assert.AreEqual(TimeSpan.FromSeconds(60), paused.PositionNow(t0.AddSeconds(30)), "A paused track stays where it is");

            var live = playing with { Duration = default, Position = default, PositionAtUtc = default };
            Assert.AreEqual(TimeSpan.Zero, live.PositionNow(t0), "No timeline (live stream) -> zero, no crash");
        }

        private static void Test_Island_Defaults()
        {
            var s = new AppSettings();
            Assert.IsTrue(s.DynamicIsland.ShowMicInUse, "The mic indicator is a privacy aid, on once the island is on");
            var vm = new ProExtrasViewModel(s, () => { });
            vm.IslandShowMicInUse = false;
            Assert.IsFalse(s.DynamicIsland.ShowMicInUse);
        }

        // ------------------------------------------------------------------ cycling, tray action, pin, icons (v3.3)

        private static void Test_Cycler()
        {
            var a = RenderVol("{a}", "A", 0.5f);
            var b = RenderVol("{b}", "B", 0.5f);
            var c = RenderVol("{c}", "C", 0.5f);
            var all = new[] { a, b, c };
            Assert.AreEqual("{b}", DeviceCycler.Next(all, "{a}")!.Id);
            Assert.AreEqual("{c}", DeviceCycler.Next(all, "{b}")!.Id, "The third device is reachable (the old code only flipped between two)");
            Assert.AreEqual("{a}", DeviceCycler.Next(all, "{c}")!.Id, "Wraps around");
            Assert.AreEqual("{a}", DeviceCycler.Next(all, "{gone}")!.Id, "Unknown current -> start at the first");
            Assert.IsTrue(DeviceCycler.Next(new[] { a }, "{a}") == null, "Nothing to switch to with one device");
            Assert.IsTrue(DeviceCycler.Next(Array.Empty<AudioDeviceInfo>(), null) == null);
        }

        private static void Test_TrayAction()
        {
            Assert.AreEqual(TrayDoubleClickAction.CycleOutput, TrayDoubleClickAction.Normalize(null));
            Assert.AreEqual(TrayDoubleClickAction.CycleOutput, TrayDoubleClickAction.Normalize("Dance"));
            Assert.AreEqual(TrayDoubleClickAction.NextProfile, TrayDoubleClickAction.Normalize("nextprofile"), "Case does not matter");
            Assert.AreEqual(TrayDoubleClickAction.None, TrayDoubleClickAction.Normalize("None"));
            Assert.AreEqual(6, TrayDoubleClickAction.All.Count);
            Assert.AreEqual("CycleOutput", new AppSettings().General.TrayDoubleClickAction, "The classic behaviour stays the default");
        }

        private static (MockAudioDeviceService dev, SettingsManager mgr, DefaultDevicePin pin) CreatePin(
            LicenseStatus license = LicenseStatus.ProLifetime, string? pinned = "{hp}", bool headphonesPresent = true)
        {
            var dev = new MockAudioDeviceService();
            dev.AddDevice(RenderVol("{spk}", "Speakers", 0.50f, isDefault: true));
            if (headphonesPresent) dev.AddDevice(RenderVol("{hp}", "Headphones", 0.30f));
            dev.AddDevice(Mic("{mic}", "Microphone", 0.60f));
            var mgr = NewSettings();
            mgr.CurrentSettings.Devices.PinnedPlaybackDeviceId = pinned;
            // Immediate scheduling: the "wait for Windows to settle" delay runs at once.
            var pin = new DefaultDevicePin(dev, mgr, new MockLicenseService(license), (_, a) => a());
            pin.Start();
            return (dev, mgr, pin);
        }

        private static string? DefaultRenderId(MockAudioDeviceService dev) =>
            dev.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id;

        private static void Test_Pin_Revert()
        {
            var (dev, _, pin) = CreatePin();
            Assert.AreEqual("{hp}", DefaultRenderId(dev), "At start the pinned device becomes the default");

            dev.SimulateExternalDefaultChange("{spk}");            // Windows or a driver switches away on its own
            Assert.AreEqual("{hp}", DefaultRenderId(dev), "...and is put back");

            dev.SetDefaultDevice("{spk}", ERole.eMultimedia);       // the user picks speakers through the app
            Assert.AreEqual("{spk}", DefaultRenderId(dev), "A choice made through the app is never undone");
            pin.Dispose();
        }

        private static void Test_Pin_Appears()
        {
            var (dev, _, pin) = CreatePin(headphonesPresent: false);
            Assert.AreEqual("{spk}", DefaultRenderId(dev), "Pinned device not connected: nothing to do");
            dev.AddDevice(RenderVol("{hp}", "Headphones", 0.30f));
            Assert.AreEqual("{hp}", DefaultRenderId(dev), "When the pinned device shows up it becomes the default");
            pin.Dispose();
        }

        private static void Test_Pin_Gated()
        {
            var (dev, _, pin) = CreatePin(LicenseStatus.Free);
            Assert.AreEqual("{spk}", DefaultRenderId(dev), "Pro feature: nothing happens for free users");
            dev.SimulateExternalDefaultChange("{hp}");
            dev.SimulateExternalDefaultChange("{spk}");
            Assert.AreEqual("{spk}", DefaultRenderId(dev));
            pin.Dispose();

            var (dev2, _, pin2) = CreatePin(pinned: null);
            dev2.SimulateExternalDefaultChange("{hp}");
            Assert.AreEqual("{hp}", DefaultRenderId(dev2), "No pin -> the default is left to Windows");
            pin2.Dispose();

            var (dev3, _, pin3) = CreatePin();
            dev3.SimulateExternalDefaultChange("{mic}");            // a recording device became default: not our business
            Assert.AreEqual("{hp}", DefaultRenderId(dev3), "Microphones never trigger the pin");
            pin3.Dispose();
        }

        private static void Test_Pin_BackOff()
        {
            var (dev, _, pin) = CreatePin();
            int reverts = 0;
            pin.Reverted += (_, _) => reverts++;
            for (int i = 0; i < 10; i++) dev.SimulateExternalDefaultChange("{spk}");   // something keeps switching it away
            // The start-up switch (1) counts too: at most five per minute, then it stops fighting.
            Assert.AreEqual(DefaultDevicePin.MaxRevertsPerMinute - 1, reverts, "Stops after the per-minute limit");
            Assert.AreEqual("{spk}", DefaultRenderId(dev), "After backing off it leaves the device alone");
            pin.Dispose();
        }

        private static void Test_AppIcon()
        {
            int pid = Environment.ProcessId;
            string? path = QuickAudioSwitcher.Services.AppIconProvider.GetExecutablePath(pid);
            Assert.IsTrue(!string.IsNullOrEmpty(path) && System.IO.File.Exists(path), "The path of a running process is found");
            Assert.IsTrue(QuickAudioSwitcher.Services.AppIconProvider.GetExecutablePath(0) == null, "Pid 0 has no icon");
            Assert.IsTrue(QuickAudioSwitcher.Services.AppIconProvider.GetIcon(null, 0) == null, "No process and no icon file -> no icon, no crash");
            Assert.IsTrue(QuickAudioSwitcher.Services.AppIconProvider.GetIcon("@{pkg?ms-resource:x}", 0) == null, "Resource strings are not file paths");
            var icon = QuickAudioSwitcher.Services.AppIconProvider.GetIcon(null, pid);
            Assert.IsTrue(icon != null && icon.IsFrozen, "The icon of an executable is read and frozen (safe to share)");
        }

        private static void Test_Settings_Pin()
        {
            var settings = new AppSettings();
            var a = new AudioDeviceInfo("{a}", "A", "A", EDataFlow.eRender, DeviceState.Active, true, true, 0.5f, false, false, null, null);
            var b = new AudioDeviceInfo("{b}", "B", "B", EDataFlow.eRender, DeviceState.Active, false, false, 0.5f, false, false, null, null);
            var micDevice = Mic("{m}", "Mic", 0.5f);
            int pinChanges = 0, changes = 0;
            DeviceItemViewModel? rowA = null, rowB = null;
            void Refresh() { pinChanges++; rowA!.RefreshPinState(); rowB!.RefreshPinState(); }
            rowA = new DeviceItemViewModel(a, settings.Devices, () => changes++, Refresh);
            rowB = new DeviceItemViewModel(b, settings.Devices, () => changes++, Refresh);
            var rowMic = new DeviceItemViewModel(micDevice, settings.Devices, () => changes++, Refresh);

            rowA.IsPinnedDefault = true;
            Assert.AreEqual("{a}", settings.Devices.PinnedPlaybackDeviceId);
            rowB.IsPinnedDefault = true;
            Assert.AreEqual("{b}", settings.Devices.PinnedPlaybackDeviceId, "Only one device can be the home device");
            Assert.IsFalse(rowA.IsPinnedDefault, "The previously pinned row unchecks itself");
            rowB.IsPinnedDefault = false;
            Assert.IsTrue(settings.Devices.PinnedPlaybackDeviceId == null, "Unchecking removes the pin");
            rowMic.IsPinnedDefault = true;
            Assert.IsTrue(settings.Devices.PinnedPlaybackDeviceId == null, "Pinning a microphone does not touch the playback pin");
            Assert.AreEqual("{m}", settings.Devices.PinnedCaptureDeviceId, "A microphone row pins the microphone");
            Assert.AreEqual(4, pinChanges);

            var extras = new ProExtrasViewModel(settings, () => changes++);
            extras.TrayDoubleClickAction = "OpenFlyout";
            Assert.AreEqual("OpenFlyout", settings.General.TrayDoubleClickAction);
            extras.TrayDoubleClickAction = "bogus";
            Assert.AreEqual("CycleOutput", settings.General.TrayDoubleClickAction, "An unknown value falls back to the default");
        }

        // ------------------------------------------------------------------ peak measuring shared between features (v4 / P0)

        private static void Test_Peak_RefCount()
        {
            var sessions = new MockAudioSessionService();
            sessions.StartPeakMonitoring();      // the flyout opens
            sessions.StartPeakMonitoring();      // smart ducking starts
            sessions.StopPeakMonitoring();       // the flyout closes
            Assert.IsTrue(sessions.IsPeakMonitoringActive, "Still needed by the second user");
            sessions.StopPeakMonitoring();
            Assert.IsFalse(sessions.IsPeakMonitoringActive, "Nobody needs it any more");
            sessions.StopPeakMonitoring();       // an extra stop must not go negative
            sessions.StartPeakMonitoring();
            Assert.IsTrue(sessions.IsPeakMonitoringActive, "A stray stop does not break the next start");
        }

        private static void Test_Peak_DuckingSurvivesFlyout()
        {
            var sessions = new MockAudioSessionService();
            using var engine = new SmartDuckingEngine(sessions, settings: new SmartDuckingSettings { Enabled = true });
            engine.Start();
            Assert.IsTrue(sessions.IsPeakMonitoringActive, "Ducking measures while it runs");

            sessions.StartPeakMonitoring();      // the user opens the flyout...
            sessions.StopPeakMonitoring();       // ...and closes it again
            Assert.IsTrue(sessions.IsPeakMonitoringActive, "Closing the flyout must not blind smart ducking");

            engine.Stop();
            Assert.IsFalse(sessions.IsPeakMonitoringActive, "Ducking gives the measuring back when it stops");
        }

        private static void Test_Peak_FlyoutIdempotent()
        {
            var dev = new MockAudioDeviceService();
            dev.AddDevice(RenderVol("{spk}", "Speakers", 0.5f, isDefault: true));
            var sessions = new MockAudioSessionService();
            var vm = new FlyoutViewModel(dev, sessions, new MockAudioRoutingService(), new MockLicenseService(LicenseStatus.ProLifetime),
                null, new AppSettings(), dispatcher: a => a());
            vm.StartPeakMonitoring();
            vm.StartPeakMonitoring();            // shown twice without hiding in between
            vm.StopPeakMonitoring();
            Assert.IsFalse(sessions.IsPeakMonitoringActive, "One hide releases it, however often it was shown");
            vm.StopPeakMonitoring();             // hidden again: nothing to release
            Assert.IsFalse(sessions.IsPeakMonitoringActive);
        }

        private static void Test_MouseHook_Follows()
        {
            var off = new FocusedAppVolumeScrollSettings { Enabled = false };
            using var hook = new MouseHookService(off);
            Assert.IsFalse(hook.Start(), "Switched off: no hook is installed");
            Assert.IsFalse(hook.IsHookActive);

            hook.ApplySettings(new FocusedAppVolumeScrollSettings { Enabled = true });
            Assert.IsTrue(hook.IsHookActive, "Switched on at runtime: the hook is installed");

            hook.ApplySettings(new FocusedAppVolumeScrollSettings { Enabled = false });
            Assert.IsFalse(hook.IsHookActive, "Switched off again: the hook is removed, not just ignored");

            hook.ApplySettings(new FocusedAppVolumeScrollSettings { Enabled = true, UseMouseWheel = false });
            Assert.IsFalse(hook.IsHookActive, "Without the mouse wheel there is nothing to hook");
        }

        private static (MockAudioDeviceService dev, DefaultDevicePin micPin) CreateMicPin(string pinned = "{micB}")
        {
            var dev = new MockAudioDeviceService();
            dev.AddDevice(RenderVol("{spk}", "Speakers", 0.5f, isDefault: true));
            dev.AddDevice(Mic("{micA}", "Laptop mic", 0.6f, isDefault: true));
            dev.AddDevice(Mic("{micB}", "Studio mic", 0.6f, isDefault: false));
            var mgr = NewSettings();
            mgr.CurrentSettings.Devices.PinnedCaptureDeviceId = pinned;
            var pin = new DefaultDevicePin(dev, mgr, new MockLicenseService(LicenseStatus.ProLifetime), (_, a) => a(), flow: EDataFlow.eCapture);
            pin.Start();
            return (dev, pin);
        }

        private static string? DefaultMicId(MockAudioDeviceService dev) =>
            dev.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole)?.Id;

        private static void Test_MicPin()
        {
            var (dev, pin) = CreateMicPin();
            Assert.AreEqual("{micB}", DefaultMicId(dev), "At start the pinned microphone becomes the default");

            dev.SimulateExternalDefaultChange("{micA}");           // a VR headset / Bluetooth headset grabs the mic
            Assert.AreEqual("{micB}", DefaultMicId(dev), "...and the pinned microphone is put back");

            dev.SetDefaultDevice("{micA}", ERole.eConsole);         // the user picks the other mic through the app
            Assert.AreEqual("{micA}", DefaultMicId(dev), "A choice made through the app is respected");

            dev.SimulateExternalDefaultChange("{spk}");              // a playback device changing is not its business
            Assert.AreEqual("{micA}", DefaultMicId(dev), "The microphone pin ignores playback devices");
            pin.Dispose();

            var (dev2, pin2) = CreateMicPin(pinned: "");
            dev2.SimulateExternalDefaultChange("{micB}");
            Assert.AreEqual("{micB}", DefaultMicId(dev2), "No pin -> left to Windows");
            pin2.Dispose();
        }

        private static void Test_DeviceSwitch()
        {
            var dev = new MockAudioDeviceService();
            dev.AddDevice(RenderVol("{spk}", "Speakers", 0.5f, isDefault: true));   // default for media AND calls
            dev.AddDevice(RenderVol("{hp}", "Headphones", 0.3f));
            dev.AddDevice(RenderVol("{tv}", "TV", 0.3f));

            DeviceSwitch.SetOutput(dev, "{hp}", linkCommunications: true);
            Assert.AreEqual("{hp}", dev.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)!.Id);
            Assert.AreEqual("{hp}", dev.GetDefaultDevice(EDataFlow.eRender, ERole.eCommunications)!.Id,
                "Calls were on the media device, so they move with it (like Windows' own \"Set default\")");

            dev.SetDefaultDevice("{tv}", ERole.eCommunications);     // the user chose a separate call device
            DeviceSwitch.SetOutput(dev, "{spk}", linkCommunications: true);
            Assert.AreEqual("{spk}", dev.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)!.Id);
            Assert.AreEqual("{tv}", dev.GetDefaultDevice(EDataFlow.eRender, ERole.eCommunications)!.Id,
                "A call device the user set separately is left alone");

            var dev2 = new MockAudioDeviceService();
            dev2.AddDevice(RenderVol("{spk}", "Speakers", 0.5f, isDefault: true));
            dev2.AddDevice(RenderVol("{hp}", "Headphones", 0.3f));
            DeviceSwitch.SetOutput(dev2, "{hp}", linkCommunications: false);
            Assert.AreEqual("{spk}", dev2.GetDefaultDevice(EDataFlow.eRender, ERole.eCommunications)!.Id,
                "With the setting off only the media device moves");

            Assert.IsTrue(new AppSettings().Devices.KeepCommunicationsLinked, "On by default: it matches what Windows does itself");
        }

        private static void Test_Settings_MicPin()
        {
            var settings = new AppSettings();
            var micA = Mic("{ma}", "Mic A", 0.5f);
            var micB = Mic("{mb}", "Mic B", 0.5f);
            var spk = RenderVol("{s}", "Speakers", 0.5f, isDefault: true);
            DeviceItemViewModel? a = null, b = null, speakers = null;
            void Refresh() { a!.RefreshPinState(); b!.RefreshPinState(); speakers!.RefreshPinState(); }
            a = new DeviceItemViewModel(micA, settings.Devices, () => { }, Refresh);
            b = new DeviceItemViewModel(micB, settings.Devices, () => { }, Refresh);
            speakers = new DeviceItemViewModel(spk, settings.Devices, () => { }, Refresh);

            a.IsPinnedDefault = true;
            Assert.AreEqual("{ma}", settings.Devices.PinnedCaptureDeviceId, "A microphone row pins the microphone");
            Assert.IsTrue(settings.Devices.PinnedPlaybackDeviceId == null, "...not the playback device");
            b.IsPinnedDefault = true;
            Assert.AreEqual("{mb}", settings.Devices.PinnedCaptureDeviceId, "Only one microphone can be pinned");
            Assert.IsFalse(a.IsPinnedDefault, "The previous one unchecks itself");

            speakers.IsPinnedDefault = true;
            Assert.AreEqual("{s}", settings.Devices.PinnedPlaybackDeviceId, "Playback and recording are pinned independently");
            Assert.AreEqual("{mb}", settings.Devices.PinnedCaptureDeviceId, "Pinning a speaker does not disturb the microphone pin");
        }

        private static AudioDeviceInfo Dev(string id, string name, float volume, bool isDefault = false, bool bluetooth = false,
            string? icon = null, bool muted = false) =>
            new(id, name, name, EDataFlow.eRender, DeviceState.Active, isDefault, isDefault, volume, muted, false, null, icon, bluetooth);

        private static void Test_Ease()
        {
            Assert.AreEqual(0.0, AudioMath.EaseOutCubic(0));
            Assert.AreEqual(1.0, AudioMath.EaseOutCubic(1));
            Assert.AreEqual(0.875, AudioMath.EaseOutCubic(0.5), "1 - (1 - 0.5)^3");
            Assert.AreEqual(0.0, AudioMath.EaseOutCubic(-3), "Below 0 is clamped");
            Assert.AreEqual(1.0, AudioMath.EaseOutCubic(9), "Above 1 is clamped");
            Assert.AreEqual(0.0, AudioMath.EaseOutCubic(double.NaN), "NaN never escapes");
            double last = -1;
            for (int i = 0; i <= 100; i++)
            {
                double v = AudioMath.EaseOutCubic(i / 100.0);
                Assert.IsTrue(v >= last, "The curve never goes backwards");
                last = v;
            }
            Assert.IsTrue(AudioMath.EaseOutCubic(0.1) > 0.25, "It starts quickly (that is the ease-out)");
        }

        private static void Test_DeviceKinds()
        {
            Assert.IsTrue(DeviceKinds.IsPersonalAudio(Dev("{a}", "Headphones (Realtek)", 0.5f)));
            Assert.IsTrue(DeviceKinds.IsPersonalAudio(Dev("{b}", "WH-1000XM5", 0.5f, bluetooth: true)), "A Bluetooth output is usually a headset");
            Assert.IsFalse(DeviceKinds.IsPersonalAudio(Dev("{c}", "JBL Boombox Speaker", 0.5f, bluetooth: true)), "...unless it calls itself a speaker");
            Assert.IsFalse(DeviceKinds.IsPersonalAudio(Dev("{d}", "Speakers (Realtek)", 0.5f)));
            Assert.IsFalse(DeviceKinds.IsPersonalAudio(Dev("{e}", "LG TV (NVIDIA High Definition Audio)", 0.5f)));
            Assert.IsTrue(DeviceKinds.IsPersonalAudio(Dev("{f}", "USB DAC", 0.5f, icon: "Headphones")), "The icon the user chose wins");
            Assert.IsFalse(DeviceKinds.IsPersonalAudio(Dev("{g}", "Tai nghe gia dinh", 0.5f, icon: "Speakers")), "...in both directions");
            Assert.IsFalse(DeviceKinds.IsPersonalAudio(Mic("{m}", "Headset Microphone", 0.5f)), "Only playback devices count");
            Assert.IsFalse(DeviceKinds.IsPersonalAudio(null));
        }

        /// <summary>A fade rig: instant background work, time that moves 0.1 s per wait, every volume write recorded.</summary>
        private static (MockAudioDeviceService dev, SafeTransition fade, List<float> writes, Action<Action<int>> onStep, SettingsManager mgr)
            CreateFade(LicenseStatus license = LicenseStatus.ProLifetime, bool noticeShown = true, bool enabled = true,
                bool headphonesPresentAtStart = true, Action<int>? duringStep = null)
        {
            var dev = new MockAudioDeviceService();
            dev.AddDevice(Dev("{spk}", "Speakers", 0.50f, isDefault: true));
            if (headphonesPresentAtStart) dev.AddDevice(Dev("{hp}", "Headphones", 0.70f));
            dev.AddDevice(Dev("{tv}", "LG TV", 0.40f));
            var mgr = NewSettings();
            mgr.CurrentSettings.Devices.SafeTransitionNoticeShown = noticeShown;
            mgr.CurrentSettings.Devices.SafeTransitionEnabled = enabled;

            double clock = 0; int steps = 0;
            Action<int>? hook = duringStep;
            var fade = new SafeTransition(dev, mgr, new MockLicenseService(license),
                runBackground: a => a(), clock: () => new DateTime(2026, 11, 10, 12, 0, 0, DateTimeKind.Utc),
                elapsedSeconds: () => clock, wait: _ => { clock += 0.1; steps++; hook?.Invoke(steps); });
            var writes = new List<float>();
            dev.DeviceVolumeChanged += (_, e) => { if (e.DeviceId == "{hp}") writes.Add(e.Volume); };
            fade.Start();
            return (dev, fade, writes, h => hook = h, mgr);
        }

        private static void Test_Safe_Fade()
        {
            var (dev, fade, writes, _, _) = CreateFade();
            int completed = 0;
            fade.Completed += (_, _) => completed++;

            dev.SetDefaultDevice("{hp}", ERole.eMultimedia);          // speakers -> headphones

            Assert.IsTrue(writes.Count >= 8, $"The volume moves in many small steps, got {writes.Count}");
            Assert.AreEqual(0f, writes[0], "It starts silent: no blast while the fade is set up");
            for (int i = 1; i < writes.Count; i++)
                Assert.IsTrue(writes[i] >= writes[i - 1] - 0.0001f, "The volume only goes up during the fade");
            Assert.AreEqual(0.70f, writes[^1], "It ends exactly at the level the headphones had");
            Assert.AreEqual(1, completed);
            Assert.IsFalse(VolumeRampGuard.IsRamping("{hp}"), "The ramp marker is released afterwards");
            fade.Dispose();
        }

        private static void Test_Safe_Gating()
        {
            // headphones -> speakers: loud room, nothing to protect
            var (dev1, fade1, writes1, _, _) = CreateFade();
            dev1.SetDefaultDevice("{hp}", ERole.eMultimedia);
            writes1.Clear();
            dev1.SetDefaultDevice("{spk}", ERole.eMultimedia);
            dev1.SetDefaultDevice("{tv}", ERole.eMultimedia);
            Assert.AreEqual(0, writes1.Count, "Only speaker -> headphones fades; the other direction never does");
            fade1.Dispose();

            var (dev2, fade2, writes2, _, _) = CreateFade(noticeShown: false);
            dev2.SetDefaultDevice("{hp}", ERole.eMultimedia);
            Assert.AreEqual(0, writes2.Count, "Nothing happens before the user has been told");
            fade2.Dispose();

            var (dev3, fade3, writes3, _, _) = CreateFade(enabled: false);
            dev3.SetDefaultDevice("{hp}", ERole.eMultimedia);
            Assert.AreEqual(0, writes3.Count, "Setting off");
            fade3.Dispose();

            var (dev4, fade4, writes4, _, _) = CreateFade(LicenseStatus.Free);
            dev4.SetDefaultDevice("{hp}", ERole.eMultimedia);
            Assert.AreEqual(0, writes4.Count, "Pro feature");
            fade4.Dispose();

            var (dev5, fade5, writes5, _, _) = CreateFade(headphonesPresentAtStart: false);
            dev5.AddDevice(Dev("{hp}", "Headphones", 0.70f));         // just connected: volume memory's business
            dev5.SetDefaultDevice("{hp}", ERole.eMultimedia);
            Assert.AreEqual(0, writes5.Count, "A device that has just appeared is not faded");
            fade5.Dispose();
        }

        private static void Test_Safe_UserTakesOver()
        {
            MockAudioDeviceService? deviceRef = null;
            var (dev, fade, writes, _, _) = CreateFade(duringStep: step =>
            {
                if (step == 4) deviceRef!.SetMasterVolume("{hp}", 0.95f);   // the user grabs the volume key mid-fade
            });
            deviceRef = dev;
            int completed = 0;
            fade.Completed += (_, _) => completed++;

            dev.SetDefaultDevice("{hp}", ERole.eMultimedia);

            Assert.AreEqual(0, completed, "A fade the user interrupted is not 'completed'");
            Assert.AreEqual(0.95f, writes[^1], "The user's level is left exactly as they set it");
            fade.Dispose();
        }

        private static (MockAudioDeviceService dev, SleepTimerService timer, Func<int> pauses, DateTime t0) CreateSleep(
            LicenseStatus license = LicenseStatus.ProLifetime)
        {
            var dev = new MockAudioDeviceService();
            dev.AddDevice(Dev("{spk}", "Speakers", 0.80f, isDefault: true));
            int pauses = 0;
            var t0 = new DateTime(2026, 11, 10, 22, 0, 0, DateTimeKind.Utc);
            var now = t0;
            var timer = new SleepTimerService(dev, () => { pauses++; return System.Threading.Tasks.Task.CompletedTask; },
                new MockLicenseService(license), () => now, autoTick: false);
            return (dev, timer, () => pauses, t0);
        }

        private static void Test_Sleep_Full()
        {
            var (dev, timer, pauses, t0) = CreateSleep();
            var states = new List<SleepTimerState>();
            int finished = 0;
            timer.StateChanged += (_, st) => states.Add(st);
            timer.Finished += (_, _) => finished++;

            Assert.IsTrue(timer.Start(TimeSpan.FromMinutes(10)));
            Assert.AreEqual(SleepTimerState.Waiting, timer.State);

            timer.Tick(t0.AddMinutes(9));                               // still 60 s to go: not yet fading
            Assert.AreEqual(SleepTimerState.Waiting, timer.State);
            Assert.AreEqual(0.80f, VolumeOf(dev, "{spk}"), "The volume is untouched until the last stretch");

            timer.Tick(t0.AddMinutes(9).AddSeconds(45));                // 15 s left of the 30 s fade: half way
            Assert.AreEqual(SleepTimerState.Fading, timer.State);
            Assert.IsTrue(Math.Abs(VolumeOf(dev, "{spk}") - 0.40f) < 0.02f, $"Half way through the fade, got {VolumeOf(dev, "{spk}")}");
            Assert.IsTrue(VolumeRampGuard.IsRamping("{spk}"), "Volume memory is told not to record the fade");

            timer.Tick(t0.AddMinutes(9).AddSeconds(59));
            Assert.IsTrue(VolumeOf(dev, "{spk}") < 0.05f, "Almost silent at the end");
            Assert.AreEqual(0, pauses(), "Not paused before the end");

            timer.Tick(t0.AddMinutes(10));
            Assert.AreEqual(1, pauses(), "At the end the media is paused, once");
            Assert.AreEqual(0.80f, VolumeOf(dev, "{spk}"), "...and the volume is put back so tomorrow's first song is not silent");
            Assert.AreEqual(SleepTimerState.Idle, timer.State);
            Assert.AreEqual(1, finished);
            Assert.IsFalse(VolumeRampGuard.IsRamping("{spk}"), "Marker released");
            Assert.AreEqual(3, states.Count, "Waiting, Fading, Idle");

            timer.Tick(t0.AddMinutes(11));
            Assert.AreEqual(1, pauses(), "An idle timer does nothing");
            timer.Dispose();
        }

        private static void Test_Sleep_Cancel()
        {
            var (dev, timer, pauses, t0) = CreateSleep();
            timer.Start(TimeSpan.FromMinutes(10));
            timer.Cancel();
            timer.Tick(t0.AddMinutes(11));
            Assert.AreEqual(0, pauses(), "A cancelled timer never pauses anything");

            timer.Start(TimeSpan.FromMinutes(10));
            timer.Tick(t0.AddMinutes(9).AddSeconds(50));
            Assert.IsTrue(VolumeOf(dev, "{spk}") < 0.5f, "Fading");
            timer.Cancel();
            Assert.AreEqual(0.80f, VolumeOf(dev, "{spk}"), "Cancelling mid-fade puts the volume back (not left half-way)");

            timer.Start(TimeSpan.FromMinutes(10));
            timer.Tick(t0.AddMinutes(9).AddSeconds(40));
            dev.SetMasterVolume("{spk}", 0.95f);                       // the user is still awake and turns it up
            timer.Tick(t0.AddMinutes(9).AddSeconds(50));
            Assert.AreEqual(SleepTimerState.Idle, timer.State, "Touching the volume means you are awake: the timer stops");
            Assert.AreEqual(0.95f, VolumeOf(dev, "{spk}"), "...and the volume stays exactly where the user set it");
            Assert.AreEqual(0, pauses());
            timer.Dispose();
        }

        private static void Test_Sleep_Gate()
        {
            var (_, free, _, _) = CreateSleep(LicenseStatus.Free);
            Assert.IsFalse(free.Start(TimeSpan.FromMinutes(30)), "Pro feature");
            Assert.AreEqual(SleepTimerState.Idle, free.State);
            free.Dispose();

            var (_, timer, _, t0) = CreateSleep();
            timer.Start(TimeSpan.FromSeconds(1));
            Assert.AreEqual(SleepTimerService.MinDuration, timer.Remaining, "Very short timers are raised to the minimum");
            timer.Start(TimeSpan.FromDays(3));
            Assert.AreEqual(SleepTimerService.MaxDuration, timer.Remaining, "...and very long ones capped");
            Assert.AreEqual(t0 + SleepTimerService.MaxDuration, timer.EndsAtUtc, "The end time is reported");
            timer.Cancel();
            Assert.IsTrue(timer.EndsAtUtc == null, "No end time without a timer");
            timer.Dispose();
        }

        private static void Test_Drag_RouteToDevice()
        {
            var vm = new QuickAudioSwitcher.ViewModels.FlyoutSessionViewModel { GroupKey = "spotify", ProcessName = "spotify" };
            var def = QuickAudioSwitcher.ViewModels.RoutingDeviceOption.CreateDefault("Default");
            var hp = new QuickAudioSwitcher.ViewModels.RoutingDeviceOption { Id = "{hp}", DisplayName = "Headphones" };
            vm.UpdateAvailableDevices([def, hp], null);

            Assert.IsTrue(vm.RouteToDevice("{hp}"), "Dropping an app on a listed device routes it");
            Assert.AreEqual("{hp}", vm.SelectedPlaybackDevice!.Id);
            Assert.IsFalse(vm.RouteToDevice("{gone}"), "A device that is not offered is ignored");
            Assert.IsFalse(vm.RouteToDevice(""), "Empty id is ignored");

            var sys = new QuickAudioSwitcher.ViewModels.FlyoutSessionViewModel { GroupKey = "#systemsounds" };
            sys.UpdateAvailableDevices([def, hp], null);
            Assert.IsFalse(sys.RouteToDevice("{hp}"), "System sounds cannot be routed");
        }

        private static void Test_Promo_End()
        {
            var fresh = new LicenseSettings();
            Assert.IsFalse(PromoEndNotice.ShouldShow(fresh, false), "A brand new install has nothing to apologise for");

            var existing = new LicenseSettings { TrialOfferShown = true };
            Assert.IsTrue(PromoEndNotice.ShouldShow(existing, false), "People who have used the app see it");
            Assert.IsTrue(PromoEndNotice.ShouldShow(fresh, true), "...as do Pro users");
            Assert.IsTrue(PromoEndNotice.ShouldShow(new LicenseSettings { IsTrialStarted = true }, false));

            existing.PromoEndNoticeShownUtc = DateTime.UtcNow;
            Assert.IsFalse(PromoEndNotice.ShouldShow(existing, true), "Only once");

            Assert.AreEqual(new DateTime(2026, 11, 13), PromoEndNotice.OfferEndsOn(new DateTime(2026, 11, 10, 22, 30, 0)), "3 more days");
        }

        private static void Test_FreePro_Cutoff()
        {
            var t0 = new DateTime(2026, 11, 10, 12, 0, 0, DateTimeKind.Utc);
            var cutoff = FreeProProgram.NewCutoff(t0);
            Assert.AreEqual(t0.AddDays(3), cutoff);

            // A trial that started a week ago would run 23 more days: it now stops at the cutoff.
            var started = t0.AddDays(-7);
            Assert.AreEqual(cutoff, FreeProProgram.EffectiveTrialEnd(started, 30, cutoff));
            // A trial that would end before the cutoff anyway is unchanged.
            var old = t0.AddDays(-29);
            Assert.AreEqual(old.AddDays(30), FreeProProgram.EffectiveTrialEnd(old, 30, cutoff));
            // Without a cutoff nothing changes.
            Assert.AreEqual(started.AddDays(30), FreeProProgram.EffectiveTrialEnd(started, 30, null));

            Assert.IsFalse(FreeProProgram.IsOver(cutoff, t0.AddDays(2.9)));
            Assert.IsTrue(FreeProProgram.IsOver(cutoff, t0.AddDays(3)));
            Assert.IsFalse(FreeProProgram.IsOver(null, t0.AddDays(99)));

            // The earlier date always wins, so deleting settings.json cannot push the end date out.
            Assert.AreEqual(cutoff, FreeProProgram.Earliest(cutoff, cutoff.AddDays(10)));
            Assert.AreEqual(cutoff, FreeProProgram.Earliest(null, cutoff));
        }

        private static void Test_Radial()
        {
            const double dz = 20;
            Assert.AreEqual(RadialAction.None, RadialWheel.ActionAt(5, -5, dz), "Inside the hub nothing is chosen");
            Assert.AreEqual(RadialAction.Headphones, RadialWheel.ActionAt(0, -100, dz), "12 o'clock");
            Assert.AreEqual(RadialAction.Headphones, RadialWheel.ActionAt(30, -100, dz), "A little right of up is still headphones");
            Assert.AreEqual(RadialAction.Speakers, RadialWheel.ActionAt(100, 0, dz), "3 o'clock");
            Assert.AreEqual(RadialAction.MicMute, RadialWheel.ActionAt(0, 100, dz), "6 o'clock (screen y grows downward)");
            Assert.AreEqual(RadialAction.AppVolumeDown, RadialWheel.ActionAt(-100, 0, dz), "9 o'clock");
            Assert.AreEqual(RadialAction.Speakers, RadialWheel.ActionAt(100, -90, dz), "Between 12 and 3, past 45 degrees: speakers");
            Assert.AreEqual(RadialAction.Headphones, RadialWheel.ActionAt(-10, -100, dz), "Slightly left of up wraps to headphones");

            var devices = new List<AudioDeviceInfo>
            {
                Dev("{spk}", "Speakers", 0.5f, isDefault: true),
                Dev("{hp}", "Headphones", 0.5f),
                Dev("{tv}", "HDMI TV", 0.5f),
            };
            Assert.AreEqual("{hp}", RadialWheel.PickOutput(devices, true, "{spk}")!.Id, "Headphones slice picks the headphones");
            Assert.IsTrue(RadialWheel.PickOutput(devices, false, "{spk}") == null, "Already on speakers: nothing to do");
            Assert.AreEqual("{spk}", RadialWheel.PickOutput(devices, false, "{hp}")!.Id, "From headphones to the first speaker");
            Assert.IsTrue(RadialWheel.PickOutput(devices.Where(d => d.Id != "{hp}"), true, "{spk}") == null, "No headphones connected");
        }

        private static void Test_IslandPlacement()
        {
            // 1920 px wide main screen at 100 %: a 420 DIP window is centred, 6 DIP below the top.
            Assert.AreEqual((750, 6), IslandPlacement.TopCenter(0, 0, 1920, 1.0, 420, 6));
            // 150 %: the window is 630 px wide and the gap 9 px.
            Assert.AreEqual((645, 9), IslandPlacement.TopCenter(0, 0, 1920, 1.5, 420, 6));
            // A second screen to the right of the first, with a taskbar at the top (work area starts 48 px down).
            Assert.AreEqual((1920 + 750, 48 + 6), IslandPlacement.TopCenter(1920, 48, 1920, 1.0, 420, 6));
            // A screen left of the main one has negative coordinates.
            Assert.AreEqual((-1920 + 750, 6), IslandPlacement.TopCenter(-1920, 0, 1920, 1.0, 420, 6));
            // Nonsense input does not escape.
            Assert.AreEqual((750, 6), IslandPlacement.TopCenter(0, 0, 1920, 0, 420, 6), "Scale 0 falls back to 100 %");
            Assert.AreEqual(200, IslandPlacement.TopCenter(0, 0, 1920, 1.0, 420, 99999).Y, "Offset is capped");

            Assert.AreEqual("Cursor", IslandScreenMode.Normalize("cursor"));
            Assert.AreEqual("Primary", IslandScreenMode.Normalize("whatever"));
            Assert.AreEqual("Primary", IslandScreenMode.Normalize(null));
            var d = new DynamicIslandSettings();
            Assert.IsTrue(d.ShowRest, "The resting pill is the default look");
            Assert.AreEqual("Primary", d.ScreenMode);
        }

        private static void Test_Rescan()
        {
            // Real endpoint enumerator: after a rescan the same devices must be there and listeners must hear about it.
            using var svc = new AudioDeviceService(new SettingsManager(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "qas_rescan_" + Guid.NewGuid().ToString("N"))));
            var before = svc.GetActiveDevices(EDataFlow.eRender).Select(d => d.Id).OrderBy(x => x).ToList();
            int changed = 0;
            svc.DevicesChanged += (_, _) => changed++;

            svc.Rescan();
            svc.Rescan();   // twice in a row must be harmless

            var after = svc.GetActiveDevices(EDataFlow.eRender).Select(d => d.Id).OrderBy(x => x).ToList();
            Assert.AreEqual(before.Count, after.Count, "Same number of playback devices after a rescan");
            Assert.IsTrue(before.SequenceEqual(after), "Same devices after a rescan");
            Assert.IsTrue(changed >= 2, "Listeners are told after every rescan");
        }

        private static void Test_Island_Hover()
        {
            var t = new DateTime(2026, 11, 12, 9, 0, 0, DateTimeKind.Utc);
            var m = new IslandStateMachine();
            Assert.IsTrue(m.NextDeadline == null, "Nothing pending while idle: no polling");

            m.PointerEntered(t);
            m.Tick(t.AddMilliseconds(100));
            Assert.AreEqual(IslandState.Rest, m.State, "Not yet: the pointer must rest for 150 ms");
            m.Tick(t.AddMilliseconds(150));
            Assert.AreEqual(IslandState.Peek, m.State);

            m.PointerLeft(t.AddSeconds(1));
            m.Tick(t.AddSeconds(1).AddMilliseconds(399));
            Assert.AreEqual(IslandState.Peek, m.State, "Stays open for 400 ms after leaving");
            m.PointerEntered(t.AddSeconds(1).AddMilliseconds(399));
            m.Tick(t.AddSeconds(3));
            Assert.AreEqual(IslandState.Peek, m.State, "Coming back cancels the shrink");
            m.PointerLeft(t.AddSeconds(3));
            m.Tick(t.AddSeconds(3).AddMilliseconds(400));
            Assert.AreEqual(IslandState.Rest, m.State);

            var t2 = t.AddMinutes(1);
            m.PointerEntered(t2);
            m.PointerLeft(t2.AddMilliseconds(80));
            m.Tick(t2.AddSeconds(1));
            Assert.AreEqual(IslandState.Rest, m.State, "A brush past is ignored");

            var t3 = t.AddMinutes(2);
            m.PointerEntered(t3, canPeek: false);
            m.Tick(t3.AddSeconds(1));
            Assert.AreEqual(IslandState.Rest, m.State, "The music pill opens its own card: no peek");
        }

        private static void Test_Island_Notice()
        {
            var t = new DateTime(2026, 11, 12, 9, 0, 0, DateTimeKind.Utc);
            var m = new IslandStateMachine();
            var absorbed = new List<IslandNotice>();
            m.NoticeAbsorbed += absorbed.Add;

            m.Notify(new IslandNotice("device", "Playing", "Sony WH-1000XM5"), t);
            Assert.AreEqual(IslandState.Notice, m.State);
            m.Tick(t.AddMilliseconds(2499));
            Assert.AreEqual(IslandState.Notice, m.State);
            m.Tick(t.AddMilliseconds(2500));
            Assert.AreEqual(IslandState.Rest, m.State, "Collapses after 2.5 s");

            m.Notify(new IslandNotice("a", "A", "old"), t);
            m.Notify(new IslandNotice("b", "B", "new"), t.AddSeconds(2));
            Assert.AreEqual("new", m.Notice!.Text);
            m.Tick(t.AddSeconds(4));
            Assert.AreEqual(IslandState.Notice, m.State, "Timer restarted by the newer notice");
            m.Tick(t.AddSeconds(4.6));
            Assert.AreEqual(IslandState.Rest, m.State);

            m.Notify(new IslandNotice("plug", "Connected", "AirPods", ActionLabel: "Use now", ActionDeviceId: "{ap}"), t.AddMinutes(1));
            m.Tick(t.AddMinutes(1).AddSeconds(4.9));
            Assert.AreEqual(IslandState.Notice, m.State, "A notice with a button stays 5 s");
            m.Tick(t.AddMinutes(1).AddSeconds(5));
            Assert.AreEqual(IslandState.Rest, m.State);

            var t2 = t.AddMinutes(2);
            m.Notify(new IslandNotice("x", "X", "y"), t2);
            m.PointerEntered(t2.AddMilliseconds(300));
            Assert.AreEqual(IslandState.Peek, m.State, "Pointer entering during a notice turns it into a peek");
            m.Tick(t2.AddSeconds(10));
            Assert.AreEqual(IslandState.Peek, m.State, "The auto-collapse timer is gone");

            m.Notify(new IslandNotice("vol", "Volume", "40%"), t2.AddSeconds(11));
            Assert.AreEqual(IslandState.Peek, m.State, "A notice never interrupts a peek");
            Assert.AreEqual(1, absorbed.Count);

            m.Reset();
            for (int i = 0; i < 10; i++) m.Notify(new IslandNotice("k", "K", "n" + i), t2.AddMinutes(1).AddMilliseconds(i * 50));
            Assert.AreEqual("n9", m.Notice!.Text, "A burst keeps only the newest");
            Assert.AreEqual(IslandState.Notice, m.State);

            // The full panel: a click opens it from any shape, hovering and notices do not disturb it, closing returns to rest.
            var t3 = t2.AddMinutes(5);
            m.Reset();
            m.Click(t3);
            Assert.AreEqual(IslandState.Panel, m.State);
            Assert.IsTrue(m.NextDeadline == null, "No timers while the panel is open");
            m.PointerEntered(t3.AddSeconds(1));
            m.PointerLeft(t3.AddSeconds(2));
            m.Tick(t3.AddSeconds(30));
            Assert.AreEqual(IslandState.Panel, m.State, "Moving the pointer does not close the panel");
            int before = absorbed.Count;
            m.Notify(new IslandNotice("vol", "Volume", "10%"), t3.AddSeconds(31));
            Assert.AreEqual(IslandState.Panel, m.State, "A notice does not interrupt the panel");
            Assert.AreEqual(before + 1, absorbed.Count);
            m.ClosePanel();
            Assert.AreEqual(IslandState.Rest, m.State);
            m.Notify(new IslandNotice("n", "N", "m"), t3.AddMinutes(1));
            m.Click(t3.AddMinutes(1).AddSeconds(1));
            Assert.AreEqual(IslandState.Panel, m.State, "Clicking during a notice opens the panel");
            Assert.IsTrue(m.Notice == null && m.NextDeadline == null, "...and cancels the notice timer");
        }

        private static void Test_DeviceChanges()
        {
            AudioDeviceInfo Out(string id, string name) => Dev(id, name, 0.5f);
            AudioDeviceInfo In(string id, string name) =>
                new(id, name, name, EDataFlow.eCapture, DeviceState.Active, false, false, 0.5f, false, false, null, null, false);

            var det = new DeviceChangeDetector();
            var spk = Out("{spk}", "Speakers");
            var mic = In("{mic}", "Blue Yeti");

            Assert.AreEqual(0, det.Update([spk, mic], "{spk}", "{mic}").Count, "The first snapshot only primes: no start-up noise");
            Assert.AreEqual(0, det.Update([spk, mic], "{spk}", "{mic}").Count, "A rescan that finds the same devices says nothing");

            var ap = Out("{ap}", "AirPods Pro");
            var plug = det.Update([spk, mic, ap], "{spk}", "{mic}");
            Assert.AreEqual(1, plug.Count);
            Assert.AreEqual(DeviceChangeKind.Plugged, plug[0].Kind);
            Assert.AreEqual("AirPods Pro", plug[0].Name);

            var det2 = new DeviceChangeDetector();
            det2.Update([spk], "{spk}", null);
            var auto = det2.Update([spk, ap], "{ap}", null);
            Assert.AreEqual(1, auto.Count, "Windows switched by itself: only the default announcement");
            Assert.AreEqual(DeviceChangeKind.DefaultChanged, auto[0].Kind);
            Assert.AreEqual("AirPods Pro", auto[0].Name);

            det.Update([spk, mic, ap], "{ap}", "{mic}");
            var unplug = det.Update([spk, mic], "{spk}", "{mic}");
            Assert.AreEqual(1, unplug.Count, "Unplug + default move is one announcement");
            Assert.AreEqual(DeviceChangeKind.UnpluggedWasDefault, unplug[0].Kind);
            Assert.AreEqual("AirPods Pro", unplug[0].Name);
            Assert.AreEqual("Speakers", unplug[0].ReplacementName);

            det.Update([spk, mic, ap], "{spk}", "{mic}");
            Assert.AreEqual(0, det.Update([spk, mic], "{spk}", "{mic}").Count, "Unplugging something not in use is silent");

            var mic2 = In("{mic2}", "Headset mic");
            det.Update([spk, mic, mic2], "{spk}", "{mic}");
            var micChange = det.Update([spk, mic, mic2], "{spk}", "{mic2}");
            Assert.AreEqual(1, micChange.Count);
            Assert.AreEqual(EDataFlow.eCapture, micChange[0].Flow);
            Assert.AreEqual("Headset mic", micChange[0].Name);

            for (int i = 0; i < 10; i++)
            {
                Assert.AreEqual(1, det.Update([spk, mic, mic2, ap], "{spk}", "{mic2}").Count, "plug " + i);
                Assert.AreEqual(0, det.Update([spk, mic, mic2], "{spk}", "{mic2}").Count, "unplug (not in use) " + i);
            }
        }

        private static void Test_IslandSettings()
        {
            var d = new DynamicIslandSettings();
            Assert.AreEqual(2.5, d.NoticeSeconds, "Default 2.5 s");
            d.NoticeSeconds = 0.2;
            Assert.AreEqual(1.5, d.NoticeSeconds, "Lower limit 1.5 s");
            d.NoticeSeconds = 99;
            Assert.AreEqual(5.0, d.NoticeSeconds, "Upper limit 5 s");
            d.NoticeSeconds = double.NaN;
            Assert.AreEqual(2.5, d.NoticeSeconds, "NaN falls back to the default");
            Assert.IsTrue(d.NoticeDeviceChange && d.NoticePlugUnplug, "Every notice type is on by default");

            var h = new HotkeysSettings();
            Assert.AreEqual("A", h.IslandQuickSwitch.Key);
            Assert.IsTrue(h.IslandQuickSwitch.Modifiers.SequenceEqual(["Ctrl", "Alt"]));
            Assert.IsFalse(HotkeyHelper.AreChordsEqual(h.IslandQuickSwitch, h.RadialWheel), "No clash with the radial wheel");
            Assert.IsFalse(HotkeyHelper.AreChordsEqual(h.IslandQuickSwitch, h.CycleOutputDevices), "No clash with the cycle shortcut");

            // Everything survives a restart (save to disk, load again).
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "qas_island_" + Guid.NewGuid().ToString("N"));
            var mgr = new SettingsManager(dir);
            var cfg = mgr.CurrentSettings;
            cfg.DynamicIsland.ScreenMode = "Cursor";
            cfg.DynamicIsland.NoticeSeconds = 4;
            cfg.DynamicIsland.NoticePlugUnplug = false;
            cfg.DynamicIsland.ShowRest = false;
            cfg.Devices.FavoriteRenderDeviceIds.Add("{fav}");
            cfg.Hotkeys.IslandQuickSwitch = new HotkeyBinding(["Ctrl", "Shift"], "J", true);
            mgr.SaveSettingsAsync(cfg).GetAwaiter().GetResult();

            var reloaded = new SettingsManager(dir).CurrentSettings;
            Assert.AreEqual("Cursor", reloaded.DynamicIsland.ScreenMode);
            Assert.AreEqual(4.0, reloaded.DynamicIsland.NoticeSeconds);
            Assert.IsFalse(reloaded.DynamicIsland.NoticePlugUnplug);
            Assert.IsFalse(reloaded.DynamicIsland.ShowRest);
            Assert.IsTrue(reloaded.Devices.FavoriteRenderDeviceIds.Contains("{fav}"));
            Assert.AreEqual("J", reloaded.Hotkeys.IslandQuickSwitch.Key);
        }

        private static void Test_DeviceNames()
        {
            var a = Dev("{a}", "USB Audio", 0.5f);
            var b = Dev("{b}", "USB Audio", 0.5f);
            var c = Dev("{c}", "usb audio", 0.5f);
            var d = Dev("{d}", "Speakers", 0.5f);
            var names = DeviceNames.Disambiguate([a, b, c, d]);
            Assert.AreEqual("USB Audio", names["{a}"], "The first keeps its name");
            Assert.AreEqual("USB Audio (2)", names["{b}"]);
            Assert.AreEqual("usb audio (3)", names["{c}"], "Names are compared ignoring case");
            Assert.AreEqual("Speakers", names["{d}"], "Unique names are untouched");

            var alias = new AudioDeviceInfo("{e}", "Realtek", "Realtek", EDataFlow.eRender, DeviceState.Active, false, false, 0.5f, false, false, "Desk speakers", null, false);
            Assert.AreEqual("Desk speakers", DeviceNames.Disambiguate([alias])["{e}"], "The name the user chose wins");
        }

        private static void Test_Trimmer()
        {
            bool busy = true;
            using var trimmer = new QuickAudioSwitcher.Services.MemoryTrimmer(() => busy, () => { }, TimeSpan.FromMilliseconds(40));
            trimmer.TrimSoon();
            System.Threading.Thread.Sleep(250);
            Assert.AreEqual(0, trimmer.TrimCount, "Nothing is trimmed while a window is in use");

            busy = false;
            for (int i = 0; i < 40 && trimmer.TrimCount == 0; i++) System.Threading.Thread.Sleep(25);
            Assert.AreEqual(1, trimmer.TrimCount, "Once the user is away it trims (it kept retrying while busy)");

            System.Threading.Thread.Sleep(200);
            Assert.AreEqual(1, trimmer.TrimCount, "One trim per request, no endless loop");
        }

        private static void Test_DuckingLifecycle()
        {
            var sessions = new MockAudioSessionService();
            var mgr = NewSettings();                                   // smart ducking is off by default
            using var engine = new SmartDuckingEngine(sessions, mgr, licenseService: new MockLicenseService(LicenseStatus.ProLifetime));
            using var life = new DuckingLifecycle(engine, mgr, new MockLicenseService(LicenseStatus.ProLifetime));
            life.Start();
            Assert.IsFalse(engine.IsRunning, "Disabled: the engine must not run (it would poll 40x/s for nothing)");
            Assert.IsFalse(sessions.IsPeakMonitoringActive, "...and must not keep the peak meters going");

            mgr.CurrentSettings.SmartDucking.Enabled = true;
            mgr.SaveSettings(mgr.CurrentSettings);                     // raises SettingsChanged
            Assert.IsTrue(engine.IsRunning, "Switched on in Settings -> it starts");
            Assert.IsTrue(sessions.IsPeakMonitoringActive);

            mgr.CurrentSettings.SmartDucking.Enabled = false;
            mgr.SaveSettings(mgr.CurrentSettings);
            Assert.IsFalse(engine.IsRunning, "Switched off -> it stops again");
            Assert.IsFalse(sessions.IsPeakMonitoringActive, "...and gives the peak measuring back");

            var freeSessions = new MockAudioSessionService();
            var freeMgr = NewSettings();
            freeMgr.CurrentSettings.SmartDucking.Enabled = true;
            using var freeEngine = new SmartDuckingEngine(freeSessions, freeMgr);
            using var freeLife = new DuckingLifecycle(freeEngine, freeMgr, new MockLicenseService(LicenseStatus.Free));
            freeLife.Start();
            Assert.IsFalse(freeEngine.IsRunning, "Pro feature: a free user never starts it, even with the setting on");
        }

        /// <summary>
        /// Performance probe on the REAL audio stack: what one 500 ms poll of the mic watcher costs. Prints the numbers
        /// (run with --filter ProExtrasTests) and keeps a generous budget so a regression cannot slip in unnoticed.
        /// </summary>
        private static void Test_Perf_MicWatcher()
        {
            using var devices = new AudioDeviceService();
            using var watcher = new MicrophoneWatcher(devices);

            const int rounds = 100;
            watcher.CheckActiveMicrophoneProcesses(); // warm up
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < rounds; i++) watcher.CheckActiveMicrophoneProcesses();
            double total = sw.Elapsed.TotalMilliseconds / rounds;

            sw.Restart();
            for (int i = 0; i < rounds; i++) watcher.ReadConsentStoreRegistry();
            double registry = sw.Elapsed.TotalMilliseconds / rounds;

            watcher.Poll(); // warm up the cached session manager
            sw.Restart();
            for (int i = 0; i < rounds; i++) watcher.Poll();
            double poll = sw.Elapsed.TotalMilliseconds / rounds;

            int keys = 0;
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone"))
            {
                if (k != null) keys = k.GetSubKeyNames().Length;
            }

            Console.WriteLine($"  [perf] mic watcher poll: {total:F2} ms total, {registry:F2} ms of it registry ({keys} app keys) -> full check at 2 Hz = {total * 2 / 10:F2}% of one core");
            Console.WriteLine($"  [perf] mic watcher FAST poll (what the loop runs): {poll:F2} ms -> at 2 Hz = {poll * 2 / 10:F2}% of one core");
            Assert.IsTrue(poll < 25, $"One mic poll must stay cheap, got {poll:F1} ms");
        }

        // ------------------------------------------------------------------ mic lock

        private static (MockAudioDeviceService dev, SettingsManager mgr, MicLevelLock mlock) CreateLock(
            LicenseStatus license = LicenseStatus.ProLifetime, bool enabled = true, Func<DateTime>? clock = null)
        {
            var dev = new MockAudioDeviceService();
            dev.AddDevice(Render("{spk}", "Speakers", isDefault: true));
            dev.AddDevice(Mic("{mic}", "Microphone", 0.30f));
            var mgr = NewSettings();
            mgr.CurrentSettings.Devices.MicLockEnabled = enabled;
            mgr.CurrentSettings.Devices.MicLockLevelPercent = 80;
            // Long debounce: tests call Enforce() themselves instead of racing the timer.
            var mlock = new MicLevelLock(dev, mgr, new MockLicenseService(license), TimeSpan.FromMinutes(5), clock);
            return (dev, mgr, mlock);
        }

        private static float MicVolume(MockAudioDeviceService dev) =>
            dev.GetDefaultDevice(EDataFlow.eCapture, ERole.eMultimedia)!.MasterVolume;

        private static void Test_MicLock_Corrects()
        {
            var (dev, _, mlock) = CreateLock();
            mlock.Enforce();
            Assert.AreEqual(0.80f, MicVolume(dev), "Drifted mic is put back at the locked level");
            Assert.AreEqual(1, mlock.CorrectionCount);

            mlock.Enforce();
            Assert.AreEqual(1, mlock.CorrectionCount, "Already at the level -> nothing to do");

            dev.SetMasterVolume("{mic}", 0.795f);               // within 1%: ignore the jitter
            mlock.Enforce();
            Assert.AreEqual(1, mlock.CorrectionCount, "Tiny differences are left alone");
            mlock.Dispose();
        }

        private static void Test_MicLock_Scope()
        {
            var (dev, mgr, mlock) = CreateLock();
            dev.SetMasterVolume("{spk}", 0.10f);
            mlock.Enforce();
            Assert.AreEqual(0.10f, dev.GetDefaultDevice(EDataFlow.eRender)!.MasterVolume, "Never touches speakers");
            mlock.Dispose();

            var (dev2, _, off) = CreateLock(enabled: false);
            off.Enforce();
            Assert.AreEqual(0.30f, MicVolume(dev2), "Setting off -> the mic is left alone");
            off.Dispose();

            var (dev3, _, free) = CreateLock(LicenseStatus.Free);
            free.Enforce();
            Assert.AreEqual(0.30f, MicVolume(dev3), "Pro feature: free users are not affected");
            free.Dispose();

            mgr.CurrentSettings.Devices.MicLockLevelPercent = 400;
            Assert.AreEqual(1.0f, new MicLevelLock(dev, mgr).TargetLevel, "Target is clamped to 100%");
        }

        private static void Test_MicLock_StepSnapping()
        {
            // Hardware that only takes discrete steps: asking for 80% reads back 77%. That must settle, not loop.
            var (dev, _, mlock) = CreateLock();
            mlock.Enforce();                                    // 30% -> asks for 80%
            dev.SetMasterVolume("{mic}", 0.77f);                // the device snaps to its nearest step
            mlock.Enforce();                                    // 3% off: one more attempt
            dev.SetMasterVolume("{mic}", 0.77f);                // ...and it lands on the same step again
            int settled = mlock.CorrectionCount;
            for (int i = 0; i < 5; i++) mlock.Enforce();
            Assert.AreEqual(settled, mlock.CorrectionCount, "A device that cannot go closer must not be chased forever");
            Assert.IsTrue(settled <= 2, $"At most two attempts, got {settled}");

            dev.SetMasterVolume("{mic}", 0.30f);                // a real change (an app dragged it down) is still fixed
            mlock.Enforce();
            Assert.AreEqual(0.80f, MicVolume(dev), "Real drift is still corrected");

            // Within 2% counts as "there" (0.79 is fine)
            dev.SetMasterVolume("{mic}", 0.79f);
            int before = mlock.CorrectionCount;
            mlock.Enforce();
            Assert.AreEqual(before, mlock.CorrectionCount, "Within 2% is left alone");
            mlock.Dispose();
        }

        private static void Test_MicLock_BackOff()
        {
            var now = new DateTime(2026, 11, 10, 12, 0, 0, DateTimeKind.Utc);
            var (dev, _, mlock) = CreateLock(clock: () => now);

            // An app keeps dragging the level down right after every correction.
            for (int i = 0; i < MicLevelLock.MaxCorrectionsPerWindow; i++)
            {
                dev.SetMasterVolume("{mic}", 0.30f);
                mlock.Enforce();
                now = now.AddMilliseconds(100);
            }
            Assert.AreEqual(MicLevelLock.MaxCorrectionsPerWindow, mlock.CorrectionCount);

            dev.SetMasterVolume("{mic}", 0.30f);
            mlock.Enforce();
            Assert.AreEqual(0.30f, MicVolume(dev), "Too many corrections in a few seconds -> stop fighting");
            Assert.AreEqual(MicLevelLock.MaxCorrectionsPerWindow, mlock.CorrectionCount);

            now = now.Add(MicLevelLock.BackOff).AddSeconds(1);
            mlock.Enforce();
            Assert.AreEqual(0.80f, MicVolume(dev), "After the back-off the lock works again");
            mlock.Dispose();
        }

        private static void Test_IslandEdgeContour()
        {
            var flared = QuickAudioSwitcher.Views.IslandEdgeContour.BuildGeometry(220, 34, 17, flares: true);
            Assert.IsTrue(flared != null, "Flared contour geometry must not be null");
            Assert.IsTrue(flared!.IsFrozen, "Flared contour geometry must be frozen");
            Assert.IsFalse(flared.IsEmpty(), "Flared contour geometry must be non-empty");
            var flaredBounds = flared.Bounds;
            Assert.IsTrue(Math.Abs(flaredBounds.Width - (220 + 2 * QuickAudioSwitcher.Views.IslandEdgeContour.FlareWidth)) < 0.1,
                $"Expected flared width ~240, got {flaredBounds.Width}");
            Assert.IsTrue(flaredBounds.Height >= 33.9 && flaredBounds.Height <= 34.1,
                $"Expected flared height ~34, got {flaredBounds.Height}");

            var pill = QuickAudioSwitcher.Views.IslandEdgeContour.BuildGeometry(220, 34, 17, flares: false);
            Assert.IsTrue(pill != null, "Rounded pill geometry must not be null");
            Assert.IsTrue(pill!.IsFrozen, "Rounded pill geometry must be frozen");
            Assert.IsFalse(pill.IsEmpty(), "Rounded pill geometry must be non-empty");
            var pillBounds = pill.Bounds;
            Assert.IsTrue(pillBounds.Width >= 219.9 && pillBounds.Width <= 220.1,
                $"Expected pill width ~220, got {pillBounds.Width}");
            Assert.IsTrue(pillBounds.Height >= 33.9 && pillBounds.Height <= 34.1,
                $"Expected pill height ~34, got {pillBounds.Height}");

            var rim = QuickAudioSwitcher.Views.IslandEdgeContour.CreateRimBrush();
            Assert.IsTrue(rim != null, "Rim brush must not be null");
            Assert.IsTrue(rim!.IsFrozen, "Rim brush must be frozen");
            Assert.AreEqual(3, rim.GradientStops.Count, "Rim brush should have top/mid/bottom stops");
        }

        private static void Test_IslandEdgeNotchAndFreeLicense()
        {
            var defaults = new DynamicIslandSettings();
            Assert.IsTrue(defaults.Enabled, "Enabled defaults to true");
            Assert.IsTrue(defaults.UseEdgeNotchStyle, "UseEdgeNotchStyle defaults to true");
            Assert.AreEqual(6, defaults.TopOffsetDip, "TopOffsetDip defaults to 6");
            Assert.AreEqual("Devices", defaults.DefaultExpandedTab, "DefaultExpandedTab defaults to Devices (Audio)");
            Assert.AreEqual("fixed", defaults.NotchMode, "NotchMode defaults to fixed");
            Assert.AreEqual("classic", defaults.MediaLayout, "MediaLayout defaults to classic");
            Assert.IsTrue(defaults.AmbienceGlowEnabled, "AmbienceGlowEnabled defaults to true");
            Assert.IsTrue(defaults.CalendarMondayFirst, "CalendarMondayFirst defaults to true");

            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "qas_bloom_notch_" + Guid.NewGuid().ToString("N"));
            var mgr = new SettingsManager(dir);
            int changes = 0;
            var vm = new ProExtrasViewModel(mgr.CurrentSettings, () => changes++);
            Assert.IsTrue(vm.IslandUseEdgeNotchStyle);
            vm.IslandUseEdgeNotchStyle = false;
            Assert.IsFalse(mgr.CurrentSettings.DynamicIsland.UseEdgeNotchStyle);
            Assert.AreEqual(1, changes);

            mgr.CurrentSettings.DynamicIsland.DefaultExpandedTab = "Audio";
            mgr.CurrentSettings.DynamicIsland.NotchMode = "smart";
            mgr.CurrentSettings.DynamicIsland.MediaLayout = "compact";
            mgr.SaveSettingsAsync(mgr.CurrentSettings).GetAwaiter().GetResult();

            var reloaded = new SettingsManager(dir).CurrentSettings;
            Assert.IsFalse(reloaded.DynamicIsland.UseEdgeNotchStyle, "UseEdgeNotchStyle must persist across save/load");
            Assert.AreEqual("Audio", reloaded.DynamicIsland.DefaultExpandedTab, "DefaultExpandedTab must persist across save/load");
            Assert.AreEqual("smart", reloaded.DynamicIsland.NotchMode, "NotchMode must persist across save/load");
            Assert.AreEqual("compact", reloaded.DynamicIsland.MediaLayout, "MediaLayout must persist across save/load");

            // Verify DynamicIslandWindow.IsActive is true for both Free and Pro licenses when Enabled == true
            Exception? staError = null;
            bool isActiveFreeWhenEnabled = false;
            bool isActiveProWhenEnabled = false;
            bool isActiveWhenDisabled = true;

            var t = new System.Threading.Thread(() =>
            {
                try
                {
                    var freeLicense = new MockLicenseService(LicenseStatus.Free);
                    var proLicense = new MockLicenseService(LicenseStatus.ProLifetime);
                    var enabledSettings = new AppSettings();
                    enabledSettings.DynamicIsland.Enabled = true;

                    var winFree = new QuickAudioSwitcher.Views.DynamicIslandWindow(enabledSettings, freeLicense);
                    isActiveFreeWhenEnabled = winFree.IsIslandEnabled;
                    winFree.Close();

                    var winPro = new QuickAudioSwitcher.Views.DynamicIslandWindow(enabledSettings, proLicense);
                    isActiveProWhenEnabled = winPro.IsIslandEnabled;
                    winPro.Close();

                    var disabledSettings = new AppSettings();
                    disabledSettings.DynamicIsland.Enabled = false;
                    var winDisabled = new QuickAudioSwitcher.Views.DynamicIslandWindow(disabledSettings, freeLicense);
                    isActiveWhenDisabled = winDisabled.IsIslandEnabled;
                    winDisabled.Close();
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
            });
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
            t.Join();

            if (staError != null) throw new Exception("STA DynamicIslandWindow test failed: " + staError.Message, staError);
            Assert.IsTrue(isActiveFreeWhenEnabled, "DynamicIslandWindow.IsActive must be true for Free license when Enabled == true");
            Assert.IsTrue(isActiveProWhenEnabled, "DynamicIslandWindow.IsActive must be true for Pro license when Enabled == true");
            Assert.IsFalse(isActiveWhenDisabled, "DynamicIslandWindow.IsActive must be false when Enabled == false");
        }

        private static void Test_BloomSystemServiceAndFullscreen()
        {
            var snap = QuickAudioSwitcher.Services.BloomSystemService.GetTelemetrySnapshot();
            Assert.IsTrue(snap != null, "Telemetry snapshot must not be null");
            Assert.IsTrue(snap!.BatteryPercent >= 0 && snap.BatteryPercent <= 100, $"BatteryPercent in 0..100, got {snap.BatteryPercent}");
            Assert.IsTrue(snap.CpuPercent >= 0 && snap.CpuPercent <= 100, $"CpuPercent in 0..100, got {snap.CpuPercent}");
            Assert.IsTrue(snap.RamPercent >= 0 && snap.RamPercent <= 100, $"RamPercent in 0..100, got {snap.RamPercent}");
            Assert.IsTrue(snap.DiskFreeGb >= 0, $"DiskFreeGb >= 0, got {snap.DiskFreeGb}");
            Assert.IsTrue(!string.IsNullOrEmpty(snap.WifiName), "WifiName must not be empty");

            int initialBrightness = QuickAudioSwitcher.Services.BloomSystemService.GetBrightness();
            Assert.IsTrue(initialBrightness >= 0 && initialBrightness <= 100, $"Initial brightness in 0..100, got {initialBrightness}");
            QuickAudioSwitcher.Services.BloomSystemService.SetBrightness(65);
            Assert.AreEqual(65, QuickAudioSwitcher.Services.BloomSystemService.GetBrightness(), "SetBrightness(65) updates cached brightness");

            string formatted150 = QuickAudioSwitcher.Services.BloomSystemService.FormatTimerClock(150);
            Assert.IsTrue(formatted150 == "02:30" || formatted150 == "2:30", $"Expected 02:30 or 2:30 for 150s, got {formatted150}");
            Assert.AreEqual("00:00", QuickAudioSwitcher.Services.BloomSystemService.FormatTimerClock(0));

            bool isExclFs = QuickAudioSwitcher.Services.FullscreenDetector.IsExclusiveFullscreen();
            bool isFsRunning = QuickAudioSwitcher.Services.FullscreenDetector.IsFullscreenAppRunning();
            Assert.AreEqual(isExclFs, isFsRunning, "IsFullscreenAppRunning delegates to IsExclusiveFullscreen");
        }

        private static void Test_BloomWifiBluetoothAndBrightness()
        {
            var networks = QuickAudioSwitcher.Services.BloomSystemService.GetAvailableWifiNetworks();
            Assert.IsTrue(networks != null, "GetAvailableWifiNetworks must return a non-null list");
            Assert.IsTrue(networks!.Count >= 0, "Wifi network list count must be non-negative");
            foreach (var net in networks)
            {
                Assert.IsTrue(!string.IsNullOrWhiteSpace(net.Ssid), "Each scanned Wi-Fi network must have a non-empty SSID");
                Assert.IsTrue(net.SignalPercent >= 0 && net.SignalPercent <= 100, $"SignalPercent must be 0..100, got {net.SignalPercent}");
            }

            bool btEnabled = QuickAudioSwitcher.Services.BloomSystemService.IsBluetoothRadioEnabled();
            Assert.IsTrue(btEnabled || !btEnabled, "IsBluetoothRadioEnabled returns a valid boolean state without throwing");

            QuickAudioSwitcher.Services.BloomSystemService.SetBrightness(40);
            QuickAudioSwitcher.Services.BloomSystemService.SetBrightness(72);
            Assert.AreEqual(72, QuickAudioSwitcher.Services.BloomSystemService.GetBrightness(), "SetBrightness(72) coalesced non-blocking API immediately updates GetBrightness() to 72");

            QuickAudioSwitcher.Services.BloomSystemService.SetBrightness(150);
            Assert.AreEqual(100, QuickAudioSwitcher.Services.BloomSystemService.GetBrightness(), "SetBrightness clamps values above 100 to 100");

            QuickAudioSwitcher.Services.BloomSystemService.SetBrightness(-10);
            Assert.AreEqual(0, QuickAudioSwitcher.Services.BloomSystemService.GetBrightness(), "SetBrightness clamps values below 0 to 0");

            QuickAudioSwitcher.Services.BloomSystemService.SetBrightness(72);
            Assert.AreEqual(72, QuickAudioSwitcher.Services.BloomSystemService.GetBrightness(), "SetBrightness(72) restores cached brightness to 72");
        }

        private static void Test_IslandVerticalEdgeContour()
        {
            var leftFlared = QuickAudioSwitcher.Views.IslandEdgeContour.BuildVerticalEdgeGeometry(58, 220, 18, leftEdge: true, flares: true);
            Assert.IsTrue(leftFlared != null, "Left flared vertical geometry must not be null");
            Assert.IsTrue(leftFlared!.IsFrozen, "Left flared vertical geometry must be frozen");
            Assert.IsFalse(leftFlared.IsEmpty(), "Left flared vertical geometry must be non-empty");
            var leftFlaredBounds = leftFlared.Bounds;
            Assert.IsTrue(leftFlaredBounds.Width >= 57.9 && leftFlaredBounds.Width <= 58.1,
                $"Expected left flared width ~58, got {leftFlaredBounds.Width}");
            Assert.IsTrue(Math.Abs(leftFlaredBounds.Height - (220 + 2 * QuickAudioSwitcher.Views.IslandEdgeContour.FlareWidth)) < 0.1,
                $"Expected left flared height ~240, got {leftFlaredBounds.Height}");

            var rightFlared = QuickAudioSwitcher.Views.IslandEdgeContour.BuildVerticalEdgeGeometry(58, 220, 18, leftEdge: false, flares: true);
            Assert.IsTrue(rightFlared != null, "Right flared vertical geometry must not be null");
            Assert.IsTrue(rightFlared!.IsFrozen, "Right flared vertical geometry must be frozen");
            Assert.IsFalse(rightFlared.IsEmpty(), "Right flared vertical geometry must be non-empty");
            var rightFlaredBounds = rightFlared.Bounds;
            Assert.IsTrue(rightFlaredBounds.Width >= 57.9 && rightFlaredBounds.Width <= 58.1,
                $"Expected right flared width ~58, got {rightFlaredBounds.Width}");
            Assert.IsTrue(Math.Abs(rightFlaredBounds.Height - (220 + 2 * QuickAudioSwitcher.Views.IslandEdgeContour.FlareWidth)) < 0.1,
                $"Expected right flared height ~240, got {rightFlaredBounds.Height}");

            var leftNoFlares = QuickAudioSwitcher.Views.IslandEdgeContour.BuildVerticalEdgeGeometry(58, 220, 18, leftEdge: true, flares: false);
            Assert.IsTrue(leftNoFlares != null, "Left non-flared vertical geometry must not be null");
            Assert.IsTrue(leftNoFlares!.IsFrozen, "Left non-flared vertical geometry must be frozen");
            Assert.IsFalse(leftNoFlares.IsEmpty(), "Left non-flared vertical geometry must be non-empty");
            var leftNoFlaresBounds = leftNoFlares.Bounds;
            Assert.IsTrue(leftNoFlaresBounds.Width >= 57.9 && leftNoFlaresBounds.Width <= 58.1,
                $"Expected left pill width ~58, got {leftNoFlaresBounds.Width}");
            Assert.IsTrue(leftNoFlaresBounds.Height >= 219.9 && leftNoFlaresBounds.Height <= 220.1,
                $"Expected left pill height ~220, got {leftNoFlaresBounds.Height}");

            var rightNoFlares = QuickAudioSwitcher.Views.IslandEdgeContour.BuildVerticalEdgeGeometry(58, 220, 18, leftEdge: false, flares: false);
            Assert.IsTrue(rightNoFlares != null, "Right non-flared vertical geometry must not be null");
            Assert.IsTrue(rightNoFlares!.IsFrozen, "Right non-flared vertical geometry must be frozen");
            Assert.IsFalse(rightNoFlares.IsEmpty(), "Right non-flared vertical geometry must be non-empty");
            var rightNoFlaresBounds = rightNoFlares.Bounds;
            Assert.IsTrue(rightNoFlaresBounds.Width >= 57.9 && rightNoFlaresBounds.Width <= 58.1,
                $"Expected right pill width ~58, got {rightNoFlaresBounds.Width}");
            Assert.IsTrue(rightNoFlaresBounds.Height >= 219.9 && rightNoFlaresBounds.Height <= 220.1,
                $"Expected right pill height ~220, got {rightNoFlaresBounds.Height}");

            var leftRim = QuickAudioSwitcher.Views.IslandEdgeContour.CreateHorizontalRimBrush(leftEdge: true);
            Assert.IsTrue(leftRim != null, "Left horizontal rim brush must not be null");
            Assert.IsTrue(leftRim!.IsFrozen, "Left horizontal rim brush must be frozen");
            Assert.AreEqual(3, leftRim.GradientStops.Count, "Left horizontal rim brush should have 3 stops");
            Assert.AreEqual(0.0, leftRim.StartPoint.X, "Left rim starts at screen edge x=0");
            Assert.AreEqual(1.0, leftRim.EndPoint.X, "Left rim ends at outer edge x=1");

            var rightRim = QuickAudioSwitcher.Views.IslandEdgeContour.CreateHorizontalRimBrush(leftEdge: false);
            Assert.IsTrue(rightRim != null, "Right horizontal rim brush must not be null");
            Assert.IsTrue(rightRim!.IsFrozen, "Right horizontal rim brush must be frozen");
            Assert.AreEqual(3, rightRim.GradientStops.Count, "Right horizontal rim brush should have 3 stops");
            Assert.AreEqual(1.0, rightRim.StartPoint.X, "Right rim starts at screen edge x=1");
            Assert.AreEqual(0.0, rightRim.EndPoint.X, "Right rim ends at outer edge x=0");
        }

        private static void Test_ProSurfacesSettingsAndGating()
        {
            var defaults = new DynamicIslandSettings();
            Assert.IsFalse(defaults.SideEdgeNotchEnabled, "SideEdgeNotchEnabled defaults to false");
            Assert.AreEqual("Left", defaults.SideEdgePosition, "SideEdgePosition defaults to Left");
            Assert.IsFalse(defaults.StreamerGlassHudEnabled, "StreamerGlassHudEnabled defaults to false");
            Assert.IsFalse(defaults.TaskbarSpectrumDockEnabled, "TaskbarSpectrumDockEnabled defaults to false");
            Assert.IsFalse(defaults.RoundedScreenCornersEnabled, "RoundedScreenCornersEnabled defaults to false");

            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "qas_pro_surfaces_" + Guid.NewGuid().ToString("N"));
            var mgr = new SettingsManager(dir);
            int changes = 0;
            var vm = new ProExtrasViewModel(mgr.CurrentSettings, () => changes++);
            vm.SideEdgeNotchEnabled = true;
            vm.SideEdgePosition = "Right";
            vm.StreamerGlassHudEnabled = true;
            vm.TaskbarSpectrumDockEnabled = true;
            vm.RoundedScreenCornersEnabled = true;
            Assert.AreEqual(5, changes, "All 5 Pro surface settings notify dirty callback");

            mgr.SaveSettingsAsync(mgr.CurrentSettings).GetAwaiter().GetResult();
            var reloaded = new SettingsManager(dir).CurrentSettings.DynamicIsland;
            Assert.IsTrue(reloaded.SideEdgeNotchEnabled, "SideEdgeNotchEnabled must persist");
            Assert.AreEqual("Right", reloaded.SideEdgePosition, "SideEdgePosition must persist");
            Assert.IsTrue(reloaded.StreamerGlassHudEnabled, "StreamerGlassHudEnabled must persist");
            Assert.IsTrue(reloaded.TaskbarSpectrumDockEnabled, "TaskbarSpectrumDockEnabled must persist");
            Assert.IsTrue(reloaded.RoundedScreenCornersEnabled, "RoundedScreenCornersEnabled must persist");

            var dev = new MockAudioDeviceService();
            var sessions = new MockAudioSessionService();

            using var proMgr = new QuickAudioSwitcher.Services.ProSurfacesManager(
                mgr.CurrentSettings,
                new MockLicenseService(LicenseStatus.ProLifetime),
                dev,
                sessions,
                chatMix: null,
                micWatcher: null);
            Assert.IsTrue(proMgr.CanShowProSurfaces, "CanShowProSurfaces must be true for Pro license");

            using var freeMgr = new QuickAudioSwitcher.Services.ProSurfacesManager(
                mgr.CurrentSettings,
                new MockLicenseService(LicenseStatus.Free),
                dev,
                sessions,
                chatMix: null,
                micWatcher: null);
            Assert.IsFalse(freeMgr.CanShowProSurfaces, "CanShowProSurfaces must be false for Free license when not previewing");
            Assert.IsFalse(freeMgr.IsPreviewActive, "IsPreviewActive starts false");

            freeMgr.StartLivePreview(TimeSpan.FromSeconds(10));
            Assert.IsTrue(freeMgr.IsPreviewActive, "StartLivePreview sets IsPreviewActive to true");
            Assert.IsFalse(freeMgr.CanShowProSurfaces, "CanShowProSurfaces stays false during live preview so standalone Pro windows do not spawn");

            freeMgr.StopLivePreview();
            Assert.IsFalse(freeMgr.IsPreviewActive, "StopLivePreview resets IsPreviewActive to false");
            Assert.IsFalse(freeMgr.CanShowProSurfaces, "CanShowProSurfaces returns to false for Free license after preview stops");
        }

        // ------------------------------------------------------------------ v3.4.0.1 Pro audio automation, themes & hover

        private sealed class StubMicrophoneWatcher : IMicrophoneWatcher
        {
            public bool IsRunning { get; private set; }
            public bool IsMicActive { get; private set; }
            public IReadOnlyList<string> ActiveMicProcesses => Array.Empty<string>();
            public event EventHandler<bool>? MicActiveStateChanged;
            public void Start() => IsRunning = true;
            public void Stop() => IsRunning = false;

            public void SimulateMic(bool active)
            {
                IsMicActive = active;
                MicActiveStateChanged?.Invoke(this, active);
            }

            public void Dispose() { }
        }

        private static void Test_CallAutopilot_AutoPauseAndResume()
        {
            var mic = new StubMicrophoneWatcher();
            var mgr = NewSettings();
            bool mediaPlaying = true;
            int pauseCount = 0;
            int resumeCount = 0;
            int pausedEvents = 0;
            int resumedEvents = 0;

            using var autopilot = new CallAutopilotService(
                mic,
                mgr,
                isMediaPlaying: () => mediaPlaying,
                pauseMediaAsync: () => { pauseCount++; mediaPlaying = false; return System.Threading.Tasks.Task.CompletedTask; },
                resumeMediaAsync: () => { resumeCount++; mediaPlaying = true; return System.Threading.Tasks.Task.CompletedTask; },
                licenseService: new MockLicenseService(LicenseStatus.ProLifetime),
                resumeCooldown: TimeSpan.Zero);

            autopilot.PausedForCall += (_, _) => pausedEvents++;
            autopilot.ResumedAfterCall += (_, _) => resumedEvents++;

            // Active mic while media plays -> auto-pause
            mic.SimulateMic(true);
            Assert.AreEqual(1, pauseCount, "CallAutopilot must pause playing media when mic becomes active");
            Assert.AreEqual(1, pausedEvents, "PausedForCall must fire once");
            Assert.IsTrue(autopilot.IsPausedByAutopilot, "IsPausedByAutopilot must be true after auto-pause");

            // Mic becomes inactive -> auto-resume
            mic.SimulateMic(false);
            Assert.AreEqual(1, resumeCount, "CallAutopilot must resume media after call ends");
            Assert.AreEqual(1, resumedEvents, "ResumedAfterCall must fire once");
            Assert.IsFalse(autopilot.IsPausedByAutopilot, "IsPausedByAutopilot must reset after auto-resume");

            // Media not playing -> mic active must not pause or arm resume
            mediaPlaying = false;
            mic.SimulateMic(true);
            Assert.AreEqual(1, pauseCount, "Must not pause when media is not playing");
            Assert.IsFalse(autopilot.IsPausedByAutopilot, "Must not arm resume when media was not playing");
            mic.SimulateMic(false);
            Assert.AreEqual(1, resumeCount, "Must not resume when CallAutopilot did not pause");

            // AutoResumeMusicAfterCall disabled -> pauses on call, does not resume
            mediaPlaying = true;
            mgr.CurrentSettings.Devices.AutoResumeMusicAfterCall = false;
            mic.SimulateMic(true);
            Assert.AreEqual(2, pauseCount, "Must still pause when AutoPauseMusicOnCall is true");
            mic.SimulateMic(false);
            Assert.AreEqual(1, resumeCount, "Must not resume when AutoResumeMusicAfterCall is false");
            Assert.IsFalse(autopilot.IsPausedByAutopilot, "State must clear when auto-resume is disabled");

            // Free user -> gated
            var freeMic = new StubMicrophoneWatcher();
            int freePauses = 0;
            using var freeAutopilot = new CallAutopilotService(
                freeMic,
                NewSettings(),
                isMediaPlaying: () => true,
                pauseMediaAsync: () => { freePauses++; return System.Threading.Tasks.Task.CompletedTask; },
                resumeMediaAsync: () => System.Threading.Tasks.Task.CompletedTask,
                licenseService: new MockLicenseService(LicenseStatus.Free),
                resumeCooldown: TimeSpan.Zero);

            freeMic.SimulateMic(true);
            Assert.AreEqual(0, freePauses, "Free users must not trigger Pro CallAutopilot");
        }

        private static void Test_SoloFocus_MuteAndRestore()
        {
            var sessions = new MockAudioSessionService();
            sessions.AddSession("game", 101, "game.exe", volume: 0.9f, isMuted: false);
            sessions.AddSession("chrome", 102, "chrome.exe", volume: 0.8f, isMuted: false);
            sessions.AddSession("discord", 103, "discord.exe", volume: 0.7f, isMuted: true);

            var solo = new SoloFocusService(sessions, new MockLicenseService(LicenseStatus.ProLifetime));
            int stateChanges = 0;
            solo.StateChanged += (_, _) => stateChanges++;

            bool engaged = solo.ToggleSoloForProcess("game.exe");
            Assert.IsTrue(engaged, "ToggleSoloForProcess must engage Solo Focus for Pro user");
            Assert.IsTrue(solo.IsSoloActive, "IsSoloActive must be true");
            Assert.AreEqual("game.exe", solo.SoloProcessName, "SoloProcessName must match focused process");
            Assert.AreEqual(1, stateChanges, "StateChanged must fire on engage");

            Assert.IsFalse(sessions.GetSessionByProcessId(101)!.IsMuted, "Focused app must remain unmuted");
            Assert.IsTrue(sessions.GetSessionByProcessId(102)!.IsMuted, "Other unmuted app must be muted");
            Assert.IsTrue(sessions.GetSessionByProcessId(103)!.IsMuted, "Previously muted app stays muted");

            bool toggledOff = solo.ToggleSoloForProcess("game.exe");
            Assert.IsFalse(toggledOff, "Second toggle must disengage Solo Focus");
            Assert.IsFalse(solo.IsSoloActive, "IsSoloActive must be false after restore");
            Assert.IsTrue(solo.SoloProcessName == null, "SoloProcessName must be cleared after restore");
            Assert.AreEqual(2, stateChanges, "StateChanged must fire on restore");

            Assert.IsFalse(sessions.GetSessionByProcessId(101)!.IsMuted, "Focused app remains unmuted");
            Assert.IsFalse(sessions.GetSessionByProcessId(102)!.IsMuted, "Previously unmuted app must be restored to unmuted");
            Assert.IsTrue(sessions.GetSessionByProcessId(103)!.IsMuted, "Previously muted app must remain muted after restore");

            // Free user gating
            var freeSolo = new SoloFocusService(sessions, new MockLicenseService(LicenseStatus.Free));
            Assert.IsFalse(freeSolo.ToggleSoloForProcess("game.exe"), "Free users cannot engage Pro Solo Focus");
            Assert.IsFalse(sessions.GetSessionByProcessId(102)!.IsMuted, "Free attempt must not mute other sessions");
        }

        private static void Test_BluetoothBatteryGuard_ThresholdAndCooldown()
        {
            static AudioDeviceInfo BtHeadset(int battery) =>
                new("{bt}", "Sony WH-1000XM5", "Sony WH-1000XM5", EDataFlow.eRender, DeviceState.Active,
                    IsDefaultConsole: true, IsDefaultCommunications: true, MasterVolume: 0.5f,
                    IsMuted: false, IsHidden: false, CustomAlias: null, CustomIcon: "Headphones",
                    IsBluetooth: true, InstanceId: "BTHENUM\\XM5", BatteryLevelPercent: battery);

            var dev = new MockAudioDeviceService();
            dev.AddDevice(BtHeadset(25));
            dev.AddDevice(new AudioDeviceInfo("{spk}", "Realtek Speakers", "Realtek Speakers", EDataFlow.eRender,
                DeviceState.Active, false, false, 0.5f, false, false, null, "Speaker", IsBluetooth: false));

            var mgr = NewSettings();
            int alerts = 0;
            AudioDeviceInfo? alertedDev = null;
            AudioDeviceInfo? fallbackDev = null;

            using var guard = new BluetoothBatteryGuard(dev, mgr, new MockLicenseService(LicenseStatus.ProLifetime));
            guard.LowBatteryDetected += (_, e) =>
            {
                alerts++;
                alertedDev = e.Device;
                fallbackDev = e.FallbackSpeaker;
            };

            guard.CheckNow();
            Assert.AreEqual(0, alerts, "25% battery must not trigger <=15% alert");

            // Drop to 15% -> triggers alert once with speaker fallback
            dev.AddDevice(BtHeadset(15));
            Assert.AreEqual(1, alerts, "Dropping to 15% must trigger LowBatteryDetected");
            Assert.IsTrue(alertedDev != null && alertedDev!.Id == "{bt}", "Alerted device must be the Bluetooth headset");
            Assert.IsTrue(fallbackDev != null && fallbackDev!.Id == "{spk}", "Fallback speaker must be the wired speakers");

            // Cooldown / deduplication: subsequent checks at 15% or 14% must NOT re-trigger
            guard.CheckNow();
            dev.AddDevice(BtHeadset(14));
            Assert.AreEqual(1, alerts, "Repeated low-battery updates in same discharge cycle must be suppressed");

            // Recharge above threshold + hysteresis (> 20%) resets cooldown; dropping again triggers a new alert
            dev.AddDevice(BtHeadset(25));
            Assert.AreEqual(1, alerts, "Recharging above hysteresis margin must not alert");
            dev.AddDevice(BtHeadset(12));
            Assert.AreEqual(2, alerts, "Dropping to <=15% after recharge must trigger a new alert");

            // Free user gating
            var freeDev = new MockAudioDeviceService();
            freeDev.AddDevice(BtHeadset(10));
            int freeAlerts = 0;
            using var freeGuard = new BluetoothBatteryGuard(freeDev, NewSettings(), new MockLicenseService(LicenseStatus.Free));
            freeGuard.LowBatteryDetected += (_, _) => freeAlerts++;
            freeGuard.CheckNow();
            Assert.AreEqual(0, freeAlerts, "Free users must not receive Pro BluetoothBatteryGuard alerts");
        }

        private static void Test_StereoBalance_GetSetAndClamp()
        {
            var dev = new MockAudioDeviceService();
            dev.AddDevice(RenderVol("{spk}", "Speakers", 0.6f, isDefault: true));

            Assert.AreEqual(0f, dev.GetStereoBalance("{spk}"), "Default stereo balance must be 0.0 (centered)");

            dev.SetStereoBalance("{spk}", -0.75f);
            Assert.AreEqual(-0.75f, dev.GetStereoBalance("{spk}"), "Left stereo balance must round-trip");

            dev.SetStereoBalance("{spk}", 0.5f);
            Assert.AreEqual(0.5f, dev.GetStereoBalance("{spk}"), "Right stereo balance must round-trip");

            dev.SetStereoBalance("{spk}", -2.5f);
            Assert.AreEqual(-1f, dev.GetStereoBalance("{spk}"), "Values below -1 must clamp to -1");

            dev.SetStereoBalance("{spk}", 3.0f);
            Assert.AreEqual(1f, dev.GetStereoBalance("{spk}"), "Values above +1 must clamp to +1");

            dev.SetStereoBalance("{spk}", float.NaN);
            Assert.AreEqual(0f, dev.GetStereoBalance("{spk}"), "NaN must sanitize to 0");
        }

        private static void Test_IslandThemeEngine_FiveThemes()
        {
            var keys = QuickAudioSwitcher.Services.IslandThemeEngine.ThemeKeys;
            Assert.AreEqual(5, keys.Length, "IslandThemeEngine must expose 5 theme keys");
            Assert.AreEqual("ObsidianBlue", keys[0]);
            Assert.AreEqual("AdaptiveAlbum", keys[1]);
            Assert.AreEqual("CyberpunkNeon", keys[2]);
            Assert.AreEqual("EmeraldMatrix", keys[3]);
            Assert.AreEqual("SunsetGold", keys[4]);

            var obsidian = QuickAudioSwitcher.Services.IslandThemeEngine.ResolveAccentColor("ObsidianBlue", null);
            var cyberpunk = QuickAudioSwitcher.Services.IslandThemeEngine.ResolveAccentColor("CyberpunkNeon", null);
            var emerald = QuickAudioSwitcher.Services.IslandThemeEngine.ResolveAccentColor("EmeraldMatrix", null);
            var sunset = QuickAudioSwitcher.Services.IslandThemeEngine.ResolveAccentColor("SunsetGold", null);
            var adaptiveFallback = QuickAudioSwitcher.Services.IslandThemeEngine.ResolveAccentColor("AdaptiveAlbum", null);

            Assert.AreEqual(System.Windows.Media.Color.FromRgb(0x4C, 0xC2, 0xFF), obsidian, "ObsidianBlue color must match");
            Assert.AreEqual(System.Windows.Media.Color.FromRgb(0xFF, 0x2E, 0x97), cyberpunk, "CyberpunkNeon color must match");
            Assert.AreEqual(System.Windows.Media.Color.FromRgb(0x10, 0xB9, 0x81), emerald, "EmeraldMatrix color must match");
            Assert.AreEqual(System.Windows.Media.Color.FromRgb(0xF5, 0x9E, 0x0B), sunset, "SunsetGold color must match");
            Assert.AreEqual(obsidian, adaptiveFallback, "AdaptiveAlbum without album art falls back to ObsidianBlue");

            var brush = QuickAudioSwitcher.Services.IslandThemeEngine.CreateFrozenBrush(cyberpunk);
            Assert.IsTrue(brush.IsFrozen, "CreateFrozenBrush must return a frozen SolidColorBrush");
            Assert.AreEqual(cyberpunk, brush.Color, "Brush color must match input color");

            // AdaptiveAlbum extraction from a vibrant red 8x8 BGRA bitmap on an STA thread
            Exception? staError = null;
            System.Windows.Media.Color extracted = default;
            var t = new System.Threading.Thread(() =>
            {
                try
                {
                    int w = 8, h = 8, stride = w * 4;
                    byte[] pixels = new byte[stride * h];
                    for (int i = 0; i < pixels.Length; i += 4)
                    {
                        pixels[i] = 20;      // B
                        pixels[i + 1] = 25;  // G
                        pixels[i + 2] = 240; // R
                        pixels[i + 3] = 255; // A
                    }
                    var bmp = System.Windows.Media.Imaging.BitmapSource.Create(
                        w, h, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, stride);
                    bmp.Freeze();
                    extracted = QuickAudioSwitcher.Services.IslandThemeEngine.ResolveAccentColor("AdaptiveAlbum", bmp);
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
            });
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
            t.Join();

            if (staError != null) throw new Exception("AdaptiveAlbum STA test failed: " + staError.Message, staError);
            Assert.IsTrue(extracted.R > extracted.G && extracted.R > extracted.B,
                $"AdaptiveAlbum on red artwork should extract reddish accent, got R={extracted.R}, G={extracted.G}, B={extracted.B}");
        }

        private static void Test_DynamicIsland_OpenOnHoverPersistence()
        {
            var defaults = new DynamicIslandSettings();
            Assert.IsTrue(defaults.OpenOnHover, "DynamicIslandSettings.OpenOnHover defaults to true");
            Assert.AreEqual("ObsidianBlue", defaults.AccentTheme, "DynamicIslandSettings.AccentTheme defaults to ObsidianBlue");

            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "qas_v3401_hover_" + Guid.NewGuid().ToString("N"));
            var mgr = new SettingsManager(dir);
            int changes = 0;
            var vm = new ProExtrasViewModel(mgr.CurrentSettings, () => changes++);

            Assert.IsTrue(vm.IslandOpenOnHover, "ProExtrasViewModel.IslandOpenOnHover starts true");
            vm.IslandOpenOnHover = false;
            vm.IslandAccentTheme = "CyberpunkNeon";
            Assert.IsFalse(mgr.CurrentSettings.DynamicIsland.OpenOnHover, "ViewModel writes OpenOnHover through to settings");
            Assert.AreEqual("CyberpunkNeon", mgr.CurrentSettings.DynamicIsland.AccentTheme, "ViewModel writes AccentTheme through to settings");
            Assert.AreEqual(2, changes, "Both changes notify dirty callback");

            mgr.SaveSettingsAsync(mgr.CurrentSettings).GetAwaiter().GetResult();

            var reloaded = new SettingsManager(dir).CurrentSettings.DynamicIsland;
            Assert.IsFalse(reloaded.OpenOnHover, "OpenOnHover must persist across save/load");
            Assert.AreEqual("CyberpunkNeon", reloaded.AccentTheme, "AccentTheme must persist across save/load");
        }

        private static void Test_IslandEdgeContour_LiquidGlassBrushes()
        {
            var accent = System.Windows.Media.Color.FromRgb(0x4C, 0xC2, 0xFF);

            var smoked = QuickAudioSwitcher.Views.IslandEdgeContour.CreateSmokedGlassFillBrush(accent);
            Assert.IsTrue(smoked != null, "CreateSmokedGlassFillBrush must return a non-null LinearGradientBrush");
            Assert.IsTrue(smoked!.IsFrozen, "CreateSmokedGlassFillBrush must return a frozen brush");
            Assert.AreEqual(3, smoked.GradientStops.Count, "Smoked glass fill brush must have 3 vertical stops");
            Assert.AreEqual(0xE6, smoked.GradientStops[0].Color.A, "Smoked glass top stop alpha must be 0xE6");
            Assert.AreEqual(0xEB, smoked.GradientStops[1].Color.A, "Smoked glass mid stop alpha must be 0xEB");
            Assert.AreEqual(0xF0, smoked.GradientStops[2].Color.A, "Smoked glass bottom stop alpha must be 0xF0");

            var lens = QuickAudioSwitcher.Views.IslandEdgeContour.CreateLiquidLensBrush(accent);
            Assert.IsTrue(lens != null, "CreateLiquidLensBrush must return a non-null LinearGradientBrush");
            Assert.IsTrue(lens!.IsFrozen, "CreateLiquidLensBrush must return a frozen brush");
            Assert.AreEqual(2, lens.GradientStops.Count, "Liquid lens brush must have 2 vertical stops");
            Assert.AreEqual(0x44, lens.GradientStops[0].Color.A, "Liquid lens top stop alpha must be 0x44");
            Assert.AreEqual(0x1E, lens.GradientStops[1].Color.A, "Liquid lens bottom stop alpha must be 0x1E");

            var lensBorder = QuickAudioSwitcher.Views.IslandEdgeContour.CreateLiquidLensBorderBrush(accent);
            Assert.IsTrue(lensBorder != null, "CreateLiquidLensBorderBrush must return a non-null LinearGradientBrush");
            Assert.IsTrue(lensBorder!.IsFrozen, "CreateLiquidLensBorderBrush must return a frozen brush");
            Assert.AreEqual(2, lensBorder.GradientStops.Count, "Liquid lens border brush must have 2 vertical stops");
            Assert.AreEqual(System.Windows.Media.Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF), lensBorder.GradientStops[0].Color,
                "Liquid lens border top stop must be #78FFFFFF");
            Assert.AreEqual(0x2A, lensBorder.GradientStops[1].Color.A, "Liquid lens border bottom stop alpha must be 0x2A");
        }

        private static void Test_IslandThemeEngine_VisualizerGradientBrush()
        {
            var accent = System.Windows.Media.Color.FromRgb(0xFF, 0x2E, 0x97);
            var brush = QuickAudioSwitcher.Services.IslandThemeEngine.CreateVisualizerGradientBrush(accent);
            Assert.IsTrue(brush != null, "CreateVisualizerGradientBrush must return a non-null LinearGradientBrush");
            Assert.IsTrue(brush!.IsFrozen, "CreateVisualizerGradientBrush must return a frozen brush");
            Assert.AreEqual(3, brush.GradientStops.Count, "Visualizer gradient brush must have exactly 3 stops");
            Assert.AreEqual(0.0, brush.GradientStops[0].Offset, "Top stop offset must be 0.0");
            Assert.AreEqual(accent, brush.GradientStops[1].Color, "Mid stop must use the input accent color");
            Assert.AreEqual(1.0, brush.GradientStops[2].Offset, "Bottom stop offset must be 1.0");
        }
    }
}
