using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Localization;
using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Tests.Harness;
using QuickAudioSwitcher.Tests.Mocks;
using QuickAudioSwitcher.ViewModels;
using QuickAudioSwitcher.Views;

namespace QuickAudioSwitcher.Tests.Suites
{
    /// <summary>
    /// Focused SoundBar v5.0 regression suite covering the 4 Free / 4 Pro pillars,
    /// backwards-compatible settings.json upgrades, Flyout Now Playing + Presentation Privacy,
    /// macOS Pill OSD + Bluetooth Low-Battery Alert, and EN/VI localization + 4-tab Settings.
    /// </summary>
    public sealed class SoundBarV5Tests : ITestSuite
    {
        public string Name => "SoundBarV5";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("Test_V5_FeatureGating_FourFreePillars_AndFourProPillars", Test_V5_FeatureGating_FourFreePillars_AndFourProPillars);
            registry.Add("Test_V5_SettingsUpgrade_LegacyV3V4JsonWithIslandAndDesktopStudio_LoadsCleanlyAndPreservesUserData", Test_V5_SettingsUpgrade_LegacyV3V4JsonWithIslandAndDesktopStudio_LoadsCleanlyAndPreservesUserData);
            registry.Add("Test_V5_FlyoutViewModel_NowPlaying_AndPresentationPrivacyMasking", Test_V5_FlyoutViewModel_NowPlaying_AndPresentationPrivacyMasking);
            registry.Add("Test_V5_FlyoutWindow_NowPlaying_AndPresentationPrivacy_STA", Test_V5_FlyoutWindow_NowPlaying_AndPresentationPrivacy_STA);
            registry.Add("Test_V5_OsdOverlayWindow_LowBatteryAlert_AndMacOsPillBehavior_STA", Test_V5_OsdOverlayWindow_LowBatteryAlert_AndMacOsPillBehavior_STA);
            registry.Add("Test_V5_SettingsFourTabs_SearchIndex_AndEnViSoundBarKeys", Test_V5_SettingsFourTabs_SearchIndex_AndEnViSoundBarKeys);
            registry.Add("Test_V501_HiddenMixerApps_FilteringHideRestore_AndBackwardsCompatibleDefaults", Test_V501_HiddenMixerApps_FilteringHideRestore_AndBackwardsCompatibleDefaults);
            registry.Add("Test_V501_CycleForegroundAppOutput_ProGating_AndPopulateInitialStatuses", Test_V501_CycleForegroundAppOutput_ProGating_AndPopulateInitialStatuses);
            registry.Add("Test_V501_OsdOverlayWindow_ClickableMicMutePill_PersistentMode_AndAutoDismiss_STA", Test_V501_OsdOverlayWindow_ClickableMicMutePill_PersistentMode_AndAutoDismiss_STA);
            registry.Add("Test_V501_TrayWheelInputMonitor_HitTestBoundaries_AndZombieSessionPruning", Test_V501_TrayWheelInputMonitor_HitTestBoundaries_AndZombieSessionPruning);
            registry.Add("Test_V510_SettingsViewModel_InstantApply_FlushPendingChanges_SavesAndClearsHasChanges", Test_V510_SettingsViewModel_InstantApply_FlushPendingChanges_SavesAndClearsHasChanges);
            registry.Add("Test_V510_SettingsWindow_MacGlassmorphism_TrafficLights_InstantApplyClose_STA", Test_V510_SettingsWindow_MacGlassmorphism_TrafficLights_InstantApplyClose_STA);
            registry.Add("Test_V511_OpenBetaLicense_AllFeaturesUnlocked_AndLegacyGatingPreserved", Test_V511_OpenBetaLicense_AllFeaturesUnlocked_AndLegacyGatingPreserved);
            registry.Add("Test_V511_SoundEnhancer_NightModeCompression_AndCleanRestore", Test_V511_SoundEnhancer_NightModeCompression_AndCleanRestore);
            registry.Add("Test_V511_BluetoothStereoGuard_ReroutesHandsFreeMicToNonBtFallback", Test_V511_BluetoothStereoGuard_ReroutesHandsFreeMicToNonBtFallback);
            registry.Add("Test_V511_MicSidetone_NoiseGateAndHighPass_AttenuatesSilenceAndPassesVoice", Test_V511_MicSidetone_NoiseGateAndHighPass_AttenuatesSilenceAndPassesVoice);
            registry.Add("Test_V511_PublicSafeMode_LocksSpeakerOnUntrustedWifi_AllowsHeadphonesAndTrustedWifi", Test_V511_PublicSafeMode_LocksSpeakerOnUntrustedWifi_AllowsHeadphonesAndTrustedWifi);
            registry.Add("Test_V511_SyncedLyrics_LrcParser_PrivacyMasking_AndAlbumArtColorExtractor", Test_V511_SyncedLyrics_LrcParser_PrivacyMasking_AndAlbumArtColorExtractor);
            registry.Add("Test_V511_FloatingLyricsPill_AutoSuspendsInFullscreenGameMode_STA", Test_V511_FloatingLyricsPill_AutoSuspendsInFullscreenGameMode_STA);
            registry.Add("Test_V512_MicSidetone_ResampleLinear_Handles44100To48000AndBack", Test_V512_MicSidetone_ResampleLinear_Handles44100To48000AndBack);
            registry.Add("Test_V512_SoundEnhancer_NightMode_NonReentrantAndThreadSafe", Test_V512_SoundEnhancer_NightMode_NonReentrantAndThreadSafe);
            registry.Add("Test_V520_LiquidGlass_ClearAndTinted_DarkLightAndReduceTransparency_Tokens", Test_V520_LiquidGlass_ClearAndTinted_DarkLightAndReduceTransparency_Tokens);
            registry.Add("Test_V520_LiquidGlass_SettingsAndSurfaces_STA", Test_V520_LiquidGlass_SettingsAndSurfaces_STA);
            registry.Add("Test_V522_BluetoothCompanion_PerHeadphoneMicAndVolumeMemory_AndKindClassification", Test_V522_BluetoothCompanion_PerHeadphoneMicAndVolumeMemory_AndKindClassification);
            registry.Add("Test_V522_BluetoothConnectPopupWindow_LiquidGlass_PreviewAndGameModeSuspend_STA", Test_V522_BluetoothConnectPopupWindow_LiquidGlass_PreviewAndGameModeSuspend_STA);
            registry.Add("Test_V523_AppFocusMixerService_SoftFocusDucking_SelectiveRestore_SwitchTarget_AndResetAll", Test_V523_AppFocusMixerService_SoftFocusDucking_SelectiveRestore_SwitchTarget_AndResetAll);
            registry.Add("Test_V523_FlyoutViewModel_PinToTop_QuickFilter_SoftFocus_AndLocalizationParity", Test_V523_FlyoutViewModel_PinToTop_QuickFilter_SoftFocus_AndLocalizationParity);
            registry.Add("Test_V523_FlyoutAndSettingsWindow_SuperchargedMixerControls_STA", Test_V523_FlyoutAndSettingsWindow_SuperchargedMixerControls_STA);
            registry.Add("Test_V524_FlyoutTourGuide_StepFlow_TabSync_Persistence_AndLocalization", Test_V524_FlyoutTourGuide_StepFlow_TabSync_Persistence_AndLocalization);
            registry.Add("Test_V540_AmbientSoundscapeService_SixChannelsDsp_Oscillation_TimerFadeOut_AndCallAutoPause", Test_V540_AmbientSoundscapeService_SixChannelsDsp_Oscillation_TimerFadeOut_AndCallAutoPause);
            registry.Add("Test_V540_HearingSafetyService_MaxVolumeCapClamping_AndProPriorityFailover", Test_V540_HearingSafetyService_MaxVolumeCapClamping_AndProPriorityFailover);
            registry.Add("Test_V540_PushToTalkService_CoughMute_AndPushToTalk_StateChanged", Test_V540_PushToTalkService_CoughMute_AndPushToTalk_StateChanged);
            registry.Add("Test_V540_SoundboardService_PlayPad_StopAll_AndApplySceneAtomic", Test_V540_SoundboardService_PlayPad_StopAll_AndApplySceneAtomic);
            registry.Add("Test_V540_StoreLicenseService_VersionedTrials_ImmunityToLegacyCutoff_AndProFeatureGating", Test_V540_StoreLicenseService_VersionedTrials_ImmunityToLegacyCutoff_AndProFeatureGating);
            registry.Add("Test_V540_RecentSoundRadar_FocusTab_AndDeskVisualsSuspend_STA", Test_V540_RecentSoundRadar_FocusTab_AndDeskVisualsSuspend_STA);
        }

        private static byte[] CreateSampleArtworkPng()
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.MediumSlateBlue, null, new Rect(0, 0, 16, 16));
            }
            var bmp = new RenderTargetBitmap(16, 16, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }

        private void Test_V5_FeatureGating_FourFreePillars_AndFourProPillars()
        {
            var freeLicense = new MockLicenseService(LicenseStatus.Free);
            var devices = new MockAudioDeviceService();
            devices.AddDevice(new AudioDeviceInfo("{spk}", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active, true, true, 0.70f, false, false, null, "Speaker"));
            devices.AddDevice(new AudioDeviceInfo("{hp}", "Headphones", "Headphones", EDataFlow.eRender, DeviceState.Active, false, false, 0.80f, false, false, null, "Headphones"));
            devices.AddDevice(new AudioDeviceInfo("{mic}", "USB Mic", "USB Mic", EDataFlow.eCapture, DeviceState.Active, true, true, 0.85f, false, false, null, "Microphone"));

            var sessions = new MockAudioSessionService();
            sessions.AddSession("spotify", 1010, "spotify.exe", volume: 0.75f);

            var routing = new MockAudioRoutingService();
            var settings = new AppSettings();
            var nowPlaying = new MockNowPlayingService();
            nowPlaying.Set(new NowPlayingInfo("Midnight City", "M83", "Spotify", true, true, true));

            using var vm = new FlyoutViewModel(devices, sessions, routing, freeLicense, null, settings, a => a());
            vm.AttachNowPlaying(nowPlaying);
            vm.Refresh();

            // 4 Free Pillars:
            // 1. 1-click Output/Input switching
            devices.SetDefaultDevice("{hp}", ERole.eMultimedia);
            Assert.AreEqual("{hp}", devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id, "Free Pillar 1: Output switching must work on Free");
            // 2. Per-app volume mixer
            sessions.SetSessionVolume("spotify", 0.40f);
            Assert.AreApproximatelyEqual(0.40f, sessions.GetActiveSessions().First(s => s.GroupKey == "spotify").Volume, 1e-3f, "Free Pillar 2: Per-app volume mixer must work on Free");
            // 3. Compact Now Playing bar
            Assert.IsTrue(vm.ShowNowPlaying, "Free Pillar 3: Compact Now Playing must work on Free");
            Assert.AreEqual("Midnight City", vm.NowPlayingTitle);
            // 4. macOS Pill OSD setting enabled on Free
            Assert.IsTrue(settings.Osd.Enabled, "Free Pillar 4: macOS Pill OSD must be enabled by default on Free");

            // 4 Pro Pillars — blocked on Free, unlocked on Pro:
            // Pro Pillar 1: Per-App Output Routing prompt/gate in Flyout
            Assert.IsFalse(vm.EnsureFlyoutProFeature(ProFeature.PerAppMixer, "Pro_FeaturePerAppMixer"), "Pro Pillar 1: Flyout Pro routing gate must block Free");
            // Pro Pillar 2: Smart Auto-Switch & Profiles
            Assert.IsFalse(vm.EnsureFlyoutProFeature(ProFeature.AutoSwitchProfiles, "Pro_FeatureAutoSwitchProfiles"), "Pro Pillar 2: Flyout Pro profile gate must block Free");
            var profiles = new ProfileManager(initialProfiles: [new AudioProfile { Id = "p-game", Name = "Gaming" }]);
            var rule = new AutoSwitchRule { Id = "r-game", Name = "Game", IsEnabled = true, ProcessName = "cs2.exe", TargetProfileId = "p-game", TriggerType = AutoSwitchTriggerType.ProcessLaunch };
            using var ruleEngine = new AutoSwitchRuleEngine(profiles, initialRules: [rule], licenseService: freeLicense);
            ruleEngine.Start();
            ruleEngine.SimulateProcessLaunch("cs2.exe");
            Assert.IsNull(ruleEngine.ActiveRule, "Pro Pillar 2: AutoSwitchRuleEngine must be blocked on Free");

            // Pro Pillar 3: Game / Chat Mix & Smart Auto-Ducking
            Assert.IsFalse(vm.EnsureFlyoutProFeature(ProFeature.ChatMix, "Pro_FeatureChatMix"), "Pro Pillar 3: Flyout ChatMix gate must block Free");
            using var ducking = new SmartDuckingEngine(sessions, settings: new SmartDuckingSettings { Enabled = true, DuckedVolumePercent = 25 }, licenseService: freeLicense);
            ducking.Start();
            Assert.IsFalse(ducking.IsRunning, "Pro Pillar 3: SmartDuckingEngine must be blocked on Free");

            // Pro Pillar 4: Smart Audio Guard (Pause on Unplug + Safe Volume)
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_v5_gate_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var mgr = new SettingsManager(tempDir);
                mgr.CurrentSettings.Devices.PauseMediaOnOutputDisconnect = true;
                mgr.CurrentSettings.SafeVolume.Enabled = true;
                mgr.CurrentSettings.SafeVolume.CapPercent = 30;

                int pauseCalls = 0;
                using var pauseSvc = new MediaPauseOnDisconnect(devices, mgr, () => pauseCalls++, freeLicense);
                pauseSvc.Start();
                devices.RemoveDevice("{hp}");
                Assert.AreEqual(0, pauseCalls, "Pro Pillar 4: Pause-on-unplug must be blocked on Free");

                // Upgrade to Pro -> all 4 Pro pillars unlock immediately
                freeLicense.SetLicenseStatus(LicenseStatus.ProLifetime);
                Assert.IsTrue(vm.EnsureFlyoutProFeature(ProFeature.PerAppMixer, "Pro_FeaturePerAppMixer"), "Pro Pillar 1 unlocked on Pro");
                Assert.IsTrue(vm.EnsureFlyoutProFeature(ProFeature.AutoSwitchProfiles, "Pro_FeatureAutoSwitchProfiles"), "Pro Pillar 2 unlocked on Pro");
                ruleEngine.EvaluateRules();
                Assert.AreEqual("r-game", ruleEngine.ActiveRule?.Id, "Pro Pillar 2: AutoSwitchRuleEngine activates on Pro");
                Assert.IsTrue(vm.EnsureFlyoutProFeature(ProFeature.ChatMix, "Pro_FeatureChatMix"), "Pro Pillar 3 unlocked on Pro");
                ducking.Start();
                Assert.IsTrue(ducking.IsRunning, "Pro Pillar 3: SmartDuckingEngine runs on Pro");

                devices.AddDevice(new AudioDeviceInfo("{hp2}", "AirPods", "AirPods", EDataFlow.eRender, DeviceState.Active, true, true, 0.85f, false, false, null, "Headphones"));
                using var safeVol = new SafeVolumeService(devices, mgr, freeLicense);
                safeVol.EvaluateDevice("{hp2}");
                float capped = devices.GetActiveDevices(EDataFlow.eRender).Single(d => d.Id == "{hp2}").MasterVolume;
                Assert.IsTrue(capped <= 0.32f, "Pro Pillar 4: SafeVolumeService caps personal audio on Pro");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_V5_SettingsUpgrade_LegacyV3V4JsonWithIslandAndDesktopStudio_LoadsCleanlyAndPreservesUserData()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_v5_upgrade_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string legacyV4Json = """
                {
                  "SchemaVersion": 4,
                  "LocalApiToken": "legacy_token_should_not_break_load",
                  "General": {
                    "Theme": "Light",
                    "Language": "vi-VN",
                    "VolumeStepPercent": 4,
                    "PreventAutoHijack": true
                  },
                  "Osd": {
                    "Enabled": true,
                    "DurationMs": 2200,
                    "Position": "TopCenter"
                  },
                  "DynamicIsland": {
                    "Enabled": true,
                    "VisualStyle": "glass",
                    "SideEdgeNotchEnabled": true,
                    "StreamerGlassHudEnabled": true,
                    "TaskbarSpectrumDockEnabled": true,
                    "RoundedScreenCornersEnabled": true,
                    "CalendarNotes": { "2026-12-01": "Old note" },
                    "Pomodoro": { "FocusMinutes": 25, "CompletedCycles": 3 }
                  },
                  "DesktopStudio": {
                    "MacTopMenuBarEnabled": true,
                    "MacGlassDockEnabled": true,
                    "MonitorMode": "Specific",
                    "TargetMonitorDeviceName": "\\\\.\\DISPLAY2"
                  },
                  "Devices": {
                    "HiddenDeviceIds": ["{hidden-monitor}"],
                    "FavoriteRenderDeviceIds": ["{fav-hp}"],
                    "DeviceMetadata": {
                      "{fav-hp}": { "CustomAlias": "Studio Headphones", "CustomIcon": "Headset" }
                    }
                  },
                  "Hotkeys": {
                    "OpenFlyout": { "Modifiers": ["Win", "Alt"], "Key": "V", "Enabled": true },
                    "CycleOutputDevices": { "Modifiers": ["Ctrl", "Alt"], "Key": "Q", "Enabled": true },
                    "ToggleGlobalMicMute": { "Modifiers": ["Alt"], "Key": "M", "Enabled": true },
                    "OpenIsland": { "Modifiers": ["Ctrl", "Alt"], "Key": "I", "Enabled": true },
                    "IslandQuickSwitch": { "Modifiers": ["Ctrl", "Alt"], "Key": "A", "Enabled": true },
                    "RadialWheel": { "Modifiers": ["Ctrl", "Alt"], "Key": "R", "Enabled": true },
                    "CommandPalette": { "Modifiers": ["Ctrl", "Alt"], "Key": "K", "Enabled": true },
                    "FocusMode": { "Modifiers": ["Ctrl", "Alt"], "Key": "F", "Enabled": true }
                  },
                  "Profiles": [
                    { "Id": "prof-gaming", "Name": "Gaming", "RenderDeviceId": "{fav-hp}" }
                  ],
                  "AutoSwitchRules": [
                    { "Id": "rule-cs2", "Name": "CS2", "Enabled": true, "Priority": 1, "ProcessName": "cs2.exe", "TargetProfileId": "prof-gaming" }
                  ]
                }
                """;

                File.WriteAllText(Path.Combine(tempDir, "settings.json"), legacyV4Json);
                var mgr = new SettingsManager(tempDir);
                var s = mgr.CurrentSettings;

                Assert.AreEqual(SettingsMigrator.CurrentSchema, s.SchemaVersion, "SchemaVersion must migrate cleanly");
                Assert.AreEqual("vi-VN", s.General.Language, "Explicit user language must be preserved");
                Assert.AreEqual(4, s.General.VolumeStepPercent, "VolumeStepPercent must be preserved");
                Assert.IsTrue(s.General.PreventAutoHijack, "PreventAutoHijack must be preserved");

                // OSD settings preserved
                Assert.IsTrue(s.Osd.Enabled);
                Assert.AreEqual(2200, s.Osd.DurationMs);

                // Device aliases, favorites, hidden devices preserved
                Assert.IsTrue(s.Devices.HiddenDeviceIds.Contains("{hidden-monitor}"));
                Assert.IsTrue(s.Devices.FavoriteRenderDeviceIds.Contains("{fav-hp}"));
                Assert.AreEqual("Studio Headphones", s.Devices.DeviceMetadata["{fav-hp}"].CustomAlias);
                Assert.AreEqual("Headset", s.Devices.DeviceMetadata["{fav-hp}"].CustomIcon);

                // Active hotkeys preserved (including IslandQuickSwitch -> CycleFavoriteOutputDevices migration)
                Assert.AreEqual("V", s.Hotkeys.OpenFlyout.Key);
                Assert.AreEqual("Q", s.Hotkeys.CycleOutputDevices.Key);
                Assert.AreEqual("M", s.Hotkeys.ToggleGlobalMicMute.Key);
                Assert.AreEqual("A", s.Hotkeys.CycleFavoriteOutputDevices.Key);

                // Profiles & rules preserved
                Assert.AreEqual(1, s.Profiles.Count);
                Assert.AreEqual("prof-gaming", s.Profiles[0].Id);
                Assert.AreEqual(1, s.AutoSwitchRules.Count);
                Assert.AreEqual("rule-cs2", s.AutoSwitchRules[0].Id);

                // Zero corrupt quarantine files produced
                Assert.AreEqual(0, Directory.GetFiles(tempDir, "settings.corrupt-*.json").Length, "Legacy v3/v4 JSON must not be quarantined as corrupt");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_V5_FlyoutViewModel_NowPlaying_AndPresentationPrivacyMasking()
        {
            string originalLang = Loc.Instance.Culture.Name;
            try
            {
                Loc.Instance.SetLanguage(Loc.English);

                var devices = new MockAudioDeviceService();
                var sessions = new MockAudioSessionService();
                var nowPlaying = new MockNowPlayingService();

                using var vm = new FlyoutViewModel(devices, sessions, new MockAudioRoutingService(), new MockLicenseService(LicenseStatus.Free), null, new AppSettings(), a => a());
                vm.AttachNowPlaying(nowPlaying);

                // Idle media collapses Now Playing bar
                Assert.IsFalse(vm.ShowNowPlaying, "Now Playing bar must collapse cleanly when no media is active");

                // Active media with artwork
                byte[] coverPng = CreateSampleArtworkPng();
                nowPlaying.Set(new NowPlayingInfo("Confidential Podcast", "Private Host", "Spotify", true, true, true, coverPng));

                Assert.IsTrue(vm.ShowNowPlaying, "Now Playing bar must show when media is active");
                Assert.AreEqual("Confidential Podcast", vm.NowPlayingTitle);
                Assert.IsTrue(vm.NowPlayingSubtitle.Contains("Private Host", StringComparison.Ordinal));
                Assert.IsTrue(vm.HasNowPlayingArtwork, "Artwork must be loaded when privacy is off");
                Assert.IsFalse(vm.ShowNowPlayingPrivacyIcon);

                // Enable Presentation Privacy -> masks title/subtitle, clears artwork, shows eye-off icon
                vm.SetPresentationPrivacyActive(true);
                Assert.IsTrue(vm.IsPresentationPrivacyActive);
                Assert.AreEqual(Loc.Get("Flyout_PrivacyHiddenTitle"), vm.NowPlayingTitle, "Title must be masked when Presentation Privacy is active");
                Assert.AreEqual(Loc.Get("Flyout_PrivacyHiddenSubtitle"), vm.NowPlayingSubtitle, "Subtitle must be masked when Presentation Privacy is active");
                Assert.IsNull(vm.NowPlayingArtwork, "Artwork must be hidden when Presentation Privacy is active");
                Assert.IsFalse(vm.HasNowPlayingArtwork);
                Assert.IsTrue(vm.ShowNowPlayingPrivacyIcon);

                // Disable Presentation Privacy -> restores live track metadata & artwork
                vm.SetPresentationPrivacyActive(false);
                Assert.IsFalse(vm.IsPresentationPrivacyActive);
                Assert.AreEqual("Confidential Podcast", vm.NowPlayingTitle);
                Assert.IsTrue(vm.NowPlayingSubtitle.Contains("Private Host", StringComparison.Ordinal));
                Assert.IsTrue(vm.HasNowPlayingArtwork);
                Assert.IsFalse(vm.ShowNowPlayingPrivacyIcon);

                // Clearing media collapses bar again
                nowPlaying.Set(null);
                Assert.IsFalse(vm.ShowNowPlaying, "Clearing media must collapse Now Playing bar");
            }
            finally
            {
                Loc.Instance.SetLanguage(originalLang);
            }
        }

        private void Test_V5_FlyoutWindow_NowPlaying_AndPresentationPrivacy_STA()
        {
            Exception? staError = null;
            string originalLang = Loc.Instance.Culture.Name;
            var t = new Thread(() =>
            {
                FlyoutWindow? win = null;
                try
                {
                    Loc.Instance.SetLanguage(Loc.English);
                    var devices = new MockAudioDeviceService();
                    devices.AddDevice(new AudioDeviceInfo("{spk}", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active, true, true, 0.65f, false, false, null, "Speaker"));
                    var sessions = new MockAudioSessionService();
                    var settings = new AppSettings();
                    var nowPlaying = new MockNowPlayingService();
                    nowPlaying.Set(new NowPlayingInfo("Demo Track", "Demo Artist", "Spotify", true, true, true));

                    win = new FlyoutWindow(devices, sessions, new MockAudioRoutingService(), new MockLicenseService(LicenseStatus.Free), settings);
                    win.AttachNowPlaying(nowPlaying);

                    Assert.IsTrue(win.ViewModel.ShowNowPlaying, "FlyoutWindow.AttachNowPlaying must propagate to ViewModel");
                    Assert.AreEqual("Demo Track", win.ViewModel.NowPlayingTitle);

                    win.SetPresentationPrivacyActive(true);
                    Assert.IsTrue(win.ViewModel.IsPresentationPrivacyActive);
                    Assert.AreEqual(Loc.Get("Flyout_PrivacyHiddenTitle"), win.ViewModel.NowPlayingTitle);

                    win.SetPresentationPrivacyActive(false);
                    Assert.IsFalse(win.ViewModel.IsPresentationPrivacyActive);
                    Assert.AreEqual("Demo Track", win.ViewModel.NowPlayingTitle);
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
                finally
                {
                    win?.Close();
                    Loc.Instance.SetLanguage(originalLang);
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();

            if (staError != null) throw new Exception("FlyoutWindow STA test failed: " + staError.Message, staError);
        }

        private void Test_V5_OsdOverlayWindow_LowBatteryAlert_AndMacOsPillBehavior_STA()
        {
            Exception? staError = null;
            string originalLang = Loc.Instance.Culture.Name;
            var t = new Thread(() =>
            {
                OsdOverlayWindow? osd = null;
                try
                {
                    Loc.Instance.SetLanguage(Loc.English);
                    var settings = new AppSettings();
                    settings.Osd.Enabled = true;
                    osd = new OsdOverlayWindow(settings);

                    static void PumpDispatcher()
                    {
                        var frame = new System.Windows.Threading.DispatcherFrame();
                        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                            System.Windows.Threading.DispatcherPriority.Background,
                            new Action(() => frame.Continue = false));
                        System.Windows.Threading.Dispatcher.PushFrame(frame);
                    }

                    // Standard macOS Pill OSD notices must not throw
                    osd.ShowDeviceSwitch("WH-1000XM5", isPlayback: true);
                    osd.ShowVolume("Speakers", 64, isMuted: false);
                    osd.ShowMicMute(isMuted: true);
                    PumpDispatcher();

                    var btHeadset = new AudioDeviceInfo(
                        "{bt-1}", "WH-1000XM5", "WH-1000XM5", EDataFlow.eRender, DeviceState.Active,
                        true, true, 0.6f, false, false, null, "Headphones", IsBluetooth: true, BatteryLevelPercent: 12);
                    var speakers = new AudioDeviceInfo(
                        "{spk-1}", "Desk Speakers", "Desk Speakers", EDataFlow.eRender, DeviceState.Active,
                        false, false, 0.5f, false, false, null, "Speaker");

                    // 1. Low-battery alert with fallback speaker shows interactive Switch button & fires event/callback
                    AudioDeviceInfo? requestedFallback = null;
                    osd.LowBatteryFallbackSwitchRequested += d => requestedFallback = d;
                    osd.ShowLowBatteryAlert(btHeadset, speakers);
                    PumpDispatcher();

                    var undoButton = osd.FindName("UndoButton") as Button;
                    Assert.NotNull(undoButton, "OsdOverlayWindow must have UndoButton for interactive actions");
                    Assert.AreEqual(Visibility.Visible, undoButton!.Visibility, "Low-battery alert with fallback speaker must show interactive switch button");
                    Assert.AreEqual(Loc.Format("Osd_LowBatterySwitchFormat", "Desk Speakers"), undoButton.Content?.ToString());

                    // Invoke click via RaiseEvent to verify fallback action fires cleanly
                    undoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    PumpDispatcher();
                    Assert.AreEqual("{spk-1}", requestedFallback?.Id, "Clicking fallback button must raise LowBatteryFallbackSwitchRequested with fallback speaker");

                    // 2. Low-battery alert with custom switchAction invokes callback directly
                    bool customSwitchCalled = false;
                    osd.ShowLowBatteryAlert(btHeadset, speakers, () => customSwitchCalled = true);
                    PumpDispatcher();
                    undoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    PumpDispatcher();
                    Assert.IsTrue(customSwitchCalled, "Custom switchAction must be invoked when provided");

                    // 3. Low-battery alert without fallback speaker hides the interactive button
                    osd.ShowLowBatteryAlert(btHeadset, fallbackSpeaker: null);
                    PumpDispatcher();
                    Assert.AreEqual(Visibility.Collapsed, undoButton.Visibility, "Low-battery alert without fallback speaker must hide action button");
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
                finally
                {
                    osd?.Close();
                    Loc.Instance.SetLanguage(originalLang);
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();

            if (staError != null) throw new Exception("OsdOverlayWindow STA test failed: " + staError.Message, staError);
        }

        private void Test_V5_SettingsFourTabs_SearchIndex_AndEnViSoundBarKeys()
        {
            // 1. Exactly 5 SettingsTab values for SoundBar v5.1.1 (including SoundHeadphones)
            var tabs = Enum.GetNames<SettingsTab>();
            Assert.AreEqual(5, tabs.Length, "SoundBar v5.1.1 must have exactly 5 Settings tabs");
            Assert.AreEqual("General", tabs[0]);
            Assert.AreEqual("SoundHeadphones", tabs[1]);
            Assert.AreEqual("AudioRouting", tabs[2]);
            Assert.AreEqual("Automation", tabs[3]);
            Assert.AreEqual("Hotkeys", tabs[4]);

            // 2. SettingsSearchIndex indexes all 5 tabs and supports bilingual queries
            var idx = SettingsSearchIndex.CreateDefault();
            Assert.IsTrue(idx.Search("mic").Count > 0, "Search index must match English 'mic'");
            Assert.IsTrue(idx.Search("phím tắt").Count > 0 || idx.Search("hotkey").Count > 0, "Search index must match Hotkeys");
            Assert.IsTrue(idx.Search("night mode").Count > 0 || idx.Search("chế độ ban đêm").Count > 0, "Search index must match Night Mode");
            Assert.IsTrue(idx.Search("bluetooth").Count > 0, "Search index must match Bluetooth Stereo Guard");
            Assert.IsTrue(idx.Search("lyrics").Count > 0, "Search index must match Synced/Floating Lyrics");

            // 3. New SoundBar v5.0 EN/VI keys exist and are translated in Vietnamese
            string[] v5Keys =
            [
                "Flyout_NowPlaying",
                "Flyout_MediaPrevious",
                "Flyout_MediaPlayPause",
                "Flyout_MediaNext",
                "Flyout_PrivacyHiddenTitle",
                "Flyout_PrivacyHiddenSubtitle",
                "Flyout_Profiles",
                "Flyout_ChatMix",
                "Flyout_ResetChatMix",
                "Osd_LowBatteryTitle",
                "Osd_LowBatteryMessageFormat",
                "Osd_LowBatterySwitchFormat",
                "Onboarding_PreviewControlCenter",
                "Onboarding_PreviewPillOsd",
                "Paywall_Pillar1Title",
                "Paywall_Pillar1Desc",
                "Paywall_Pillar2Title",
                "Paywall_Pillar2Desc",
                "Paywall_Pillar3Title",
                "Paywall_Pillar3Desc",
                "Paywall_Pillar4Title",
                "Paywall_Pillar4Desc"
            ];

            string originalLang = Loc.Instance.Culture.Name;
            try
            {
                Loc.Instance.SetLanguage(Loc.English);
                var en = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string key in v5Keys)
                {
                    string val = Loc.Get(key);
                    Assert.IsFalse(string.IsNullOrWhiteSpace(val), $"EN key '{key}' must not be empty");
                    Assert.AreNotEqual(key, val, $"EN key '{key}' must be defined in Strings.resx");
                    en[key] = val;
                }

                Loc.Instance.SetLanguage(Loc.Vietnamese);
                foreach (string key in v5Keys)
                {
                    string vi = Loc.Get(key);
                    Assert.IsFalse(string.IsNullOrWhiteSpace(vi), $"VI key '{key}' must not be empty");
                    Assert.AreNotEqual(key, vi, $"VI key '{key}' must be defined in Strings.vi.resx");
                    Assert.AreNotEqual(en[key], vi, $"VI key '{key}' must be translated in Strings.vi.resx");
                }
            }
            finally
            {
                Loc.Instance.SetLanguage(originalLang);
            }
        }

        private void Test_V501_HiddenMixerApps_FilteringHideRestore_AndBackwardsCompatibleDefaults()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_v501_defaults_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                // 1. Backwards-compatible deserialization of a v5.0.0 settings.json lacking v5.0.1 properties
                string v500Json = """
                {
                  "SchemaVersion": 5,
                  "General": {
                    "Theme": "System",
                    "Language": "en-US"
                  },
                  "Hotkeys": {
                    "OpenFlyout": { "Modifiers": ["Win", "Alt"], "Key": "V", "Enabled": true }
                  }
                }
                """;
                File.WriteAllText(Path.Combine(tempDir, "settings.json"), v500Json);
                var mgr = new SettingsManager(tempDir);
                var loaded = mgr.CurrentSettings;

                Assert.IsTrue(loaded.General.TrayScrollVolumeEnabled, "TrayScrollVolumeEnabled must default to true");
                Assert.IsTrue(loaded.General.PlayDeviceSwitchChime, "PlayDeviceSwitchChime must default to true");
                Assert.IsFalse(loaded.General.PersistentMicMuteBanner, "PersistentMicMuteBanner must default to false");
                Assert.NotNull(loaded.General.HiddenMixerApps, "HiddenMixerApps must default to non-null list");
                Assert.AreEqual(0, loaded.General.HiddenMixerApps.Count, "HiddenMixerApps must default to empty");
                Assert.IsNull(loaded.Hotkeys.CycleForegroundAppOutput, "CycleForegroundAppOutput must default to null");
                Assert.AreEqual(0, Directory.GetFiles(tempDir, "settings.corrupt-*.json").Length, "v5.0.0 JSON must not be quarantined");

                // 2. FlyoutViewModel HiddenMixerApps filtering + HideSessionCommand + RestoreAllHiddenMixerAppsCommand
                var devices = new MockAudioDeviceService();
                devices.AddDevice(new AudioDeviceInfo("{spk}", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active, true, true, 0.70f, false, false, null, "Speaker"));
                var sessions = new MockAudioSessionService();
                sessions.AddSession("spotify", 2001, "spotify.exe", volume: 0.75f);
                sessions.AddSession("discord", 2002, "discord.exe", volume: 0.60f);

                int saveCalls = 0;
                using var vm = new FlyoutViewModel(
                    devices,
                    sessions,
                    new MockAudioRoutingService(),
                    new MockLicenseService(LicenseStatus.Free),
                    null,
                    loaded,
                    a => a(),
                    saveSettings: () => saveCalls++);

                vm.Refresh();
                Assert.AreEqual(2, vm.Sessions.Count, "Both sessions must appear before hiding");
                Assert.IsFalse(vm.HasHiddenMixerApps);
                Assert.AreEqual(0, vm.HiddenMixerAppsCount);

                // Hide case-insensitively by process name
                vm.HideSessionCommand.Execute("SPOTIFY.EXE");
                Assert.AreEqual(1, saveCalls, "Hiding a mixer app must invoke SaveSettingsCallback");
                Assert.IsTrue(vm.HasHiddenMixerApps);
                Assert.AreEqual(1, vm.HiddenMixerAppsCount);
                Assert.AreEqual(1, vm.Sessions.Count, "Hidden app must be filtered out of Flyout sessions");
                Assert.AreEqual("discord", vm.Sessions[0].GroupKey);

                // Idempotent duplicate hide (different casing) must not create duplicate entries
                vm.HideMixerApp("spotify.exe");
                Assert.AreEqual(1, vm.HiddenMixerAppsCount, "Duplicate hide must be ignored case-insensitively");
                Assert.AreEqual(1, saveCalls, "Duplicate hide must not trigger redundant save");

                // Restore all hidden mixer apps
                vm.RestoreAllHiddenMixerAppsCommand.Execute(null);
                Assert.AreEqual(2, saveCalls, "Restoring hidden mixer apps must invoke SaveSettingsCallback");
                Assert.IsFalse(vm.HasHiddenMixerApps);
                Assert.AreEqual(0, vm.HiddenMixerAppsCount);
                Assert.AreEqual(2, vm.Sessions.Count, "Restored app must reappear in Flyout sessions");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_V501_CycleForegroundAppOutput_ProGating_AndPopulateInitialStatuses()
        {
            var hotkeys = new HotkeysSettings
            {
                CycleForegroundAppOutput = new HotkeyBinding(["Ctrl", "Alt"], "F", true)
            };

            using var svc = new GlobalHotkeyService(hotkeys);

            // Default IsProEntitled == true -> PopulateInitialStatuses populates CycleForegroundAppOutput
            Assert.IsTrue(svc.IsProEntitled, "GlobalHotkeyService defaults to Pro entitled until license updates it");
            Assert.IsTrue(
                svc.HotkeyDetails.ContainsKey(GlobalHotkeyService.HOTKEY_NAME_CYCLE_FOREGROUND_OUTPUT),
                "PopulateInitialStatuses must include CycleForegroundAppOutput when Pro entitled");
            Assert.AreEqual(
                "Ctrl+Alt+F",
                svc.HotkeyDetails[GlobalHotkeyService.HOTKEY_NAME_CYCLE_FOREGROUND_OUTPUT].KeyCombination);

            using var fired = new ManualResetEventSlim(false);
            int fireCount = 0;
            svc.CycleForegroundAppOutputShortcutTriggered += (_, _) =>
            {
                Interlocked.Increment(ref fireCount);
                fired.Set();
            };

            // Pro user -> TriggerHotkey dispatches CycleForegroundAppOutputShortcutTriggered
            svc.TriggerHotkey(GlobalHotkeyService.HOTKEY_CYCLE_FOREGROUND_OUTPUT_ID);
            Assert.IsTrue(fired.Wait(2000), "CycleForegroundAppOutputShortcutTriggered must fire when Pro entitled");
            Assert.AreEqual(1, Volatile.Read(ref fireCount));

            // Free user -> Rebind triggers PopulateInitialStatuses which removes Pro hotkey, and TriggerHotkey is gated
            fired.Reset();
            svc.IsProEntitled = false;
            svc.Rebind(hotkeys);
            Assert.IsFalse(
                svc.HotkeyDetails.ContainsKey(GlobalHotkeyService.HOTKEY_NAME_CYCLE_FOREGROUND_OUTPUT),
                "PopulateInitialStatuses must remove CycleForegroundAppOutput when not Pro entitled");
            Assert.IsFalse(
                svc.RegisteredHotkeys.ContainsKey(GlobalHotkeyService.HOTKEY_NAME_CYCLE_FOREGROUND_OUTPUT),
                "RegisteredHotkeys must not contain CycleForegroundAppOutput when not Pro entitled");

            svc.TriggerHotkey(GlobalHotkeyService.HOTKEY_CYCLE_FOREGROUND_OUTPUT_ID);
            Assert.IsFalse(fired.Wait(200), "CycleForegroundAppOutputShortcutTriggered must NOT fire for Free users");
            Assert.AreEqual(1, Volatile.Read(ref fireCount));

            // Re-enabling Pro -> Rebind repopulates status and unlocks TriggerHotkey
            svc.IsProEntitled = true;
            svc.Rebind(hotkeys);
            Assert.IsTrue(
                svc.HotkeyDetails.ContainsKey(GlobalHotkeyService.HOTKEY_NAME_CYCLE_FOREGROUND_OUTPUT),
                "Rebinding as Pro must repopulate CycleForegroundAppOutput status");
            svc.TriggerHotkey(GlobalHotkeyService.HOTKEY_CYCLE_FOREGROUND_OUTPUT_ID);
            Assert.IsTrue(fired.Wait(2000), "CycleForegroundAppOutputShortcutTriggered must fire again after Pro upgrade");
            Assert.AreEqual(2, Volatile.Read(ref fireCount));
        }

        private void Test_V501_OsdOverlayWindow_ClickableMicMutePill_PersistentMode_AndAutoDismiss_STA()
        {
            Exception? staError = null;
            string originalLang = Loc.Instance.Culture.Name;
            var t = new Thread(() =>
            {
                OsdOverlayWindow? osd = null;
                try
                {
                    Loc.Instance.SetLanguage(Loc.English);
                    var settings = new AppSettings();
                    settings.Osd.Enabled = true;
                    osd = new OsdOverlayWindow(settings);

                    static void PumpDispatcher()
                    {
                        var frame = new System.Windows.Threading.DispatcherFrame();
                        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                            System.Windows.Threading.DispatcherPriority.Background,
                            new Action(() => frame.Continue = false));
                        System.Windows.Threading.Dispatcher.PushFrame(frame);
                    }

                    var undoButton = osd.FindName("UndoButton") as Button;
                    Assert.NotNull(undoButton, "OsdOverlayWindow must expose UndoButton for clickable Unmute pill");

                    // 1. Persistent muted pill with clickable Unmute button disables auto-hide timer
                    bool unmuteClicked = false;
                    osd.ShowMicMute(isMuted: true, unmuteAction: () => unmuteClicked = true, persistent: true);
                    PumpDispatcher();

                    Assert.IsTrue(osd.IsPersistent, "Persistent mic-mute banner must set IsPersistent = true");
                    Assert.IsTrue(osd.IsActionButtonVisible, "Clickable Unmute pill button must be visible");
                    Assert.IsFalse(osd.IsAutoHideTimerRunning, "Auto-hide timer must be disabled in persistent mode");
                    Assert.AreEqual(Visibility.Visible, osd.Visibility);
                    Assert.AreEqual(Loc.Get("Osd_UnmuteMic"), undoButton!.Content?.ToString(), "Button text must use localized Osd_UnmuteMic");

                    // 2. Clicking Unmute invokes callback, exits persistent mode, and hides action button
                    undoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    PumpDispatcher();
                    Assert.IsTrue(unmuteClicked, "Clicking Unmute button must invoke unmuteAction");
                    Assert.IsFalse(osd.IsPersistent, "Clicking Unmute must clear persistent mode");
                    Assert.IsFalse(osd.IsActionButtonVisible, "Clicking Unmute must hide action button");

                    // 3. Re-show persistent, then external ShowMicMute(false) dismisses persistent mode and starts auto-hide
                    osd.ShowMicMute(isMuted: true, unmuteAction: () => { }, persistent: true);
                    PumpDispatcher();
                    Assert.IsTrue(osd.IsPersistent);
                    Assert.IsFalse(osd.IsAutoHideTimerRunning);

                    osd.ShowMicMute(isMuted: false);
                    PumpDispatcher();
                    Assert.IsFalse(osd.IsPersistent, "Unmuting must clear persistent mode");
                    Assert.IsFalse(osd.IsActionButtonVisible, "Unmuting must hide the Unmute button");
                    Assert.IsTrue(osd.IsAutoHideTimerRunning, "Unmute confirmation notice must auto-dismiss via timer");

                    // 4. Backwards-compatible 1-arg call behaves as non-persistent without action button
                    osd.ShowMicMute(isMuted: true);
                    PumpDispatcher();
                    Assert.IsFalse(osd.IsPersistent, "1-arg ShowMicMute(true) must default to non-persistent");
                    Assert.IsFalse(osd.IsActionButtonVisible, "1-arg ShowMicMute(true) must not show action button");
                    Assert.IsTrue(osd.IsAutoHideTimerRunning, "Non-persistent ShowMicMute(true) must run auto-hide timer");
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
                finally
                {
                    osd?.Close();
                    Loc.Instance.SetLanguage(originalLang);
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();

            if (staError != null) throw new Exception("OsdOverlayWindow v5.0.1 STA test failed: " + staError.Message, staError);
        }

        private void Test_V501_TrayWheelInputMonitor_HitTestBoundaries_AndZombieSessionPruning()
        {
            // 1. TrayWheelInputMonitor.IsPointInTrayRect half-open [Left, Right) x [Top, Bottom) boundaries
            var rect = new TrayWheelInputMonitor.RECT { Left = 100, Top = 200, Right = 124, Bottom = 224 };
            Assert.IsTrue(TrayWheelInputMonitor.IsPointInTrayRect(112, 212, rect), "Interior point must hit");
            Assert.IsTrue(TrayWheelInputMonitor.IsPointInTrayRect(100, 200, rect), "Top-left corner must be inclusive");
            Assert.IsTrue(TrayWheelInputMonitor.IsPointInTrayRect(123, 223, rect), "Bottom-right - 1 must be inclusive");
            Assert.IsFalse(TrayWheelInputMonitor.IsPointInTrayRect(124, 212, rect), "Right edge must be exclusive");
            Assert.IsFalse(TrayWheelInputMonitor.IsPointInTrayRect(112, 224, rect), "Bottom edge must be exclusive");
            Assert.IsFalse(TrayWheelInputMonitor.IsPointInTrayRect(99, 200, rect), "Left-outside point must miss");
            Assert.IsFalse(TrayWheelInputMonitor.IsPointInTrayRect(100, 199, rect), "Top-outside point must miss");

            // Empty and inverted rects must never hit
            Assert.IsFalse(TrayWheelInputMonitor.IsPointInTrayRect(100, 200, new TrayWheelInputMonitor.RECT { Left = 100, Top = 200, Right = 100, Bottom = 224 }), "Zero-width rect must miss");
            Assert.IsFalse(TrayWheelInputMonitor.IsPointInTrayRect(100, 200, new TrayWheelInputMonitor.RECT { Left = 100, Top = 200, Right = 124, Bottom = 200 }), "Zero-height rect must miss");
            Assert.IsFalse(TrayWheelInputMonitor.IsPointInTrayRect(110, 210, new TrayWheelInputMonitor.RECT { Left = 124, Top = 200, Right = 100, Bottom = 224 }), "Inverted X rect must miss");
            Assert.IsFalse(TrayWheelInputMonitor.IsPointInTrayRect(110, 210, new TrayWheelInputMonitor.RECT { Left = 100, Top = 224, Right = 124, Bottom = 200 }), "Inverted Y rect must miss");

            // 2. AudioSessionService zombie-session pruning helpers
            Assert.IsFalse(AudioSessionService.IsZombieSession(999999, isSystemSounds: true, _ => false), "System sounds session must never be pruned as zombie");
            Assert.IsFalse(AudioSessionService.IsZombieSession(0, isSystemSounds: false, _ => false), "PID 0 must not be treated as zombie");
            Assert.IsFalse(AudioSessionService.IsZombieSession(-5, isSystemSounds: false, _ => false), "Negative PID must not be treated as zombie");
            Assert.IsTrue(AudioSessionService.IsZombieSession(12345, isSystemSounds: false, _ => false), "Dead process probe must flag zombie session");
            Assert.IsFalse(AudioSessionService.IsZombieSession(12345, isSystemSounds: false, _ => true), "Live process probe must keep session");

            AudioSessionService.ClearProcessLivenessCache();
            Assert.IsFalse(AudioSessionService.IsProcessAlive(0), "PID 0 must not report alive");
            Assert.IsFalse(AudioSessionService.IsProcessAlive(-1), "Negative PID must not report alive");
            Assert.IsTrue(AudioSessionService.IsProcessAlive(Environment.ProcessId), "Current test process PID must report alive");
            Assert.IsFalse(AudioSessionService.IsZombieSession(Environment.ProcessId, isSystemSounds: false), "Current test process must not be flagged as zombie");
            Assert.IsFalse(AudioSessionService.IsProcessAlive(int.MaxValue), "Non-existent PID must report not alive");
            Assert.IsTrue(AudioSessionService.IsZombieSession(int.MaxValue, isSystemSounds: false), "Non-existent PID must be flagged as zombie");
        }

        private void Test_V510_SettingsViewModel_InstantApply_FlushPendingChanges_SavesAndClearsHasChanges()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_v510_flush_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsMgr = new SettingsManager(tempDir);
                var devSvc = new MockAudioDeviceService();
                var profMgr = new ProfileManager(settingsMgr, devSvc);
                using var ruleEng = new AutoSwitchRuleEngine(profMgr, settingsMgr);
                var mockStartup = new StubStartupService();

                using var vm = new SettingsViewModel(settingsMgr, devSvc, profMgr, ruleEng, mockStartup);
                Assert.IsFalse(vm.HasChanges, "SettingsViewModel must start with HasChanges == false");

                // Modify settings -> triggers debounced change flag
                vm.GeneralTab.VolumeStepPercent = 7;
                vm.GeneralTab.OsdDurationMs = 1800;
                Assert.IsTrue(vm.HasChanges, "Modifying a setting must set HasChanges == true");

                // Flush synchronously -> saves to disk and clears HasChanges
                vm.FlushPendingChanges();
                Assert.IsFalse(vm.HasChanges, "FlushPendingChanges must clear HasChanges to false");

                // Verify settings were persisted to disk
                var reloaded = new SettingsManager(tempDir);
                Assert.AreEqual(7, reloaded.CurrentSettings.General.VolumeStepPercent, "Persisted VolumeStepPercent must match flushed value");
                Assert.AreEqual(1800, reloaded.CurrentSettings.Osd.DurationMs, "Persisted OsdDurationMs must match flushed value");

                // Calling FlushPendingChanges again when clean must be a safe no-op
                vm.FlushPendingChanges();
                Assert.IsFalse(vm.HasChanges);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_V510_SettingsWindow_MacGlassmorphism_TrafficLights_InstantApplyClose_STA()
        {
            // WPF's Application singleton cannot be safely torn down and recreated within the same AppDomain
            // without breaking subsequent non-Application STA/MTA tests in the shared runner process.
            // Run the real WPF Application + SettingsWindow STA test in an isolated child runner process.
            if (!string.Equals(Environment.GetEnvironmentVariable("QAS_V510_SETTINGS_STA_CHILD"), "1", StringComparison.Ordinal))
            {
                string exePath = Environment.ProcessPath
                    ?? throw new InvalidOperationException("Unable to resolve test runner executable path.");

                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--filter Test_V510_SettingsWindow_MacGlassmorphism_TrafficLights_InstantApplyClose_STA",
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.Environment["QAS_V510_SETTINGS_STA_CHILD"] = "1";

                using var proc = System.Diagnostics.Process.Start(psi)
                    ?? throw new InvalidOperationException("Failed to start isolated STA child test process.");
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(30000))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    throw new TimeoutException("Isolated SettingsWindow v5.1.0 STA child process timed out.");
                }

                Assert.AreEqual(0, proc.ExitCode, $"Isolated SettingsWindow v5.1.0 STA child test failed (exit {proc.ExitCode}):\n{stdout}\n{stderr}");
                Assert.IsTrue(stdout.Contains("[PASS] Test_V510_SettingsWindow_MacGlassmorphism_TrafficLights_InstantApplyClose_STA", StringComparison.Ordinal),
                    $"Child process did not report test pass:\n{stdout}\n{stderr}");
                return;
            }

            Exception? staError = null;
            string originalLang = Loc.Instance.Culture.Name;
            string originalTheme = ThemeManager.CurrentTheme;
            var t = new Thread(() =>
            {
                string tempDir = Path.Combine(Path.GetTempPath(), "qas_v510_win_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                try
                {
                    void RunSettingsWindowChecks()
                    {
                        Loc.Instance.SetLanguage(Loc.English);

                        static void PumpDispatcher()
                        {
                            var frame = new System.Windows.Threading.DispatcherFrame();
                            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                                System.Windows.Threading.DispatcherPriority.Background,
                                new Action(() => frame.Continue = false));
                            System.Windows.Threading.Dispatcher.PushFrame(frame);
                        }

                        foreach (bool isDark in new[] { true, false })
                        {
                            string themeName = isDark ? "Dark" : "Light";
                            var settingsMgr = new SettingsManager(tempDir);
                            settingsMgr.CurrentSettings.General.Theme = themeName;
                            var devSvc = new MockAudioDeviceService();
                            var profMgr = new ProfileManager(settingsMgr, devSvc);
                            using var ruleEng = new AutoSwitchRuleEngine(profMgr, settingsMgr);
                            var mockStartup = new StubStartupService();
                            var vm = new SettingsViewModel(settingsMgr, devSvc, profMgr, ruleEng, mockStartup, new MockLicenseService(LicenseStatus.Free));

                            SettingsWindow? win = null;
                            try
                            {
                                win = new SettingsWindow(vm, new MockLicenseService(LicenseStatus.Free))
                                {
                                    ShowInTaskbar = false,
                                    ShowActivated = false,
                                    Left = -32000,
                                    Top = -32000
                                };

                                // Verify macOS traffic lights and collapsed-by-default Advanced & Data expander exist
                                var btnClose = win.FindName("BtnTrafficClose") as Button;
                                var btnMin = win.FindName("BtnTrafficMinimize") as Button;
                                var btnMax = win.FindName("BtnTrafficMaximize") as Button;
                                var expanderAdvanced = win.FindName("ExpanderAdvancedData") as Expander;
                                Assert.NotNull(btnClose, $"BtnTrafficClose must exist in {themeName} theme");
                                Assert.NotNull(btnMin, $"BtnTrafficMinimize must exist in {themeName} theme");
                                Assert.NotNull(btnMax, $"BtnTrafficMaximize must exist in {themeName} theme");
                                Assert.NotNull(expanderAdvanced, $"ExpanderAdvancedData must exist in {themeName} theme");
                                Assert.IsFalse(expanderAdvanced!.IsExpanded, $"ExpanderAdvancedData must be collapsed by default in {themeName} theme");

                                // Verify glassmorphism brush tokens resolve cleanly in both translucent and reduce-transparency modes
                                ThemeManager.ApplyBrushes(win.Resources, isDark, reduceTransparency: false, isTinted: false);
                                var sidebarBrush = win.TryFindResource("MacGlassSidebarBrush") as SolidColorBrush;
                                var contentBrush = win.TryFindResource("MacGlassContentBrush") as SolidColorBrush;
                                Assert.NotNull(sidebarBrush, $"MacGlassSidebarBrush must resolve in {themeName} theme");
                                Assert.NotNull(contentBrush, $"MacGlassContentBrush must resolve in {themeName} theme");
                                Assert.AreEqual(
                                    isDark ? Color.FromArgb(0x52, 0x16, 0x1A, 0x24) : Color.FromArgb(0x66, 0xF4, 0xF7, 0xFC),
                                    sidebarBrush!.Color,
                                    $"MacGlassSidebarBrush color mismatch in {themeName} theme");
                                Assert.AreEqual(
                                    isDark ? Color.FromArgb(0x6E, 0x12, 0x16, 0x20) : Color.FromArgb(0x7A, 0xFA, 0xFC, 0xFF),
                                    contentBrush!.Color,
                                    $"MacGlassContentBrush color mismatch in {themeName} theme");

                                ThemeManager.ApplyBrushes(win.Resources, isDark, reduceTransparency: true);
                                var opaqueSidebar = win.TryFindResource("MacGlassSidebarBrush") as SolidColorBrush;
                                var opaqueContent = win.TryFindResource("MacGlassContentBrush") as SolidColorBrush;
                                Assert.NotNull(opaqueSidebar, $"Opaque MacGlassSidebarBrush must resolve in {themeName} theme");
                                Assert.NotNull(opaqueContent, $"Opaque MacGlassContentBrush must resolve in {themeName} theme");
                                Assert.AreEqual(0xFF, opaqueSidebar!.Color.A, "Reduce-transparency sidebar brush must be opaque");
                                Assert.AreEqual(0xFF, opaqueContent!.Color.A, "Reduce-transparency content brush must be opaque");

                                // Show off-screen so Loaded/OnClosing lifecycle runs cleanly
                                win.Show();
                                PumpDispatcher();

                                // Modify a setting so HasChanges == true, then close -> must flush & close without blocking dialog
                                int targetStep = isDark ? 6 : 8;
                                vm.GeneralTab.VolumeStepPercent = targetStep;
                                Assert.IsTrue(vm.HasChanges, "HasChanges must be true before closing");

                                win.Close();
                                PumpDispatcher();

                                Assert.IsFalse(vm.HasChanges, $"Closing SettingsWindow in {themeName} theme must flush pending changes");
                                var reloaded = new SettingsManager(tempDir);
                                Assert.AreEqual(targetStep, reloaded.CurrentSettings.General.VolumeStepPercent, $"Closing SettingsWindow in {themeName} theme must persist flushed settings to disk");
                                win = null;
                            }
                            finally
                            {
                                try { win?.ForceClose(); } catch { }
                            }
                        }
                    }

                    if (Application.Current == null)
                    {
                        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary
                        {
                            Source = new Uri("pack://application:,,,/QuickAudioSwitcher;component/Themes/AppResources.xaml", UriKind.Absolute)
                        });
                        app.Startup += (_, _) =>
                        {
                            try
                            {
                                RunSettingsWindowChecks();
                            }
                            catch (Exception ex)
                            {
                                staError = ex;
                            }
                            finally
                            {
                                ThemeManager.ApplyTheme(originalTheme);
                                Loc.Instance.SetLanguage(originalLang);
                                app.Shutdown();
                            }
                        };
                        app.Run();
                    }
                    else
                    {
                        RunSettingsWindowChecks();
                    }
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
                finally
                {
                    ThemeManager.ApplyTheme(originalTheme);
                    Loc.Instance.SetLanguage(originalLang);
                    try { Directory.Delete(tempDir, true); } catch { }
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();

            if (staError != null) throw new Exception("SettingsWindow v5.1.0 STA test failed: " + staError.ToString(), staError);
        }

        private void Test_V511_OpenBetaLicense_AllFeaturesUnlocked_AndLegacyGatingPreserved()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_v511_lic_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var mgr = new SettingsManager(tempDir);

                // 1. v5.4.0.0 transition: DefaultOpenBetaAllFree is now false; explicit openBetaAllFree: true still unlocks all Pro features
                Assert.IsFalse(StoreLicenseService.DefaultOpenBetaAllFree, "DefaultOpenBetaAllFree must be false in v5.4.0.0 Free+Pro release");
                var openBeta = new StoreLicenseService(settingsManager: mgr, openBetaAllFree: true);
                Assert.IsTrue(openBeta.IsOpenBetaFree, "Explicit Open Beta mode must report IsOpenBetaFree == true");
                Assert.IsTrue(openBeta.IsPro, "Open Beta license must report IsPro == true");
                Assert.IsTrue(openBeta.CanUseFeature(ProFeature.PerAppMixer), "Open Beta must unlock PerAppMixer");
                Assert.IsTrue(openBeta.CanUseFeature(ProFeature.AutoSwitchProfiles), "Open Beta must unlock AutoSwitchProfiles");
                Assert.IsTrue(openBeta.CanUseFeature(ProFeature.ChatMix), "Open Beta must unlock ChatMix");

                // 2. Default production mode (openBetaAllFree: false) auto-starts a v5.4.0.0 trial (7d fresh / 14d returning Beta)
                var freshMgr = new SettingsManager(Path.Combine(tempDir, "fresh"));
                var v540 = new StoreLicenseService(settingsManager: freshMgr, openBetaAllFree: false);
                Assert.IsFalse(v540.IsOpenBetaFree, "Production mode must report IsOpenBetaFree == false");
                Assert.IsTrue(v540.IsTrialActive, "Fresh install must auto-start v5.4.0.0 7-day Pro trial");
                Assert.IsTrue(v540.IsPro, "Active v5.4.0.0 trial must grant IsPro == true");
                Assert.AreEqual(LicenseStatus.TrialActive, v540.CurrentStatus);
                Assert.AreEqual(FreeProProgram.NewInstallTrialDays, v540.DaysRemainingInTrial);
                Assert.AreEqual(ILicenseService.MaxFreeUsesPerFeature, v540.GetRemainingFreeUses(ProFeature.PerAppMixer));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_V511_SoundEnhancer_NightModeCompression_AndCleanRestore()
        {
            var sessions = new MockAudioSessionService();
            sessions.AddSession("vlc", 4101, "vlc.exe", volume: 0.90f);
            sessions.SetSessionPeakValue("vlc", 0.95f);

            using var enhancer = new SoundEnhancerService(sessions);
            enhancer.NightModeCeilingPercent = 50; // 0.50 ceiling

            SoundPresetMode? lastModeEvent = null;
            enhancer.ModeChanged += (_, mode) => lastModeEvent = mode;

            // Enable Night Mode and drive deterministic compression ticks
            enhancer.SetMode(SoundPresetMode.NightMode);
            Assert.AreEqual(SoundPresetMode.NightMode, enhancer.ActiveMode);
            Assert.AreEqual(SoundPresetMode.NightMode, lastModeEvent);

            enhancer.ProcessNightModeTick();
            enhancer.ProcessNightModeTick();

            float compressedVol = sessions.GetActiveSessions().Single(s => s.GroupKey == "vlc").Volume;
            Assert.IsTrue(compressedVol < 0.70f, $"High peak (0.95) above 50% ceiling must attenuate session volume (got {compressedVol:F3})");
            Assert.IsTrue(compressedVol >= 0.05f, "Compressed volume must remain audible (>= 0.05)");
            Assert.IsTrue(sessions.TransientVolumeCallsCount > 0, "Night Mode compression must apply transient volume updates");

            // Switch to Off -> restores original 0.90 volume cleanly
            enhancer.SetMode(SoundPresetMode.Off);
            Assert.AreEqual(SoundPresetMode.Off, enhancer.ActiveMode);
            float restoredVol = sessions.GetActiveSessions().Single(s => s.GroupKey == "vlc").Volume;
            Assert.AreApproximatelyEqual(0.90f, restoredVol, 1e-3f, "Switching SoundEnhancer back to Off must restore original session volume cleanly");
        }

        private void Test_V511_BluetoothStereoGuard_ReroutesHandsFreeMicToNonBtFallback()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_v511_btguard_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var mgr = new SettingsManager(tempDir);
                mgr.CurrentSettings.SoundLab.BluetoothStereoGuardEnabled = true;

                var devices = new MockAudioDeviceService();
                devices.AddDevice(new AudioDeviceInfo(
                    "{bt-out}", "WH-1000XM5 Stereo", "WH-1000XM5", EDataFlow.eRender, DeviceState.Active,
                    true, true, 0.75f, false, false, null, "Headphones", IsBluetooth: true));
                devices.AddDevice(new AudioDeviceInfo(
                    "{bt-hfp-mic}", "Headset (WH-1000XM5 Hands-Free AG Audio)", "WH-1000XM5 Hands-Free", EDataFlow.eCapture, DeviceState.Active,
                    true, true, 0.80f, false, false, null, "Headset", IsBluetooth: true));
                devices.AddDevice(new AudioDeviceInfo(
                    "{usb-mic}", "Blue Yeti USB Microphone", "Blue Yeti", EDataFlow.eCapture, DeviceState.Active,
                    false, false, 0.85f, false, false, null, "Microphone", IsBluetooth: false));

                using var guard = new BluetoothStereoGuardService(devices, mgr, a => a());
                (string BtName, string MicName)? protectedEvent = null;
                guard.StereoProtected += (_, args) => protectedEvent = args;

                bool rerouted = guard.Evaluate();
                Assert.IsTrue(rerouted, "BluetoothStereoGuard must reroute capture when BT output + BT Hands-Free mic are active");
                Assert.IsTrue(guard.IsStereoProtectedActive, "IsStereoProtectedActive must be true after reroute");
                Assert.NotNull(protectedEvent, "StereoProtected event must fire on reroute");
                Assert.AreEqual("Blue Yeti", protectedEvent!.Value.MicName);

                // Verify DeviceSwitch.SetInput switched all capture roles to the non-BT fallback mic
                Assert.AreEqual("{usb-mic}", devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole)?.Id, "Capture eConsole must switch to non-BT fallback mic");
                Assert.AreEqual("{usb-mic}", devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eMultimedia)?.Id, "Capture eMultimedia must switch to non-BT fallback mic");
                Assert.AreEqual("{usb-mic}", devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)?.Id, "Capture eCommunications must switch to non-BT fallback mic");

                // Subsequent evaluate sees non-BT mic already active -> no redundant switch, still protected
                Assert.IsFalse(guard.Evaluate(), "Second Evaluate() must be a no-op once already on non-BT mic");
                Assert.IsTrue(guard.IsStereoProtectedActive);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_V511_MicSidetone_NoiseGateAndHighPass_AttenuatesSilenceAndPassesVoice()
        {
            // 1. Low-level noise / silence below gate threshold must be zeroed out
            float[] quietBuffer = new float[256];
            for (int i = 0; i < quietBuffer.Length; i++)
            {
                quietBuffer[i] = 0.005f * MathF.Sin(2f * MathF.PI * 120f * i / 48000f);
            }
            float prevIn = 0f, prevOut = 0f;
            MicSidetoneService.ApplyNoiseGateAndHighPass(quietBuffer, gain: 1.0f, gateThreshold: 0.05f, ref prevIn, ref prevOut);
            float maxQuiet = quietBuffer.Max(MathF.Abs);
            Assert.AreEqual(0f, maxQuiet, "Samples below noise gate threshold must be attenuated to exact silence (0f)");

            // 2. Pure DC offset must be removed by the 80Hz high-pass filter and gated out
            float[] dcBuffer = new float[512];
            Array.Fill(dcBuffer, 0.25f);
            prevIn = 0.25f;
            prevOut = 0f;
            MicSidetoneService.ApplyNoiseGateAndHighPass(dcBuffer, gain: 1.0f, gateThreshold: 0.05f, ref prevIn, ref prevOut);
            Assert.AreEqual(0f, dcBuffer.Max(MathF.Abs), "Steady DC offset must be blocked by high-pass filter + noise gate");

            // 3. Clear 1kHz voice-band sine wave above gate threshold must pass through with gain & safe limiter
            float[] voiceBuffer = new float[512];
            for (int i = 0; i < voiceBuffer.Length; i++)
            {
                voiceBuffer[i] = 0.40f * MathF.Sin(2f * MathF.PI * 1000f * i / 48000f);
            }
            prevIn = 0f;
            prevOut = 0f;
            MicSidetoneService.ApplyNoiseGateAndHighPass(voiceBuffer, gain: 1.0f, gateThreshold: 0.05f, ref prevIn, ref prevOut);
            float rmsVoice = MathF.Sqrt(voiceBuffer.Average(s => s * s));
            Assert.IsTrue(rmsVoice > 0.20f, $"1kHz voice signal above gate must pass through (RMS={rmsVoice:F3})");
            Assert.IsTrue(voiceBuffer.All(s => s >= -0.98f && s <= 0.98f), "Output must stay within [-0.98, 0.98] safety limiter");

            // 4. Default service state must start disabled (0% CPU on launch)
            using var svc = new MicSidetoneService();
            Assert.IsFalse(svc.IsEnabled, "MicSidetoneService must default to disabled on launch");
        }

        private void Test_V511_PublicSafeMode_LocksSpeakerOnUntrustedWifi_AllowsHeadphonesAndTrustedWifi()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_v511_pubsafe_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var mgr = new SettingsManager(tempDir);
                mgr.CurrentSettings.SoundLab.PublicSafeModeEnabled = true;
                mgr.CurrentSettings.SoundLab.PublicSafeLockOnMonitorUnplug = true;
                mgr.CurrentSettings.SoundLab.TrustedHomeWifiSsids = ["Home_Fiber_5G"];

                var devices = new MockAudioDeviceService();
                devices.AddDevice(new AudioDeviceInfo(
                    "{spk}", "Realtek Speakers", "Laptop Speakers", EDataFlow.eRender, DeviceState.Active,
                    true, true, 0.72f, false, false, null, "Speaker"));
                devices.AddDevice(new AudioDeviceInfo(
                    "{hp}", "Sony WH-1000XM5 Headphones", "WH-1000XM5", EDataFlow.eRender, DeviceState.Active,
                    false, false, 0.65f, false, false, null, "Headphones", IsBluetooth: true));

                int pauseCalls = 0;
                using var svc = new PublicSafeModeService(devices, mgr, pauseMedia: () => pauseCalls++, ssidProvider: () => "Starbucks_Guest");

                // 1. Trusted Wi-Fi with speakers -> normal playback allowed
                Assert.IsFalse(svc.EvaluateContext("Home_Fiber_5G", externalMonitorDisconnected: false), "Trusted Wi-Fi must allow speaker playback");
                Assert.IsFalse(svc.IsPublicSafeActive);
                Assert.AreEqual(0, pauseCalls);
                Assert.AreApproximatelyEqual(0.72f, devices.GetActiveDevices(EDataFlow.eRender).Single(d => d.Id == "{spk}").MasterVolume, 1e-3f);

                // 2. Untrusted Wi-Fi with speakers -> mutes to 0%, mutes endpoint, pauses media
                (string Reason, string DeviceName)? triggered = null;
                svc.PublicSafeTriggered += (_, args) => triggered = args;
                Assert.IsTrue(svc.EvaluateContext("Starbucks_Guest", externalMonitorDisconnected: false), "Untrusted Wi-Fi must lock speakers");
                Assert.IsTrue(svc.IsPublicSafeActive);
                Assert.AreEqual(1, pauseCalls, "Public Safe trigger must pause active media");
                Assert.NotNull(triggered);
                var spkAfter = devices.GetActiveDevices(EDataFlow.eRender).Single(d => d.Id == "{spk}");
                Assert.AreApproximatelyEqual(0f, spkAfter.MasterVolume, 1e-3f, "Speaker volume must be set to 0%");
                Assert.IsTrue(spkAfter.IsMuted, "Speaker must be muted");

                // 3. Monitor unplug even on trusted Wi-Fi -> locks speakers
                devices.SetMasterVolume("{spk}", 0.55f);
                devices.SetMasterMute("{spk}", false);
                Assert.IsTrue(svc.EvaluateContext("Home_Fiber_5G", externalMonitorDisconnected: true), "External monitor unplug must lock speakers");
                Assert.AreEqual(2, pauseCalls);
                var spkUnplug = devices.GetActiveDevices(EDataFlow.eRender).Single(d => d.Id == "{spk}");
                Assert.AreApproximatelyEqual(0f, spkUnplug.MasterVolume, 1e-3f);
                Assert.IsTrue(spkUnplug.IsMuted);

                // 4. Headphones on untrusted Wi-Fi -> private audio allowed untouched
                devices.SetDefaultDevice("{hp}", ERole.eMultimedia);
                devices.SetDefaultDevice("{hp}", ERole.eConsole);
                Assert.IsFalse(svc.EvaluateContext("Starbucks_Guest", externalMonitorDisconnected: false), "Headphones must be allowed on untrusted Wi-Fi");
                Assert.IsFalse(svc.IsPublicSafeActive);
                Assert.AreEqual(2, pauseCalls, "Headphones must not trigger media pause");
                var hpAfter = devices.GetActiveDevices(EDataFlow.eRender).Single(d => d.Id == "{hp}");
                Assert.AreApproximatelyEqual(0.65f, hpAfter.MasterVolume, 1e-3f, "Headphone volume must remain unchanged");
                Assert.IsFalse(hpAfter.IsMuted, "Headphones must not be muted");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_V511_SyncedLyrics_LrcParser_PrivacyMasking_AndAlbumArtColorExtractor()
        {
            // 1. LRC parser ([mm:ss.xx], [mm:ss.xxx], multi-timestamp, metadata skip) & active line binary search
            string sampleLrc = """
            [ti:Midnight City]
            [ar:M83]
            [00:12.50]Waiting in a car
            [00:16.250]Waiting for a ride in the dark
            [00:20.00][00:40.00]The city is my church
            """;

            var lines = SyncedLyricsService.ParseLrc(sampleLrc);
            Assert.AreEqual(4, lines.Count, "LRC parser must expand multi-timestamp lines and skip metadata tags");
            Assert.AreEqual("Waiting in a car", lines[0].Text);
            Assert.AreEqual(TimeSpan.FromMilliseconds(12500), lines[0].Timestamp);
            Assert.AreEqual("Waiting for a ride in the dark", lines[1].Text);
            Assert.AreEqual(TimeSpan.FromMilliseconds(16250), lines[1].Timestamp);
            Assert.AreEqual("The city is my church", lines[2].Text);
            Assert.AreEqual(TimeSpan.FromSeconds(20), lines[2].Timestamp);
            Assert.AreEqual("The city is my church", lines[3].Text);
            Assert.AreEqual(TimeSpan.FromSeconds(40), lines[3].Timestamp);

            Assert.IsNull(SyncedLyricsService.GetActiveLine(lines, TimeSpan.FromSeconds(5)), "Before first timestamp must return null");
            Assert.AreEqual("Waiting in a car", SyncedLyricsService.GetActiveLine(lines, TimeSpan.FromSeconds(14))?.Text);
            Assert.AreEqual("Waiting for a ride in the dark", SyncedLyricsService.GetActiveLine(lines, TimeSpan.FromSeconds(19.9))?.Text);
            Assert.AreEqual("The city is my church", SyncedLyricsService.GetActiveLine(lines, TimeSpan.FromSeconds(45))?.Text);

            // 2. SyncedLyricsService Presentation Privacy masking suppresses fallback/lyrics cleanly
            string tempCache = Path.Combine(Path.GetTempPath(), "qas_v511_lyrics_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempCache);
            try
            {
                var nowPlaying = new MockNowPlayingService();
                using var lyricsSvc = new SyncedLyricsService(nowPlaying, isEnabledProvider: () => false, cacheDirectory: tempCache);
                nowPlaying.Set(new NowPlayingInfo("Confidential Track", "Secret Artist", "Spotify", true, true, true));

                Assert.IsFalse(lyricsSvc.IsPrivacyMasked);
                Assert.IsTrue(lyricsSvc.CurrentDisplayFallback.Contains("Confidential Track", StringComparison.Ordinal));

                lyricsSvc.SetPresentationPrivacyActive(true);
                Assert.IsTrue(lyricsSvc.IsPrivacyMasked, "IsPrivacyMasked must be true when Presentation Privacy is active");
                Assert.AreEqual(string.Empty, lyricsSvc.CurrentLineText, "Synced lyric text must be cleared during Presentation Privacy");
                Assert.AreEqual(string.Empty, lyricsSvc.CurrentDisplayFallback, "Fallback title/artist must be cleared during Presentation Privacy");
                Assert.IsFalse(lyricsSvc.HasSyncedLyrics);

                lyricsSvc.SetPresentationPrivacyActive(false);
                Assert.IsFalse(lyricsSvc.IsPrivacyMasked);
            }
            finally
            {
                try { Directory.Delete(tempCache, true); } catch { }
            }

            // 3. AlbumArtColorExtractor fallback on empty/grey pixels & vibrant color extraction + Dark/Light contrast
            Assert.AreEqual(AlbumArtColorExtractor.DefaultDarkAccent, AlbumArtColorExtractor.ExtractDominantColor(ReadOnlySpan<byte>.Empty, 0, isDarkTheme: true));
            Assert.AreEqual(AlbumArtColorExtractor.DefaultLightAccent, AlbumArtColorExtractor.ExtractDominantColor(ReadOnlySpan<byte>.Empty, 0, isDarkTheme: false));

            // All-black BGRA buffer -> must fall back to theme accent
            byte[] blackPixels = new byte[16 * 4];
            for (int i = 0; i < 16; i++) blackPixels[i * 4 + 3] = 255;
            Assert.AreEqual(AlbumArtColorExtractor.DefaultDarkAccent, AlbumArtColorExtractor.ExtractDominantColor(blackPixels, 16, isDarkTheme: true));

            // Vibrant orange-red BGRA buffer (B=20, G=90, R=240, A=255)
            byte[] warmPixels = new byte[16 * 4];
            for (int i = 0; i < 16; i++)
            {
                warmPixels[i * 4 + 0] = 20;
                warmPixels[i * 4 + 1] = 90;
                warmPixels[i * 4 + 2] = 240;
                warmPixels[i * 4 + 3] = 255;
            }
            Color darkAccent = AlbumArtColorExtractor.ExtractDominantColor(warmPixels, 16, isDarkTheme: true);
            Color lightAccent = AlbumArtColorExtractor.ExtractDominantColor(warmPixels, 16, isDarkTheme: false);
            Assert.IsTrue(darkAccent.R > darkAccent.B, "Extracted warm accent must preserve dominant red channel in Dark theme");
            Assert.IsTrue(lightAccent.R > lightAccent.B, "Extracted warm accent must preserve dominant red channel in Light theme");
            Assert.AreNotEqual(AlbumArtColorExtractor.DefaultDarkAccent, darkAccent, "Vibrant artwork must override default blue fallback");
        }

        private void Test_V511_FloatingLyricsPill_AutoSuspendsInFullscreenGameMode_STA()
        {
            if (!string.Equals(Environment.GetEnvironmentVariable("QAS_V511_LYRICS_STA_CHILD"), "1", StringComparison.Ordinal))
            {
                string exePath = Environment.ProcessPath
                    ?? throw new InvalidOperationException("Unable to resolve test runner executable path.");

                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--filter Test_V511_FloatingLyricsPill_AutoSuspendsInFullscreenGameMode_STA",
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.Environment["QAS_V511_LYRICS_STA_CHILD"] = "1";

                using var proc = System.Diagnostics.Process.Start(psi)
                    ?? throw new InvalidOperationException("Failed to start isolated FloatingLyricsPill STA child test process.");
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(30000))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    throw new TimeoutException("Isolated FloatingLyricsPill v5.1.1 STA child process timed out.");
                }

                Assert.AreEqual(0, proc.ExitCode, $"Isolated FloatingLyricsPill STA child test failed (exit {proc.ExitCode}):\n{stdout}\n{stderr}");
                Assert.IsTrue(stdout.Contains("[PASS] Test_V511_FloatingLyricsPill_AutoSuspendsInFullscreenGameMode_STA", StringComparison.Ordinal),
                    $"Child process did not report test pass:\n{stdout}\n{stderr}");
                return;
            }

            Exception? staError = null;
            var t = new Thread(() =>
            {
                try
                {
                    static void PumpDispatcher()
                    {
                        var frame = new System.Windows.Threading.DispatcherFrame();
                        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                            System.Windows.Threading.DispatcherPriority.Background,
                            new Action(() => frame.Continue = false));
                        System.Windows.Threading.Dispatcher.PushFrame(frame);
                    }

                    void RunPillChecks()
                    {
                        var settings = new AppSettings();
                        var nowPlaying = new MockNowPlayingService();
                        nowPlaying.Set(new NowPlayingInfo("Midnight City", "M83", "Spotify", true, true, true));

                        using var pill = new FloatingLyricsPillWindow(settings, nowPlaying, lyricsService: null, peakValueProvider: () => 0.45f)
                        {
                            Left = -32000,
                            Top = -32000
                        };

                        // Starts disabled -> timer must be stopped
                        Assert.IsFalse(pill.IsPillEnabled);
                        Assert.IsFalse(pill.IsVisualizerTimerRunning, "Visualizer timer must be stopped while pill is disabled");

                        // Enable while playing -> visible & timer running
                        pill.SetEnabled(true);
                        PumpDispatcher();
                        Assert.IsTrue(pill.IsPillEnabled);
                        Assert.AreEqual(Visibility.Visible, pill.Visibility, "Enabled pill with playing media must be visible");
                        Assert.IsTrue(pill.IsVisualizerTimerRunning, "Visualizer timer must run while pill is visible and playing");

                        // Fullscreen Game Mode -> auto-suspends timer immediately and fades out pill to hidden (0% FPS impact)
                        pill.SetGameModeSuspended(true);
                        PumpDispatcher();
                        Assert.IsTrue(pill.IsGameModeSuspended, "IsGameModeSuspended must be true");
                        Assert.IsFalse(pill.IsVisualizerTimerRunning, "Visualizer timer MUST stop (0% CPU) in Fullscreen Game Mode");
                        var hideDeadline = DateTime.UtcNow.AddMilliseconds(450);
                        while (pill.Visibility == Visibility.Visible && DateTime.UtcNow < hideDeadline)
                        {
                            Thread.Sleep(20);
                            PumpDispatcher();
                        }
                        Assert.AreNotEqual(Visibility.Visible, pill.Visibility, "FloatingLyricsPillWindow must hide in Fullscreen Game Mode");

                        // Exit Fullscreen Game Mode -> resumes visibility & timer
                        pill.SetGameModeSuspended(false);
                        PumpDispatcher();
                        Assert.IsFalse(pill.IsGameModeSuspended);
                        Assert.AreEqual(Visibility.Visible, pill.Visibility, "Pill must reappear when leaving Fullscreen Game Mode");
                        Assert.IsTrue(pill.IsVisualizerTimerRunning, "Visualizer timer must resume when leaving Fullscreen Game Mode");

                        // Pause media -> timer stops immediately
                        nowPlaying.Set(new NowPlayingInfo("Midnight City", "M83", "Spotify", false, true, true));
                        PumpDispatcher();
                        Assert.IsFalse(pill.IsVisualizerTimerRunning, "Visualizer timer must stop when media is paused");

                        pill.Close();
                        PumpDispatcher();
                        Assert.IsFalse(pill.IsVisualizerTimerRunning, "Visualizer timer must be stopped after Close()");
                    }

                    if (Application.Current == null)
                    {
                        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary
                        {
                            Source = new Uri("pack://application:,,,/QuickAudioSwitcher;component/Themes/AppResources.xaml", UriKind.Absolute)
                        });
                        app.Startup += (_, _) =>
                        {
                            try
                            {
                                RunPillChecks();
                            }
                            catch (Exception ex)
                            {
                                staError = ex;
                            }
                            finally
                            {
                                app.Shutdown();
                            }
                        };
                        app.Run();
                    }
                    else
                    {
                        RunPillChecks();
                    }
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
                finally
                {
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();

            if (staError != null) throw new Exception("FloatingLyricsPill v5.1.1 STA test failed: " + staError.ToString(), staError);
        }

        private void Test_V512_MicSidetone_ResampleLinear_Handles44100To48000AndBack()
        {
            // 1. Upsample 44.1kHz -> 48kHz (441 frames -> 480 frames)
            float[] input441 = new float[441];
            float minIn = float.MaxValue;
            float maxIn = float.MinValue;
            for (int i = 0; i < input441.Length; i++)
            {
                float sample = 0.65f * MathF.Sin(2f * MathF.PI * 440f * i / 44100f);
                input441[i] = sample;
                if (sample < minIn) minIn = sample;
                if (sample > maxIn) maxIn = sample;
            }

            float[] upOutput = new float[512];
            int upFrames = MicSidetoneService.ResampleLinear(input441, 44100, upOutput, 48000);
            Assert.AreEqual(480, upFrames, "441 frames at 44.1kHz must resample to 480 frames at 48kHz");
            Assert.AreApproximatelyEqual(input441[0], upOutput[0], 1e-6f, "First sample must match input start exactly");
            Assert.AreApproximatelyEqual(input441[^1], upOutput[upFrames - 1], 1e-6f, "Last sample must match input end exactly");
            for (int i = 0; i < upFrames; i++)
            {
                Assert.IsFalse(float.IsNaN(upOutput[i]) || float.IsInfinity(upOutput[i]), $"Upsampled sample [{i}] must be finite");
                Assert.IsTrue(upOutput[i] >= minIn - 1e-5f && upOutput[i] <= maxIn + 1e-5f,
                    $"Upsampled sample [{i}]={upOutput[i]:F5} must remain bounded by input range [{minIn:F5}, {maxIn:F5}]");
            }

            // 2. Downsample 48kHz -> 44.1kHz (480 frames -> 441 frames)
            float[] downOutput = new float[512];
            int downFrames = MicSidetoneService.ResampleLinear(upOutput.AsSpan(0, upFrames), 48000, downOutput, 44100);
            Assert.AreEqual(441, downFrames, "480 frames at 48kHz must resample back to 441 frames at 44.1kHz");
            Assert.AreApproximatelyEqual(upOutput[0], downOutput[0], 1e-6f, "Downsampled first sample must preserve endpoint continuity");
            Assert.AreApproximatelyEqual(upOutput[upFrames - 1], downOutput[downFrames - 1], 1e-6f, "Downsampled last sample must preserve endpoint continuity");
            for (int i = 0; i < downFrames; i++)
            {
                Assert.IsFalse(float.IsNaN(downOutput[i]) || float.IsInfinity(downOutput[i]), $"Downsampled sample [{i}] must be finite");
                Assert.IsTrue(downOutput[i] >= minIn - 1e-5f && downOutput[i] <= maxIn + 1e-5f,
                    $"Downsampled sample [{i}]={downOutput[i]:F5} must remain bounded by input range");
            }

            // 3. Same-rate passthrough and invalid/empty edge cases
            float[] sameOutput = new float[441];
            int sameFrames = MicSidetoneService.ResampleLinear(input441, 48000, sameOutput, 48000);
            Assert.AreEqual(441, sameFrames, "Same sample rate must copy exact frame count");
            Assert.AreEqual(0, MicSidetoneService.ResampleLinear(ReadOnlySpan<float>.Empty, 44100, upOutput, 48000), "Empty input must return 0");
            Assert.AreEqual(0, MicSidetoneService.ResampleLinear(input441, 0, upOutput, 48000), "Non-positive input rate must return 0");
            Assert.AreEqual(0, MicSidetoneService.ResampleLinear(input441, 44100, Span<float>.Empty, 48000), "Empty output must return 0");
        }

        private void Test_V512_SoundEnhancer_NightMode_NonReentrantAndThreadSafe()
        {
            var sessions = new MockAudioSessionService();
            sessions.AddSession("vlc", 7001, "vlc.exe", volume: 0.90f);
            sessions.AddSession("spotify", 7002, "spotify.exe", volume: 0.80f);
            sessions.SetSessionPeakValue("vlc", 0.95f);
            sessions.SetSessionPeakValue("spotify", 0.85f);

            using var enhancer = new SoundEnhancerService(sessions)
            {
                NightModeCeilingPercent = 50
            };
            enhancer.SetMode(SoundPresetMode.NightMode);

            // Hammer ProcessNightModeTick() concurrently from multiple threads while varying peaks
            using var startGate = new ManualResetEventSlim(false);
            var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
            var workers = new System.Threading.Tasks.Task[8];
            for (int w = 0; w < workers.Length; w++)
            {
                int workerId = w;
                workers[w] = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        startGate.Wait();
                        for (int i = 0; i < 60; i++)
                        {
                            sessions.SetSessionPeakValue("vlc", (i + workerId) % 2 == 0 ? 0.95f : 0.20f);
                            enhancer.ProcessNightModeTick();
                        }
                    }
                    catch (Exception ex)
                    {
                        errors.Enqueue(ex);
                    }
                });
            }

            startGate.Set();
            System.Threading.Tasks.Task.WaitAll(workers);

            Assert.AreEqual(0, errors.Count, $"Concurrent ProcessNightModeTick() must never throw (got {errors.Count} errors)");
            Assert.AreEqual(SoundPresetMode.NightMode, enhancer.ActiveMode, "ActiveMode must remain NightMode");

            foreach (var session in sessions.GetActiveSessions())
            {
                Assert.IsFalse(float.IsNaN(session.Volume) || float.IsInfinity(session.Volume), $"Session {session.GroupKey} volume must be finite");
                Assert.IsTrue(session.Volume >= 0.05f && session.Volume <= 1.0f, $"Session {session.GroupKey} volume {session.Volume:F3} must remain within [0.05, 1.0]");
            }

            // Switching to Off must cleanly restore original baseline volumes without corruption
            enhancer.SetMode(SoundPresetMode.Off);
            Assert.AreEqual(SoundPresetMode.Off, enhancer.ActiveMode);
            Assert.AreApproximatelyEqual(0.90f, sessions.GetActiveSessions().Single(s => s.GroupKey == "vlc").Volume, 1e-3f, "VLC baseline volume must restore cleanly");
            Assert.AreApproximatelyEqual(0.80f, sessions.GetActiveSessions().Single(s => s.GroupKey == "spotify").Volume, 1e-3f, "Spotify baseline volume must restore cleanly");
        }

        private void Test_V520_LiquidGlass_ClearAndTinted_DarkLightAndReduceTransparency_Tokens()
        {
            foreach (bool isDark in new[] { true, false })
            {
                string modeLabel = isDark ? "Dark" : "Light";

                var clearRes = new ResourceDictionary();
                var tintedRes = new ResourceDictionary();
                var opaqueRes = new ResourceDictionary();

                ThemeManager.ApplyBrushes(clearRes, isDark, reduceTransparency: false, isTinted: false);
                ThemeManager.ApplyBrushes(tintedRes, isDark, reduceTransparency: false, isTinted: true);
                ThemeManager.ApplyBrushes(opaqueRes, isDark, reduceTransparency: true, isTinted: false);

                // SolidColorBrush tokens across Clear, Tinted, and ReduceTransparency
                string[] solidKeys =
                [
                    "LiquidShellBrush",
                    "LiquidFloatingSidebarBrush",
                    "LiquidCardBrush",
                    "LiquidCardHoverBrush",
                    "LiquidPillBrush",
                    "LiquidPillActiveBrush"
                ];

                foreach (string key in solidKeys)
                {
                    var clearBrush = clearRes[key] as SolidColorBrush;
                    var tintedBrush = tintedRes[key] as SolidColorBrush;
                    var opaqueBrush = opaqueRes[key] as SolidColorBrush;

                    Assert.NotNull(clearBrush, $"{key} must be a SolidColorBrush in {modeLabel} Clear");
                    Assert.NotNull(tintedBrush, $"{key} must be a SolidColorBrush in {modeLabel} Tinted");
                    Assert.NotNull(opaqueBrush, $"{key} must be a SolidColorBrush in {modeLabel} ReduceTransparency");

                    Assert.IsTrue(clearBrush!.IsFrozen, $"{key} must be frozen in {modeLabel} Clear");
                    Assert.IsTrue(tintedBrush!.IsFrozen, $"{key} must be frozen in {modeLabel} Tinted");
                    Assert.IsTrue(opaqueBrush!.IsFrozen, $"{key} must be frozen in {modeLabel} ReduceTransparency");

                    Assert.IsTrue(clearBrush.Color.A < 0xFF, $"{key} must be translucent in {modeLabel} Clear");
                    Assert.IsTrue(tintedBrush.Color.A < 0xFF, $"{key} must be translucent in {modeLabel} Tinted");
                    Assert.AreEqual(0xFF, opaqueBrush.Color.A, $"{key} must be opaque (A=255) when reduceTransparency is true in {modeLabel}");
                }

                // Clear must have lower alpha than Tinted for shell, card, and DWM Acrylic tint
                var clearShell = (SolidColorBrush)clearRes["LiquidShellBrush"];
                var tintedShell = (SolidColorBrush)tintedRes["LiquidShellBrush"];
                Assert.IsTrue(clearShell.Color.A < tintedShell.Color.A,
                    $"LiquidShellBrush alpha must be lower in Clear (0x{clearShell.Color.A:X2}) than Tinted (0x{tintedShell.Color.A:X2}) for {modeLabel}");

                var clearCard = (SolidColorBrush)clearRes["LiquidCardBrush"];
                var tintedCard = (SolidColorBrush)tintedRes["LiquidCardBrush"];
                Assert.IsTrue(clearCard.Color.A < tintedCard.Color.A,
                    $"LiquidCardBrush alpha must be lower in Clear (0x{clearCard.Color.A:X2}) than Tinted (0x{tintedCard.Color.A:X2}) for {modeLabel}");

                uint clearTint = WindowBackdropHelper.GetLiquidGlassAcrylicTint(isDark, isTinted: false);
                uint tintedTint = WindowBackdropHelper.GetLiquidGlassAcrylicTint(isDark, isTinted: true);
                byte clearTintAlpha = (byte)(clearTint >> 24);
                byte tintedTintAlpha = (byte)(tintedTint >> 24);
                Assert.IsTrue(clearTintAlpha < tintedTintAlpha,
                    $"DWM Acrylic tint alpha must be lower in Clear (0x{clearTintAlpha:X2}) than Tinted (0x{tintedTintAlpha:X2}) for {modeLabel}");

                // LinearGradientBrush tokens across Clear, Tinted, and ReduceTransparency
                string[] gradientKeys =
                [
                    "LiquidRimBrush",
                    "LiquidCardRimBrush",
                    "LiquidSheenBrush",
                    "LiquidAccentGradientBrush"
                ];

                foreach (var (dictName, dict) in new[] { ("Clear", clearRes), ("Tinted", tintedRes), ("ReduceTransparency", opaqueRes) })
                {
                    foreach (string key in gradientKeys)
                    {
                        var grad = dict[key] as LinearGradientBrush;
                        Assert.NotNull(grad, $"{key} must be a LinearGradientBrush in {modeLabel} {dictName}");
                        Assert.IsTrue(grad!.IsFrozen, $"{key} must be frozen in {modeLabel} {dictName}");
                        Assert.IsTrue(grad.GradientStops.Count >= 2, $"{key} must define at least 2 gradient stops in {modeLabel} {dictName}");
                    }
                }
            }

            // Backwards compatibility: GeneralSettings.LiquidGlassStyle defaults to "Clear" on fresh & legacy JSON
            Assert.AreEqual("Clear", new GeneralSettings().LiquidGlassStyle, "Fresh GeneralSettings.LiquidGlassStyle must default to Clear");

            string tempDir = Path.Combine(Path.GetTempPath(), "qas_v520_lg_json_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string legacyV51Json = """
                {
                  "SchemaVersion": 5,
                  "General": {
                    "Theme": "Dark",
                    "Language": "en-US"
                  }
                }
                """;
                File.WriteAllText(Path.Combine(tempDir, "settings.json"), legacyV51Json);
                var mgr = new SettingsManager(tempDir);
                Assert.AreEqual("Clear", mgr.CurrentSettings.General.LiquidGlassStyle,
                    "Legacy settings.json without LiquidGlassStyle must default to Clear");
                Assert.AreEqual(0, Directory.GetFiles(tempDir, "settings.corrupt-*.json").Length,
                    "Legacy settings.json must load cleanly without quarantine");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_V520_LiquidGlass_SettingsAndSurfaces_STA()
        {
            if (!string.Equals(Environment.GetEnvironmentVariable("QAS_V520_LIQUIDGLASS_STA_CHILD"), "1", StringComparison.Ordinal))
            {
                string exePath = Environment.ProcessPath
                    ?? throw new InvalidOperationException("Unable to resolve test runner executable path.");

                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--filter Test_V520_LiquidGlass_SettingsAndSurfaces_STA",
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.Environment["QAS_V520_LIQUIDGLASS_STA_CHILD"] = "1";

                using var proc = System.Diagnostics.Process.Start(psi)
                    ?? throw new InvalidOperationException("Failed to start isolated Liquid Glass v5.2.0 STA child test process.");
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(45000))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    throw new TimeoutException("Isolated Liquid Glass v5.2.0 STA child process timed out.");
                }

                Assert.AreEqual(0, proc.ExitCode, $"Isolated Liquid Glass v5.2.0 STA child test failed (exit {proc.ExitCode}):\n{stdout}\n{stderr}");
                Assert.IsTrue(stdout.Contains("[PASS] Test_V520_LiquidGlass_SettingsAndSurfaces_STA", StringComparison.Ordinal),
                    $"Child process did not report test pass:\n{stdout}\n{stderr}");
                return;
            }

            Exception? staError = null;
            string originalLang = Loc.Instance.Culture.Name;
            string originalTheme = ThemeManager.CurrentTheme;
            string originalStyle = ThemeManager.CurrentLiquidGlassStyle;

            var t = new Thread(() =>
            {
                string tempDir = Path.Combine(Path.GetTempPath(), "qas_v520_sta_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                try
                {
                    static void PumpDispatcher()
                    {
                        var frame = new System.Windows.Threading.DispatcherFrame();
                        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                            System.Windows.Threading.DispatcherPriority.Background,
                            new Action(() => frame.Continue = false));
                        System.Windows.Threading.Dispatcher.PushFrame(frame);
                    }

                    void RunLiquidGlassChecks()
                    {
                        Loc.Instance.SetLanguage(Loc.English);

                        foreach (string themeName in new[] { "Dark", "Light" })
                        {
                            foreach (string glassStyle in new[] { "Clear", "Tinted" })
                            {
                                ThemeManager.ApplyTheme(themeName);
                                ThemeManager.ApplyLiquidGlassStyle(glassStyle);

                                Assert.AreEqual(glassStyle, ThemeManager.CurrentLiquidGlassStyle,
                                    $"CurrentLiquidGlassStyle must equal {glassStyle}");
                                Assert.AreEqual(string.Equals(glassStyle, "Tinted", StringComparison.Ordinal),
                                    ThemeManager.IsTintedLiquidGlass,
                                    $"IsTintedLiquidGlass mismatch for {glassStyle}");

                                var settingsMgr = new SettingsManager(tempDir);
                                settingsMgr.CurrentSettings.General.Theme = themeName;
                                settingsMgr.CurrentSettings.General.LiquidGlassStyle = glassStyle;
                                settingsMgr.CurrentSettings.Osd.Enabled = true;

                                var devSvc = new MockAudioDeviceService();
                                devSvc.AddDevice(new AudioDeviceInfo("{spk}", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active, true, true, 0.70f, false, false, null, "Speaker"));
                                var sessions = new MockAudioSessionService();
                                sessions.AddSession("spotify", 9001, "spotify.exe", volume: 0.75f);
                                var routing = new MockAudioRoutingService();
                                var license = new MockLicenseService(LicenseStatus.Free);
                                var profMgr = new ProfileManager(settingsMgr, devSvc);
                                using var ruleEng = new AutoSwitchRuleEngine(profMgr, settingsMgr);
                                var vm = new SettingsViewModel(settingsMgr, devSvc, profMgr, ruleEng, new StubStartupService(), license);

                                // 1. SettingsWindow (CmbLiquidGlassStyle, BtnTrafficClose, FloatingSidebar)
                                SettingsWindow? settingsWin = null;
                                try
                                {
                                    settingsWin = new SettingsWindow(vm, license)
                                    {
                                        ShowInTaskbar = false,
                                        ShowActivated = false,
                                        Left = -32000,
                                        Top = -32000
                                    };

                                    var cmbGlass = settingsWin.FindName("CmbLiquidGlassStyle") as ComboBox;
                                    var btnClose = settingsWin.FindName("BtnTrafficClose") as Button;
                                    var floatingSidebar = settingsWin.FindName("FloatingSidebar") as Border;
                                    var sheenOverlay = settingsWin.FindName("LiquidSheenOverlay") as Border;

                                    Assert.NotNull(cmbGlass, $"CmbLiquidGlassStyle must exist in {themeName}/{glassStyle}");
                                    Assert.NotNull(btnClose, $"BtnTrafficClose must exist in {themeName}/{glassStyle}");
                                    Assert.NotNull(floatingSidebar, $"FloatingSidebar must exist in {themeName}/{glassStyle}");
                                    Assert.NotNull(sheenOverlay, $"LiquidSheenOverlay must exist in {themeName}/{glassStyle}");
                                    Assert.IsFalse(sheenOverlay!.IsHitTestVisible, "LiquidSheenOverlay must be non-hit-testable");

                                    settingsWin.Show();
                                    PumpDispatcher();
                                    settingsWin.ForceClose();
                                    PumpDispatcher();
                                    settingsWin = null;
                                }
                                finally
                                {
                                    try { settingsWin?.ForceClose(); } catch { }
                                }

                                // 2. FlyoutWindow
                                FlyoutWindow? flyout = null;
                                try
                                {
                                    flyout = new FlyoutWindow(devSvc, sessions, routing, license, settingsMgr.CurrentSettings)
                                    {
                                        ShowInTaskbar = false,
                                        ShowActivated = false,
                                        Left = -32000,
                                        Top = -32000
                                    };
                                    flyout.Show();
                                    PumpDispatcher();
                                    flyout.Close();
                                    PumpDispatcher();
                                    flyout = null;
                                }
                                finally
                                {
                                    try { flyout?.Close(); } catch { }
                                }

                                // 3. OsdOverlayWindow
                                OsdOverlayWindow? osd = null;
                                try
                                {
                                    osd = new OsdOverlayWindow(settingsMgr.CurrentSettings);
                                    osd.ShowDeviceSwitch("Speakers", isPlayback: true);
                                    PumpDispatcher();
                                    osd.Close();
                                    PumpDispatcher();
                                    osd = null;
                                }
                                finally
                                {
                                    try { osd?.Close(); } catch { }
                                }

                                // 4. FloatingLyricsPillWindow
                                var nowPlaying = new MockNowPlayingService();
                                nowPlaying.Set(new NowPlayingInfo("Midnight City", "M83", "Spotify", true, true, true));
                                using var pill = new FloatingLyricsPillWindow(settingsMgr.CurrentSettings, nowPlaying, lyricsService: null, peakValueProvider: () => 0.35f)
                                {
                                    Left = -32000,
                                    Top = -32000
                                };
                                pill.SetEnabled(true);
                                PumpDispatcher();
                                pill.Close();
                                PumpDispatcher();
                            }
                        }
                    }

                    if (Application.Current == null)
                    {
                        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary
                        {
                            Source = new Uri("pack://application:,,,/QuickAudioSwitcher;component/Themes/AppResources.xaml", UriKind.Absolute)
                        });
                        app.Startup += (_, _) =>
                        {
                            try
                            {
                                RunLiquidGlassChecks();
                            }
                            catch (Exception ex)
                            {
                                staError = ex;
                            }
                            finally
                            {
                                ThemeManager.ApplyLiquidGlassStyle(originalStyle);
                                ThemeManager.ApplyTheme(originalTheme);
                                Loc.Instance.SetLanguage(originalLang);
                                app.Shutdown();
                            }
                        };
                        app.Run();
                    }
                    else
                    {
                        RunLiquidGlassChecks();
                    }
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
                finally
                {
                    ThemeManager.ApplyLiquidGlassStyle(originalStyle);
                    ThemeManager.ApplyTheme(originalTheme);
                    Loc.Instance.SetLanguage(originalLang);
                    try { Directory.Delete(tempDir, true); } catch { }
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();

            if (staError != null) throw new Exception("Liquid Glass v5.2.0 STA test failed: " + staError.ToString(), staError);
        }

        private void Test_V522_BluetoothCompanion_PerHeadphoneMicAndVolumeMemory_AndKindClassification()
        {
            // 1. ClassifyHeadphoneKind covers AirPods, Earbuds, OverEar, and null/empty defaults
            Assert.AreEqual(BluetoothHeadphoneKind.AirPods, BluetoothStereoGuardService.ClassifyHeadphoneKind("AirPods Pro (2nd Gen)"));
            Assert.AreEqual(BluetoothHeadphoneKind.AirPods, BluetoothStereoGuardService.ClassifyHeadphoneKind("User's AIRPODS Max"));
            Assert.AreEqual(BluetoothHeadphoneKind.Earbuds, BluetoothStereoGuardService.ClassifyHeadphoneKind("Samsung Galaxy Buds2 Pro"));
            Assert.AreEqual(BluetoothHeadphoneKind.Earbuds, BluetoothStereoGuardService.ClassifyHeadphoneKind("Sony WF-1000XM5"));
            Assert.AreEqual(BluetoothHeadphoneKind.Earbuds, BluetoothStereoGuardService.ClassifyHeadphoneKind("Jabra Elite 8 Active"));
            Assert.AreEqual(BluetoothHeadphoneKind.Earbuds, BluetoothStereoGuardService.ClassifyHeadphoneKind("HUAWEI FreeBuds Pro 3"));
            Assert.AreEqual(BluetoothHeadphoneKind.OverEar, BluetoothStereoGuardService.ClassifyHeadphoneKind("Sony WH-1000XM5"));
            Assert.AreEqual(BluetoothHeadphoneKind.OverEar, BluetoothStereoGuardService.ClassifyHeadphoneKind("Bose QuietComfort Ultra"));
            Assert.AreEqual(BluetoothHeadphoneKind.OverEar, BluetoothStereoGuardService.ClassifyHeadphoneKind(null));
            Assert.AreEqual(BluetoothHeadphoneKind.OverEar, BluetoothStereoGuardService.ClassifyHeadphoneKind("   "));

            string tempDir = Path.Combine(Path.GetTempPath(), "qas_v522_bt_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var mgr = new SettingsManager(tempDir);
                mgr.CurrentSettings.SoundLab.BluetoothStereoGuardEnabled = true;
                mgr.CurrentSettings.SoundLab.ShowBluetoothConnectPopup = true;
                // Pre-seed per-headphone memory: prefer laptop array mic (overriding USB external mic) & 42% connect volume
                mgr.CurrentSettings.SoundLab.PerHeadphoneFallbackMicMap["{bt-airpods}"] = "{mic-array}";
                mgr.CurrentSettings.SoundLab.PerHeadphoneConnectVolumeMap["{bt-airpods}"] = 42;

                var devices = new MockAudioDeviceService();
                devices.AddDevice(new AudioDeviceInfo("{spk}", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active, true, true, 0.70f, false, false, null, "Speaker"));
                devices.AddDevice(new AudioDeviceInfo("{mic-array}", "Laptop Array Mic", "Laptop Array Mic", EDataFlow.eCapture, DeviceState.Active, false, false, 0.80f, false, false, null, "Microphone"));
                devices.AddDevice(new AudioDeviceInfo("{mic-usb}", "Shure MV7 USB Mic", "Shure MV7 USB Mic", EDataFlow.eCapture, DeviceState.Active, false, false, 0.85f, false, false, null, "Microphone"));
                devices.AddDevice(new AudioDeviceInfo("{mic-bt-hfp}", "AirPods Pro Hands-Free AG Audio", "AirPods Pro Hands-Free AG Audio", EDataFlow.eCapture, DeviceState.Active, true, true, 0.80f, false, false, null, "Headset", IsBluetooth: true));

                var snapshots = new List<BluetoothConnectionSnapshot>();
                using var guard = new BluetoothStereoGuardService(devices, mgr, a => a());
                guard.BluetoothHeadphoneConnected += (_, snap) => snapshots.Add(snap);
                guard.Start();

                Assert.AreEqual(0, snapshots.Count, "No BluetoothHeadphoneConnected event should fire before a BT headphone connects");

                // 2. Connect newly paired AirPods Pro -> fires BluetoothHeadphoneConnected, restores 42% volume, routes capture to remembered {mic-array}
                devices.AddDevice(new AudioDeviceInfo(
                    "{bt-airpods}", "AirPods Pro", "AirPods Pro", EDataFlow.eRender, DeviceState.Active,
                    true, true, 0.85f, false, false, null, "Headphones", IsBluetooth: true, BatteryLevelPercent: 84));

                Assert.AreEqual(1, snapshots.Count, "Connecting a new BT headphone must fire BluetoothHeadphoneConnected");
                var snap1 = snapshots[0];
                Assert.AreEqual("{bt-airpods}", snap1.DeviceId);
                Assert.AreEqual("AirPods Pro", snap1.DeviceName);
                Assert.AreEqual(BluetoothHeadphoneKind.AirPods, snap1.Kind);
                Assert.AreEqual(84, snap1.BatteryPercent);
                Assert.IsTrue(snap1.IsStereoProtected, "Proactive non-BT mic routing must protect A2DP stereo");
                Assert.AreEqual("{mic-array}", snap1.ActiveMicId, "PerHeadphoneFallbackMicMap must select remembered {mic-array}");
                Assert.AreEqual("{mic-array}", devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)?.Id,
                    "Default capture must be switched to remembered per-headphone mic");

                float restoredVol = devices.GetActiveDevices(EDataFlow.eRender).Single(d => d.Id == "{bt-airpods}").MasterVolume;
                Assert.AreApproximatelyEqual(0.42f, restoredVol, 1e-3f,
                    "PerHeadphoneConnectVolumeMap must restore remembered 42% volume on connect");

                // 3. Volume change while connected updates PerHeadphoneConnectVolumeMap & restores on reconnect
                devices.SetMasterVolume("{bt-airpods}", 0.68f);
                Assert.AreEqual(68, mgr.CurrentSettings.SoundLab.PerHeadphoneConnectVolumeMap["{bt-airpods}"],
                    "Adjusting BT headphone volume must update PerHeadphoneConnectVolumeMap");

                devices.RemoveDevice("{bt-airpods}");
                devices.AddDevice(new AudioDeviceInfo(
                    "{bt-airpods}", "AirPods Pro", "AirPods Pro", EDataFlow.eRender, DeviceState.Active,
                    true, true, 0.92f, false, false, null, "Headphones", IsBluetooth: true, BatteryLevelPercent: 80));

                Assert.AreEqual(2, snapshots.Count, "Reconnecting BT headphone after disconnect must fire BluetoothHeadphoneConnected again");
                float reconnectedVol = devices.GetActiveDevices(EDataFlow.eRender).Single(d => d.Id == "{bt-airpods}").MasterVolume;
                Assert.AreApproximatelyEqual(0.68f, reconnectedVol, 1e-3f,
                    "Reconnecting BT headphone must restore newly remembered 68% volume");

                // 4. CycleFallbackMicForHeadphone cycles non-BT mics first, then explicit BT override, then wraps
                var mic1 = guard.CycleFallbackMicForHeadphone("{bt-airpods}");
                Assert.NotNull(mic1);
                Assert.AreEqual("{mic-usb}", mic1!.Id, "First cycle from {mic-array} must advance to next non-BT mic {mic-usb}");
                Assert.AreEqual("{mic-usb}", mgr.CurrentSettings.SoundLab.PerHeadphoneFallbackMicMap["{bt-airpods}"]);
                Assert.IsTrue(guard.IsStereoProtectedActive, "Selecting non-BT mic must keep Stereo Protected active");

                var mic2 = guard.CycleFallbackMicForHeadphone("{bt-airpods}");
                Assert.NotNull(mic2);
                Assert.AreEqual("{mic-bt-hfp}", mic2!.Id, "Second cycle must allow explicit BT Hands-Free mic override");
                Assert.AreEqual("{mic-bt-hfp}", mgr.CurrentSettings.SoundLab.PerHeadphoneFallbackMicMap["{bt-airpods}"]);
                Assert.IsFalse(guard.IsStereoProtectedActive, "Explicit BT mic override must report Stereo Protected = false");

                // Evaluate() must respect explicit BT mic override instead of force-switching back
                guard.Evaluate();
                Assert.AreEqual("{mic-bt-hfp}", devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)?.Id,
                    "Evaluate() must respect explicit user BT mic override stored in PerHeadphoneFallbackMicMap");

                var mic3 = guard.CycleFallbackMicForHeadphone("{bt-airpods}");
                Assert.NotNull(mic3);
                Assert.AreEqual("{mic-array}", mic3!.Id, "Third cycle must wrap back to first non-BT mic {mic-array}");
                Assert.AreEqual("{mic-array}", mgr.CurrentSettings.SoundLab.PerHeadphoneFallbackMicMap["{bt-airpods}"]);
                Assert.IsTrue(guard.IsStereoProtectedActive, "Wrapping back to non-BT mic must restore Stereo Protected = true");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_V522_BluetoothConnectPopupWindow_LiquidGlass_PreviewAndGameModeSuspend_STA()
        {
            if (!string.Equals(Environment.GetEnvironmentVariable("QAS_V522_BTPOPUP_STA_CHILD"), "1", StringComparison.Ordinal))
            {
                string exePath = Environment.ProcessPath
                    ?? throw new InvalidOperationException("Unable to resolve test runner executable path.");

                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--filter Test_V522_BluetoothConnectPopupWindow_LiquidGlass_PreviewAndGameModeSuspend_STA",
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.Environment["QAS_V522_BTPOPUP_STA_CHILD"] = "1";

                using var proc = System.Diagnostics.Process.Start(psi)
                    ?? throw new InvalidOperationException("Failed to start isolated BluetoothConnectPopupWindow STA child test process.");
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(30000))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    throw new TimeoutException("Isolated BluetoothConnectPopupWindow v5.2.2 STA child process timed out.");
                }

                Assert.AreEqual(0, proc.ExitCode, $"Isolated BluetoothConnectPopupWindow STA child test failed (exit {proc.ExitCode}):\n{stdout}\n{stderr}");
                Assert.IsTrue(stdout.Contains("[PASS] Test_V522_BluetoothConnectPopupWindow_LiquidGlass_PreviewAndGameModeSuspend_STA", StringComparison.Ordinal),
                    $"Child process did not report test pass:\n{stdout}\n{stderr}");
                return;
            }

            Exception? staError = null;
            string originalLang = Loc.Instance.Culture.Name;
            var t = new Thread(() =>
            {
                try
                {
                    static void PumpDispatcher()
                    {
                        var frame = new System.Windows.Threading.DispatcherFrame();
                        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                            System.Windows.Threading.DispatcherPriority.Background,
                            new Action(() => frame.Continue = false));
                        System.Windows.Threading.Dispatcher.PushFrame(frame);
                    }

                    void RunPopupChecks()
                    {
                        Loc.Instance.SetLanguage(Loc.English);
                        var settings = new AppSettings();
                        settings.SoundLab.ShowBluetoothConnectPopup = true;

                        using var popup = new BluetoothConnectPopupWindow(settings);
                        Assert.IsFalse(popup.IsAutoHideRunning, "Auto-hide timer must not run before card is shown");
                        Assert.IsFalse(popup.IsGameModeSuspended, "Popup must not start in Game Mode suspended state");
                        Assert.IsNull(popup.CurrentSnapshot, "CurrentSnapshot must be null initially");

                        // 1. ShowPreview renders Liquid Glass AirPods card & starts auto-hide timer
                        popup.ShowPreview();
                        PumpDispatcher();

                        Assert.AreEqual(Visibility.Visible, popup.Visibility, "ShowPreview() must make BluetoothConnectPopupWindow visible");
                        Assert.NotNull(popup.CurrentSnapshot, "ShowPreview() must populate CurrentSnapshot");
                        Assert.AreEqual(BluetoothHeadphoneKind.AirPods, popup.CurrentSnapshot!.Kind);
                        Assert.IsTrue(popup.CurrentSnapshot.IsStereoProtected);
                        Assert.IsTrue(popup.IsAutoHideRunning, "ShowPreview() must start the 4.5s auto-hide timer");

                        var batteryPill = popup.FindName("BatteryPill") as UIElement;
                        var btnSwitchMic = popup.FindName("BtnSwitchMic") as Button;
                        Assert.NotNull(batteryPill, "BatteryPill must exist in BluetoothConnectPopupWindow");
                        Assert.NotNull(btnSwitchMic, "BtnSwitchMic must exist in BluetoothConnectPopupWindow");
                        Assert.AreEqual(Visibility.Visible, batteryPill!.Visibility, "Preview card with 86% battery must show BatteryPill");

                        // Clicking Switch Mic toggles preview Stereo HD / Hands-Free state cleanly
                        btnSwitchMic!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        PumpDispatcher();
                        Assert.IsFalse(popup.CurrentSnapshot!.IsStereoProtected, "Clicking Switch Mic in preview must toggle Stereo HD state");
                        Assert.IsTrue(popup.IsAutoHideRunning, "Auto-hide timer must restart after Switch Mic click");

                        // 2. SetGameModeSuspended(true) stops timer and hides immediately
                        popup.SetGameModeSuspended(true);
                        PumpDispatcher();
                        Assert.IsTrue(popup.IsGameModeSuspended, "IsGameModeSuspended must be true");
                        Assert.IsFalse(popup.IsAutoHideRunning, "Auto-hide timer MUST stop on SetGameModeSuspended(true)");
                        Assert.AreNotEqual(Visibility.Visible, popup.Visibility, "Popup must hide immediately in Fullscreen Game Mode");

                        // While suspended, ShowPreview() is ignored
                        popup.ShowPreview();
                        PumpDispatcher();
                        Assert.IsFalse(popup.IsAutoHideRunning, "ShowPreview() must be ignored while suspended in Game Mode");
                        Assert.AreNotEqual(Visibility.Visible, popup.Visibility, "Popup must stay hidden while suspended in Game Mode");

                        // 3. Resume from Game Mode & show snapshot without battery -> BatteryPill collapses
                        popup.SetGameModeSuspended(false);
                        popup.ShowConnection(new BluetoothConnectionSnapshot(
                            DeviceId: "{bt-xm5}",
                            DeviceName: "Sony WH-1000XM5",
                            Kind: BluetoothHeadphoneKind.OverEar,
                            BatteryPercent: null,
                            IsStereoProtected: true,
                            ActiveMicId: "{mic-1}",
                            ActiveMicName: "Desk USB Mic"));
                        PumpDispatcher();
                        Assert.IsFalse(popup.IsGameModeSuspended);
                        Assert.AreEqual(Visibility.Visible, popup.Visibility);
                        Assert.IsTrue(popup.IsAutoHideRunning, "ShowConnection() after Game Mode exit must restart auto-hide timer");
                        Assert.AreEqual(Visibility.Collapsed, batteryPill.Visibility, "BatteryPill must collapse when BatteryPercent is null");

                        // 4. Close & Dispose cleanly with zero leaks
                        popup.Close();
                        popup.Dispose();
                        PumpDispatcher();
                        Assert.IsFalse(popup.IsAutoHideRunning, "Auto-hide timer must be stopped after Close()/Dispose()");
                    }

                    if (Application.Current == null)
                    {
                        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary
                        {
                            Source = new Uri("pack://application:,,,/QuickAudioSwitcher;component/Themes/AppResources.xaml", UriKind.Absolute)
                        });
                        app.Startup += (_, _) =>
                        {
                            try
                            {
                                RunPopupChecks();
                            }
                            catch (Exception ex)
                            {
                                staError = ex;
                            }
                            finally
                            {
                                Loc.Instance.SetLanguage(originalLang);
                                app.Shutdown();
                            }
                        };
                        app.Run();
                    }
                    else
                    {
                        RunPopupChecks();
                    }
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
                finally
                {
                    Loc.Instance.SetLanguage(originalLang);
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();

            if (staError != null) throw new Exception("BluetoothConnectPopupWindow v5.2.2 STA test failed: " + staError.ToString(), staError);
        }

        private void Test_V523_AppFocusMixerService_SoftFocusDucking_SelectiveRestore_SwitchTarget_AndResetAll()
        {
            var sessions = new MockAudioSessionService();
            sessions.AddSession("zoom", 2001, "Zoom.exe", volume: 0.90f, isMuted: false);
            sessions.AddSession("spotify", 2002, "Spotify.exe", volume: 0.80f, isMuted: false);
            sessions.AddSession("chrome", 2003, "chrome.exe", volume: 0.65f, isMuted: false);
            sessions.AddSession("discord", 2004, "Discord.exe", volume: 0.70f, isMuted: true);
            sessions.AddSession("quiet", 2005, "Quiet.exe", volume: 0.10f, isMuted: false);

            string tempDir = Path.Combine(Path.GetTempPath(), "qas_v523_focus_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var ledger = new SessionOwnershipLedger(Path.Combine(tempDir, "ledger.json"));
                string? activeForeground = "Zoom.exe";
                int stateChangedCount = 0;

                using var focus = new AppFocusMixerService(
                    sessions,
                    sessionLedger: ledger,
                    foregroundProcessProvider: () => activeForeground);
                focus.FocusStateChanged += (_, _) => stateChangedCount++;

                // 1. ToggleFocus on Zoom -> ducks Spotify & Chrome to 15%, keeps Zoom, muted Discord, and quiet app untouched
                Assert.IsTrue(focus.ToggleFocus("zoom.exe", "Zoom"), "ToggleFocus must activate Soft Focus");
                Assert.IsTrue(focus.IsFocusActive);
                Assert.AreEqual("Zoom", focus.FocusedDisplayName);
                Assert.IsTrue(stateChangedCount >= 1);

                var active = sessions.GetActiveSessions().ToDictionary(s => s.GroupKey);
                Assert.AreApproximatelyEqual(0.90f, active["zoom"].Volume, 1e-3f, "Focused app volume must stay unchanged");
                Assert.AreApproximatelyEqual(0.15f, active["spotify"].Volume, 1e-3f, "Other active app (Spotify) must be ducked to 15%");
                Assert.AreApproximatelyEqual(0.15f, active["chrome"].Volume, 1e-3f, "Other active app (Chrome) must be ducked to 15%");
                Assert.IsTrue(active["discord"].IsMuted, "User-muted app must stay muted");
                Assert.AreApproximatelyEqual(0.70f, active["discord"].Volume, 1e-3f, "User-muted app volume must not be ducked");
                Assert.AreApproximatelyEqual(0.10f, active["quiet"].Volume, 1e-3f, "App already below 15% must stay at 10%");

                // 2. Manual user volume edit while focused -> selective restore must respect manual edit & never unmute Discord
                sessions.SetSessionVolume("chrome", 0.50f);
                Assert.IsFalse(focus.ToggleFocus("zoom.exe", "Zoom"), "Toggling same app must exit focus");
                Assert.IsFalse(focus.IsFocusActive);

                active = sessions.GetActiveSessions().ToDictionary(s => s.GroupKey);
                Assert.AreApproximatelyEqual(0.80f, active["spotify"].Volume, 1e-3f, "Unmodified ducked app (Spotify) must restore to 80%");
                Assert.AreApproximatelyEqual(0.50f, active["chrome"].Volume, 1e-3f, "Manually edited app (Chrome) must keep user's 50% volume");
                Assert.IsTrue(active["discord"].IsMuted, "ExitFocus must never unmute user-muted app");
                Assert.AreApproximatelyEqual(0.10f, active["quiet"].Volume, 1e-3f, "Quiet app must stay at 10%");

                // 3. Switch focus target cleanly from Zoom -> Spotify
                Assert.IsTrue(focus.ToggleFocus("zoom.exe", "Zoom"));
                Assert.AreApproximatelyEqual(0.15f, sessions.GetActiveSessions().Single(s => s.GroupKey == "spotify").Volume, 1e-3f);

                Assert.IsTrue(focus.ToggleFocus("spotify.exe", "Spotify"), "Switching target must remain focused on new app");
                Assert.IsTrue(focus.IsFocusActive);
                Assert.AreEqual("Spotify", focus.FocusedDisplayName);
                active = sessions.GetActiveSessions().ToDictionary(s => s.GroupKey);
                Assert.AreApproximatelyEqual(0.80f, active["spotify"].Volume, 1e-3f, "New focus target (Spotify) must restore to its baseline 80%");
                Assert.AreApproximatelyEqual(0.15f, active["zoom"].Volume, 1e-3f, "Previous focus target (Zoom) must now be ducked to 15%");

                // 4. ResetAllToFullVolume exits focus and sets every active session to 100% without unmuting Discord
                focus.ResetAllToFullVolume();
                Assert.IsFalse(focus.IsFocusActive, "ResetAllToFullVolume must clear active focus");
                active = sessions.GetActiveSessions().ToDictionary(s => s.GroupKey);
                Assert.AreApproximatelyEqual(1.0f, active["zoom"].Volume, 1e-3f);
                Assert.AreApproximatelyEqual(1.0f, active["spotify"].Volume, 1e-3f);
                Assert.AreApproximatelyEqual(1.0f, active["chrome"].Volume, 1e-3f);
                Assert.AreApproximatelyEqual(1.0f, active["quiet"].Volume, 1e-3f);
                Assert.AreApproximatelyEqual(1.0f, active["discord"].Volume, 1e-3f);
                Assert.IsTrue(active["discord"].IsMuted, "ResetAllToFullVolume must preserve user mute state");

                // 5. Foreground app toggle helper
                activeForeground = "Spotify.exe";
                Assert.IsTrue(focus.ToggleFocusForForegroundApp(out string? appName, out bool isNowFocused));
                Assert.IsTrue(isNowFocused);
                Assert.IsFalse(string.IsNullOrWhiteSpace(appName));
                Assert.IsTrue(focus.IsFocusActive);

                Assert.IsTrue(focus.ToggleFocusForForegroundApp(out _, out isNowFocused));
                Assert.IsFalse(isNowFocused);
                Assert.IsFalse(focus.IsFocusActive);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_V523_FlyoutViewModel_PinToTop_QuickFilter_SoftFocus_AndLocalizationParity()
        {
            string originalLang = Loc.Instance.Culture.Name;
            try
            {
                // 1. FlyoutViewModel Pin-to-top sorting + Quick Filter (>= 5 apps) + Soft Focus + Reset All
                var devices = new MockAudioDeviceService();
                devices.AddDevice(new AudioDeviceInfo("{spk}", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active, true, true, 0.70f, false, false, null, "Speaker"));

                var sessions = new MockAudioSessionService();
                sessions.AddSession("chrome", 3001, "chrome.exe", volume: 0.75f);
                sessions.AddSession("discord", 3002, "Discord.exe", volume: 0.80f);
                sessions.AddSession("spotify", 3003, "Spotify.exe", volume: 0.65f);
                sessions.AddSession("vlc", 3004, "vlc.exe", volume: 0.55f);

                var settings = new AppSettings();
                using var focus = new AppFocusMixerService(sessions);
                int saveCount = 0;

                using var vm = new FlyoutViewModel(
                    devices,
                    sessions,
                    new MockAudioRoutingService(),
                    new MockLicenseService(LicenseStatus.ProLifetime),
                    null,
                    settings,
                    a => a(),
                    appFocusMixer: focus);
                vm.SaveSettingsCallback = () => saveCount++;
                vm.Refresh();

                // With 4 apps, search box is auto-hidden
                Assert.AreEqual(4, vm.TotalActiveAppsCount);
                Assert.IsFalse(vm.ShowAppSearchBox, "Quick Filter box must stay hidden when active apps < 5");

                // Add 5th app -> search box auto-appears
                sessions.AddSession("zoom", 3005, "Zoom.exe", volume: 0.85f);
                vm.RefreshSessions();
                Assert.AreEqual(5, vm.TotalActiveAppsCount);
                Assert.IsTrue(vm.ShowAppSearchBox, "Quick Filter box must auto-appear when active apps >= 5");

                // Pin Spotify -> persists normalized key, saves settings, sorts Spotify first
                var spotifyVm = vm.Sessions.Single(s => s.GroupKey == "spotify");
                vm.TogglePinMixerApp(spotifyVm.ProcessName);
                Assert.IsTrue(saveCount >= 1, "Pinning an app must trigger SaveSettingsCallback");
                Assert.IsTrue(settings.General.PinnedMixerApps.Any(p => string.Equals(p, "spotify", StringComparison.OrdinalIgnoreCase)), "PinnedMixerApps must persist normalized process key");
                Assert.AreEqual("spotify", vm.Sessions[0].GroupKey, "Pinned app must sort to top of Sessions list");
                Assert.IsTrue(vm.Sessions[0].IsPinned);

                // Quick Filter filters case-insensitively by process/display name
                vm.AppSearchQuery = "DIS";
                Assert.AreEqual(1, vm.Sessions.Count, "Quick Filter 'DIS' should match only Discord");
                Assert.AreEqual("discord", vm.Sessions[0].GroupKey);

                vm.ClearAppSearchCommand.Execute(null);
                Assert.AreEqual(string.Empty, vm.AppSearchQuery);
                Assert.AreEqual(5, vm.Sessions.Count);
                Assert.AreEqual("spotify", vm.Sessions[0].GroupKey, "Pinned ordering must be preserved after clearing filter");

                // Soft Focus via FlyoutViewModel
                Loc.Instance.SetLanguage(Loc.English);
                vm.ToggleFocusSession(vm.Sessions.Single(s => s.GroupKey == "zoom"));
                Assert.IsTrue(vm.IsAppFocusActive);
                Assert.IsTrue(vm.FocusBannerText.Contains("15%", StringComparison.Ordinal), "FocusBannerText must display 15% soft focus info");
                Assert.IsTrue(vm.Sessions.Single(s => s.GroupKey == "zoom").IsFocused);

                // Reset All 100% via FlyoutViewModel clears Focus and sets all volumes to 100%
                vm.ResetAllSessionVolumes();
                Assert.IsFalse(vm.IsAppFocusActive);
                Assert.IsTrue(vm.Sessions.All(s => s.VolumePercent == 100), "ResetAllSessionVolumes must reset all session sliders to 100%");

                // 2. EN/VI localization parity for all 13 new v5.2.3.0 keys
                string[] v523Keys =
                [
                    "Flyout_Apps_FocusApp",
                    "Flyout_Apps_FocusAppTooltip",
                    "Flyout_Apps_FocusingBanner",
                    "Flyout_Apps_ExitFocus",
                    "Flyout_Apps_PinTooltip",
                    "Flyout_Apps_UnpinTooltip",
                    "Flyout_Apps_ResetAll",
                    "Flyout_Apps_ResetAllTooltip",
                    "Flyout_Apps_SearchPlaceholder",
                    "Settings_Hotkey_FocusActiveApp",
                    "Settings_Hotkey_FocusActiveAppDesc",
                    "Osd_FocusAppOn",
                    "Osd_FocusAppOff"
                ];

                Loc.Instance.SetLanguage(Loc.English);
                var enValues = new Dictionary<string, string>();
                foreach (string key in v523Keys)
                {
                    string val = Loc.Get(key);
                    Assert.IsFalse(string.IsNullOrWhiteSpace(val), $"EN key '{key}' must be non-empty");
                    Assert.AreNotEqual(key, val, $"EN key '{key}' must resolve from Strings.resx");
                    enValues[key] = val;
                }

                Loc.Instance.SetLanguage(Loc.Vietnamese);
                foreach (string key in v523Keys)
                {
                    string val = Loc.Get(key);
                    Assert.IsFalse(string.IsNullOrWhiteSpace(val), $"VI key '{key}' must be non-empty");
                    Assert.AreNotEqual(key, val, $"VI key '{key}' must resolve from Strings.vi.resx");
                    Assert.AreNotEqual(enValues[key], val, $"VI key '{key}' must be localized (not untranslated English)");
                }

                // 3. SettingsSearchIndex + HotkeysTabViewModel FocusActiveApp wiring
                var searchIndex = SettingsSearchIndex.CreateDefault();
                var enMatches = searchIndex.Search("focus app");
                Assert.IsTrue(enMatches.Any(m => m.Id == "hotkey_focus_active_app" && m.TargetElementName == "HotkeyFocusActiveApp"),
                    "SettingsSearchIndex must resolve 'focus app' to HotkeyFocusActiveApp");
                var viMatches = searchIndex.Search("tap trung");
                Assert.IsTrue(viMatches.Any(m => m.Id == "hotkey_focus_active_app" && m.TargetElementName == "HotkeyFocusActiveApp"),
                    "SettingsSearchIndex must resolve ASCII Vietnamese 'tap trung' to HotkeyFocusActiveApp");

                var hotkeysTab = new HotkeysTabViewModel(settings, new ProfileManager(), () => { });
                var binding = new HotkeyBinding(["Ctrl", "Alt"], "F", true);
                hotkeysTab.FocusActiveAppRecorder.CurrentBinding = binding;
                Assert.AreEqual("F", settings.Hotkeys.FocusActiveApp.Key, "FocusActiveAppRecorder must commit to settings.Hotkeys.FocusActiveApp");
                Assert.IsTrue(hotkeysTab.GetAllActiveBindings().Any(b => b.Key == "F" && b.Enabled));
            }
            finally
            {
                Loc.Instance.SetLanguage(originalLang);
            }
        }

        private void Test_V523_FlyoutAndSettingsWindow_SuperchargedMixerControls_STA()
        {
            if (!string.Equals(Environment.GetEnvironmentVariable("QAS_V523_MIXER_STA_CHILD"), "1", StringComparison.Ordinal))
            {
                string exePath = Environment.ProcessPath
                    ?? throw new InvalidOperationException("Unable to resolve test runner executable path.");

                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--filter Test_V523_FlyoutAndSettingsWindow_SuperchargedMixerControls_STA",
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.Environment["QAS_V523_MIXER_STA_CHILD"] = "1";

                using var proc = System.Diagnostics.Process.Start(psi)
                    ?? throw new InvalidOperationException("Failed to start isolated Supercharged Mixer v5.2.3 STA child test process.");
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(30000))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    throw new TimeoutException("Isolated Supercharged Mixer v5.2.3 STA child process timed out.");
                }

                Assert.AreEqual(0, proc.ExitCode, $"Isolated Supercharged Mixer STA child test failed (exit {proc.ExitCode}):\n{stdout}\n{stderr}");
                Assert.IsTrue(stdout.Contains("[PASS] Test_V523_FlyoutAndSettingsWindow_SuperchargedMixerControls_STA", StringComparison.Ordinal),
                    $"Child process did not report test pass:\n{stdout}\n{stderr}");
                return;
            }

            Exception? staError = null;
            string originalLang = Loc.Instance.Culture.Name;
            var t = new Thread(() =>
            {
                FlyoutWindow? flyout = null;
                SettingsWindow? settingsWin = null;
                try
                {
                    Loc.Instance.SetLanguage(Loc.English);

                    static void PumpDispatcher()
                    {
                        var frame = new System.Windows.Threading.DispatcherFrame();
                        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                            System.Windows.Threading.DispatcherPriority.Background,
                            new Action(() => frame.Continue = false));
                        System.Windows.Threading.Dispatcher.PushFrame(frame);
                    }

                    void RunChecks()
                    {
                        var devices = new MockAudioDeviceService();
                        devices.AddDevice(new AudioDeviceInfo("{spk}", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active, true, true, 0.70f, false, false, null, "Speaker"));

                        var sessions = new MockAudioSessionService();
                        sessions.AddSession("app1", 4001, "App1.exe", volume: 0.80f);
                        sessions.AddSession("app2", 4002, "App2.exe", volume: 0.75f);
                        sessions.AddSession("app3", 4003, "App3.exe", volume: 0.70f);
                        sessions.AddSession("app4", 4004, "App4.exe", volume: 0.65f);

                        var settings = new AppSettings();
                        using var focus = new AppFocusMixerService(sessions);

                        flyout = new FlyoutWindow(devices, sessions, new MockAudioRoutingService(), new MockLicenseService(LicenseStatus.ProLifetime), settings);
                        flyout.AttachAppFocusMixer(focus);
                        flyout.ViewModel.Refresh();
                        PumpDispatcher();

                        var resetAllBtn = flyout.FindName("ResetAllAppsButton") as Button;
                        var focusBanner = flyout.FindName("AppsFocusBanner") as Border;
                        var searchBorder = flyout.FindName("AppsSearchBoxBorder") as Border;
                        Assert.NotNull(resetAllBtn, "FlyoutWindow must expose ResetAllAppsButton");
                        Assert.NotNull(focusBanner, "FlyoutWindow must expose AppsFocusBanner");
                        Assert.NotNull(searchBorder, "FlyoutWindow must expose AppsSearchBoxBorder");

                        // < 5 apps -> search box collapsed; focus inactive -> banner collapsed
                        Assert.AreEqual(Visibility.Collapsed, searchBorder!.Visibility, "AppsSearchBoxBorder must be Collapsed with 4 apps");
                        Assert.AreEqual(Visibility.Collapsed, focusBanner!.Visibility, "AppsFocusBanner must be Collapsed when focus is inactive");

                        // 5th app -> search box visible
                        sessions.AddSession("app5", 4005, "App5.exe", volume: 0.60f);
                        flyout.ViewModel.RefreshSessions();
                        PumpDispatcher();
                        Assert.AreEqual(Visibility.Visible, searchBorder.Visibility, "AppsSearchBoxBorder must become Visible with >= 5 apps");

                        // Activate focus -> banner visible; exit focus -> banner collapsed
                        flyout.ViewModel.ToggleFocusSession(flyout.ViewModel.Sessions.First());
                        PumpDispatcher();
                        Assert.AreEqual(Visibility.Visible, focusBanner.Visibility, "AppsFocusBanner must become Visible when Soft Focus is active");

                        flyout.ViewModel.ExitFocus();
                        PumpDispatcher();
                        Assert.AreEqual(Visibility.Collapsed, focusBanner.Visibility, "AppsFocusBanner must collapse after ExitFocus");

                        // SettingsWindow must contain HotkeyFocusActiveApp row
                        string settingsTempDir = Path.Combine(Path.GetTempPath(), "qas_v523_settings_sta_" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(settingsTempDir);
                        try
                        {
                            var settingsMgr = new SettingsManager(settingsTempDir);
                            var profMgr = new ProfileManager();
                            var license = new MockLicenseService(LicenseStatus.ProLifetime);
                            using var ruleEng = new AutoSwitchRuleEngine(profMgr, licenseService: license);
                            using var settingsVm = new SettingsViewModel(settingsMgr, devices, profMgr, ruleEng, new StubStartupService(), license);
                            settingsWin = new SettingsWindow(settingsVm, license)
                            {
                                ShowInTaskbar = false,
                                ShowActivated = false
                            };
                            PumpDispatcher();
                            Assert.NotNull(settingsWin.FindName("HotkeyFocusActiveApp"), "SettingsWindow must contain HotkeyFocusActiveApp row");
                        }
                        finally
                        {
                            settingsWin?.Close();
                            settingsWin = null;
                            try { Directory.Delete(settingsTempDir, true); } catch { }
                        }
                    }

                    if (Application.Current == null)
                    {
                        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary
                        {
                            Source = new Uri("pack://application:,,,/QuickAudioSwitcher;component/Themes/AppResources.xaml", UriKind.Absolute)
                        });
                        app.Startup += (_, _) =>
                        {
                            try
                            {
                                RunChecks();
                            }
                            catch (Exception ex)
                            {
                                staError = ex;
                            }
                            finally
                            {
                                flyout?.Close();
                                flyout = null;
                                Loc.Instance.SetLanguage(originalLang);
                                app.Shutdown();
                            }
                        };
                        app.Run();
                    }
                    else
                    {
                        RunChecks();
                    }
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
                finally
                {
                    settingsWin?.Close();
                    flyout?.Close();
                    Loc.Instance.SetLanguage(originalLang);
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();

            if (staError != null) throw new Exception("Supercharged Mixer v5.2.3 STA test failed: " + staError.ToString(), staError);
        }

        private void Test_V524_FlyoutTourGuide_StepFlow_TabSync_Persistence_AndLocalization()
        {
            var devices = new MockAudioDeviceService();
            var sessions = new MockAudioSessionService();
            var routing = new AudioRoutingService(sessionService: sessions, deviceService: devices);
            var settings = new AppSettings();
            settings.General.IsFlyoutCompactMode = true;
            settings.General.HasCompletedFlyoutTour = false;
            int saveCalls = 0;

            using var vm = new FlyoutViewModel(
                devices,
                sessions,
                routing,
                licenseService: new MockLicenseService(LicenseStatus.ProLifetime),
                settings: settings,
                dispatcher: a => a());
            vm.SaveSettingsCallback = () => saveCalls++;

            Assert.IsFalse(vm.IsTourActive, "Tour must start inactive");
            vm.StartInteractiveTour();
            Assert.IsTrue(vm.IsTourActive, "StartInteractiveTour must activate tour");
            Assert.IsFalse(vm.IsCompactMode, "StartInteractiveTour must expand compact mode so tabs are visible");
            Assert.AreEqual(1, vm.TourStep);
            Assert.AreEqual(0, vm.ActiveTabIndex, "Step 1 must target Devices tab");
            Assert.IsFalse(vm.CanTourGoBack);
            Assert.IsFalse(vm.ShowTourBluetoothPreview);

            // Step 2: Sound Modes & Profiles (Devices tab)
            vm.NextTourStep();
            Assert.AreEqual(2, vm.TourStep);
            Assert.AreEqual(0, vm.ActiveTabIndex, "Step 2 must stay on Devices tab");
            Assert.IsTrue(vm.CanTourGoBack);

            // Step 3: Supercharged Per-App Mixer (Apps tab = 1)
            vm.NextTourStep();
            Assert.AreEqual(3, vm.TourStep);
            Assert.AreEqual(1, vm.ActiveTabIndex, "Step 3 must automatically switch to Apps tab");

            // Step 4: Bluetooth & AirPods Companion (Devices tab = 0 + Preview button)
            vm.NextTourStep();
            Assert.AreEqual(4, vm.TourStep);
            Assert.AreEqual(0, vm.ActiveTabIndex, "Step 4 must return to Devices tab");
            Assert.IsTrue(vm.IsTourLastStep);
            Assert.IsTrue(vm.ShowTourBluetoothPreview, "Step 4 must show Bluetooth Preview Card button");

            // Back to Step 3 re-syncs Apps tab
            vm.PrevTourStep();
            Assert.AreEqual(3, vm.TourStep);
            Assert.AreEqual(1, vm.ActiveTabIndex);

            // Advance to 4 and Finish -> persists HasCompletedFlyoutTour = true
            vm.NextTourStep();
            vm.NextTourStep();
            Assert.IsFalse(vm.IsTourActive, "Finishing final step must end tour");
            Assert.IsTrue(settings.General.HasCompletedFlyoutTour, "Completing tour must set HasCompletedFlyoutTour = true");
            Assert.IsTrue(saveCalls > 0, "Completing tour must persist settings");

            // Verify EN/VI keys exist for Onboarding v5.2.4 + Interactive Tour Guide
            string originalLang = Loc.Instance.Culture.Name;
            try
            {
                string[] keys =
                [
                    "Onboarding_WelcomeBadge", "Onboarding_WelcomeTitle", "Onboarding_WelcomeSubtitle",
                    "Onboarding_WelcomeLangLabel", "Onboarding_LangEnglish", "Onboarding_LangVietnamese",
                    "Onboarding_WelcomeGlassLabel", "Onboarding_GlassClear", "Onboarding_GlassTinted",
                    "Onboarding_Highlight1", "Onboarding_Highlight2", "Onboarding_Highlight3",
                    "Onboarding_Step3FocusHint", "Onboarding_StartTour", "Onboarding_SkipTour",
                    "Tour_StepBadge", "Tour_Step1Title", "Tour_Step1Body",
                    "Tour_Step2Title", "Tour_Step2Body", "Tour_Step3Title", "Tour_Step3Body",
                    "Tour_Step4Title", "Tour_Step4Body", "Tour_Next", "Tour_Finish", "Tour_Skip",
                    "Tour_PreviewBluetooth", "Settings_ReplayTour", "Settings_ReplayTourText"
                ];

                foreach (string lang in new[] { "en-US", "vi-VN" })
                {
                    Loc.Instance.SetLanguage(lang);
                    foreach (string key in keys)
                    {
                        string val = Loc.Get(key);
                        Assert.IsFalse(string.IsNullOrWhiteSpace(val), $"Key '{key}' must be non-empty in {lang}");
                        Assert.AreNotEqual(key, val, $"Key '{key}' must resolve in {lang}");
                    }
                }
            }
            finally
            {
                Loc.Instance.SetLanguage(originalLang);
            }
        }

        private void Test_V540_AmbientSoundscapeService_SixChannelsDsp_Oscillation_TimerFadeOut_AndCallAutoPause()
        {
            // 1. Pure DSP RenderFrames test for all 6 channels + Oscillation
            var dsp = new AmbientSoundscapeService.DspState();
            var buf = new float[512 * 2];
            for (int ch = 0; ch < 6; ch++)
            {
                Array.Clear(buf);
                float[] vols = new float[6];
                vols[ch] = 0.8f;
                AmbientSoundscapeService.RenderFrames(
                    buf, 2, 48000, dsp,
                    vols[0], vols[1], vols[2], vols[3], vols[4], vols[5],
                    enableOscillation: ch == 5,
                    masterGain: 0.75f);

                double energy = 0;
                foreach (float sample in buf)
                {
                    Assert.IsFalse(float.IsNaN(sample) || float.IsInfinity(sample), $"Channel {ch} emitted invalid float");
                    Assert.IsTrue(sample >= -1.0f && sample <= 1.0f, $"Channel {ch} sample out of bounds: {sample}");
                    energy += sample * sample;
                }
                Assert.IsTrue(energy > 0.0001, $"Channel {ch} produced silent output");
            }

            // 2. Deterministic clock for timer + 30s cosine fade-out + TimerFinished + call auto-pause
            DateTime nowUtc = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
            using var svc = new AmbientSoundscapeService(settingsManager: null, utcNow: () => nowUtc, enableAudioOutput: false);

            int stateChanges = 0;
            int timerFinishedCount = 0;
            svc.StateChanged += (_, _) => stateChanges++;
            svc.TimerFinished += (_, _) => timerFinishedCount++;

            svc.SetChannelVolume(SoundscapeChannel.Rain, 0.7);
            svc.SetChannelVolume(SoundscapeChannel.Brown, 0.5);
            svc.SetOscillation(true);
            Assert.IsTrue(svc.EnableOscillation);
            Assert.AreApproximatelyEqual(0.7f, (float)svc.GetChannelVolume(SoundscapeChannel.Rain), 0.001f);
            Assert.AreApproximatelyEqual(0.5f, (float)svc.GetChannelVolume(SoundscapeChannel.Brown), 0.001f);

            svc.SetEnabled(true);
            Assert.IsTrue(svc.IsPlaying);
            Assert.IsFalse(svc.IsPausedForCall);

            // Auto-pause during calls
            svc.SetCallActive(true);
            Assert.IsTrue(svc.IsPausedForCall);
            Assert.IsFalse(svc.IsPlaying);
            svc.SetCallActive(false);
            Assert.IsFalse(svc.IsPausedForCall);
            Assert.IsTrue(svc.IsPlaying);

            // Start 1-minute timer: fade starts at <= 30s remaining
            svc.StartTimer(1);
            Assert.IsTrue(svc.IsTimerRunning);
            Assert.AreApproximatelyEqual(1.0f, (float)svc.CurrentFadeMultiplier, 0.001f, "Fade multiplier must stay 1.0 before last 30s");

            nowUtc = nowUtc.AddSeconds(45); // 15s left -> mid-fade
            double midFade = svc.CurrentFadeMultiplier;
            Assert.IsTrue(midFade > 0.1 && midFade < 0.9, $"Expected smooth cosine mid-fade at 15s remaining, got {midFade:F3}");
            Assert.IsFalse(svc.ProcessTimerTick());

            nowUtc = nowUtc.AddSeconds(15); // 0s left -> finish
            Assert.IsTrue(svc.ProcessTimerTick());
            Assert.AreEqual(1, timerFinishedCount);
            Assert.IsFalse(svc.IsTimerRunning);
            Assert.IsFalse(svc.IsEnabled);
            Assert.IsFalse(svc.IsPlaying);
            Assert.IsTrue(stateChanges > 0);
        }

        private void Test_V540_HearingSafetyService_MaxVolumeCapClamping_AndProPriorityFailover()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_v540_hs_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var mgr = new SettingsManager(tempDir);
                mgr.CurrentSettings.HearingSafety.EnableMaxVolumeCap = true;
                mgr.CurrentSettings.HearingSafety.MaxVolumeCapPercent = 70;
                mgr.CurrentSettings.HearingSafety.PreferredOutputDeviceIds = ["{dock}", "{spk}"];

                var devices = new MockAudioDeviceService();
                devices.AddDevice(new AudioDeviceInfo("{bt}", "BT Headset", "BT Headset", EDataFlow.eRender, DeviceState.Active, true, true, 0.92f, false, false, null, "Headphones"));
                devices.AddDevice(new AudioDeviceInfo("{spk}", "Desk Speakers", "Desk Speakers", EDataFlow.eRender, DeviceState.Active, false, false, 0.50f, false, false, null, "Speaker"));
                devices.AddDevice(new AudioDeviceInfo("{dock}", "Dock Audio", "Dock Audio", EDataFlow.eRender, DeviceState.Active, false, false, 0.45f, false, false, null, "Headphones"));

                var proLicense = new MockLicenseService(LicenseStatus.ProLifetime);
                using var svc = new HearingSafetyService(devices, mgr, proLicense);

                int? lastClampedCap = null;
                string? lastSwitchedId = null;
                svc.VolumeClamped += (_, cap) => lastClampedCap = cap;
                svc.PriorityDeviceSwitched += (_, id) => lastSwitchedId = id;

                // Start enforces cap on initial volume (0.92 -> 0.70)
                svc.Start();
                Assert.AreEqual(70, lastClampedCap, "Start must clamp volume above 70% cap");
                Assert.AreApproximatelyEqual(0.70f, devices.GetDefaultDevice(EDataFlow.eRender)!.MasterVolume, 0.01f);

                // Clamp bounds: setting above 95 clamps to 95, below 50 clamps to 50
                mgr.CurrentSettings.HearingSafety.MaxVolumeCapPercent = 120;
                Assert.AreEqual(95, svc.MaxVolumeCapPercent);
                mgr.CurrentSettings.HearingSafety.MaxVolumeCapPercent = 20;
                Assert.AreEqual(50, svc.MaxVolumeCapPercent);
                mgr.CurrentSettings.HearingSafety.MaxVolumeCapPercent = 70;

                // Unplug active default -> Pro failover switches to highest-priority active device ({dock})
                devices.RemoveDevice("{bt}");
                Assert.AreEqual("{dock}", lastSwitchedId, "Must fail over to highest-priority active preferred device");
                Assert.AreEqual("{dock}", devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_V540_PushToTalkService_CoughMute_AndPushToTalk_StateChanged()
        {
            var devices = new MockAudioDeviceService();
            devices.AddDevice(new AudioDeviceInfo("{mic}", "USB Mic", "USB Mic", EDataFlow.eCapture, DeviceState.Active, true, true, 0.85f, false, false, null, "Microphone"));
            var hook = new StubKeyboardHookService();

            var events = new List<PushToTalkStateChangedEventArgs>();

            // 1. Cough Mute: idle unmuted -> hold mutes -> release restores unmuted
            var coughSettings = new PushToTalkSettings { Mode = "CoughMute", Enabled = false, PlayChime = false };
            using var coughSvc = new PushToTalkService(devices, hook, coughSettings);
            coughSvc.StateChanged += (_, args) => events.Add(args);
            Assert.IsTrue(coughSvc.Start());
            Assert.AreEqual(PushToTalkMode.CoughMute, coughSvc.ActiveMode);
            Assert.IsFalse(devices.GetDefaultDevice(EDataFlow.eCapture)!.IsMuted, "CoughMute must not mute mic when idle");

            hook.RaiseKeyDown(0x78);
            Assert.IsTrue(devices.GetDefaultDevice(EDataFlow.eCapture)!.IsMuted, "CoughMute hold must mute mic");
            Assert.IsTrue(events.Last().IsKeyHeld && events.Last().IsMicMuted);

            hook.RaiseKeyUp(0x78);
            Assert.IsFalse(devices.GetDefaultDevice(EDataFlow.eCapture)!.IsMuted, "CoughMute release must restore unmuted mic");
            Assert.IsTrue(!events.Last().IsKeyHeld && !events.Last().IsMicMuted);

            // Cough Mute preserves previously muted state on release
            devices.SetMasterMute("{mic}", true);
            hook.RaiseKeyDown(0x78);
            hook.RaiseKeyUp(0x78);
            Assert.IsTrue(devices.GetDefaultDevice(EDataFlow.eCapture)!.IsMuted, "CoughMute release must restore prior muted state");
            coughSvc.Stop();

            // 2. Push-to-Talk: idle muted -> hold unmutes -> release mutes
            events.Clear();
            devices.SetMasterMute("{mic}", false);
            var pttSettings = new PushToTalkSettings { Mode = "PushToTalk", Enabled = false, PlayChime = false };
            using var pttSvc = new PushToTalkService(devices, hook, pttSettings);
            pttSvc.StateChanged += (_, args) => events.Add(args);
            Assert.IsTrue(pttSvc.Start());
            Assert.AreEqual(PushToTalkMode.PushToTalk, pttSvc.ActiveMode);
            Assert.IsTrue(devices.GetDefaultDevice(EDataFlow.eCapture)!.IsMuted, "PushToTalk idle baseline must mute mic");

            hook.RaiseKeyDown(0x78);
            Assert.IsFalse(devices.GetDefaultDevice(EDataFlow.eCapture)!.IsMuted, "PushToTalk hold must unmute mic");
            Assert.IsTrue(events.Last().IsKeyHeld && !events.Last().IsMicMuted);

            hook.RaiseKeyUp(0x78);
            Assert.IsTrue(devices.GetDefaultDevice(EDataFlow.eCapture)!.IsMuted, "PushToTalk release must mute mic");
            Assert.IsTrue(!events.Last().IsKeyHeld && events.Last().IsMicMuted);
        }

        private void Test_V540_SoundboardService_PlayPad_StopAll_AndApplySceneAtomic()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_v540_sb_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var mgr = new SettingsManager(tempDir);
                mgr.CurrentSettings.SoundboardMasterVolume = 0.5;
                mgr.CurrentSettings.SoundboardPads =
                [
                    new SoundboardPadItem { Id = "pad_1", Name = "Airhorn", FilePath = @"C:\clips\airhorn.wav", Volume = 0.8 }
                ];
                mgr.CurrentSettings.AudioScenes =
                [
                    new AudioSceneItem
                    {
                        Id = "scene_test",
                        Name = "Test Focus",
                        OutputDeviceId = "{hp}",
                        InputDeviceId = "{mic2}",
                        SoundscapeComboId = "off",
                        MicLockEnabled = true
                    }
                ];

                var devices = new MockAudioDeviceService();
                devices.AddDevice(new AudioDeviceInfo("{spk}", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active, true, true, 0.7f, false, false, null, "Speaker"));
                devices.AddDevice(new AudioDeviceInfo("{hp}", "Headphones", "Headphones", EDataFlow.eRender, DeviceState.Active, false, false, 0.7f, false, false, null, "Headphones"));
                devices.AddDevice(new AudioDeviceInfo("{mic1}", "Mic 1", "Mic 1", EDataFlow.eCapture, DeviceState.Active, true, true, 0.8f, false, false, null, "Microphone"));
                devices.AddDevice(new AudioDeviceInfo("{mic2}", "Mic 2", "Mic 2", EDataFlow.eCapture, DeviceState.Active, false, false, 0.8f, false, false, null, "Microphone"));

                using var soundscape = new AmbientSoundscapeService(settingsManager: null, enableAudioOutput: false);
                soundscape.SetEnabled(true);

                string? playedPath = null;
                float playedVol = 0f;
                int stopCount = 0;
                string? padPlayedEvent = null;
                string? sceneAppliedEvent = null;

                var pro = new MockLicenseService(LicenseStatus.ProLifetime);
                using var sb = new SoundboardService(
                    mgr, devices, null, soundscape, pro,
                    playClipHandler: (path, vol) => { playedPath = path; playedVol = vol; },
                    stopAllHandler: () => stopCount++);

                sb.PadPlayed += (_, id) => padPlayedEvent = id;
                sb.SceneApplied += (_, id) => sceneAppliedEvent = id;

                Assert.IsTrue(sb.PlayPad("pad_1"));
                Assert.AreEqual(@"C:\clips\airhorn.wav", playedPath);
                Assert.AreApproximatelyEqual(0.4f, playedVol, 0.01f, "Effective volume = master(0.5) * pad(0.8)");
                Assert.AreEqual("pad_1", padPlayedEvent);

                sb.StopAll();
                Assert.AreEqual(1, stopCount);

                Assert.IsTrue(sb.ApplyScene("scene_test"));
                Assert.AreEqual("scene_test", sceneAppliedEvent);
                Assert.AreEqual("{hp}", devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id);
                Assert.AreEqual("{mic2}", devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole)?.Id);
                Assert.IsFalse(soundscape.IsEnabled, "Scene combo 'off' must stop soundscape");
                Assert.IsTrue(mgr.CurrentSettings.Devices.MicLockEnabled, "Scene must apply MicLockEnabled");

                // Free user must be blocked from Pro Soundboard & Audio Scenes
                var free = new MockLicenseService(LicenseStatus.Free);
                using var sbFree = new SoundboardService(mgr, devices, null, soundscape, free, (_, _) => { }, () => { });
                Assert.IsFalse(sbFree.PlayPad("pad_1"));
                Assert.IsFalse(sbFree.ApplyScene("scene_test"));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_V540_StoreLicenseService_VersionedTrials_ImmunityToLegacyCutoff_AndProFeatureGating()
        {
            Assert.IsFalse(StoreLicenseService.DefaultOpenBetaAllFree);
            Assert.AreEqual(7, FreeProProgram.NewInstallTrialDays);
            Assert.AreEqual(14, FreeProProgram.ReturningBetaTrialDays);

            // ProFeatureGating Free vs Pro matrix
            var free = new MockLicenseService(LicenseStatus.Free);
            var pro = new MockLicenseService(LicenseStatus.ProLifetime);

            Assert.IsTrue(ProFeatureGating.AllFreeFeatures.Count >= 8);
            Assert.IsTrue(ProFeatureGating.AllProFeatures.Count >= 12);

            foreach (var f in ProFeatureGating.AllFreeFeatures)
            {
                Assert.IsTrue(ProFeatureGating.IsFreeFeature(f));
                Assert.IsTrue(ProFeatureGating.HasAccess(free, f), $"Free user must access FreeFeature.{f}");
                Assert.IsTrue(ProFeatureGating.HasAccess(pro, f), $"Pro user must access FreeFeature.{f}");
            }

            foreach (var p in ProFeatureGating.AllProFeatures)
            {
                Assert.IsTrue(ProFeatureGating.IsProFeature(p));
                if (p is ProFeature.PerAppOutputRouting or ProFeature.PerAppMixer)
                {
                    Assert.IsTrue(ProFeatureGating.HasAccess(free, p), $"v5.5 Free user must access ProFeature.{p}");
                }
                else
                {
                    Assert.IsFalse(ProFeatureGating.HasAccess(free, p), $"Free user must NOT access ProFeature.{p}");
                }
                Assert.IsTrue(ProFeatureGating.HasAccess(pro, p), $"Pro user must access ProFeature.{p}");
            }
        }

        private void Test_V540_RecentSoundRadar_FocusTab_AndDeskVisualsSuspend_STA()
        {
            // Non-STA data assertion for Recent Sound Radar window (60s)
            var now = DateTime.UtcNow;
            var recent = new AudioSessionGroupInfo("app_r", 101, "RecentApp", "RecentApp", null, 0.5f, false, 0.0f, new[] { 101 }, now.AddSeconds(-30));
            var stale = new AudioSessionGroupInfo("app_s", 102, "StaleApp", "StaleApp", null, 0.5f, false, 0.0f, new[] { 102 }, now.AddSeconds(-90));
            var live = new AudioSessionGroupInfo("app_l", 103, "LiveApp", "LiveApp", null, 0.5f, false, 0.2f, new[] { 103 }, null);
            Assert.IsTrue(recent.IsRecentlyActive, "Audio active 30s ago must be flagged IsRecentlyActive");
            Assert.IsFalse(stale.IsRecentlyActive, "Audio active 90s ago must NOT be flagged IsRecentlyActive");
            Assert.IsTrue(live.IsRecentlyActive, "Live peak > 0.001f must be flagged IsRecentlyActive");

            if (!string.Equals(Environment.GetEnvironmentVariable("QAS_V540_STA_CHILD"), "1", StringComparison.Ordinal))
            {
                string exePath = Environment.ProcessPath
                    ?? throw new InvalidOperationException("Unable to resolve test runner executable path.");

                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--filter Test_V540_RecentSoundRadar_FocusTab_AndDeskVisualsSuspend_STA",
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.Environment["QAS_V540_STA_CHILD"] = "1";

                using var proc = System.Diagnostics.Process.Start(psi)
                    ?? throw new InvalidOperationException("Failed to start isolated v5.4.0.0 STA child test process.");
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(30000))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    throw new TimeoutException("Isolated v5.4.0.0 STA child process timed out.");
                }

                Assert.AreEqual(0, proc.ExitCode, $"Isolated v5.4.0.0 STA child test failed (exit {proc.ExitCode}):\n{stdout}\n{stderr}");
                Assert.IsTrue(stdout.Contains("[PASS] Test_V540_RecentSoundRadar_FocusTab_AndDeskVisualsSuspend_STA", StringComparison.Ordinal),
                    $"Child process did not report test pass:\n{stdout}\n{stderr}");
                return;
            }

            Exception? staError = null;
            var t = new Thread(() =>
            {
                FlyoutWindow? flyout = null;
                MiniNowPlayingPillWindow? miniPill = null;
                EdgeVisualizerWindow? edgeVis = null;
                try
                {
                    void RunChecks()
                    {
                        var settings = new AppSettings();
                        var devices = new MockAudioDeviceService();
                        devices.AddDevice(new AudioDeviceInfo("{spk}", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active, true, true, 0.7f, false, false, null, "Speaker"));
                        var sessions = new MockAudioSessionService();
                        var nowPlaying = new MockNowPlayingService();
                        nowPlaying.Set(new NowPlayingInfo("Starlight", "Muse", "Spotify", true, true, true));

                        flyout = new FlyoutWindow(devices, sessions, new MockAudioRoutingService(), new MockLicenseService(LicenseStatus.ProLifetime), settings);
                        flyout.ViewModel.ActiveTabIndex = 2; // Focus tab
                        Assert.AreEqual(2, flyout.ViewModel.ActiveTabIndex, "FlyoutViewModel must support 4-tab Focus view (index 2)");

                        miniPill = new MiniNowPlayingPillWindow(settings, nowPlaying);
                        miniPill.SetEnabled(true);
                        Assert.IsTrue(miniPill.IsPillEnabled);
                        miniPill.SetGameModeSuspended(true);
                        Assert.IsTrue(miniPill.IsGameModeSuspended);
                        miniPill.SetPresentationPrivacyActive(true);
                        Assert.IsTrue(miniPill.IsPresentationPrivacyActive);

                        edgeVis = new EdgeVisualizerWindow(settings, () => 0.4f);
                        edgeVis.SetEnabled(true);
                        Assert.IsTrue(edgeVis.IsVisualizerEnabled);
                        edgeVis.SetPosition("Top");
                        Assert.AreEqual("Top", edgeVis.EdgePosition);
                        edgeVis.SetGameModeSuspended(true);
                        Assert.IsTrue(edgeVis.IsGameModeSuspended);
                        Assert.IsFalse(edgeVis.IsTimerRunning, "EdgeVisualizer timer must stop during Game Mode suspend");
                        edgeVis.SetPresentationPrivacyActive(true);
                        Assert.IsTrue(edgeVis.IsPresentationPrivacyActive);
                        Assert.IsFalse(edgeVis.IsTimerRunning, "EdgeVisualizer timer must stop during Presentation Privacy");
                    }

                    if (Application.Current == null)
                    {
                        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                        app.Startup += (_, _) =>
                        {
                            try { RunChecks(); }
                            catch (Exception ex) { staError = ex; }
                            finally
                            {
                                try { edgeVis?.Dispose(); } catch { }
                                try { miniPill?.Dispose(); } catch { }
                                try { flyout?.Close(); } catch { }
                                app.Shutdown();
                            }
                        };
                        app.Run();
                    }
                    else
                    {
                        RunChecks();
                    }
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
                finally
                {
                    try { edgeVis?.Dispose(); } catch { }
                    try { miniPill?.Dispose(); } catch { }
                    try { flyout?.Close(); } catch { }
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();

            if (staError != null) throw new Exception("v5.4.0.0 STA test failed: " + staError, staError);
        }

        private sealed class StubKeyboardHookService : IKeyboardHookService
        {
            public bool IsHookInstalled { get; private set; }
            public uint TargetVkCode { get; set; }
            public bool SuppressTargetKey { get; set; }
            public event EventHandler<uint>? KeyDown;
            public event EventHandler<uint>? KeyUp;
            public bool Start() { IsHookInstalled = true; return true; }
            public void Stop() { IsHookInstalled = false; }
            public void RaiseKeyDown(uint vk) => KeyDown?.Invoke(this, vk);
            public void RaiseKeyUp(uint vk) => KeyUp?.Invoke(this, vk);
            public void SimulateKeyEvent(uint vkCode, bool isDown)
            {
                if (isDown) KeyDown?.Invoke(this, vkCode);
                else KeyUp?.Invoke(this, vkCode);
            }
            public void Dispose() { IsHookInstalled = false; }
        }

        private sealed class StubStartupService : IStartupService
        {
            private bool _enabled;
            public bool IsStartWithWindowsEnabled() => _enabled;
            public void SetStartWithWindows(bool enable) => _enabled = enable;
        }
    }
}
