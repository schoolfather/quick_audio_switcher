using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Localization;
using QuickAudioSwitcher.Services;
using Wpf.Ui.Controls;

namespace QuickAudioSwitcher.Views
{
    /// <summary>
    /// Sleek macOS / iPhone-inspired Liquid Glass Bluetooth connection card that slides up
    /// above the taskbar when Bluetooth headphones connect, displaying headphone icon,
    /// battery percentage, Stereo HD / active microphone status, and a 1-click "Switch Mic" action.
    /// Non-activating, pauses auto-hide on mouse hover, and suspends immediately in Game Mode.
    /// </summary>
    public partial class BluetoothConnectPopupWindow : Window, IDisposable
    {
        private const int AutoHideMs = 4500;
        private const double AnchorMarginDip = 14.0;
        private const double CardOuterMarginDip = 10.0;
        private const double CardCornerRadiusDip = 22.0;

        private readonly AppSettings? _settings;
        private readonly DispatcherTimer _hideTimer;
        private readonly Effect? _fallbackShadow;

        private Func<BluetoothConnectionSnapshot?>? _onSwitchMic;
        private BluetoothConnectionSnapshot? _currentSnapshot;
        private bool _isMouseHovered;
        private bool _isGameModeSuspended;
        private bool _isClosed;
        private bool _disposed;

        /// <summary>True while the 4.5s auto-hide timer is actively counting down.</summary>
        public bool IsAutoHideRunning => _hideTimer.IsEnabled;

        /// <summary>True while the popup is suspended for Fullscreen Game Mode.</summary>
        public bool IsGameModeSuspended => _isGameModeSuspended;

        /// <summary>The most recently rendered connection snapshot, if any.</summary>
        public BluetoothConnectionSnapshot? CurrentSnapshot => _currentSnapshot;

        public BluetoothConnectPopupWindow(AppSettings? settings = null)
        {
            _settings = settings;
            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();
            _fallbackShadow = RootCard.Effect;

            _hideTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(AutoHideMs)
            };
            _hideTimer.Tick += OnHideTimerTick;

            Loaded += OnWindowLoaded;
            SizeChanged += OnWindowSizeChanged;
            Closed += OnWindowClosed;
            ThemeManager.ThemeChanged += OnThemeChanged;
        }

        /// <summary>
        /// Displays the Liquid Glass connection card for the given Bluetooth headphone snapshot.
        /// Ignored when Fullscreen Game Mode suspension is active.
        /// </summary>
        public void ShowConnection(
            BluetoothConnectionSnapshot snapshot,
            Func<BluetoothConnectionSnapshot?>? onSwitchMic = null)
        {
            ArgumentNullException.ThrowIfNull(snapshot);

            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed || _isGameModeSuspended) return;

                _onSwitchMic = onSwitchMic;
                ApplySnapshot(snapshot);
                PresentCard();
            });
        }

        /// <summary>
        /// Displays a realistic preview card (e.g. from Settings -> Sound &amp; Headphones)
        /// so users can test the Liquid Glass Bluetooth connection popup at any time.
        /// </summary>
        public void ShowPreview(Func<BluetoothConnectionSnapshot?>? onSwitchMic = null)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed || _isGameModeSuspended) return;

                var preview = new BluetoothConnectionSnapshot(
                    DeviceId: "preview-bt-airpods-pro",
                    DeviceName: Loc.Get("BtPopup_PreviewDeviceName"),
                    Kind: BluetoothHeadphoneKind.AirPods,
                    BatteryPercent: 86,
                    IsStereoProtected: true,
                    ActiveMicId: "preview-mic-array",
                    ActiveMicName: Loc.Get("BtPopup_PreviewMicName"));

                _onSwitchMic = onSwitchMic ?? new Func<BluetoothConnectionSnapshot?>(() =>
                {
                    bool nextStereo = !(_currentSnapshot?.IsStereoProtected ?? true);
                    return preview with
                    {
                        IsStereoProtected = nextStereo,
                        ActiveMicName = nextStereo
                            ? Loc.Get("BtPopup_PreviewMicName")
                            : Loc.Get("BtPopup_HandsFreeBadge")
                    };
                });

                ApplySnapshot(preview);
                PresentCard();
            });
        }

        /// <summary>
        /// Suspends or resumes popup display for Fullscreen Game Mode.
        /// When <paramref name="inGameMode"/> is <c>true</c>, immediately stops the timer and hides the card.
        /// </summary>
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
            });
        }

        /// <summary>Re-anchors the popup to the primary monitor's bottom-right work area.</summary>
        public void Reanchor()
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed || !IsVisible) return;
                PositionBottomRight();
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
            PositionBottomRight();
            ApplyDwmBackdrop();
        }

        private void ApplyExtendedWindowStyles()
        {
            try
            {
                nint hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == nint.Zero) return;

                int exStyle = Win32Native.GetWindowLong(hwnd, Win32Native.GWL_EXSTYLE);
                int newExStyle = exStyle |
                                 Win32Native.WS_EX_TOOLWINDOW |
                                 Win32Native.WS_EX_NOACTIVATE |
                                 Win32Native.WS_EX_TOPMOST;
                Win32Native.SetWindowLong(hwnd, Win32Native.GWL_EXSTYLE, newExStyle);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            ApplyExtendedWindowStyles();
            PositionBottomRight();
            ApplyDwmBackdrop();
        }

        private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_isClosed || _disposed || !IsVisible) return;
            PositionBottomRight();
            ApplyDwmBackdrop();
        }

        private void OnThemeChanged(object? sender, bool isDark)
        {
            if (_isClosed || _disposed) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosed || _disposed) return;
                ApplyDwmBackdrop();
                if (_currentSnapshot != null)
                {
                    ApplySnapshot(_currentSnapshot);
                }
            });
        }

        private void ApplyDwmBackdrop()
        {
            if (_isClosed || _disposed || !IsLoaded) return;

            bool enableBlur = !WindowBackdropHelper.ShouldReduceTransparency(_settings?.General);
            double w = Math.Max(0, ActualWidth - (CardOuterMarginDip * 2));
            double h = Math.Max(0, ActualHeight - (CardOuterMarginDip * 2));
            bool applied = false;

            if (enableBlur && w > 8 && h > 8)
            {
                uint tint = WindowBackdropHelper.GetLiquidGlassAcrylicTint(
                    ThemeManager.IsDarkTheme,
                    ThemeManager.IsTintedLiquidGlass);
                applied = WindowBackdropHelper.ApplyGlassBackdropForRect(
                    this,
                    new Rect(CardOuterMarginDip, CardOuterMarginDip, w, h),
                    enableBlur: true,
                    cornerRadiusDip: CardCornerRadiusDip,
                    abgrTintColor: tint);
            }
            else
            {
                WindowBackdropHelper.ApplyGlassBackdrop(this, enableBlur: false);
            }

            if (RootCard != null)
            {
                RootCard.Effect = applied ? null : _fallbackShadow;
            }
        }

        private void PositionBottomRight()
        {
            if (_isClosed || _disposed) return;
            try
            {
                nint hMon = MonitorPlacementHelper.GetPrimaryMonitor();
                var mon = MonitorPlacementHelper.GetMonitorInfo(hMon);

                double wDip = ActualWidth > 0 ? ActualWidth : (double.IsNaN(Width) || Width <= 0 ? 348.0 : Width);
                double hDip = ActualHeight > 0 ? ActualHeight : 118.0;

                nint hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != nint.Zero)
                {
                    MonitorPlacementHelper.PlaceWindowBottomRight(
                        hwnd,
                        hMon,
                        wDip,
                        hDip,
                        marginDip: AnchorMarginDip,
                        keepSize: true,
                        noActivate: true);
                }
                else
                {
                    double workRightDip = mon.ScaleX > 0 ? mon.WorkArea.Right / mon.ScaleX : SystemParameters.WorkArea.Right;
                    double workBottomDip = mon.ScaleY > 0 ? mon.WorkArea.Bottom / mon.ScaleY : SystemParameters.WorkArea.Bottom;
                    Left = Math.Max(0, workRightDip - wDip - AnchorMarginDip);
                    Top = Math.Max(0, workBottomDip - hDip - AnchorMarginDip);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void ApplySnapshot(BluetoothConnectionSnapshot snapshot)
        {
            _currentSnapshot = snapshot;

            HeadphoneIcon.Symbol = snapshot.Kind switch
            {
                BluetoothHeadphoneKind.AirPods => SymbolRegular.HeadphonesSoundWave24,
                BluetoothHeadphoneKind.Earbuds => SymbolRegular.BluetoothConnected24,
                _ => SymbolRegular.Headphones24
            };

            string deviceName = string.IsNullOrWhiteSpace(snapshot.DeviceName)
                ? Loc.Get("BtPopup_PreviewDeviceName")
                : snapshot.DeviceName.Trim();
            DeviceNameText.Text = deviceName;
            DeviceNameText.ToolTip = deviceName;

            string modeLabel = snapshot.IsStereoProtected
                ? Loc.Get("BtPopup_StereoHdBadge")
                : Loc.Get("BtPopup_HandsFreeBadge");

            string subtitle = !string.IsNullOrWhiteSpace(snapshot.ActiveMicName)
                ? $"{modeLabel} • {Loc.Format("BtPopup_MicLabelFormat", snapshot.ActiveMicName.Trim())}"
                : $"{modeLabel} • {Loc.Get("BtPopup_ConnectedSubtitle")}";
            StatusSubtitleText.Text = subtitle;
            StatusSubtitleText.ToolTip = subtitle;

            StereoStatusText.Text = modeLabel;
            var statusBrushKey = snapshot.IsStereoProtected ? "MacSuccessBrush" : "MacWarningBrush";
            if (TryFindResource(statusBrushKey) is Brush statusBrush)
            {
                StereoStatusDot.Fill = statusBrush;
            }

            if (snapshot.BatteryPercent.HasValue)
            {
                int pct = Math.Clamp(snapshot.BatteryPercent.Value, 0, 100);
                BatteryPill.Visibility = Visibility.Visible;
                BatteryText.Text = Loc.Format("BtPopup_BatteryFormat", pct);

                string batteryBrushKey = pct <= 20 ? "MacWarningBrush" : "MacSuccessBrush";
                if (TryFindResource(batteryBrushKey) is Brush batteryBrush)
                {
                    BatteryIcon.Foreground = batteryBrush;
                    BatteryText.Foreground = batteryBrush;
                }
            }
            else
            {
                BatteryPill.Visibility = Visibility.Collapsed;
            }

            BtnSwitchMic.Visibility = _onSwitchMic != null ? Visibility.Visible : Visibility.Collapsed;
        }

        private void PresentCard()
        {
            _hideTimer.Stop();
            RootCard.BeginAnimation(OpacityProperty, null);
            SlideTransform.BeginAnimation(TranslateTransform.YProperty, null);

            if (!IsLoaded)
            {
                PositionBottomRight();
                Show();
                UpdateLayout();
                PositionBottomRight();
                ApplyDwmBackdrop();
            }
            else
            {
                Visibility = Visibility.Visible;
                UpdateLayout();
                PositionBottomRight();
                ApplyDwmBackdrop();
            }

            PlayShowAnimation();

            if (!_isMouseHovered)
            {
                _hideTimer.Start();
            }
        }

        private void PlayShowAnimation()
        {
            bool reduceMotion = WindowBackdropHelper.ShouldReduceMotion(_settings?.General);
            if (reduceMotion)
            {
                SlideTransform.Y = 0;
                RootCard.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(80)));
                return;
            }

            var duration = TimeSpan.FromMilliseconds(220);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            SlideTransform.Y = 18.0;
            SlideTransform.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(18.0, 0.0, duration) { EasingFunction = ease });
            RootCard.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0.0, 1.0, duration) { EasingFunction = ease });
        }

        private void PlayHideAnimation()
        {
            if (_isClosed || _disposed) return;

            bool reduceMotion = WindowBackdropHelper.ShouldReduceMotion(_settings?.General);
            var duration = TimeSpan.FromMilliseconds(reduceMotion ? 80 : 180);
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };

            if (!reduceMotion)
            {
                var slideOut = new DoubleAnimation(SlideTransform.Y, 18.0, duration)
                {
                    EasingFunction = ease
                };
                SlideTransform.BeginAnimation(TranslateTransform.YProperty, slideOut);
            }

            var fadeOut = new DoubleAnimation(RootCard.Opacity, 0.0, duration)
            {
                EasingFunction = ease
            };
            fadeOut.Completed += (_, _) =>
            {
                if (_isClosed || _disposed) return;
                if (!_hideTimer.IsEnabled && !_isMouseHovered && RootCard.Opacity <= 0.01)
                {
                    try
                    {
                        SlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
                        SlideTransform.Y = 0.0;
                        Visibility = Visibility.Hidden;
                    }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                }
            };
            RootCard.BeginAnimation(OpacityProperty, fadeOut);
        }

        private void HideImmediately()
        {
            _hideTimer.Stop();
            _isMouseHovered = false;
            try
            {
                RootCard.BeginAnimation(OpacityProperty, null);
                SlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
                RootCard.Opacity = 0.0;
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

        private void OnHideTimerTick(object? sender, EventArgs e)
        {
            _hideTimer.Stop();
            if (_isClosed || _disposed || _isMouseHovered) return;
            PlayHideAnimation();
        }

        private void OnCardMouseEnter(object sender, MouseEventArgs e)
        {
            if (_isClosed || _disposed) return;
            _isMouseHovered = true;
            _hideTimer.Stop();

            // Smoothly recover opacity and slide offset if user moved back onto the card mid-hide
            if (Visibility == Visibility.Visible && (RootCard.Opacity < 1.0 || Math.Abs(SlideTransform.Y) > 0.1))
            {
                bool reduceMotion = WindowBackdropHelper.ShouldReduceMotion(_settings?.General);
                var duration = TimeSpan.FromMilliseconds(reduceMotion ? 80 : 120);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

                RootCard.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(RootCard.Opacity, 1.0, duration) { EasingFunction = ease });

                if (!reduceMotion && Math.Abs(SlideTransform.Y) > 0.1)
                {
                    SlideTransform.BeginAnimation(TranslateTransform.YProperty,
                        new DoubleAnimation(SlideTransform.Y, 0.0, duration) { EasingFunction = ease });
                }
                else
                {
                    SlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
                    SlideTransform.Y = 0.0;
                }
            }
        }

        private void OnCardMouseLeave(object sender, MouseEventArgs e)
        {
            if (_isClosed || _disposed) return;
            _isMouseHovered = false;
            if (!_isGameModeSuspended && Visibility == Visibility.Visible)
            {
                _hideTimer.Stop();
                _hideTimer.Start();
            }
        }

        private void OnSwitchMicClick(object sender, RoutedEventArgs e)
        {
            if (_isClosed || _disposed) return;
            try
            {
                var updated = _onSwitchMic?.Invoke();
                if (updated != null)
                {
                    ApplySnapshot(updated);
                    if (!_isMouseHovered && !_isGameModeSuspended)
                    {
                        _hideTimer.Stop();
                        _hideTimer.Start();
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnDismissClick(object sender, RoutedEventArgs e)
        {
            if (_isClosed || _disposed) return;
            _hideTimer.Stop();
            _isMouseHovered = false;
            PlayHideAnimation();
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            _isClosed = true;
            CleanupResources();
        }

        private void CleanupResources()
        {
            _hideTimer.Stop();
            _hideTimer.Tick -= OnHideTimerTick;
            Loaded -= OnWindowLoaded;
            SizeChanged -= OnWindowSizeChanged;
            Closed -= OnWindowClosed;
            ThemeManager.ThemeChanged -= OnThemeChanged;
            _onSwitchMic = null;
        }

        private void RunOnUiThread(Action action)
        {
            if (Dispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                Dispatcher.BeginInvoke(action);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CleanupResources();
            GC.SuppressFinalize(this);
        }
    }
}
