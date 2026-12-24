using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Unified Meeting Mode Pro coordinator backed by <see cref="SessionOwnershipLedger"/>.
    /// Guarantees mutual exclusion between PauseMusic, DuckToPercent, and MuteMedia so features
    /// never fight over the same audio sessions, and cleanly restores only what Meeting Mode changed.
    /// </summary>
    public sealed class MeetingModeService : IMeetingModeService
    {
        private const string OwnerRuleId = "meeting-mode";
        private const string ProfileTargetId = "meeting-profile";
        private const string MicLockTargetId = "meeting-mic-lock";

        private readonly ICallDetectorService _callDetector;
        private readonly SettingsManager _settingsManager;
        private readonly IAudioSessionService? _audioSessionService;
        private readonly IAudioDeviceService? _deviceService;
        private readonly IProfileManager? _profileManager;
        private readonly ILicenseService? _licenseService;
        private readonly SessionOwnershipLedger _ledger;
        private readonly Func<Task<IReadOnlyList<string>>>? _pauseAndCaptureSessionsAsync;
        private readonly Func<IReadOnlyList<string>, Task>? _resumeCapturedSessionsAsync;
        private readonly Action<bool>? _setMicLockActive;
        private readonly Action<bool>? _setSoundscapeCallActive;
        private readonly Func<string, bool>? _activateProfileOverride;
        private readonly Func<string?>? _getActiveProfileIdOverride;
        private readonly int _duckFadeDurationMs;

        private readonly object _sync = new();
        private bool _isRunning;
        private bool _disposed;

        private bool _isMeetingActive;
        private string? _ledgerSessionId;
        private string? _activeCallApp;
        private string? _activeCallDisplayName;
        private bool _isListenOnly;
        private MeetingMediaAction? _appliedMediaAction;
        private List<string> _pausedSessionIds = [];
        private readonly Dictionary<string, string> _duckedGroupKeysToProcess = new(StringComparer.OrdinalIgnoreCase);
        private bool _ownsPeakMonitoring;
        private bool _appliedProfileSwitch;
        private string? _previousProfileId;
        private string? _previousRenderDeviceId;
        private string? _previousCaptureDeviceId;
        private bool _appliedMicLock;
        private bool _previousMicLockEnabled;
        private bool _appliedSoundscapePause;

        public event EventHandler<MeetingModeStateChangedEventArgs>? MeetingStateChanged;
        public event EventHandler<string>? ResumeBlocked;

        public bool IsMeetingActive
        {
            get { lock (_sync) return _isMeetingActive; }
        }

        public string? ActiveCallApp
        {
            get { lock (_sync) return _activeCallApp; }
        }

        public string? ActiveCallDisplayName
        {
            get { lock (_sync) return _activeCallDisplayName; }
        }

        public bool IsListenOnly
        {
            get { lock (_sync) return _isListenOnly; }
        }

        public MeetingMediaAction? AppliedMediaAction
        {
            get { lock (_sync) return _appliedMediaAction; }
        }

        public IReadOnlyList<string> PausedSessionIds
        {
            get { lock (_sync) return _pausedSessionIds.ToList().AsReadOnly(); }
        }

        public SessionOwnershipLedger Ledger => _ledger;

        private bool HasProAccess =>
            _licenseService == null || ProFeatureGating.HasAccess(_licenseService, ProFeature.CallAutoDucking);

        public MeetingModeService(
            ICallDetectorService callDetector,
            SettingsManager settingsManager,
            IAudioSessionService? audioSessionService = null,
            IAudioDeviceService? deviceService = null,
            IProfileManager? profileManager = null,
            ILicenseService? licenseService = null,
            SessionOwnershipLedger? ledger = null,
            Func<Task<IReadOnlyList<string>>>? pauseAndCaptureSessionsAsync = null,
            Func<IReadOnlyList<string>, Task>? resumeCapturedSessionsAsync = null,
            Action<bool>? setMicLockActive = null,
            Action<bool>? setSoundscapeCallActive = null,
            Func<string, bool>? activateProfile = null,
            Func<string?>? getActiveProfileId = null,
            int duckFadeDurationMs = 180)
        {
            _callDetector = callDetector ?? throw new ArgumentNullException(nameof(callDetector));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _audioSessionService = audioSessionService;
            _deviceService = deviceService;
            _profileManager = profileManager;
            _licenseService = licenseService;
            _ledger = ledger ?? new SessionOwnershipLedger();
            _pauseAndCaptureSessionsAsync = pauseAndCaptureSessionsAsync;
            _resumeCapturedSessionsAsync = resumeCapturedSessionsAsync;
            _setMicLockActive = setMicLockActive;
            _setSoundscapeCallActive = setSoundscapeCallActive;
            _activateProfileOverride = activateProfile;
            _getActiveProfileIdOverride = getActiveProfileId;
            _duckFadeDurationMs = Math.Max(0, duckFadeDurationMs);
        }

        public void Start()
        {
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(MeetingModeService));
                if (_isRunning) return;
                _isRunning = true;
            }

            _callDetector.CallStateChanged += OnCallStateChanged;
            _settingsManager.SettingsChanged += OnSettingsChanged;
            _callDetector.Start();

            if (_callDetector.IsCallActive)
            {
                EnterMeeting(new CallStateChangedEventArgs(
                    true,
                    _callDetector.ActiveCallApp,
                    _callDetector.ActiveCallDisplayName,
                    _callDetector.IsListenOnly));
            }
        }

        public void Stop()
        {
            bool wasRunning;
            lock (_sync)
            {
                wasRunning = _isRunning;
                _isRunning = false;
            }

            if (!wasRunning) return;

            _callDetector.CallStateChanged -= OnCallStateChanged;
            _settingsManager.SettingsChanged -= OnSettingsChanged;
            ExitMeeting(allowAutoResume: true);
        }

        public void IgnoreCurrentCall()
        {
            ExitMeeting(allowAutoResume: true);
            _callDetector.IgnoreCurrentCall();
        }

        public void NotifyOutputDisconnected()
        {
            _ledger.NotifyOutputDisconnected();
        }

        private void OnCallStateChanged(object? sender, CallStateChangedEventArgs e)
        {
            if (_disposed || !_isRunning) return;

            if (e.IsCallActive)
            {
                EnterMeeting(e);
            }
            else
            {
                ExitMeeting(allowAutoResume: true);
            }
        }

        private void OnSettingsChanged(object? sender, AppSettings newSettings)
        {
            if (_disposed || !_isRunning) return;
            var mm = newSettings?.MeetingMode;
            if (mm == null) return;

            bool shouldExit = false;
            bool actionChanged = false;
            CallStateChangedEventArgs? reenterArgs = null;

            lock (_sync)
            {
                if (!_isMeetingActive) return;
                if (!mm.Enabled || !HasProAccess)
                {
                    shouldExit = true;
                }
                else if (_appliedMediaAction.HasValue && _appliedMediaAction.Value != mm.MediaAction)
                {
                    actionChanged = true;
                    reenterArgs = new CallStateChangedEventArgs(
                        true,
                        _activeCallApp,
                        _activeCallDisplayName,
                        _isListenOnly);
                }
            }

            if (shouldExit)
            {
                ExitMeeting(allowAutoResume: true);
            }
            else if (actionChanged && reenterArgs != null)
            {
                ExitMeeting(allowAutoResume: true);
                EnterMeeting(reenterArgs);
            }
        }

        private void EnterMeeting(CallStateChangedEventArgs e)
        {
            var settings = _settingsManager.CurrentSettings.MeetingMode ?? new MeetingModeSettings();
            if (!settings.Enabled || !HasProAccess)
                return;

            string sessionId;
            MeetingMediaAction action = settings.MediaAction;

            lock (_sync)
            {
                if (_isMeetingActive) return;

                _isMeetingActive = true;
                sessionId = $"meeting-mode:{Guid.NewGuid():N}";
                _ledgerSessionId = sessionId;
                _activeCallApp = e.ActiveCallApp;
                _activeCallDisplayName = e.ActiveCallDisplayName;
                _isListenOnly = e.IsListenOnly;
                _appliedMediaAction = action;
                _pausedSessionIds = [];
                _duckedGroupKeysToProcess.Clear();
                _appliedProfileSwitch = false;
                _previousProfileId = null;
                _previousRenderDeviceId = null;
                _previousCaptureDeviceId = null;
                _appliedMicLock = false;
                _appliedSoundscapePause = false;
            }

            _ledger.BeginSession(sessionId);

            // 1. Sub-action: Switch to Meeting Profile
            if (settings.SwitchToMeetingProfile && !string.IsNullOrWhiteSpace(settings.MeetingProfileId))
            {
                ApplyMeetingProfile(sessionId, settings.MeetingProfileId);
            }

            // 2. Sub-action: Temporarily lock microphone level
            if (settings.AutoLockMicLevel)
            {
                ApplyMicLock(sessionId);
            }

            // 3. Sub-action: Pause ambient focus soundscape
            if (settings.PauseFocusSoundscape && _setSoundscapeCallActive != null)
            {
                try
                {
                    _setSoundscapeCallActive(true);
                    lock (_sync) _appliedSoundscapePause = true;
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }

            // 4. Primary mutually-exclusive media action
            switch (action)
            {
                case MeetingMediaAction.PauseMusic:
                    ApplyPauseMusic(sessionId);
                    break;
                case MeetingMediaAction.DuckToPercent:
                    ApplyDuckToPercent(sessionId, settings.DuckTargetPercent, e.ActiveCallApp);
                    break;
                case MeetingMediaAction.MuteMedia:
                    ApplyMuteMedia(sessionId, e.ActiveCallApp);
                    break;
            }

            RaiseStateChanged();
        }

        private void ExitMeeting(bool allowAutoResume)
        {
            string? sessionId;
            MeetingMediaAction? appliedAction;
            bool releasePeak;
            bool restoreProfile;
            string? prevProfileId;
            string? prevRenderId;
            string? prevCaptureId;
            bool restoreMicLock;
            bool prevMicLockEnabled;
            bool restoreSoundscape;
            string? prevApp;
            string? prevDisplayName;
            bool prevListenOnly;

            lock (_sync)
            {
                if (!_isMeetingActive) return;

                sessionId = _ledgerSessionId;
                appliedAction = _appliedMediaAction;
                releasePeak = _ownsPeakMonitoring;
                restoreProfile = _appliedProfileSwitch;
                prevProfileId = _previousProfileId;
                prevRenderId = _previousRenderDeviceId;
                prevCaptureId = _previousCaptureDeviceId;
                restoreMicLock = _appliedMicLock;
                prevMicLockEnabled = _previousMicLockEnabled;
                restoreSoundscape = _appliedSoundscapePause;
                prevApp = _activeCallApp;
                prevDisplayName = _activeCallDisplayName;
                prevListenOnly = _isListenOnly;

                _isMeetingActive = false;
                _ledgerSessionId = null;
                _activeCallApp = null;
                _activeCallDisplayName = null;
                _isListenOnly = false;
                _appliedMediaAction = null;
                _pausedSessionIds = [];
                _duckedGroupKeysToProcess.Clear();
                _ownsPeakMonitoring = false;
                _appliedProfileSwitch = false;
                _previousProfileId = null;
                _previousRenderDeviceId = null;
                _previousCaptureDeviceId = null;
                _appliedMicLock = false;
                _appliedSoundscapePause = false;
            }

            if (releasePeak && _audioSessionService != null)
            {
                try { _audioSessionService.StopPeakMonitoring(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }

            var settings = _settingsManager.CurrentSettings.MeetingMode ?? new MeetingModeSettings();
            var sessionsSnapshot = GetSessionsSafe();

            IReadOnlyList<SelectiveRestoreDecision> decisions = Array.Empty<SelectiveRestoreDecision>();
            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                decisions = _ledger.EndSessionAndEvaluateRestore(sessionId, mut =>
                    ReadCurrentValueForLedger(mut, sessionsSnapshot, prevProfileId));
            }

            // Revert media actions according to ledger ownership decisions
            var sessionsToResume = new List<string>();
            foreach (var dec in decisions)
            {
                var mut = dec.Mutation;
                if (mut.TargetKind == MutationTargetKind.MediaPlayback)
                {
                    if (!allowAutoResume || !settings.AutoResumeAfterCall)
                        continue;

                    if (dec.ShouldRestore)
                    {
                        sessionsToResume.Add(mut.TargetId);
                    }
                    else
                    {
                        ResumeBlocked?.Invoke(this, dec.Reason);
                    }
                    continue;
                }

                if (!dec.ShouldRestore) continue;

                try
                {
                    switch (mut.TargetKind)
                    {
                        case MutationTargetKind.SessionVolume:
                            if (_audioSessionService != null &&
                                float.TryParse(mut.BeforeValue, NumberStyles.Float, CultureInfo.InvariantCulture, out float beforeAmp))
                            {
                                _audioSessionService.SetSessionVolume(mut.TargetId, Math.Clamp(beforeAmp, 0f, 1f), isTransient: true);
                            }
                            break;

                        case MutationTargetKind.SessionMute:
                            if (_audioSessionService != null)
                            {
                                bool beforeMuted = string.Equals(mut.BeforeValue, "Muted", StringComparison.OrdinalIgnoreCase);
                                _audioSessionService.SetSessionMute(mut.TargetId, beforeMuted);
                            }
                            break;
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }

            if (sessionsToResume.Count > 0 && _resumeCapturedSessionsAsync != null)
            {
                try
                {
                    var resumeTask = _resumeCapturedSessionsAsync(sessionsToResume.AsReadOnly());
                    if (resumeTask != null)
                    {
                        // Complete synchronously when tests return already-completed tasks; observe safely otherwise
                        if (!resumeTask.IsCompleted)
                            _ = ObserveFaultAsync(resumeTask);
                        else if (resumeTask.IsFaulted && resumeTask.Exception != null)
                            DiagnosticLogger.Instance.LogSwallowed(resumeTask.Exception);
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }

            // Revert Sub-action 1: Meeting Profile / devices (respecting manual user switch mid-call)
            if (restoreProfile)
            {
                var profileDecision = decisions.FirstOrDefault(d =>
                    d.Mutation.TargetKind == MutationTargetKind.PlaybackDevice &&
                    string.Equals(d.Mutation.TargetId, ProfileTargetId, StringComparison.OrdinalIgnoreCase));
                if (profileDecision == null || profileDecision.ShouldRestore)
                {
                    RestoreMeetingProfile(prevProfileId, prevRenderId, prevCaptureId);
                }
            }

            // Revert Sub-action 2: Mic Lock
            if (restoreMicLock)
            {
                RestoreMicLock(prevMicLockEnabled);
            }

            // Revert Sub-action 3: Soundscape
            if (restoreSoundscape && _setSoundscapeCallActive != null)
            {
                try { _setSoundscapeCallActive(false); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }

            _ = appliedAction;
            _ = prevApp;
            _ = prevDisplayName;
            _ = prevListenOnly;

            RaiseStateChanged();
        }

        private void ApplyPauseMusic(string sessionId)
        {
            if (_pauseAndCaptureSessionsAsync == null) return;

            try
            {
                var task = _pauseAndCaptureSessionsAsync();
                if (task == null) return;

                if (task.IsCompletedSuccessfully)
                {
                    RecordPausedSessions(sessionId, task.Result);
                }
                else
                {
                    _ = RecordPausedSessionsAsync(sessionId, task);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private async Task RecordPausedSessionsAsync(string sessionId, Task<IReadOnlyList<string>> task)
        {
            try
            {
                var pausedIds = await task.ConfigureAwait(false);
                if (RecordPausedSessions(sessionId, pausedIds))
                {
                    RaiseStateChanged();
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private bool RecordPausedSessions(string sessionId, IReadOnlyList<string>? pausedIds)
        {
            var distinct = (pausedIds ?? Array.Empty<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (distinct.Count == 0) return false;

            lock (_sync)
            {
                if (!_isMeetingActive || !string.Equals(_ledgerSessionId, sessionId, StringComparison.Ordinal))
                    return false;
                _pausedSessionIds = distinct;
            }

            foreach (var mediaId in distinct)
            {
                _ledger.RecordMutation(
                    sessionId,
                    ownerRuleId: OwnerRuleId,
                    targetKind: MutationTargetKind.MediaPlayback,
                    targetId: mediaId,
                    beforeValue: "Playing",
                    appliedValue: "Paused");
            }

            return true;
        }

        private void ApplyDuckToPercent(string sessionId, int duckTargetPercent, string? activeCallApp)
        {
            if (_audioSessionService == null) return;

            // Start peak monitoring ONLY while call is active (0% idle polling!)
            try
            {
                _audioSessionService.StartPeakMonitoring();
                lock (_sync) _ownsPeakMonitoring = true;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            var targetSessions = GetDuckOrMuteTargets(activeCallApp);
            if (targetSessions.Count == 0) return;

            int clampedTargetPercent = Math.Clamp(duckTargetPercent, 0, 100);
            float targetCapAmp = AudioMath.PercentToAmplitude(clampedTargetPercent);

            var duckPlan = new List<(AudioSessionGroupInfo Session, float BeforeAmp, float TargetAmp)>();
            foreach (var session in targetSessions)
            {
                float beforeAmp = Math.Clamp(session.Volume, 0f, 1f);
                float targetAmp = Math.Min(beforeAmp, targetCapAmp);

                _ledger.RecordMutation(
                    sessionId,
                    ownerRuleId: OwnerRuleId,
                    targetKind: MutationTargetKind.SessionVolume,
                    targetId: session.GroupKey,
                    beforeValue: beforeAmp.ToString("0.####", CultureInfo.InvariantCulture),
                    appliedValue: targetAmp.ToString("0.####", CultureInfo.InvariantCulture),
                    processId: session.PrimaryProcessId);

                lock (_sync)
                {
                    _duckedGroupKeysToProcess[session.GroupKey] = session.ProcessName;
                }

                duckPlan.Add((session, beforeAmp, targetAmp));
            }

            if (_duckFadeDurationMs <= 0)
            {
                foreach (var item in duckPlan)
                {
                    try { _audioSessionService.SetSessionVolume(item.Session.GroupKey, item.TargetAmp, isTransient: true); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                }
                return;
            }

            _ = RunSmoothDuckFadeAsync(sessionId, duckPlan, _duckFadeDurationMs);
        }

        private async Task RunSmoothDuckFadeAsync(
            string sessionId,
            List<(AudioSessionGroupInfo Session, float BeforeAmp, float TargetAmp)> plan,
            int durationMs)
        {
            const int steps = 6;
            int stepDelay = Math.Max(10, durationMs / steps);

            for (int step = 1; step <= steps; step++)
            {
                lock (_sync)
                {
                    if (!_isMeetingActive || !string.Equals(_ledgerSessionId, sessionId, StringComparison.Ordinal))
                        return;
                }

                double eased = AudioMath.EaseOutCubic((double)step / steps);
                foreach (var item in plan)
                {
                    float nextAmp = (float)(item.BeforeAmp + (item.TargetAmp - item.BeforeAmp) * eased);
                    try { _audioSessionService?.SetSessionVolume(item.Session.GroupKey, Math.Clamp(nextAmp, 0f, 1f), isTransient: true); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                }

                if (step < steps)
                {
                    try { await Task.Delay(stepDelay).ConfigureAwait(false); }
                    catch { return; }
                }
            }
        }

        private void ApplyMuteMedia(string sessionId, string? activeCallApp)
        {
            if (_audioSessionService == null) return;

            var targetSessions = GetDuckOrMuteTargets(activeCallApp);
            foreach (var session in targetSessions)
            {
                if (session.IsMuted) continue; // Never unmute something that was already muted!

                _ledger.RecordMutation(
                    sessionId,
                    ownerRuleId: OwnerRuleId,
                    targetKind: MutationTargetKind.SessionMute,
                    targetId: session.GroupKey,
                    beforeValue: "Unmuted",
                    appliedValue: "Muted",
                    processId: session.PrimaryProcessId);

                try { _audioSessionService.SetSessionMute(session.GroupKey, true); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
        }

        private void ApplyMeetingProfile(string sessionId, string meetingProfileId)
        {
            Func<string, bool>? activate = _activateProfileOverride ?? (_profileManager != null ? _profileManager.ActivateProfile : null);
            if (activate == null) return;

            string? prevProfileId = null;
            try
            {
                prevProfileId = _getActiveProfileIdOverride != null
                    ? _getActiveProfileIdOverride()
                    : _profileManager?.ActiveProfile?.Id;
            }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            string? prevRenderId = null;
            string? prevCaptureId = null;
            if (_deviceService != null)
            {
                try
                {
                    prevRenderId = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole)?.Id;
                    prevCaptureId = _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)?.Id
                                 ?? _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole)?.Id;
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }

            if (string.Equals(prevProfileId, meetingProfileId, StringComparison.OrdinalIgnoreCase))
                return;

            try
            {
                if (activate(meetingProfileId))
                {
                    lock (_sync)
                    {
                        _appliedProfileSwitch = true;
                        _previousProfileId = prevProfileId;
                        _previousRenderDeviceId = prevRenderId;
                        _previousCaptureDeviceId = prevCaptureId;
                    }

                    _ledger.RecordMutation(
                        sessionId,
                        ownerRuleId: OwnerRuleId,
                        targetKind: MutationTargetKind.PlaybackDevice,
                        targetId: ProfileTargetId,
                        beforeValue: prevProfileId ?? prevRenderId ?? string.Empty,
                        appliedValue: meetingProfileId);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void RestoreMeetingProfile(string? prevProfileId, string? prevRenderId, string? prevCaptureId)
        {
            try
            {
                Func<string, bool>? activate = _activateProfileOverride ?? (_profileManager != null ? _profileManager.ActivateProfile : null);
                if (!string.IsNullOrWhiteSpace(prevProfileId) && activate != null)
                {
                    activate(prevProfileId);
                    return;
                }

                if (_deviceService != null)
                {
                    if (!string.IsNullOrWhiteSpace(prevRenderId))
                        DeviceSwitch.SetOutput(_deviceService, prevRenderId, linkCommunications: true);
                    if (!string.IsNullOrWhiteSpace(prevCaptureId))
                        DeviceSwitch.SetInput(_deviceService, prevCaptureId);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void ApplyMicLock(string sessionId)
        {
            bool prevEnabled = _settingsManager.CurrentSettings.Devices.MicLockEnabled;
            lock (_sync)
            {
                _appliedMicLock = true;
                _previousMicLockEnabled = prevEnabled;
            }

            _ledger.RecordMutation(
                sessionId,
                ownerRuleId: OwnerRuleId,
                targetKind: MutationTargetKind.MicMute,
                targetId: MicLockTargetId,
                beforeValue: prevEnabled ? "Enabled" : "Disabled",
                appliedValue: "Enabled");

            try
            {
                if (_setMicLockActive != null)
                {
                    _setMicLockActive(true);
                }
                else
                {
                    _settingsManager.CurrentSettings.Devices.MicLockEnabled = true;
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void RestoreMicLock(bool prevMicLockEnabled)
        {
            try
            {
                if (_setMicLockActive != null)
                {
                    _setMicLockActive(prevMicLockEnabled);
                }
                else
                {
                    _settingsManager.CurrentSettings.Devices.MicLockEnabled = prevMicLockEnabled;
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private List<AudioSessionGroupInfo> GetDuckOrMuteTargets(string? activeCallApp)
        {
            var sessions = GetSessionsSafe();
            string normCallApp = CallDetectorService.NormalizeProcessName(activeCallApp);
            var targets = new List<AudioSessionGroupInfo>();

            foreach (var session in sessions)
            {
                if (string.Equals(session.GroupKey, "#systemsounds", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(session.ProcessName, "System Sounds", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(session.ProcessName, "#systemsounds", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string normProc = CallDetectorService.NormalizeProcessName(session.ProcessName);
                if (string.IsNullOrEmpty(normProc) ||
                    string.Equals(normProc, "quickaudioswitcher", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Never duck or mute the active call app itself
                if (!string.IsNullOrEmpty(normCallApp) &&
                    (string.Equals(normProc, normCallApp, StringComparison.OrdinalIgnoreCase) ||
                     (normCallApp == "msteams" && normProc is "ms-teams" or "teams")))
                {
                    continue;
                }

                targets.Add(session);
            }

            return targets;
        }

        private IReadOnlyList<AudioSessionGroupInfo> GetSessionsSafe()
        {
            if (_audioSessionService == null) return Array.Empty<AudioSessionGroupInfo>();
            try
            {
                return _audioSessionService.GetActiveSessions() ?? Array.Empty<AudioSessionGroupInfo>();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return Array.Empty<AudioSessionGroupInfo>();
            }
        }

        private string? ReadCurrentValueForLedger(
            OwnedSessionMutation mut,
            IReadOnlyList<AudioSessionGroupInfo> sessions,
            string? prevProfileId)
        {
            switch (mut.TargetKind)
            {
                case MutationTargetKind.MediaPlayback:
                    return "Paused";

                case MutationTargetKind.SessionVolume:
                {
                    var s = sessions.FirstOrDefault(x =>
                        string.Equals(x.GroupKey, mut.TargetId, StringComparison.OrdinalIgnoreCase));
                    return s?.Volume.ToString("0.####", CultureInfo.InvariantCulture);
                }

                case MutationTargetKind.SessionMute:
                {
                    var s = sessions.FirstOrDefault(x =>
                        string.Equals(x.GroupKey, mut.TargetId, StringComparison.OrdinalIgnoreCase));
                    return s == null ? null : (s.IsMuted ? "Muted" : "Unmuted");
                }

                case MutationTargetKind.PlaybackDevice:
                    if (string.Equals(mut.TargetId, ProfileTargetId, StringComparison.OrdinalIgnoreCase))
                    {
                        return _getActiveProfileIdOverride != null
                            ? _getActiveProfileIdOverride()
                            : (_profileManager?.ActiveProfile?.Id ?? prevProfileId);
                    }
                    return null;

                default:
                    return null;
            }
        }

        private void RaiseStateChanged()
        {
            MeetingModeStateChangedEventArgs args;
            lock (_sync)
            {
                args = new MeetingModeStateChangedEventArgs(
                    _isMeetingActive,
                    _activeCallApp,
                    _activeCallDisplayName,
                    _isListenOnly,
                    _appliedMediaAction,
                    _pausedSessionIds.ToList().AsReadOnly());
            }

            MeetingStateChanged?.Invoke(this, args);
        }

        private static async Task ObserveFaultAsync(Task task)
        {
            try { await task.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            GC.SuppressFinalize(this);
        }
    }
}
