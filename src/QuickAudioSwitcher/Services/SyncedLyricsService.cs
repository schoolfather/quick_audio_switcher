using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Services
{
    /// <summary>A single time-synchronized lyric line parsed from LRC format.</summary>
    public sealed record LyricLine(TimeSpan Timestamp, string Text);

    /// <summary>
    /// Privacy-aware, zero-popup synced lyrics provider backed by LRCLIB (<c>lrclib.net</c>)
    /// with in-memory + disk LRU caching (max 100 entries).
    /// Makes zero network requests when disabled or while Presentation Privacy is active.
    /// </summary>
    public sealed class SyncedLyricsService : IDisposable
    {
        private const int MaxCacheEntries = 100;
        private const int PositionPollIntervalMs = 250;
        private const string LrcLibBaseUrl = "https://lrclib.net/api/get";
        private const string UserAgentProduct = "SoundBar";
        private const string UserAgentVersion = "5.1.1";

        private static readonly Regex TimestampRegex = new(
            @"\[(\d{1,3}):(\d{2})(?:[\.:](\d{1,3}))?\]",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex OffsetTagRegex = new(
            @"^\s*\[offset:\s*([+-]?\d+)\s*\]\s*$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private sealed class CacheEntry
        {
            public required string Key { get; init; }
            public required IReadOnlyList<LyricLine> Lines { get; init; }
            public required LinkedListNode<string> LruNode { get; init; }
        }

        private readonly INowPlayingService? _nowPlayingService;
        private readonly Func<bool>? _isEnabledProvider;
        private readonly HttpClient _httpClient;
        private readonly bool _ownsHttpClient;
        private readonly string _cacheDirectory;

        private readonly object _stateLock = new();
        private readonly Dictionary<string, CacheEntry> _memoryCache = new(StringComparer.Ordinal);
        private readonly LinkedList<string> _lruOrder = new();
        private readonly System.Threading.Timer _positionTimer;

        private CancellationTokenSource? _fetchCts;
        private string _activeTrackKey = string.Empty;
        private IReadOnlyList<LyricLine> _currentLines = Array.Empty<LyricLine>();
        private string _currentLineText = string.Empty;
        private string _currentDisplayFallback = string.Empty;
        private bool _isEnabled = true;
        private bool _isPrivacyMasked;
        private bool _timerRunning;
        private bool _disposed;

        /// <summary>Raised whenever the active lyric line text changes (may fire on a background thread).</summary>
        public event EventHandler<string>? LyricsUpdated;

        /// <summary>The active synced lyric line, or empty string when disabled, privacy-masked, or unavailable.</summary>
        public string CurrentLineText
        {
            get { lock (_stateLock) return _currentLineText; }
        }

        /// <summary>Fallback display label ("Title — Artist") when synced lyrics are unavailable, or empty when masked.</summary>
        public string CurrentDisplayFallback
        {
            get { lock (_stateLock) return _currentDisplayFallback; }
        }

        /// <summary>True when the current track has parsed time-synced lyric lines and lyrics are neither disabled nor masked.</summary>
        public bool HasSyncedLyrics
        {
            get { lock (_stateLock) return _isEnabled && !_isPrivacyMasked && _currentLines.Count > 0; }
        }

        /// <summary>True while Presentation Privacy Mode is masking lyrics and suppressing network lookups.</summary>
        public bool IsPrivacyMasked
        {
            get { lock (_stateLock) return _isPrivacyMasked; }
        }

        /// <summary>True when synced lyrics fetching and display are enabled.</summary>
        public bool IsEnabled
        {
            get { lock (_stateLock) return _isEnabled; }
        }

        /// <summary>Currently loaded synced lyric lines for the active track (empty when disabled or masked).</summary>
        public IReadOnlyList<LyricLine> CurrentLines
        {
            get { lock (_stateLock) return _isEnabled && !_isPrivacyMasked ? _currentLines : Array.Empty<LyricLine>(); }
        }

        public SyncedLyricsService(
            INowPlayingService? nowPlayingService = null,
            Func<bool>? isEnabledProvider = null,
            HttpClient? httpClient = null,
            string? cacheDirectory = null)
        {
            _nowPlayingService = nowPlayingService;
            _isEnabledProvider = isEnabledProvider;

            if (isEnabledProvider != null)
            {
                try { _isEnabled = isEnabledProvider(); }
                catch { _isEnabled = true; }
            }

            if (httpClient != null)
            {
                _httpClient = httpClient;
                _ownsHttpClient = false;
            }
            else
            {
                _httpClient = new HttpClient
                {
                    Timeout = TimeSpan.FromSeconds(3)
                };
                _httpClient.DefaultRequestHeaders.UserAgent.Clear();
                _httpClient.DefaultRequestHeaders.UserAgent.Add(
                    new ProductInfoHeaderValue(UserAgentProduct, UserAgentVersion));
                _ownsHttpClient = true;
            }

            _cacheDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "QuickAudioSwitcher",
                    "lyrics-cache")
                : cacheDirectory;

            _positionTimer = new System.Threading.Timer(
                OnPositionTimerTick,
                null,
                Timeout.Infinite,
                Timeout.Infinite);

            if (_nowPlayingService != null)
            {
                _nowPlayingService.Changed += OnNowPlayingChanged;
                HandleNowPlayingSnapshot(_nowPlayingService.Current);
            }
        }

        /// <summary>
        /// Pure LRC parser supporting <c>[mm:ss.xx]</c>, <c>[mm:ss.xxx]</c>, <c>[mm:ss]</c>,
        /// multi-timestamp lines (e.g. <c>[00:12.00][01:24.50]Chorus</c>), and optional <c>[offset:ms]</c>.
        /// </summary>
        public static IReadOnlyList<LyricLine> ParseLrc(string? lrcText)
        {
            if (string.IsNullOrWhiteSpace(lrcText))
            {
                return Array.Empty<LyricLine>();
            }

            var result = new List<LyricLine>();
            int offsetMs = 0;

            using var reader = new StringReader(lrcText);
            string? rawLine;
            while ((rawLine = reader.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(rawLine)) continue;

                var offsetMatch = OffsetTagRegex.Match(rawLine);
                if (offsetMatch.Success &&
                    int.TryParse(offsetMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedOffset))
                {
                    offsetMs = parsedOffset;
                    continue;
                }

                var matches = TimestampRegex.Matches(rawLine);
                if (matches.Count == 0) continue;

                string lyricText = TimestampRegex.Replace(rawLine, string.Empty).Trim();
                if (string.IsNullOrEmpty(lyricText)) continue;

                foreach (Match m in matches)
                {
                    if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minutes) ||
                        !int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int seconds))
                    {
                        continue;
                    }

                    int milliseconds = 0;
                    string frac = m.Groups[3].Value;
                    if (frac.Length == 1)
                    {
                        milliseconds = int.Parse(frac, CultureInfo.InvariantCulture) * 100;
                    }
                    else if (frac.Length == 2)
                    {
                        milliseconds = int.Parse(frac, CultureInfo.InvariantCulture) * 10;
                    }
                    else if (frac.Length == 3)
                    {
                        milliseconds = int.Parse(frac, CultureInfo.InvariantCulture);
                    }

                    long totalMs = (minutes * 60L + seconds) * 1000L + milliseconds - offsetMs;
                    if (totalMs < 0) totalMs = 0;

                    result.Add(new LyricLine(TimeSpan.FromMilliseconds(totalMs), lyricText));
                }
            }

            if (result.Count > 1)
            {
                result.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));
            }

            return result;
        }

        /// <summary>
        /// Returns the active <see cref="LyricLine"/> whose timestamp is less than or equal to <paramref name="position"/>,
        /// or <c>null</c> if <paramref name="lines"/> is empty or playback has not reached the first timestamp.
        /// </summary>
        public static LyricLine? GetActiveLine(IReadOnlyList<LyricLine>? lines, TimeSpan position)
        {
            if (lines == null || lines.Count == 0 || position < TimeSpan.Zero)
            {
                return null;
            }

            if (position < lines[0].Timestamp)
            {
                return null;
            }

            int low = 0;
            int high = lines.Count - 1;
            int best = -1;

            while (low <= high)
            {
                int mid = low + ((high - low) / 2);
                if (lines[mid].Timestamp <= position)
                {
                    best = mid;
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }

            return best >= 0 ? lines[best] : null;
        }

        /// <summary>Enables or disables synced lyrics lookups and active line updates.</summary>
        public void SetEnabled(bool enabled)
        {
            if (_disposed) return;

            bool raiseClear = false;
            NowPlayingInfo? snapshotToRefresh = null;

            lock (_stateLock)
            {
                if (_isEnabled == enabled) return;
                _isEnabled = enabled;

                if (!_isEnabled)
                {
                    CancelPendingFetchLocked();
                    StopTimerLocked();
                    _activeTrackKey = string.Empty;
                    _currentLines = Array.Empty<LyricLine>();
                    if (_currentLineText.Length > 0)
                    {
                        _currentLineText = string.Empty;
                        raiseClear = true;
                    }
                }
                else if (!_isPrivacyMasked)
                {
                    snapshotToRefresh = _nowPlayingService?.Current;
                }
            }

            if (raiseClear)
            {
                RaiseLyricsUpdated(string.Empty);
            }
            else if (snapshotToRefresh != null)
            {
                HandleNowPlayingSnapshot(snapshotToRefresh);
            }
        }

        /// <summary>
        /// Activates or deactivates Presentation Privacy masking.
        /// When active, all in-flight lookups are cancelled, zero network calls occur, and empty text is emitted.
        /// </summary>
        public void SetPresentationPrivacyActive(bool isActive)
        {
            if (_disposed) return;

            bool raiseClear = false;
            NowPlayingInfo? snapshotToRefresh = null;

            lock (_stateLock)
            {
                if (_isPrivacyMasked == isActive) return;
                _isPrivacyMasked = isActive;

                if (_isPrivacyMasked)
                {
                    CancelPendingFetchLocked();
                    StopTimerLocked();
                    _currentDisplayFallback = string.Empty;
                    if (_currentLineText.Length > 0)
                    {
                        _currentLineText = string.Empty;
                        raiseClear = true;
                    }
                }
                else
                {
                    snapshotToRefresh = _nowPlayingService?.Current;
                }
            }

            if (raiseClear)
            {
                RaiseLyricsUpdated(string.Empty);
            }
            else if (snapshotToRefresh != null)
            {
                HandleNowPlayingSnapshot(snapshotToRefresh);
            }
        }

        /// <summary>
        /// Evaluates the active lyric line for a given playback <paramref name="position"/>
        /// and raises <see cref="LyricsUpdated"/> if the text changed.
        /// </summary>
        public void UpdatePosition(TimeSpan position)
        {
            if (_disposed) return;

            string? nextText = null;
            lock (_stateLock)
            {
                string computed = (!_isEnabled || _isPrivacyMasked)
                    ? string.Empty
                    : GetActiveLine(_currentLines, position)?.Text ?? string.Empty;

                if (!string.Equals(_currentLineText, computed, StringComparison.Ordinal))
                {
                    _currentLineText = computed;
                    nextText = computed;
                }
            }

            if (nextText != null)
            {
                RaiseLyricsUpdated(nextText);
            }
        }

        private void OnNowPlayingChanged(object? sender, EventArgs e)
        {
            if (_disposed) return;
            HandleNowPlayingSnapshot(_nowPlayingService?.Current);
        }

        private void HandleNowPlayingSnapshot(NowPlayingInfo? info)
        {
            if (_disposed) return;

            bool providerEnabled = true;
            if (_isEnabledProvider != null)
            {
                try { providerEnabled = _isEnabledProvider(); }
                catch { providerEnabled = true; }
            }

            bool needFetch = false;
            string fetchTrackKey = string.Empty;
            string fetchTitle = string.Empty;
            string fetchArtist = string.Empty;
            int fetchDurationSeconds = 0;
            CancellationToken fetchToken = default;
            string? changedTextToEmit = null;

            lock (_stateLock)
            {
                if (_isEnabledProvider != null)
                {
                    _isEnabled = providerEnabled;
                }

                if (_isPrivacyMasked)
                {
                    CancelPendingFetchLocked();
                    StopTimerLocked();
                    _currentDisplayFallback = string.Empty;
                    if (_currentLineText.Length > 0)
                    {
                        _currentLineText = string.Empty;
                        changedTextToEmit = string.Empty;
                    }
                }
                else if (info == null || string.IsNullOrWhiteSpace(info.Title))
                {
                    CancelPendingFetchLocked();
                    StopTimerLocked();
                    _activeTrackKey = string.Empty;
                    _currentLines = Array.Empty<LyricLine>();
                    _currentDisplayFallback = string.Empty;
                    if (_currentLineText.Length > 0)
                    {
                        _currentLineText = string.Empty;
                        changedTextToEmit = string.Empty;
                    }
                }
                else
                {
                    _currentDisplayFallback = FormatFallbackLabel(info.Title, info.Artist);

                    if (!_isEnabled)
                    {
                        CancelPendingFetchLocked();
                        StopTimerLocked();
                        _activeTrackKey = string.Empty;
                        _currentLines = Array.Empty<LyricLine>();
                        if (_currentLineText.Length > 0)
                        {
                            _currentLineText = string.Empty;
                            changedTextToEmit = string.Empty;
                        }
                    }
                    else
                    {
                        int durationSec = info.Duration > TimeSpan.Zero
                            ? (int)Math.Round(info.Duration.TotalSeconds)
                            : 0;
                        string key = BuildTrackKey(info.Title, info.Artist, durationSec);

                        if (!string.Equals(_activeTrackKey, key, StringComparison.Ordinal))
                        {
                            _activeTrackKey = key;
                            CancelPendingFetchLocked();

                            if (TryGetMemoryCacheLocked(key, out var cachedLines))
                            {
                                _currentLines = cachedLines;
                                string line = GetActiveLine(_currentLines, info.PositionNow(DateTime.UtcNow))?.Text ?? string.Empty;
                                if (!string.Equals(_currentLineText, line, StringComparison.Ordinal))
                                {
                                    _currentLineText = line;
                                    changedTextToEmit = line;
                                }
                                UpdateTimerStateLocked(info.IsPlaying && _currentLines.Count > 0);
                            }
                            else
                            {
                                _currentLines = Array.Empty<LyricLine>();
                                StopTimerLocked();
                                if (_currentLineText.Length > 0)
                                {
                                    _currentLineText = string.Empty;
                                    changedTextToEmit = string.Empty;
                                }

                                _fetchCts = new CancellationTokenSource();
                                fetchToken = _fetchCts.Token;
                                fetchTrackKey = key;
                                fetchTitle = info.Title.Trim();
                                fetchArtist = info.Artist?.Trim() ?? string.Empty;
                                fetchDurationSeconds = durationSec;
                                needFetch = true;
                            }
                        }
                        else
                        {
                            string line = GetActiveLine(_currentLines, info.PositionNow(DateTime.UtcNow))?.Text ?? string.Empty;
                            if (!string.Equals(_currentLineText, line, StringComparison.Ordinal))
                            {
                                _currentLineText = line;
                                changedTextToEmit = line;
                            }
                            UpdateTimerStateLocked(info.IsPlaying && _currentLines.Count > 0);
                        }
                    }
                }
            }

            if (changedTextToEmit != null)
            {
                RaiseLyricsUpdated(changedTextToEmit);
            }

            if (needFetch)
            {
                _ = FetchLyricsAsync(fetchTrackKey, fetchTitle, fetchArtist, fetchDurationSeconds, fetchToken);
            }
        }

        private async Task FetchLyricsAsync(
            string trackKey,
            string title,
            string artist,
            int durationSeconds,
            CancellationToken ct)
        {
            try
            {
                if (ct.IsCancellationRequested || _disposed) return;

                // 1. Check disk cache first (0 network calls on hit)
                string? diskLrc = TryReadDiskCache(trackKey);
                if (diskLrc != null)
                {
                    var diskLines = ParseLrc(diskLrc);
                    ApplyFetchedLines(trackKey, diskLines, ct);
                    return;
                }

                // Double-check enabled & privacy right before issuing HTTP request
                lock (_stateLock)
                {
                    if (!_isEnabled || _isPrivacyMasked || _disposed || ct.IsCancellationRequested)
                    {
                        return;
                    }
                }

                // 2. Fetch from lrclib.net (3s timeout, graceful offline fallback)
                string url = BuildLrcLibUrl(title, artist, durationSeconds);
                using var response = await _httpClient.GetAsync(url, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    // Cache empty result in memory for this session to avoid repeated 404 lookups
                    ApplyFetchedLines(trackKey, Array.Empty<LyricLine>(), ct);
                    return;
                }

                string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                string? syncedLrc = ExtractSyncedLyricsFromJson(json);

                if (!string.IsNullOrWhiteSpace(syncedLrc))
                {
                    TryWriteDiskCache(trackKey, syncedLrc);
                    var lines = ParseLrc(syncedLrc);
                    ApplyFetchedLines(trackKey, lines, ct);
                }
                else
                {
                    ApplyFetchedLines(trackKey, Array.Empty<LyricLine>(), ct);
                }
            }
            catch (OperationCanceledException)
            {
                // Expected on track switch, timeout, privacy mode, or dispose
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void ApplyFetchedLines(string trackKey, IReadOnlyList<LyricLine> lines, CancellationToken ct)
        {
            if (_disposed || ct.IsCancellationRequested) return;

            string? emitText = null;
            lock (_stateLock)
            {
                if (_disposed || ct.IsCancellationRequested || !_isEnabled || _isPrivacyMasked)
                {
                    return;
                }

                PutMemoryCacheLocked(trackKey, lines);

                if (!string.Equals(_activeTrackKey, trackKey, StringComparison.Ordinal))
                {
                    return;
                }

                _currentLines = lines;
                var info = _nowPlayingService?.Current;
                TimeSpan pos = info != null ? info.PositionNow(DateTime.UtcNow) : TimeSpan.Zero;
                string activeText = GetActiveLine(_currentLines, pos)?.Text ?? string.Empty;

                if (!string.Equals(_currentLineText, activeText, StringComparison.Ordinal))
                {
                    _currentLineText = activeText;
                    emitText = activeText;
                }

                UpdateTimerStateLocked(info != null && info.IsPlaying && _currentLines.Count > 0);
            }

            if (emitText != null)
            {
                RaiseLyricsUpdated(emitText);
            }
        }

        private void OnPositionTimerTick(object? state)
        {
            if (_disposed) return;
            var info = _nowPlayingService?.Current;
            if (info == null || !info.IsPlaying)
            {
                lock (_stateLock) StopTimerLocked();
                return;
            }

            UpdatePosition(info.PositionNow(DateTime.UtcNow));
        }

        private void UpdateTimerStateLocked(bool shouldRun)
        {
            if (shouldRun && !_timerRunning && !_disposed)
            {
                _timerRunning = true;
                try { _positionTimer.Change(PositionPollIntervalMs, PositionPollIntervalMs); }
                catch (ObjectDisposedException) { _timerRunning = false; }
            }
            else if (!shouldRun && _timerRunning)
            {
                StopTimerLocked();
            }
        }

        private void StopTimerLocked()
        {
            if (!_timerRunning) return;
            _timerRunning = false;
            try { _positionTimer.Change(Timeout.Infinite, Timeout.Infinite); }
            catch (ObjectDisposedException) { }
        }

        private void CancelPendingFetchLocked()
        {
            if (_fetchCts == null) return;
            try { _fetchCts.Cancel(); }
            catch (ObjectDisposedException) { }
            try { _fetchCts.Dispose(); }
            catch (ObjectDisposedException) { }
            _fetchCts = null;
        }

        private bool TryGetMemoryCacheLocked(string key, out IReadOnlyList<LyricLine> lines)
        {
            if (_memoryCache.TryGetValue(key, out var entry))
            {
                _lruOrder.Remove(entry.LruNode);
                _lruOrder.AddFirst(entry.LruNode);
                lines = entry.Lines;
                return true;
            }

            lines = Array.Empty<LyricLine>();
            return false;
        }

        private void PutMemoryCacheLocked(string key, IReadOnlyList<LyricLine> lines)
        {
            if (_memoryCache.TryGetValue(key, out var existing))
            {
                _lruOrder.Remove(existing.LruNode);
                _memoryCache.Remove(key);
            }

            var node = _lruOrder.AddFirst(key);
            _memoryCache[key] = new CacheEntry
            {
                Key = key,
                Lines = lines,
                LruNode = node
            };

            while (_memoryCache.Count > MaxCacheEntries && _lruOrder.Last != null)
            {
                string oldestKey = _lruOrder.Last.Value;
                _lruOrder.RemoveLast();
                _memoryCache.Remove(oldestKey);
            }
        }

        private string GetDiskCachePath(string trackKey)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(trackKey));
            string hex = Convert.ToHexString(hash).ToLowerInvariant();
            return Path.Combine(_cacheDirectory, hex + ".lrc");
        }

        private string? TryReadDiskCache(string trackKey)
        {
            try
            {
                string path = GetDiskCachePath(trackKey);
                if (!File.Exists(path)) return null;

                string content = File.ReadAllText(path, Encoding.UTF8);
                try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); }
                catch { /* Touch failure is harmless */ }
                return content;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return null;
            }
        }

        private void TryWriteDiskCache(string trackKey, string syncedLrc)
        {
            try
            {
                Directory.CreateDirectory(_cacheDirectory);
                string path = GetDiskCachePath(trackKey);
                File.WriteAllText(path, syncedLrc, Encoding.UTF8);
                PruneDiskCache();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void PruneDiskCache()
        {
            try
            {
                var dir = new DirectoryInfo(_cacheDirectory);
                if (!dir.Exists) return;

                var files = dir.GetFiles("*.lrc");
                if (files.Length <= MaxCacheEntries) return;

                foreach (var oldFile in files.OrderBy(f => f.LastWriteTimeUtc).Take(files.Length - MaxCacheEntries))
                {
                    try { oldFile.Delete(); }
                    catch { /* Best-effort prune */ }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private static string BuildTrackKey(string title, string? artist, int durationSeconds)
        {
            string normTitle = title.Trim().ToLowerInvariant();
            string normArtist = (artist ?? string.Empty).Trim().ToLowerInvariant();
            return $"{normTitle}|{normArtist}|{durationSeconds}";
        }

        private static string FormatFallbackLabel(string title, string? artist)
        {
            string t = title.Trim();
            string a = artist?.Trim() ?? string.Empty;
            return string.IsNullOrEmpty(a) ? t : $"{t} — {a}";
        }

        private static string BuildLrcLibUrl(string title, string artist, int durationSeconds)
        {
            var sb = new StringBuilder(LrcLibBaseUrl);
            sb.Append("?track_name=").Append(Uri.EscapeDataString(title));
            if (!string.IsNullOrEmpty(artist))
            {
                sb.Append("&artist_name=").Append(Uri.EscapeDataString(artist));
            }
            if (durationSeconds > 0)
            {
                sb.Append("&duration=").Append(durationSeconds.ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static string? ExtractSyncedLyricsFromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;

            if (doc.RootElement.TryGetProperty("syncedLyrics", out var syncedProp) &&
                syncedProp.ValueKind == JsonValueKind.String)
            {
                return syncedProp.GetString();
            }

            return null;
        }

        private void RaiseLyricsUpdated(string text)
        {
            try
            {
                LyricsUpdated?.Invoke(this, text);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_nowPlayingService != null)
            {
                _nowPlayingService.Changed -= OnNowPlayingChanged;
            }

            lock (_stateLock)
            {
                CancelPendingFetchLocked();
                StopTimerLocked();
            }

            try { _positionTimer.Dispose(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            if (_ownsHttpClient)
            {
                try { _httpClient.Dispose(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
        }
    }
}
