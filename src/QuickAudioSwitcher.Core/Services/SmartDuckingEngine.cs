using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public class SmartDuckingEngine : ISmartDuckingEngine
    {
        private const int AUDCLNT_E_DEVICE_INVALIDATED = unchecked((int)0x88890004);
        private const int RPC_E_DISCONNECTED = unchecked((int)0x80010108);

        private static readonly string[] BuiltInCallAppNames =
        [
            "discord", "zoom", "ms-teams", "teams", "slack", "skype"
        ];

        private static readonly string[] BrowserProcessNames =
        [
            "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc"
        ];

        private readonly IAudioSessionService _audioSessionService;
        private readonly SettingsManager? _settingsManager;
        private readonly ILicenseService? _licenseService;
        private readonly IMicrophoneWatcher? _microphoneWatcher;
        private SmartDuckingSettings _settings;

        private readonly object _lock = new();
        private readonly Dictionary<string, int> _baselineVolumes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _duckedVolumes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _targetCurrentPercents = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _fadeStartPercents = new(StringComparer.OrdinalIgnoreCase);

        private DuckingState _currentState = DuckingState.Idle;
        private bool _isRunning;
        private bool _isApplyingEngineVolume;
        private float _currentSimulatedPeak;

        private TimeSpan _fadeElapsed = TimeSpan.Zero;
        private TimeSpan _cooldownElapsed = TimeSpan.Zero;
        private long _lastSimulatedStepTimestamp;

        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private bool _ownsPeakMonitoring;

        public event EventHandler<DuckingState>? StateChanged;

        public SmartDuckingEngine(
            IAudioSessionService audioSessionService,
            SettingsManager? settingsManager = null,
            SmartDuckingSettings? settings = null,
            ILicenseService? licenseService = null,
            IMicrophoneWatcher? microphoneWatcher = null)
        {
            _audioSessionService = audioSessionService ?? throw new ArgumentNullException(nameof(audioSessionService));
            _settingsManager = settingsManager;
            _licenseService = licenseService;
            _microphoneWatcher = microphoneWatcher;

            if (settings != null)
            {
                _settings = settings;
            }
            else if (_settingsManager != null)
            {
                _settings = _settingsManager.CurrentSettings.SmartDucking;
            }
            else
            {
                _settings = new SmartDuckingSettings();
            }

            if (_settingsManager != null)
            {
                _settingsManager.SettingsChanged += OnSettingsChanged;
            }

            _audioSessionService.SessionVolumeChanged += OnSessionVolumeChanged;
        }

        public bool IsRunning
        {
            get { lock (_lock) { return _isRunning; } }
        }

        public bool IsDuckingActive
        {
            get { lock (_lock) { return _currentState != DuckingState.Idle; } }
        }

        public DuckingState CurrentState
        {
            get { lock (_lock) { return _currentState; } }
        }

        public IReadOnlyDictionary<string, int> BaselineVolumes
        {
            get { lock (_lock) { return new Dictionary<string, int>(_baselineVolumes, StringComparer.OrdinalIgnoreCase); } }
        }

        public IReadOnlyDictionary<string, int> DuckedVolumes
        {
            get { lock (_lock) { return new Dictionary<string, int>(_duckedVolumes, StringComparer.OrdinalIgnoreCase); } }
        }

        public void Start()
        {
            lock (_lock)
            {
                if (_isRunning) return;
                if (_licenseService != null && !_licenseService.IsPro) return;
                _isRunning = true;
                _cts = new CancellationTokenSource();

                try
                {
                    _audioSessionService.StartPeakMonitoring();
                    _ownsPeakMonitoring = true;
                }
                catch (System.Exception swallowedEx1) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx1); }

                // Capture the token now: Stop() nulls _cts, and a lambda reading _cts lazily would throw an NRE.
                var loopToken = _cts.Token;
                _loopTask = Task.Run(() => RunBackgroundLoopAsync(loopToken));
            }
        }

        public void Stop()
        {
            CancellationTokenSource? ctsToDispose = null;
            Task? taskToWait = null;
            bool releasePeak = false;

            lock (_lock)
            {
                if (!_isRunning) return;
                _isRunning = false;

                ctsToDispose = _cts;
                taskToWait = _loopTask;
                _cts = null;
                _loopTask = null;
                releasePeak = _ownsPeakMonitoring;
                _ownsPeakMonitoring = false;

                try
                {
                    ctsToDispose?.Cancel();
                }
                catch (System.Exception swallowedEx2) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx2); }

                // Restore baseline volumes if stopping mid-duck
                if (_currentState != DuckingState.Idle)
                {
                    RestoreAllBaselines();
                    TransitionTo(DuckingState.Idle);
                }
            }

            // Give back the peak measuring this engine asked for (others may still be using it).
            if (releasePeak)
            {
                try { _audioSessionService.StopPeakMonitoring(); }
                catch (System.Exception swallowedEx4) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx4); }
            }

            // Fix SVC-04: Wait for loop task before disposing CancellationTokenSource
            if (taskToWait != null)
            {
                try
                {
                    taskToWait.Wait(TimeSpan.FromMilliseconds(200));
                }
                catch (System.Exception swallowedEx3) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx3); }
            }
            ctsToDispose?.Dispose();
        }

        public void UpdateSettings(SmartDuckingSettings settings)
        {
            if (settings == null) return;

            lock (_lock)
            {
                bool wasEnabled = _settings.Enabled;
                _settings = settings;

                // If disabled while actively ducking, immediately restore baselines and return to Idle
                if (!settings.Enabled && _currentState != DuckingState.Idle)
                {
                    RestoreAllBaselines();
                    _baselineVolumes.Clear();
                    _duckedVolumes.Clear();
                    _targetCurrentPercents.Clear();
                    _fadeStartPercents.Clear();
                    TransitionTo(DuckingState.Idle);
                }
                else if (settings.Enabled && _currentState == DuckingState.Ducked)
                {
                    int targetPercent = GetEffectiveDuckedPercent();
                    // Dynamically apply new ducked volume percent if currently holding ducked state
                    foreach (var app in _duckedVolumes.Keys.ToList())
                    {
                        int baseP = _baselineVolumes.TryGetValue(app, out int bp) ? bp : 100;
                        int newDucked = Math.Min(baseP, targetPercent);
                        _duckedVolumes[app] = newDucked;
                        ApplyVolumeToApp(app, newDucked);
                    }
                }
            }
        }

        public void Step(TimeSpan delta, float? simulatedVoicePeak = null)
        {
            lock (_lock)
            {
                if (simulatedVoicePeak.HasValue)
                {
                    _lastSimulatedStepTimestamp = Stopwatch.GetTimestamp();
                }

                if (!_isRunning) return;
                if (_licenseService != null && !_licenseService.IsPro) return;
                if (!_settings.Enabled) return;

                ExecuteTick(delta, simulatedVoicePeak);
            }
        }

        public void NotifyVoiceActivity(bool isSpeechActive, float peakValue = 0f)
        {
            float effectivePeak = isSpeechActive
                ? (peakValue > 0f ? peakValue : _settings.VoiceThreshold + 0.05f)
                : peakValue;

            _currentSimulatedPeak = effectivePeak;
            Step(TimeSpan.FromMilliseconds(25), effectivePeak);
        }

        public void AdvanceSimulatedTime(int milliseconds, float? peak = null)
        {
            Step(TimeSpan.FromMilliseconds(milliseconds), peak ?? _currentSimulatedPeak);
        }

        public void CompleteActiveFadeSync()
        {
            lock (_lock)
            {
                if (_currentState == DuckingState.FadingOut)
                {
                    Step(TimeSpan.FromMilliseconds(_settings.FadeOutDurationMs), _currentSimulatedPeak);
                }
                else if (_currentState == DuckingState.FadingIn)
                {
                    Step(TimeSpan.FromMilliseconds(_settings.FadeInDurationMs), _currentSimulatedPeak);
                }
            }
        }

        public void AdvanceFadeInStep(int milliseconds)
        {
            Step(TimeSpan.FromMilliseconds(milliseconds), _currentSimulatedPeak);
        }

        public void TriggerFadeOutSync(string processName, int startPercent, int targetPercent, int durationMs)
        {
            lock (_lock)
            {
                _baselineVolumes[processName] = startPercent;
                _duckedVolumes[processName] = targetPercent;
                _targetCurrentPercents[processName] = startPercent;
                _fadeStartPercents[processName] = startPercent;
                _fadeElapsed = TimeSpan.Zero;
                TransitionTo(DuckingState.FadingOut);

                int steps = 10;
                int stepMs = Math.Max(1, durationMs / steps);
                for (int i = 1; i <= steps; i++)
                {
                    Step(TimeSpan.FromMilliseconds(stepMs), _settings.VoiceThreshold + 0.1f);
                }
            }
        }

        private async Task RunBackgroundLoopAsync(CancellationToken ct)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(25)); // 40 Hz polling
            long lastTicks = Stopwatch.GetTimestamp();

            try
            {
                while (!ct.IsCancellationRequested && await timer.WaitForNextTickAsync(ct))
                {
                    long currentTicks = Stopwatch.GetTimestamp();
                    double elapsedSec = (double)(currentTicks - lastTicks) / Stopwatch.Frequency;
                    lastTicks = currentTicks;

                    TimeSpan delta = TimeSpan.FromSeconds(elapsedSec);
                    if (delta.TotalMilliseconds > 100) delta = TimeSpan.FromMilliseconds(25); // Clamp scheduling hiccups

                    lock (_lock)
                    {
                        if (!_isRunning || !_settings.Enabled) continue;
                        if (_lastSimulatedStepTimestamp > 0 && Stopwatch.GetElapsedTime(_lastSimulatedStepTimestamp).TotalMilliseconds < 500)
                        {
                            continue;
                        }
                        ExecuteTick(delta, null);
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception) { }
        }

        private void ExecuteTick(TimeSpan delta, float? simulatedVoicePeak)
        {
            float voicePeak = simulatedVoicePeak ?? SampleVoicePeak();
            bool speechActive = voicePeak > _settings.VoiceThreshold;

            switch (_currentState)
            {
                case DuckingState.Idle:
                    if (speechActive)
                    {
                        var targetSessions = GetTargetSessions();
                        if (targetSessions.Count > 0)
                        {
                            _baselineVolumes.Clear();
                            _duckedVolumes.Clear();
                            _targetCurrentPercents.Clear();
                            _fadeStartPercents.Clear();

                            int effectiveDuckPercent = GetEffectiveDuckedPercent();
                            foreach (var s in targetSessions)
                            {
                                int currentPercent = AudioMath.AmplitudeToPercent(s.Volume);
                                _baselineVolumes[s.ProcessName] = currentPercent;
                                int duckedPercent = Math.Min(currentPercent, effectiveDuckPercent);
                                _duckedVolumes[s.ProcessName] = duckedPercent;
                                _targetCurrentPercents[s.ProcessName] = currentPercent;
                                _fadeStartPercents[s.ProcessName] = currentPercent;
                            }

                            _fadeElapsed = TimeSpan.Zero;
                            TransitionTo(DuckingState.FadingOut);
                            ApplyFadeInterpolation(isFadeOut: true);
                        }
                    }
                    break;

                case DuckingState.FadingOut:
                    _fadeElapsed += delta;
                    ApplyFadeInterpolation(isFadeOut: true);

                    if (_fadeElapsed.TotalMilliseconds >= _settings.FadeOutDurationMs)
                    {
                        // Ensure exact target ducked volume is applied
                        foreach (var kvp in _duckedVolumes)
                        {
                            ApplyVolumeToApp(kvp.Key, kvp.Value);
                        }

                        if (speechActive)
                        {
                            TransitionTo(DuckingState.Ducked);
                        }
                        else
                        {
                            _cooldownElapsed = TimeSpan.Zero;
                            TransitionTo(DuckingState.SilenceCooldown);
                        }
                    }
                    break;

                case DuckingState.Ducked:
                    if (!speechActive)
                    {
                        _cooldownElapsed = TimeSpan.Zero;
                        TransitionTo(DuckingState.SilenceCooldown);
                    }
                    break;

                case DuckingState.SilenceCooldown:
                    if (speechActive)
                    {
                        // Intermittent speech blip! Reset cooldown stopwatch and return to Ducked
                        _cooldownElapsed = TimeSpan.Zero;
                        TransitionTo(DuckingState.Ducked);
                    }
                    else
                    {
                        _cooldownElapsed += delta;
                        if (_cooldownElapsed.TotalMilliseconds >= _settings.SilenceCooldownMs)
                        {
                            // Full cooldown expired! Begin FadeIn back to baseline
                            _fadeElapsed = TimeSpan.Zero;
                            _fadeStartPercents.Clear();
                            foreach (var kvp in _targetCurrentPercents)
                            {
                                _fadeStartPercents[kvp.Key] = kvp.Value;
                            }

                            TransitionTo(DuckingState.FadingIn);
                            ApplyFadeInterpolation(isFadeOut: false);
                        }
                    }
                    break;

                case DuckingState.FadingIn:
                    if (speechActive)
                    {
                        // Interruption mid-fade! Abort fade-in and immediately fade out from current level
                        _fadeElapsed = TimeSpan.Zero;
                        _fadeStartPercents.Clear();
                        foreach (var kvp in _targetCurrentPercents)
                        {
                            _fadeStartPercents[kvp.Key] = kvp.Value;
                        }

                        TransitionTo(DuckingState.FadingOut);
                        ApplyFadeInterpolation(isFadeOut: true);
                    }
                    else
                    {
                        _fadeElapsed += delta;
                        ApplyFadeInterpolation(isFadeOut: false);

                        if (_fadeElapsed.TotalMilliseconds >= _settings.FadeInDurationMs)
                        {
                            RestoreAllBaselines();
                            _baselineVolumes.Clear();
                            _duckedVolumes.Clear();
                            _targetCurrentPercents.Clear();
                            _fadeStartPercents.Clear();
                            TransitionTo(DuckingState.Idle);
                        }
                    }
                    break;
            }
        }

        private void ApplyFadeInterpolation(bool isFadeOut)
        {
            double totalMs = isFadeOut ? _settings.FadeOutDurationMs : _settings.FadeInDurationMs;
            double progress = totalMs <= 0 ? 1.0 : Math.Clamp(_fadeElapsed.TotalMilliseconds / totalMs, 0.0, 1.0);

            foreach (var kvp in _fadeStartPercents)
            {
                string procName = kvp.Key;
                int startP = kvp.Value;
                int targetP;

                if (isFadeOut)
                {
                    targetP = _duckedVolumes.TryGetValue(procName, out int tp) ? tp : _settings.DuckedVolumePercent;
                }
                else
                {
                    targetP = _baselineVolumes.TryGetValue(procName, out int bp) ? bp : 100;
                }

                int interpolated = (int)Math.Round(startP + (targetP - startP) * progress);
                ApplyVolumeToApp(procName, interpolated);
            }
        }

        private void ApplyVolumeToApp(string processName, int percent)
        {
            _targetCurrentPercents[processName] = percent;
            float amp = AudioMath.PercentToAmplitude(percent);

            var sessions = _audioSessionService.GetActiveSessions()
                .Where(s => string.Equals(s.ProcessName, processName, StringComparison.OrdinalIgnoreCase))
                .ToList();

            _isApplyingEngineVolume = true;
            try
            {
                // Fix SVC-02: Transient ducking volume must not be persisted to settings.PerAppMemory on disk
                bool isTransient = _currentState != DuckingState.Idle;
                foreach (var s in sessions)
                {
                    _audioSessionService.SetSessionVolume(s.GroupKey, amp, isTransient: isTransient);
                }
            }
            finally
            {
                _isApplyingEngineVolume = false;
            }
        }

        private void RestoreAllBaselines()
        {
            foreach (var kvp in _baselineVolumes)
            {
                ApplyVolumeToApp(kvp.Key, kvp.Value);
            }
        }

        private void OnSessionVolumeChanged(object? sender, (string GroupKey, float Volume, bool IsMuted) e)
        {
            if (_isApplyingEngineVolume) return;

            lock (_lock)
            {
                if (_currentState == DuckingState.Idle) return;

                var session = _audioSessionService.GetActiveSessions()
                    .FirstOrDefault(s => string.Equals(s.GroupKey, e.GroupKey, StringComparison.OrdinalIgnoreCase));
                if (session == null) return;

                string procName = session.ProcessName;
                if (_duckedVolumes.TryGetValue(procName, out int duckedVal))
                {
                    int currentVal = AudioMath.AmplitudeToPercent(e.Volume);
                    if (currentVal != duckedVal)
                    {
                        // Fix F-13: User manually adjusted slider during ducking! Update baseline
                        _baselineVolumes[procName] = currentVal;
                    }
                }
            }
        }

        private void OnSettingsChanged(object? sender, AppSettings newSettings)
        {
            if (newSettings?.SmartDucking != null)
            {
                UpdateSettings(newSettings.SmartDucking);
            }
        }

        private float SampleVoicePeak()
        {
            float maxPeak = 0.0f;

            // Fix SVC-01: Sample voice peaks directly via cached IAudioSessionService
            // Eliminates 40 Hz WASAPI enumerator allocations and Process.GetProcessById handle churn
            try
            {
                var sessions = _audioSessionService.GetActiveSessions();
                foreach (var session in sessions)
                {
                    if (IsVoiceSession(session.ProcessName, session.DisplayName))
                    {
                        if (session.PeakValue > maxPeak)
                        {
                            maxPeak = session.PeakValue;
                        }
                    }
                }
            }
            catch (System.Exception swallowedEx4) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx4); }

            return maxPeak;
        }

        private float SampleWasapiVoicePeaksDirect()
        {
            // Deprecated direct COM sampling loop replaced by SampleVoicePeak with cached session service
            return 0.0f;
        }

        private List<AudioSessionGroupInfo> GetTargetSessions()
        {
            var sessions = _audioSessionService.GetActiveSessions();
            return sessions.Where(IsTargetSession).ToList();
        }

        private bool IsTargetSession(AudioSessionGroupInfo session)
        {
            if (IsVoiceSession(session.ProcessName, session.DisplayName)) return false;

            if (string.Equals(session.GroupKey, "#systemsounds", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(session.ProcessName, "System Sounds", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(session.ProcessName, "#systemsounds", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (string.Equals(session.ProcessName, "QuickAudioSwitcher", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var targets = _settings.TargetAppNames;
            if (targets != null && targets.Count > 0)
            {
                string cleanProc = session.ProcessName.Replace(".exe", "", StringComparison.OrdinalIgnoreCase).Trim();
                return targets.Any(t =>
                    !string.IsNullOrWhiteSpace(t) && (
                        string.Equals(cleanProc, t.Trim(), StringComparison.OrdinalIgnoreCase) ||
                        cleanProc.IndexOf(t.Trim(), StringComparison.OrdinalIgnoreCase) >= 0
                    ));
            }

            return true;
        }

        private int GetEffectiveDuckedPercent()
        {
            if (_settingsManager != null)
            {
                return Math.Clamp(_settingsManager.CurrentSettings.SoundLab.CallDuckingTargetPercent, 0, 100);
            }
            return _settings.DuckedVolumePercent;
        }

        private bool IsVoiceSession(string? processName, string? displayName)
        {
            if (string.IsNullOrWhiteSpace(processName) && string.IsNullOrWhiteSpace(displayName)) return false;

            string cleanProc = (processName ?? string.Empty).Replace(".exe", "", StringComparison.OrdinalIgnoreCase).Trim();
            string cleanDisp = (displayName ?? string.Empty).Trim();

            foreach (var callApp in BuiltInCallAppNames)
            {
                if (string.Equals(cleanProc, callApp, StringComparison.OrdinalIgnoreCase) ||
                    cleanProc.IndexOf(callApp, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            // Recognize browser tabs with an active microphone stream (Google Meet, Web Teams, Zoom Web, etc.)
            if (_microphoneWatcher != null && _microphoneWatcher.IsMicActive &&
                BrowserProcessNames.Any(b => string.Equals(cleanProc, b, StringComparison.OrdinalIgnoreCase)))
            {
                var micProcs = _microphoneWatcher.ActiveMicProcesses;
                if (micProcs != null && micProcs.Any(p =>
                    string.Equals(p.Replace(".exe", "", StringComparison.OrdinalIgnoreCase).Trim(), cleanProc, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }

            var voiceApps = _settings.VoiceChatAppNames;
            if (voiceApps == null || voiceApps.Count == 0) return false;

            foreach (var v in voiceApps)
            {
                if (string.IsNullOrWhiteSpace(v)) continue;
                string voicePattern = v.Trim();
                if (string.Equals(cleanProc, voicePattern, StringComparison.OrdinalIgnoreCase) ||
                    cleanProc.IndexOf(voicePattern, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    cleanDisp.IndexOf(voicePattern, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private void TransitionTo(DuckingState newState)
        {
            if (_currentState != newState)
            {
                _currentState = newState;
                StateChanged?.Invoke(this, newState);
            }
        }

        public void Dispose()
        {
            Stop();

            if (_settingsManager != null)
            {
                _settingsManager.SettingsChanged -= OnSettingsChanged;
            }

            _audioSessionService.SessionVolumeChanged -= OnSessionVolumeChanged;
            GC.SuppressFinalize(this);
        }
    }
}
