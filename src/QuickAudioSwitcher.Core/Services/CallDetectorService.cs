using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Event-driven 3-tier call detector (~0% CPU idle):
    /// Tier A: Dedicated call apps (Zoom, Teams, Webex, Skype, Slack, FaceTime; Discord on active capture OR sustained render speech &gt; 1.2s).
    /// Tier B: Browser meetings (Chrome, Edge, Firefox, Brave, Opera, Vivaldi, Arc) matched across ALL PIDs sharing a browser executable.
    /// Tier C: Ignore list (OBS, NVIDIA Broadcast, Audacity, Sound Recorder, SpeechRuntime, user ignores, and games unless enabled).
    /// </summary>
    public sealed class CallDetectorService : ICallDetectorService
    {
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        private const uint EVENT_OBJECT_NAMECHANGE = 0x800C;
        private const int OBJID_WINDOW = 0;

        private const float DefaultDiscordSpeechPeakThreshold = 0.03f;

        private static readonly TimeSpan DefaultMicReleaseDebounce = TimeSpan.FromMilliseconds(1500);
        private static readonly TimeSpan DefaultTitleLossDebounce = TimeSpan.FromMilliseconds(5000);
        private static readonly TimeSpan DefaultDiscordSpeechConfirmDuration = TimeSpan.FromMilliseconds(1200);

        private static readonly string[] DedicatedCallApps =
        [
            "zoom",
            "ms-teams",
            "msteams",
            "teams",
            "webex",
            "skype",
            "slack",
            "facetime"
        ];

        private static readonly string[] BrowserProcessNames =
        [
            "chrome",
            "msedge",
            "firefox",
            "brave",
            "opera",
            "vivaldi",
            "arc"
        ];

        private static readonly (string Pattern, string DisplayName)[] BrowserMeetingTitlePatterns =
        [
            ("Google Meet", "Google Meet"),
            ("Meet -", "Google Meet"),
            ("Meet –", "Google Meet"),
            ("Microsoft Teams", "Microsoft Teams"),
            ("Slack Huddle", "Slack Huddle"),
            ("Whereby", "Whereby"),
            ("Gather", "Gather"),
            ("Discord", "Discord"),
            ("Zoom", "Zoom")
        ];

        private static readonly HashSet<string> KnownGameProcesses = new(StringComparer.OrdinalIgnoreCase)
        {
            "cs2", "csgo", "valorant", "valorant-win64-shipping",
            "fortniteclient-win64-shipping", "league of legends", "dota2",
            "overwatch", "r5apex", "apex", "cod", "warzone", "tslgame",
            "eldenring", "minecraft", "javaw", "robloxplayerbeta",
            "gta5", "fivem", "rainbowsix", "rainbow6", "rocketleague",
            "genshinimpact", "starrail", "pubg"
        };

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        private delegate void WinEventProc(
            IntPtr hWinEventHook,
            uint eventType,
            IntPtr hwnd,
            int idObject,
            int idChild,
            uint dwEventThread,
            uint dwmsEventTime);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLengthW(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(
            uint eventMin,
            uint eventMax,
            IntPtr hmodWinEventProc,
            WinEventProc lpfnWinEventProc,
            uint idProcess,
            uint idThread,
            uint dwFlags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        private readonly IMicrophoneWatcher _micWatcher;
        private readonly IAudioSessionService? _audioSessionService;
        private readonly SettingsManager? _settingsManager;
        private readonly Func<MeetingModeSettings>? _settingsProvider;
        private readonly Func<IReadOnlyList<VisibleWindowInfo>> _windowEnumerator;
        private readonly bool _usesDefaultWindowEnumerator;
        private readonly Func<DateTimeOffset> _clock;
        private readonly Func<string, bool>? _isGameProcess;
        private readonly TimeSpan _micReleaseDebounce;
        private readonly TimeSpan _titleLossDebounce;
        private readonly TimeSpan _discordSpeechConfirmDuration;
        private readonly float _discordSpeechThreshold;

        private readonly object _sync = new();
        private readonly WinEventProc _winEventDelegate;
        private IntPtr _foregroundHook;
        private IntPtr _nameChangeHook;
        private Timer? _wakeTimer;
        private Timer? _winEventDebounceTimer;

        private bool _isRunning;
        private bool _disposed;

        private bool _isCallActive;
        private string? _activeCallApp;
        private string? _activeCallDisplayName;
        private bool _isListenOnly;

        private bool _lastMatchWasTitleBased;
        private DateTimeOffset? _pendingReleaseSinceUtc;
        private DateTimeOffset? _discordSpeechSinceUtc;

        private bool _isCurrentCallIgnored;
        private string? _ignoredCallApp;

        public event EventHandler<CallStateChangedEventArgs>? CallStateChanged;

        public bool IsCallActive
        {
            get { lock (_sync) return _isCallActive; }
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

        public bool IsCurrentCallIgnored
        {
            get { lock (_sync) return _isCurrentCallIgnored; }
        }

        public CallDetectorService(
            IMicrophoneWatcher micWatcher,
            IAudioSessionService? audioSessionService = null,
            SettingsManager? settingsManager = null,
            Func<MeetingModeSettings>? settingsProvider = null,
            Func<IReadOnlyList<VisibleWindowInfo>>? windowEnumerator = null,
            Func<DateTimeOffset>? clock = null,
            Func<string, bool>? isGameProcess = null,
            TimeSpan? micReleaseDebounce = null,
            TimeSpan? titleLossDebounce = null,
            TimeSpan? discordSpeechConfirmDuration = null,
            float discordSpeechThreshold = DefaultDiscordSpeechPeakThreshold)
        {
            _micWatcher = micWatcher ?? throw new ArgumentNullException(nameof(micWatcher));
            _audioSessionService = audioSessionService;
            _settingsManager = settingsManager;
            _settingsProvider = settingsProvider;
            _usesDefaultWindowEnumerator = windowEnumerator == null;
            _windowEnumerator = windowEnumerator ?? EnumerateVisibleWindows;
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
            _isGameProcess = isGameProcess;
            _micReleaseDebounce = micReleaseDebounce ?? DefaultMicReleaseDebounce;
            _titleLossDebounce = titleLossDebounce ?? DefaultTitleLossDebounce;
            _discordSpeechConfirmDuration = discordSpeechConfirmDuration ?? DefaultDiscordSpeechConfirmDuration;
            _discordSpeechThreshold = float.IsNaN(discordSpeechThreshold) ? DefaultDiscordSpeechPeakThreshold : Math.Clamp(discordSpeechThreshold, 0.001f, 1.0f);
            _winEventDelegate = OnWinEvent;
        }

        public void Start()
        {
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(CallDetectorService));
                if (_isRunning) return;
                _isRunning = true;
            }

            _micWatcher.MicActiveStateChanged += OnMicActiveStateChanged;
            if (_micWatcher is MicrophoneWatcher concreteWatcher)
            {
                concreteWatcher.ActiveProcessesChanged += OnActiveMicProcessesChanged;
            }

            if (_audioSessionService != null)
            {
                _audioSessionService.SessionsChanged += OnSessionsChanged;
            }

            if (_usesDefaultWindowEnumerator && OperatingSystem.IsWindows() && SynchronizationContext.Current != null)
            {
                InstallWinEventHooks();
            }

            EvaluateNow();
        }

        public void Stop()
        {
            bool wasRunning;
            lock (_sync)
            {
                wasRunning = _isRunning;
                _isRunning = false;
                DisposeTimersLocked();
            }

            if (!wasRunning) return;

            _micWatcher.MicActiveStateChanged -= OnMicActiveStateChanged;
            if (_micWatcher is MicrophoneWatcher concreteWatcher)
            {
                concreteWatcher.ActiveProcessesChanged -= OnActiveMicProcessesChanged;
            }

            if (_audioSessionService != null)
            {
                _audioSessionService.SessionsChanged -= OnSessionsChanged;
            }

            RemoveWinEventHooks();
            ResetState(raiseEvent: true);
        }

        public void IgnoreCurrentCall()
        {
            CallStateChangedEventArgs? argsToRaise = null;
            lock (_sync)
            {
                if (!_isCallActive) return;

                _isCurrentCallIgnored = true;
                _ignoredCallApp = _activeCallApp;
                _pendingReleaseSinceUtc = null;
                CancelWakeTimerLocked();

                _isCallActive = false;
                _activeCallApp = null;
                _activeCallDisplayName = null;
                _isListenOnly = false;
                argsToRaise = new CallStateChangedEventArgs(false, null, null, false);
            }

            if (argsToRaise != null)
            {
                CallStateChanged?.Invoke(this, argsToRaise);
            }
        }

        public void EvaluateNow()
        {
            if (_disposed) return;

            var settings = GetSettings();
            var now = _clock();
            var micProcesses = _micWatcher.ActiveMicProcesses ?? Array.Empty<string>();
            IReadOnlyList<VisibleWindowInfo> windows;
            try
            {
                windows = _windowEnumerator() ?? Array.Empty<VisibleWindowInfo>();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                windows = Array.Empty<VisibleWindowInfo>();
            }

            IReadOnlyList<AudioSessionGroupInfo> sessions = Array.Empty<AudioSessionGroupInfo>();
            if (_audioSessionService != null)
            {
                try
                {
                    sessions = _audioSessionService.GetActiveSessions() ?? Array.Empty<AudioSessionGroupInfo>();
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }

            var detection = DetectRawCall(micProcesses, windows, sessions, settings, now, out TimeSpan? discordConfirmWait);

            CallStateChangedEventArgs? argsToRaise = null;
            lock (_sync)
            {
                if (_disposed) return;

                if (detection != null)
                {
                    _pendingReleaseSinceUtc = null;

                    // If user ignored a different call earlier, clear the ignore marker now
                    if (_isCurrentCallIgnored &&
                        !string.Equals(_ignoredCallApp, detection.Value.AppKey, StringComparison.OrdinalIgnoreCase))
                    {
                        _isCurrentCallIgnored = false;
                        _ignoredCallApp = null;
                    }

                    if (_isCurrentCallIgnored &&
                        string.Equals(_ignoredCallApp, detection.Value.AppKey, StringComparison.OrdinalIgnoreCase))
                    {
                        ScheduleWakeTimerLocked(discordConfirmWait);
                        return;
                    }

                    _lastMatchWasTitleBased = detection.Value.IsTitleBased;
                    if (!_isCallActive ||
                        !string.Equals(_activeCallApp, detection.Value.AppKey, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(_activeCallDisplayName, detection.Value.DisplayName, StringComparison.Ordinal) ||
                        _isListenOnly != detection.Value.IsListenOnly)
                    {
                        _isCallActive = true;
                        _activeCallApp = detection.Value.AppKey;
                        _activeCallDisplayName = detection.Value.DisplayName;
                        _isListenOnly = detection.Value.IsListenOnly;
                        argsToRaise = new CallStateChangedEventArgs(
                            true,
                            _activeCallApp,
                            _activeCallDisplayName,
                            _isListenOnly);
                    }

                    ScheduleWakeTimerLocked(discordConfirmWait);
                }
                else if (_isCallActive)
                {
                    // Active call temporarily disappeared: apply title-loss (5s) or mic-release (1.5s) debounce
                    TimeSpan debounce = _lastMatchWasTitleBased ? _titleLossDebounce : _micReleaseDebounce;
                    if (_pendingReleaseSinceUtc == null)
                    {
                        _pendingReleaseSinceUtc = now;
                    }

                    TimeSpan elapsed = now - _pendingReleaseSinceUtc.Value;
                    if (elapsed >= debounce)
                    {
                        _pendingReleaseSinceUtc = null;
                        _isCallActive = false;
                        _activeCallApp = null;
                        _activeCallDisplayName = null;
                        _isListenOnly = false;
                        _lastMatchWasTitleBased = false;
                        _isCurrentCallIgnored = false;
                        _ignoredCallApp = null;
                        argsToRaise = new CallStateChangedEventArgs(false, null, null, false);
                        ScheduleWakeTimerLocked(discordConfirmWait);
                    }
                    else
                    {
                        TimeSpan remaining = debounce - elapsed;
                        TimeSpan? nextWake = discordConfirmWait.HasValue && discordConfirmWait.Value < remaining
                            ? discordConfirmWait
                            : remaining;
                        ScheduleWakeTimerLocked(nextWake);
                    }
                }
                else
                {
                    // Neither detected nor currently active -> clear ignore suppression if any
                    _pendingReleaseSinceUtc = null;
                    _lastMatchWasTitleBased = false;
                    _isCurrentCallIgnored = false;
                    _ignoredCallApp = null;
                    ScheduleWakeTimerLocked(discordConfirmWait);
                }
            }

            if (argsToRaise != null)
            {
                CallStateChanged?.Invoke(this, argsToRaise);
            }
        }

        private readonly record struct RawCallMatch(
            string AppKey,
            string DisplayName,
            bool IsListenOnly,
            bool IsTitleBased);

        private RawCallMatch? DetectRawCall(
            IReadOnlyList<string> micProcesses,
            IReadOnlyList<VisibleWindowInfo> windows,
            IReadOnlyList<AudioSessionGroupInfo> sessions,
            MeetingModeSettings settings,
            DateTimeOffset now,
            out TimeSpan? discordConfirmWait)
        {
            discordConfirmWait = null;

            var normalizedMicProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in micProcesses)
            {
                string norm = NormalizeProcessName(raw);
                if (string.IsNullOrEmpty(norm)) continue;
                if (IsIgnored(norm, settings)) continue;
                normalizedMicProcs.Add(norm);
            }

            // Tier A: Dedicated call apps with active microphone capture
            foreach (var proc in normalizedMicProcs)
            {
                if (TryMatchDedicatedCallApp(proc, out string appKey, out string displayName))
                {
                    ResetDiscordSpeechTracking();
                    return new RawCallMatch(appKey, displayName, IsListenOnly: false, IsTitleBased: false);
                }

                if (string.Equals(proc, "discord", StringComparison.OrdinalIgnoreCase))
                {
                    ResetDiscordSpeechTracking();
                    return new RawCallMatch("discord", "Discord", IsListenOnly: false, IsTitleBased: false);
                }

                if (IsCustomCallApp(proc, settings))
                {
                    ResetDiscordSpeechTracking();
                    return new RawCallMatch(proc, FormatDisplayName(proc), IsListenOnly: false, IsTitleBased: false);
                }
            }

            // Tier B: Browser meetings (matched across ALL PIDs sharing the browser executable name)
            var browserMeeting = DetectBrowserMeeting(windows, normalizedMicProcs, settings);
            if (browserMeeting != null)
            {
                return browserMeeting;
            }

            // Tier A (listen-only Discord): sustained render speech > 1.2s so notification pings don't false-trigger
            if (!IsIgnored("discord", settings))
            {
                float maxDiscordPeak = 0f;
                foreach (var session in sessions)
                {
                    string norm = NormalizeProcessName(session.ProcessName);
                    if (string.Equals(norm, "discord", StringComparison.OrdinalIgnoreCase) && !session.IsMuted)
                    {
                        if (session.PeakValue > maxDiscordPeak)
                            maxDiscordPeak = session.PeakValue;
                    }
                }

                if (maxDiscordPeak >= _discordSpeechThreshold)
                {
                    DateTimeOffset speechStart;
                    lock (_sync)
                    {
                        _discordSpeechSinceUtc ??= now;
                        speechStart = _discordSpeechSinceUtc.Value;
                    }

                    TimeSpan elapsed = now - speechStart;
                    if (elapsed >= _discordSpeechConfirmDuration)
                    {
                        return new RawCallMatch("discord", "Discord", IsListenOnly: true, IsTitleBased: false);
                    }

                    TimeSpan remaining = _discordSpeechConfirmDuration - elapsed;
                    if (remaining > TimeSpan.Zero)
                    {
                        discordConfirmWait = remaining;
                    }
                }
                else
                {
                    ResetDiscordSpeechTracking();
                }
            }
            else
            {
                ResetDiscordSpeechTracking();
            }

            return null;
        }

        private RawCallMatch? DetectBrowserMeeting(
            IReadOnlyList<VisibleWindowInfo> windows,
            HashSet<string> normalizedMicProcs,
            MeetingModeSettings settings)
        {
            foreach (var win in windows)
            {
                if (string.IsNullOrWhiteSpace(win.Title)) continue;

                string normProc = NormalizeProcessName(win.ProcessName);
                if (string.IsNullOrEmpty(normProc)) continue;
                if (!IsBrowserProcess(normProc)) continue;
                if (IsIgnored(normProc, settings)) continue;

                if (TryMatchMeetingWindowTitle(win.Title, out string serviceName))
                {
                    // Multi-process browsers (Chrome/Edge/Firefox/Brave/Arc) use separate PIDs for UI windows vs audio capture.
                    // Matching by normalized executable name correlates capture across ALL PIDs sharing the browser image path.
                    bool hasActiveMic = normalizedMicProcs.Contains(normProc);
                    return new RawCallMatch(
                        AppKey: normProc,
                        DisplayName: serviceName,
                        IsListenOnly: !hasActiveMic,
                        IsTitleBased: true);
                }
            }

            return null;
        }

        private void ResetDiscordSpeechTracking()
        {
            lock (_sync)
            {
                _discordSpeechSinceUtc = null;
            }
        }

        private bool IsIgnored(string normalizedProc, MeetingModeSettings settings)
        {
            if (string.IsNullOrEmpty(normalizedProc)) return true;
            if (string.Equals(normalizedProc, "quickaudioswitcher", StringComparison.OrdinalIgnoreCase))
                return true;

            string compactProc = RemoveSeparators(normalizedProc);

            var ignored = settings.IgnoredProcesses;
            if (ignored != null)
            {
                foreach (var entry in ignored)
                {
                    string normEntry = NormalizeProcessName(entry);
                    if (string.IsNullOrEmpty(normEntry)) continue;
                    string compactEntry = RemoveSeparators(normEntry);

                    if (string.Equals(normalizedProc, normEntry, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(compactProc, compactEntry, StringComparison.OrdinalIgnoreCase) ||
                        (compactEntry.Length >= 4 && compactProc.Contains(compactEntry, StringComparison.OrdinalIgnoreCase)))
                    {
                        return true;
                    }
                }
            }

            if (!settings.IncludeGameVoiceChat && IsGameOrLauncherProcess(normalizedProc))
            {
                return true;
            }

            return false;
        }

        private bool IsGameOrLauncherProcess(string normalizedProc)
        {
            if (_isGameProcess != null)
            {
                try
                {
                    if (_isGameProcess(normalizedProc))
                        return true;
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }

            if (SmartGameModeDetector.IsExcludedLauncher(normalizedProc))
                return true;

            return KnownGameProcesses.Contains(normalizedProc);
        }

        private static bool IsCustomCallApp(string normalizedProc, MeetingModeSettings settings)
        {
            var custom = settings.CustomCallApps;
            if (custom == null || custom.Count == 0) return false;

            foreach (var entry in custom)
            {
                string normEntry = NormalizeProcessName(entry);
                if (string.IsNullOrEmpty(normEntry)) continue;
                if (string.Equals(normalizedProc, normEntry, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static bool TryMatchDedicatedCallApp(string normalizedProc, out string appKey, out string displayName)
        {
            foreach (var app in DedicatedCallApps)
            {
                if (string.Equals(normalizedProc, app, StringComparison.OrdinalIgnoreCase) ||
                    normalizedProc.Contains(app, StringComparison.OrdinalIgnoreCase))
                {
                    appKey = app is "ms-teams" or "msteams" or "teams" ? "msteams" : app;
                    displayName = appKey switch
                    {
                        "zoom" => "Zoom",
                        "msteams" => "Microsoft Teams",
                        "webex" => "Webex",
                        "skype" => "Skype",
                        "slack" => "Slack",
                        "facetime" => "FaceTime",
                        _ => FormatDisplayName(appKey)
                    };
                    return true;
                }
            }

            appKey = string.Empty;
            displayName = string.Empty;
            return false;
        }

        private static bool IsBrowserProcess(string normalizedProc)
        {
            for (int i = 0; i < BrowserProcessNames.Length; i++)
            {
                if (string.Equals(normalizedProc, BrowserProcessNames[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool TryMatchMeetingWindowTitle(string title, out string displayName)
        {
            for (int i = 0; i < BrowserMeetingTitlePatterns.Length; i++)
            {
                var (pattern, label) = BrowserMeetingTitlePatterns[i];
                if (title.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                {
                    displayName = label;
                    return true;
                }
            }

            displayName = string.Empty;
            return false;
        }

        public static string NormalizeProcessName(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string trimmed = raw.Trim();

            try
            {
                if (trimmed.Contains('\\') || trimmed.Contains('/'))
                {
                    trimmed = Path.GetFileName(trimmed);
                }
            }
            catch { }

            if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                trimmed = trimmed[..^4];

            return trimmed.Trim().ToLowerInvariant();
        }

        private static string RemoveSeparators(string value) =>
            value.Replace(" ", "", StringComparison.Ordinal)
                 .Replace("-", "", StringComparison.Ordinal)
                 .Replace("_", "", StringComparison.Ordinal);

        private static string FormatDisplayName(string normalizedProc)
        {
            if (string.IsNullOrWhiteSpace(normalizedProc)) return "Call";
            return char.ToUpperInvariant(normalizedProc[0]) + normalizedProc[1..];
        }

        private MeetingModeSettings GetSettings()
        {
            if (_settingsProvider != null)
                return _settingsProvider() ?? new MeetingModeSettings();

            if (_settingsManager != null)
                return _settingsManager.CurrentSettings.MeetingMode ?? new MeetingModeSettings();

            return new MeetingModeSettings();
        }

        private void OnMicActiveStateChanged(object? sender, bool isActive) => EvaluateNow();
        private void OnActiveMicProcessesChanged(object? sender, IReadOnlyList<string> procs) => EvaluateNow();
        private void OnSessionsChanged(object? sender, EventArgs e) => EvaluateNow();

        private void OnWinEvent(
            IntPtr hWinEventHook,
            uint eventType,
            IntPtr hwnd,
            int idObject,
            int idChild,
            uint dwEventThread,
            uint dwmsEventTime)
        {
            if (_disposed || !_isRunning) return;
            if (eventType == EVENT_OBJECT_NAMECHANGE && idObject != OBJID_WINDOW) return;

            lock (_sync)
            {
                if (_disposed || !_isRunning) return;
                _winEventDebounceTimer ??= new Timer(_ =>
                {
                    if (!_disposed && _isRunning)
                        EvaluateNow();
                }, null, Timeout.Infinite, Timeout.Infinite);
                _winEventDebounceTimer.Change(150, Timeout.Infinite);
            }
        }

        private void InstallWinEventHooks()
        {
            if (_foregroundHook == IntPtr.Zero)
            {
                _foregroundHook = SetWinEventHook(
                    EVENT_SYSTEM_FOREGROUND,
                    EVENT_SYSTEM_FOREGROUND,
                    IntPtr.Zero,
                    _winEventDelegate,
                    0,
                    0,
                    WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            }

            if (_nameChangeHook == IntPtr.Zero)
            {
                _nameChangeHook = SetWinEventHook(
                    EVENT_OBJECT_NAMECHANGE,
                    EVENT_OBJECT_NAMECHANGE,
                    IntPtr.Zero,
                    _winEventDelegate,
                    0,
                    0,
                    WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            }
        }

        private void RemoveWinEventHooks()
        {
            if (_foregroundHook != IntPtr.Zero)
            {
                try { UnhookWinEvent(_foregroundHook); } catch { }
                _foregroundHook = IntPtr.Zero;
            }

            if (_nameChangeHook != IntPtr.Zero)
            {
                try { UnhookWinEvent(_nameChangeHook); } catch { }
                _nameChangeHook = IntPtr.Zero;
            }
        }

        private void ScheduleWakeTimerLocked(TimeSpan? delay)
        {
            if (!_isRunning || _disposed || !delay.HasValue)
            {
                CancelWakeTimerLocked();
                return;
            }

            int dueMs = (int)Math.Clamp(Math.Ceiling(delay.Value.TotalMilliseconds) + 25, 25, 10_000);
            _wakeTimer ??= new Timer(_ =>
            {
                if (!_disposed && _isRunning)
                    EvaluateNow();
            }, null, Timeout.Infinite, Timeout.Infinite);
            _wakeTimer.Change(dueMs, Timeout.Infinite);
        }

        private void CancelWakeTimerLocked()
        {
            try { _wakeTimer?.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
        }

        private void DisposeTimersLocked()
        {
            var wake = _wakeTimer;
            _wakeTimer = null;
            try { wake?.Dispose(); } catch { }

            var winDebounce = _winEventDebounceTimer;
            _winEventDebounceTimer = null;
            try { winDebounce?.Dispose(); } catch { }
        }

        private void ResetState(bool raiseEvent)
        {
            CallStateChangedEventArgs? args = null;
            lock (_sync)
            {
                _pendingReleaseSinceUtc = null;
                _discordSpeechSinceUtc = null;
                _lastMatchWasTitleBased = false;
                _isCurrentCallIgnored = false;
                _ignoredCallApp = null;

                if (_isCallActive)
                {
                    _isCallActive = false;
                    _activeCallApp = null;
                    _activeCallDisplayName = null;
                    _isListenOnly = false;
                    if (raiseEvent)
                        args = new CallStateChangedEventArgs(false, null, null, false);
                }
            }

            if (args != null)
            {
                CallStateChanged?.Invoke(this, args);
            }
        }

        /// <summary>Default Win32 visible top-level window enumerator across all desktop processes.</summary>
        public static IReadOnlyList<VisibleWindowInfo> EnumerateVisibleWindows()
        {
            if (!OperatingSystem.IsWindows())
                return Array.Empty<VisibleWindowInfo>();

            var list = new List<VisibleWindowInfo>();
            var pidNameCache = new Dictionary<int, string>();

            EnumWindows((hWnd, _) =>
            {
                if (!IsWindowVisible(hWnd)) return true;

                int length = GetWindowTextLengthW(hWnd);
                if (length <= 0) return true;

                GetWindowThreadProcessId(hWnd, out uint rawPid);
                int pid = unchecked((int)rawPid);
                if (pid <= 0) return true;

                var sb = new StringBuilder(length + 1);
                if (GetWindowTextW(hWnd, sb, sb.Capacity) <= 0) return true;
                string title = sb.ToString();
                if (string.IsNullOrWhiteSpace(title)) return true;

                if (!pidNameCache.TryGetValue(pid, out string? procName))
                {
                    try
                    {
                        using var proc = Process.GetProcessById(pid);
                        procName = proc.ProcessName;
                    }
                    catch
                    {
                        procName = string.Empty;
                    }
                    pidNameCache[pid] = procName;
                }

                if (!string.IsNullOrEmpty(procName))
                {
                    list.Add(new VisibleWindowInfo(pid, procName, title));
                }

                return true;
            }, IntPtr.Zero);

            return list;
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
