using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Virtual Chat-Mix Engine that scales volume between voice chat applications and game/media audio
    /// using a smooth cubic response curve and transient session volume adjustments.
    /// </summary>
    public class ChatMixEngine : IChatMixEngine
    {
        private readonly IAudioSessionService _sessionService;
        private readonly AppSettings _appSettings;
        private readonly object _syncLock = new();

        /// <summary>
        /// Built-in list of well-known voice chat application process names.
        /// </summary>
        private static readonly HashSet<string> BuiltInChatApps = new(StringComparer.OrdinalIgnoreCase)
        {
            "discord",
            "discordcanary",
            "discordptb",
            "discorddevelopment",
            "teams",
            "ms-teams",
            "msteams",
            "zoom",
            "slack",
            "telegram",
            "ts3client_win64",
            "ts3client_win32",
            "teamspeak",
            "teamspeak3",
            "skype",
            "skypeapp",
            "element",
            "whatsapp",
            "viber",
            "steamchat",
            "line",
            "zalo",
            "zalocall"
        };

        private readonly ConcurrentDictionary<string, bool> _customChatApps = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, bool> _customGameApps = new(StringComparer.OrdinalIgnoreCase);

        private readonly ConcurrentDictionary<string, float> _baselineVolumes = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, float> _lastAppliedVolumes = new(StringComparer.OrdinalIgnoreCase);

        private string? _explicitGameSessionKey;
        private string? _explicitVoiceSessionKey;
        private float _balance = 0.0f;
        private ChatMixState _currentState = new(0.0f, 1.0f, 1.0f, false);
        private bool _disposed;

        /// <summary>Explicitly selected Game session key (v4 2-session picker; null = legacy multi-app heuristic).</summary>
        public string? SelectedGameSessionKey { get { lock (_syncLock) return _explicitGameSessionKey; } }
        /// <summary>Explicitly selected Voice session key (v4 2-session picker; null = legacy multi-app heuristic).</summary>
        public string? SelectedVoiceSessionKey { get { lock (_syncLock) return _explicitVoiceSessionKey; } }

        /// <summary>
        /// v4 2-session picker: assigns explicit Game &amp; Voice session keys. Rejects duplicate same-session selection.
        /// Returns false if gameSessionKey and voiceSessionKey refer to the exact same session.
        /// </summary>
        public bool SetSessionPair(string? gameSessionKey, string? voiceSessionKey)
        {
            string? g = string.IsNullOrWhiteSpace(gameSessionKey) ? null : gameSessionKey.Trim();
            string? v = string.IsNullOrWhiteSpace(voiceSessionKey) ? null : voiceSessionKey.Trim();
            if (g != null && v != null && string.Equals(g, v, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            bool shouldApply;
            lock (_syncLock)
            {
                if (_disposed) return false;
                _explicitGameSessionKey = g;
                _explicitVoiceSessionKey = v;
                shouldApply = Math.Abs(_balance) > 0.0001f;
            }

            if (shouldApply) ApplyCurrentMixCore();
            return true;
        }

        /// <summary>Auto-suggests a Game/Media session and a Voice session from currently active audio sessions.</summary>
        public (string? GameSessionKey, string? VoiceSessionKey) SuggestSessionPair()
        {
            var sessions = _sessionService.GetActiveSessions();
            if (sessions == null || sessions.Count == 0) return (null, null);

            var voice = sessions.FirstOrDefault(s =>
                !string.Equals(s.GroupKey, "#systemsounds", StringComparison.OrdinalIgnoreCase) &&
                IsChatApp(!string.IsNullOrEmpty(s.ProcessName) ? s.ProcessName : s.GroupKey));

            var candidates = sessions
                .Where(s =>
                    !string.Equals(s.GroupKey, "#systemsounds", StringComparison.OrdinalIgnoreCase) &&
                    (voice == null || !string.Equals(s.GroupKey, voice.GroupKey, StringComparison.OrdinalIgnoreCase)) &&
                    !IsChatApp(!string.IsNullOrEmpty(s.ProcessName) ? s.ProcessName : s.GroupKey))
                .ToList();

            static bool IsBackgroundMedia(string? proc)
            {
                string n = NormalizeProcessName(proc);
                return n is "spotify" or "vlc" or "foobar2000" or "applemusic" or "music" or "tidal";
            }

            var game = candidates.FirstOrDefault(s => !IsBackgroundMedia(s.ProcessName)) ?? candidates.FirstOrDefault();

            return (game?.GroupKey, voice?.GroupKey);
        }

        /// <summary>
        /// Fired whenever the Chat-Mix balance or volume scales change.
        /// </summary>
        public event EventHandler<ChatMixState>? BalanceChanged;

        /// <summary>
        /// Current balance value between -1.0f (pure Game) and +1.0f (pure Chat).
        /// </summary>
        public float Balance
        {
            get
            {
                lock (_syncLock)
                {
                    return _balance;
                }
            }
        }

        /// <summary>
        /// Current state snapshot of the Chat-Mix engine.
        /// </summary>
        public ChatMixState CurrentState
        {
            get
            {
                lock (_syncLock)
                {
                    return _currentState;
                }
            }
        }

        /// <summary>
        /// Indicates whether Chat-Mix is active (non-zero balance).
        /// </summary>
        public bool IsActive
        {
            get
            {
                lock (_syncLock)
                {
                    return _currentState.IsActive;
                }
            }
        }

        /// <summary>
        /// Initializes a new instance of <see cref="ChatMixEngine"/>.
        /// </summary>
        /// <param name="sessionService">Audio session service for enumerating and modifying session volumes.</param>
        /// <param name="appSettings">Application settings containing optional voice chat and profile configuration.</param>
        public ChatMixEngine(IAudioSessionService sessionService, AppSettings? appSettings = null)
        {
            _sessionService = sessionService ?? throw new ArgumentNullException(nameof(sessionService));
            _appSettings = appSettings ?? new AppSettings();

            _sessionService.SessionsChanged += OnSessionsChanged;
            _sessionService.SessionVolumeChanged += OnSessionVolumeChanged;
        }

        /// <summary>
        /// Calculates Game and Chat volume scales from balance in [-1.0f, +1.0f] using a cubic curve.
        /// For balance &lt;= 0: GameScale = 1.0, ChatScale = (1 - |b|)^3.
        /// For balance &gt; 0: ChatScale = 1.0, GameScale = (1 - b)^3.
        /// </summary>
        public static (float GameScale, float ChatScale) CalculateScales(float balance)
        {
            float b = Math.Clamp(balance, -1.0f, 1.0f);
            if (b <= 0.0f)
            {
                float chatDiff = 1.0f - Math.Abs(b);
                float chatScale = chatDiff * chatDiff * chatDiff;
                return (1.0f, Math.Clamp(chatScale, 0.0f, 1.0f));
            }
            else
            {
                float gameDiff = 1.0f - b;
                float gameScale = gameDiff * gameDiff * gameDiff;
                return (Math.Clamp(gameScale, 0.0f, 1.0f), 1.0f);
            }
        }

        /// <summary>
        /// Sets the balance to a specific value in [-1.0f, +1.0f].
        /// </summary>
        public void SetBalance(float balance)
        {
            if (float.IsNaN(balance) || float.IsInfinity(balance))
            {
                balance = 0.0f;
            }

            float clamped = Math.Clamp(balance, -1.0f, 1.0f);
            clamped = (float)Math.Round(clamped, 4);
            if (Math.Abs(clamped) < 0.0001f)
            {
                clamped = 0.0f;
            }

            ChatMixState newState;
            bool changed = false;

            lock (_syncLock)
            {
                if (_disposed) return;

                if (Math.Abs(_balance - clamped) > 0.0001f)
                {
                    _balance = clamped;
                    var (gameScale, chatScale) = CalculateScales(_balance);
                    _currentState = new ChatMixState(_balance, gameScale, chatScale, Math.Abs(_balance) > 0.0001f);
                    changed = true;
                }

                newState = _currentState;
            }

            ApplyCurrentMixCore();

            if (changed)
            {
                BalanceChanged?.Invoke(this, newState);
            }
        }

        /// <summary>
        /// Adjusts the balance by a relative delta (e.g. +0.05f or -0.05f).
        /// </summary>
        public void Nudge(float delta)
        {
            float target;
            lock (_syncLock)
            {
                target = _balance + delta;
            }
            SetBalance(target);
        }

        /// <summary>
        /// Resets the balance back to 0.0f (50:50 center, 100% Game / 100% Chat).
        /// </summary>
        public void Reset()
        {
            SetBalance(0.0f);
        }

        /// <summary>
        /// Registers a process name to be classified as a voice chat application.
        /// </summary>
        public void RegisterCustomChatApp(string processName)
        {
            string normalized = NormalizeProcessName(processName);
            if (string.IsNullOrEmpty(normalized)) return;

            bool shouldApply = false;
            lock (_syncLock)
            {
                _customChatApps[normalized] = true;
                _customGameApps.TryRemove(normalized, out _);
                shouldApply = Math.Abs(_balance) > 0.0001f;
            }

            if (shouldApply)
            {
                ApplyCurrentMixCore();
            }
        }

        /// <summary>
        /// Registers a process name to be explicitly classified as a game/media application.
        /// </summary>
        public void RegisterCustomGameApp(string processName)
        {
            string normalized = NormalizeProcessName(processName);
            if (string.IsNullOrEmpty(normalized)) return;

            bool shouldApply = false;
            lock (_syncLock)
            {
                _customGameApps[normalized] = true;
                _customChatApps.TryRemove(normalized, out _);
                shouldApply = Math.Abs(_balance) > 0.0001f;
            }

            if (shouldApply)
            {
                ApplyCurrentMixCore();
            }
        }

        /// <summary>
        /// Re-applies the current Chat-Mix volume scaling to all active audio sessions.
        /// </summary>
        public void ApplyCurrentMix()
        {
            ApplyCurrentMixCore();
        }

        /// <summary>
        /// Checks whether a given process name is recognized as a voice chat application.
        /// </summary>
        public bool IsChatApp(string? processName)
        {
            string normalized = NormalizeProcessName(processName);
            if (string.IsNullOrEmpty(normalized)) return false;

            if (_customChatApps.ContainsKey(normalized)) return true;
            if (_customGameApps.ContainsKey(normalized)) return false;

            if (BuiltInChatApps.Contains(normalized)) return true;

            if (_appSettings?.SmartDucking?.VoiceChatAppNames != null)
            {
                foreach (var name in _appSettings.SmartDucking.VoiceChatAppNames)
                {
                    if (string.Equals(NormalizeProcessName(name), normalized, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void ApplyCurrentMixCore()
        {
            IReadOnlyList<AudioSessionGroupInfo>? sessions;
            try
            {
                sessions = _sessionService.GetActiveSessions();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return;
            }

            if (sessions == null || sessions.Count == 0) return;

            var targets = new List<(string Key, float TargetVolume)>(sessions.Count);

            lock (_syncLock)
            {
                if (_disposed) return;

                float gameScale = _currentState.GameVolumeScale;
                float chatScale = _currentState.ChatVolumeScale;

                foreach (var session in sessions)
                {
                    if (string.IsNullOrEmpty(session.GroupKey)) continue;

                    string key = session.GroupKey;
                    string proc = !string.IsNullOrEmpty(session.ProcessName) ? session.ProcessName : session.GroupKey;

                    float scale;
                    if (_explicitGameSessionKey != null || _explicitVoiceSessionKey != null)
                    {
                        bool isSelectedVoice = _explicitVoiceSessionKey != null &&
                            string.Equals(key, _explicitVoiceSessionKey, StringComparison.OrdinalIgnoreCase);
                        bool isSelectedGame = _explicitGameSessionKey != null &&
                            string.Equals(key, _explicitGameSessionKey, StringComparison.OrdinalIgnoreCase);
                        if (!isSelectedVoice && !isSelectedGame) continue;
                        scale = isSelectedVoice ? chatScale : gameScale;
                    }
                    else
                    {
                        bool isChat = IsChatApp(proc);
                        scale = isChat ? chatScale : gameScale;
                    }

                    if (!_baselineVolumes.TryGetValue(key, out float baseline))
                    {
                        baseline = session.Volume;
                        _baselineVolumes[key] = baseline;
                    }

                    float targetVolume = Math.Clamp(baseline * scale, 0.0f, 1.0f);
                    _lastAppliedVolumes[key] = targetVolume;
                    targets.Add((key, targetVolume));
                }
            }

            foreach (var (key, targetVolume) in targets)
            {
                try
                {
                    _sessionService.SetSessionVolume(key, targetVolume, isTransient: true);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }
        }

        private void OnSessionsChanged(object? sender, EventArgs e)
        {
            bool shouldApply;
            lock (_syncLock)
            {
                if (_disposed) return;
                shouldApply = Math.Abs(_balance) > 0.0001f;
            }

            if (shouldApply)
            {
                ApplyCurrentMixCore();
            }
        }

        private void OnSessionVolumeChanged(object? sender, (string GroupKey, float Volume, bool IsMuted) e)
        {
            if (string.IsNullOrEmpty(e.GroupKey)) return;

            ChatMixState stateSnapshot;
            lock (_syncLock)
            {
                if (_disposed) return;

                // If this event was triggered by our own SetSessionVolume call, ignore it.
                if (_lastAppliedVolumes.TryGetValue(e.GroupKey, out float lastApplied) &&
                    Math.Abs(lastApplied - e.Volume) < 0.001f)
                {
                    return;
                }

                // External/manual volume adjustment by user.
                if (Math.Abs(_balance) < 0.0001f)
                {
                    _baselineVolumes[e.GroupKey] = e.Volume;
                    return;
                }

                stateSnapshot = _currentState;
            }

            // Infer base volume from the user adjustment outside _syncLock to avoid lock inversion
            IReadOnlyList<AudioSessionGroupInfo>? sessions = null;
            try
            {
                sessions = _sessionService.GetActiveSessions();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            var session = sessions?.FirstOrDefault(s => string.Equals(s.GroupKey, e.GroupKey, StringComparison.OrdinalIgnoreCase));
            string proc = session?.ProcessName ?? e.GroupKey;

            bool isChat = IsChatApp(proc);
            float currentScale = isChat ? stateSnapshot.ChatVolumeScale : stateSnapshot.GameVolumeScale;
            float newBaseline = currentScale > 0.001f
                ? Math.Clamp(e.Volume / currentScale, 0.0f, 1.0f)
                : e.Volume;

            lock (_syncLock)
            {
                if (_disposed) return;
                _baselineVolumes[e.GroupKey] = newBaseline;
            }
        }

        /// <summary>
        /// Normalizes a process name by trimming whitespace, stripping .exe extension, and converting to lowercase.
        /// </summary>
        public static string NormalizeProcessName(string? processName)
        {
            if (string.IsNullOrWhiteSpace(processName)) return string.Empty;
            string trimmed = processName.Trim();
            if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[..^4];
            }
            return trimmed.ToLowerInvariant();
        }

        /// <summary>
        /// Disposes the engine, unregisters event handlers, and resets session volumes back to baseline.
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;

            try
            {
                _sessionService.SessionsChanged -= OnSessionsChanged;
                _sessionService.SessionVolumeChanged -= OnSessionVolumeChanged;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            try
            {
                Reset();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            lock (_syncLock)
            {
                _disposed = true;
                _baselineVolumes.Clear();
                _lastAppliedVolumes.Clear();
            }

            GC.SuppressFinalize(this);
        }
    }
}
