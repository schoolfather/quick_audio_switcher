using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public enum SoundPresetMode
    {
        Off = 0,
        Music = 1,
        FpsGaming = 2,
        PodcastVoice = 3,
        NightMode = 4
    }

    public interface ISoundEnhancerService : IDisposable
    {
        SoundPresetMode ActiveMode { get; }
        int NightModeCeilingPercent { get; set; }
        event EventHandler<SoundPresetMode>? ModeChanged;
        void SetMode(SoundPresetMode mode);
        void SetModeByName(string? modeName);
        void ProcessNightModeTick();
        void OpenDeviceEnhancementsDialog();
    }

    /// <summary>
    /// 100% user-mode SoundLab enhancer (zero kernel drivers):
    /// - NightMode: real-time dynamic peak compression (60ms timer ONLY while NightMode is active)
    /// - FpsGaming: enables Spatial Audio if available, gently prioritizes game/voice sessions
    /// - PodcastVoice: turns off Spatial reverb, focuses voice/browser sessions
    /// - Music / Off: restores natural 100% session dynamics cleanly
    /// </summary>
    public sealed class SoundEnhancerService : ISoundEnhancerService
    {
        private const string LedgerSessionId = "soundlab-enhancer";
        private const int NightModeTickIntervalMs = 60;

        private static readonly string[] VoiceAndBrowserHints =
        [
            "discord", "zoom", "teams", "ms-teams", "slack", "skype", "obs",
            "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "spotify", "podcast"
        ];

        private static readonly string[] BackgroundMediaHints =
        [
            "spotify", "vlc", "itunes", "music", "foobar", "wmplayer", "aimp", "tidal", "deezer"
        ];

        private readonly IAudioSessionService _sessionService;
        private readonly ISpatialAudioService? _spatialAudioService;
        private readonly SettingsManager? _settingsManager;
        private readonly SessionOwnershipLedger? _ledger;
        private readonly object _lock = new();

        private readonly Dictionary<string, float> _originalVolumes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _currentAppliedVolumes = new(StringComparer.OrdinalIgnoreCase);

        private SoundPresetMode _activeMode = SoundPresetMode.Off;
        private int _nightModeCeilingPercent = 65;
        private bool? _spatialStateBeforeMode;
        private Timer? _nightModeTimer;
        private int _nightTickInProgress;
        private bool _ownsPeakMonitoring;
        private bool _disposed;

        public event EventHandler<SoundPresetMode>? ModeChanged;

        public SoundEnhancerService(
            IAudioSessionService sessionService,
            ISpatialAudioService? spatialAudioService = null,
            SettingsManager? settingsManager = null,
            SessionOwnershipLedger? ledger = null)
        {
            _sessionService = sessionService ?? throw new ArgumentNullException(nameof(sessionService));
            _spatialAudioService = spatialAudioService;
            _settingsManager = settingsManager;
            _ledger = ledger;

            if (_settingsManager != null)
            {
                var lab = _settingsManager.CurrentSettings.SoundLab;
                _nightModeCeilingPercent = Math.Clamp(lab.NightModeCeilingPercent, 20, 95);
                if (Enum.TryParse<SoundPresetMode>(lab.ActiveSoundMode, ignoreCase: true, out var savedMode) &&
                    savedMode != SoundPresetMode.Off)
                {
                    SetMode(savedMode);
                }
            }
        }

        public SoundPresetMode ActiveMode
        {
            get { lock (_lock) return _activeMode; }
        }

        public int NightModeCeilingPercent
        {
            get { lock (_lock) return _nightModeCeilingPercent; }
            set
            {
                int clamped = Math.Clamp(value, 20, 95);
                lock (_lock)
                {
                    _nightModeCeilingPercent = clamped;
                }
                if (_settingsManager != null)
                {
                    _settingsManager.CurrentSettings.SoundLab.NightModeCeilingPercent = clamped;
                }
            }
        }

        public void SetModeByName(string? modeName)
        {
            if (string.IsNullOrWhiteSpace(modeName) ||
                !Enum.TryParse<SoundPresetMode>(modeName.Trim(), ignoreCase: true, out var parsed))
            {
                SetMode(SoundPresetMode.Off);
                return;
            }
            SetMode(parsed);
        }

        public void SetMode(SoundPresetMode mode)
        {
            bool changed;
            lock (_lock)
            {
                if (_disposed) return;
                changed = _activeMode != mode;

                // Always stop NightMode timer before transitioning
                StopNightModeTimerLocked();

                // Restore any prior session volume modifications cleanly
                RestoreOriginalVolumesLocked();

                _activeMode = mode;

                switch (mode)
                {
                    case SoundPresetMode.Off:
                    case SoundPresetMode.Music:
                        RestoreSpatialStateLocked();
                        break;

                    case SoundPresetMode.FpsGaming:
                        ApplySpatialForModeLocked(enableSpatial: true);
                        ApplyFpsGamingMixLocked();
                        break;

                    case SoundPresetMode.PodcastVoice:
                        ApplySpatialForModeLocked(enableSpatial: false);
                        ApplyPodcastVoiceMixLocked();
                        break;

                    case SoundPresetMode.NightMode:
                        RestoreSpatialStateLocked();
                        StartNightModeTimerLocked();
                        break;
                }
            }

            if (_settingsManager != null)
            {
                var lab = _settingsManager.CurrentSettings.SoundLab;
                string modeStr = mode.ToString();
                if (!string.Equals(lab.ActiveSoundMode, modeStr, StringComparison.Ordinal))
                {
                    lab.ActiveSoundMode = modeStr;
                    _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
                }
            }

            if (changed)
            {
                try
                {
                    ModeChanged?.Invoke(this, mode);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogError("[SoundEnhancer] ModeChanged subscriber error", ex);
                }
            }
        }

        /// <summary>
        /// Runs a single Night Mode dynamic peak compression tick.
        /// Public so unit tests can drive compression deterministically without sleeping on timers.
        /// </summary>
        public void ProcessNightModeTick()
        {
            if (Interlocked.CompareExchange(ref _nightTickInProgress, 1, 0) != 0)
            {
                return;
            }

            try
            {
                lock (_lock)
                {
                    if (_disposed || _activeMode != SoundPresetMode.NightMode) return;

                    IReadOnlyList<AudioSessionGroupInfo> sessions;
                    try
                    {
                        sessions = _sessionService.GetActiveSessions();
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogSwallowed(ex);
                        return;
                    }

                    float ceiling = Math.Clamp(_nightModeCeilingPercent, 20, 95) / 100f;

                    foreach (var session in sessions)
                    {
                        if (IsSystemOrSelfSession(session)) continue;

                        float peak = session.PeakValue;
                        if (peak > ceiling)
                        {
                            if (!_originalVolumes.TryGetValue(session.GroupKey, out float originalVol))
                            {
                                originalVol = Math.Clamp(session.Volume, 0f, 1f);
                                _originalVolumes[session.GroupKey] = originalVol;
                                _currentAppliedVolumes[session.GroupKey] = originalVol;
                            }

                            // Target compressed volume scales down proportionally to keep effective peak near ceiling
                            float ratio = ceiling / Math.Max(peak, 0.001f);
                            float targetVol = Math.Clamp(originalVol * ratio, 0.05f, originalVol);
                            float currentVol = _currentAppliedVolumes.TryGetValue(session.GroupKey, out float cur) ? cur : originalVol;

                            // Fast attack (70% toward target per tick)
                            float nextVol = currentVol > targetVol
                                ? currentVol + (targetVol - currentVol) * 0.70f
                                : targetVol;
                            nextVol = Math.Clamp(nextVol, 0.05f, originalVol);

                            ApplyTransientVolumeLocked(session.GroupKey, originalVol, nextVol);
                        }
                        else if (_originalVolumes.TryGetValue(session.GroupKey, out float originalVol))
                        {
                            float currentVol = _currentAppliedVolumes.TryGetValue(session.GroupKey, out float cur) ? cur : session.Volume;
                            if (currentVol < originalVol - 0.01f)
                            {
                                // Smooth release (15% back toward original per tick)
                                float nextVol = Math.Clamp(currentVol + (originalVol - currentVol) * 0.15f, 0f, originalVol);
                                ApplyTransientVolumeLocked(session.GroupKey, originalVol, nextVol);
                            }
                            else if (Math.Abs(currentVol - originalVol) > 0.001f)
                            {
                                ApplyTransientVolumeLocked(session.GroupKey, originalVol, originalVol);
                            }
                        }
                    }
                }
            }
            finally
            {
                Interlocked.Exchange(ref _nightTickInProgress, 0);
            }
        }

        public void OpenDeviceEnhancementsDialog()
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "rundll32.exe",
                    Arguments = "shell32.dll,Control_RunDLL mmsys.cpl,,0",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[SoundEnhancer] Failed to open Windows Sound control panel", ex);
            }
        }

        private void ApplyFpsGamingMixLocked()
        {
            IReadOnlyList<AudioSessionGroupInfo> sessions;
            try
            {
                sessions = _sessionService.GetActiveSessions();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return;
            }

            foreach (var session in sessions)
            {
                if (IsSystemOrSelfSession(session)) continue;

                float origVol = Math.Clamp(session.Volume, 0f, 1f);
                if (MatchesAnyHint(session.ProcessName, BackgroundMediaHints))
                {
                    _originalVolumes[session.GroupKey] = origVol;
                    float attenuated = Math.Clamp(origVol * 0.75f, 0.05f, 1f);
                    ApplyTransientVolumeLocked(session.GroupKey, origVol, attenuated);
                }
                else if (!MatchesAnyHint(session.ProcessName, VoiceAndBrowserHints) && origVol > 0.05f && origVol < 0.95f)
                {
                    _originalVolumes[session.GroupKey] = origVol;
                    float boosted = Math.Clamp(origVol * 1.10f, 0f, 1f);
                    ApplyTransientVolumeLocked(session.GroupKey, origVol, boosted);
                }
            }
        }

        private void ApplyPodcastVoiceMixLocked()
        {
            IReadOnlyList<AudioSessionGroupInfo> sessions;
            try
            {
                sessions = _sessionService.GetActiveSessions();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return;
            }

            foreach (var session in sessions)
            {
                if (IsSystemOrSelfSession(session)) continue;

                if (!MatchesAnyHint(session.ProcessName, VoiceAndBrowserHints))
                {
                    float origVol = Math.Clamp(session.Volume, 0f, 1f);
                    _originalVolumes[session.GroupKey] = origVol;
                    float attenuated = Math.Clamp(origVol * 0.65f, 0.05f, 1f);
                    ApplyTransientVolumeLocked(session.GroupKey, origVol, attenuated);
                }
            }
        }

        private void ApplyTransientVolumeLocked(string groupKey, float originalVol, float newVol)
        {
            _currentAppliedVolumes[groupKey] = newVol;
            try
            {
                _sessionService.SetSessionVolume(groupKey, newVol, isTransient: true);
                _ledger?.RecordMutation(
                    LedgerSessionId,
                    "soundlab-enhancer",
                    MutationTargetKind.SessionVolume,
                    groupKey,
                    originalVol.ToString("0.###", CultureInfo.InvariantCulture),
                    newVol.ToString("0.###", CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void RestoreOriginalVolumesLocked()
        {
            if (_originalVolumes.Count == 0) return;

            foreach (var kvp in _originalVolumes)
            {
                try
                {
                    _sessionService.SetSessionVolume(kvp.Key, kvp.Value, isTransient: true);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }

            _originalVolumes.Clear();
            _currentAppliedVolumes.Clear();

            if (_ledger != null)
            {
                try
                {
                    _ = _ledger.EndSessionAndEvaluateRestore(LedgerSessionId, _ => null);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }
        }

        private void ApplySpatialForModeLocked(bool enableSpatial)
        {
            if (_spatialAudioService == null) return;
            try
            {
                _spatialStateBeforeMode ??= _spatialAudioService.IsSpatialAudioEnabled;
                _spatialAudioService.SetSpatialAudioState(enableSpatial);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void RestoreSpatialStateLocked()
        {
            if (_spatialAudioService == null || !_spatialStateBeforeMode.HasValue) return;
            try
            {
                _spatialAudioService.SetSpatialAudioState(_spatialStateBeforeMode.Value);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
            finally
            {
                _spatialStateBeforeMode = null;
            }
        }

        private void StartNightModeTimerLocked()
        {
            if (!_ownsPeakMonitoring)
            {
                try
                {
                    _sessionService.StartPeakMonitoring();
                    _ownsPeakMonitoring = true;
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }

            _nightModeTimer?.Dispose();
            _nightModeTimer = new Timer(_ => ProcessNightModeTick(), null, NightModeTickIntervalMs, NightModeTickIntervalMs);
        }

        private void StopNightModeTimerLocked()
        {
            if (_nightModeTimer != null)
            {
                _nightModeTimer.Dispose();
                _nightModeTimer = null;
            }

            if (_ownsPeakMonitoring)
            {
                _ownsPeakMonitoring = false;
                try
                {
                    _sessionService.StopPeakMonitoring();
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }
        }

        private static bool IsSystemOrSelfSession(AudioSessionGroupInfo session)
        {
            return string.Equals(session.GroupKey, "#systemsounds", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(session.ProcessName, "System Sounds", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(session.ProcessName, "#systemsounds", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(session.ProcessName, "QuickAudioSwitcher", StringComparison.OrdinalIgnoreCase);
        }

        private static bool MatchesAnyHint(string? processName, string[] hints)
        {
            if (string.IsNullOrWhiteSpace(processName)) return false;
            string clean = processName.Replace(".exe", "", StringComparison.OrdinalIgnoreCase).Trim();
            foreach (var h in hints)
            {
                if (clean.IndexOf(h, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                StopNightModeTimerLocked();
                RestoreOriginalVolumesLocked();
                RestoreSpatialStateLocked();
            }
        }
    }
}
