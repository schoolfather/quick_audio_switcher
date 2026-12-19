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
using QuickAudioSwitcher.Tests.Mocks;
using QuickAudioSwitcher.ViewModels;
using QuickAudioSwitcher.Views;

namespace QuickAudioSwitcher.Tests.Suites
{
    public sealed class V4Milestone2Tests : ITestSuite
    {
        public string Name => "V4Milestone2";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("Test_M2_Ledger_SelectiveRestore_RespectsManualUserEdit", Test_M2_Ledger_SelectiveRestore_RespectsManualUserEdit);
            registry.Add("Test_M2_Ledger_ReleaseBlocker_NoSpeakerBlastAfterHeadphoneUnplug", Test_M2_Ledger_ReleaseBlocker_NoSpeakerBlastAfterHeadphoneUnplug);
            registry.Add("Test_M2_Ledger_ReleaseBlocker_NeverUnmutesPreviouslyMutedMic", Test_M2_Ledger_ReleaseBlocker_NeverUnmutesPreviouslyMutedMic);
            registry.Add("Test_M2_Ledger_OverlappingCalls_WaitsUntilLastCallEnds", Test_M2_Ledger_OverlappingCalls_WaitsUntilLastCallEnds);
            registry.Add("Test_M2_Ledger_CrashJournal_PersistsAndReloads", Test_M2_Ledger_CrashJournal_PersistsAndReloads);
            registry.Add("Test_M2_SmartGameModeDetector_ExcludesLaunchers_ActivatesForRealGames", Test_M2_SmartGameModeDetector_ExcludesLaunchers_ActivatesForRealGames);
            registry.Add("Test_M2_ProfileRuleIntegrity_RealDataSummary_AndSafeDelete", Test_M2_ProfileRuleIntegrity_RealDataSummary_AndSafeDelete);
            registry.Add("Test_M2_AutoSwitchRuleEngine_ExecutionLog_PriorityTieBreak_AndZaloTemplate", Test_M2_AutoSwitchRuleEngine_ExecutionLog_PriorityTieBreak_AndZaloTemplate);
            registry.Add("Test_Audit_AutoSwitchRuleEngine_PauseRules_NoDeadlock_AndDisposeUnsubscribesLicense", Test_Audit_AutoSwitchRuleEngine_PauseRules_NoDeadlock_AndDisposeUnsubscribesLicense);
            registry.Add("Test_Audit_AudioDeviceService_GetDeviceFormatAsync_CompletesCleanlyOnDispose", Test_Audit_AudioDeviceService_GetDeviceFormatAsync_CompletesCleanlyOnDispose);
            registry.Add("Test_Audit_GlobalHotkeyService_InterfaceExposesV5HotkeysAndGuards", Test_Audit_GlobalHotkeyService_InterfaceExposesV5HotkeysAndGuards);
            registry.Add("Test_Audit_GlobalHotkeyService_InitialStatusesIncludeV5AndRespectProEntitlement", Test_Audit_GlobalHotkeyService_InitialStatusesIncludeV5AndRespectProEntitlement);
            registry.Add("Test_Audit_HotKeyRecorderControl_RefCountedRecordingState", Test_Audit_HotKeyRecorderControl_RefCountedRecordingState);
        }

        private void Test_M2_Ledger_SelectiveRestore_RespectsManualUserEdit()
        {
            var ledger = new SessionOwnershipLedger();
            ledger.RecordMutation("game-1", "rule-cs2", MutationTargetKind.SessionVolume, "spotify", "0.80", "0.20");
            ledger.RecordMutation("game-1", "rule-cs2", MutationTargetKind.SessionVolume, "discord", "0.60", "0.90");

            // User manually adjusted spotify to 0.55 mid-game, while discord stayed at 0.90
            var decisions = ledger.EndSessionAndEvaluateRestore("game-1", m =>
                m.TargetId == "spotify" ? "0.55" : "0.90");

            var spotifyDec = decisions.First(d => d.Mutation.TargetId == "spotify");
            var discordDec = decisions.First(d => d.Mutation.TargetId == "discord");

            Assert.IsFalse(spotifyDec.ShouldRestore, "User manual edit must NOT be overwritten on exit");
            Assert.AreEqual("user_manually_changed", spotifyDec.Reason);
            Assert.IsTrue(discordDec.ShouldRestore, "Unmodified QAS-owned value must be restored");
        }

        private void Test_M2_Ledger_ReleaseBlocker_NoSpeakerBlastAfterHeadphoneUnplug()
        {
            var ledger = new SessionOwnershipLedger();
            ledger.RecordMutation("call-zalo", "rule-call", MutationTargetKind.MediaPlayback, "spotify", "Playing", "Paused");

            // Headphones unplugged mid-call -> must NEVER auto-resume media through external speakers
            ledger.NotifyOutputDisconnected();

            var decisions = ledger.EndSessionAndEvaluateRestore("call-zalo", _ => "Paused");
            Assert.AreEqual(1, decisions.Count);
            Assert.IsFalse(decisions[0].ShouldRestore, "Release Blocker #4: must NOT auto-resume media after headphone unplug");
            Assert.AreEqual("blocked_output_disconnected", decisions[0].Reason);
        }

        private void Test_M2_Ledger_ReleaseBlocker_NeverUnmutesPreviouslyMutedMic()
        {
            var ledger = new SessionOwnershipLedger();
            ledger.RecordMutation("call-1", "rule-meet", MutationTargetKind.MicMute, "default-mic", "Muted", "Muted");

            var decisions = ledger.EndSessionAndEvaluateRestore("call-1", _ => "Muted");
            Assert.AreEqual(1, decisions.Count);
            Assert.IsFalse(decisions[0].ShouldRestore, "Release Blocker #3: must never unmute a mic that was muted before the session");
            Assert.AreEqual("keep_mic_muted", decisions[0].Reason);
        }

        private void Test_M2_Ledger_OverlappingCalls_WaitsUntilLastCallEnds()
        {
            var ledger = new SessionOwnershipLedger();
            ledger.RecordMutation("call-teams", "rule-call", MutationTargetKind.MediaPlayback, "spotify", "Playing", "Paused");
            ledger.RecordMutation("call-zalo", "rule-call", MutationTargetKind.MediaPlayback, "spotify", "Playing", "Paused");

            // First call ends while second call is still active -> defer restore
            var firstEnd = ledger.EndSessionAndEvaluateRestore("call-teams", _ => "Paused");
            Assert.IsFalse(firstEnd[0].ShouldRestore, "Must wait while overlapping second call is still active");
            Assert.AreEqual("deferred_overlapping_session", firstEnd[0].Reason);

            // Second call ends -> now safe to restore
            var secondEnd = ledger.EndSessionAndEvaluateRestore("call-zalo", _ => "Paused");
            Assert.IsTrue(secondEnd[0].ShouldRestore, "Must restore once final overlapping call ends");
        }

        private void Test_M2_Ledger_CrashJournal_PersistsAndReloads()
        {
            string tmp = Path.Combine(Path.GetTempPath(), $"qas_ledger_{Guid.NewGuid():N}.json");
            try
            {
                var writer = new SessionOwnershipLedger(tmp);
                writer.RecordMutation("sess-crash", "rule-game", MutationTargetKind.SessionVolume, "cs2", "0.70", "0.10", processId: 4242);
                Assert.IsTrue(File.Exists(tmp), "Ledger journal must be written atomically");

                var reloaded = new SessionOwnershipLedger(tmp);
                var snap = reloaded.Snapshot();
                Assert.AreEqual(1, snap.Count);
                Assert.AreEqual("cs2", snap[0].TargetId);
                Assert.AreEqual("0.70", snap[0].BeforeValue);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        private void Test_M2_SmartGameModeDetector_ExcludesLaunchers_ActivatesForRealGames()
        {
            var detector = new SmartGameModeDetector(["cs2.exe", "valorant"]);
            int events = 0;
            detector.GameModeChanged += (_, _) => events++;

            // Game launchers must NEVER trigger Game Mode even if fullscreen
            Assert.IsFalse(detector.Evaluate("Steam.exe", isExclusiveFullscreen: true));
            Assert.IsFalse(detector.Evaluate("RiotClientUx.exe", isExclusiveFullscreen: true));
            Assert.IsFalse(detector.Evaluate("Battle.net.exe", isExclusiveFullscreen: true));
            Assert.IsFalse(detector.Evaluate("EpicGamesLauncher.exe", isExclusiveFullscreen: false));
            Assert.AreEqual(0, events);

            // Real game triggers Game Mode
            Assert.IsTrue(detector.Evaluate("cs2.exe", isExclusiveFullscreen: false));
            Assert.AreEqual(1, events);
            Assert.AreEqual("cs2", detector.ActiveGameProcess);

            // Returning to desktop disables Game Mode
            Assert.IsFalse(detector.Evaluate("explorer.exe", isExclusiveFullscreen: false));
            Assert.AreEqual(2, events);
        }

        private void Test_M2_ProfileRuleIntegrity_RealDataSummary_AndSafeDelete()
        {
            var spk = new AudioDeviceInfo("dev-spk", "Speakers", "Desk Speakers", EDataFlow.eRender, DeviceState.Active, true, true, 0.7f, false, false, null, null);
            var mic = new AudioDeviceInfo("dev-mic", "Mic", "USB Mic", EDataFlow.eCapture, DeviceState.Active, true, true, 0.8f, false, false, null, null);

            var p1 = new AudioProfile { Id = "p-study", Name = "Study", RenderDeviceId = "", CaptureDeviceId = "missing-mic" };
            var p2 = new AudioProfile { Id = "p-default", Name = "Default", RenderDeviceId = "dev-spk", CaptureDeviceId = "dev-mic" };

            var summary = ProfileRuleIntegrity.BuildRealDataSummary(p1, [spk, mic], spk, mic);
            Assert.IsTrue(summary.FollowsWindowsOutput);
            Assert.AreEqual("Desk Speakers", summary.OutputDisplay, "Follow-Windows profile must display live Windows device name");
            Assert.IsTrue(summary.MissingDeviceIds.Contains("missing-mic"), "Missing device must be surfaced before activation");

            var profiles = new List<AudioProfile> { p1, p2 };
            var rule = AutoSwitchRuleEngine.CreateZaloCallTemplate("p-study");
            var rules = new List<AutoSwitchRule> { rule };

            var impact = ProfileRuleIntegrity.AnalyzeDeleteImpact("p-study", rules);
            Assert.IsTrue(impact.HasReferences);
            Assert.AreEqual(1, impact.ReferencingRules.Count);

            // Safe delete with replacement rebinds rule cleanly
            Assert.IsTrue(ProfileRuleIntegrity.DeleteProfileSafely("p-study", profiles, rules, replacementProfileId: "p-default"));
            Assert.AreEqual("p-default", rule.Actions.ApplyProfileId);
            Assert.IsTrue(rule.Enabled);

            // Safe delete without replacement disables referencing rule
            Assert.IsTrue(ProfileRuleIntegrity.DeleteProfileSafely("p-default", profiles, rules, replacementProfileId: null));
            Assert.IsFalse(rule.Enabled, "Deleting referenced profile without replacement must disable the rule");
        }

        private void Test_M2_AutoSwitchRuleEngine_ExecutionLog_PriorityTieBreak_AndZaloTemplate()
        {
            var proLicense = new MockLicenseService(LicenseStatus.ProLifetime);
            var pA = new AudioProfile { Id = "p-a", Name = "A" };
            var pB = new AudioProfile { Id = "p-b", Name = "B" };
            var pm = new ProfileManager(initialProfiles: [pA, pB]);

            var lowPrio = new AutoSwitchRule { Id = "r-low", Name = "Low", Enabled = true, Priority = 5, ProcessName = "zalo.exe", TargetProfileId = "p-a" };
            var highPrio = new AutoSwitchRule { Id = "r-high", Name = "High", Enabled = true, Priority = 1, ProcessName = "zalo.exe", TargetProfileId = "p-b" };

            using var engine = new AutoSwitchRuleEngine(pm, initialRules: [lowPrio, highPrio], licenseService: proLicense);
            engine.Start();
            engine.SimulateProcessLaunch("zalo.exe");

            var matched = engine.PreviewAllMatchedRules();
            Assert.AreEqual(2, matched.Count);
            Assert.AreEqual("r-high", matched[0].RuleId, "Higher-priority rule (lower Priority number) must win tie-break");

            engine.RecordExecutionDecision(matched[0]);
            var log = engine.GetExecutionLog();
            Assert.AreEqual(1, log.Count);
            Assert.AreEqual("r-high", log[0].RuleId);

            var tpl = AutoSwitchRuleEngine.CreateZaloCallTemplate("p-a");
            Assert.IsTrue(tpl.Triggers.ProcessNames.Contains("Zalo"));
            Assert.IsTrue(tpl.Triggers.TriggerOnMicActive);
        }

        private void Test_Audit_AutoSwitchRuleEngine_PauseRules_NoDeadlock_AndDisposeUnsubscribesLicense()
        {
            var proLicense = new MockLicenseService(LicenseStatus.ProLifetime);
            var pm = new ProfileManager(initialProfiles: [new AudioProfile { Id = "p-a", Name = "A" }]);
            var engine = new AutoSwitchRuleEngine(pm, licenseService: proLicense);

            bool callbackObservedPaused = false;
            engine.ActiveRuleChanged += (_, _) =>
            {
                // Cross-thread read of RulesPaused would deadlock if ActiveRuleChanged fired inside lock (_lock)
                var task = System.Threading.Tasks.Task.Run(() => engine.RulesPaused);
                Assert.IsTrue(task.Wait(TimeSpan.FromSeconds(2)), "ActiveRuleChanged must not fire while holding internal lock");
                callbackObservedPaused = task.Result;
            };

            engine.PauseRules(TimeSpan.FromMinutes(5));
            Assert.IsTrue(callbackObservedPaused, "Subscriber must observe RulesPaused == true without deadlock");

            engine.Dispose();
            // Firing LicenseChanged after Dispose must not throw or re-evaluate disposed engine
            proLicense.SetLicenseStatus(LicenseStatus.Free);
            proLicense.SetLicenseStatus(LicenseStatus.ProLifetime);
        }

        private void Test_Audit_AudioDeviceService_GetDeviceFormatAsync_CompletesCleanlyOnDispose()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_Audit_DevFmt_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var sm = new SettingsManager(tempDir);
                var svc = new AudioDeviceService(sm);
                // Enqueue a format lookup and immediately dispose; task must complete cleanly instead of hanging forever.
                var lookupTask = svc.GetDeviceFormatAsync("non-existent-device-id-for-dispose-test");
                svc.Dispose();
                bool completed = lookupTask.Wait(TimeSpan.FromSeconds(3));
                Assert.IsTrue(completed, "GetDeviceFormatAsync must never hang when AudioDeviceService is disposed or channel drops item");
                Assert.IsTrue(lookupTask.Result == null, "Disposed/missing device format lookup should return null");
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_Audit_GlobalHotkeyService_InterfaceExposesV5HotkeysAndGuards()
        {
            IGlobalHotkeyService svc = new GlobalHotkeyService(new HotkeysSettings());
            try
            {
                int cycleFav = 0, masterMute = 0, media = 0, gameChat = 0;
                using var allFired = new System.Threading.CountdownEvent(4);
                svc.CycleFavoritePlaybackShortcutTriggered += (_, _) => { System.Threading.Interlocked.Increment(ref cycleFav); allFired.Signal(); };
                svc.MasterMuteShortcutTriggered += (_, _) => { System.Threading.Interlocked.Increment(ref masterMute); allFired.Signal(); };
                svc.ToggleSelectedMediaShortcutTriggered += (_, _) => { System.Threading.Interlocked.Increment(ref media); allFired.Signal(); };
                svc.GameChatPriorityShortcutTriggered += (_, _) => { System.Threading.Interlocked.Increment(ref gameChat); allFired.Signal(); };

                svc.TriggerHotkey(GlobalHotkeyService.HOTKEY_CYCLE_FAV_PLAYBACK_ID);
                svc.TriggerHotkey(GlobalHotkeyService.HOTKEY_MASTER_MUTE_ID);
                svc.TriggerHotkey(GlobalHotkeyService.HOTKEY_SELECTED_MEDIA_ID);
                svc.TriggerHotkey(GlobalHotkeyService.HOTKEY_GAME_CHAT_ID);

                Assert.IsTrue(allFired.Wait(TimeSpan.FromSeconds(2)), "All active v5 hotkeys must dispatch within 2s through IGlobalHotkeyService");
                Assert.AreEqual(1, cycleFav, "CycleFavoritePlayback hotkey must fire through IGlobalHotkeyService");
                Assert.AreEqual(1, masterMute, "MasterMute hotkey must fire through IGlobalHotkeyService");
                Assert.AreEqual(1, media, "ToggleSelectedMedia hotkey must fire through IGlobalHotkeyService");
                Assert.AreEqual(1, gameChat, "GameChatPriority hotkey must fire through IGlobalHotkeyService");

                // Recording suspension must suppress hotkey dispatch
                svc.IsRecordingSuspended = true;
                svc.TriggerHotkey(GlobalHotkeyService.HOTKEY_MASTER_MUTE_ID);
                System.Threading.Thread.Sleep(50);
                Assert.AreEqual(1, masterMute, "Suspended hotkey service must ignore hotkey triggers during recording");
                svc.IsRecordingSuspended = false;

                svc.IsProEntitled = false;
                Assert.IsFalse(svc.IsProEntitled);
            }
            finally
            {
                svc.Dispose();
            }
        }

        private void Test_Audit_GlobalHotkeyService_InitialStatusesIncludeV5AndRespectProEntitlement()
        {
            var settings = new HotkeysSettings
            {
                ToggleMasterMute = new HotkeyBinding(["Ctrl", "Alt"], "U", true),
                GameChatPriority = new HotkeyBinding(["Ctrl", "Alt"], "G", true)
            };

            using var svc = new GlobalHotkeyService(settings);
            Assert.IsTrue(svc.HotkeyDetails.ContainsKey(GlobalHotkeyService.HOTKEY_NAME_FLYOUT), "Initial HotkeyDetails must include OpenFlyout");
            Assert.IsTrue(svc.HotkeyDetails.ContainsKey(GlobalHotkeyService.HOTKEY_NAME_CYCLE_FAV_PLAYBACK), "Initial HotkeyDetails must include CycleFavoritePlayback");
            Assert.IsTrue(svc.HotkeyDetails.ContainsKey(GlobalHotkeyService.HOTKEY_NAME_MASTER_MUTE), "Initial HotkeyDetails must include MasterMute");
            Assert.IsTrue(svc.HotkeyDetails.ContainsKey(GlobalHotkeyService.HOTKEY_NAME_SELECTED_MEDIA), "Initial HotkeyDetails must include ToggleSelectedMedia");
            Assert.IsTrue(svc.HotkeyDetails.ContainsKey(GlobalHotkeyService.HOTKEY_NAME_GAME_CHAT), "Pro-entitled initial statuses must include GameChatPriority");

            svc.IsProEntitled = false;
            svc.Rebind(settings);
            Assert.IsFalse(svc.HotkeyDetails.ContainsKey(GlobalHotkeyService.HOTKEY_NAME_GAME_CHAT), "Free tier Rebind must omit Pro-only GameChatPriority from HotkeyDetails");
        }

        private void Test_Audit_HotKeyRecorderControl_RefCountedRecordingState()
        {
            Exception? staError = null;
            var t = new System.Threading.Thread(() =>
            {
                try
                {
                    var transitions = new List<bool>();
                    Action<bool> handler = state => transitions.Add(state);
                    QuickAudioSwitcher.Views.Controls.HotKeyRecorderControl.AnyRecordingStateChanged += handler;
                    try
                    {
                        var recA = new QuickAudioSwitcher.Views.Controls.HotKeyRecorderControl();
                        var recB = new QuickAudioSwitcher.Views.Controls.HotKeyRecorderControl();

                        recA.StartRecording();
                        Assert.IsTrue(QuickAudioSwitcher.Views.Controls.HotKeyRecorderControl.IsAnyRecording, "Recording A must mark aggregate recording active");
                        Assert.AreEqual(1, transitions.Count);
                        Assert.IsTrue(transitions[0]);

                        // Focus moves from A to B: B starts recording, then A stops recording
                        recB.StartRecording();
                        recA.CancelRecording();
                        Assert.IsTrue(QuickAudioSwitcher.Views.Controls.HotKeyRecorderControl.IsAnyRecording, "Stopping A while B is still recording must keep global hotkeys suspended");
                        Assert.AreEqual(1, transitions.Count, "Must not emit spurious false transition while B is still recording");

                        recB.CancelRecording();
                        Assert.IsFalse(QuickAudioSwitcher.Views.Controls.HotKeyRecorderControl.IsAnyRecording, "Stopping last recorder B must resume global hotkeys");
                        Assert.AreEqual(2, transitions.Count);
                        Assert.IsFalse(transitions[1]);
                    }
                    finally
                    {
                        QuickAudioSwitcher.Views.Controls.HotKeyRecorderControl.AnyRecordingStateChanged -= handler;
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
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
            t.Join();

            if (staError != null) throw new Exception("HotKeyRecorderControl STA audit test failed: " + staError.Message, staError);
        }
    }
}
