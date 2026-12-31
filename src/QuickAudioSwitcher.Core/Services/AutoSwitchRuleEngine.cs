using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using QuickAudioSwitcher.Core.Interop;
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
    private readonly SessionOwnershipLedger? _ledger;
    private string? _activeLedgerSessionId;
    private DateTime? _pausedUntil;
    private readonly Dictionary<string, RuleDecision> _lastRuns = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<RuleDecision> _executionLog = new(50);

    public IReadOnlyList<RuleDecision> GetExecutionLog()
    {
        lock (_lock) return _executionLog.ToList();
    }

    public void RecordExecutionDecision(RuleDecision decision)
    {
        if (decision == null) return;
        lock (_lock)
        {
            _lastRuns[decision.RuleId] = decision;
            _executionLog.Insert(0, decision);
            if (_executionLog.Count > 50) _executionLog.RemoveAt(_executionLog.Count - 1);
        }
    }

    /// <summary>Returns all currently matched enabled rules ordered by priority (winner first) for tie-break UI.</summary>
    public IReadOnlyList<RuleDecision> PreviewAllMatchedRules()
    {
        lock (_lock)
        {
            return _rules
                .Where(rule => rule.Enabled && IsRuleMatched(rule))
                .OrderBy(rule => rule.Priority)
                .Select(Describe)
                .ToList();
        }
    }

    /// <summary>Empty-state template (PDF 1 p.17): Zalo Call -> Study/Meeting Profile -> Restore on exit.</summary>
    public static AutoSwitchRule CreateZaloCallTemplate(string targetProfileId, string ruleName = "Zalo Call -> Study Group") => new()
    {
        Id = $"rule-zalo-{Guid.NewGuid():N}"[..18],
        Name = ruleName,
        Enabled = true,
        Priority = 1,
        Triggers = new RuleTriggers
        {
            ProcessNames = ["Zalo", "ZaloCall"],
            TriggerOnMicActive = true
        },
        Actions = new RuleActions
        {
            ApplyProfileId = targetProfileId,
            MuteSystemSounds = false
        },
        RevertOnExit = new RuleRevert
        {
            Enabled = true,
            CooldownSeconds = 3,
            FallbackProfileId = "previous"
        }
    };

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
            if (_ledger != null && _activeLedgerSessionId != null)
            {
                EndLedgerSessionSelectivelyLocked(restoreProfile: false, explicitFallbackProfile: null, afterUnlock: null);
            }
            else
            {
                RestoreAllDuckedApps();
            }
            ActiveRule = null;
            if (IsRunning) UpdateFallbackTimerLocked();
        }
        ActiveRuleChanged?.Invoke(this, null);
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
        IAudioRoutingService? routingService = null,
        SessionOwnershipLedger? ledger = null)
    {
        _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
        _settingsManager = settingsManager;
        _audioSessionService = audioSessionService;
        _licenseService = licenseService;
        _devices = audioDeviceService;
        _routing = routingService;
        _ledger = ledger;

        if (_licenseService != null)
        {
            _licenseService.LicenseChanged += OnLicenseChanged;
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
        List<Action>? afterUnlock = null;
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
            if (_gameAudio != null)
            {
                afterUnlock = [];
                RevertActiveRuleLocked(afterUnlock);
            }
            else RestoreAllDuckedApps();
            _gameProcesses.Clear();
            _manuallyOverriddenGameRule = null;
        }
        RunDeferred(afterUnlock);
    }

    public void EvaluateRules()
    {
        if (!IsRunning) return;
        List<Action>? afterUnlock = null;
        lock (_lock)
        {
            if (!IsRunning) return;
            if (_licenseService != null && !_licenseService.IsPro)
            {
                if (_gameAudio != null)
                {
                    afterUnlock = [];
                    RevertActiveRuleLocked(afterUnlock);
                }
                else
                {
                    return;
                }
            }
            else
            {
                if (RulesPaused) return;
                _pausedUntil = null;
                var bestRule = BestRule();

                if (bestRule != null)
                {
                    if (ActiveRule?.Id != bestRule.Id)
                    {
                        afterUnlock = [];
                        ApplyRuleLocked(bestRule, afterUnlock);
                    }
                    _gameAudio?.ApplyNewSessions();
                }
                else if (ActiveRule != null && !_cooldownFilter.IsInCooldown)
                {
                    // No rules match and no cooldown pending: revert active rule
                    afterUnlock = [];
                    RevertActiveRuleLocked(afterUnlock);
                }
            }
        }
        RunDeferred(afterUnlock);
    }

    private static void RunDeferred(List<Action>? actions)
    {
        if (actions == null || actions.Count == 0) return;
        for (int i = 0; i < actions.Count; i++)
        {
            actions[i]();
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

    private void ApplyRuleLocked(AutoSwitchRule rule, List<Action> afterUnlock)
    {
        if (_cooldownFilter.IsInCooldown)
        {
            string cancelledProc = _cooldownFilter.ActiveCooldown?.ProcessName ?? string.Empty;
            _cooldownFilter.Cancel();
            afterUnlock.Add(() => CooldownCancelled?.Invoke(this, cancelledProc));
        }

        if (_gameAudio != null || (rule.IsGameMode && ActiveRule != null)) RevertActiveRuleLocked(afterUnlock);

        if (ActiveRule == null)
        {
            PreviousProfileId = _profileManager.ActiveProfile?.Id;
        }

        ActiveRule = rule;
        _lastRuns[rule.Id] = Describe(rule);

        // Start a ledger session for this rule when a SessionOwnershipLedger is wired
        string? ledgerSessionId = null;
        if (_ledger != null)
        {
            if (_activeLedgerSessionId != null)
            {
                ClearActiveLedgerSessionQuietlyLocked();
            }
            ledgerSessionId = $"rule:{rule.Id}:{Guid.NewGuid():N}";
            _activeLedgerSessionId = ledgerSessionId;
            _ledger.BeginSession(ledgerSessionId);
        }

        if (rule.IsGameMode)
        {
            var profile = _profileManager.Profiles.FirstOrDefault(p => p.Id == rule.Actions.ApplyProfileId);
            if (profile != null && _devices != null && _audioSessionService != null)
            {
                string? beforeRender = _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id;
                string? beforeCapture = _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)?.Id
                                     ?? _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole)?.Id;

                _gameAudio = new GameAudioOverride(_devices, _audioSessionService, profile, _routing);
                _gameAudio.ApplyDevices(_settingsManager?.CurrentSettings.Devices.KeepCommunicationsLinked ?? true);

                if (_ledger != null && ledgerSessionId != null)
                {
                    string? afterRender = _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id;
                    if (!string.IsNullOrEmpty(beforeRender) && !string.IsNullOrEmpty(afterRender) &&
                        !string.Equals(beforeRender, afterRender, StringComparison.OrdinalIgnoreCase))
                    {
                        _ledger.RecordMutation(ledgerSessionId, rule.Id, MutationTargetKind.PlaybackDevice, "default-render", beforeRender, afterRender);
                    }

                    string? afterCapture = _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)?.Id
                                        ?? _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole)?.Id;
                    if (!string.IsNullOrEmpty(beforeCapture) && !string.IsNullOrEmpty(afterCapture) &&
                        !string.Equals(beforeCapture, afterCapture, StringComparison.OrdinalIgnoreCase))
                    {
                        _ledger.RecordMutation(ledgerSessionId, rule.Id, MutationTargetKind.CaptureDevice, "default-capture", beforeCapture, afterCapture);
                    }
                }
            }
            var activatedGameRule = ActiveRule;
            afterUnlock.Add(() => ActiveRuleChanged?.Invoke(this, activatedGameRule));
            return;
        }

        // Snapshot mic mute state before profile activation (Release Blocker #3: never auto-unmute a user-muted mic)
        string? applyProfileId = rule.Actions.ApplyProfileId;
        var targetProfile = !string.IsNullOrEmpty(applyProfileId)
            ? _profileManager.Profiles.FirstOrDefault(p => string.Equals(p.Id, applyProfileId, StringComparison.OrdinalIgnoreCase))
            : null;
        AudioDeviceInfo? preCaptureMic = null;
        bool micWasMutedBeforeRule = false;
        if (_devices != null && targetProfile != null)
        {
            string resolvedCaptureId = DefaultDeviceOverride.Resolve(
                _devices, EDataFlow.eCapture, targetProfile.CaptureDeviceId, targetProfile.FallbackCaptureDeviceId);
            if (!string.IsNullOrWhiteSpace(resolvedCaptureId))
            {
                preCaptureMic = _devices.GetActiveDevices(EDataFlow.eCapture)
                    .FirstOrDefault(d => string.Equals(d.Id, resolvedCaptureId, StringComparison.OrdinalIgnoreCase));
            }
            preCaptureMic ??= _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                          ?? _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole);
            micWasMutedBeforeRule = preCaptureMic?.IsMuted == true;
        }

        string? beforeRenderId = _devices?.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id;
        string? beforeCaptureId = _devices?.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)?.Id
                               ?? _devices?.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole)?.Id;

        var duckList = rule.Actions.DuckOtherApps != null && rule.Actions.DuckOtherApps.Count > 0
            ? rule.Actions.DuckOtherApps.ToList()
            : null;
        bool muteSysSounds = rule.Actions.MuteSystemSounds;
        var activatedRule = ActiveRule;

        afterUnlock.Add(() =>
        {
            // Activate Target Profile strictly outside _lock
            if (!string.IsNullOrEmpty(applyProfileId))
            {
                _isEngineSwitching = true;
                try
                {
                    _profileManager.ActivateProfile(applyProfileId);

                    // Release Blocker #3: if the user's mic was already muted before this automated rule ran,
                    // never allow an automated rule's ForceMicUnmute profile to unmute it behind their back.
                    if (_ledger != null && micWasMutedBeforeRule && preCaptureMic != null && _devices != null)
                    {
                        var liveMic = _devices.GetActiveDevices(EDataFlow.eCapture)
                            .FirstOrDefault(d => string.Equals(d.Id, preCaptureMic.Id, StringComparison.OrdinalIgnoreCase));
                        if (liveMic is { IsMuted: false })
                        {
                            _devices.SetMasterMute(preCaptureMic.Id, true);
                        }
                        if (ledgerSessionId != null)
                        {
                            _ledger.RecordMutation(ledgerSessionId, rule.Id, MutationTargetKind.MicMute, preCaptureMic.Id, "Muted", "Muted");
                        }
                    }
                }
                finally
                {
                    _isEngineSwitching = false;
                }

                if (_ledger != null && ledgerSessionId != null && _devices != null)
                {
                    string? afterRenderId = _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id;
                    if (!string.IsNullOrEmpty(beforeRenderId) && !string.IsNullOrEmpty(afterRenderId) &&
                        !string.Equals(beforeRenderId, afterRenderId, StringComparison.OrdinalIgnoreCase))
                    {
                        _ledger.RecordMutation(ledgerSessionId, rule.Id, MutationTargetKind.PlaybackDevice, "default-render", beforeRenderId, afterRenderId);
                    }

                    string? afterCaptureId = _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)?.Id
                                          ?? _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole)?.Id;
                    if (!string.IsNullOrEmpty(beforeCaptureId) && !string.IsNullOrEmpty(afterCaptureId) &&
                        !string.Equals(beforeCaptureId, afterCaptureId, StringComparison.OrdinalIgnoreCase))
                    {
                        _ledger.RecordMutation(ledgerSessionId, rule.Id, MutationTargetKind.CaptureDevice, "default-capture", beforeCaptureId, afterCaptureId);
                    }
                }
            }

            // Apply Ducking (FT-02)
            if (duckList != null)
            {
                var preSessions = _audioSessionService?.GetActiveSessions();
                _duckingCoordinator.ApplyDucking(duckList);

                foreach (var ducking in duckList)
                {
                    int current = GetAppVolume(ducking.ProcessName);
                    if (!_appBaselineVolumes.ContainsKey(ducking.ProcessName))
                    {
                        _appBaselineVolumes[ducking.ProcessName] = current;
                    }
                    _appCurrentVolumes[ducking.ProcessName] = ducking.TargetVolumePercent;

                    if (_ledger != null && ledgerSessionId != null && !string.IsNullOrWhiteSpace(ducking.ProcessName))
                    {
                        var matchedSession = preSessions?.FirstOrDefault(s => ProcessNamesMatch(s.ProcessName, ducking.ProcessName));
                        float beforeAmp = matchedSession?.Volume ?? AudioMath.PercentToAmplitude(_appBaselineVolumes[ducking.ProcessName]);
                        float appliedAmp = AudioMath.PercentToAmplitude(Math.Clamp(ducking.TargetVolumePercent, 0, 100));
                        string targetKey = matchedSession?.GroupKey ?? ducking.ProcessName.Trim();
                        _ledger.RecordMutation(
                            ledgerSessionId,
                            rule.Id,
                            MutationTargetKind.SessionVolume,
                            targetKey,
                            beforeAmp.ToString("0.###", CultureInfo.InvariantCulture),
                            appliedAmp.ToString("0.###", CultureInfo.InvariantCulture),
                            matchedSession?.PrimaryProcessId);
                    }
                }
            }

            if (muteSysSounds)
            {
                MuteSystemSounds();
                if (_ledger != null && ledgerSessionId != null)
                {
                    _ledger.RecordMutation(ledgerSessionId, rule.Id, MutationTargetKind.SessionMute, SystemSoundsKey, "Unmuted", "Muted");
                }
            }

            ActiveRuleChanged?.Invoke(this, activatedRule);
        });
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

    private void RevertActiveRuleLocked(List<Action> afterUnlock, string? explicitFallbackProfile = null)
    {
        bool isGameMode = ActiveRule?.IsGameMode == true;

        if (_ledger != null && _activeLedgerSessionId != null)
        {
            if (isGameMode)
            {
                _gameAudio?.Restore();
                _gameAudio = null;
                ClearActiveLedgerSessionQuietlyLocked();
            }
            else
            {
                EndLedgerSessionSelectivelyLocked(restoreProfile: true, explicitFallbackProfile: explicitFallbackProfile, afterUnlock: afterUnlock);
                _gameAudio?.Restore();
                _gameAudio = null;
            }

            ActiveRule = null;
            afterUnlock.Add(() => ActiveRuleChanged?.Invoke(this, null));
            return;
        }

        RestoreAllDuckedApps();

        string? target = isGameMode ? null : explicitFallbackProfile ?? PreviousProfileId;
        _gameAudio?.Restore();
        _gameAudio = null;
        if (!string.IsNullOrEmpty(target))
        {
            string targetId = target;
            afterUnlock.Add(() =>
            {
                _isEngineSwitching = true;
                try
                {
                    _profileManager.ActivateProfile(targetId);
                }
                finally
                {
                    _isEngineSwitching = false;
                }
            });
        }

        ActiveRule = null;
        afterUnlock.Add(() => ActiveRuleChanged?.Invoke(this, null));
    }

    private void EndLedgerSessionSelectivelyLocked(bool restoreProfile, string? explicitFallbackProfile, List<Action>? afterUnlock)
    {
        string? sessionId = _activeLedgerSessionId;
        _activeLedgerSessionId = null;

        if (_ledger == null || string.IsNullOrWhiteSpace(sessionId))
        {
            RestoreAllDuckedApps();
            return;
        }

        var activeSessions = _audioSessionService?.GetActiveSessions() ?? Array.Empty<AudioSessionGroupInfo>();
        AudioDeviceInfo? liveRender = _devices?.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);
        AudioDeviceInfo? liveCapture = _devices?.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                                    ?? _devices?.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole);

        AudioSessionGroupInfo? FindLiveSession(string targetId) =>
            activeSessions.FirstOrDefault(s =>
                string.Equals(s.GroupKey, targetId, StringComparison.OrdinalIgnoreCase) ||
                ProcessNamesMatch(s.ProcessName, targetId));

        var decisions = _ledger.EndSessionAndEvaluateRestore(sessionId, mut =>
        {
            switch (mut.TargetKind)
            {
                case MutationTargetKind.PlaybackDevice:
                    return liveRender?.Id;

                case MutationTargetKind.CaptureDevice:
                    return liveCapture?.Id;

                case MutationTargetKind.MicMute:
                {
                    var mic = _devices?.GetActiveDevices(EDataFlow.eCapture)
                        .FirstOrDefault(d => string.Equals(d.Id, mut.TargetId, StringComparison.OrdinalIgnoreCase)) ?? liveCapture;
                    return mic == null ? null : (mic.IsMuted ? "Muted" : "Unmuted");
                }

                case MutationTargetKind.SessionVolume:
                {
                    var s = FindLiveSession(mut.TargetId);
                    if (s != null) return s.Volume.ToString("0.###", CultureInfo.InvariantCulture);
                    if (_appCurrentVolumes.TryGetValue(mut.TargetId, out int pct))
                        return AudioMath.PercentToAmplitude(pct).ToString("0.###", CultureInfo.InvariantCulture);
                    return null;
                }

                case MutationTargetKind.SessionMute:
                {
                    var s = FindLiveSession(mut.TargetId);
                    return s == null ? null : (s.IsMuted ? "Muted" : "Unmuted");
                }

                default:
                    return null;
            }
        });

        bool userManuallyChangedDevice = decisions.Any(d =>
            !d.ShouldRestore &&
            string.Equals(d.Reason, "user_manually_changed", StringComparison.OrdinalIgnoreCase) &&
            d.Mutation.TargetKind is MutationTargetKind.PlaybackDevice or MutationTargetKind.CaptureDevice);

        bool shouldUnmuteSystemSounds = _mutedSystemSounds;
        var manuallyChangedVolumeTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dec in decisions)
        {
            var mut = dec.Mutation;
            if (mut.TargetKind == MutationTargetKind.SessionMute &&
                string.Equals(mut.TargetId, SystemSoundsKey, StringComparison.OrdinalIgnoreCase) &&
                !dec.ShouldRestore)
            {
                shouldUnmuteSystemSounds = false;
            }
            else if (mut.TargetKind == MutationTargetKind.SessionVolume && !dec.ShouldRestore)
            {
                manuallyChangedVolumeTargets.Add(mut.TargetId);
                var live = FindLiveSession(mut.TargetId);
                if (live != null)
                {
                    int livePct = AudioMath.AmplitudeToPercent(live.Volume);
                    _duckingCoordinator.UpdateBaselineVolume(live.ProcessName, livePct);
                    _appCurrentVolumes[live.ProcessName] = livePct;
                    _appBaselineVolumes.TryRemove(live.ProcessName, out _);
                }
            }
        }

        if (shouldUnmuteSystemSounds)
        {
            UnmuteSystemSounds();
        }
        else
        {
            _mutedSystemSounds = false;
        }

        _duckingCoordinator.RestoreDucking();
        foreach (var kvp in _appBaselineVolumes)
        {
            if (!manuallyChangedVolumeTargets.Contains(kvp.Key))
            {
                _appCurrentVolumes[kvp.Key] = kvp.Value;
            }
        }
        _appBaselineVolumes.Clear();

        if (!restoreProfile || userManuallyChangedDevice)
            return;

        string? target = explicitFallbackProfile ?? PreviousProfileId;
        if (!string.IsNullOrEmpty(target))
        {
            // Snapshot mic mute state before reverting profile so reverting never unmutes a user-muted mic
            var preRevertMic = _devices?.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                            ?? _devices?.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole);
            bool micMutedBeforeRevert = preRevertMic?.IsMuted == true;

            string targetId = target;
            void ActivateFallback()
            {
                _isEngineSwitching = true;
                try
                {
                    _profileManager.ActivateProfile(targetId);
                    if (micMutedBeforeRevert && preRevertMic != null && _devices != null)
                    {
                        var postMic = _devices.GetActiveDevices(EDataFlow.eCapture)
                            .FirstOrDefault(d => string.Equals(d.Id, preRevertMic.Id, StringComparison.OrdinalIgnoreCase));
                        if (postMic is { IsMuted: false })
                        {
                            _devices.SetMasterMute(preRevertMic.Id, true);
                        }
                    }
                }
                finally
                {
                    _isEngineSwitching = false;
                }
            }

            if (afterUnlock != null)
            {
                afterUnlock.Add(ActivateFallback);
            }
            else
            {
                ActivateFallback();
            }
        }
    }

    private void ClearActiveLedgerSessionQuietlyLocked()
    {
        if (_ledger == null || string.IsNullOrWhiteSpace(_activeLedgerSessionId)) return;
        string sid = _activeLedgerSessionId;
        _activeLedgerSessionId = null;
        try
        {
            _ledger.EndSessionAndEvaluateRestore(sid, _ => null);
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
        }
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
        bool cancelled;
        lock (_lock)
        {
            cancelled = TryCancelPendingCooldownLocked(processName);
        }
        if (cancelled)
        {
            CooldownCancelled?.Invoke(this, processName);
        }
    }

    private bool TryCancelPendingCooldownLocked(string processName) => _cooldownFilter.TryCancel(processName);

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
        bool cancelledCooldown;
        lock (_lock)
        {
            _runningProcesses.Add(proc);
            _gameProcesses.Add(proc);
            cancelledCooldown = TryCancelPendingCooldownLocked(proc);
        }
        if (cancelledCooldown)
        {
            CooldownCancelled?.Invoke(this, proc);
        }

        if (IsRunning) EvaluateRules();
    }

    public void SimulateWindowFocus(string processName)
    {
        string? cancelledProc = null;
        lock (_lock)
        {
            _foregroundProcess = string.IsNullOrWhiteSpace(processName) ? null : processName.Trim();
            if (!string.IsNullOrWhiteSpace(_foregroundProcess))
            {
                _runningProcesses.Add(_foregroundProcess);
                if (TryCancelPendingCooldownLocked(_foregroundProcess))
                {
                    cancelledProc = _foregroundProcess;
                }
            }
        }
        if (cancelledProc != null)
        {
            CooldownCancelled?.Invoke(this, cancelledProc);
        }

        if (IsRunning) EvaluateRules();
    }

    public void SimulateProcessExit(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return;

        string proc = processName.Trim();
        List<Action>? afterUnlock = null;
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
                    afterUnlock = [() => CooldownStarted?.Invoke(this, proc)];
                }
                else
                {
                    afterUnlock = [];
                    RevertActiveRuleLocked(afterUnlock);
                }
            }
        }

        RunDeferred(afterUnlock);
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
            List<string>? targetsToTrack = null;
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
                            targetsToTrack ??= [];
                            if (!targetsToTrack.Contains(target, StringComparer.OrdinalIgnoreCase))
                                targetsToTrack.Add(target);
                        }
                    }
                }
            }

            if (targetsToTrack != null)
            {
                foreach (var target in targetsToTrack)
                {
                    TrackProcessesByNameOutsideLock(target);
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

            List<string>? cancelledTargets = null;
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
                            if (TryCancelPendingCooldownLocked(target))
                            {
                                cancelledTargets ??= [];
                                cancelledTargets.Add(target);
                            }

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

            if (cancelledTargets != null)
            {
                foreach (var t in cancelledTargets)
                {
                    CooldownCancelled?.Invoke(this, t);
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

    private void TrackProcessesByNameOutsideLock(string ruleProcessName)
    {
        try
        {
            string executable = System.IO.Path.GetFileNameWithoutExtension(ruleProcessName);
            if (string.IsNullOrWhiteSpace(executable)) return;

            var procs = Process.GetProcessesByName(executable);
            RegisterQueriedProcessesOutsideLock(procs, ruleProcessName);
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
        }
    }

    private void RegisterQueriedProcessesOutsideLock(Process[] procs, string ruleProcessName)
    {
        var toDispose = new List<Process>();
        lock (_lock)
        {
            foreach (var proc in procs)
            {
                bool ownershipTransferred = false;
                try
                {
                    if (IsRunning && !_disposed && proc.SessionId == CurrentSessionId && !_trackedProcesses.ContainsKey(proc.Id))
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
                    if (!ownershipTransferred) toDispose.Add(proc);
                }
            }
        }

        foreach (var proc in toDispose)
        {
            ComHelper.SafeDispose(proc);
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
        List<Action>? afterUnlock = null;
        lock (_lock)
        {
            if (!IsRunning || ActiveRule == null || _pausedUntil.HasValue) return;
            afterUnlock = [() => CooldownCompleted?.Invoke(this, e.ProcessName)];
            RevertActiveRuleLocked(afterUnlock, e.FallbackProfileId);
        }
        RunDeferred(afterUnlock);
        if (IsRunning) EvaluateRules();
    }

    private void OnActiveProfileChanged(object? sender, AudioProfile? newProfile)
    {
        if (_isEngineSwitching) return;

        // User manually switched profile
        List<Action>? afterUnlock = null;
        lock (_lock)
        {
            if (_cooldownFilter.IsInCooldown)
            {
                string proc = _cooldownFilter.ActiveCooldown?.ProcessName ?? string.Empty;
                _cooldownFilter.Cancel();
                afterUnlock ??= [];
                afterUnlock.Add(() => CooldownCancelled?.Invoke(this, proc));
            }

            if (ActiveRule != null)
            {
                if (ActiveRule.IsGameMode) _manuallyOverriddenGameRule = ActiveRule.Id;
                _gameAudio?.Restore();
                _gameAudio = null;
                afterUnlock ??= [];
                if (_ledger != null && _activeLedgerSessionId != null)
                {
                    EndLedgerSessionSelectivelyLocked(restoreProfile: false, explicitFallbackProfile: null, afterUnlock: afterUnlock);
                }
                else
                {
                    RestoreAllDuckedApps();
                }
                ActiveRule = null;
                afterUnlock.Add(() => ActiveRuleChanged?.Invoke(this, null));
            }

            PreviousProfileId = newProfile?.Id;
        }
        RunDeferred(afterUnlock);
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
            string[] watched;
            bool hadGameProcesses;
            lock (_lock)
            {
                watched = _rules.Where(r => r.Enabled && r.IsGameMode)
                    .SelectMany(r => r.Triggers.ProcessNames).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                hadGameProcesses = _gameProcesses.Count > 0;
            }

            if (watched.Length > 0 || hadGameProcesses)
            {
                var foundGames = new List<(string Name, Process[] Procs)>();
                var toDispose = new List<Process>();
                foreach (var name in watched)
                {
                    string executable = System.IO.Path.GetFileNameWithoutExtension(name);
                    if (string.IsNullOrWhiteSpace(executable)) continue;
                    var processes = Process.GetProcessesByName(executable);
                    bool anyInSession = false;
                    foreach (var p in processes)
                    {
                        try
                        {
                            if (p.SessionId == CurrentSessionId) anyInSession = true;
                        }
                        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                        {
                            // Process exited or access denied while inspecting SessionId.
                        }
                    }
                    if (anyInSession)
                    {
                        foundGames.Add((name, processes));
                    }
                    else
                    {
                        toDispose.AddRange(processes);
                    }
                }

                lock (_lock)
                {
                    _gameProcesses.Clear();
                    foreach (var (name, procs) in foundGames)
                    {
                        _gameProcesses.Add(name);
                        foreach (var proc in procs)
                        {
                            bool ownershipTransferred = false;
                            try
                            {
                                if (IsRunning && !_disposed && proc.SessionId == CurrentSessionId && !_trackedProcesses.ContainsKey(proc.Id))
                                {
                                    ownershipTransferred = TryRegisterProcessWaitLocked(proc, name);
                                }
                            }
                            catch (Exception ex)
                            {
                                DiagnosticLogger.Instance.LogSwallowed(ex);
                            }
                            finally
                            {
                                if (!ownershipTransferred) toDispose.Add(proc);
                            }
                        }
                    }
                    ClearGameOverrideAfterExit();
                }

                foreach (var p in toDispose)
                {
                    ComHelper.SafeDispose(p);
                }

                EvaluateRules();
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
        if (_licenseService != null)
        {
            _licenseService.LicenseChanged -= OnLicenseChanged;
        }

        _cooldownFilter.Dispose();
        _duckingCoordinator.Dispose();

        if (_ownsWatchers)
        {
            _foregroundWatcher?.Dispose();
            _microphoneWatcher?.Dispose();
        }

        GC.SuppressFinalize(this);
    }

    private void OnLicenseChanged(object? sender, LicenseStatus status)
    {
        if (!_disposed && IsRunning) EvaluateRules();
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
            try { RegisteredWait?.Unregister(null); }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            ComHelper.SafeDispose(WaitHandle);
            ComHelper.SafeDispose(Process);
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
