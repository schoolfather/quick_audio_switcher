using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public enum MutationTargetKind
    {
        PlaybackDevice,
        CaptureDevice,
        SessionVolume,
        SessionMute,
        MediaPlayback,
        AppRoute,
        MicMute
    }

    public sealed record OwnedSessionMutation(
        string SessionId,
        string OwnerRuleId,
        MutationTargetKind TargetKind,
        string TargetId,
        int? ProcessId,
        string BeforeValue,
        string AppliedValue,
        DateTime AppliedAtUtc);

    public sealed record SelectiveRestoreDecision(
        OwnedSessionMutation Mutation,
        bool ShouldRestore,
        string Reason);

    /// <summary>
    /// Tracks every automated audio mutation (Call Autopilot, Game Rules, Solo Focus, Audio DND)
    /// with atomic disk journaling so selective restore:
    /// 1. Only reverts values that still match what QAS applied (respects manual user edits).
    /// 2. Never auto-unmutes a microphone that was already muted before the session.
    /// 3. Never auto-resumes media through external speakers if headphones were unplugged mid-session.
    /// 4. Waits until all overlapping sessions (e.g. 2 simultaneous calls) finish before restoring.
    /// </summary>
    public sealed class SessionOwnershipLedger
    {
        private readonly object _lock = new();
        private readonly List<OwnedSessionMutation> _mutations = [];
        private readonly HashSet<string> _activeSessionIds = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _outputUnpluggedDuringSessions = new(StringComparer.OrdinalIgnoreCase);
        private readonly string? _journalPath;

        public SessionOwnershipLedger(string? journalPath = null)
        {
            _journalPath = journalPath;
            LoadJournalIfPresent();
        }

        public int ActiveSessionCount
        {
            get { lock (_lock) return _activeSessionIds.Count; }
        }

        public bool HasOrphanedMutations
        {
            get
            {
                lock (_lock)
                {
                    return _mutations.Any(m => !_activeSessionIds.Contains(m.SessionId));
                }
            }
        }

        public IReadOnlyList<OwnedSessionMutation> Snapshot()
        {
            lock (_lock) return _mutations.ToList();
        }

        public void BeginSession(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return;
            lock (_lock)
            {
                _activeSessionIds.Add(sessionId);
                PersistJournalLocked();
            }
        }

        /// <summary>
        /// Marks that the active output device (e.g. headphones) was unplugged while sessions were active.
        /// Prevents post-session media auto-resume from blasting external speakers (Release Blocker #4).
        /// </summary>
        public void NotifyOutputDisconnected()
        {
            lock (_lock)
            {
                foreach (var sid in _activeSessionIds)
                {
                    _outputUnpluggedDuringSessions.Add(sid);
                }
                PersistJournalLocked();
            }
        }

        public void RecordMutation(
            string sessionId,
            string ownerRuleId,
            MutationTargetKind targetKind,
            string targetId,
            string beforeValue,
            string appliedValue,
            int? processId = null)
        {
            if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(targetId)) return;

            lock (_lock)
            {
                _activeSessionIds.Add(sessionId);
                // Keep earliest BeforeValue if the same target is mutated twice inside one session
                int existingIdx = _mutations.FindIndex(m =>
                    string.Equals(m.SessionId, sessionId, StringComparison.OrdinalIgnoreCase) &&
                    m.TargetKind == targetKind &&
                    string.Equals(m.TargetId, targetId, StringComparison.OrdinalIgnoreCase));

                if (existingIdx >= 0)
                {
                    var prev = _mutations[existingIdx];
                    _mutations[existingIdx] = prev with
                    {
                        AppliedValue = appliedValue,
                        AppliedAtUtc = DateTime.UtcNow
                    };
                }
                else
                {
                    _mutations.Add(new OwnedSessionMutation(
                        sessionId,
                        ownerRuleId,
                        targetKind,
                        targetId,
                        processId,
                        beforeValue,
                        appliedValue,
                        DateTime.UtcNow));
                }

                PersistJournalLocked();
            }
        }

        /// <summary>
        /// Ends a session and computes selective restore decisions for each mutation owned by that session.
        /// If another overlapping session still owns the same target, restoration is deferred.
        /// </summary>
        public IReadOnlyList<SelectiveRestoreDecision> EndSessionAndEvaluateRestore(
            string sessionId,
            Func<OwnedSessionMutation, string?> readCurrentValue)
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return Array.Empty<SelectiveRestoreDecision>();

            bool outputWasUnplugged;
            List<(OwnedSessionMutation Mutation, bool StillOwnedByAnother)> ownedWithOverlap;

            lock (_lock)
            {
                _activeSessionIds.Remove(sessionId);
                outputWasUnplugged = _outputUnpluggedDuringSessions.Remove(sessionId);

                var owned = _mutations
                    .Where(m => string.Equals(m.SessionId, sessionId, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                _mutations.RemoveAll(m => string.Equals(m.SessionId, sessionId, StringComparison.OrdinalIgnoreCase));

                ownedWithOverlap = new List<(OwnedSessionMutation, bool)>(owned.Count);
                foreach (var mut in owned)
                {
                    bool stillOwnedByAnother = _mutations.Any(other =>
                        _activeSessionIds.Contains(other.SessionId) &&
                        other.TargetKind == mut.TargetKind &&
                        string.Equals(other.TargetId, mut.TargetId, StringComparison.OrdinalIgnoreCase));
                    ownedWithOverlap.Add((mut, stillOwnedByAnother));
                }

                PersistJournalLocked();
            }

            var decisions = new List<SelectiveRestoreDecision>(ownedWithOverlap.Count);
            foreach (var (mut, stillOwnedByAnother) in ownedWithOverlap)
            {
                // 1. Overlapping session still active for the same target -> wait
                if (stillOwnedByAnother)
                {
                    decisions.Add(new SelectiveRestoreDecision(mut, false, "deferred_overlapping_session"));
                    continue;
                }

                // 2. Release Blocker #4: never auto-resume media after headphones unplugged
                if (mut.TargetKind == MutationTargetKind.MediaPlayback &&
                    string.Equals(mut.BeforeValue, "Playing", StringComparison.OrdinalIgnoreCase) &&
                    outputWasUnplugged)
                {
                    decisions.Add(new SelectiveRestoreDecision(mut, false, "blocked_output_disconnected"));
                    continue;
                }

                // 3. Release Blocker #3: never unmute mic if it was muted before the session
                if (mut.TargetKind == MutationTargetKind.MicMute &&
                    string.Equals(mut.BeforeValue, "Muted", StringComparison.OrdinalIgnoreCase))
                {
                    decisions.Add(new SelectiveRestoreDecision(mut, false, "keep_mic_muted"));
                    continue;
                }

                // 4. Selective ownership check: only revert if current live value still matches AppliedValue
                string? liveValue = readCurrentValue?.Invoke(mut);
                if (liveValue != null && !ValuesMatch(liveValue, mut.AppliedValue))
                {
                    decisions.Add(new SelectiveRestoreDecision(mut, false, "user_manually_changed"));
                    continue;
                }

                decisions.Add(new SelectiveRestoreDecision(mut, true, "restore_owned_value"));
            }

            return decisions;
        }

        /// <summary>
        /// Evaluates mutations loaded from a prior run's crash journal (sessions not active in this process)
        /// and clears them from the journal. Never auto-resumes media playback or unmutes a muted microphone.
        /// </summary>
        public IReadOnlyList<SelectiveRestoreDecision> RecoverOrphanedSessions(
            Func<OwnedSessionMutation, string?> readCurrentValue)
        {
            List<OwnedSessionMutation> orphaned;
            lock (_lock)
            {
                orphaned = _mutations
                    .Where(m => !_activeSessionIds.Contains(m.SessionId))
                    .ToList();

                if (orphaned.Count == 0)
                    return Array.Empty<SelectiveRestoreDecision>();

                _mutations.RemoveAll(m => !_activeSessionIds.Contains(m.SessionId));
                PersistJournalLocked();
            }

            var decisions = new List<SelectiveRestoreDecision>(orphaned.Count);
            foreach (var mut in orphaned)
            {
                if (mut.TargetKind == MutationTargetKind.MediaPlayback)
                {
                    decisions.Add(new SelectiveRestoreDecision(mut, false, "skip_media_resume_on_crash_recovery"));
                    continue;
                }

                if (mut.TargetKind == MutationTargetKind.MicMute &&
                    string.Equals(mut.BeforeValue, "Muted", StringComparison.OrdinalIgnoreCase))
                {
                    decisions.Add(new SelectiveRestoreDecision(mut, false, "keep_mic_muted"));
                    continue;
                }

                string? liveValue = readCurrentValue?.Invoke(mut);
                if (liveValue == null)
                {
                    decisions.Add(new SelectiveRestoreDecision(mut, false, "target_unavailable"));
                    continue;
                }

                if (mut.TargetKind == MutationTargetKind.MicMute &&
                    string.Equals(liveValue, "Muted", StringComparison.OrdinalIgnoreCase))
                {
                    decisions.Add(new SelectiveRestoreDecision(mut, false, "keep_mic_muted_on_crash_recovery"));
                    continue;
                }

                if (!ValuesMatch(liveValue, mut.AppliedValue))
                {
                    decisions.Add(new SelectiveRestoreDecision(mut, false, "user_manually_changed"));
                    continue;
                }

                decisions.Add(new SelectiveRestoreDecision(mut, true, "recover_crashed_session"));
            }

            return decisions;
        }

        /// <summary>
        /// End-to-end crash-journal recovery on startup: inspects live devices/sessions once, evaluates each
        /// orphaned mutation selectively, and restores only values still matching what QAS applied before the crash.
        /// </summary>
        public IReadOnlyList<SelectiveRestoreDecision> RecoverOrphanedSessions(
            IAudioDeviceService? devices,
            IAudioSessionService? sessions,
            IAudioRoutingService? routing = null)
        {
            if (!HasOrphanedMutations)
                return Array.Empty<SelectiveRestoreDecision>();

            IReadOnlyList<AudioDeviceInfo> renderDevices = Array.Empty<AudioDeviceInfo>();
            IReadOnlyList<AudioDeviceInfo> captureDevices = Array.Empty<AudioDeviceInfo>();
            AudioDeviceInfo? defaultRender = null;
            AudioDeviceInfo? defaultCapture = null;
            IReadOnlyList<AudioSessionGroupInfo> activeSessions = Array.Empty<AudioSessionGroupInfo>();

            if (devices != null)
            {
                try
                {
                    renderDevices = devices.GetActiveDevices(EDataFlow.eRender);
                    captureDevices = devices.GetActiveDevices(EDataFlow.eCapture);
                    defaultRender = devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)
                                 ?? devices.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole);
                    defaultCapture = devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                                  ?? devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }

            if (sessions != null)
            {
                try
                {
                    activeSessions = sessions.GetActiveSessions();
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }

            AudioSessionGroupInfo? FindSession(string targetId) =>
                activeSessions.FirstOrDefault(s =>
                    string.Equals(s.GroupKey, targetId, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(s.ProcessName, targetId, StringComparison.OrdinalIgnoreCase));

            var decisions = RecoverOrphanedSessions(mut =>
            {
                switch (mut.TargetKind)
                {
                    case MutationTargetKind.PlaybackDevice:
                        return defaultRender?.Id;

                    case MutationTargetKind.CaptureDevice:
                        return defaultCapture?.Id;

                    case MutationTargetKind.MicMute:
                    {
                        var mic = captureDevices.FirstOrDefault(d =>
                            string.Equals(d.Id, mut.TargetId, StringComparison.OrdinalIgnoreCase)) ?? defaultCapture;
                        return mic == null ? null : (mic.IsMuted ? "Muted" : "Unmuted");
                    }

                    case MutationTargetKind.SessionVolume:
                    {
                        var s = FindSession(mut.TargetId);
                        return s?.Volume.ToString("0.###", CultureInfo.InvariantCulture);
                    }

                    case MutationTargetKind.SessionMute:
                    {
                        var s = FindSession(mut.TargetId);
                        return s == null ? null : (s.IsMuted ? "Muted" : "Unmuted");
                    }

                    case MutationTargetKind.AppRoute:
                        return routing?.IsRoutingSupported == true ? routing.GetProcessRoute(mut.TargetId) : null;

                    default:
                        return null;
                }
            });

            foreach (var dec in decisions)
            {
                if (!dec.ShouldRestore) continue;
                var mut = dec.Mutation;

                try
                {
                    switch (mut.TargetKind)
                    {
                        case MutationTargetKind.PlaybackDevice:
                            if (devices != null && !string.IsNullOrWhiteSpace(mut.BeforeValue) &&
                                renderDevices.Any(d => string.Equals(d.Id, mut.BeforeValue, StringComparison.OrdinalIgnoreCase)))
                            {
                                DeviceSwitch.SetOutput(devices, mut.BeforeValue, linkCommunications: false);
                            }
                            break;

                        case MutationTargetKind.CaptureDevice:
                            if (devices != null && !string.IsNullOrWhiteSpace(mut.BeforeValue) &&
                                captureDevices.Any(d => string.Equals(d.Id, mut.BeforeValue, StringComparison.OrdinalIgnoreCase)))
                            {
                                DeviceSwitch.SetInput(devices, mut.BeforeValue);
                            }
                            break;

                        case MutationTargetKind.SessionVolume:
                            if (sessions != null &&
                                FindSession(mut.TargetId) is { } volSession &&
                                float.TryParse(mut.BeforeValue, NumberStyles.Float, CultureInfo.InvariantCulture, out float beforeVol))
                            {
                                sessions.SetSessionVolume(volSession.GroupKey, Math.Clamp(beforeVol, 0f, 1f), isTransient: true);
                            }
                            break;

                        case MutationTargetKind.SessionMute:
                            if (sessions != null && FindSession(mut.TargetId) is { } muteSession)
                            {
                                bool beforeMuted = string.Equals(mut.BeforeValue, "Muted", StringComparison.OrdinalIgnoreCase);
                                sessions.SetSessionMute(muteSession.GroupKey, beforeMuted);
                            }
                            break;

                        case MutationTargetKind.AppRoute:
                            if (routing?.IsRoutingSupported == true)
                            {
                                if (string.IsNullOrWhiteSpace(mut.BeforeValue))
                                {
                                    routing.UnrouteProcess(mut.TargetId, persist: false);
                                }
                                else if (renderDevices.Any(d => string.Equals(d.Id, mut.BeforeValue, StringComparison.OrdinalIgnoreCase)))
                                {
                                    routing.RouteProcess(mut.TargetId, mut.BeforeValue, persist: false);
                                }
                            }
                            break;
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }

            return decisions;
        }

        private static bool ValuesMatch(string a, string b)
        {
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
            if (float.TryParse(a, System.Globalization.CultureInfo.InvariantCulture, out float fa) &&
                float.TryParse(b, System.Globalization.CultureInfo.InvariantCulture, out float fb))
            {
                return Math.Abs(fa - fb) < 0.015f;
            }
            return false;
        }

        private void LoadJournalIfPresent()
        {
            if (string.IsNullOrWhiteSpace(_journalPath) || !File.Exists(_journalPath)) return;
            try
            {
                var json = File.ReadAllText(_journalPath);
                var data = JsonSerializer.Deserialize<List<OwnedSessionMutation>>(json);
                if (data is { Count: > 0 })
                {
                    _mutations.AddRange(data);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void PersistJournalLocked()
        {
            if (string.IsNullOrWhiteSpace(_journalPath)) return;
            try
            {
                if (_mutations.Count == 0)
                {
                    if (File.Exists(_journalPath)) File.Delete(_journalPath);
                    return;
                }
                string json = JsonSerializer.Serialize(_mutations);
                AtomicFile.WriteAllText(_journalPath, json);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }
    }
}
