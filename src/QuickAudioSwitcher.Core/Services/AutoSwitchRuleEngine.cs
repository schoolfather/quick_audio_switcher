using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services;

public sealed record RuleDecision(string RuleId, string RuleName, string ProfileId, string Trigger, DateTime At);

public class AutoSwitchRuleEngine : IAutoSwitchRuleEngine
{
    private readonly IProfileManager _profileManager;
    private readonly SettingsManager? _settingsManager;
    private readonly IAudioDuckingCoordinator _duckingCoordinator;
    private readonly ICooldownFilter _cooldownFilter;
    private readonly IForegroundWatcher? _foregroundWatcher;
    private readonly IMicrophoneWatcher? _microphoneWatcher;
    private readonly IAudioSessionService? _audioSessionService;
    private readonly ILicenseService? _licenseService;
    private readonly bool _ownsWatchers;
    private readonly IAudioRoutingService? _routing;
    private DateTime? _pausedUntil;
    private readonly Dictionary<string, RuleDecision> _lastRuns = new(StringComparer.OrdinalIgnoreCase);

    public bool RulesPaused { get { lock (_lock) return _pausedUntil is DateTime until && Clock() < until; } }

    public void PauseRules(TimeSpan? duration)
    {
        lock (_lock)
        {
            _pausedUntil = duration.HasValue ? Clock().Add(duration.Value) : DateTime.MaxValue;
            _cooldownFilter.Cancel();
            // Keep the selected profile. Release temporary mixer and routing changes.
            _gameAudio?.Restore(restoreDevices: false);
            _gameAudio = null;
            RestoreAllDuckedApps();
            ActiveRule = null;
            ActiveRuleChanged?.Invoke(this, null);
            if (IsRunning) UpdateFallbackTimerLocked();
        }
    }

    public void ResumeRules()
    {
        lock (_lock)
        {
            _pausedUntil = null;
            if (IsRunning) UpdateFallbackTimerLocked();
        }
        EvaluateRules();
    }

    public RuleDecision? LastRun(string ruleId)
    {
        lock (_lock) return _lastRuns.GetValueOrDefault(ruleId);
    }

    public RuleDecision? PreviewRule()
    {
        lock (_lock)
        {
            var winner = BestRule();
            return winner == null ? null : Describe(winner);
        }
    }

    public void ToggleGameChatPriority()
    {
        lock (_lock)
        {
            if (_gameAudio != null && ActiveRule != null && (_licenseService == null || _licenseService.IsPro))
                _gameAudio.ToggleChatPriority(ActiveRule.Triggers.ProcessNames);
        }
    }

    private AutoSwitchRule? BestRule() => _rules.Where(rule => rule.Enabled && IsRuleMatched(rule))
        .OrderBy(rule => rule.Priority).FirstOrDefault();

    private RuleDecision Describe(AutoSwitchRule rule)
    {
        string trigger = rule.Triggers.ProcessNames.FirstOrDefault(name => rule.IsGameMode
            ? _gameProcesses.Contains(name) : _runningProcesses.Contains(name) ||
              string.Equals(_foregroundProcess, name, StringComparison.OrdinalIgnoreCase))
            ?? rule.TriggerType.ToString();
        return new(rule.Id, rule.Name, rule.Actions.ApplyProfileId, trigger, Clock());
    }
    private readonly IAudioDeviceService? _devices;
    private GameAudioOverride? _gameAudio;
    private string? _manuallyOverriddenGameRule;
    private readonly HashSet<string> _gameProcesses = new(StringComparer.OrdinalIgnoreCase);

    private readonly List<AutoSwitchRule> _rules = [];
    private readonly HashSet<string> _runningProcesses = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _appCurrentVolumes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _appBaselineVolumes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, TrackedProcessWait> _trackedProcesses = new();
    private readonly object _lock = new();
    private Timer? _processWatcherTimer;
    private static readonly TimeSpan FallbackPollInterval = TimeSpan.FromSeconds(15);
    private int _lastEvaluatedMinute = -1;
    private static readonly int CurrentSessionId = GetCurrentSessionId();

    private static int GetCurrentSessionId()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return process.SessionId;
    }

    /// <summary>Clock used by time-of-day rules (replaceable in tests).</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    private volatile bool _isEngineSwitching;
    private bool _isMicActive;
    private string? _foregroundProcess;
    private bool _disposed;

    public bool IsRunning { get; private set; }
    public AutoSwitchRule? ActiveRule { get; private set; }
    public string? PreviousProfileId { get; private set; }
    public CooldownState? PendingCooldown => _cooldownFilter.ActiveCooldown;
    public bool IsMicActive => _isMicActive;
    public string? ForegroundProcess => _foregroundProcess;
    public IReadOnlyCollection<string> RunningProcesses
    {
        get
        {
            lock (_lock)
            {
                return _runningProcesses.ToList();
            }
        }
    }

    public IReadOnlyList<AutoSwitchRule> Rules
    {
        get
        {
            lock (_lock)
            {
                return _rules.ToList();
            }
        }
    }

    public event EventHandler<AutoSwitchRule?>? ActiveRuleChanged;
    public event EventHandler<string>? CooldownStarted;
    public event EventHandler<string>? CooldownCompleted;
    public event EventHandler<string>? CooldownCancelled;

    public AutoSwitchRuleEngine(
        IProfileManager profileManager,
        SettingsManager? settingsManager = null,
        IAudioDuckingCoordinator? duckingCoordinator = null,
        ICooldownFilter? cooldownFilter = null,
        IForegroundWatcher? foregroundWatcher = null,
        IMicrophoneWatcher? microphoneWatcher = null,
        IAudioSessionService? audioSessionService = null,
        IEnumerable<AutoSwitchRule>? initialRules = null,
        ILicenseService? licenseService = null,
        IAudioDeviceService? audioDeviceService = null,
        IAudioRoutingService? routingService = null)
    {
        _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
        _settingsManager = settingsManager;
        _audioSessionService = audioSessionService;
        _licenseService = licenseService;
        _devices = audioDeviceService;
        _routing = routingService;

        if (_licenseService != null)
        {
            _licenseService.LicenseChanged += (_, _) =>
            {
                if (IsRunning) EvaluateRules();
            };
        }

        _duckingCoordinator = duckingCoordinator ??
            (_audioSessionService != null ? new AudioDuckingCoordinator(_audioSessionService) : new NullAudioDuckingCoordinator());

        _cooldownFilter = cooldownFilter ?? new CooldownFilter();
        _foregroundWatcher = foregroundWatcher;
        _microphoneWatcher = microphoneWatcher;
        _ownsWatchers = (foregroundWatcher == null && microphoneWatcher == null);

        if (initialRules != null)
        {
            _rules.AddRange(initialRules);
        }
        else if (_settingsManager != null)
        {
            try
            {
                var settings = _settingsManager.CurrentSettings;
                if (settings?.AutoSwitchRules != null)
                {
                    _rules.AddRange(settings.AutoSwitchRules);
                }
            }
            catch (System.Exception swallowedEx2)
            {
                QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx2);
                // Shield settings loading errors
            }
        }

        // Listen for manual profile overrides from user
        _profileManager.ActiveProfileChanged += OnActiveProfileChanged;
        _cooldownFilter.CooldownExpired += OnCooldownFilterExpired;
    }

    public void AddRule(AutoSwitchRule rule)
    {
        if (rule == null) throw new ArgumentNullException(nameof(rule));

        lock (_lock)
        {
            _rules.Add(rule);
            if (IsRunning) UpdateFallbackTimerLocked();
        }

        if (IsRunning)
        {
            EvaluateRules();
        }
    }

    public void RemoveRule(string ruleId)
    {
        if (string.IsNullOrWhiteSpace(ruleId)) return;

        lock (_lock)
        {
            _lastRuns.Remove(ruleId);
            _rules.RemoveAll(r => string.Equals(r.Id, ruleId, StringComparison.OrdinalIgnoreCase));
            if (IsRunning) UpdateFallbackTimerLocked();
        }

        if (IsRunning)
        {
            EvaluateRules();
        }
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(AutoSwitchRuleEngine));
            if (IsRunning) return;

            IsRunning = true;

            if (_audioSessionService != null)
            {
                _audioSessionService.SessionsChanged += OnAudioSessionsChanged;
            }

            if (_foregroundWatcher != null)
            {
                _foregroundWatcher.ForegroundProcessChanged += OnForegroundWatcherProcessChanged;
                _foregroundWatcher.Start();
                if (!string.IsNullOrEmpty(_foregroundWatcher.CurrentForegroundProcess))
                {
                    _foregroundProcess = _foregroundWatcher.CurrentForegroundProcess;
                }
            }

            if (_microphoneWatcher != null)
            {
                _microphoneWatcher.MicActiveStateChanged += OnMicrophoneWatcherStateChanged;
                _microphoneWatcher.Start();
                _isMicActive = _microphoneWatcher.IsMicActive;
            }

            // Event-driven first (SessionsChanged + Foreground + RegisterWaitForSingleObject on process.SafeHandle).
            // Only arm a 15s fallback timer if a non-audio process rule or time-window rule exists.
            UpdateFallbackTimerLocked();
        }

        SyncFromAudioSessions();
        EvaluateRules();
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (!IsRunning) return;
            IsRunning = false;

            _processWatcherTimer?.Dispose();
            _processWatcherTimer = null;

            ClearTrackedProcessesLocked();

            if (_audioSessionService != null)
            {
                _audioSessionService.SessionsChanged -= OnAudioSessionsChanged;
            }

            if (_foregroundWatcher != null)
            {
                _foregroundWatcher.ForegroundProcessChanged -= OnForegroundWatcherProcessChanged;
                _foregroundWatcher.Stop();
            }

            if (_microphoneWatcher != null)
            {
                _microphoneWatcher.MicActiveStateChanged -= OnMicrophoneWatcherStateChanged;
                _microphoneWatcher.Stop();
            }

            _cooldownFilter.Cancel();
            if (_gameAudio != null) RevertActiveRule();
            else RestoreAllDuckedApps();
            _gameProcesses.Clear();
            _manuallyOverriddenGameRule = null;
        }
    }

    public void EvaluateRules()
    {
        if (!IsRunning) return;
        lock (_lock)
        {
            if (!IsRunning) return;
            if (_licenseService != null && !_licenseService.IsPro)
            {
                if (_gameAudio != null) RevertActiveRule();
                return;
            }

            if (RulesPaused) return;
            _pausedUntil = null;
            var bestRule = BestRule();

            if (bestRule != null)
            {
                if (ActiveRule?.Id != bestRule.Id)
                {
                    ApplyRule(bestRule);
                }
                _gameAudio?.ApplyNewSessions();
            }
            else if (ActiveRule != null && !_cooldownFilter.IsInCooldown)
            {
                // No rules match and no cooldown pending: revert active rule
                RevertActiveRule();
            }
        }
    }

    private bool IsRuleMatched(AutoSwitchRule rule)
    {
        if (rule.IsGameMode)
            return rule.Id != _manuallyOverriddenGameRule && rule.Triggers.ProcessNames.Any(_gameProcesses.Contains);

        // 0. Time-of-day trigger (ignores processes)
        if (rule.Triggers.UseTimeWindow)
        {
            return rule.Triggers.IsInTimeWindow(Clock());
        }

        // 1. Microphone active trigger
        if (rule.Triggers.TriggerOnMicActive && _isMicActive)
        {
            return true;
        }

        // 2. Process focus / launch triggers
        foreach (var proc in rule.Triggers.ProcessNames)
        {
            if (string.IsNullOrWhiteSpace(proc)) continue;

            if (_runningProcesses.Contains(proc))
                return true;

            if (!string.IsNullOrEmpty(_foregroundProcess) &&
                string.Equals(_foregroundProcess, proc, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void ApplyRule(AutoSwitchRule rule)
    {
        if (_cooldownFilter.IsInCooldown)
        {
            _cooldownFilter.Cancel();
            CooldownCancelled?.Invoke(this, _cooldownFilter.ActiveCooldown?.ProcessName ?? string.Empty);
        }

        if (_gameAudio != null || (rule.IsGameMode && ActiveRule != null)) RevertActiveRule();

        if (ActiveRule == null)
        {
            PreviousProfileId = _profileManager.ActiveProfile?.Id;
        }

        ActiveRule = rule;
        _lastRuns[rule.Id] = Describe(rule);

        if (rule.IsGameMode)
        {
            var profile = _profileManager.Profiles.FirstOrDefault(p => p.Id == rule.Actions.ApplyProfileId);
            if (profile != null && _devices != null && _audioSessionService != null)
            {
                _gameAudio = new GameAudioOverride(_devices, _audioSessionService, profile, _routing);
                _gameAudio.ApplyDevices(_settingsManager?.CurrentSettings.Devices.KeepCommunicationsLinked ?? true);
            }
            ActiveRuleChanged?.Invoke(this, ActiveRule);
            return;
        }

        // Activate Target Profile
        if (!string.IsNullOrEmpty(rule.Actions.ApplyProfileId))
        {
            _isEngineSwitching = true;
            try
            {
                _profileManager.ActivateProfile(rule.Actions.ApplyProfileId);
            }
            finally
            {
                _isEngineSwitching = false;
            }
        }

        // Apply Ducking (FT-02)
        if (rule.Actions.DuckOtherApps != null && rule.Actions.DuckOtherApps.Count > 0)
        {
            _duckingCoordinator.ApplyDucking(rule.Actions.DuckOtherApps);

            foreach (var ducking in rule.Actions.DuckOtherApps)
            {
                int current = GetAppVolume(ducking.ProcessName);
                if (!_appBaselineVolumes.ContainsKey(ducking.ProcessName))
                {
                    _appBaselineVolumes[ducking.ProcessName] = current;
                }
                _appCurrentVolumes[ducking.ProcessName] = ducking.TargetVolumePercent;
            }
        }

        if (rule.Actions.MuteSystemSounds) MuteSystemSounds();

        ActiveRuleChanged?.Invoke(this, ActiveRule);
    }

    private const string SystemSoundsKey = "#systemsounds";
    private bool _mutedSystemSounds;

    private void MuteSystemSounds()
    {
        try
        {
            _audioSessionService?.SetSessionMute(SystemSoundsKey, true);
            _mutedSystemSounds = true;
        }
        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
    }

    private void UnmuteSystemSounds()
    {
        if (!_mutedSystemSounds) return;
        _mutedSystemSounds = false;
        try { _audioSessionService?.SetSessionMute(SystemSoundsKey, false); }
        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
    }

    private void RevertActiveRule(string? explicitFallbackProfile = null)
    {
        RestoreAllDuckedApps();

        string? target = ActiveRule?.IsGameMode == true ? null : explicitFallbackProfile ?? PreviousProfileId;
        _gameAudio?.Restore();
        _gameAudio = null;
        if (!string.IsNullOrEmpty(target))
        {
            _isEngineSwitching = true;
            try
            {
                _profileManager.ActivateProfile(target);
            }
            finally
            {
                _isEngineSwitching = false;
            }
        }

        ActiveRule = null;
        ActiveRuleChanged?.Invoke(this, null);
    }

    private void RestoreAllDuckedApps()
    {
        UnmuteSystemSounds();
        _duckingCoordinator.RestoreDucking();

        foreach (var kvp in _appBaselineVolumes)
        {
            _appCurrentVolumes[kvp.Key] = kvp.Value;
        }
        _appBaselineVolumes.Clear();
    }

    public void CancelPendingCooldown(string processName)
    {
        lock (_lock)
        {
            if (_cooldownFilter.TryCancel(processName))
            {
                CooldownCancelled?.Invoke(this, processName);
            }
        }
    }

    public void AdvanceCooldownTimer(double seconds)
    {
        _cooldownFilter.Advance(seconds);
    }

    public void SetAppVolume(string processName, int volumePercent)
    {
        string key = processName.Trim();
        int clamped = Math.Clamp(volumePercent, 0, 100);
        _appCurrentVolumes[key] = clamped;
        _duckingCoordinator.UpdateBaselineVolume(key, clamped);
    }

    public int GetAppVolume(string processName)
    {
        string key = processName.Trim();
        return _appCurrentVolumes.TryGetValue(key, out var vol) ? vol : 100;
    }

    public void SimulateProcessLaunch(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return;

        string proc = processName.Trim();
        lock (_lock)
        {
            _runningProcesses.Add(proc);
            _gameProcesses.Add(proc);
            CancelPendingCooldown(proc);
        }

        if (IsRunning) EvaluateRules();
    }

    public void SimulateWindowFocus(string processName)
    {
        lock (_lock)
        {
            _foregroundProcess = string.IsNullOrWhiteSpace(processName) ? null : processName.Trim();
            if (!string.IsNullOrWhiteSpace(_foregroundProcess))
            {
                _runningProcesses.Add(_foregroundProcess);
                CancelPendingCooldown(_foregroundProcess);
            }
        }

        if (IsRunning) EvaluateRules();
    }

    public void SimulateProcessExit(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return;

        string proc = processName.Trim();
        lock (_lock)
        {
            _runningProcesses.Remove(proc);
            _gameProcesses.Remove(proc);
            ClearGameOverrideAfterExit();
            if (string.Equals(_foregroundProcess, proc, StringComparison.OrdinalIgnoreCase))
            {
                _foregroundProcess = null;
            }

            if (ActiveRule is { IsGameMode: false } && ActiveRule.Triggers.ProcessNames.Contains(proc, StringComparer.OrdinalIgnoreCase))
            {
                // Trigger Cooldown Filter (Fix F-09)
                if (ActiveRule.RevertOnExit.Enabled)
                {
                    string fallback = ActiveRule.RevertOnExit.FallbackProfileId;
                    if (string.Equals(fallback, "previous", StringComparison.OrdinalIgnoreCase))
                    {
                        fallback = PreviousProfileId ?? _profileManager.Profiles.FirstOrDefault()?.Id ?? string.Empty;
                    }

                    _cooldownFilter.StartCooldown(ActiveRule, fallback);
                    CooldownStarted?.Invoke(this, proc);
                }
                else
                {
                    RevertActiveRule();
                }
            }
        }

        if (IsRunning) EvaluateRules();
    }

    public void SimulateMicActive(bool active)
    {
        lock (_lock)
        {
            _isMicActive = active;
        }

        if (IsRunning) EvaluateRules();
    }

    private void OnForegroundWatcherProcessChanged(object? sender, ForegroundProcessChangedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(e.ProcessName))
        {
            string procName = e.ProcessName.Trim();
            lock (_lock)
            {
                foreach (var rule in _rules)
                {
                    if (!rule.Enabled) continue;
                    foreach (var target in rule.Triggers.ProcessNames)
                    {
                        if (ProcessNamesMatch(procName, target))
                        {
                            if (rule.IsGameMode) _gameProcesses.Add(target);
                            TryTrackProcessByNameLocked(target);
                        }
                    }
                }
            }
        }

        SimulateWindowFocus(e.ProcessName);
    }

    private void OnAudioSessionsChanged(object? sender, EventArgs e)
    {
        if (!IsRunning || _disposed) return;
        SyncFromAudioSessions();
        EvaluateRules();
    }

    private void SyncFromAudioSessions()
    {
        if (_audioSessionService == null || !IsRunning || _disposed) return;

        try
        {
            var groups = _audioSessionService.GetActiveGroups();
            if (groups == null || groups.Count == 0) return;

            lock (_lock)
            {
                if (!IsRunning || _disposed) return;
                foreach (var group in groups)
                {
                    if (string.IsNullOrWhiteSpace(group.ProcessName)) continue;

                    foreach (var rule in _rules)
                    {
                        if (!rule.Enabled || rule.Triggers.ProcessNames.Count == 0) continue;
                        foreach (var target in rule.Triggers.ProcessNames)
                        {
                            if (!ProcessNamesMatch(group.ProcessName, target)) continue;

                            _runningProcesses.Add(target);
                            if (rule.IsGameMode) _gameProcesses.Add(target);
                            CancelPendingCooldown(target);

                            if (group.PrimaryProcessId > 0)
                            {
                                TryTrackProcessByIdLocked(group.PrimaryProcessId, target);
                            }
                            if (group.ProcessIds != null)
                            {
                                foreach (int pid in group.ProcessIds)
                                {
                                    if (pid > 0) TryTrackProcessByIdLocked(pid, target);
                                }
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
        }
    }

    private static bool ProcessNamesMatch(string actual, string configured)
    {
        if (string.IsNullOrWhiteSpace(actual) || string.IsNullOrWhiteSpace(configured)) return false;
        string a = actual.Trim();
        string b = configured.Trim();
        if (a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) a = a[..^4];
        if (b.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) b = b[..^4];
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private bool NeedsFallbackTimerLocked()
    {
        if (_pausedUntil.HasValue && _pausedUntil.Value < DateTime.MaxValue) return true;
        return _rules.Any(r => r.Enabled && (r.Triggers.UseTimeWindow || r.Triggers.ProcessNames.Count > 0));
    }

    private void UpdateFallbackTimerLocked()
    {
        if (NeedsFallbackTimerLocked())
        {
            _processWatcherTimer ??= new Timer(PruneTerminatedProcesses, null, FallbackPollInterval, FallbackPollInterval);
        }
        else
        {
            _processWatcherTimer?.Dispose();
            _processWatcherTimer = null;
        }
    }

    private void TryTrackProcessByNameLocked(string ruleProcessName)
    {
        try
        {
            string executable = System.IO.Path.GetFileNameWithoutExtension(ruleProcessName);
            if (string.IsNullOrWhiteSpace(executable)) return;

            var procs = Process.GetProcessesByName(executable);
            foreach (var proc in procs)
            {
                bool ownershipTransferred = false;
                try
                {
                    if (proc.SessionId == CurrentSessionId && !_trackedProcesses.ContainsKey(proc.Id))
                    {
                        ownershipTransferred = TryRegisterProcessWaitLocked(proc, ruleProcessName);
                    }
                }
                finally
                {
                    if (!ownershipTransferred) proc.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
        }
    }

    private void TryTrackProcessByIdLocked(int pid, string ruleProcessName)
    {
        if (pid <= 0 || _trackedProcesses.ContainsKey(pid)) return;

        Process? proc = null;
        bool ownershipTransferred = false;
        try
        {
            proc = Process.GetProcessById(pid);
            if (proc.SessionId == CurrentSessionId)
            {
                ownershipTransferred = TryRegisterProcessWaitLocked(proc, ruleProcessName);
            }
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
        }
        finally
        {
            if (!ownershipTransferred) proc?.Dispose();
        }
    }

    private bool TryRegisterProcessWaitLocked(Process proc, string ruleProcessName)
    {
        try
        {
            if (proc.HasExited) return false;
            var safeHandle = proc.SafeHandle;
            if (safeHandle == null || safeHandle.IsInvalid || safeHandle.IsClosed) return false;

            int pid = proc.Id;
            var waitHandle = new ProcessWaitHandle(safeHandle);
            var tracked = new TrackedProcessWait(proc, ruleProcessName, waitHandle);
            _trackedProcesses[pid] = tracked;

            tracked.RegisteredWait = ThreadPool.RegisterWaitForSingleObject(
                waitHandle,
                (_, _) => OnTrackedProcessExited(pid, ruleProcessName),
                null,
                Timeout.Infinite,
                executeOnlyOnce: true);

            return true;
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
            return false;
        }
    }

    private void OnTrackedProcessExited(int pid, string ruleProcessName)
    {
        bool stillRunning = false;
        lock (_lock)
        {
            if (_trackedProcesses.Remove(pid, out var tracked))
            {
                tracked.Dispose();
            }

            if (!IsRunning || _disposed) return;

            stillRunning = _trackedProcesses.Values.Any(t => ProcessNamesMatch(t.RuleProcessName, ruleProcessName));
        }

        if (!stillRunning)
        {
            try
            {
                string executable = System.IO.Path.GetFileNameWithoutExtension(ruleProcessName);
                if (!string.IsNullOrWhiteSpace(executable))
                {
                    var procs = Process.GetProcessesByName(executable);
                    try
                    {
                        stillRunning = procs.Any(p => p.SessionId == CurrentSessionId);
                    }
                    finally
                    {
                        foreach (var p in procs) p.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        if (!stillRunning)
        {
            SimulateProcessExit(ruleProcessName);
        }
    }

    private void ClearTrackedProcessesLocked()
    {
        foreach (var tracked in _trackedProcesses.Values)
        {
            tracked.Dispose();
        }
        _trackedProcesses.Clear();
    }

    private void OnMicrophoneWatcherStateChanged(object? sender, bool active)
    {
        SimulateMicActive(active);
    }

    private void OnCooldownFilterExpired(object? sender, CooldownExpiredEventArgs e)
    {
        lock (_lock)
        {
            if (!IsRunning || ActiveRule == null || _pausedUntil.HasValue) return;
            CooldownCompleted?.Invoke(this, e.ProcessName);
            RevertActiveRule(e.FallbackProfileId);
        }
        if (IsRunning) EvaluateRules();
    }

    private void OnActiveProfileChanged(object? sender, AudioProfile? newProfile)
    {
        if (_isEngineSwitching) return;

        // User manually switched profile
        lock (_lock)
        {
            if (_cooldownFilter.IsInCooldown)
            {
                string proc = _cooldownFilter.ActiveCooldown?.ProcessName ?? string.Empty;
                _cooldownFilter.Cancel();
                CooldownCancelled?.Invoke(this, proc);
            }

            if (ActiveRule != null)
            {
                if (ActiveRule.IsGameMode) _manuallyOverriddenGameRule = ActiveRule.Id;
                _gameAudio?.Restore();
                _gameAudio = null;
                RestoreAllDuckedApps();
                ActiveRule = null;
                ActiveRuleChanged?.Invoke(this, null);
            }

            PreviousProfileId = newProfile?.Id;
        }
    }

    private void ClearGameOverrideAfterExit()
    {
        if (_manuallyOverriddenGameRule != null &&
            !_rules.Any(rule => rule.Id == _manuallyOverriddenGameRule &&
                rule.Triggers.ProcessNames.Any(_gameProcesses.Contains)))
            _manuallyOverriddenGameRule = null;
    }

    private void PruneTerminatedProcesses(object? state)
    {
        if (!IsRunning) return;

        try
        {
            lock (_lock)
            {
                var watched = _rules.Where(r => r.Enabled && r.IsGameMode)
                    .SelectMany(r => r.Triggers.ProcessNames).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (watched.Length > 0 || _gameProcesses.Count > 0)
                {
                    _gameProcesses.Clear();
                    foreach (var name in watched)
                    {
                        string executable = System.IO.Path.GetFileNameWithoutExtension(name);
                        if (string.IsNullOrWhiteSpace(executable)) continue;
                        var processes = System.Diagnostics.Process.GetProcessesByName(executable);
                        try
                        {
                            if (processes.Any(process => process.SessionId == CurrentSessionId))
                            {
                                _gameProcesses.Add(name);
                                TryTrackProcessByNameLocked(name);
                            }
                        }
                        finally
                        {
                            foreach (var process in processes) process.Dispose();
                        }
                    }
                    ClearGameOverrideAfterExit();
                    EvaluateRules();
                }
            }
        }
        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

        if (_pausedUntil.HasValue && !RulesPaused) EvaluateRules();

        // Time-of-day rules: re-evaluate once per minute (the timer ticks every 3 s).
        int minute = Clock().Minute;
        if (minute != _lastEvaluatedMinute)
        {
            _lastEvaluatedMinute = minute;
            bool hasTimeRules;
            lock (_lock) hasTimeRules = _rules.Any(r => r.Enabled && r.Triggers.UseTimeWindow);
            if (hasTimeRules) EvaluateRules();
        }

        List<string> candidates;
        lock (_lock)
        {
            if (_runningProcesses.Count == 0) return;
            candidates = _runningProcesses.ToList();
        }

        foreach (var proc in candidates)
        {
            if (!string.IsNullOrEmpty(_foregroundProcess) &&
                string.Equals(_foregroundProcess, proc, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                string nameWithoutExt = proc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? proc[..^4]
                    : proc;

                var procs = System.Diagnostics.Process.GetProcessesByName(nameWithoutExt);
                if (procs == null || procs.Length == 0)
                {
                    // Process terminated in OS; trigger exit and cooldown (Fix SVC-06)
                    SimulateProcessExit(proc);
                }
                else
                {
                    foreach (var p in procs) { p.Dispose(); }
                }
            }
            catch (System.Exception swallowedEx1) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx1); }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Stop();
        _processWatcherTimer?.Dispose();

        _profileManager.ActiveProfileChanged -= OnActiveProfileChanged;
        _cooldownFilter.CooldownExpired -= OnCooldownFilterExpired;

        _cooldownFilter.Dispose();
        _duckingCoordinator.Dispose();

        if (_ownsWatchers)
        {
            _foregroundWatcher?.Dispose();
            _microphoneWatcher?.Dispose();
        }

        GC.SuppressFinalize(this);
    }

    private sealed class ProcessWaitHandle : WaitHandle
    {
        public ProcessWaitHandle(SafeProcessHandle processHandle)
        {
            SafeWaitHandle = new SafeWaitHandle(processHandle.DangerousGetHandle(), ownsHandle: false);
        }
    }

    private sealed class TrackedProcessWait : IDisposable
    {
        public Process Process { get; }
        public string RuleProcessName { get; }
        public ProcessWaitHandle WaitHandle { get; }
        public RegisteredWaitHandle? RegisteredWait { get; set; }

        public TrackedProcessWait(Process process, string ruleProcessName, ProcessWaitHandle waitHandle)
        {
            Process = process;
            RuleProcessName = ruleProcessName;
            WaitHandle = waitHandle;
        }

        public void Dispose()
        {
            try { RegisteredWait?.Unregister(null); } catch { }
            try { WaitHandle.Dispose(); } catch { }
            try { Process.Dispose(); } catch { }
        }
    }

    private sealed class NullAudioDuckingCoordinator : IAudioDuckingCoordinator
    {
        private readonly Dictionary<string, int> _baseline = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _ducked = new(StringComparer.OrdinalIgnoreCase);

        public bool IsDuckingActive => _ducked.Count > 0;
        public IReadOnlyDictionary<string, int> BaselineVolumes => _baseline;
        public IReadOnlyDictionary<string, int> DuckedVolumes => _ducked;

        public void ApplyDucking(IEnumerable<AppDuckingSetting> duckingSettings, IReadOnlyList<string>? excludeProcesses = null)
        {
            foreach (var s in duckingSettings)
            {
                if (excludeProcesses != null && excludeProcesses.Contains(s.ProcessName, StringComparer.OrdinalIgnoreCase)) continue;
                if (!_baseline.ContainsKey(s.ProcessName)) _baseline[s.ProcessName] = 100;
                _ducked[s.ProcessName] = s.TargetVolumePercent;
            }
        }

        public void RestoreDucking()
        {
            _baseline.Clear();
            _ducked.Clear();
        }

        public void UpdateBaselineVolume(string processName, int newVolumePercent)
        {
            _baseline[processName] = newVolumePercent;
        }

        public void Dispose() { }
    }
}
