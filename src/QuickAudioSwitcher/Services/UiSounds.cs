using System;
using System.Diagnostics;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services.Ui;

namespace QuickAudioSwitcher.Services
{
    /// <summary>
    /// App-wide entry point for island UI sounds. <see cref="Initialize"/> once at start-up with a settings accessor;
    /// <see cref="Play"/> is safe to call from any thread, at any time (it does nothing before initialisation).
    /// </summary>
    public static class UiSounds
    {
        private static UiSoundService? _service;
        private static long _obsCheckedAtMs;
        private static bool _obsRunning;

        public static void Initialize(Func<AppSettings?> getSettings)
        {
            _service?.Dispose();
            _service = new UiSoundService(
                () => getSettings()?.UiSounds,
                () => IsSuppressed(getSettings()?.UiSounds));
        }

        public static void Play(UiSound sound) => _service?.Play(sound);

        public static void Shutdown()
        {
            _service?.Dispose();
            _service = null;
        }

        /// <summary>
        /// Silent while OBS is running (proxy for "streaming or recording": the island's clicks must never reach a stream).
        /// Checked at most every 5 s. Call detection is not wired yet.
        /// </summary>
        private static bool IsSuppressed(UiSoundSettings? s)
        {
            if (s is not { MuteWhenStreaming: true }) return false;

            long now = Environment.TickCount64;
            if (now - _obsCheckedAtMs < 5000) return _obsRunning;
            _obsCheckedAtMs = now;
            try
            {
                var procs = Process.GetProcessesByName("obs64");
                _obsRunning = procs.Length > 0;
                foreach (var p in procs) p.Dispose();
            }
            catch
            {
                _obsRunning = false;
            }
            return _obsRunning;
        }
    }
}
