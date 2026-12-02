using QuickAudioSwitcher.Localization;
using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;

namespace QuickAudioSwitcher.Views
{
    public partial class OsdOverlayWindow : Window
    {
        private readonly DispatcherTimer _hideTimer;
        private readonly Storyboard _fadeInStoryboard;
        private readonly Storyboard _fadeOutStoryboard;
        private readonly AppSettings? _settings;
        private Action? _undo;
        private bool _isClosed;

        public OsdOverlayWindow(AppSettings? settings = null)
        {
            _settings = settings;
            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();

            // Fade in animation
            var fadeIn = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(120));
            Storyboard.SetTarget(fadeIn, RootBorder);
            Storyboard.SetTargetProperty(fadeIn, new PropertyPath("Opacity"));
            _fadeInStoryboard = new Storyboard();
            _fadeInStoryboard.Children.Add(fadeIn);

            // Fade out animation
            var fadeOut = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(200));
            Storyboard.SetTarget(fadeOut, RootBorder);
            Storyboard.SetTargetProperty(fadeOut, new PropertyPath("Opacity"));
            fadeOut.Completed += (_, _) =>
            {
                if (_isClosed) return;
                try { Visibility = Visibility.Hidden; }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            };
            _fadeOutStoryboard = new Storyboard();
            _fadeOutStoryboard.Children.Add(fadeOut);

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
                    SetUndo(null);
                    _fadeOutStoryboard.Begin();
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            };

            Loaded += (_, _) => UpdatePosition();
            Closed += (_, _) =>
            {
                _isClosed = true;
                _undo = null;
                _hideTimer.Stop();
                try
                {
                    _fadeInStoryboard.Stop();
                    _fadeOutStoryboard.Stop();
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                nint hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == 0) return;
                int exStyle = Win32Native.GetWindowLong(hwnd, Win32Native.GWL_EXSTYLE);

                // WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT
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

        public void PositionTopCenter() => UpdatePosition();

        public void Reanchor() => UpdatePosition();

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            UpdatePosition();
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
                double hDip = ActualHeight > 0 ? ActualHeight : 88.0;
                int winW = Math.Max(1, (int)Math.Round(wDip * mon.ScaleX));
                int winH = Math.Max(1, (int)Math.Round(hDip * mon.ScaleY));
                int padX = (int)Math.Round(40.0 * mon.ScaleX);
                int padY = (int)Math.Round(60.0 * mon.ScaleY);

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
                style = undo == null ? style | Win32Native.WS_EX_TRANSPARENT : style & ~Win32Native.WS_EX_TRANSPARENT;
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
            SetUndo(null);
            _hideTimer.Stop();
            try
            {
                _fadeOutStoryboard.Begin();
                undo?.Invoke();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void BeginDisplay(Action? undo = null, TimeSpan? durationOverride = null)
        {
            if (_isClosed || (_settings != null && !_settings.Osd.Enabled && durationOverride == null))
            {
                return;
            }

            try
            {
                UpdatePosition();

                double ms = durationOverride.HasValue
                    ? Math.Clamp(durationOverride.Value.TotalMilliseconds, 1000, 15000)
                    : Math.Clamp(_settings?.Osd.DurationMs ?? 1500, undo == null ? 500 : 5000, 10000);
                _hideTimer.Interval = TimeSpan.FromMilliseconds(ms);

                Visibility = Visibility.Visible;
                SetUndo(undo);
                _fadeInStoryboard.Begin();
                _hideTimer.Start();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void SetTone(string brushKey)
        {
            // Default layout: title left, value right, progress bar below.
            ProgressTrack.Visibility = Visibility.Visible;
            System.Windows.Controls.Grid.SetRow(ValueText, 0);
            System.Windows.Controls.Grid.SetColumn(ValueText, 1);
            System.Windows.Controls.Grid.SetColumnSpan(ValueText, 1);
            ValueText.HorizontalAlignment = HorizontalAlignment.Right;
            ValueText.MaxWidth = 190;
            ValueText.TextWrapping = TextWrapping.NoWrap;
            var brush = (TryFindResource(brushKey) as System.Windows.Media.Brush)
                        ?? System.Windows.Media.Brushes.DodgerBlue;
            VolumeProgress.Foreground = brush;
            Icon.Foreground = brushKey == "AccentFillColorDefaultBrush"
                ? (TryFindResource("TextFillColorPrimaryBrush") as System.Windows.Media.Brush ?? brush)
                : brush;
        }

        private const string Accent = "AccentFillColorDefaultBrush";
        private const string Critical = "SystemFillColorCriticalBrush";
        private const string Success = "SystemFillColorSuccessBrush";

        private void RunSafeShow(Action action)
        {
            if (_isClosed) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosed || (_settings != null && !_settings.Osd.Enabled)) return;
                try
                {
                    _fadeOutStoryboard.Stop();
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
                TitleText.Text = title;
                ValueText.Text = isMuted ? Loc.Get("Common_Muted") : $"{percent}%";
                VolumeProgress.Value = isMuted ? 0 : percent;
                Icon.Symbol = isMuted || percent == 0
                    ? Wpf.Ui.Controls.SymbolRegular.SpeakerMute24
                    : percent < 34 ? Wpf.Ui.Controls.SymbolRegular.Speaker024
                    : percent < 67 ? Wpf.Ui.Controls.SymbolRegular.Speaker124
                    : Wpf.Ui.Controls.SymbolRegular.Speaker224;
                SetTone(isMuted ? Critical : Accent);

                BeginDisplay();
            });
        }

        public void ShowDeviceSwitch(string deviceName, bool isPlayback, Action? undo = null)
        {
            RunSafeShow(() =>
            {
                Icon.Symbol = isPlayback ? Wpf.Ui.Controls.SymbolRegular.Speaker224 : Wpf.Ui.Controls.SymbolRegular.Mic24;
                TitleText.Text = Loc.Get(isPlayback ? "Osd_Playback" : "Osd_Capture");
                ValueText.Text = deviceName;
                VolumeProgress.Value = 100;
                UndoButton.Content = Loc.Get("Osd_UndoDevice");
                SetTone(Accent);

                BeginDisplay(undo);
            });
        }

        /// <summary>H-10: Shows a warning OSD toast when a COM audio switch or operation fails.</summary>
        public void ShowWarning(string title, string detail)
        {
            if (_isClosed) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosed) return;
                try
                {
                    _fadeOutStoryboard.Stop();
                    _hideTimer.Stop();

                    SetTone(Critical);
                    ProgressTrack.Visibility = Visibility.Collapsed;
                    System.Windows.Controls.Grid.SetRow(ValueText, 1);
                    System.Windows.Controls.Grid.SetColumn(ValueText, 0);
                    System.Windows.Controls.Grid.SetColumnSpan(ValueText, 2);
                    ValueText.HorizontalAlignment = HorizontalAlignment.Left;
                    ValueText.MaxWidth = 260;
                    ValueText.TextWrapping = TextWrapping.Wrap;
                    Icon.Symbol = Wpf.Ui.Controls.SymbolRegular.Warning24;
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

        /// <summary>F-1: Shows an interactive toast with a clickable Undo action (e.g. Safe Volume Cap 6s Undo).</summary>
        public void ShowUndoToast(string message, string undoLabel, Action onUndo, TimeSpan duration)
        {
            if (_isClosed) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosed) return;
                try
                {
                    _fadeOutStoryboard.Stop();
                    _hideTimer.Stop();

                    SetTone(Accent);
                    ProgressTrack.Visibility = Visibility.Collapsed;
                    System.Windows.Controls.Grid.SetRow(ValueText, 1);
                    System.Windows.Controls.Grid.SetColumn(ValueText, 0);
                    System.Windows.Controls.Grid.SetColumnSpan(ValueText, 2);
                    ValueText.HorizontalAlignment = HorizontalAlignment.Left;
                    ValueText.MaxWidth = 260;
                    ValueText.TextWrapping = TextWrapping.Wrap;
                    Icon.Symbol = Wpf.Ui.Controls.SymbolRegular.ShieldCheckmark24;
                    TitleText.Text = "Quick Audio Switcher";
                    ValueText.Text = message;
                    UndoButton.Content = string.IsNullOrWhiteSpace(undoLabel) ? Loc.Get("Osd_Undo") : undoLabel;

                    BeginDisplay(undo: onUndo, durationOverride: duration > TimeSpan.Zero ? duration : TimeSpan.FromSeconds(6));
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            });
        }

        public void ShowMicMute(bool isMuted)
        {
            RunSafeShow(() =>
            {
                Icon.Symbol = isMuted ? Wpf.Ui.Controls.SymbolRegular.MicOff24 : Wpf.Ui.Controls.SymbolRegular.Mic24;
                TitleText.Text = Loc.Get("Common_Microphone");
                ValueText.Text = Loc.Get(isMuted ? "Osd_MicMuted" : "Osd_MicLive");
                VolumeProgress.Value = 100;
                SetTone(isMuted ? Critical : Success);

                BeginDisplay();
            });
        }

        public void ShowInfo(string message, Wpf.Ui.Controls.SymbolRegular icon)
        {
            RunSafeShow(() =>
            {
                SetTone(Accent);
                ProgressTrack.Visibility = Visibility.Collapsed;
                // Info layout: app name on top, the message below using the full width (wraps to 2 lines).
                System.Windows.Controls.Grid.SetRow(ValueText, 1);
                System.Windows.Controls.Grid.SetColumn(ValueText, 0);
                System.Windows.Controls.Grid.SetColumnSpan(ValueText, 2);
                ValueText.HorizontalAlignment = HorizontalAlignment.Left;
                ValueText.MaxWidth = 260;
                ValueText.TextWrapping = TextWrapping.Wrap;
                Icon.Symbol = icon;
                Icon.Foreground = (TryFindResource(Accent) as System.Windows.Media.Brush) ?? Icon.Foreground;
                TitleText.Text = "Quick Audio Switcher";
                ValueText.Text = message;

                BeginDisplay();
            });
        }

        public void ShowProfileSwitch(AudioProfile profile)
        {
            RunSafeShow(() =>
            {
                Icon.Symbol = profile.Icon switch
                {
                    "Headset" or "Headphones" => Wpf.Ui.Controls.SymbolRegular.Headphones24,
                    "Speaker" or "Speakers" => Wpf.Ui.Controls.SymbolRegular.Speaker224,
                    "Mic" or "Microphone" => Wpf.Ui.Controls.SymbolRegular.Mic24,
                    "GameController" => Wpf.Ui.Controls.SymbolRegular.Games24,
                    _ => Wpf.Ui.Controls.SymbolRegular.Options24
                };
                TitleText.Text = Loc.Get("Osd_Profile");
                ValueText.Text = profile.Name;
                VolumeProgress.Value = Math.Clamp(profile.DefaultOutputVolume, 0, 100);
                SetTone(Accent);

                BeginDisplay();
            });
        }

        public void ShowChatMix(float balance, int gamePercent, int chatPercent)
        {
            RunSafeShow(() =>
            {
                Icon.Symbol = Wpf.Ui.Controls.SymbolRegular.Games24;
                TitleText.Text = "Chat-Mix";
                ValueText.Text = $"🎮 {gamePercent}% | {chatPercent}% 🎧";
                VolumeProgress.Value = Math.Clamp((balance + 1.0f) * 50f, 0, 100);
                SetTone(Accent);

                BeginDisplay();
            });
        }
    }
}
