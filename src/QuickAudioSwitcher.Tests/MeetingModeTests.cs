using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Tests.Harness;
using QuickAudioSwitcher.Tests.Mocks;

namespace QuickAudioSwitcher.Tests.Suites
{
    public sealed class MeetingModeTests : ITestSuite
    {
        public string Name => "MeetingMode";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("Test_MeetingMode_IgnoreList_ObsNvidiaAudacitySpeechRuntimeAndGames", Test_IgnoreList_ObsNvidiaAudacitySpeechRuntimeAndGames);
            registry.Add("Test_MeetingMode_SecondaryUsbMic_EnumeratesAllActiveEndpointsAndFiltersNoise", Test_SecondaryUsbMic_EnumeratesAllActiveEndpointsAndFiltersNoise);
            registry.Add("Test_MeetingMode_ListenOnlyGoogleMeet_MultiPidBrowserTitleAndDebounce", Test_ListenOnlyGoogleMeet_MultiPidBrowserTitleAndDebounce);
            registry.Add("Test_MeetingMode_Discord_PingIgnored_SustainedSpeechAndMicConfirmed", Test_Discord_PingIgnored_SustainedSpeechAndMicConfirmed);
            registry.Add("Test_MeetingMode_BrowserMicWithoutMeetingTitle_DoesNotFalseTrigger", Test_BrowserMicWithoutMeetingTitle_DoesNotFalseTrigger);
            registry.Add("Test_MeetingMode_PauseVsDuck_MutualExclusion_AndLedgerBlocksUnplugResume", Test_PauseVsDuck_MutualExclusion_AndLedgerBlocksUnplugResume);
            registry.Add("Test_MeetingMode_ExactSessionResume_NoWrongTabBug", Test_ExactSessionResume_NoWrongTabBug);
            registry.Add("Test_MeetingMode_IgnoreCurrentCall_InstantRevertAndSuppressesUntilCallEnds", Test_IgnoreCurrentCall_InstantRevertAndSuppressesUntilCallEnds);
            registry.Add("Test_MeetingMode_SettingsMigrator_IdempotentLegacyMigration", Test_SettingsMigrator_IdempotentLegacyMigration);
            registry.Add("Test_MeetingMode_SubActions_ProfileMicLockSoundscape_SwitchAndRestore", Test_SubActions_ProfileMicLockSoundscape_SwitchAndRestore);
            registry.Add("Test_MeetingMode_MuteMedia_SkipsAlreadyMuted_AndRestoresOwnedOnly", Test_MuteMedia_SkipsAlreadyMuted_AndRestoresOwnedOnly);
            registry.Add("Test_MeetingMode_ProGate_FreeLicenseDoesNotTriggerMutations", Test_ProGate_FreeLicenseDoesNotTriggerMutations);
        }

        private static SettingsManager CreateSettingsManager(Action<AppSettings>? configure = null)
        {
            var mgr = new SettingsManager();
            mgr.CurrentSettings.MeetingMode.HasMigratedLegacyCallSettings = true;
            configure?.Invoke(mgr.CurrentSettings);
            return mgr;
        }

        private void Test_IgnoreList_ObsNvidiaAudacitySpeechRuntimeAndGames()
        {
            var mic = new MockMicrophoneWatcher();
            var settings = new MeetingModeSettings
            {
                CustomCallApps = ["cs2"]
            };
            var detector = new CallDetectorService(
                mic,
                settingsProvider: () => settings,
                windowEnumerator: () => Array.Empty<VisibleWindowInfo>());

            string[] ignored =
            [
                "obs64.exe",
                "obs32.exe",
                "nvcontainer.exe",
                "NVIDIA Broadcast.exe",
                "audacity.exe",
                "SoundRecorder.exe",
                "SpeechRuntime.exe",
                "cs2.exe" // game excluded while IncludeGameVoiceChat == false
            ];

            foreach (var proc in ignored)
            {
                mic.SimulateActiveProcessesChanged([proc]);
                detector.EvaluateNow();
                Assert.IsFalse(detector.IsCallActive, $"Expected '{proc}' to be ignored");
            }

            // Opting into game voice chat allows the custom game process
            settings.IncludeGameVoiceChat = true;
            mic.SimulateActiveProcessesChanged(["cs2.exe"]);
            detector.EvaluateNow();
            Assert.IsTrue(detector.IsCallActive, "Game voice chat should trigger when IncludeGameVoiceChat is enabled");
        }

        private void Test_SecondaryUsbMic_EnumeratesAllActiveEndpointsAndFiltersNoise()
        {
            uint currentPid = unchecked((uint)Environment.ProcessId);
            string expectedExe = Process.GetCurrentProcess().ProcessName + ".exe";

            var defaultMic = new FakeMMDevice(
                "{default-mic}",
                new FakeAudioSessionManager(
                [
                    new FakeAudioSessionControl(AudioSessionState.AudioSessionStateActive, pid: 0, isSystemSounds: false),
                    new FakeAudioSessionControl(AudioSessionState.AudioSessionStateActive, pid: currentPid, isSystemSounds: true)
                ]));

            var secondaryUsbMic = new FakeMMDevice(
                "{secondary-usb-mic}",
                new FakeAudioSessionManager(
                [
                    new FakeAudioSessionControl(AudioSessionState.AudioSessionStateActive, pid: currentPid, isSystemSounds: false)
                ]));

            var enumerator = new FakeMMDeviceEnumerator(
                defaultCapture: defaultMic,
                allCaptureEndpoints: [defaultMic, secondaryUsbMic]);

            using var watcher = new MicrophoneWatcher(deviceEnumerator: enumerator);
            watcher.CheckActiveMicrophoneProcesses();

            Assert.IsTrue(enumerator.EnumAudioEndpointsCalled, "Must enumerate ALL active capture endpoints via EnumAudioEndpoints");
            Assert.IsTrue(watcher.IsMicActive, "Secondary USB mic active session must be detected");
            Assert.IsTrue(
                watcher.ActiveMicProcesses.Any(p => string.Equals(p, expectedExe, StringComparison.OrdinalIgnoreCase)),
                $"Expected active process '{expectedExe}' from secondary USB mic, got [{string.Join(", ", watcher.ActiveMicProcesses)}]");
            Assert.AreEqual(2, defaultMic.SystemSoundsChecks, "IsSystemSoundsSession() must be checked for each active capture session to filter system sounds");
        }

        private void Test_ListenOnlyGoogleMeet_MultiPidBrowserTitleAndDebounce()
        {
            var mic = new MockMicrophoneWatcher();
            var now = DateTimeOffset.UtcNow;
            var windows = new List<VisibleWindowInfo>
            {
                new(ProcessId: 1001, ProcessName: "chrome", Title: "Meet - abc-defg-hij")
            };

            var detector = new CallDetectorService(
                mic,
                windowEnumerator: () => windows,
                clock: () => now,
                micReleaseDebounce: TimeSpan.FromMilliseconds(1500),
                titleLossDebounce: TimeSpan.FromSeconds(5));

            var events = new List<CallStateChangedEventArgs>();
            detector.CallStateChanged += (_, e) => events.Add(e);

            // Listen-only Google Meet (no mic active)
            detector.EvaluateNow();
            Assert.IsTrue(detector.IsCallActive, "Google Meet window title should trigger call even without mic");
            Assert.IsTrue(detector.IsListenOnly, "Meeting without active mic should be marked listen-only");
            Assert.AreEqual("chrome", detector.ActiveCallApp);
            Assert.AreEqual("Google Meet", detector.ActiveCallDisplayName);

            // Different Chrome PID (2002) starts using mic -> transitions from listen-only to active speaking
            mic.SimulateActiveProcessesChanged(["chrome.exe"]);
            detector.EvaluateNow();
            Assert.IsTrue(detector.IsCallActive);
            Assert.IsFalse(detector.IsListenOnly, "Browser mic capture across PIDs must clear listen-only flag");

            // Mic and title both disappear -> title loss debounce holds call active for 5s
            mic.SimulateActiveProcessesChanged([]);
            windows.Clear();
            detector.EvaluateNow();
            Assert.IsTrue(detector.IsCallActive, "Title loss must be debounced for 5 seconds");

            now = now.AddSeconds(4);
            detector.EvaluateNow();
            Assert.IsTrue(detector.IsCallActive, "Still within 5s title-loss debounce window");

            now = now.AddSeconds(2);
            detector.EvaluateNow();
            Assert.IsFalse(detector.IsCallActive, "Call should end after 5s title-loss debounce expires");
            Assert.IsTrue(events.Count >= 3);
        }

        private void Test_Discord_PingIgnored_SustainedSpeechAndMicConfirmed()
        {
            var mic = new MockMicrophoneWatcher();
            var sessions = new MockAudioSessionService();
            sessions.AddSession("discord", pid: 4001, "discord.exe", volume: 1.0f);

            var now = DateTimeOffset.UtcNow;
            var detector = new CallDetectorService(
                mic,
                audioSessionService: sessions,
                windowEnumerator: () => Array.Empty<VisibleWindowInfo>(),
                clock: () => now,
                discordSpeechConfirmDuration: TimeSpan.FromMilliseconds(1200));

            // Short notification ping (0.5s) -> must NOT trigger
            sessions.SetSessionPeakValue("discord", 0.35f);
            detector.EvaluateNow();
            Assert.IsFalse(detector.IsCallActive, "Initial Discord ping must not trigger call");

            now = now.AddMilliseconds(500);
            detector.EvaluateNow();
            Assert.IsFalse(detector.IsCallActive, "0.5s Discord blip must not trigger call");

            // Drops silent -> resets timer
            sessions.SetSessionPeakValue("discord", 0.0f);
            detector.EvaluateNow();
            Assert.IsFalse(detector.IsCallActive);

            // Sustained speech >= 1.2s -> confirmed as listen-only call
            sessions.SetSessionPeakValue("discord", 0.25f);
            detector.EvaluateNow();
            now = now.AddMilliseconds(1300);
            detector.EvaluateNow();
            Assert.IsTrue(detector.IsCallActive, "Sustained Discord speech > 1.2s must confirm call");
            Assert.IsTrue(detector.IsListenOnly, "Render-only Discord call must be marked listen-only");

            // Active mic confirms immediately without waiting
            detector.Stop();
            sessions.SetSessionPeakValue("discord", 0.0f);
            mic.SimulateActiveProcessesChanged(["Discord.exe"]);
            detector.EvaluateNow();
            Assert.IsTrue(detector.IsCallActive, "Discord holding mic must trigger immediately");
            Assert.IsFalse(detector.IsListenOnly);
        }

        private void Test_BrowserMicWithoutMeetingTitle_DoesNotFalseTrigger()
        {
            var mic = new MockMicrophoneWatcher();
            var detector = new CallDetectorService(
                mic,
                windowEnumerator: () => [new VisibleWindowInfo(2222, "msedge", "Google Search - weather tomorrow")]);

            mic.SimulateActiveProcessesChanged(["msedge.exe"]);
            detector.EvaluateNow();
            Assert.IsFalse(detector.IsCallActive, "Browser mic without meeting window title (e.g. voice search) must not trigger call");
        }

        private void Test_PauseVsDuck_MutualExclusion_AndLedgerBlocksUnplugResume()
        {
            var mic = new MockMicrophoneWatcher();
            var sessions = new MockAudioSessionService();
            sessions.AddSession("spotify", pid: 5001, "spotify.exe", volume: 1.0f);
            sessions.AddSession("zoom", pid: 5002, "zoom.exe", volume: 1.0f);

            var ledger = new SessionOwnershipLedger();
            var settingsMgr = CreateSettingsManager(s =>
            {
                s.MeetingMode.Enabled = true;
                s.MeetingMode.MediaAction = MeetingMediaAction.PauseMusic;
                s.MeetingMode.DuckTargetPercent = 20;
                s.MeetingMode.AutoResumeAfterCall = true;
            });

            var now = DateTimeOffset.UtcNow;
            var detector = new CallDetectorService(
                mic,
                windowEnumerator: () => Array.Empty<VisibleWindowInfo>(),
                clock: () => now,
                micReleaseDebounce: TimeSpan.Zero);

            int pauseCount = 0;
            int resumeCount = 0;
            string? blockedReason = null;

            using var service = new MeetingModeService(
                detector,
                settingsMgr,
                audioSessionService: sessions,
                ledger: ledger,
                pauseAndCaptureSessionsAsync: () =>
                {
                    pauseCount++;
                    return Task.FromResult<IReadOnlyList<string>>(["spotify:track-42"]);
                },
                resumeCapturedSessionsAsync: _ =>
                {
                    resumeCount++;
                    return Task.CompletedTask;
                },
                duckFadeDurationMs: 0);

            service.ResumeBlocked += (_, r) => blockedReason = r;
            service.Start();

            // PauseMusic mode: pauses music, does NOT duck, does NOT start peak monitoring
            mic.SimulateActiveProcessesChanged(["Zoom.exe"]);
            Assert.AreEqual(1, pauseCount);
            Assert.IsFalse(sessions.IsPeakMonitoringActive, "PauseMusic must NOT start peak monitoring");
            Assert.AreApproximatelyEqual(1.0f, sessions.GetActiveSessions().First(s => s.GroupKey == "spotify").Volume, 0.001f);

            // Simulate headphones unplugged mid-call -> ledger MUST block auto-resume!
            service.NotifyOutputDisconnected();
            mic.SimulateActiveProcessesChanged([]);
            Assert.AreEqual(0, resumeCount, "Auto-resume must be blocked after output disconnect");
            Assert.AreEqual("blocked_output_disconnected", blockedReason);

            // Switch to DuckToPercent: peak monitoring turns ON only while call is active, stops on exit
            settingsMgr.CurrentSettings.MeetingMode.MediaAction = MeetingMediaAction.DuckToPercent;
            mic.SimulateActiveProcessesChanged(["Zoom.exe"]);
            Assert.AreEqual(1, pauseCount, "DuckToPercent must NOT invoke PauseMusic");
            Assert.IsTrue(sessions.IsPeakMonitoringActive, "DuckToPercent should start peak monitoring during call");
            float duckedVol = sessions.GetActiveSessions().First(s => s.GroupKey == "spotify").Volume;
            float expectedDuckAmp = AudioMath.PercentToAmplitude(20);
            Assert.AreApproximatelyEqual(expectedDuckAmp, duckedVol, 0.02f, "Spotify should be ducked to 20%");
            Assert.AreApproximatelyEqual(1.0f, sessions.GetActiveSessions().First(s => s.GroupKey == "zoom").Volume, 0.001f, "Active call app must not be ducked");

            mic.SimulateActiveProcessesChanged([]);
            Assert.IsFalse(sessions.IsPeakMonitoringActive, "Peak monitoring must stop after call ends (0% idle)");
            Assert.AreApproximatelyEqual(1.0f, sessions.GetActiveSessions().First(s => s.GroupKey == "spotify").Volume, 0.01f, "Baseline volume must be restored");
        }

        private void Test_ExactSessionResume_NoWrongTabBug()
        {
            var mic = new MockMicrophoneWatcher();
            var settingsMgr = CreateSettingsManager(s =>
            {
                s.MeetingMode.Enabled = true;
                s.MeetingMode.MediaAction = MeetingMediaAction.PauseMusic;
                s.MeetingMode.AutoResumeAfterCall = true;
            });
            var detector = new CallDetectorService(
                mic,
                windowEnumerator: () => Array.Empty<VisibleWindowInfo>(),
                micReleaseDebounce: TimeSpan.Zero);

            List<string>? resumedIds = null;
            using var service = new MeetingModeService(
                detector,
                settingsMgr,
                pauseAndCaptureSessionsAsync: () => Task.FromResult<IReadOnlyList<string>>(["spotify:session", "edge:yt-music"]),
                resumeCapturedSessionsAsync: ids =>
                {
                    resumedIds = ids.ToList();
                    return Task.CompletedTask;
                });
            service.Start();

            mic.SimulateActiveProcessesChanged(["ms-teams.exe"]);
            Assert.AreEqual(2, service.PausedSessionIds.Count);

            mic.SimulateActiveProcessesChanged([]);
            Assert.NotNull(resumedIds);
            Assert.AreEqual(2, resumedIds!.Count);
            Assert.IsTrue(resumedIds.Contains("spotify:session"));
            Assert.IsTrue(resumedIds.Contains("edge:yt-music"));

            // When AutoResumeAfterCall == false, nothing is resumed
            resumedIds = null;
            settingsMgr.CurrentSettings.MeetingMode.AutoResumeAfterCall = false;
            mic.SimulateActiveProcessesChanged(["ms-teams.exe"]);
            mic.SimulateActiveProcessesChanged([]);
            Assert.IsNull(resumedIds, "Must not resume when AutoResumeAfterCall is false");
        }

        private void Test_IgnoreCurrentCall_InstantRevertAndSuppressesUntilCallEnds()
        {
            var mic = new MockMicrophoneWatcher();
            var settingsMgr = CreateSettingsManager(s =>
            {
                s.MeetingMode.Enabled = true;
                s.MeetingMode.MediaAction = MeetingMediaAction.PauseMusic;
                s.MeetingMode.AutoResumeAfterCall = true;
                s.MeetingMode.SwitchToMeetingProfile = true;
                s.MeetingMode.MeetingProfileId = "meeting";
                s.MeetingMode.AutoLockMicLevel = true;
                s.MeetingMode.PauseFocusSoundscape = true;
            });

            var now = DateTimeOffset.UtcNow;
            var detector = new CallDetectorService(
                mic,
                windowEnumerator: () => Array.Empty<VisibleWindowInfo>(),
                clock: () => now,
                micReleaseDebounce: TimeSpan.FromMilliseconds(1500));

            string activeProfile = "daily";
            bool micLocked = false;
            bool soundscapeCallPaused = false;
            int resumeCount = 0;

            using var service = new MeetingModeService(
                detector,
                settingsMgr,
                pauseAndCaptureSessionsAsync: () => Task.FromResult<IReadOnlyList<string>>(["spotify:song"]),
                resumeCapturedSessionsAsync: _ => { resumeCount++; return Task.CompletedTask; },
                setMicLockActive: v => micLocked = v,
                setSoundscapeCallActive: v => soundscapeCallPaused = v,
                activateProfile: id => { activeProfile = id; return true; },
                getActiveProfileId: () => activeProfile);

            service.Start();
            mic.SimulateActiveProcessesChanged(["zoom.exe"]);
            Assert.IsTrue(service.IsMeetingActive);
            Assert.AreEqual("meeting", activeProfile);
            Assert.IsTrue(micLocked);
            Assert.IsTrue(soundscapeCallPaused);

            // User clicks "Ignore this call" -> EVERYTHING reverts immediately
            service.IgnoreCurrentCall();
            Assert.IsFalse(service.IsMeetingActive);
            Assert.IsTrue(detector.IsCurrentCallIgnored);
            Assert.AreEqual("daily", activeProfile);
            Assert.IsFalse(micLocked);
            Assert.IsFalse(soundscapeCallPaused);
            Assert.AreEqual(1, resumeCount);

            // Re-evaluating while Zoom still holds mic must NOT re-trigger
            detector.EvaluateNow();
            Assert.IsFalse(service.IsMeetingActive, "Ignored call must remain suppressed until it ends");

            // Call ends past debounce -> ignore clears, next call triggers cleanly
            mic.SimulateActiveProcessesChanged([]);
            now = now.AddSeconds(2);
            detector.EvaluateNow();
            Assert.IsFalse(detector.IsCurrentCallIgnored);

            mic.SimulateActiveProcessesChanged(["zoom.exe"]);
            Assert.IsTrue(service.IsMeetingActive, "Next call after ignored call ended must trigger normally");
        }

        private void Test_SettingsMigrator_IdempotentLegacyMigration()
        {
            // Case 1: Legacy AutoPauseMusicOnCall
            var s1 = new AppSettings { SchemaVersion = 5 };
            s1.Devices.AutoPauseMusicOnCall = true;
            s1.Devices.AutoResumeMusicAfterCall = false;
            s1.SmartDucking.Enabled = false;
            s1.SoundLab.CallDuckingTargetPercent = 25;
            s1.Soundscape.PauseDuringCalls = false;
            s1.MeetingMode.HasMigratedLegacyCallSettings = false;

            Assert.IsTrue(SettingsMigrator.Migrate(s1));
            Assert.IsTrue(s1.MeetingMode.HasMigratedLegacyCallSettings);
            Assert.IsTrue(s1.MeetingMode.Enabled);
            Assert.AreEqual(MeetingMediaAction.PauseMusic, s1.MeetingMode.MediaAction);
            Assert.IsFalse(s1.MeetingMode.AutoResumeAfterCall);
            Assert.AreEqual(25, s1.MeetingMode.DuckTargetPercent);
            Assert.IsFalse(s1.MeetingMode.PauseFocusSoundscape);

            // Modify user preference and run Migrate again -> must NOT overwrite!
            s1.MeetingMode.MediaAction = MeetingMediaAction.MuteMedia;
            s1.MeetingMode.DuckTargetPercent = 40;
            Assert.IsFalse(SettingsMigrator.Migrate(s1));
            Assert.AreEqual(MeetingMediaAction.MuteMedia, s1.MeetingMode.MediaAction);
            Assert.AreEqual(40, s1.MeetingMode.DuckTargetPercent);

            // Case 2: Legacy SmartDucking enabled
            var s2 = new AppSettings { SchemaVersion = 5 };
            s2.SmartDucking.Enabled = true;
            s2.SmartDucking.DuckedVolumePercent = 18;
            s2.SoundLab.CallDuckingTargetPercent = 15; // default untouched
            s2.MeetingMode.HasMigratedLegacyCallSettings = false;

            Assert.IsTrue(SettingsMigrator.Migrate(s2));
            Assert.AreEqual(MeetingMediaAction.DuckToPercent, s2.MeetingMode.MediaAction);
            Assert.AreEqual(18, s2.MeetingMode.DuckTargetPercent);
        }

        private void Test_SubActions_ProfileMicLockSoundscape_SwitchAndRestore()
        {
            var mic = new MockMicrophoneWatcher();
            var settingsMgr = CreateSettingsManager(s =>
            {
                s.MeetingMode.Enabled = true;
                s.MeetingMode.MediaAction = MeetingMediaAction.PauseMusic;
                s.MeetingMode.SwitchToMeetingProfile = true;
                s.MeetingMode.MeetingProfileId = "meeting";
                s.MeetingMode.AutoLockMicLevel = true;
                s.MeetingMode.PauseFocusSoundscape = true;
            });

            var detector = new CallDetectorService(
                mic,
                windowEnumerator: () => Array.Empty<VisibleWindowInfo>(),
                micReleaseDebounce: TimeSpan.Zero);

            string activeProfile = "daily";
            bool micLocked = false;
            bool soundscapeCallActive = false;

            using var service = new MeetingModeService(
                detector,
                settingsMgr,
                setMicLockActive: v => micLocked = v,
                setSoundscapeCallActive: v => soundscapeCallActive = v,
                activateProfile: id => { activeProfile = id; return true; },
                getActiveProfileId: () => activeProfile);

            service.Start();
            mic.SimulateActiveProcessesChanged(["webex.exe"]);
            Assert.AreEqual("meeting", activeProfile);
            Assert.IsTrue(micLocked);
            Assert.IsTrue(soundscapeCallActive);

            mic.SimulateActiveProcessesChanged([]);
            Assert.AreEqual("daily", activeProfile, "Previous profile must be restored after call");
            Assert.IsFalse(micLocked, "Mic lock must be restored after call");
            Assert.IsFalse(soundscapeCallActive, "Soundscape must resume after call");

            // Manual profile change mid-call must be respected by SessionOwnershipLedger
            mic.SimulateActiveProcessesChanged(["webex.exe"]);
            Assert.AreEqual("meeting", activeProfile);
            activeProfile = "gaming"; // user switched manually!
            mic.SimulateActiveProcessesChanged([]);
            Assert.AreEqual("gaming", activeProfile, "Manual profile switch mid-call must not be overwritten");
        }

        private void Test_MuteMedia_SkipsAlreadyMuted_AndRestoresOwnedOnly()
        {
            var mic = new MockMicrophoneWatcher();
            var sessions = new MockAudioSessionService();
            sessions.AddSession("spotify", pid: 6001, "spotify.exe", volume: 1.0f, isMuted: false);
            sessions.AddSession("vlc", pid: 6002, "vlc.exe", volume: 1.0f, isMuted: true);
            sessions.AddSession("slack", pid: 6003, "slack.exe", volume: 1.0f, isMuted: false);

            var settingsMgr = CreateSettingsManager(s =>
            {
                s.MeetingMode.Enabled = true;
                s.MeetingMode.MediaAction = MeetingMediaAction.MuteMedia;
            });

            var detector = new CallDetectorService(
                mic,
                windowEnumerator: () => Array.Empty<VisibleWindowInfo>(),
                micReleaseDebounce: TimeSpan.Zero);

            using var service = new MeetingModeService(detector, settingsMgr, audioSessionService: sessions);
            service.Start();

            mic.SimulateActiveProcessesChanged(["slack.exe"]);
            Assert.IsTrue(sessions.GetActiveSessions().First(s => s.GroupKey == "spotify").IsMuted);
            Assert.IsTrue(sessions.GetActiveSessions().First(s => s.GroupKey == "vlc").IsMuted);
            Assert.IsFalse(sessions.GetActiveSessions().First(s => s.GroupKey == "slack").IsMuted, "Active call app must not be muted");

            mic.SimulateActiveProcessesChanged([]);
            Assert.IsFalse(sessions.GetActiveSessions().First(s => s.GroupKey == "spotify").IsMuted, "Spotify should be unmuted");
            Assert.IsTrue(sessions.GetActiveSessions().First(s => s.GroupKey == "vlc").IsMuted, "Pre-muted VLC must stay muted");
        }

        private void Test_ProGate_FreeLicenseDoesNotTriggerMutations()
        {
            var mic = new MockMicrophoneWatcher();
            var settingsMgr = CreateSettingsManager(s =>
            {
                s.MeetingMode.Enabled = true;
                s.MeetingMode.MediaAction = MeetingMediaAction.PauseMusic;
            });
            var freeLicense = new MockLicenseService(LicenseStatus.Free);

            var detector = new CallDetectorService(
                mic,
                windowEnumerator: () => Array.Empty<VisibleWindowInfo>(),
                micReleaseDebounce: TimeSpan.Zero);

            int pauseCount = 0;
            using var service = new MeetingModeService(
                detector,
                settingsMgr,
                licenseService: freeLicense,
                pauseAndCaptureSessionsAsync: () => { pauseCount++; return Task.FromResult<IReadOnlyList<string>>(["spotify"]); });

            service.Start();
            mic.SimulateActiveProcessesChanged(["zoom.exe"]);
            Assert.IsFalse(service.IsMeetingActive, "Free license must not activate Pro Meeting Mode");
            Assert.AreEqual(0, pauseCount);
        }

        // Minimal managed fakes for testing MicrophoneWatcher multi-endpoint WASAPI enumeration
        private sealed class FakeMMDeviceEnumerator : IMMDeviceEnumerator
        {
            private readonly IMMDevice _defaultCapture;
            private readonly IReadOnlyList<IMMDevice> _allCapture;
            public bool EnumAudioEndpointsCalled { get; private set; }

            public FakeMMDeviceEnumerator(IMMDevice defaultCapture, IReadOnlyList<IMMDevice> allCaptureEndpoints)
            {
                _defaultCapture = defaultCapture;
                _allCapture = allCaptureEndpoints;
            }

            public int EnumAudioEndpoints(EDataFlow dataFlow, DeviceState dwStateMask, out IMMDeviceCollection ppDevices)
            {
                EnumAudioEndpointsCalled = true;
                ppDevices = new FakeMMDeviceCollection(dataFlow == EDataFlow.eCapture && dwStateMask == DeviceState.Active ? _allCapture : []);
                return AudioHResults.S_OK;
            }

            public int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice ppEndpoint)
            {
                ppEndpoint = _defaultCapture;
                return AudioHResults.S_OK;
            }

            public int GetDevice(string pwstrId, out IMMDevice ppDevice) { ppDevice = _defaultCapture; return AudioHResults.E_NOTIMPL; }
            public int RegisterEndpointNotificationCallback(IMMNotificationClient pClient) => AudioHResults.S_OK;
            public int UnregisterEndpointNotificationCallback(IMMNotificationClient pClient) => AudioHResults.S_OK;
        }

        private sealed class FakeMMDeviceCollection : IMMDeviceCollection
        {
            private readonly IReadOnlyList<IMMDevice> _items;
            public FakeMMDeviceCollection(IReadOnlyList<IMMDevice> items) => _items = items;
            public int GetCount(out uint pcDevices) { pcDevices = (uint)_items.Count; return AudioHResults.S_OK; }
            public int Item(uint nDevice, out IMMDevice ppDevice) { ppDevice = _items[(int)nDevice]; return AudioHResults.S_OK; }
        }

        private sealed class FakeMMDevice : IMMDevice
        {
            private readonly string _id;
            private readonly IAudioSessionManager2 _sessionMgr;
            public int SystemSoundsChecks { get; private set; }

            public FakeMMDevice(string id, FakeAudioSessionManager sessionMgr)
            {
                _id = id;
                _sessionMgr = sessionMgr;
                sessionMgr.OnSystemSoundsCheck = () => SystemSoundsChecks++;
            }

            public int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, out object ppInterface)
            {
                ppInterface = _sessionMgr;
                return AudioHResults.S_OK;
            }

            public int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties) { ppProperties = null!; return AudioHResults.E_NOTIMPL; }
            public int GetId(out string ppstrId) { ppstrId = _id; return AudioHResults.S_OK; }
            public int GetState(out DeviceState pdwState) { pdwState = DeviceState.Active; return AudioHResults.S_OK; }
        }

        private sealed class FakeAudioSessionManager : IAudioSessionManager2
        {
            private readonly IReadOnlyList<FakeAudioSessionControl> _sessions;
            public Action? OnSystemSoundsCheck { get; set; }

            public FakeAudioSessionManager(IReadOnlyList<FakeAudioSessionControl> sessions)
            {
                _sessions = sessions;
                foreach (var s in sessions)
                {
                    s.NotifySystemSoundsCheck = () => OnSystemSoundsCheck?.Invoke();
                }
            }

            public int GetAudioSessionControl(ref Guid AudioSessionGuid, uint StreamFlags, out IAudioSessionControl SessionControl) { SessionControl = null!; return AudioHResults.E_NOTIMPL; }
            public int GetSimpleAudioVolume(ref Guid AudioSessionGuid, uint StreamFlags, out ISimpleAudioVolume AudioVolume) { AudioVolume = null!; return AudioHResults.E_NOTIMPL; }
            public int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum) { SessionEnum = new FakeAudioSessionEnumerator(_sessions); return AudioHResults.S_OK; }
            public int RegisterSessionNotification(IAudioSessionNotification SessionNotification) => AudioHResults.S_OK;
            public int UnregisterSessionNotification(IAudioSessionNotification SessionNotification) => AudioHResults.S_OK;
            public int RegisterDuckNotification(string sessionID, IntPtr duckNotification) => AudioHResults.S_OK;
            public int UnregisterDuckNotification(IntPtr duckNotification) => AudioHResults.S_OK;
        }

        private sealed class FakeAudioSessionEnumerator : IAudioSessionEnumerator
        {
            private readonly IReadOnlyList<FakeAudioSessionControl> _sessions;
            public FakeAudioSessionEnumerator(IReadOnlyList<FakeAudioSessionControl> sessions) => _sessions = sessions;
            public int GetCount(out int SessionCount) { SessionCount = _sessions.Count; return AudioHResults.S_OK; }
            public int GetSession(int SessionIndex, out IAudioSessionControl Session) { Session = _sessions[SessionIndex]; return AudioHResults.S_OK; }
        }

        private sealed class FakeAudioSessionControl : IAudioSessionControl, IAudioSessionControl2
        {
            private readonly AudioSessionState _state;
            private readonly uint _pid;
            private readonly bool _isSystemSounds;
            public Action? NotifySystemSoundsCheck { get; set; }

            public FakeAudioSessionControl(AudioSessionState state, uint pid, bool isSystemSounds)
            {
                _state = state;
                _pid = pid;
                _isSystemSounds = isSystemSounds;
            }

            public int GetState(out AudioSessionState pRetVal) { pRetVal = _state; return AudioHResults.S_OK; }
            public int GetDisplayName(out string pRetVal) { pRetVal = ""; return AudioHResults.S_OK; }
            public int SetDisplayName(string Value, ref Guid EventContext) => AudioHResults.S_OK;
            public int GetIconPath(out string pRetVal) { pRetVal = ""; return AudioHResults.S_OK; }
            public int SetIconPath(string Value, ref Guid EventContext) => AudioHResults.S_OK;
            public int GetGroupingParam(out Guid pRetVal) { pRetVal = Guid.Empty; return AudioHResults.S_OK; }
            public int SetGroupingParam(ref Guid Override, ref Guid EventContext) => AudioHResults.S_OK;
            public int RegisterAudioSessionNotification(IAudioSessionEvents NewNotifications) => AudioHResults.S_OK;
            public int UnregisterAudioSessionNotification(IAudioSessionEvents NewNotifications) => AudioHResults.S_OK;
            public int GetSessionIdentifier(out string pRetVal) { pRetVal = ""; return AudioHResults.S_OK; }
            public int GetSessionInstanceIdentifier(out string pRetVal) { pRetVal = ""; return AudioHResults.S_OK; }
            public int GetProcessId(out uint pRetVal) { pRetVal = _pid; return AudioHResults.S_OK; }
            public int IsSystemSoundsSession() { NotifySystemSoundsCheck?.Invoke(); return _isSystemSounds ? AudioHResults.S_OK : AudioHResults.S_FALSE; }
            public int SetDuckingPreference(bool optOut) => AudioHResults.S_OK;
        }
    }
}
