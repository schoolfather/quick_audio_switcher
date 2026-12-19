using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;

namespace QuickAudioSwitcher.Views
{
    /// <summary>
    /// Sleek macOS frosted-glass floating desktop lyrics pill with a 5-bar album-art-tinted
    /// audio visualizer (20fps <see cref="DispatcherTimer"/>, never <c>CompositionTarget.Rendering</c>).
    /// Automatically suspends its timer and hides during Fullscreen Game Mode, Presentation Privacy,
    /// pause, or when disabled — guaranteeing 0% FPS impact in games.
    /// </summary>
    public partial class FloatingLyricsPillWindow : Window, IDisposable
    {
        private const int VisualizerIntervalMs = 50; // 20fps lightweight timer
        private const double MinBarScale = 0.22; // ~4px of 18px base height
        private const double MaxBarScale = 1.0;

        private readonly AppSettings? _settings;
        private readonly DispatcherTimer _visualizerTimer;
        private readonly DispatcherTimer _backdropDebounceTimer;
        private readonly Border[] _visualizerBars;
        private readonly ScaleTransform[] _visualizerScales;
        private readonly double[] _barScales = [MinBarScale, MinBarScale, MinBarScale, MinBarScale, MinBarScale];
        private readonly System.Windows.Media.Effects.Effect? _fallbackShadow;
        private readonly System.Windows.Media.Effects.Effect? _lyricDarkShadow;

        private INowPlayingService? _nowPlayingService;
        private SyncedLyricsService? _lyricsService;
        private Func<float>? _peakValueProvider;
        private Action<double, double>? _onPositionSaved;

        private byte[]? _lastArtRef;
        private Color _currentAccentColor;
        private double _phase;
        private string _lastDisplayedText = string.Empty;
        private int _lastBackdropW;
        private int _lastBackdropH;

        private bool _isPillEnabled;
        private bool _isGameModeSuspended;
        private bool _isPrivacyActive;
        private bool _isClickThrough;
        private bool _hasSavedPosition;
        private bool _targetVisible;
        private bool _isClosed;
        private bool _disposed;

        /// <summary>True while the 20fps visualizer <see cref="DispatcherTimer"/> is actively ticking.</summary>
        public bool IsVisualizerTimerRunning => _visualizerTimer.IsEnabled;

        /// <summary>True while the pill is suspended due to Fullscreen Game Mode.</summary>
        public bool IsGameModeSuspended => _isGameModeSuspended;

        /// <summary>True while mouse clicks pass through the pill (<c>WS_EX_TRANSPARENT</c>).</summary>
        public bool IsClickThrough => _isClickThrough;

        /// <summary>True when the user has enabled the Floating Lyrics Pill.</summary>
        public bool IsPillEnabled => _isPillEnabled;

        public FloatingLyricsPillWindow(
            AppSettings? settings = null,
            INowPlayingService? nowPlayingService = null,
            SyncedLyricsService? lyricsService = null,
            Func<float>? peakValueProvider = null,
            Action<double, double>? onPositionSaved = null)
        {
            _settings = settings;
            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();
            _fallbackShadow = RootPillBorder.Effect;
            _lyricDarkShadow = LyricText.Effect;
            ApplyLyricShadowForTheme(ThemeManager.IsDarkTheme);

            _visualizerBars = [VisBar0, VisBar1, VisBar2, VisBar3, VisBar4];
            _visualizerScales = [VisBar0Scale, VisBar1Scale, VisBar2Scale, VisBar3Scale, VisBar4Scale];
            _currentAccentColor = AlbumArtColorExtractor.GetFallbackAccent(ThemeManager.IsDarkTheme);
            ApplyAccentToVisualizer(_currentAccentColor);

            _visualizerTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(VisualizerIntervalMs)
            };
            _visualizerTimer.Tick += OnVisualizerTick;

            _backdropDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(35)
            };
            _backdropDebounceTimer.Tick += OnBackdropDebounceTick;

            IsVisibleChanged += OnWindowIsVisibleChanged;
            Loaded += OnWindowLoaded;
            SizeChanged += OnWindowSizeChanged;
            Closed += OnWindowClosed;
            ThemeManager.ThemeChanged += OnThemeChanged;

            if (nowPlayingService != null || lyricsService != null || peakValueProvider != null || onPositionSaved != null)
            {
                AttachServices(nowPlayingService, lyricsService, peakValueProvider, onPositionSaved);
            }
        }

        /// <summary>
        /// Attaches or replaces the media, lyrics, peak meter, and position persistence callbacks.
        /// Safe to call after construction.
        /// </summary>
        public void AttachServices(
            INowPlayingService? nowPlayingService,
            SyncedLyricsService? lyricsService,
            Func<float>? peakValueProvider = null,
            Action<double, double>? onPositionSaved = null)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;

                if (_nowPlayingService != null)
                {
                    _nowPlayingService.Changed -= OnNowPlayingChanged;
                }
                if (_lyricsService != null)
                {
                    _lyricsService.LyricsUpdated -= OnLyricsUpdated;
                }

                _nowPlayingService = nowPlayingService;
                _lyricsService = lyricsService;
                _peakValueProvider = peakValueProvider;
                _onPositionSaved = onPositionSaved;

                if (_nowPlayingService != null)
                {
                    _nowPlayingService.Changed += OnNowPlayingChanged;
                }
                if (_lyricsService != null)
                {
                    _lyricsService.LyricsUpdated += OnLyricsUpdated;
                }

                RefreshContentAndState();
            });
        }

        /// <summary>Restores a previously persisted screen position (logical DIPs) if valid.</summary>
        public void RestoreSavedPosition(double? left, double? top)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                if (left.HasValue && top.HasValue &&
                    !double.IsNaN(left.Value) && !double.IsInfinity(left.Value) &&
                    !double.IsNaN(top.Value) && !double.IsInfinity(top.Value))
                {
                    Left = left.Value;
                    Top = top.Value;
                    _hasSavedPosition = true;
                }
            });
        }

        /// <summary>Enables or disables the floating lyrics pill. Stops the timer immediately when disabled.</summary>
        public void SetEnabled(bool enabled)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                _isPillEnabled = enabled;
                RefreshContentAndState();
            });
        }

        /// <summary>
        /// Suspends or resumes the pill for Fullscreen Game Mode.
        /// When <paramref name="inGameMode"/> is <c>true</c>, stops the visualizer timer 100% and hides the pill.
        /// </summary>
        public void SetGameModeSuspended(bool inGameMode)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                _isGameModeSuspended = inGameMode;
                UpdateVisibilityAndTimer();
            });
        }

        /// <summary>Hides the pill and stops the timer while Presentation Privacy is active.</summary>
        public void SetPresentationPrivacyActive(bool isPrivate)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                _isPrivacyActive = isPrivate;
                if (isPrivate)
                {
                    LyricText.Text = string.Empty;
                    _lastDisplayedText = string.Empty;
                }
                RefreshContentAndState();
            });
        }

        /// <summary>Toggles mouse click-through (<c>WS_EX_TRANSPARENT</c>) so clicks pass through to desktop apps.</summary>
        public void SetClickThrough(bool clickThrough)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                _isClickThrough = clickThrough;
                RootPillBorder.Cursor = clickThrough ? Cursors.Arrow : Cursors.SizeAll;
                ApplyExtendedWindowStyles();
            });
        }

        /// <summary>Updates the visualizer bar accent color (typically from <see cref="AlbumArtColorExtractor"/>).</summary>
        public void SetAlbumArtAccent(Color color)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                _currentAccentColor = color;
                ApplyAccentToVisualizer(color);
            });
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            ApplyExtendedWindowStyles();
        }

        private void ApplyExtendedWindowStyles()
        {
            try
            {
                nint hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == nint.Zero) return;

                int exStyle = Win32Native.GetWindowLong(hwnd, Win32Native.GWL_EXSTYLE);
                exStyle |= Win32Native.WS_EX_TOOLWINDOW |
                           Win32Native.WS_EX_NOACTIVATE |
                           Win32Native.WS_EX_TOPMOST;

                if (_isClickThrough)
                {
                    exStyle |= Win32Native.WS_EX_TRANSPARENT;
                }
                else
                {
                    exStyle &= ~Win32Native.WS_EX_TRANSPARENT;
                }

                Win32Native.SetWindowLong(hwnd, Win32Native.GWL_EXSTYLE, exStyle);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            if (!_hasSavedPosition)
            {
                PositionDefaultBottomCenter();
            }
            ApplyExtendedWindowStyles();
            ApplyDwmBackdrop();
        }

        private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_isClosed || _disposed || !IsVisible) return;
            int w = (int)Math.Round(ActualWidth);
            int h = (int)Math.Round(ActualHeight);
            if (w == _lastBackdropW && h == _lastBackdropH) return;
            _backdropDebounceTimer.Stop();
            _backdropDebounceTimer.Start();
        }

        private void OnBackdropDebounceTick(object? sender, EventArgs e)
        {
            _backdropDebounceTimer.Stop();
            if (_isClosed || _disposed || !IsVisible) return;
            ApplyDwmBackdrop();
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            if (_isClosed || _disposed || !IsVisible) return;
            ApplyDwmBackdrop();
        }

        private void ApplyDwmBackdrop()
        {
            if (_isClosed || _disposed || !IsLoaded) return;

            bool enableBlur = !WindowBackdropHelper.ShouldReduceTransparency(_settings?.General);
            double w = Math.Max(0, ActualWidth - 20);
            double h = Math.Max(0, ActualHeight - 20);
            _lastBackdropW = (int)Math.Round(ActualWidth);
            _lastBackdropH = (int)Math.Round(ActualHeight);
            bool applied = false;

            if (enableBlur && w > 8 && h > 8)
            {
                uint tint = WindowBackdropHelper.GetLiquidGlassAcrylicTint(
                    ThemeManager.IsDarkTheme,
                    ThemeManager.IsTintedLiquidGlass);
                applied = WindowBackdropHelper.ApplyGlassBackdropForRect(
                    this,
                    new Rect(10, 10, w, h),
                    enableBlur: true,
                    cornerRadiusDip: 21.0,
                    abgrTintColor: tint);
            }
            else
            {
                WindowBackdropHelper.ApplyGlassBackdrop(this, enableBlur: false);
            }

            if (RootPillBorder != null)
            {
                RootPillBorder.Effect = applied ? null : _fallbackShadow;
            }
        }

        private void PositionDefaultBottomCenter()
        {
            try
            {
                nint hMon = MonitorPlacementHelper.GetMonitorFromCursor();
                var mon = MonitorPlacementHelper.GetMonitorInfo(hMon);

                double wDip = ActualWidth > 0 ? ActualWidth : 280.0;
                double hDip = ActualHeight > 0 ? ActualHeight : 62.0;

                double workLeftDip = mon.WorkArea.Left / mon.ScaleX;
                double workWidthDip = mon.WorkArea.Width / mon.ScaleX;
                double workBottomDip = mon.WorkArea.Bottom / mon.ScaleY;

                Left = workLeftDip + Math.Max(0.0, (workWidthDip - wDip) * 0.5);
                Top = Math.Max(mon.WorkArea.Top / mon.ScaleY, workBottomDip - hDip - 24.0);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnPillMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_isClickThrough || _isClosed || _disposed) return;

            try
            {
                DragMove();
                _hasSavedPosition = true;
                _onPositionSaved?.Invoke(Left, Top);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnNowPlayingChanged(object? sender, EventArgs e)
        {
            RunOnUiThread(RefreshContentAndState);
        }

        private void OnLyricsUpdated(object? sender, string text)
        {
            RunOnUiThread(RefreshContentAndState);
        }

        private void OnThemeChanged(object? sender, bool isDark)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                ApplyLyricShadowForTheme(isDark);
                ApplyDwmBackdrop();
                _lastArtRef = null; // Re-extract album art color for the new theme's luminance range
                RefreshAlbumArtColor(_nowPlayingService?.Current);
            });
        }

        private void ApplyLyricShadowForTheme(bool isDark)
        {
            if (LyricText != null)
            {
                LyricText.Effect = isDark ? _lyricDarkShadow : null;
            }
        }

        private void OnWindowIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!IsVisible)
            {
                StopVisualizerTimerAndResetBars();
            }
        }

        private void RefreshContentAndState()
        {
            if (_isClosed || _disposed) return;

            var info = _nowPlayingService?.Current;
            RefreshAlbumArtColor(info);

            string display = ResolveDisplayText(info);
            UpdateLyricTextAnimated(display);
            UpdateVisibilityAndTimer();
        }

        private void RefreshAlbumArtColor(NowPlayingInfo? info)
        {
            if (_isPrivacyActive || info?.Art == null || info.Art.Length == 0)
            {
                if (_lastArtRef != null)
                {
                    _lastArtRef = null;
                    _currentAccentColor = AlbumArtColorExtractor.GetFallbackAccent(ThemeManager.IsDarkTheme);
                    ApplyAccentToVisualizer(_currentAccentColor);
                }
                return;
            }

            if (ReferenceEquals(_lastArtRef, info.Art)) return;
            _lastArtRef = info.Art;

            _currentAccentColor = AlbumArtColorExtractor.ExtractDominantColor(info.Art, ThemeManager.IsDarkTheme);
            ApplyAccentToVisualizer(_currentAccentColor);
        }

        private void ApplyAccentToVisualizer(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            for (int i = 0; i < _visualizerBars.Length; i++)
            {
                _visualizerBars[i].Background = brush;
            }
        }

        private string ResolveDisplayText(NowPlayingInfo? info)
        {
            if (_isPrivacyActive) return string.Empty;

            string lyric = _lyricsService?.CurrentLineText ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(lyric))
            {
                return lyric;
            }

            if (info != null && !string.IsNullOrWhiteSpace(info.Title))
            {
                string title = info.Title.Trim();
                string artist = info.Artist?.Trim() ?? string.Empty;
                return string.IsNullOrEmpty(artist) ? title : $"{title} — {artist}";
            }

            return _lyricsService?.CurrentDisplayFallback ?? string.Empty;
        }

        private void UpdateLyricTextAnimated(string nextText)
        {
            if (string.Equals(_lastDisplayedText, nextText, StringComparison.Ordinal))
            {
                return;
            }

            _lastDisplayedText = nextText;
            LyricText.Text = nextText;

            bool reduceMotion = WindowBackdropHelper.ShouldReduceMotion(_settings?.General);
            if (reduceMotion || !IsVisible)
            {
                LyricText.BeginAnimation(OpacityProperty, null);
                LyricText.Opacity = 1.0;
                return;
            }

            var fade = new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            LyricText.BeginAnimation(OpacityProperty, fade);
        }

        private void UpdateVisibilityAndTimer()
        {
            if (_isClosed || _disposed)
            {
                StopVisualizerTimerAndResetBars();
                return;
            }

            var info = _nowPlayingService?.Current;
            bool hasMediaOrStandalone = _nowPlayingService == null || (info != null && !string.IsNullOrWhiteSpace(info.Title));
            bool isPlayingOrStandalone = _nowPlayingService == null || (info != null && info.IsPlaying);

            bool shouldShow = _isPillEnabled &&
                              !_isGameModeSuspended &&
                              !_isPrivacyActive &&
                              hasMediaOrStandalone;

            if (!shouldShow)
            {
                StopVisualizerTimerAndResetBars();
                _targetVisible = false;
                if (Visibility == Visibility.Visible)
                {
                    bool reduceMotion = WindowBackdropHelper.ShouldReduceMotion(_settings?.General);
                    var duration = TimeSpan.FromMilliseconds(reduceMotion ? 80 : 150);
                    var fadeOut = new DoubleAnimation(RootPillBorder.Opacity, 0.0, duration)
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
                    };
                    fadeOut.Completed += (_, _) =>
                    {
                        if (_isClosed || _disposed || _targetVisible) return;
                        try
                        {
                            RootPillBorder.BeginAnimation(OpacityProperty, null);
                            RootPillBorder.Opacity = 0.0;
                            Visibility = Visibility.Hidden;
                        }
                        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    };
                    RootPillBorder.BeginAnimation(OpacityProperty, fadeOut);
                }
                return;
            }

            _targetVisible = true;
            if (Visibility != Visibility.Visible)
            {
                try
                {
                    RootPillBorder.BeginAnimation(OpacityProperty, null);
                    RootPillBorder.Opacity = 0.0;
                    Show();
                    if (!_hasSavedPosition)
                    {
                        PositionDefaultBottomCenter();
                    }
                    ApplyDwmBackdrop();
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }

            if (RootPillBorder.Opacity < 0.99)
            {
                bool reduceMotion = WindowBackdropHelper.ShouldReduceMotion(_settings?.General);
                var fadeIn = new DoubleAnimation(RootPillBorder.Opacity, 1.0, TimeSpan.FromMilliseconds(reduceMotion ? 80 : 180))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                RootPillBorder.BeginAnimation(OpacityProperty, fadeIn);
            }

            bool shouldTick = IsVisible && isPlayingOrStandalone && !_isGameModeSuspended && !_isPrivacyActive && _isPillEnabled;
            if (shouldTick)
            {
                if (!_visualizerTimer.IsEnabled)
                {
                    _visualizerTimer.Start();
                }
            }
            else
            {
                StopVisualizerTimerAndResetBars();
            }
        }

        private void OnVisualizerTick(object? sender, EventArgs e)
        {
            if (_isClosed || _disposed || !IsVisible || _isGameModeSuspended || _isPrivacyActive || !_isPillEnabled)
            {
                StopVisualizerTimerAndResetBars();
                return;
            }

            if (_nowPlayingService != null && !(_nowPlayingService.Current?.IsPlaying ?? false))
            {
                StopVisualizerTimerAndResetBars();
                return;
            }

            float rawPeak = 0f;
            if (_peakValueProvider != null)
            {
                try { rawPeak = Math.Clamp(_peakValueProvider(), 0f, 1f); }
                catch { rawPeak = 0f; }
            }

            // Provide subtle organic pulse while playing even if peak meter briefly reports 0
            double energy = rawPeak > 0.01f ? Math.Sqrt(rawPeak) : 0.14;
            _phase += 0.42;

            for (int i = 0; i < _visualizerScales.Length; i++)
            {
                double wave = 0.55 + 0.45 * Math.Sin(_phase + (i * 1.15));
                double centerWeight = i == 2 ? 1.0 : (i == 1 || i == 3 ? 0.85 : 0.68);
                double target = MinBarScale + (MaxBarScale - MinBarScale) * energy * wave * centerWeight;

                // Smooth attack / release via GPU ScaleTransform.ScaleY (zero layout pass)
                double current = _barScales[i];
                double smoothed = target > current
                    ? current + (target - current) * 0.55
                    : current + (target - current) * 0.30;

                double clamped = Math.Clamp(smoothed, MinBarScale, MaxBarScale);
                _barScales[i] = clamped;
                _visualizerScales[i].ScaleY = clamped;
            }
        }

        private void StopVisualizerTimerAndResetBars()
        {
            if (_visualizerTimer.IsEnabled)
            {
                _visualizerTimer.Stop();
            }

            for (int i = 0; i < _visualizerScales.Length; i++)
            {
                _barScales[i] = MinBarScale;
                _visualizerScales[i].ScaleY = MinBarScale;
            }
        }

        private void RunOnUiThread(Action action)
        {
            if (_disposed) return;

            if (Dispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                try { Dispatcher.BeginInvoke(action); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
        }

        private void CleanupResources()
        {
            _isClosed = true;
            _disposed = true;

            _visualizerTimer.Stop();
            _visualizerTimer.Tick -= OnVisualizerTick;
            _backdropDebounceTimer.Stop();
            _backdropDebounceTimer.Tick -= OnBackdropDebounceTick;

            if (_nowPlayingService != null)
            {
                _nowPlayingService.Changed -= OnNowPlayingChanged;
                _nowPlayingService = null;
            }

            if (_lyricsService != null)
            {
                _lyricsService.LyricsUpdated -= OnLyricsUpdated;
                _lyricsService = null;
            }

            ThemeManager.ThemeChanged -= OnThemeChanged;
            IsVisibleChanged -= OnWindowIsVisibleChanged;
            Loaded -= OnWindowLoaded;
            SizeChanged -= OnWindowSizeChanged;
            Closed -= OnWindowClosed;
            _onPositionSaved = null;
            _peakValueProvider = null;

            try { LyricText.BeginAnimation(OpacityProperty, null); }
            catch { }
            try { RootPillBorder.BeginAnimation(OpacityProperty, null); }
            catch { }
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            CleanupResources();
        }

        public void Dispose()
        {
            if (_disposed) return;

            if (Dispatcher.CheckAccess())
            {
                CleanupResources();
                try { Close(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
            else
            {
                try
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        CleanupResources();
                        try { Close(); }
                        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    });
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }
        }
    }
}
