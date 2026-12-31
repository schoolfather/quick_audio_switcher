using QuickAudioSwitcher.Localization;
using System;
using System.Windows;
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
    /// Floating macOS Sequoia frosted-glass pill OSD for volume, device switches,
    /// microphone mute, plug/unplug notices, interactive Undo toasts, and Bluetooth
    /// low-battery alerts with optional 1-click fallback speaker switch.
    /// </summary>
    public partial class OsdOverlayWindow : Window
    {
        private const string Accent = "MacAccentBrush";
        private const string Critical = "MacDangerBrush";
        private const string Warning = "MacWarningBrush";
        private const string Success = "MacSuccessBrush";

        private readonly DispatcherTimer _hideTimer;
        private readonly AppSettings? _settings;
        private readonly System.Windows.Media.Effects.Effect? _fallbackShadow;
        private Action? _undo;
        private bool _isPersistent;
        private bool _isClosed;
        private bool _isFadingOut;
        private int _animGeneration;

        /// <summary>True while the OSD pill is in persistent mode (auto-hide timer disabled).</summary>
        public bool IsPersistent => _isPersistent;

        /// <summary>True while the interactive action pill button (Undo / Unmute / Switch) is visible.</summary>
        public bool IsActionButtonVisible => UndoButton.Visibility == Visibility.Visible;

        /// <summary>True while the auto-hide timer is actively counting down.</summary>
        public bool IsAutoHideTimerRunning => _hideTimer.IsEnabled;

        /// <summary>Raised when the user clicks the quick-switch fallback button on a low-battery alert.</summary>
        public event Action<AudioDeviceInfo>? LowBatteryFallbackSwitchRequested;

        public OsdOverlayWindow(AppSettings? settings = null)
        {
            _settings = settings;
            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();
            _fallbackShadow = RootBorder.Effect;

            _hideTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(1500)
            };
            _hideTimer.Tick += (_, _) =>
            {
                try
                {
                    _hideTimer.Stop();
                    if (_isClosed) return;
                    _isPersistent = false;
                    SetUndo(null);
                    BeginFadeOut();
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            };

            Loaded += (_, _) =>
            {
                UpdatePosition();
                ApplyDwmBackdrop();
            };
            SizeChanged += OnWindowSizeChanged;
            ThemeManager.ThemeChanged += OnThemeChanged;
            Closed += (_, _) =>
            {
                _isClosed = true;
                _isPersistent = false;
                _isFadingOut = false;
                _animGeneration++;
                _undo = null;
                _hideTimer.Stop();
                SizeChanged -= OnWindowSizeChanged;
                ThemeManager.ThemeChanged -= OnThemeChanged;
                try
                {
                    RootBorder.BeginAnimation(OpacityProperty, null);
                    SlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
                    VolumeProgress.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, null);
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            };
        }

        private bool IsBottomAnchored()
        {
            string pos = _settings?.Osd?.Position ?? "TopCenter";
            return pos.StartsWith("Bottom", StringComparison.OrdinalIgnoreCase);
        }

        private void BeginFadeOut()
        {
            if (_isClosed) return;
            _isFadingOut = true;
            int gen = ++_animGeneration;
            bool bottom = IsBottomAnchored();

            UiMotionHelper.AnimateFade(
                RootBorder,
                toOpacity: 0.0,
                durationMs: 180,
                easeIn: true,
                general: _settings?.General,
                completed: () =>
                {
                    if (_isClosed || gen != _animGeneration) return;
                    _isFadingOut = false;
                    try { Visibility = Visibility.Hidden; }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                });

            if (!UiMotionHelper.ShouldReduceMotion(_settings?.General))
            {
                UiMotionHelper.AnimateSlideY(
                    SlideTransform,
                    toY: bottom ? 8.0 : -8.0,
                    durationMs: 180,
                    useSpring: false,
                    general: _settings?.General);
            }
        }

        private void CancelFadeOut()
        {
            _animGeneration++;
            _isFadingOut = false;
        }

        private void SetProgressValue(double target, bool animate = true)
        {
            double clamped = Math.Clamp(target, 0, 100);
            if (!animate || Visibility != Visibility.Visible || UiMotionHelper.ShouldReduceMotion(_settings?.General))
            {
                VolumeProgress.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, null);
                VolumeProgress.Value = clamped;
                return;
            }

            var anim = new DoubleAnimation(clamped, TimeSpan.FromMilliseconds(95))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            VolumeProgress.BeginAnimation(
                System.Windows.Controls.Primitives.RangeBase.ValueProperty,
                anim,
                HandoffBehavior.SnapshotAndReplace);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                nint hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == 0) return;
                int exStyle = Win32Native.GetWindowLong(hwnd, Win32Native.GWL_EXSTYLE);

                // Click-through & non-activating by default
                int newExStyle = exStyle |
                                 Win32Native.WS_EX_TOPMOST |
                                 Win32Native.WS_EX_TOOLWINDOW |
                                 Win32Native.WS_EX_NOACTIVATE |
                                 Win32Native.WS_EX_TRANSPARENT;

                Win32Native.SetWindowLong(hwnd, Win32Native.GWL_EXSTYLE, newExStyle);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnThemeChanged(object? sender, bool isDark)
        {
            if (_isClosed) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosed) return;
                ApplyDwmBackdrop();
            });
        }

        private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_isClosed || !IsVisible) return;
            UpdatePosition();
            ApplyDwmBackdrop();
        }

        private void ApplyDwmBackdrop()
        {
            if (_isClosed || !IsLoaded) return;

            bool enableBlur = !WindowBackdropHelper.ShouldReduceTransparency(_settings?.General);
            double w = Math.Max(0, ActualWidth - 24);
            double h = Math.Max(0, ActualHeight - 24);
            bool applied = false;

            if (enableBlur && w > 8 && h > 8)
            {
                uint tint = WindowBackdropHelper.GetLiquidGlassAcrylicTint(
                    ThemeManager.IsDarkTheme,
                    ThemeManager.IsTintedLiquidGlass);
                double cornerRadius = 10.0;
                applied = WindowBackdropHelper.ApplyGlassBackdropForRect(
                    this,
                    new Rect(12, 12, w, h),
                    enableBlur: true,
                    cornerRadiusDip: cornerRadius,
                    abgrTintColor: tint);
            }
            else
            {
                WindowBackdropHelper.ApplyGlassBackdrop(this, enableBlur: false);
            }

            if (RootBorder != null)
            {
                RootBorder.Effect = applied ? null : _fallbackShadow;
            }
        }

        public void PositionTopCenter() => UpdatePosition();

        public void Reanchor() => UpdatePosition();

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            UpdatePosition();
            ApplyDwmBackdrop();
        }

        public void UpdatePosition()
        {
            if (_isClosed) return;
            try
            {
                nint hwnd = new WindowInteropHelper(this).Handle;
                nint hMon = MonitorPlacementHelper.GetMonitorFromCursor();
                var mon = MonitorPlacementHelper.GetMonitorInfo(hMon);

                double wDip = ActualWidth > 0 ? ActualWidth : Width;
                double hDip = ActualHeight > 0 ? ActualHeight : 76.0;
                int winW = Math.Max(1, (int)Math.Round(wDip * mon.ScaleX));
                int winH = Math.Max(1, (int)Math.Round(hDip * mon.ScaleY));
                int padX = (int)Math.Round(36.0 * mon.ScaleX);
                int padY = (int)Math.Round(48.0 * mon.ScaleY);

                string pos = _settings?.Osd?.Position ?? "TopCenter";
                int x, y;
                switch (pos)
                {
                    case "TopLeft":
                        x = mon.WorkArea.Left + padX;
                        y = mon.WorkArea.Top + padY;
                        break;
                    case "TopRight":
                        x = mon.WorkArea.Right - winW - padX;
                        y = mon.WorkArea.Top + padY;
                        break;
                    case "BottomCenter":
                        x = mon.WorkArea.Left + (mon.WorkArea.Width - winW) / 2;
                        y = mon.WorkArea.Bottom - winH - padY;
                        break;
                    case "BottomRight":
                        x = mon.WorkArea.Right - winW - padX;
                        y = mon.WorkArea.Bottom - winH - padY;
                        break;
                    case "TopCenter":
                    default:
                        x = mon.WorkArea.Left + (mon.WorkArea.Width - winW) / 2;
                        y = mon.WorkArea.Top + padY;
                        break;
                }

                x = Math.Clamp(x, mon.WorkArea.Left, Math.Max(mon.WorkArea.Left, mon.WorkArea.Right - winW));
                y = Math.Clamp(y, mon.WorkArea.Top, Math.Max(mon.WorkArea.Top, mon.WorkArea.Bottom - winH));

                if (hwnd != 0)
                {
                    MonitorPlacementHelper.PlaceWindowPhysical(hwnd, x, y, winW, winH, keepSize: true, noActivate: true);
                }
                else
                {
                    Left = x / mon.ScaleX;
                    Top = y / mon.ScaleY;
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void SetUndo(Action? undo)
        {
            if (_isClosed) return;
            try
            {
                _undo = undo;
                UndoButton.Visibility = undo == null ? Visibility.Collapsed : Visibility.Visible;
                nint hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == 0) return;

                int style = Win32Native.GetWindowLong(hwnd, Win32Native.GWL_EXSTYLE);
                // Always keep WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW; only toggle WS_EX_TRANSPARENT for clickable actions.
                style |= Win32Native.WS_EX_NOACTIVATE | Win32Native.WS_EX_TOOLWINDOW | Win32Native.WS_EX_TOPMOST;
                style = undo == null
                    ? style | Win32Native.WS_EX_TRANSPARENT
                    : style & ~Win32Native.WS_EX_TRANSPARENT;
                Win32Native.SetWindowLong(hwnd, Win32Native.GWL_EXSTYLE, style);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnUndoClick(object sender, RoutedEventArgs e)
        {
            var undo = _undo;
            _isPersistent = false;
            SetUndo(null);
            _hideTimer.Stop();
            try
            {
                BeginFadeOut();
                undo?.Invoke();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void BeginDisplay(Action? undo = null, TimeSpan? durationOverride = null, bool persistent = false)
        {
            if (_isClosed || (_settings != null && !_settings.Osd.Enabled && durationOverride == null && !persistent))
            {
                return;
            }

            try
            {
                _isPersistent = persistent;
                UpdatePosition();

                double ms = durationOverride.HasValue
                    ? Math.Clamp(durationOverride.Value.TotalMilliseconds, 1000, 15000)
                    : Math.Clamp(_settings?.Osd.DurationMs ?? 1500, undo == null ? 500 : 5000, 10000);
                _hideTimer.Interval = TimeSpan.FromMilliseconds(ms);

                bool alreadyShown = Visibility == Visibility.Visible && !_isFadingOut && RootBorder.Opacity >= 0.85;
                CancelFadeOut();

                Visibility = Visibility.Visible;
                ApplyDwmBackdrop();
                SetUndo(undo);

            double targetOpacity = Math.Clamp((_settings?.Osd.OpacityPercent ?? 94) / 100.0, 0.45, 1.0);
            if (alreadyShown)
                {
                    // Zero-flicker rapid volume update: keep configured opacity and extend display timer
                    RootBorder.BeginAnimation(OpacityProperty, null);
                    RootBorder.Opacity = targetOpacity;
                    SlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
                    SlideTransform.Y = 0.0;
                }
                else
                {
                    double startY = IsBottomAnchored() ? 10.0 : -10.0;
                    UiMotionHelper.AnimateFade(
                        RootBorder,
                        toOpacity: targetOpacity,
                        durationMs: 145,
                        fromOpacity: RootBorder.Opacity < 0.1 ? 0.0 : RootBorder.Opacity,
                        general: _settings?.General);
                    UiMotionHelper.AnimateSlideY(
                        SlideTransform,
                        toY: 0.0,
                        durationMs: 175,
                        fromY: startY,
                        useSpring: true,
                        general: _settings?.General);
                }

                if (persistent)
                {
                    _hideTimer.Stop();
                }
                else
                {
                    _hideTimer.Start();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private Brush ResolveBrush(string key, Brush fallback) =>
            (TryFindResource(key) as Brush) ?? fallback;

        private void SetCompactLayout(string toneKey, bool showProgress)
        {
            ProgressTrack.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;
            System.Windows.Controls.Grid.SetRow(ValueText, 0);
            System.Windows.Controls.Grid.SetColumn(ValueText, 1);
            System.Windows.Controls.Grid.SetColumnSpan(ValueText, 1);
            ValueText.HorizontalAlignment = HorizontalAlignment.Right;
            ValueText.Margin = new Thickness(0);
            ValueText.MaxWidth = 185;
            ValueText.TextWrapping = TextWrapping.NoWrap;

            ApplyTone(toneKey);
        }

        private void SetWrappedLayout(string toneKey, bool showProgress)
        {
            ProgressTrack.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;
            System.Windows.Controls.Grid.SetRow(ValueText, showProgress ? 0 : 1);
            if (showProgress)
            {
                System.Windows.Controls.Grid.SetColumn(ValueText, 1);
                System.Windows.Controls.Grid.SetColumnSpan(ValueText, 1);
                ValueText.HorizontalAlignment = HorizontalAlignment.Right;
                ValueText.Margin = new Thickness(0);
                ValueText.MaxWidth = 185;
                ValueText.TextWrapping = TextWrapping.NoWrap;
            }
            else
            {
                System.Windows.Controls.Grid.SetColumn(ValueText, 0);
                System.Windows.Controls.Grid.SetColumnSpan(ValueText, 2);
                ValueText.HorizontalAlignment = HorizontalAlignment.Left;
                ValueText.Margin = new Thickness(0, 2, 0, 0);
                ValueText.MaxWidth = 250;
                ValueText.TextWrapping = TextWrapping.Wrap;
            }

            ApplyTone(toneKey);
        }

        private void ApplyTone(string toneKey)
        {
            var accentFallback = new SolidColorBrush(Color.FromRgb(0x22, 0xD3, 0xEE));
            var toneBrush = ResolveBrush(toneKey, accentFallback);
            VolumeProgress.Foreground = toneKey == Accent
                ? ResolveBrush("MacAccentBrush", toneBrush)
                : toneBrush;
            OsdIcon.Foreground = toneKey == Accent
                ? ResolveBrush("MacTextPrimaryBrush", toneBrush)
                : toneBrush;
            IconBadge.BorderBrush = toneKey == Accent
                ? ResolveBrush("LiquidCardRimBrush", toneBrush)
                : toneBrush;
            if (IconBadgeGlow != null)
            {
                IconBadgeGlow.Color = toneKey switch
                {
                    Critical => Color.FromRgb(0xFF, 0x45, 0x3A),
                    Warning => Color.FromRgb(0xFF, 0x9F, 0x0A),
                    Success => Color.FromRgb(0x30, 0xD1, 0x58),
                    _ => Color.FromRgb(0x22, 0xD3, 0xEE)
                };
            }
        }

        private void RunSafeShow(Action action)
        {
            if (_isClosed) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosed || (_settings != null && !_settings.Osd.Enabled)) return;
                try
                {
                    CancelFadeOut();
                    _hideTimer.Stop();
                    action();
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            });
        }

        public void ShowVolume(string title, int percent, bool isMuted)
        {
            RunSafeShow(() =>
            {
                int clamped = Math.Clamp(percent, 0, 100);
                TitleText.Text = title;
                ValueText.Text = isMuted ? Loc.Get("Common_Muted") : $"{clamped}%";
                SetProgressValue(isMuted ? 0 : clamped, animate: true);
                OsdIcon.Symbol = isMuted || clamped == 0
                    ? Wpf.Ui.Controls.SymbolRegular.SpeakerMute24
                    : clamped < 34 ? Wpf.Ui.Controls.SymbolRegular.Speaker024
                    : clamped < 67 ? Wpf.Ui.Controls.SymbolRegular.Speaker124
                    : Wpf.Ui.Controls.SymbolRegular.Speaker224;
                SetCompactLayout(isMuted ? Critical : Accent, showProgress: true);

                BeginDisplay();
            });
        }

        public void ShowDeviceSwitch(string deviceName, bool isPlayback, Action? undo = null)
        {
            RunSafeShow(() =>
            {
                OsdIcon.Symbol = isPlayback
                    ? Wpf.Ui.Controls.SymbolRegular.Speaker224
                    : Wpf.Ui.Controls.SymbolRegular.Mic24;
                TitleText.Text = Loc.Get(isPlayback ? "Osd_Playback" : "Osd_Capture");
                ValueText.Text = deviceName;
                VolumeProgress.Value = 100;
                UndoButton.Content = Loc.Get("Osd_UndoDevice");
                SetCompactLayout(Accent, showProgress: false);

                BeginDisplay(undo);
            });
        }

        /// <summary>Shows a warning OSD pill when an audio switch or operation fails.</summary>
        public void ShowWarning(string title, string detail)
        {
            if (_isClosed) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosed) return;
                try
                {
                    CancelFadeOut();
                    _hideTimer.Stop();

                    SetWrappedLayout(Critical, showProgress: false);
                    OsdIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.Warning24;
                    TitleText.Text = title;
                    ValueText.Text = detail;

                    BeginDisplay(undo: null, durationOverride: TimeSpan.FromSeconds(3.5));
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            });
        }

        /// <summary>Shows an interactive pill toast with a clickable action (e.g. Safe Volume Cap 6s Undo).</summary>
        public void ShowUndoToast(string message, string undoLabel, Action onUndo, TimeSpan duration) =>
            ShowActionToast(
                "SoundBar",
                message,
                undoLabel,
                onUndo,
                duration,
                Wpf.Ui.Controls.SymbolRegular.ShieldCheckmark24);

        /// <summary>
        /// Shows an interactive pill toast with a custom title, icon, message, and 1-click action button
        /// (e.g. "Meeting Mode: Google Meet" with "Ignore this call").
        /// </summary>
        public void ShowActionToast(
            string title,
            string message,
            string actionLabel,
            Action onAction,
            TimeSpan duration,
            Wpf.Ui.Controls.SymbolRegular icon = Wpf.Ui.Controls.SymbolRegular.Call24)
        {
            if (_isClosed) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosed) return;
                try
                {
                    CancelFadeOut();
                    _hideTimer.Stop();

                    SetWrappedLayout(Accent, showProgress: false);
                    OsdIcon.Symbol = icon;
                    TitleText.Text = string.IsNullOrWhiteSpace(title) ? "SoundBar" : title;
                    ValueText.Text = message;
                    UndoButton.Content = string.IsNullOrWhiteSpace(actionLabel) ? Loc.Get("Osd_Undo") : actionLabel;

                    BeginDisplay(undo: onAction, durationOverride: duration > TimeSpan.Zero ? duration : TimeSpan.FromSeconds(6));
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            });
        }

        /// <summary>
        /// Shows a Bluetooth low-battery alert pill with an optional 1-click quick-switch button
        /// to a fallback speaker. Supports both 2-argument and 3-argument callers.
        /// </summary>
        public void ShowLowBatteryAlert(AudioDeviceInfo device, AudioDeviceInfo? fallbackSpeaker, Action? switchAction = null)
        {
            if (_isClosed || device == null) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosed) return;
                try
                {
                    CancelFadeOut();
                    _hideTimer.Stop();

                    int battery = Math.Clamp(device.BatteryLevelPercent ?? 10, 0, 100);
                    string tone = battery <= 10 ? Critical : Warning;

                    SetCompactLayout(tone, showProgress: true);
                    OsdIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.BatteryWarning24;
                    TitleText.Text = Loc.Get("Osd_LowBatteryTitle");
                    ValueText.Text = Loc.Format("Osd_LowBatteryMessageFormat", device.DisplayName, battery);
                    SetProgressValue(battery, animate: false);

                    Action? action = null;
                    if (fallbackSpeaker != null)
                    {
                        UndoButton.Content = Loc.Format("Osd_LowBatterySwitchFormat", fallbackSpeaker.DisplayName);
                        action = switchAction ?? (() => LowBatteryFallbackSwitchRequested?.Invoke(fallbackSpeaker));
                    }

                    BeginDisplay(
                        undo: action,
                        durationOverride: TimeSpan.FromSeconds(action != null ? 8 : 5));
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            });
        }

        public void ShowMicMute(bool isMuted, Action? unmuteAction = null, bool persistent = false)
        {
            if (_isClosed) return;
            void Apply()
            {
                if (_isClosed) return;
                if (_settings != null && !_settings.Osd.Enabled && !persistent)
                {
                    if (_isPersistent)
                    {
                        _isPersistent = false;
                        SetUndo(null);
                        _hideTimer.Stop();
                        Visibility = Visibility.Hidden;
                    }
                    return;
                }

                try
                {
                    CancelFadeOut();
                    _hideTimer.Stop();

                    OsdIcon.Symbol = isMuted
                        ? Wpf.Ui.Controls.SymbolRegular.MicOff24
                        : Wpf.Ui.Controls.SymbolRegular.Mic24;
                    TitleText.Text = Loc.Get("Common_Microphone");
                    ValueText.Text = Loc.Get(isMuted ? "Osd_MicMuted" : "Osd_MicLive");
                    VolumeProgress.Value = isMuted ? 0 : 100;
                    SetCompactLayout(isMuted ? Critical : Success, showProgress: false);

                    Action? action = isMuted ? unmuteAction : null;
                    if (action != null)
                    {
                        UndoButton.Content = Loc.Get("Osd_UnmuteMic");
                    }

                    bool stayVisible = isMuted && persistent;
                    BeginDisplay(undo: action, persistent: stayVisible);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }

            if (Dispatcher.CheckAccess())
            {
                Apply();
            }
            else
            {
                Dispatcher.BeginInvoke(Apply);
            }
        }

        public void ShowInfo(string message, Wpf.Ui.Controls.SymbolRegular icon)
        {
            RunSafeShow(() =>
            {
                SetWrappedLayout(Accent, showProgress: false);
                OsdIcon.Symbol = icon;
                OsdIcon.Foreground = ResolveBrush(Accent, OsdIcon.Foreground);
                TitleText.Text = "SoundBar";
                ValueText.Text = message;

                BeginDisplay();
            });
        }

        public void ShowProfileSwitch(AudioProfile profile)
        {
            RunSafeShow(() =>
            {
                OsdIcon.Symbol = profile.Icon switch
                {
                    "Headset" or "Headphones" => Wpf.Ui.Controls.SymbolRegular.Headphones24,
                    "Speaker" or "Speakers" => Wpf.Ui.Controls.SymbolRegular.Speaker224,
                    "Mic" or "Microphone" => Wpf.Ui.Controls.SymbolRegular.Mic24,
                    "GameController" => Wpf.Ui.Controls.SymbolRegular.Games24,
                    _ => Wpf.Ui.Controls.SymbolRegular.Options24
                };
                TitleText.Text = Loc.Get("Osd_Profile");
                ValueText.Text = profile.Name;
                SetProgressValue(Math.Clamp(profile.DefaultOutputVolume, 0, 100), animate: true);
                SetCompactLayout(Accent, showProgress: true);

                BeginDisplay();
            });
        }

        public void ShowChatMix(float balance, int gamePercent, int chatPercent)
        {
            RunSafeShow(() =>
            {
                OsdIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.Games24;
                TitleText.Text = "Chat-Mix";
                ValueText.Text = $"{gamePercent}% · {chatPercent}%";
                SetProgressValue(Math.Clamp((balance + 1.0f) * 50f, 0, 100), animate: true);
                SetCompactLayout(Accent, showProgress: true);

                BeginDisplay();
            });
        }

        /// <summary>Shows a Cough Mute or Push-To-Talk state OSD cue.</summary>
        public void ShowPushToTalkStatus(PushToTalkMode mode, bool isActive)
        {
            if (mode == PushToTalkMode.Off) return;
            RunSafeShow(() =>
            {
                bool isCough = mode == PushToTalkMode.CoughMute;
                string key = isCough
                    ? (isActive ? "Osd_CoughMuteOn" : "Osd_CoughMuteOff")
                    : (isActive ? "Osd_PushToTalkOn" : "Osd_PushToTalkOff");
                bool micMuted = isCough ? isActive : !isActive;

                OsdIcon.Symbol = micMuted
                    ? Wpf.Ui.Controls.SymbolRegular.MicOff24
                    : Wpf.Ui.Controls.SymbolRegular.Mic24;
                TitleText.Text = Loc.Get("Common_Microphone");
                ValueText.Text = Loc.Get(key);
                SetCompactLayout(micMuted ? Critical : Success, showProgress: false);

                BeginDisplay();
            });
        }

        /// <summary>Shows a Hearing Safety volume cap clamp notification.</summary>
        public void ShowHearingCapClamped(int capPercent)
        {
            int clamped = Math.Clamp(capPercent, 50, 95);
            RunSafeShow(() =>
            {
                OsdIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.ShieldCheckmark24;
                TitleText.Text = "SoundBar";
                ValueText.Text = Loc.Format("Osd_HearingCapClamped", clamped);
                SetProgressValue(clamped, animate: true);
                SetCompactLayout(Warning, showProgress: true);

                BeginDisplay();
            });
        }
    }
}
