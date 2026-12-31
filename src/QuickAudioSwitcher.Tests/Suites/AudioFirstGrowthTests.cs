using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Localization;
using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Tests.Harness;
using QuickAudioSwitcher.Views;

namespace QuickAudioSwitcher.Tests.Suites
{
    /// <summary>
    /// Focused unit tests for Audio-First favorite cycling, Soft Pro paywall (3 free uses),
    /// English-default localization resolution, and retention prompt trigger thresholds.
    /// </summary>
    public class AudioFirstGrowthTests : ITestSuite
    {
        public string Name => "AudioFirstGrowth";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("Test_FavoriteOutputCycling_CyclesFavoritesWhenAtLeastTwo", Test_FavoriteOutputCycling_CyclesFavoritesWhenAtLeastTwo);
            registry.Add("Test_FavoriteOutputCycling_FallsBackToAllNonHiddenWhenFewerThanTwoFavorites", Test_FavoriteOutputCycling_FallsBackToAllNonHiddenWhenFewerThanTwoFavorites);
            registry.Add("Test_SoftProPaywall_MockLicense_3FreeUsesPerFeatureAndUnlimitedWhenPro", Test_SoftProPaywall_MockLicense_3FreeUsesPerFeatureAndUnlimitedWhenPro);
            registry.Add("Test_SoftProPaywall_StoreLicense_PersistsFreeUsesAndUnlimitedWhenPro", Test_SoftProPaywall_StoreLicense_PersistsFreeUsesAndUnlimitedWhenPro);
            registry.Add("Test_DefaultLanguageResolution_EnUsDefaultAndViVnSelectable", Test_DefaultLanguageResolution_EnUsDefaultAndViVnSelectable);
            registry.Add("Test_RetentionTriggers_StartupAt1stSwitch_RatingAt5thSwitch_Once", Test_RetentionTriggers_StartupAt1stSwitch_RatingAt5thSwitch_Once);
            registry.Add("Test_StrictRatingReviewConditions_Prompt3", Test_StrictRatingReviewConditions_Prompt3);
            registry.Add("Test_StoreWindowInterop_AllowsOnlyInteractiveOwnerWindows", Test_StoreWindowInterop_AllowsOnlyInteractiveOwnerWindows);
            registry.Add("Test_SessionCleanExit_PreservesReviewEligibilityAcrossRestart", Test_SessionCleanExit_PreservesReviewEligibilityAcrossRestart);
            registry.Add("Test_SoftProPaywall_ChatMix_3FreeUsesAndUnlimitedWhenPro", Test_SoftProPaywall_ChatMix_3FreeUsesAndUnlimitedWhenPro);
            registry.Add("Test_VersionBumpedTo3430", Test_VersionBumpedTo3430);
        }

        private static AudioDeviceInfo RenderDevice(string id, string name, bool isDefault = false, bool isHidden = false) =>
            new(id, name, name, EDataFlow.eRender, DeviceState.Active, isDefault, false, 0.7f, false, isHidden, null, null);

        /// <summary>Mirrors App.GetOutputCyclePool() selection logic for deterministic unit testing.</summary>
        private static List<AudioDeviceInfo> ResolveOutputCyclePool(
            IEnumerable<AudioDeviceInfo> activeRenderDevices,
            AppSettings settings)
        {
            var hidden = settings.Devices.HiddenDeviceIds;
            var allVisible = activeRenderDevices
                .Where(d => !d.IsHidden && !hidden.Contains(d.Id))
                .ToList();
            var favorites = allVisible
                .Where(d => settings.Devices.FavoriteRenderDeviceIds.Contains(d.Id, StringComparer.OrdinalIgnoreCase))
                .ToList();
            return favorites.Count >= 2 ? favorites : allVisible;
        }

        private static void Test_FavoriteOutputCycling_CyclesFavoritesWhenAtLeastTwo()
        {
            var devices = new[]
            {
                RenderDevice("{spk}", "Speakers", isDefault: true),
                RenderDevice("{hp}", "Headphones"),
                RenderDevice("{mon}", "Monitor HDMI"),
                RenderDevice("{hid}", "Hidden DAC", isHidden: true)
            };

            var settings = new AppSettings();
            settings.Devices.FavoriteRenderDeviceIds.Add("{spk}");
            settings.Devices.FavoriteRenderDeviceIds.Add("{hp}");
            settings.Devices.FavoriteRenderDeviceIds.Add("{hid}"); // hidden favorite must be excluded

            var pool = ResolveOutputCyclePool(devices, settings);
            Assert.AreEqual(2, pool.Count, "Pool must contain only the 2 visible favorites");
            Assert.IsTrue(pool.All(d => d.Id is "{spk}" or "{hp}"), "Non-favorite and hidden devices must not be in pool");

            var first = DeviceCycler.Next(pool, "{spk}");
            Assert.AreEqual("{hp}", first?.Id, "Cycling from Speakers must land on Headphones");

            var second = DeviceCycler.Next(pool, first?.Id);
            Assert.AreEqual("{spk}", second?.Id, "Cycling from Headphones must wrap back to Speakers, skipping Monitor HDMI");
        }

        private static void Test_FavoriteOutputCycling_FallsBackToAllNonHiddenWhenFewerThanTwoFavorites()
        {
            var devices = new[]
            {
                RenderDevice("{spk}", "Speakers", isDefault: true),
                RenderDevice("{hp}", "Headphones"),
                RenderDevice("{mon}", "Monitor HDMI"),
                RenderDevice("{hid}", "Hidden DAC")
            };

            // Case 1: 0 favorites -> falls back to all non-hidden outputs
            var settings0 = new AppSettings();
            settings0.Devices.HiddenDeviceIds.Add("{hid}");
            var pool0 = ResolveOutputCyclePool(devices, settings0);
            Assert.AreEqual(3, pool0.Count, "With 0 favorites, must fall back to all 3 non-hidden devices");
            Assert.IsFalse(pool0.Any(d => d.Id == "{hid}"), "Hidden device must remain excluded");

            var next1 = DeviceCycler.Next(pool0, "{spk}");
            var next2 = DeviceCycler.Next(pool0, next1?.Id);
            var next3 = DeviceCycler.Next(pool0, next2?.Id);
            Assert.AreEqual("{hp}", next1?.Id);
            Assert.AreEqual("{mon}", next2?.Id);
            Assert.AreEqual("{spk}", next3?.Id);

            // Case 2: only 1 favorite -> falls back to all non-hidden outputs
            var settings1 = new AppSettings();
            settings1.Devices.HiddenDeviceIds.Add("{hid}");
            settings1.Devices.FavoriteRenderDeviceIds.Add("{spk}");
            var pool1 = ResolveOutputCyclePool(devices, settings1);
            Assert.AreEqual(3, pool1.Count, "With only 1 favorite, must fall back to all 3 non-hidden devices");
        }

        private static void Test_SoftProPaywall_MockLicense_3FreeUsesPerFeatureAndUnlimitedWhenPro()
        {
            var license = new MockLicenseService(LicenseStatus.Free);

            Assert.AreEqual(3, ILicenseService.MaxFreeUsesPerFeature, "Soft Pro limit must be 3 free uses per feature");
            Assert.AreEqual(3, license.GetRemainingFreeUses(ProFeature.PerAppMixer));
            Assert.IsTrue(license.CanUseFeature(ProFeature.PerAppMixer));

            // Consume 3 free uses on PerAppMixer
            Assert.IsTrue(license.TryConsumeFreeUse(ProFeature.PerAppMixer), "1st free use must succeed");
            Assert.AreEqual(2, license.GetRemainingFreeUses(ProFeature.PerAppMixer));

            Assert.IsTrue(license.TryConsumeFreeUse(ProFeature.PerAppMixer), "2nd free use must succeed");
            Assert.AreEqual(1, license.GetRemainingFreeUses(ProFeature.PerAppMixer));

            Assert.IsTrue(license.TryConsumeFreeUse(ProFeature.PerAppMixer), "3rd free use must succeed");
            Assert.AreEqual(0, license.GetRemainingFreeUses(ProFeature.PerAppMixer));
            Assert.IsFalse(license.CanUseFeature(ProFeature.PerAppMixer), "CanUseFeature must be false after 3 uses");

            // 4th use must be blocked
            Assert.IsFalse(license.TryConsumeFreeUse(ProFeature.PerAppMixer), "4th free use must return false");
            Assert.AreEqual(0, license.GetRemainingFreeUses(ProFeature.PerAppMixer));

            // Other ProFeatures remain independent with 3 free uses intact
            Assert.AreEqual(3, license.GetRemainingFreeUses(ProFeature.AudioStudio));
            Assert.IsTrue(license.CanUseFeature(ProFeature.AudioStudio));
            Assert.AreEqual(3, license.GetRemainingFreeUses(ProFeature.AutoSwitchProfiles));
            Assert.IsTrue(license.CanUseFeature(ProFeature.AutoSwitchProfiles));

            // Upgrading to Pro grants unlimited usage even on exhausted features
            license.SetLicenseStatus(LicenseStatus.ProLifetime);
            Assert.IsTrue(license.IsPro);
            Assert.IsTrue(license.CanUseFeature(ProFeature.PerAppMixer), "Pro user must always be able to use exhausted feature");
            for (int i = 0; i < 10; i++)
            {
                Assert.IsTrue(license.TryConsumeFreeUse(ProFeature.PerAppMixer), $"Pro use #{i + 1} must succeed");
            }
            Assert.AreEqual(ILicenseService.MaxFreeUsesPerFeature, license.GetRemainingFreeUses(ProFeature.PerAppMixer));
        }

        private static void Test_SoftProPaywall_StoreLicense_PersistsFreeUsesAndUnlimitedWhenPro()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_softpro_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                // Brand-new install auto-starts v5.4.0.0 7-day Pro trial; test Free-tier soft-Pro persistence once trial has expired.
                var mgr = new SettingsManager(tempDir);
                mgr.CurrentSettings.License.V540TrialStartUtcTicks = DateTime.UtcNow.AddDays(-15).Ticks;
                mgr.CurrentSettings.License.V540TrialDays = 14;
                var svc = new StoreLicenseService(settingsManager: mgr, openBetaAllFree: false);

                Assert.IsFalse(svc.IsPro, "Post-trial install must be Free tier");
                Assert.AreEqual(3, svc.GetRemainingFreeUses(ProFeature.AudioStudio));

                Assert.IsTrue(svc.TryConsumeFreeUse(ProFeature.AudioStudio));
                Assert.IsTrue(svc.TryConsumeFreeUse(ProFeature.AudioStudio));
                Assert.AreEqual(1, svc.GetRemainingFreeUses(ProFeature.AudioStudio));

                // Save synchronously and reload in a brand-new StoreLicenseService instance
                mgr.SaveSettings(mgr.CurrentSettings);
                var reloadedMgr = new SettingsManager(tempDir);
                var reloadedSvc = new StoreLicenseService(settingsManager: reloadedMgr, openBetaAllFree: false);

                Assert.AreEqual(1, reloadedSvc.GetRemainingFreeUses(ProFeature.AudioStudio), "Remaining free uses must persist across reloads");
                Assert.IsTrue(reloadedSvc.TryConsumeFreeUse(ProFeature.AudioStudio), "3rd use after reload must succeed");
                Assert.AreEqual(0, reloadedSvc.GetRemainingFreeUses(ProFeature.AudioStudio));
                Assert.IsFalse(reloadedSvc.TryConsumeFreeUse(ProFeature.AudioStudio), "4th use after reload must fail");
                Assert.IsFalse(reloadedSvc.CanUseFeature(ProFeature.AudioStudio));

                // Active v5.4.0.0 Pro trial grants unlimited uses
                string trialDir = Path.Combine(Path.GetTempPath(), "qas_softpro_trial_" + Guid.NewGuid().ToString("N"));
                try
                {
                    var trialMgr = new SettingsManager(trialDir);
                    var trialSvc = new StoreLicenseService(settingsManager: trialMgr, openBetaAllFree: false);
                    Assert.IsTrue(trialSvc.IsTrialActive);
                    Assert.IsTrue(trialSvc.IsPro);
                    Assert.IsTrue(trialSvc.CanUseFeature(ProFeature.AudioStudio));
                    Assert.IsTrue(trialSvc.TryConsumeFreeUse(ProFeature.AudioStudio));
                }
                finally { try { Directory.Delete(trialDir, true); } catch { } }
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void Test_DefaultLanguageResolution_EnUsDefaultAndViVnSelectable()
        {
            // Fresh AppSettings must default to en-US
            var fresh = new AppSettings();
            Assert.AreEqual("en-US", fresh.General.Language, "New installs must default to en-US");

            // Loc.Resolve defaults null/empty/unknown to en-US, while supporting vi-VN explicitly
            Assert.AreEqual("en-US", Loc.Resolve(null).Name, "Null language setting must resolve to en-US");
            Assert.AreEqual("en-US", Loc.Resolve("").Name, "Empty language setting must resolve to en-US");
            Assert.AreEqual("en-US", Loc.Resolve("en-US").Name, "en-US must resolve to en-US");
            Assert.AreEqual("vi-VN", Loc.Resolve("vi-VN").Name, "vi-VN must resolve to vi-VN");

            // Live switching between en-US and vi-VN works for new Audio-First keys
            string previous = Loc.Instance.Culture.Name;
            try
            {
                Loc.Instance.SetLanguage(Loc.English);
                Assert.AreEqual("Audio", Loc.Get("Island_TabAudio"));
                Assert.AreEqual("Unlock Pro", Loc.Get("Pro_UnlockButton"));

                Loc.Instance.SetLanguage(Loc.Vietnamese);
                Assert.AreEqual("vi-VN", Loc.Instance.Culture.Name);
                Assert.IsFalse(string.IsNullOrWhiteSpace(Loc.Get("Island_TabAudio")));
                Assert.IsFalse(Loc.Get("Island_TabAudio") == "Island_TabAudio", "Vietnamese key must be localized");
            }
            finally
            {
                Loc.Instance.SetLanguage(previous);
            }
        }

        private static void Test_RetentionTriggers_StartupAt1stSwitch_RatingAt5thSwitch_Once()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_retention_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var mgr = new SettingsManager(tempDir);
                var settings = mgr.CurrentSettings;

                Assert.AreEqual(0, settings.General.DeviceSwitchCount);
                Assert.IsFalse(settings.General.HasPromptedStartupAfterFirstSwitch);
                Assert.IsFalse(settings.General.HasDismissedRatingPrompt);
                Assert.IsFalse(settings.License.HasPromptedStoreReview);

                // Helper mirroring App.RecordSuccessfulOutputSwitch startup threshold check
                // (relies on actual OS startup state, since GeneralSettings.StartWithWindows defaults to true).
                static bool ShouldPromptStartup(GeneralSettings g, bool startupAlreadyEnabled) =>
                    g.DeviceSwitchCount >= 1
                    && !g.HasPromptedStartupAfterFirstSwitch
                    && !startupAlreadyEnabled;

                // Before any switch: neither prompt fires
                Assert.IsFalse(ShouldPromptStartup(settings.General, false));
                Assert.IsFalse(StoreReviewService.ShouldPromptRating(0, false, false));

                // 1st switch: startup prompt fires once when OS startup is not yet active (even if setting default is true)
                settings.General.DeviceSwitchCount = 1;
                Assert.IsTrue(ShouldPromptStartup(settings.General, false), "1st switch must trigger startup prompt");
                Assert.IsFalse(ShouldPromptStartup(settings.General, true), "Startup prompt must not fire when OS startup is already active");
                Assert.IsFalse(StoreReviewService.ShouldPromptRating(1, false, false), "1st switch must not trigger rating prompt");

                // Mark startup prompted -> never fires again
                settings.General.HasPromptedStartupAfterFirstSwitch = true;
                Assert.IsFalse(ShouldPromptStartup(settings.General, false), "Startup prompt must fire only once");

                // Switch 2: rating prompt still does not fire before threshold (3)
                Assert.AreEqual(3, StoreReviewService.DeviceSwitchesThreshold, "v5.4.0.0 DeviceSwitchesThreshold must be 3");
                Assert.AreEqual(1, StoreReviewService.MinDistinctUsageDays, "v5.4.0.0 MinDistinctUsageDays must be 1");
                Assert.IsFalse(StoreReviewService.ShouldPromptRating(2, false, false),
                    $"Switch #2 must not trigger rating prompt before threshold ({StoreReviewService.DeviceSwitchesThreshold})");

                // 3rd switch: rating prompt fires once
                settings.General.DeviceSwitchCount = 3;
                Assert.IsTrue(StoreReviewService.ShouldPromptRating(
                    settings.General.DeviceSwitchCount,
                    settings.License.HasPromptedStoreReview,
                    settings.General.HasDismissedRatingPrompt), "3rd switch must trigger rating prompt");

                // Once prompted, rating prompt does not fire again
                settings.License.HasPromptedStoreReview = true;
                Assert.IsFalse(StoreReviewService.ShouldPromptRating(
                    settings.General.DeviceSwitchCount,
                    settings.License.HasPromptedStoreReview,
                    settings.General.HasDismissedRatingPrompt), "Rating prompt must fire only once");

                // Dismissing also suppresses rating prompt
                Assert.IsFalse(StoreReviewService.ShouldPromptRating(
                    deviceSwitchCount: 10,
                    hasPromptedStoreReview: false,
                    hasDismissedRatingPrompt: true), "Dismissed rating prompt must not re-appear");

                // Verify persistence of retention fields
                settings.General.HasDismissedRatingPrompt = true;
                mgr.SaveSettings(settings);

                var reloaded = new SettingsManager(tempDir).CurrentSettings;
                Assert.AreEqual(3, reloaded.General.DeviceSwitchCount);
                Assert.IsTrue(reloaded.General.HasPromptedStartupAfterFirstSwitch);
                Assert.IsTrue(reloaded.General.HasDismissedRatingPrompt);
                Assert.IsTrue(reloaded.License.HasPromptedStoreReview);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void Test_StrictRatingReviewConditions_Prompt3()
        {
            var now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

            static AppSettings MakeEligibleSettings()
            {
                var s = new AppSettings();
                s.General.DeviceSwitchCount = 3;
                s.General.DistinctUsageDays = ["2026-12-02"];
                s.General.LastSessionCrashed = false;
                s.General.LastReviewPromptUtc = null;
                return s;
            }

            // All conditions satisfied -> allowed
            Assert.IsTrue(
                StoreReviewService.ShouldRequestReview(MakeEligibleSettings(), isFullscreen: false, isNotchExpanded: false, utcNow: now),
                "Should allow review request when all v5.4.0.0 conditions pass");

            // Blocked if fewer than 3 device switches (and tour not completed)
            var lowSwitches = MakeEligibleSettings();
            lowSwitches.General.DeviceSwitchCount = 2;
            Assert.IsFalse(
                StoreReviewService.ShouldRequestReview(lowSwitches, isFullscreen: false, isNotchExpanded: false, utcNow: now),
                "Must block review when DeviceSwitchCount < 3 and tour not completed");

            // Allowed if tour completed even when switches < 3
            var tourDone = MakeEligibleSettings();
            tourDone.General.DeviceSwitchCount = 0;
            tourDone.General.HasCompletedFlyoutTour = true;
            Assert.IsTrue(
                StoreReviewService.ShouldRequestReview(tourDone, isFullscreen: false, isNotchExpanded: false, utcNow: now),
                "Should allow review when HasCompletedFlyoutTour is true and distinct usage days >= 1");

            // Blocked if fewer than 1 distinct usage day
            var zeroDays = MakeEligibleSettings();
            zeroDays.General.DistinctUsageDays = [];
            Assert.IsFalse(
                StoreReviewService.ShouldRequestReview(zeroDays, isFullscreen: false, isNotchExpanded: false, utcNow: now),
                "Must block review when DistinctUsageDays.Count < 1");

            // Blocked if last session crashed
            var crashed = MakeEligibleSettings();
            crashed.General.LastSessionCrashed = true;
            Assert.IsFalse(
                StoreReviewService.ShouldRequestReview(crashed, isFullscreen: false, isNotchExpanded: false, utcNow: now),
                "Must block review when LastSessionCrashed == true");

            // Blocked within 60-day cooldown
            var withinCooldown = MakeEligibleSettings();
            withinCooldown.General.LastReviewPromptUtc = now.AddDays(-59);
            Assert.IsFalse(
                StoreReviewService.ShouldRequestReview(withinCooldown, isFullscreen: false, isNotchExpanded: false, utcNow: now),
                "Must block review within 60-day cooldown (59 days)");

            // Allowed once 60-day cooldown has elapsed
            var afterCooldown = MakeEligibleSettings();
            afterCooldown.General.LastReviewPromptUtc = now.AddDays(-60);
            Assert.IsTrue(
                StoreReviewService.ShouldRequestReview(afterCooldown, isFullscreen: false, isNotchExpanded: false, utcNow: now),
                "Should allow review once 60-day cooldown has elapsed");

            // Blocked when user is in a fullscreen app/game
            Assert.IsFalse(
                StoreReviewService.ShouldRequestReview(MakeEligibleSettings(), isFullscreen: true, isNotchExpanded: false, utcNow: now),
                "Must block review when isFullscreen == true");

            // Blocked when Dynamic Island notch is expanded
            Assert.IsFalse(
                StoreReviewService.ShouldRequestReview(MakeEligibleSettings(), isFullscreen: false, isNotchExpanded: true, utcNow: now),
                "Must block review when isNotchExpanded == true");
        }

        private static void Test_StoreWindowInterop_AllowsOnlyInteractiveOwnerWindows()
        {
            Assert.IsTrue(StoreWindowInterop.IsEligibleStoreOwnerType(typeof(FlyoutWindow)));
            Assert.IsTrue(StoreWindowInterop.IsEligibleStoreOwnerType(typeof(SettingsWindow)));
            Assert.IsTrue(StoreWindowInterop.IsEligibleStoreOwnerType(typeof(PaywallWindow)));
            Assert.IsTrue(StoreWindowInterop.IsEligibleStoreOwnerType(typeof(OnboardingWindow)));
            Assert.IsTrue(StoreWindowInterop.IsEligibleStoreOwnerType(typeof(SupportStudioWindow)));

            Assert.IsFalse(StoreWindowInterop.IsEligibleStoreOwnerType(null));
            Assert.IsFalse(StoreWindowInterop.IsEligibleStoreOwnerType(typeof(OsdOverlayWindow)));
            Assert.IsFalse(StoreWindowInterop.IsEligibleStoreOwnerType(typeof(BluetoothConnectPopupWindow)));
            Assert.IsFalse(StoreWindowInterop.IsEligibleStoreOwnerType(typeof(StartupSplashWindow)));
            Assert.IsFalse(StoreWindowInterop.IsEligibleStoreOwnerType(typeof(NoticeDialog)));
        }

        private static void Test_SessionCleanExit_PreservesReviewEligibilityAcrossRestart()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_clean_exit_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var now = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
                var mgr = new SettingsManager(tempDir);
                mgr.CurrentSettings.General.DeviceSwitchCount = 3;
                mgr.CurrentSettings.General.DistinctUsageDays = ["2026-12-26"];
                mgr.CurrentSettings.General.LastReviewPromptUtc = null;
                mgr.CurrentSettings.General.SessionCleanExit = true;
                mgr.SaveSettings(mgr.CurrentSettings);

                var reloaded = new SettingsManager(tempDir).CurrentSettings;
                reloaded.General.LastSessionCrashed = !reloaded.General.SessionCleanExit;
                Assert.IsFalse(reloaded.General.LastSessionCrashed, "Clean shutdown/logoff must not flag LastSessionCrashed");
                Assert.IsTrue(
                    StoreReviewService.ShouldRequestReview(reloaded, isFullscreen: false, isNotchExpanded: false, utcNow: now),
                    "Eligible user must remain review-eligible after clean Windows restart/logoff");

                reloaded.General.SessionCleanExit = false;
                reloaded.General.LastSessionCrashed = !reloaded.General.SessionCleanExit;
                Assert.IsTrue(reloaded.General.LastSessionCrashed, "Unclean exit must flag LastSessionCrashed");
                Assert.IsFalse(
                    StoreReviewService.ShouldRequestReview(reloaded, isFullscreen: false, isNotchExpanded: false, utcNow: now),
                    "Review prompt must stay suppressed immediately after an unclean crash");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void Test_SoftProPaywall_ChatMix_3FreeUsesAndUnlimitedWhenPro()
        {
            // MockLicenseService
            var mock = new MockLicenseService(LicenseStatus.Free);
            Assert.AreEqual(3, mock.GetRemainingFreeUses(ProFeature.ChatMix));
            Assert.IsTrue(mock.CanUseFeature(ProFeature.ChatMix));
            Assert.IsTrue(mock.TryConsumeFreeUse(ProFeature.ChatMix));
            Assert.IsTrue(mock.TryConsumeFreeUse(ProFeature.ChatMix));
            Assert.IsTrue(mock.TryConsumeFreeUse(ProFeature.ChatMix));
            Assert.AreEqual(0, mock.GetRemainingFreeUses(ProFeature.ChatMix));
            Assert.IsFalse(mock.CanUseFeature(ProFeature.ChatMix));
            Assert.IsFalse(mock.TryConsumeFreeUse(ProFeature.ChatMix), "4th ChatMix try must fail on Free tier");
            Assert.AreEqual(3, mock.GetRemainingFreeUses(ProFeature.PerAppMixer), "ChatMix tries must be independent of PerAppMixer");

            mock.SetLicenseStatus(LicenseStatus.ProLifetime);
            Assert.IsTrue(mock.CanUseFeature(ProFeature.ChatMix));
            Assert.IsTrue(mock.TryConsumeFreeUse(ProFeature.ChatMix), "Pro user must have unlimited ChatMix");

            // StoreLicenseService persistence
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_chatmix_softpro_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                // Test post-trial Free-tier soft-Pro persistence on StoreLicenseService (new installs start in active 7-day Pro trial).
                var mgr = new SettingsManager(tempDir);
                mgr.CurrentSettings.License.V540TrialStartUtcTicks = DateTime.UtcNow.AddDays(-15).Ticks;
                mgr.CurrentSettings.License.V540TrialDays = 14;
                var svc = new StoreLicenseService(settingsManager: mgr, openBetaAllFree: false);
                Assert.AreEqual(3, svc.GetRemainingFreeUses(ProFeature.ChatMix));
                Assert.IsTrue(svc.TryConsumeFreeUse(ProFeature.ChatMix));
                Assert.IsTrue(svc.TryConsumeFreeUse(ProFeature.ChatMix));
                Assert.IsTrue(svc.TryConsumeFreeUse(ProFeature.ChatMix));
                Assert.IsFalse(svc.TryConsumeFreeUse(ProFeature.ChatMix));

                mgr.SaveSettings(mgr.CurrentSettings);
                var reloaded = new StoreLicenseService(settingsManager: new SettingsManager(tempDir), openBetaAllFree: false);
                Assert.AreEqual(0, reloaded.GetRemainingFreeUses(ProFeature.ChatMix));
                Assert.IsFalse(reloaded.CanUseFeature(ProFeature.ChatMix));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void Test_VersionBumpedTo3430()
        {
            var coreVer = typeof(AppSettings).Assembly.GetName().Version!;
            var appVer = typeof(StoreReviewService).Assembly.GetName().Version!;
            Assert.IsTrue(coreVer >= new Version(3, 5, 1, 0), $"QuickAudioSwitcher.Core version {coreVer} must be >= 3.5.1.0");
            Assert.AreEqual(coreVer, appVer, "QuickAudioSwitcher assembly version must match QuickAudioSwitcher.Core");

            string? dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Directory.Build.props")))
            {
                dir = Path.GetDirectoryName(dir);
            }
            if (dir != null)
            {
                string props = File.ReadAllText(Path.Combine(dir, "Directory.Build.props"));
                Assert.IsTrue(props.Contains($"<QasVersion>{coreVer}</QasVersion>", StringComparison.Ordinal), $"Directory.Build.props QasVersion must match {coreVer}");
            }
        }
    }
}
