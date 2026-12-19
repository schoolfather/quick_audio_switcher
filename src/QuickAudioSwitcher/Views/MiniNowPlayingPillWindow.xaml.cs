using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;
using Wpf.Ui.Controls;

namespace QuickAudioSwitcher.Views
{
    /// <summary>
    /// Draggable macOS 26 Tahoe Liquid Glass floating mini media player pill.
    /// Displays album art thumbnail with dominant-color glow wash, track title/artist,
    /// and Prev / Play-Pause / Next transport buttons.
    /// Persists position clamped to the active monitor work area and auto-suspends
    /// in Fullscreen Game Mode and Presentation Privacy.
    /// </summary>
    public partial class MiniNowPlayingPillWindow : Window, IDisposable
    {
        private const double PillCornerRadiusDip = 26.0;
        private const double OuterMarginDip = 10.0;
        private const double DefaultWidthDip = 280.0;
        private const double DefaultHeightDip = 72.0;
        private const double BottomMarginDip = 24.0;
        private const double SlideOffsetDip = 12.0;

        private readonly AppSettings? _settings;
        private readonly Effect? _fallbackShadow;
        private readonly DispatcherTimer _backdropDebounceTimer;

        private INowPlayingService? _nowPlayingService;
        private Action<double, double>? _onPositionSaved;
        private byte[]? _lastArtRef;
        private Color _currentAccentColor;

        private bool _isEnabled;
        private bool _isGameModeSuspended;
        private bool _isPrivacyActive;
        private bool _hasSavedPosition;
        private bool _targetVisible;
        private bool _isClosed;
        private bool _disposed;

        /// <summary>True when the user has enabled the Mini Now Playing Pill.</summary>
        public bool IsPillEnabled => _isEnabled;

        /// <summary>True while suspended due to Fullscreen Game Mode.</summary>
        public bool IsGameModeSuspended => _isGameModeSuspended;

        /// <summary>True while suspended due to Presentation Privacy.</summary>
        public bool IsPresentationPrivacyActive => _isPrivacyActive;

        /// <summary>Current dominant accent color extracted from album art.</summary>
        public Color CurrentAccentColor => _currentAccentColor;

        public MiniNowPlayingPillWindow(
            AppSettings? settings = null,
            INowPlayingService? nowPlayingService = null,
            Action<double, double>? onPositionSaved = null)
        {
            _settings = settings;
            _onPositionSaved = onPositionSaved;
            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();
            _fallbackShadow = RootPillBorder.Effect;

            _currentAccentColor = AlbumArtColorExtractor.GetFallbackAccent(ThemeManager.IsDarkTheme);
            ApplyAccentGlow(_currentAccentColor);

            _backdropDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(35)
            };
            _backdropDebounceTimer.Tick += OnBackdropDebounceTick;

            Loaded += OnWindowLoaded;
            SizeChanged += OnWindowSizeChanged;
            Closed += OnWindowClosed;
            ThemeManager.ThemeChanged += OnThemeChanged;

            if (_settings?.DeskVisuals != null)
            {
                RestoreSavedPosition(_settings.DeskVisuals.MiniPillLeft, _settings.DeskVisuals.MiniPillTop);
            }

            if (nowPlayingService != null)
            {
                AttachNowPlaying(nowPlayingService);
            }
        }

        /// <summary>Attaches or replaces the <see cref="INowPlayingService"/> instance.</summary>
        public void AttachNowPlaying(INowPlayingService? nowPlayingService)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;

                if (_nowPlayingService != null)
                {
                    _nowPlayingService.Changed -= OnNowPlayingChanged;
                }

                _nowPlayingService = nowPlayingService;

                if (_nowPlayingService != null)
                {
                    _nowPlayingService.Changed += OnNowPlayingChanged;
                }

                RefreshContentAndState();
            });
        }

        /// <summary>Sets or replaces the position persistence callback (optional override over direct settings write).</summary>
        public void SetPositionSavedCallback(Action<double, double>? onPositionSaved)
        {
            _onPositionSaved = onPositionSaved;
        }

        /// <summary>Enables or disables the Mini Now Playing Pill.</summary>
        public void SetEnabled(bool enabled)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                _isEnabled = enabled;
                RefreshContentAndState();
            });
        }

        /// <summary>Suspends or resumes the pill for Fullscreen Game Mode.</summary>
        public void SetGameModeSuspended(bool inGameMode)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                _isGameModeSuspended = inGameMode;
                if (inGameMode)
                {
                    HideImmediately();
                }
                else
                {
                    UpdateVisibility();
                }
            });
        }

        /// <summary>Hides and clears sensitive track metadata while Presentation Privacy is active.</summary>
        public void SetPresentationPrivacyActive(bool isPrivate)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                _isPrivacyActive = isPrivate;
                if (isPrivate)
                {
                    ClearSensitiveMetadata();
                    HideImmediately();
                }
                else
                {
                    RefreshContentAndState();
                }
            });
        }

        /// <summary>Restores a previously saved position clamped to the nearest monitor work area.</summary>
        public void RestoreSavedPosition(double? left, double? top)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                if (!IsFinite(left) || !IsFinite(top))
                {
                    _hasSavedPosition = false;
                    return;
                }

                var (clampedLeft, clampedTop) = ClampToActiveMonitorWorkArea(left!.Value, top!.Value);
                Left = clampedLeft;
                Top = clampedTop;
                _hasSavedPosition = true;
            });
        }

        /// <summary>Clears any persisted coordinates and returns the pill to its default position.</summary>
        public void ResetPosition()
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                _hasSavedPosition = false;
                if (_settings?.DeskVisuals != null)
                {
                    _settings.DeskVisuals.MiniPillLeft = null;
                    _settings.DeskVisuals.MiniPillTop = null;
                }
                PositionDefault();
                ApplyDwmBackdrop();
            });
        }

        /// <summary>Re-clamps the pill inside the active monitor work area after display/DPI changes.</summary>
        public void Reanchor()
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed || !IsVisible) return;
                if (_hasSavedPosition)
                {
                    var (clampedLeft, clampedTop) = ClampToActiveMonitorWorkArea(Left, Top);
                    Left = clampedLeft;
                    Top = clampedTop;
                }
                else
                {
                    PositionDefault();
                }
                ApplyDwmBackdrop();
            });
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            ApplyExtendedWindowStyles();
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            if (_isClosed || _disposed || !IsVisible) return;
            Reanchor();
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
                PositionDefault();
            }
            else
            {
                var (clampedLeft, clampedTop) = ClampToActiveMonitorWorkArea(Left, Top);
                Left = clampedLeft;
                Top = clampedTop;
            }
            ApplyExtendedWindowStyles();
            ApplyDwmBackdrop();
        }

        private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_isClosed || _disposed || !IsVisible) return;
            _backdropDebounceTimer.Stop();
            _backdropDebounceTimer.Start();
        }

        private void OnBackdropDebounceTick(object? sender, EventArgs e)
        {
            _backdropDebounceTimer.Stop();
            if (_isClosed || _disposed || !IsVisible) return;
            if (_hasSavedPosition)
            {
                var (clampedLeft, clampedTop) = ClampToActiveMonitorWorkArea(Left, Top);
                Left = clampedLeft;
                Top = clampedTop;
            }
            ApplyDwmBackdrop();
        }

        private void ApplyDwmBackdrop()
        {
            if (_isClosed || _disposed || !IsLoaded) return;

            bool enableBlur = !WindowBackdropHelper.ShouldReduceTransparency(_settings?.General);
            double w = Math.Max(0, ActualWidth - (OuterMarginDip * 2.0));
            double h = Math.Max(0, ActualHeight - (OuterMarginDip * 2.0));
            bool applied = false;

            if (enableBlur && w > 8 && h > 8)
            {
                uint tint = WindowBackdropHelper.GetLiquidGlassAcrylicTint(
                    ThemeManager.IsDarkTheme,
                    ThemeManager.IsTintedLiquidGlass);
                applied = WindowBackdropHelper.ApplyGlassBackdropForRect(
                    this,
                    new Rect(OuterMarginDip, OuterMarginDip, w, h),
                    enableBlur: true,
                    cornerRadiusDip: PillCornerRadiusDip,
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

        private void PositionDefault()
        {
            try
            {
                nint hMon = MonitorPlacementHelper.GetPrimaryMonitor();
                var mon = MonitorPlacementHelper.GetMonitorInfo(hMon);

                double wDip = ActualWidth > 0 ? ActualWidth : DefaultWidthDip;
                double hDip = ActualHeight > 0 ? ActualHeight : DefaultHeightDip;
                double workLeftDip = mon.WorkArea.Left / mon.ScaleX;
                double workTopDip = mon.WorkArea.Top / mon.ScaleY;
                double workWidthDip = mon.WorkArea.Width / mon.ScaleX;
                double workBottomDip = mon.WorkArea.Bottom / mon.ScaleY;

                Left = workLeftDip + Math.Max(0.0, (workWidthDip - wDip) * 0.5);
                Top = Math.Max(workTopDip, workBottomDip - hDip - BottomMarginDip);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private (double Left, double Top) ClampToActiveMonitorWorkArea(double desiredLeft, double desiredTop)
        {
            try
            {
                nint hwnd = IsLoaded ? new WindowInteropHelper(this).Handle : nint.Zero;
                nint hMon = hwnd != nint.Zero
                    ? MonitorPlacementHelper.GetMonitorFromWindow(hwnd)
                    : MonitorPlacementHelper.GetPrimaryMonitor();
                var mon = MonitorPlacementHelper.GetMonitorInfo(hMon);

                double wDip = ActualWidth > 0 ? ActualWidth : DefaultWidthDip;
                double hDip = ActualHeight > 0 ? ActualHeight : DefaultHeightDip;

                double minLeft = mon.WorkArea.Left / mon.ScaleX;
                double minTop = mon.WorkArea.Top / mon.ScaleY;
                double maxLeft = Math.Max(minLeft, (mon.WorkArea.Right / mon.ScaleX) - wDip);
                double maxTop = Math.Max(minTop, (mon.WorkArea.Bottom / mon.ScaleY) - hDip);

                return (Math.Clamp(desiredLeft, minLeft, maxLeft), Math.Clamp(desiredTop, minTop, maxTop));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return (desiredLeft, desiredTop);
            }
        }

        private void OnPillMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_isClosed || _disposed) return;

            try
            {
                DragMove();
                var (clampedLeft, clampedTop) = ClampToActiveMonitorWorkArea(Left, Top);
                Left = clampedLeft;
                Top = clampedTop;
                _hasSavedPosition = true;

                if (_settings?.DeskVisuals != null)
                {
                    _settings.DeskVisuals.MiniPillLeft = clampedLeft;
                    _settings.DeskVisuals.MiniPillTop = clampedTop;
                }
                _onPositionSaved?.Invoke(clampedLeft, clampedTop);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private async void OnPrevClick(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_nowPlayingService == null || _isClosed || _disposed) return;
            try { await _nowPlayingService.PreviousAsync(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private async void OnPlayPauseClick(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_nowPlayingService == null || _isClosed || _disposed) return;
            try { await _nowPlayingService.TogglePlayPauseAsync(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private async void OnNextClick(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_nowPlayingService == null || _isClosed || _disposed) return;
            try { await _nowPlayingService.NextAsync(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private void OnNowPlayingChanged(object? sender, EventArgs e)
        {
            RunOnUiThread(RefreshContentAndState);
        }

        private void OnThemeChanged(object? sender, bool isDark)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                ApplyDwmBackdrop();
                _lastArtRef = null;
                UpdateArtworkAndGlow(_nowPlayingService?.Current);
            });
        }

        private void RefreshContentAndState()
        {
            if (_isClosed || _disposed) return;

            var info = _nowPlayingService?.Current;
            if (_isPrivacyActive)
            {
                ClearSensitiveMetadata();
            }
            else if (info != null)
            {
                TitleText.Text = string.IsNullOrWhiteSpace(info.Title) ? "SoundBar" : info.Title.Trim();
                ArtistText.Text = info.Artist?.Trim() ?? string.Empty;
                ArtistText.Visibility = string.IsNullOrWhiteSpace(ArtistText.Text) ? Visibility.Collapsed : Visibility.Visible;

                PlayPauseIcon.Symbol = info.IsPlaying ? SymbolRegular.Pause24 : SymbolRegular.Play24;
                BtnPrev.IsEnabled = info.CanPrevious;
                BtnPlayPause.IsEnabled = info.CanPlayPause;
                BtnNext.IsEnabled = info.CanNext;

                UpdateArtworkAndGlow(info);
            }
            else
            {
                TitleText.Text = "SoundBar";
                ArtistText.Text = string.Empty;
                ArtistText.Visibility = Visibility.Collapsed;
                PlayPauseIcon.Symbol = SymbolRegular.Play24;
                BtnPrev.IsEnabled = false;
                BtnPlayPause.IsEnabled = false;
                BtnNext.IsEnabled = false;
                UpdateArtworkAndGlow(null);
            }

            UpdateVisibility();
        }

        private void ClearSensitiveMetadata()
        {
            TitleText.Text = string.Empty;
            ArtistText.Text = string.Empty;
            ArtistText.Visibility = Visibility.Collapsed;
            ArtImage.Source = null;
            ArtFallbackIcon.Visibility = Visibility.Visible;
            _lastArtRef = null;
            _currentAccentColor = AlbumArtColorExtractor.GetFallbackAccent(ThemeManager.IsDarkTheme);
            ApplyAccentGlow(_currentAccentColor);
        }

        private void UpdateArtworkAndGlow(NowPlayingInfo? info)
        {
            if (info?.Art == null || info.Art.Length == 0)
            {
                if (_lastArtRef != null || ArtImage.Source != null)
                {
                    _lastArtRef = null;
                    ArtImage.Source = null;
                    ArtFallbackIcon.Visibility = Visibility.Visible;
                    _currentAccentColor = AlbumArtColorExtractor.GetFallbackAccent(ThemeManager.IsDarkTheme);
                    ApplyAccentGlow(_currentAccentColor);
                }
                return;
            }

            if (ReferenceEquals(_lastArtRef, info.Art)) return;
            _lastArtRef = info.Art;

            try
            {
                using var ms = new MemoryStream(info.Art, writable: false);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bmp.DecodePixelWidth = 96;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();

                ArtImage.Source = bmp;
                ArtFallbackIcon.Visibility = Visibility.Collapsed;
                _currentAccentColor = AlbumArtColorExtractor.ExtractDominantColor(bmp, ThemeManager.IsDarkTheme);
                ApplyAccentGlow(_currentAccentColor);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                ArtImage.Source = null;
                ArtFallbackIcon.Visibility = Visibility.Visible;
                _currentAccentColor = AlbumArtColorExtractor.GetFallbackAccent(ThemeManager.IsDarkTheme);
                ApplyAccentGlow(_currentAccentColor);
            }
        }

        private void ApplyAccentGlow(Color color)
        {
            GlowInnerStop.Color = Color.FromArgb(0xD0, color.R, color.G, color.B);
            var rimBrush = new SolidColorBrush(Color.FromArgb(0x68, color.R, color.G, color.B));
            rimBrush.Freeze();
            ArtFrame.BorderBrush = rimBrush;
        }

        private void UpdateVisibility()
        {
            if (_isClosed || _disposed) return;

            var info = _nowPlayingService?.Current;
            bool hasMediaOrStandalone = _nowPlayingService == null || (info != null && !string.IsNullOrWhiteSpace(info.Title));
            bool shouldShow = _isEnabled &&
                              !_isGameModeSuspended &&
                              !_isPrivacyActive &&
                              hasMediaOrStandalone;

            if (shouldShow)
            {
                AnimateShow();
            }
            else
            {
                AnimateHide();
            }
        }

        private void AnimateShow()
        {
            _targetVisible = true;
            RootPillBorder.BeginAnimation(OpacityProperty, null);
            SlideTransform.BeginAnimation(TranslateTransform.YProperty, null);

            if (!IsLoaded)
            {
                if (!_hasSavedPosition)
                {
                    PositionDefault();
                }
                Show();
                UpdateLayout();
                if (_hasSavedPosition)
                {
                    var (clampedLeft, clampedTop) = ClampToActiveMonitorWorkArea(Left, Top);
                    Left = clampedLeft;
                    Top = clampedTop;
                }
                ApplyDwmBackdrop();
            }
            else if (Visibility != Visibility.Visible)
            {
                Visibility = Visibility.Visible;
                ApplyDwmBackdrop();
            }

            bool reduceMotion = WindowBackdropHelper.ShouldReduceMotion(_settings?.General);
            if (reduceMotion)
            {
                SlideTransform.Y = 0.0;
                RootPillBorder.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(RootPillBorder.Opacity, 1.0, TimeSpan.FromMilliseconds(80)));
                return;
            }

            var duration = TimeSpan.FromMilliseconds(200);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            if (RootPillBorder.Opacity < 0.05)
            {
                SlideTransform.Y = SlideOffsetDip;
            }
            SlideTransform.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(SlideTransform.Y, 0.0, duration) { EasingFunction = ease });
            RootPillBorder.BeginAnimation(OpacityProperty,
                new DoubleAnimation(RootPillBorder.Opacity, 1.0, duration) { EasingFunction = ease });
        }

        private void AnimateHide()
        {
            _targetVisible = false;
            if (!IsLoaded || Visibility != Visibility.Visible)
            {
                RootPillBorder.Opacity = 0.0;
                SlideTransform.Y = 0.0;
                return;
            }

            bool reduceMotion = WindowBackdropHelper.ShouldReduceMotion(_settings?.General);
            var duration = TimeSpan.FromMilliseconds(reduceMotion ? 80 : 150);
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };

            if (!reduceMotion)
            {
                SlideTransform.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(SlideTransform.Y, SlideOffsetDip * 0.85, duration) { EasingFunction = ease });
            }

            var fadeOut = new DoubleAnimation(RootPillBorder.Opacity, 0.0, duration) { EasingFunction = ease };
            fadeOut.Completed += (_, _) =>
            {
                if (_isClosed || _disposed || _targetVisible) return;
                try
                {
                    RootPillBorder.BeginAnimation(OpacityProperty, null);
                    SlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
                    RootPillBorder.Opacity = 0.0;
                    SlideTransform.Y = 0.0;
                    Visibility = Visibility.Hidden;
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            };
            RootPillBorder.BeginAnimation(OpacityProperty, fadeOut);
        }

        private void HideImmediately()
        {
            _targetVisible = false;
            try
            {
                RootPillBorder.BeginAnimation(OpacityProperty, null);
                SlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
                RootPillBorder.Opacity = 0.0;
                SlideTransform.Y = 0.0;
                if (IsLoaded && Visibility == Visibility.Visible)
                {
                    Visibility = Visibility.Hidden;
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private static bool IsFinite(double? value) =>
            value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value);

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
            _backdropDebounceTimer.Stop();
            _backdropDebounceTimer.Tick -= OnBackdropDebounceTick;

            if (_nowPlayingService != null)
            {
                _nowPlayingService.Changed -= OnNowPlayingChanged;
                _nowPlayingService = null;
            }

            ThemeManager.ThemeChanged -= OnThemeChanged;
            Loaded -= OnWindowLoaded;
            SizeChanged -= OnWindowSizeChanged;
            Closed -= OnWindowClosed;
            _onPositionSaved = null;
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
