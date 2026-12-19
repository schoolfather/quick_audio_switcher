using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Implements Soft Focus (ducking all other active non-muted per-app sessions to 15%) and
    /// Reset All to 100%, backed by <see cref="SessionOwnershipLedger"/> for safe selective restore
    /// and crash-journal recovery.
    /// </summary>
    public sealed class AppFocusMixerService : IAppFocusMixerService
    {
        public const float SoftFocusDuckVolume = 0.15f;
        private const float VolumeTolerance = 0.015f;
        private const float DuckThreshold = SoftFocusDuckVolume + 0.005f;
        private const string OwnerRuleId = "app-focus-mixer";

        private readonly IAudioSessionService _audioSessionService;
        private readonly SessionOwnershipLedger? _sessionLedger;
        private readonly IForegroundWindowResolver _foregroundResolver;
        private readonly Func<string?>? _foregroundProcessProvider;
        private readonly object _lock = new();
        private readonly Dictionary<string, float> _duckedBaselines = new(StringComparer.OrdinalIgnoreCase);

        private bool _isFocusActive;
        private string? _focusedProcessKey;
        private string? _focusedDisplayName;
        private string? _activeLedgerSessionId;
        private bool _disposed;

        public event EventHandler? FocusStateChanged;

        public AppFocusMixerService(
            IAudioSessionService audioSessionService,
            SessionOwnershipLedger? sessionLedger = null,
            IForegroundWindowResolver? foregroundResolver = null,
            Func<string?>? foregroundProcessProvider = null)
        {
            _audioSessionService = audioSessionService ?? throw new ArgumentNullException(nameof(audioSessionService));
            _sessionLedger = sessionLedger;
            _foregroundResolver = foregroundResolver ?? new ForegroundWindowResolver();
            _foregroundProcessProvider = foregroundProcessProvider;
        }

        public bool IsFocusActive
        {
            get { lock (_lock) return _isFocusActive; }
        }

        public string? FocusedProcessKey
        {
            get { lock (_lock) return _focusedProcessKey; }
        }

        public string? FocusedDisplayName
        {
            get { lock (_lock) return _focusedDisplayName; }
        }

        public bool ToggleFocus(string processKey, string displayName)
        {
            if (string.IsNullOrWhiteSpace(processKey))
                return false;

            string normalizedKey = NormalizeKey(processKey);
            if (string.IsNullOrEmpty(normalizedKey))
                return false;

            bool shouldExitFirst = false;
            bool isSameTarget = false;

            lock (_lock)
            {
                if (_disposed) return false;
                if (_isFocusActive)
                {
                    shouldExitFirst = true;
                    isSameTarget = KeysMatch(_focusedProcessKey, normalizedKey);
                }
            }

            if (shouldExitFirst)
            {
                ExitFocus();
                if (isSameTarget)
                {
                    return false;
                }
            }

            string resolvedDisplayName = string.IsNullOrWhiteSpace(displayName) ? normalizedKey : displayName.Trim();
            EnterFocus(normalizedKey, resolvedDisplayName);
            return true;
        }

        public void ExitFocus()
        {
            string? ledgerSessionId;
            Dictionary<string, float> baselines;

            lock (_lock)
            {
                if (!_isFocusActive && _activeLedgerSessionId == null && _duckedBaselines.Count == 0)
                    return;

                ledgerSessionId = _activeLedgerSessionId;
                baselines = new Dictionary<string, float>(_duckedBaselines, StringComparer.OrdinalIgnoreCase);

                _isFocusActive = false;
                _focusedProcessKey = null;
                _focusedDisplayName = null;
                _activeLedgerSessionId = null;
                _duckedBaselines.Clear();
            }

            RestoreDuckedSessions(ledgerSessionId, baselines);
            RaiseFocusStateChanged();
        }

        public void ResetAllToFullVolume()
        {
            if (IsFocusActive)
            {
                ExitFocus();
            }

            IReadOnlyList<AudioSessionGroupInfo> activeSessions;
            try
            {
                activeSessions = _audioSessionService.GetActiveSessions();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return;
            }

            foreach (var session in activeSessions)
            {
                try
                {
                    // Keep user mute state intact; only reset volume to 100% (1.0f).
                    _audioSessionService.SetSessionVolume(session.GroupKey, 1.0f, isTransient: false);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }
        }

        public bool ToggleFocusForForegroundApp(out string? appName, out bool isNowFocused)
        {
            appName = null;
            isNowFocused = false;

            IReadOnlyList<AudioSessionGroupInfo> activeSessions;
            try
            {
                activeSessions = _audioSessionService.GetActiveSessions();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return false;
            }

            AudioSessionGroupInfo? matched = ResolveForegroundSession(activeSessions);
            if (matched != null)
            {
                bool nowFocused = ToggleFocus(matched.GroupKey, matched.DisplayName);
                isNowFocused = nowFocused;
                appName = nowFocused ? (FocusedDisplayName ?? matched.DisplayName) : matched.DisplayName;
                return true;
            }

            // Ergonomic fallback: if focus is already active and the user triggers the hotkey
            // while focused on a non-audio window (e.g. Desktop or SoundBar), exit focus cleanly.
            if (IsFocusActive)
            {
                string? previousDisplayName = FocusedDisplayName;
                ExitFocus();
                appName = previousDisplayName;
                isNowFocused = false;
                return true;
            }

            return false;
        }

        public void Dispose()
        {
            bool shouldExit;
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                shouldExit = _isFocusActive || _activeLedgerSessionId != null || _duckedBaselines.Count > 0;
            }

            if (shouldExit)
            {
                ExitFocus();
            }
        }

        private void EnterFocus(string normalizedKey, string displayName)
        {
            IReadOnlyList<AudioSessionGroupInfo> activeSessions;
            try
            {
                activeSessions = _audioSessionService.GetActiveSessions();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                activeSessions = Array.Empty<AudioSessionGroupInfo>();
            }

            string? ledgerSessionId = _sessionLedger != null ? $"app-focus:{Guid.NewGuid():N}" : null;
            if (_sessionLedger != null && ledgerSessionId != null)
            {
                _sessionLedger.BeginSession(ledgerSessionId);
            }

            var duckedNow = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            string appliedStr = SoftFocusDuckVolume.ToString("0.###", CultureInfo.InvariantCulture);

            foreach (var session in activeSessions)
            {
                if (SessionMatchesKey(session, normalizedKey))
                    continue;

                // Never touch user-muted apps and never unmute them on restore.
                if (session.IsMuted)
                    continue;

                if (session.Volume <= DuckThreshold)
                    continue;

                float beforeVol = Math.Clamp(session.Volume, 0f, 1f);
                try
                {
                    _audioSessionService.SetSessionVolume(session.GroupKey, SoftFocusDuckVolume, isTransient: true);
                    duckedNow[session.GroupKey] = beforeVol;

                    if (_sessionLedger != null && ledgerSessionId != null)
                    {
                        _sessionLedger.RecordMutation(
                            ledgerSessionId,
                            ownerRuleId: OwnerRuleId,
                            targetKind: MutationTargetKind.SessionVolume,
                            targetId: session.GroupKey,
                            beforeValue: beforeVol.ToString("0.###", CultureInfo.InvariantCulture),
                            appliedValue: appliedStr,
                            processId: session.PrimaryProcessId);
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }

            lock (_lock)
            {
                _isFocusActive = true;
                _focusedProcessKey = normalizedKey;
                _focusedDisplayName = displayName;
                _activeLedgerSessionId = ledgerSessionId;
                _duckedBaselines.Clear();
                foreach (var kvp in duckedNow)
                {
                    _duckedBaselines[kvp.Key] = kvp.Value;
                }
            }

            RaiseFocusStateChanged();
        }

        private void RestoreDuckedSessions(string? ledgerSessionId, Dictionary<string, float> baselines)
        {
            IReadOnlyList<AudioSessionGroupInfo> activeSessions;
            try
            {
                activeSessions = _audioSessionService.GetActiveSessions();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                activeSessions = Array.Empty<AudioSessionGroupInfo>();
            }

            var liveByKey = new Dictionary<string, AudioSessionGroupInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in activeSessions)
            {
                liveByKey[s.GroupKey] = s;
            }

            if (_sessionLedger != null && !string.IsNullOrWhiteSpace(ledgerSessionId))
            {
                var decisions = _sessionLedger.EndSessionAndEvaluateRestore(ledgerSessionId, mut =>
                {
                    if (liveByKey.TryGetValue(mut.TargetId, out var live))
                    {
                        return live.Volume.ToString("0.###", CultureInfo.InvariantCulture);
                    }
                    return null;
                });

                foreach (var decision in decisions)
                {
                    if (!decision.ShouldRestore)
                        continue;

                    if (!liveByKey.TryGetValue(decision.Mutation.TargetId, out var live))
                        continue;

                    if (!float.TryParse(decision.Mutation.BeforeValue, NumberStyles.Float, CultureInfo.InvariantCulture, out float beforeVol))
                        continue;

                    try
                    {
                        // Only restore volume; never unmute a session the user muted while focused.
                        _audioSessionService.SetSessionVolume(live.GroupKey, Math.Clamp(beforeVol, 0f, 1f), isTransient: true);
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogSwallowed(ex);
                    }
                }
                return;
            }

            // Fallback selective restore when no SessionOwnershipLedger is attached.
            foreach (var (groupKey, beforeVol) in baselines)
            {
                if (!liveByKey.TryGetValue(groupKey, out var live))
                    continue;

                if (Math.Abs(live.Volume - SoftFocusDuckVolume) >= VolumeTolerance)
                    continue;

                try
                {
                    _audioSessionService.SetSessionVolume(live.GroupKey, Math.Clamp(beforeVol, 0f, 1f), isTransient: true);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }
        }

        private AudioSessionGroupInfo? ResolveForegroundSession(IReadOnlyList<AudioSessionGroupInfo> activeSessions)
        {
            if (activeSessions.Count == 0)
                return null;

            try
            {
                int resolvedPid = _foregroundResolver.ResolveActiveSessionProcessId(activeSessions);
                if (resolvedPid > 0)
                {
                    var byPid = activeSessions.FirstOrDefault(s =>
                        s.PrimaryProcessId == resolvedPid ||
                        (s.ProcessIds != null && s.ProcessIds.Contains(resolvedPid)));
                    if (byPid != null && !IsSelfProcess(byPid.ProcessName))
                        return byPid;
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            string? procName = null;
            try
            {
                procName = _foregroundProcessProvider?.Invoke();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            if (string.IsNullOrWhiteSpace(procName))
            {
                try
                {
                    var (_, _, fgName) = _foregroundResolver.GetForegroundWindowInfo();
                    procName = fgName;
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }

            if (string.IsNullOrWhiteSpace(procName) ||
                string.Equals(procName, "Unknown", StringComparison.OrdinalIgnoreCase) ||
                IsSelfProcess(procName))
            {
                return null;
            }

            string normalized = NormalizeKey(procName);
            return activeSessions.FirstOrDefault(s => SessionMatchesKey(s, normalized));
        }

        private void RaiseFocusStateChanged()
        {
            try
            {
                FocusStateChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private static bool IsSelfProcess(string? processName)
        {
            if (string.IsNullOrWhiteSpace(processName)) return false;
            string clean = NormalizeKey(processName);
            return string.Equals(clean, "QuickAudioSwitcher", StringComparison.OrdinalIgnoreCase);
        }

        private static bool SessionMatchesKey(AudioSessionGroupInfo session, string normalizedKey)
        {
            return KeysMatch(session.GroupKey, normalizedKey) ||
                   KeysMatch(session.ProcessName, normalizedKey);
        }

        private static bool KeysMatch(string? a, string? b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
                return false;
            return string.Equals(NormalizeKey(a), NormalizeKey(b), StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeKey(string key)
        {
            string trimmed = key.Trim();
            if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = Path.GetFileNameWithoutExtension(trimmed);
            }
            return trimmed;
        }
    }
}
