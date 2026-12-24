using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Services;
using Windows.Media.Control;

namespace QuickAudioSwitcher.Services
{
    /// <summary>
    /// <see cref="INowPlayingService"/> on top of the Windows System Media Transport Controls
    /// (<c>GlobalSystemMediaTransportControlsSessionManager</c>). Works the same packaged and unpackaged.
    /// All WinRT callbacks arrive on thread-pool threads; consumers must marshal to the UI thread.
    /// </summary>
    public sealed class NowPlayingService : INowPlayingService
    {
        private const int MaxArtBytes = 2 * 1024 * 1024;

        private sealed class Subscription
        {
            public required GlobalSystemMediaTransportControlsSession Session { get; init; }
            public required Windows.Foundation.TypedEventHandler<GlobalSystemMediaTransportControlsSession, PlaybackInfoChangedEventArgs> OnPlayback { get; init; }
            public required Windows.Foundation.TypedEventHandler<GlobalSystemMediaTransportControlsSession, MediaPropertiesChangedEventArgs> OnProperties { get; init; }
            public required Windows.Foundation.TypedEventHandler<GlobalSystemMediaTransportControlsSession, TimelinePropertiesChangedEventArgs> OnTimeline { get; init; }
        }

        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly List<Subscription> _subscriptions = [];
        private readonly ConditionalWeakTable<GlobalSystemMediaTransportControlsSession, string> _sessionKeys = new();
        private readonly object _stateLock = new();
        private GlobalSystemMediaTransportControlsSessionManager? _manager;
        private GlobalSystemMediaTransportControlsSession? _selected;
        private string? _preferredSessionId;
        private NowPlayingInfo? _current;
        private IReadOnlyList<MediaSessionSummary> _sessions = Array.Empty<MediaSessionSummary>();
        private volatile bool _dirty;
        private bool _started;
        private bool _disposed;

        public event EventHandler? Changed;

        public NowPlayingInfo? Current
        {
            get { lock (_stateLock) return _current; }
        }

        public IReadOnlyList<MediaSessionSummary> Sessions
        {
            get { lock (_stateLock) return _sessions; }
        }

        public void SelectSession(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return;
            lock (_stateLock) _preferredSessionId = sessionId;
            _ = RefreshAsync();
        }

        public void CycleSession()
        {
            string? nextId = null;
            lock (_stateLock)
            {
                if (_sessions.Count < 2) return;
                int idx = -1;
                for (int i = 0; i < _sessions.Count; i++)
                {
                    if (_sessions[i].IsSelected) { idx = i; break; }
                }
                int nextIdx = (idx + 1) % _sessions.Count;
                nextId = _sessions[nextIdx].Id;
                _preferredSessionId = nextId;
            }
            if (nextId != null) _ = RefreshAsync();
        }

        private string _lastLoggedSessionsKey = "";

        public async Task StartAsync()
        {
            if (_disposed) return;
            if (_manager != null)
            {
                await RefreshAsync();
                return;
            }
            if (_started) return;
            _started = true;
            try
            {
                var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                if (_disposed || mgr == null)
                {
                    _started = false;
                    return;
                }
                _manager = mgr;
                _manager.SessionsChanged += (_, _) => _ = RefreshAsync();
                _manager.CurrentSessionChanged += (_, _) => _ = RefreshAsync();
                await RefreshAsync();
            }
            catch (Exception ex)
            {
                _started = false; // Allow retry when Music tab opens or after Sleep/Resume
                DiagnosticLogger.Instance.LogError("[NowPlaying] Media session manager unavailable", ex);
            }
        }

        public async Task RefreshNowAsync()
        {
            if (_disposed) return;
            if (_manager == null)
            {
                await StartAsync();
                return;
            }
            await RefreshAsync();
        }

        private void SyncSubscriptions(IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions)
        {
            // Compare by reference ONLY so recreated browser sessions (same SourceAppUserModelId, e.g. chrome.exe)
            // always drop the stale session object and subscribe to the new live session.
            foreach (var sub in _subscriptions.ToList())
            {
                if (sessions.Any(s => ReferenceEquals(s, sub.Session))) continue;
                Unsubscribe(sub);
            }
            foreach (var session in sessions)
            {
                if (_subscriptions.Any(s => ReferenceEquals(s.Session, session))) continue;
                var sub = new Subscription
                {
                    Session = session,
                    OnPlayback = (_, _) => _ = RefreshAsync(),
                    OnProperties = (_, _) => _ = RefreshAsync(),
                    OnTimeline = (_, _) => _ = RefreshAsync(),
                };
                session.PlaybackInfoChanged += sub.OnPlayback;
                session.MediaPropertiesChanged += sub.OnProperties;
                session.TimelinePropertiesChanged += sub.OnTimeline;
                _subscriptions.Add(sub);
            }
        }

        private void Unsubscribe(Subscription sub)
        {
            try
            {
                sub.Session.PlaybackInfoChanged -= sub.OnPlayback;
                sub.Session.MediaPropertiesChanged -= sub.OnProperties;
                sub.Session.TimelinePropertiesChanged -= sub.OnTimeline;
            }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _subscriptions.Remove(sub);
        }

        private async Task RefreshAsync()
        {
            if (_disposed || _manager == null) return;
            if (!await _gate.WaitAsync(0))
            {
                _dirty = true; // a refresh is running; it will run once more
                return;
            }
            try
            {
                do
                {
                    _dirty = false;
                    await ComputeAsync();
                } while (_dirty && !_disposed);
            }
            finally
            {
                _gate.Release();
            }
            if (_dirty && !_disposed) _ = RefreshAsync();
        }

        private async Task ComputeAsync()
        {
            NowPlayingInfo? info = null;
            var summaries = new List<MediaSessionSummary>();
            try
            {
                var sessions = _manager!.GetSessions();
                SyncSubscriptions(sessions);

                // Log session snapshot whenever the set of AUMID+PlaybackStatus changes for diagnostics.
                var logKey = string.Join("|", sessions.Select(s =>
                {
                    string st = "?";
                    try { st = s.GetPlaybackInfo()?.PlaybackStatus.ToString() ?? "?"; } catch { }
                    return $"{s.SourceAppUserModelId}:{st}";
                }));
                if (!string.Equals(logKey, _lastLoggedSessionsKey, StringComparison.Ordinal))
                {
                    _lastLoggedSessionsKey = logKey;
                    DiagnosticLogger.Instance.LogInfo($"[NowPlaying] SMTC sessions ({sessions.Count}): {(string.IsNullOrEmpty(logKey) ? "<none>" : logKey)}");
                }

                string? preferredId;
                lock (_stateLock) preferredId = _preferredSessionId;

                string KeyFor(GlobalSystemMediaTransportControlsSession s) =>
                    _sessionKeys.GetValue(s, static sess => $"{sess.SourceAppUserModelId}#{Guid.NewGuid():N}");

                GlobalSystemMediaTransportControlsSession? chosen = null;
                if (!string.IsNullOrWhiteSpace(preferredId))
                {
                    chosen = sessions.FirstOrDefault(s => string.Equals(KeyFor(s), preferredId, StringComparison.Ordinal))
                        ?? sessions.FirstOrDefault(s =>
                            string.Equals(s.SourceAppUserModelId, preferredId, StringComparison.OrdinalIgnoreCase) &&
                            s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                        ?? sessions.FirstOrDefault(s => string.Equals(s.SourceAppUserModelId, preferredId, StringComparison.OrdinalIgnoreCase));
                    if (chosen == null)
                    {
                        lock (_stateLock) _preferredSessionId = null;
                    }
                }

                if (chosen == null)
                {
                    var playing = sessions.FirstOrDefault(s =>
                        s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);
                    chosen = playing ?? _manager.GetCurrentSession() ?? sessions.FirstOrDefault();
                }

                lock (_stateLock) _selected = chosen;

                // Collect summaries for ALL active SMTC sessions (distinct per live session instance, even if same AUMID).
                foreach (var s in sessions)
                {
                    string aumid = s.SourceAppUserModelId ?? "";
                    if (string.IsNullOrWhiteSpace(aumid)) continue;
                    string key = KeyFor(s);
                    try
                    {
                        var spb = s.GetPlaybackInfo();
                        bool isPlaying = spb?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                        string sTitle = "";
                        try
                        {
                            var sp = await s.TryGetMediaPropertiesAsync();
                            sTitle = (sp?.Title ?? "").Trim();
                        }
                        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

                        if (string.IsNullOrWhiteSpace(sTitle) && !isPlaying && !ReferenceEquals(s, chosen)) continue;
                        bool isSel = ReferenceEquals(s, chosen);
                        summaries.Add(new MediaSessionSummary(key, FriendlySource(aumid), sTitle, isPlaying, isSel));
                    }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                }

                if (chosen != null)
                {
                    GlobalSystemMediaTransportControlsSessionMediaProperties? props = null;
                    try { props = await chosen.TryGetMediaPropertiesAsync(); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

                    var pb = chosen.GetPlaybackInfo();
                    string source = FriendlySource(chosen.SourceAppUserModelId);
                    string title = (props?.Title ?? "").Trim();
                    bool isPlaying = pb?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

                    // If Chrome is actively Playing during a brief track/ad transition where Title is temporarily empty,
                    // still show the active session instead of flashing "Nothing Playing".
                    if (string.IsNullOrWhiteSpace(title) && isPlaying && !string.IsNullOrWhiteSpace(source))
                    {
                        title = source;
                    }

                    if (!string.IsNullOrWhiteSpace(title) && pb != null)
                    {
                        string artist = (props?.Artist ?? "").Trim();

                        // Timeline: where in the track we are (and when that was measured, to extrapolate).
                        TimeSpan duration = default, position = default;
                        DateTime positionAt = default;
                        try
                        {
                            var tl = chosen.GetTimelineProperties();
                            if (tl != null)
                            {
                                duration = tl.EndTime - tl.StartTime;
                                position = tl.Position - tl.StartTime;
                                positionAt = tl.LastUpdatedTime.UtcDateTime;
                                if (duration < TimeSpan.Zero) duration = default;
                            }
                        }
                        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

                        // Fetch the cover only when the track changed (it is a stream read).
                        byte[]? art;
                        var previous = Current;
                        if (previous != null && previous.Title == title && previous.Artist == artist && previous.SourceApp == source && previous.Art != null)
                            art = previous.Art;
                        else
                            art = await ReadArtAsync(props);

                        bool canPlayPause = pb.Controls != null &&
                            ((pb.Controls.IsPlayEnabled) || (pb.Controls.IsPauseEnabled) || (pb.Controls.IsPlayPauseToggleEnabled));
                        bool canShuffle = pb.Controls?.IsShuffleEnabled ?? false;
                        bool isShuffle = pb.IsShuffleActive ?? false;
                        bool canRepeat = pb.Controls?.IsRepeatEnabled ?? false;
                        var repeatMode = pb.AutoRepeatMode switch
                        {
                            Windows.Media.MediaPlaybackAutoRepeatMode.Track => MediaRepeatMode.Track,
                            Windows.Media.MediaPlaybackAutoRepeatMode.List => MediaRepeatMode.List,
                            _ => MediaRepeatMode.None
                        };

                        info = new NowPlayingInfo(
                            title, artist, source,
                            isPlaying,
                            pb.Controls?.IsPreviousEnabled ?? false,
                            pb.Controls?.IsNextEnabled ?? false,
                            art, duration, position, positionAt,
                            (pb.Controls?.IsPlaybackPositionEnabled ?? false) && duration > TimeSpan.Zero,
                            canPlayPause,
                            canShuffle,
                            isShuffle,
                            canRepeat,
                            repeatMode,
                            chosen.SourceAppUserModelId ?? "");
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[NowPlaying] Refresh failed", ex);
            }

            bool changed;
            lock (_stateLock)
            {
                bool sessionsChanged = _sessions.Count != summaries.Count || !_sessions.SequenceEqual(summaries);
                changed = !Equals(_current, info) || sessionsChanged;
                _current = info;
                _sessions = summaries;
            }
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }

        private static async Task<byte[]?> ReadArtAsync(GlobalSystemMediaTransportControlsSessionMediaProperties? props)
        {
            try
            {
                var thumb = props?.Thumbnail;
                if (thumb == null) return null;
                using var stream = await thumb.OpenReadAsync();
                if (stream == null || stream.Size == 0 || stream.Size > MaxArtBytes) return null;
                using var read = stream.AsStreamForRead();
                using var ms = new MemoryStream((int)stream.Size);
                await read.CopyToAsync(ms);
                return ms.ToArray();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return null;
            }
        }

        internal static string FriendlySource(string? appUserModelId)
        {
            if (string.IsNullOrWhiteSpace(appUserModelId)) return "";
            string raw = appUserModelId.Trim();
            string lower = raw.ToLowerInvariant();

            // Known browser & media app AUMIDs (avoids Chrome's "Chrome.Profile1" -> "Profile1" bug).
            if (lower.Contains("youtubemusic") || lower.Contains("youtube music")) return "YT Music";
            if (lower.Contains("spotify")) return "Spotify";
            if (lower.Contains("applemusic") || lower.Contains("appleinc.applemusic")) return "Apple Music";
            if (lower.Contains("coccoc")) return "CocCoc";
            if (lower.Contains("chrome")) return "Chrome";
            if (lower.Contains("msedge") || lower.Contains("microsoftedge")) return "Edge";
            if (lower.Contains("brave")) return "Brave";
            if (lower.Contains("firefox")) return "Firefox";
            if (lower.Contains("opera")) return "Opera";
            if (lower.Contains("vivaldi")) return "Vivaldi";
            if (lower.Contains("arc.exe") || lower.Contains("thebrowsercompany")) return "Arc";
            if (lower.Contains("zunemusic") || lower.Contains("windowsmediaplayer")) return "Media Player";
            if (lower.Contains("vlc")) return "VLC";
            if (lower.Contains("foobar2000")) return "foobar2000";
            if (lower.Contains("potplayer")) return "PotPlayer";
            if (lower.Contains("tidal")) return "TIDAL";
            if (lower.Contains("discord")) return "Discord";
            if (lower.Contains("telegram")) return "Telegram";
            if (lower.Contains("zalo")) return "Zalo";

            string s = raw;
            int bang = s.IndexOf('!');
            if (bang > 0) s = s[..bang];
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];

            // Split dotted identifiers and skip meaningless trailing profile/default segments.
            var parts = s.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 1)
            {
                for (int i = parts.Length - 1; i >= 0; i--)
                {
                    string seg = parts[i];
                    if (seg.StartsWith("Profile", StringComparison.OrdinalIgnoreCase) ||
                        seg.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
                        seg.All(char.IsDigit))
                        continue;
                    return seg;
                }
            }
            return s;
        }

        private GlobalSystemMediaTransportControlsSession? Selected
        {
            get { lock (_stateLock) return _selected; }
        }

        public async Task TogglePlayPauseAsync()
        {
            try { if (Selected is { } s) await s.TryTogglePlayPauseAsync(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogError("[NowPlaying] Toggle failed", ex); }
        }

        public async Task NextAsync()
        {
            try { if (Selected is { } s) await s.TrySkipNextAsync(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogError("[NowPlaying] Next failed", ex); }
        }

        public async Task PreviousAsync()
        {
            try { if (Selected is { } s) await s.TrySkipPreviousAsync(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogError("[NowPlaying] Previous failed", ex); }
        }

        public async Task ToggleShuffleAsync()
        {
            try
            {
                if (Selected is not { } s) return;
                var pb = s.GetPlaybackInfo();
                if (pb?.Controls?.IsShuffleEnabled != true) return;
                bool next = !(pb.IsShuffleActive ?? false);
                await s.TryChangeShuffleActiveAsync(next);
            }
            catch (Exception ex) { DiagnosticLogger.Instance.LogError("[NowPlaying] ToggleShuffle failed", ex); }
        }

        public async Task CycleRepeatAsync()
        {
            try
            {
                if (Selected is not { } s) return;
                var pb = s.GetPlaybackInfo();
                if (pb?.Controls?.IsRepeatEnabled != true) return;
                var next = pb.AutoRepeatMode switch
                {
                    Windows.Media.MediaPlaybackAutoRepeatMode.None => Windows.Media.MediaPlaybackAutoRepeatMode.List,
                    Windows.Media.MediaPlaybackAutoRepeatMode.List => Windows.Media.MediaPlaybackAutoRepeatMode.Track,
                    _ => Windows.Media.MediaPlaybackAutoRepeatMode.None
                };
                await s.TryChangeAutoRepeatModeAsync(next);
            }
            catch (Exception ex) { DiagnosticLogger.Instance.LogError("[NowPlaying] CycleRepeat failed", ex); }
        }

        public async Task SeekAsync(TimeSpan position)
        {
            try
            {
                if (Selected is not { } s || Current is not { CanSeek: true }) return;
                // The position is relative to the timeline start, which the media app reports as 0 in practice.
                await s.TryChangePlaybackPositionAsync(position.Ticks);
            }
            catch (Exception ex) { DiagnosticLogger.Instance.LogError("[NowPlaying] Seek failed", ex); }
        }

        private string GetOrCreateSessionKey(GlobalSystemMediaTransportControlsSession session) =>
            _sessionKeys.GetValue(session, static sess => $"{sess.SourceAppUserModelId}#{Guid.NewGuid():N}");

        public async Task PauseAllAsync()
        {
            await PauseAndCapturePlayingSessionsAsync();
        }

        public async Task<IReadOnlyList<string>> PauseAndCapturePlayingSessionsAsync()
        {
            var pausedIds = new List<string>();
            try
            {
                if (_manager == null && !_disposed)
                {
                    await StartAsync();
                }
                if (_manager == null) return pausedIds;

                foreach (var s in _manager.GetSessions())
                {
                    try
                    {
                        if (s.GetPlaybackInfo()?.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                            continue;

                        string key = GetOrCreateSessionKey(s);
                        if (await s.TryPauseAsync())
                        {
                            pausedIds.Add(key);
                        }
                    }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                }

                if (pausedIds.Count > 0)
                {
                    DiagnosticLogger.Instance.LogInfo($"[NowPlaying] Paused & captured {pausedIds.Count} session(s): {string.Join(", ", pausedIds)}");
                }
            }
            catch (Exception ex) { DiagnosticLogger.Instance.LogError("[NowPlaying] PauseAndCapture failed", ex); }
            return pausedIds;
        }

        public async Task ResumeCapturedSessionsAsync(IReadOnlyList<string> sessionIds)
        {
            if (sessionIds == null || sessionIds.Count == 0) return;
            try
            {
                if (_manager == null) return;
                var targetSet = new HashSet<string>(sessionIds, StringComparer.Ordinal);
                int resumed = 0;

                foreach (var s in _manager.GetSessions())
                {
                    try
                    {
                        if (!_sessionKeys.TryGetValue(s, out var key) || !targetSet.Contains(key))
                            continue;

                        var status = s.GetPlaybackInfo()?.PlaybackStatus;
                        if (status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                            continue;

                        // Use TryPlayAsync (never TogglePlayPause) so we never pause an already-playing session.
                        if (await s.TryPlayAsync())
                        {
                            resumed++;
                        }
                    }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                }

                DiagnosticLogger.Instance.LogInfo($"[NowPlaying] Resumed {resumed}/{sessionIds.Count} captured session(s).");
            }
            catch (Exception ex) { DiagnosticLogger.Instance.LogError("[NowPlaying] ResumeCaptured failed", ex); }
        }

        public void Dispose()
        {
            _disposed = true;
            foreach (var sub in _subscriptions.ToList()) Unsubscribe(sub);
        }
    }
}
