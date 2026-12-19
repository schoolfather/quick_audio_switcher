using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Tests.Harness;
using QuickAudioSwitcher.Tests.Mocks;

namespace QuickAudioSwitcher.Tests.Suites
{
    public sealed class V4Milestone1Tests : ITestSuite
    {
        public string Name => "V4Milestone1";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("Test_V4_Migration3B_SnapshotsVisuals_PreservesData_AndRevertsCleanly", Test_V4_Migration3B_SnapshotsVisuals_PreservesData_AndRevertsCleanly);
            registry.Add("Test_V4_ExportSanitizedJson_StripsToken_AndPreviewImportDiff", Test_V4_ExportSanitizedJson_StripsToken_AndPreviewImportDiff);
            registry.Add("Test_V4_ResetFloatingUiOnly_PreservesHotkeysAndRules", Test_V4_ResetFloatingUiOnly_PreservesHotkeysAndRules);
            registry.Add("Test_V4_ChatMix_TwoSessionPicker_Game70Voice50_RejectsDuplicate", Test_V4_ChatMix_TwoSessionPicker_Game70Voice50_RejectsDuplicate);
            registry.Add("Test_V4_SettingsSearchIndex_BilingualSynonyms", Test_V4_SettingsSearchIndex_BilingualSynonyms);
            registry.Add("Test_V4_GlobalHotkey_SuspendsDuringRecording_AndSkipsLockedPro", Test_V4_GlobalHotkey_SuspendsDuringRecording_AndSkipsLockedPro);
            registry.Add("Test_V4_PresentationPrivacyController_TogglesCleanly", Test_V4_PresentationPrivacyController_TogglesCleanly);
            registry.Add("Test_V406_RuleEngine_Ledger_SelectiveRestore_AndNeverUnmutesUserMutedMic", Test_V406_RuleEngine_Ledger_SelectiveRestore_AndNeverUnmutesUserMutedMic);
            registry.Add("Test_V406_CallAutopilot_Ledger_BlocksResumeAfterHeadsetUnplug", Test_V406_CallAutopilot_Ledger_BlocksResumeAfterHeadsetUnplug);
            registry.Add("Test_V406_Ledger_StartupCrashJournalRecovery_RestoresOwnedOnlyAndNeverUnmutesMic", Test_V406_Ledger_StartupCrashJournalRecovery_RestoresOwnedOnlyAndNeverUnmutesMic);
            registry.Add("Test_V406_PresentationPrivacyController_SyncFromSettings_NotifiesSubscribers", Test_V406_PresentationPrivacyController_SyncFromSettings_NotifiesSubscribers);
            registry.Add("Test_V406_AudioWorkspaceStateStore_IncrementalUpdatesWithoutRedundantCom", Test_V406_AudioWorkspaceStateStore_IncrementalUpdatesWithoutRedundantCom);
            registry.Add("Test_V406_SmartGameModeDetector_AndForegroundWatcher_SameProcessAltEnterFullscreen", Test_V406_SmartGameModeDetector_AndForegroundWatcher_SameProcessAltEnterFullscreen);
        }

        private void Test_V4_Migration3B_SnapshotsVisuals_PreservesData_AndRevertsCleanly()
        {
            var settings = new AppSettings
            {
                SchemaVersion = 4,
                General = new GeneralSettings { Theme = "Light", IsFlyoutCompactMode = true },
                DynamicIsland = new DynamicIslandSettings
                {
                    Enabled = false,
                    VisualStyle = "minimal",
                    CalendarNotes = new Dictionary<string, string> { ["2026-12-04"] = "DSA Review" }
                },
                Osd = new OsdSettings { Enabled = true },
                Devices = new DevicesSettings { MicLockLevelPercent = 77 },
                Profiles = [new AudioProfile { Id = "prof-work", Name = "Work" }]
            };
            settings.Hotkeys.IslandQuickSwitch = new HotkeyBinding(["Ctrl", "Alt"], "A", true);

            bool changed = SettingsMigrator.Migrate(settings);
            Assert.IsTrue(changed, "Migration v4 -> v5 must report changed");
            Assert.AreEqual(5, settings.SchemaVersion);
            Assert.AreEqual("GraphiteMint", settings.General.GlassPreset);
            Assert.IsTrue(settings.VisualMigration.HasAppliedV4GlassOnce);
            Assert.NotNull(settings.VisualMigration.PreV4Snapshot);
            Assert.AreEqual(1, settings.DynamicIsland.CalendarTasks.Count, "Legacy CalendarNotes migrated to CalendarTasks");
            Assert.AreEqual("A", settings.Hotkeys.CycleFavoriteOutputDevices.Key, "Dual legacy playback hotkey preserved");

            // Second run must be idempotent
            Assert.IsFalse(SettingsMigrator.Migrate(settings), "Second migration must be idempotent");

            // Revert UI (3B) restores pre-v4 visual snapshot without touching mic level or profiles
            bool reverted = SettingsMigrator.RevertVisualUpgrade3B(settings);
            Assert.IsTrue(reverted);
            Assert.IsTrue(settings.VisualMigration.RevertedToClassic);
            Assert.AreEqual("Light", settings.General.Theme);
            Assert.AreEqual("minimal", settings.DynamicIsland.VisualStyle);
            Assert.IsTrue(settings.General.IsFlyoutCompactMode);
            Assert.AreEqual(77, settings.Devices.MicLockLevelPercent, "Revert UI must not alter mic settings");
            Assert.AreEqual("prof-work", settings.Profiles[0].Id, "Revert UI must not alter profiles");
        }

        private void Test_V4_ExportSanitizedJson_StripsToken_AndPreviewImportDiff()
        {
            var current = new AppSettings { LocalApiToken = "super_secret_token_xyz" };
            string exported = SettingsMigrator.ExportSanitizedJson(current);
            Assert.IsFalse(exported.Contains("super_secret_token_xyz", StringComparison.Ordinal), "Exported backup must NEVER contain LocalApiToken");

            var incoming = new AppSettings();
            incoming.Profiles.Add(new AudioProfile { Id = "p-missing", Name = "Studio", RenderDeviceId = "missing-headset-id" });
            var liveDevices = new List<AudioDeviceInfo>
            {
                new("live-spk", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active, true, true, 0.5f, false, false, null, null)
            };

            var diff = SettingsMigrator.PreviewImportDiff(current, incoming, liveDevices);
            Assert.IsTrue(diff.ChangedSections.Contains("Profiles"));
            Assert.IsTrue(diff.MissingDeviceIds.Contains("missing-headset-id"));
        }

        private void Test_V4_ResetFloatingUiOnly_PreservesHotkeysAndRules()
        {
            var s = new AppSettings();
            s.Hotkeys.ToggleGlobalMicMute = new HotkeyBinding(["Ctrl", "Shift"], "K", true);
            s.AutoSwitchRules.Add(new AutoSwitchRule { Id = "r1", Name = "Zalo Call" });
            s.General.GlassPreset = "TahoeLiquidGlass";
            s.General.IsFlyoutCompactMode = true;

            SettingsMigrator.ResetFloatingUiOnly(s);
            Assert.AreEqual("GraphiteMint", s.General.GlassPreset);
            Assert.IsFalse(s.General.IsFlyoutCompactMode);
            Assert.AreEqual("K", s.Hotkeys.ToggleGlobalMicMute.Key, "Scoped reset must keep Hotkeys intact");
            Assert.AreEqual(1, s.AutoSwitchRules.Count, "Scoped reset must keep Rules intact");
        }

        private void Test_V4_ChatMix_TwoSessionPicker_Game70Voice50_RejectsDuplicate()
        {
            var mockSessions = new MockAudioSessionService();
            mockSessions.AddSession("cs2", 1001, "cs2.exe", volume: 0.70f);
            mockSessions.AddSession("discord", 1002, "discord.exe", volume: 0.50f);
            mockSessions.AddSession("spotify", 1003, "spotify.exe", volume: 0.90f);

            using var engine = new ChatMixEngine(mockSessions);

            // Duplicate session rejected
            Assert.IsFalse(engine.SetSessionPair("discord", "discord"), "Same session on both sides must be rejected");

            // Auto-suggestion picks cs2 + discord
            var (g, v) = engine.SuggestSessionPair();
            Assert.AreEqual("cs2", g);
            Assert.AreEqual("discord", v);

            Assert.IsTrue(engine.SetSessionPair(g, v));
            engine.SetBalance(1.0f); // Full Voice

            var cs2 = mockSessions.GetActiveSessions().First(s => s.GroupKey == "cs2");
            var discord = mockSessions.GetActiveSessions().First(s => s.GroupKey == "discord");
            var spotify = mockSessions.GetActiveSessions().First(s => s.GroupKey == "spotify");

            Assert.AreApproximatelyEqual(0.0f, cs2.Volume, 1e-3f, "Game at 70% dragged to full Voice must drop to 0%");
            Assert.AreApproximatelyEqual(0.50f, discord.Volume, 1e-3f, "Voice at 50% must stay at 50%");
            Assert.AreApproximatelyEqual(0.90f, spotify.Volume, 1e-3f, "Unselected session must remain untouched");
        }

        private void Test_V4_SettingsSearchIndex_BilingualSynonyms()
        {
            var idx = SettingsSearchIndex.CreateDefault();
            Assert.IsTrue(idx.Search("mic").Any(r => r.Id == "mic_settings"));
            Assert.IsTrue(idx.Search("micro").Any(r => r.Id == "mic_settings"));
            Assert.IsTrue(idx.Search("micrô").Any(r => r.Id == "mic_settings"));
            Assert.IsTrue(idx.Search("tai nghe").Any(r => r.Id == "smart_guard"));
        }

        private void Test_V4_GlobalHotkey_SuspendsDuringRecording_AndSkipsLockedPro()
        {
            using var svc = new GlobalHotkeyService(new HotkeysSettings());
            int micCalls = 0;
            int gameChatCalls = 0;
            svc.MicMuteShortcutTriggered += (_, _) => micCalls++;
            svc.GameChatPriorityShortcutTriggered += (_, _) => gameChatCalls++;

            // While recording a new shortcut, Alt+M must NOT mute mic
            svc.IsRecordingSuspended = true;
            svc.TriggerHotkey(GlobalHotkeyService.HOTKEY_MIC_MUTE_ID);
            System.Threading.Thread.Sleep(40);
            Assert.AreEqual(0, micCalls, "Hotkeys must not execute while recording a new shortcut");

            // Locked Pro command must not fire when IsProEntitled == false
            svc.IsRecordingSuspended = false;
            svc.IsProEntitled = false;
            svc.TriggerHotkey(GlobalHotkeyService.HOTKEY_GAME_CHAT_ID);
            System.Threading.Thread.Sleep(40);
            Assert.AreEqual(0, gameChatCalls, "Pro-locked hotkey must not fire on Free");
        }

        private void Test_V4_PresentationPrivacyController_TogglesCleanly()
        {
            var s = new AppSettings();
            var ctrl = new PresentationPrivacyController(s);
            Assert.IsFalse(ctrl.IsActive);

            ctrl.ToggleNeutralPrivacy();
            Assert.IsTrue(ctrl.IsActive);
            Assert.IsTrue(ctrl.ShouldMaskIslandContent);
            Assert.AreEqual("NeutralPill", s.General.PresentationPrivacyMode);

            ctrl.SetState(PresentationPrivacyState.HideAllOverlays);
            Assert.IsTrue(ctrl.ShouldHideAllOverlays);

            ctrl.ToggleNeutralPrivacy();
            Assert.IsFalse(ctrl.IsActive);
        }

        private void Test_V406_RuleEngine_Ledger_SelectiveRestore_AndNeverUnmutesUserMutedMic()
        {
            var pro = new MockLicenseService(LicenseStatus.ProLifetime);
            var devices = new MockAudioDeviceService();
            devices.AddDevice(new AudioDeviceInfo("spk", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active, true, true, 0.70f, false, false, null, null));
            devices.AddDevice(new AudioDeviceInfo("headset", "Headset", "Headset", EDataFlow.eRender, DeviceState.Active, false, false, 0.60f, false, false, null, null));
            devices.AddDevice(new AudioDeviceInfo("mic", "USB Mic", "USB Mic", EDataFlow.eCapture, DeviceState.Active, true, true, 0.85f, true, false, null, null));

            var sessions = new MockAudioSessionService();
            sessions.AddSession("spotify", 2001, "spotify.exe", volume: 0.80f);

            var pDefault = new AudioProfile { Id = "p-default", Name = "Default", RenderDeviceId = "spk", CaptureDeviceId = "mic", ForceMicUnmute = true };
            var pMeeting = new AudioProfile { Id = "p-meet", Name = "Meeting", RenderDeviceId = "headset", CaptureDeviceId = "mic", ForceMicUnmute = true };
            var pm = new ProfileManager(deviceService: devices, sessionService: sessions, initialProfiles: [pDefault, pMeeting]);

            var ledger = new SessionOwnershipLedger();
            var rule = new AutoSwitchRule
            {
                Id = "rule-meet",
                Name = "Meeting Rule",
                Enabled = true,
                Priority = 1,
                ProcessName = "teams.exe",
                TargetProfileId = "p-meet",
                Actions = new RuleActions
                {
                    ApplyProfileId = "p-meet",
                    DuckOtherApps = [new AppDuckingSetting("spotify.exe", 20)],
                    MuteSystemSounds = false
                },
                RevertOnExit = new RuleRevert { Enabled = false, FallbackProfileId = "previous" }
            };

            using var engine = new AutoSwitchRuleEngine(
                pm,
                audioSessionService: sessions,
                initialRules: [rule],
                licenseService: pro,
                audioDeviceService: devices,
                ledger: ledger);
            engine.Start();

            // Trigger rule while mic is muted by user
            engine.SimulateProcessLaunch("teams.exe");
            Assert.AreEqual("headset", devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id, "Rule must switch output to headset");
            Assert.IsTrue(devices.GetActiveDevices(EDataFlow.eCapture).First(d => d.Id == "mic").IsMuted, "Release Blocker #3: automated rule must NEVER unmute a user-muted mic");

            // User manually overrides Spotify volume mid-meeting AND manually switches output back to speakers
            sessions.SetSessionVolume("spotify", 0.55f);
            devices.SetDefaultDevice("spk", ERole.eMultimedia);

            // Meeting ends -> selective restore must respect user's manual output choice and Spotify volume, and keep mic muted
            engine.SimulateProcessExit("teams.exe");
            Assert.AreEqual("spk", devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id, "User manual device switch must be preserved on rule exit");
            Assert.AreApproximatelyEqual(0.55f, sessions.GetActiveSessions().First(s => s.GroupKey == "spotify").Volume, 0.02f, "User manual Spotify volume must not be overwritten");
            Assert.IsTrue(devices.GetActiveDevices(EDataFlow.eCapture).First(d => d.Id == "mic").IsMuted, "Mic must remain muted after rule exit");
            Assert.AreEqual(0, ledger.ActiveSessionCount, "Ledger session must be cleanly closed on rule exit");
        }

        private void Test_V406_CallAutopilot_Ledger_BlocksResumeAfterHeadsetUnplug()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "QAS_V406_Autopilot_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var sm = new SettingsManager(tempDir);
                sm.CurrentSettings.Devices.AutoPauseMusicOnCall = true;
                sm.CurrentSettings.Devices.AutoResumeMusicAfterCall = true;

                var mic = new MockMicrophoneWatcher();
                var pro = new MockLicenseService(LicenseStatus.ProLifetime);
                var ledger = new SessionOwnershipLedger();

                bool playing = true;
                int pauseCalls = 0;
                int resumeCalls = 0;
                string? blockedReason = null;

                using var autopilot = new CallAutopilotService(
                    mic,
                    sm,
                    isMediaPlaying: () => playing,
                    pauseMediaAsync: () => { pauseCalls++; playing = false; return Task.CompletedTask; },
                    resumeMediaAsync: () => { resumeCalls++; playing = true; return Task.CompletedTask; },
                    licenseService: pro,
                    resumeCooldown: TimeSpan.Zero,
                    ledger: ledger);
                autopilot.ResumeBlocked += (_, reason) => blockedReason = reason;

                // Call starts -> pauses media & records ledger session
                autopilot.OnMicStateChanged(true);
                Assert.AreEqual(1, pauseCalls);
                Assert.AreEqual(1, ledger.ActiveSessionCount);

                // Headset unplugged mid-call -> ledger marks output disconnected
                ledger.NotifyOutputDisconnected();

                // Call ends -> Release Blocker #4: must NOT resume playback through external speakers
                autopilot.OnMicStateChanged(false);
                Assert.AreEqual(0, resumeCalls, "Must NOT auto-resume playback to speakers after headset unplug");
                Assert.AreEqual("blocked_output_disconnected", blockedReason);
                Assert.AreEqual(0, ledger.ActiveSessionCount);
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        private void Test_V406_Ledger_StartupCrashJournalRecovery_RestoresOwnedOnlyAndNeverUnmutesMic()
        {
            string journalPath = Path.Combine(Path.GetTempPath(), $"qas_v406_crash_{Guid.NewGuid():N}.json");
            try
            {
                // Simulate a previous crashed process leaving orphaned mutations on disk
                var crashedRun = new SessionOwnershipLedger(journalPath);
                crashedRun.RecordMutation("crash-1", "rule-game", MutationTargetKind.PlaybackDevice, "default-render", "spk", "headset");
                crashedRun.RecordMutation("crash-1", "rule-game", MutationTargetKind.SessionVolume, "spotify", "0.80", "0.20", processId: 5001);
                crashedRun.RecordMutation("crash-1", "rule-game", MutationTargetKind.SessionVolume, "chrome", "0.90", "0.20", processId: 5002);
                crashedRun.RecordMutation("crash-1", "rule-game", MutationTargetKind.MicMute, "mic-1", "Muted", "Muted");
                crashedRun.RecordMutation("crash-1", "rule-call", MutationTargetKind.MediaPlayback, "media-playback", "Playing", "Paused");

                // Next startup loads the journal and inspects live audio state
                var devices = new MockAudioDeviceService();
                devices.AddDevice(new AudioDeviceInfo("spk", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active, false, false, 0.70f, false, false, null, null));
                devices.AddDevice(new AudioDeviceInfo("headset", "Headset", "Headset", EDataFlow.eRender, DeviceState.Active, true, true, 0.60f, false, false, null, null));
                devices.AddDevice(new AudioDeviceInfo("mic-1", "Mic", "Mic", EDataFlow.eCapture, DeviceState.Active, true, true, 0.80f, true, false, null, null));

                var sessions = new MockAudioSessionService();
                sessions.AddSession("spotify", 5001, "spotify.exe", volume: 0.20f); // still at QAS-applied value -> restore to 0.80
                sessions.AddSession("chrome", 5002, "chrome.exe", volume: 0.65f);   // manually changed by user -> keep 0.65

                var recoveredLedger = new SessionOwnershipLedger(journalPath);
                Assert.IsTrue(recoveredLedger.HasOrphanedMutations, "Reloaded journal must detect orphaned mutations");

                var decisions = recoveredLedger.RecoverOrphanedSessions(devices, sessions);
                Assert.AreEqual(5, decisions.Count);
                Assert.AreEqual("spk", devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id, "Owned playback device must be restored on crash recovery");
                Assert.AreApproximatelyEqual(0.80f, sessions.GetActiveSessions().First(s => s.GroupKey == "spotify").Volume, 0.02f, "Unmodified ducked session must be restored");
                Assert.AreApproximatelyEqual(0.65f, sessions.GetActiveSessions().First(s => s.GroupKey == "chrome").Volume, 0.02f, "User-edited session must not be overwritten");
                Assert.IsTrue(devices.GetActiveDevices(EDataFlow.eCapture).First(d => d.Id == "mic-1").IsMuted, "Crash recovery must never unmute a muted mic");
                Assert.IsFalse(decisions.First(d => d.Mutation.TargetKind == MutationTargetKind.MediaPlayback).ShouldRestore, "Crash recovery must never auto-resume media");
                Assert.IsFalse(File.Exists(journalPath), "Journal file must be removed after recovery completes");
            }
            finally
            {
                try { if (File.Exists(journalPath)) File.Delete(journalPath); } catch { }
            }
        }

        private void Test_V406_PresentationPrivacyController_SyncFromSettings_NotifiesSubscribers()
        {
            var settings = new AppSettings();
            var ctrl = new PresentationPrivacyController(settings);
            var observed = new List<bool>();
            ctrl.StateChanged += (_, state) => observed.Add(state != PresentationPrivacyState.Off);

            settings.General.PresentationPrivacyMode = "NeutralPill";
            ctrl.SyncFromSettings();
            Assert.IsTrue(ctrl.IsActive);
            Assert.AreEqual(1, observed.Count);
            Assert.IsTrue(observed[0]);

            // Idempotent when setting unchanged
            ctrl.SyncFromSettings();
            Assert.AreEqual(1, observed.Count);

            settings.General.PresentationPrivacyMode = "Off";
            ctrl.SyncFromSettings();
            Assert.IsFalse(ctrl.IsActive);
            Assert.AreEqual(2, observed.Count);
            Assert.IsFalse(observed[1]);
        }

        private void Test_V406_AudioWorkspaceStateStore_IncrementalUpdatesWithoutRedundantCom()
        {
            var devices = new CountingAudioDeviceService();
            devices.AddDevice(new AudioDeviceInfo("dev-out", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active, true, true, 0.50f, false, false, null, null));
            devices.AddDevice(new AudioDeviceInfo("dev-in", "Mic", "Mic", EDataFlow.eCapture, DeviceState.Active, true, true, 0.80f, false, false, null, null));

            var sessions = new CountingAudioSessionService();
            sessions.AddSession("spotify", 6001, "spotify.exe", volume: 0.70f);

            var profiles = new ProfileManager(initialProfiles: [new AudioProfile { Id = "p1", Name = "Work" }, new AudioProfile { Id = "p2", Name = "Gaming" }]);
            using var chatMix = new ChatMixEngine(sessions);
            var mic = new MockMicrophoneWatcher();

            using var store = new AudioWorkspaceStateStore(devices, sessions, profiles, chatMix, mic);
            int snapshots = 0;
            store.SnapshotChanged += (_, _) => snapshots++;

            int initialDeviceEnumCalls = devices.GetActiveDevicesCallCount;
            int initialSessionEnumCalls = sessions.GetActiveSessionsCallCount;

            // Fine-grained updates must update snapshot in-memory WITHOUT re-enumerating devices or sessions
            devices.SetMasterVolume("dev-out", 0.35f);
            sessions.SetSessionVolume("spotify", 0.45f);
            profiles.ActivateProfile("p2");
            mic.SimulateActiveProcessesChanged(["discord.exe"]);

            Assert.AreEqual(initialDeviceEnumCalls, devices.GetActiveDevicesCallCount, "Fine-grained events must not trigger redundant COM device enumeration");
            Assert.AreEqual(initialSessionEnumCalls, sessions.GetActiveSessionsCallCount, "Fine-grained events must not trigger redundant COM session enumeration");
            Assert.AreApproximatelyEqual(0.35f, store.Current.DefaultOutput!.MasterVolume, 0.01f);
            Assert.AreApproximatelyEqual(0.45f, store.Current.Sessions.First(s => s.GroupKey == "spotify").Volume, 0.01f);
            Assert.AreEqual("p2", store.Current.ActiveProfile?.Id);
            Assert.IsTrue(store.Current.MicInUse);
            Assert.IsTrue(snapshots >= 4, "Each state transition must emit a snapshot update");
        }

        private void Test_V406_SmartGameModeDetector_AndForegroundWatcher_SameProcessAltEnterFullscreen()
        {
            using var watcher = new ForegroundWatcher(locationDebounceMs: 40);
            var detector = new SmartGameModeDetector();
            var transitions = new List<bool>();
            detector.GameModeChanged += (_, active) => transitions.Add(active);

            bool exclusiveFullscreen = false;
            using var locationSignal = new ManualResetEventSlim(false);
            watcher.ForegroundWindowLocationChanged += (_, fg) =>
            {
                detector.EvaluateLocationChange(fg.ProcessName, exclusiveFullscreen);
                locationSignal.Set();
            };

            // Same unlisted game starts in windowed mode -> Game Mode off
            nint gameHwnd = new(0x12345);
            watcher.SetTrackedForegroundForTest(gameHwnd, 7777, "eldenring.exe");
            Assert.IsFalse(detector.Evaluate("eldenring.exe", isExclusiveFullscreen: false));

            // Non-foreground HWND or child object location changes must be ignored
            Assert.IsFalse(watcher.HandleLocationChangeEvent(new nint(0x99999), 0, 0), "Background window location change must be ignored");
            Assert.IsFalse(watcher.HandleLocationChangeEvent(gameHwnd, -4, 0), "Non-OBJID_WINDOW location change must be ignored");

            // Alt+Enter to exclusive fullscreen bursts multiple EVENT_OBJECT_LOCATIONCHANGE events -> debounced into single transition
            exclusiveFullscreen = true;
            Assert.IsTrue(watcher.HandleLocationChangeEvent(gameHwnd, 0, 0));
            Assert.IsTrue(watcher.HandleLocationChangeEvent(gameHwnd, 0, 0));
            Assert.IsTrue(locationSignal.Wait(TimeSpan.FromSeconds(2)), "Debounced location change must fire for foreground window");
            Assert.IsTrue(detector.IsGameModeActive, "Same-process Alt+Enter into exclusive fullscreen must activate Game Mode");
            Assert.AreEqual("eldenring", detector.ActiveGameProcess);

            // Alt+Enter back to windowed mode -> deactivates Game Mode
            locationSignal.Reset();
            exclusiveFullscreen = false;
            Assert.IsTrue(watcher.HandleLocationChangeEvent(gameHwnd, 0, 0));
            Assert.IsTrue(locationSignal.Wait(TimeSpan.FromSeconds(2)), "Second debounced location change must fire");
            Assert.IsFalse(detector.IsGameModeActive, "Returning to windowed mode must deactivate Game Mode");
            Assert.AreEqual(2, transitions.Count);
            Assert.IsTrue(transitions[0]);
            Assert.IsFalse(transitions[1]);
        }

        private sealed class CountingAudioDeviceService : IAudioDeviceService
        {
            private readonly MockAudioDeviceService _inner = new();
            public int GetActiveDevicesCallCount { get; private set; }

            public event EventHandler? DevicesChanged
            {
                add => _inner.DevicesChanged += value;
                remove => _inner.DevicesChanged -= value;
            }
            public event EventHandler<(string DeviceId, float Volume, bool IsMuted)>? DeviceVolumeChanged
            {
                add => _inner.DeviceVolumeChanged += value;
                remove => _inner.DeviceVolumeChanged -= value;
            }
            public event EventHandler<(string DeviceId, ERole Role)>? DefaultDeviceChanged
            {
                add => _inner.DefaultDeviceChanged += value;
                remove => _inner.DefaultDeviceChanged -= value;
            }

            public void AddDevice(AudioDeviceInfo device) => _inner.AddDevice(device);

            public IReadOnlyList<AudioDeviceInfo> GetActiveDevices(EDataFlow dataFlow)
            {
                GetActiveDevicesCallCount++;
                return _inner.GetActiveDevices(dataFlow);
            }

            public AudioDeviceInfo? GetDefaultDevice(EDataFlow dataFlow, ERole role = ERole.eMultimedia) => _inner.GetDefaultDevice(dataFlow, role);
            public void SetDefaultDevice(string deviceId, ERole role = ERole.eMultimedia) => _inner.SetDefaultDevice(deviceId, role);
            public void SetMasterVolume(string deviceId, float volumeLinear) => _inner.SetMasterVolume(deviceId, volumeLinear);
            public void SetMasterMute(string deviceId, bool isMuted) => _inner.SetMasterMute(deviceId, isMuted);
            public bool ToggleMasterMute(string deviceId) => _inner.ToggleMasterMute(deviceId);
            public bool ToggleDefaultMicMute() => _inner.ToggleDefaultMicMute();
            public void SetDeviceAlias(string deviceId, string? alias) => _inner.SetDeviceAlias(deviceId, alias);
            public void SetDeviceHidden(string deviceId, bool isHidden) => _inner.SetDeviceHidden(deviceId, isHidden);
            public void Dispose() => _inner.Dispose();
        }

        private sealed class CountingAudioSessionService : IAudioSessionService
        {
            private readonly MockAudioSessionService _inner = new();
            public int GetActiveSessionsCallCount { get; private set; }

            public event EventHandler? SessionsChanged
            {
                add => _inner.SessionsChanged += value;
                remove => _inner.SessionsChanged -= value;
            }
            public event EventHandler<(string GroupKey, float Volume, bool IsMuted)>? SessionVolumeChanged
            {
                add => _inner.SessionVolumeChanged += value;
                remove => _inner.SessionVolumeChanged -= value;
            }

            public void AddSession(string groupKey, int pid, string processName, float volume = 1f, bool isMuted = false)
                => _inner.AddSession(groupKey, pid, processName, volume, isMuted);

            public IReadOnlyList<AudioSessionGroupInfo> GetActiveSessions()
            {
                GetActiveSessionsCallCount++;
                return _inner.GetActiveSessions();
            }

            public AudioSessionGroupInfo? GetSessionByProcessId(int processId) => _inner.GetSessionByProcessId(processId);
            public void SetSessionVolume(string groupKey, float volumeLinear, bool isTransient = false) => _inner.SetSessionVolume(groupKey, volumeLinear, isTransient);
            public void SetSessionMute(string groupKey, bool isMuted) => _inner.SetSessionMute(groupKey, isMuted);
            public void AdjustSessionVolumeByProcessId(int processId, float deltaPercent) => _inner.AdjustSessionVolumeByProcessId(processId, deltaPercent);
            public void StartPeakMonitoring() => _inner.StartPeakMonitoring();
            public void StopPeakMonitoring() => _inner.StopPeakMonitoring();
            public void Dispose() => _inner.Dispose();
        }
    }
}
