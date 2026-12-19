using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services;

public class AudioDuckingCoordinator : IAudioDuckingCoordinator
{
    private static readonly string[] CallStreamProcesses =
    [
        "discord", "zoom", "ms-teams", "teams", "slack", "skype"
    ];

    private static readonly string[] BrowserProcesses =
    [
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc"
    ];

    private readonly IAudioSessionService _audioSessionService;
    private readonly ConcurrentDictionary<string, int> _baselineVolumes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _duckedVolumes = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _syncLock = new();
    private bool _disposed;

    public bool IsDuckingActive => !_baselineVolumes.IsEmpty;
    public IReadOnlyDictionary<string, int> BaselineVolumes => _baselineVolumes;
    public IReadOnlyDictionary<string, int> DuckedVolumes => _duckedVolumes;

    public AudioDuckingCoordinator(IAudioSessionService audioSessionService)
    {
        _audioSessionService = audioSessionService ?? throw new ArgumentNullException(nameof(audioSessionService));
        _audioSessionService.SessionVolumeChanged += OnSessionVolumeChanged;
    }

    public void ApplyDucking(IEnumerable<AppDuckingSetting> duckingSettings, IReadOnlyList<string>? excludeProcesses = null)
    {
        if (duckingSettings == null) return;

        lock (_syncLock)
        {
            var activeSessions = _audioSessionService.GetActiveSessions();

            foreach (var setting in duckingSettings)
            {
                if (string.IsNullOrWhiteSpace(setting.ProcessName)) continue;
                if (excludeProcesses != null && excludeProcesses.Contains(setting.ProcessName, StringComparer.OrdinalIgnoreCase)) continue;

                int targetPercent = Math.Clamp(setting.TargetVolumePercent, 0, 100);
                string procName = setting.ProcessName.Trim();

                // CRITICAL (F13_BVA_ConsecutiveRulesBaseline):
                // If baseline already exists for this app, preserve it! Do NOT overwrite with ducked volume.
                if (!_baselineVolumes.ContainsKey(procName))
                {
                    var session = activeSessions.FirstOrDefault(s => string.Equals(s.ProcessName, procName, StringComparison.OrdinalIgnoreCase));
                    int currentBaseline = session != null ? AudioMath.AmplitudeToPercent(session.Volume) : 100;
                    _baselineVolumes[procName] = currentBaseline;
                }

                _duckedVolumes[procName] = targetPercent;

                // Apply to active sessions if present
                float targetAmp = AudioMath.PercentToAmplitude(targetPercent);
                foreach (var session in activeSessions.Where(s => string.Equals(s.ProcessName, procName, StringComparison.OrdinalIgnoreCase)))
                {
                    try
                    {
                        _audioSessionService.SetSessionVolume(session.GroupKey, targetAmp, isTransient: true);
                    }
                    catch (System.Exception swallowedEx1)
                    {
                        QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx1);
                        // Shield session volume adjustment errors
                    }
                }
            }
        }
    }

    public void RestoreDucking()
    {
        lock (_syncLock)
        {
            if (_baselineVolumes.IsEmpty) return;

            var activeSessions = _audioSessionService.GetActiveSessions();

            foreach (var kvp in _baselineVolumes)
            {
                string procName = kvp.Key;
                int baselinePercent = kvp.Value;
                float baselineAmp = AudioMath.PercentToAmplitude(baselinePercent);

                foreach (var session in activeSessions.Where(s => string.Equals(s.ProcessName, procName, StringComparison.OrdinalIgnoreCase)))
                {
                    try
                    {
                        _audioSessionService.SetSessionVolume(session.GroupKey, baselineAmp, isTransient: true);
                    }
                    catch (System.Exception swallowedEx2)
                    {
                        QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx2);
                        // Shield session volume restore errors
                    }
                }
            }

            _baselineVolumes.Clear();
            _duckedVolumes.Clear();
        }
    }

    public void UpdateBaselineVolume(string processName, int newVolumePercent)
    {
        if (string.IsNullOrWhiteSpace(processName)) return;
        _baselineVolumes[processName.Trim()] = Math.Clamp(newVolumePercent, 0, 100);
    }

    /// <summary>
    /// Returns true if the process is a known call app (Discord, Zoom, Teams, Slack, Skype)
    /// or a browser currently holding an active microphone stream.
    /// </summary>
    public static bool IsCallStreamProcess(string? processName, IReadOnlyList<string>? activeMicProcesses = null)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        string clean = processName.Replace(".exe", "", StringComparison.OrdinalIgnoreCase).Trim();

        foreach (var callApp in CallStreamProcesses)
        {
            if (string.Equals(clean, callApp, StringComparison.OrdinalIgnoreCase) ||
                clean.IndexOf(callApp, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }

        if (activeMicProcesses != null && activeMicProcesses.Count > 0 &&
            BrowserProcesses.Any(b => string.Equals(clean, b, StringComparison.OrdinalIgnoreCase)))
        {
            return activeMicProcesses.Any(p =>
                string.Equals(p.Replace(".exe", "", StringComparison.OrdinalIgnoreCase).Trim(), clean, StringComparison.OrdinalIgnoreCase));
        }

        return false;
    }

    /// <summary>
    /// Ducks all non-call background media sessions smoothly to <paramref name="targetPercent"/> (default 15%),
    /// excluding active call streams and system sounds. Call <see cref="RestoreDucking"/> when the call ends.
    /// </summary>
    public void ApplyCallDucking(int targetPercent = 15, IReadOnlyList<string>? activeMicProcesses = null)
    {
        int clamped = Math.Clamp(targetPercent, 0, 100);
        var sessions = _audioSessionService.GetActiveSessions();
        var targets = new List<AppDuckingSetting>();
        var excluded = new List<string>();

        foreach (var s in sessions)
        {
            if (string.Equals(s.GroupKey, "#systemsounds", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(s.ProcessName, "System Sounds", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(s.ProcessName, "QuickAudioSwitcher", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (IsCallStreamProcess(s.ProcessName, activeMicProcesses))
            {
                excluded.Add(s.ProcessName);
            }
            else if (!string.IsNullOrWhiteSpace(s.ProcessName))
            {
                targets.Add(new AppDuckingSetting(s.ProcessName, clamped));
            }
        }

        if (targets.Count > 0)
        {
            ApplyDucking(targets, excluded);
        }
    }

    private void OnSessionVolumeChanged(object? sender, (string GroupKey, float Volume, bool IsMuted) e)
    {
        try
        {
            // If user adjusted volume manually while ducked, update the baseline to the user's intent
            var session = _audioSessionService.GetActiveSessions().FirstOrDefault(s => string.Equals(s.GroupKey, e.GroupKey, StringComparison.OrdinalIgnoreCase));
            if (session != null && _duckedVolumes.TryGetValue(session.ProcessName, out int duckedVal))
            {
                int currentVal = AudioMath.AmplitudeToPercent(e.Volume);
                if (currentVal != duckedVal)
                {
                    _baselineVolumes[session.ProcessName] = currentVal;
                }
            }
        }
        catch (System.Exception swallowedEx3)
        {
            QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx3);
            // Shield event handler
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _audioSessionService.SessionVolumeChanged -= OnSessionVolumeChanged;
        RestoreDucking();
        GC.SuppressFinalize(this);
    }
}
