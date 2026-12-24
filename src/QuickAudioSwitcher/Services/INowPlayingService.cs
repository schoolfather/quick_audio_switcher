using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace QuickAudioSwitcher.Services
{
    /// <summary>Compact summary of one active Windows media session for the multi-source switcher.</summary>
    public sealed record MediaSessionSummary(
        string Id,
        string SourceApp,
        string Title,
        bool IsPlaying,
        bool IsSelected);

    public enum MediaRepeatMode
    {
        None = 0,
        Track = 1,
        List = 2
    }

    /// <summary>What the system media session (Spotify, browser, YouTube Music...) is playing right now.</summary>
    /// <param name="Art">Album art / thumbnail as an encoded image (PNG/JPEG), when the app provides one.</param>
    /// <param name="Duration">Track length; zero when unknown (live streams).</param>
    /// <param name="Position">Play position at <paramref name="PositionAtUtc"/>; extrapolate while playing.</param>
    public sealed record NowPlayingInfo(
        string Title,
        string Artist,
        string SourceApp,
        bool IsPlaying,
        bool CanPrevious,
        bool CanNext,
        byte[]? Art = null,
        TimeSpan Duration = default,
        TimeSpan Position = default,
        DateTime PositionAtUtc = default,
        bool CanSeek = false,
        bool CanPlayPause = true,
        bool CanShuffle = false,
        bool IsShuffleActive = false,
        bool CanRepeat = false,
        MediaRepeatMode RepeatMode = MediaRepeatMode.None,
        string SourceAppId = "")
    {
        /// <summary>The play position right now (extrapolated while playing, clamped to the track length).</summary>
        public TimeSpan PositionNow(DateTime utcNow)
        {
            var pos = Position;
            if (IsPlaying && PositionAtUtc != default) pos += utcNow - PositionAtUtc;
            if (pos < TimeSpan.Zero) pos = TimeSpan.Zero;
            if (Duration > TimeSpan.Zero && pos > Duration) pos = Duration;
            return pos;
        }
    }

    /// <summary>Reads and controls the Windows media session (SMTC). Abstracted so the Island can be tested without WinRT.</summary>
    public interface INowPlayingService : IDisposable
    {
        /// <summary>Raised (on a background thread) whenever the track, play state or timeline changes.</summary>
        event EventHandler? Changed;

        /// <summary>The session to show: a playing one if any, otherwise the system's current one; null when there is none.</summary>
        NowPlayingInfo? Current { get; }

        /// <summary>All active media sessions currently available in Windows SMTC (used to switch sources when 2+ apps are open).</summary>
        IReadOnlyList<MediaSessionSummary> Sessions => Array.Empty<MediaSessionSummary>();

        /// <summary>Pins the Music tab to a specific session ID (from <see cref="MediaSessionSummary.Id"/>).</summary>
        void SelectSession(string sessionId) { }

        /// <summary>Cycles to the next available media session when multiple apps are open.</summary>
        void CycleSession() { }

        Task StartAsync();
        Task RefreshNowAsync() => Task.CompletedTask;
        Task TogglePlayPauseAsync();
        Task NextAsync();
        Task PreviousAsync();
        Task ToggleShuffleAsync() => Task.CompletedTask;
        Task CycleRepeatAsync() => Task.CompletedTask;

        /// <summary>Jumps to a position in the current track (only when <see cref="NowPlayingInfo.CanSeek"/>).</summary>
        Task SeekAsync(TimeSpan position);

        /// <summary>Pauses every playing session (used when the output device disappears).</summary>
        Task PauseAllAsync();

        /// <summary>
        /// Pauses every currently playing session and returns the exact session identifiers
        /// that were paused so callers (e.g. Meeting Mode) can resume only those sessions.
        /// </summary>
        Task<IReadOnlyList<string>> PauseAndCapturePlayingSessionsAsync() =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        /// <summary>
        /// Resumes only the specific sessions identified by <paramref name="sessionIds"/>
        /// returned from <see cref="PauseAndCapturePlayingSessionsAsync"/>.
        /// </summary>
        Task ResumeCapturedSessionsAsync(IReadOnlyList<string> sessionIds) => Task.CompletedTask;
    }
}
