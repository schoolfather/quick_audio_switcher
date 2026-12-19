using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Launcher-aware Smart Game Mode detector (clean-room architecture inspired by macOS Game Mode):
    /// excludes game store launchers (Steam, Riot Client, Battle.net, Epic, EA, Ubisoft, Playnite)
    /// so heavy glass blur, Dock magnification, and top AppBar reservation are suspended ONLY when
    /// an actual game or exclusive fullscreen session is in front.
    /// </summary>
    public sealed class SmartGameModeDetector
    {
        private static readonly HashSet<string> ExcludedLaunchers = new(StringComparer.OrdinalIgnoreCase)
        {
            "steam",
            "steamwebhelper",
            "riotclientux",
            "riotclientservices",
            "riotclientcrashhandler",
            "battle.net",
            "battlenet",
            "epicgameslauncher",
            "epicwebhelper",
            "eadesktop",
            "eabackgroundservice",
            "ubisoftconnect",
            "upc",
            "goggalaxy",
            "galaxyclient",
            "playnite.desktopapp",
            "xboxpcapp"
        };

        private readonly HashSet<string> _configuredGameProcesses = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _lock = new();
        private bool _isGameModeActive;
        private string? _activeGameProcess;
        private string? _lastForegroundProcess;
        private bool _lastExclusiveFullscreen;

        public event EventHandler<bool>? GameModeChanged;

        public bool IsGameModeActive { get { lock (_lock) return _isGameModeActive; } }
        public string? ActiveGameProcess { get { lock (_lock) return _activeGameProcess; } }
        public bool LastExclusiveFullscreen { get { lock (_lock) return _lastExclusiveFullscreen; } }

        public SmartGameModeDetector(IEnumerable<string>? configuredGameProcesses = null)
        {
            if (configuredGameProcesses != null)
            {
                foreach (var p in configuredGameProcesses)
                {
                    string norm = NormalizeProcessName(p);
                    if (!string.IsNullOrEmpty(norm)) _configuredGameProcesses.Add(norm);
                }
            }
        }

        public void SetConfiguredGames(IEnumerable<string> processNames)
        {
            lock (_lock)
            {
                _configuredGameProcesses.Clear();
                foreach (var p in processNames)
                {
                    string norm = NormalizeProcessName(p);
                    if (!string.IsNullOrEmpty(norm)) _configuredGameProcesses.Add(norm);
                }
            }
        }

        public static bool IsExcludedLauncher(string? processName)
        {
            string norm = NormalizeProcessName(processName);
            return !string.IsNullOrEmpty(norm) && ExcludedLaunchers.Contains(norm);
        }

        /// <summary>
        /// Evaluates foreground process + fullscreen flag and raises <see cref="GameModeChanged"/> on state transitions.
        /// </summary>
        public bool Evaluate(string? foregroundProcessName, bool isExclusiveFullscreen)
        {
            string norm = NormalizeProcessName(foregroundProcessName);
            bool nextActive = false;
            string? nextGame = null;

            if (!string.IsNullOrEmpty(norm) && !IsExcludedLauncher(norm))
            {
                lock (_lock)
                {
                    if (isExclusiveFullscreen || _configuredGameProcesses.Contains(norm))
                    {
                        nextActive = true;
                        nextGame = norm;
                    }
                }
            }

            bool changed;
            lock (_lock)
            {
                _lastForegroundProcess = string.IsNullOrEmpty(norm) ? null : norm;
                _lastExclusiveFullscreen = isExclusiveFullscreen;
                changed = _isGameModeActive != nextActive;
                _isGameModeActive = nextActive;
                _activeGameProcess = nextGame;
            }

            if (changed) GameModeChanged?.Invoke(this, nextActive);
            return nextActive;
        }

        /// <summary>
        /// Re-evaluates fullscreen transitions for the same foreground process (e.g. Alt+Enter windowed &lt;-&gt; exclusive fullscreen)
        /// triggered by debounced <c>EVENT_OBJECT_LOCATIONCHANGE</c>.
        /// </summary>
        public bool EvaluateLocationChange(string? foregroundProcessName, bool isExclusiveFullscreen)
        {
            string? effectiveProcess = string.IsNullOrWhiteSpace(foregroundProcessName)
                ? GetLastForegroundProcess()
                : foregroundProcessName;
            return Evaluate(effectiveProcess, isExclusiveFullscreen);
        }

        private string? GetLastForegroundProcess()
        {
            lock (_lock) return _lastForegroundProcess;
        }

        public static string NormalizeProcessName(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string name = Path.GetFileName(raw.Trim());
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                name = name[..^4];
            return name.Trim().ToLowerInvariant();
        }
    }
}
