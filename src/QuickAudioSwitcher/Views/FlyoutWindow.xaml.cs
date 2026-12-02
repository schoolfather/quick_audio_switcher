using QuickAudioSwitcher.Localization;
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.ViewModels;

namespace QuickAudioSwitcher.Views
{
    // Backward-compatibility alias/subclass for SessionViewModel
    public class SessionViewModel : FlyoutSessionViewModel
    {
        public SessionViewModel(IAudioRoutingService? routingService = null) : base(routingService) { }
    }

    public partial class FlyoutWindow : Window, IDisposable
    {
        private readonly IAudioDeviceService? _deviceService;
        private readonly IAudioSessionService? _sessionService;
        private readonly IAudioRoutingService? _routingService;
        private readonly ILicenseService? _licenseService;
        private readonly AppSettings? _settings;
        private readonly DispatcherTimer _peakTimer;
        private long _deactivatedOnTrayTimestamp;
        private bool _disposed;

        /// <summary>Optional hit-test supplied by TrayManager (Shell_NotifyIconGetRect) to suppress immediate reopen on tray click.</summary>
        public Func<bool>? IsCursorOverTrayIcon { get; set; }

        public FlyoutViewModel ViewModel { get; }

        public ObservableCollection<DeviceViewModel> OutputDevices => ViewModel.OutputDevices;
        public ObservableCollection<DeviceViewModel> InputDevices => ViewModel.InputDevices;
        public ObservableCollection<FlyoutSessionViewModel> Sessions => ViewModel.Sessions;

        public FlyoutWindow(FlyoutViewModel viewModel, ILicenseService? licenseService = null, AppSettings? settings = null)
        {
            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();
            ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _licenseService = licenseService;
            _settings = settings;
            DataContext = ViewModel;

            ViewModel.RequestPaywall += OnViewModelRequestPaywall;

            _peakTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(33) // ~30-60 FPS
            };
            _peakTimer.Tick += OnPeakTimerTick;

            Loaded += (s, e) =>
            {
                ApplyDwmBackdrop();
                PositionBottomRight();
            };

            // Note: Deactivated="OnWindowDeactivated" is already wired in FlyoutWindow.xaml; do not double-subscribe.

            // The flyout sizes to its content and the app list fills in after it opens, so the first placement can
            // be too high/low. Re-anchor to the taskbar whenever the size changes so it never spills off screen.
            SizeChanged += (_, _) =>
            {
                if (IsVisible) PositionNextToTaskbar(updateLayout: false);
            };

            // While a volume slider is being dragged, device-list refreshes wait (the row must not be rebuilt
            // under the user's mouse) and stale values never overwrite what the user is setting.
            AddHandler(System.Windows.Controls.Primitives.Thumb.DragStartedEvent,
                new System.Windows.Controls.Primitives.DragStartedEventHandler((_, _) => ViewModel.IsUserAdjustingVolume = true));
            AddHandler(System.Windows.Controls.Primitives.Thumb.DragCompletedEvent,
                new System.Windows.Controls.Primitives.DragCompletedEventHandler((_, _) => ViewModel.IsUserAdjustingVolume = false));
        }

        public FlyoutWindow(
            IAudioDeviceService deviceService,
            IAudioSessionService sessionService,
            IAudioRoutingService? routingService = null,
            ILicenseService? licenseService = null,
            AppSettings? settings = null,
            ISpatialAudioService? spatialAudioService = null,
            IChatMixEngine? chatMixEngine = null)
            : this(new FlyoutViewModel(
                deviceService,
                sessionService,
                routingService ?? new AudioRoutingService(sessionService: sessionService, deviceService: deviceService),
                licenseService,
                spatialAudioService,
                settings,
                chatMixEngine: chatMixEngine),
                licenseService,
                settings)
        {
            _deviceService = deviceService;
            _sessionService = sessionService;
            _routingService = routingService;
        }

        public void ShowPaywall()
        {
            var paywall = new PaywallWindow(_licenseService);
            paywall.Owner = this;
            // The paywall buys and restores by itself (and shows the result); nothing more to do here.
            paywall.ShowDialog();
        }

        private void ApplyDwmBackdrop()
        {
            // FlyoutWindow uses AllowsTransparency="True" with a 12px shadow margin and Smoked Liquid Glass
            // WPF visuals. Applying DWMSBT_TRANSIENTWINDOW (Windows 11 Acrylic) on a layered transparent
            // window causes Windows to draw an unwanted light-gray 12px frame behind the shadow margin.
            // Keep pure WPF layered transparency so the rounded glass shell and soft shadow render cleanly.
        }

        /// <summary>Re-anchors the flyout to the active monitor's taskbar work area (H-8 DisplaySettingsChanged / DPI).</summary>
        public void Reanchor()
        {
            if (!_disposed && IsVisible)
            {
                PositionNextToTaskbar(updateLayout: false);
            }
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            if (!_disposed && IsVisible)
            {
                PositionNextToTaskbar(updateLayout: false);
            }
        }

        /// <summary>
        /// Places the flyout next to the taskbar on the active cursor monitor using physical-pixel-accurate
        /// <see cref="MonitorPlacementHelper"/> and clamps MaxHeight to the monitor work area.
        /// </summary>
        public void PositionBottomRight() => PositionNextToTaskbar(updateLayout: true);

        private void PositionNextToTaskbar(bool updateLayout)
        {
            try
            {
                if (updateLayout) UpdateLayout();

                nint hMonitor = MonitorPlacementHelper.GetMonitorFromCursor();
                var mon = MonitorPlacementHelper.GetMonitorInfo(hMonitor);
                double workDipHeight = mon.ScaleY > 0 ? mon.WorkArea.Height / mon.ScaleY : SystemParameters.WorkArea.Height;
                MaxHeight = Math.Max(260, Math.Min(680, workDipHeight - 24));

                double h = ActualHeight > 0 ? ActualHeight : (double.IsNaN(Height) || Height <= 0 ? 380 : Height);
                h = Math.Min(h, MaxHeight);
                double w = ActualWidth > 0 ? ActualWidth : (double.IsNaN(Width) || Width <= 0 ? 404 : Width);

                var taskbar = MonitorPlacementHelper.GetTaskbarEdge(hMonitor);
                _opensDownward = taskbar.Edge == TaskbarEdge.Top;

                double marginDip = 4;
                if (taskbar.Edge == TaskbarEdge.Bottom && _settings?.DynamicIsland.TaskbarSpectrumDockEnabled == true)
                {
                    marginDip = 36;
                }

                nint hwnd = new WindowInteropHelper(this).EnsureHandle();
                if (hwnd != nint.Zero)
                {
                    MonitorPlacementHelper.PlaceWindowBottomRight(
                        hwnd,
                        hMonitor,
                        w,
                        h,
                        marginDip: marginDip,
                        keepSize: true,
                        noActivate: true);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private bool _opensDownward;

        /// <summary>Short fade + slide from the taskbar edge (Windows 11 flyout feel).</summary>
        private void PlayOpenAnimation()
        {
            if (!SystemParameters.ClientAreaAnimation) return; // respect "Animation effects" off
            var transform = new System.Windows.Media.TranslateTransform(0, _opensDownward ? -12 : 12);
            Surface.RenderTransform = transform;
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            var duration = TimeSpan.FromMilliseconds(160);
            transform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
                new System.Windows.Media.Animation.DoubleAnimation(0, duration) { EasingFunction = ease });
            Surface.BeginAnimation(OpacityProperty,
                new System.Windows.Media.Animation.DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        }

        public void ToggleVisibility()
        {
            if (Visibility == Visibility.Visible)
            {
                HideFlyout();
            }
            else
            {
                // M-5: Suppress immediate reopen only when deactivation occurred from clicking the tray icon itself.
                if (_deactivatedOnTrayTimestamp > 0 &&
                    Stopwatch.GetElapsedTime(_deactivatedOnTrayTimestamp).TotalMilliseconds < 400)
                {
                    _deactivatedOnTrayTimestamp = 0;
                    return;
                }
                ShowFlyout();
            }
        }

        public void ShowFlyout()
        {
            ViewModel.Refresh();

            // H-6: Position via MonitorPlacementHelper BEFORE showing to eliminate 1-frame flash.
            PositionBottomRight();
            if (!IsLoaded)
            {
                Show();
            }
            else
            {
                Visibility = Visibility.Visible;
            }
            PlayOpenAnimation();
            Activate();
            Focus();

            ViewModel.StartPeakMonitoring();
            _peakTimer.Start();
        }

        public void HideFlyout()
        {
            Visibility = Visibility.Hidden;
            _peakTimer.Stop();
            ViewModel.StopPeakMonitoring();
            ViewModel.ResetSessionSoftTrialGrants();
        }

        private void OnViewModelRequestPaywall(object? sender, EventArgs e) => ShowPaywall();
        private void OnPeakTimerTick(object? sender, EventArgs e) => UpdatePeakMeters();

        public void RouteSessionToDevice(string groupKey, string? deviceId)
        {
            var session = ViewModel.Sessions.FirstOrDefault(x => x.GroupKey == groupKey || x.ProcessName == groupKey);
            if (session != null)
            {
                if (string.IsNullOrEmpty(deviceId))
                {
                    session.SelectedDevice = session.AvailableDevices.FirstOrDefault(d => d.IsSystemDefault)
                                             ?? session.AvailableDevices.FirstOrDefault();
                }
                else
                {
                    session.SelectedDevice = session.AvailableDevices.FirstOrDefault(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase))
                                             ?? session.AvailableDevices.FirstOrDefault(d => d.IsSystemDefault);
                }
            }
        }

        private void UpdatePeakMeters()
        {
            if (_disposed || Visibility != Visibility.Visible) return;

            try
            {
                var gen = _settings?.General ?? App.Settings?.General;
                bool enabled = gen?.EnableFluentAudioGlow ?? true;
                if (!enabled)
                {
                    return;
                }

                bool pauseOnBattery = gen?.PauseGlowOnBatterySaver ?? true;
                if (pauseOnBattery && Win32Native.IsBatterySaverActive())
                {
                    if (_peakTimer.Interval != TimeSpan.FromMilliseconds(120))
                    {
                        _peakTimer.Interval = TimeSpan.FromMilliseconds(120);
                    }
                }
                else
                {
                    if (_peakTimer.Interval != TimeSpan.FromMilliseconds(33))
                    {
                        _peakTimer.Interval = TimeSpan.FromMilliseconds(33);
                    }
                }

                ViewModel.UpdatePeakMeters();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnMasterSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (sender is Slider { Tag: string deviceId })
            {
                float linear = (float)Math.Clamp(e.NewValue / 100.0, 0.0, 1.0);
                ViewModel.SetMasterVolume(deviceId, linear);
            }
        }

        private void OnOutputDeviceSelected(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton { Tag: string deviceId })
            {
                ViewModel.SetDefaultOutputDevice(deviceId);
            }
        }

        private void OnInputDeviceSelected(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton { Tag: string deviceId })
            {
                ViewModel.SetDefaultInputDevice(deviceId);
            }
        }

        private void OnDeviceMuteClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string deviceId })
            {
                ViewModel.ToggleMasterMute(deviceId);
            }
        }

        private void OnSessionSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (sender is Slider { Tag: string groupKey })
            {
                float linear = AudioMath.PercentToAmplitude((int)e.NewValue);
                ViewModel.SetSessionVolume(groupKey, linear);
            }
        }

        private void OnSessionMuteClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string groupKey })
            {
                var s = ViewModel.Sessions.FirstOrDefault(x => x.GroupKey == groupKey);
                if (s != null)
                {
                    ViewModel.SetSessionMute(groupKey, !s.IsMuted);
                }
            }
        }

        private void OnPinClick(object sender, RoutedEventArgs e)
        {
            ViewModel.TogglePin();
            Topmost = ViewModel.IsPinned;
        }

        private void OnChatMixSliderDoubleClick(object sender, MouseButtonEventArgs e)
        {
            ViewModel.ResetChatMix();
        }

        private void OnResetChatMixClick(object sender, RoutedEventArgs e)
        {
            ViewModel.ResetChatMix();
        }

        // ---- Drag an app onto an output device to route it there (the ComboBox stays for keyboard users) ----
        private const string SessionDragFormat = "QAS.Session";
        private Point _sessionDragOrigin;

        private void OnSessionDragStart(object sender, MouseButtonEventArgs e) =>
            _sessionDragOrigin = e.GetPosition(null);

        private void OnSessionDragMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || sender is not FrameworkElement el || el.DataContext is not FlyoutSessionViewModel session) return;
            if (!session.CanRoute) return;
            var now = e.GetPosition(null);
            if (Math.Abs(now.X - _sessionDragOrigin.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(now.Y - _sessionDragOrigin.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            DragDrop.DoDragDrop(el, new DataObject(SessionDragFormat, session), DragDropEffects.Move);
        }

        private void OnDeviceDragOver(object sender, DragEventArgs e)
        {
            bool ok = e.Data.GetDataPresent(SessionDragFormat);
            e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
            if (ok && sender is Border b) b.BorderBrush = (System.Windows.Media.Brush)FindResource("AccentFillColorDefaultBrush");
            e.Handled = true;
        }

        private void OnDeviceDragLeave(object sender, DragEventArgs e)
        {
            if (sender is Border b) b.ClearValue(Border.BorderBrushProperty);
        }

        private void OnDeviceDrop(object sender, DragEventArgs e)
        {
            if (sender is not Border b) return;
            b.ClearValue(Border.BorderBrushProperty);
            if (e.Data.GetData(SessionDragFormat) is FlyoutSessionViewModel session && b.DataContext is DeviceViewModel device)
                session.RouteToDevice(device.Id);
            e.Handled = true;
        }

        private void OnDeviceCardClicked(object sender, MouseButtonEventArgs e)
        {
            // Do not trigger device switch when clicking inside interactive controls (Slider, Thumb, Button, RadioButton)
            if (e.OriginalSource is DependencyObject dep)
            {
                DependencyObject? curr = dep;
                while (curr != null && curr != sender)
                {
                    if (curr is Slider || curr is System.Windows.Controls.Primitives.Thumb || curr is Button || curr is RadioButton)
                    {
                        return;
                    }
                    curr = System.Windows.Media.VisualTreeHelper.GetParent(curr);
                }
            }

            if (sender is FrameworkElement fe && fe.DataContext is DeviceViewModel dev)
            {
                if (dev.DataFlow == EDataFlow.eRender)
                {
                    ViewModel.SetDefaultOutputDevice(dev.Id);
                }
                else
                {
                    ViewModel.SetDefaultInputDevice(dev.Id);
                }
            }
        }

        private void OnUnlockProClick(object sender, RoutedEventArgs e)
        {
            ShowPaywall();
        }

        private void OnDismissSoftUnlockClick(object sender, RoutedEventArgs e)
        {
            ViewModel.DismissSoftUnlockPrompt();
        }

        private void OnCompactModeClick(object sender, RoutedEventArgs e)
        {
            ViewModel.ToggleCompactMode();
        }

        private void OnSpatialAudioClick(object sender, RoutedEventArgs e)
        {
            if (_licenseService != null && !_licenseService.IsPro)
            {
                ShowPaywall();
                return;
            }

            ViewModel.ToggleSpatialAudio();
        }

        public event EventHandler? OpenSettingsRequested;

        private void OnSettingsClick(object sender, RoutedEventArgs e)
        {
            if (!ViewModel.IsPinned)
            {
                HideFlyout();
            }
            OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
        }

        private void OnOpenSoundSettingsClick(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnDeviceRowMouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is DeviceViewModel dev)
            {
                _ = ViewModel.LoadDeviceFormatAsync(dev);
            }
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                HideFlyout();
                e.Handled = true;
                return;
            }

            if (e.Key is Key.Enter or Key.Space && Keyboard.FocusedElement is ListBoxItem item && item.DataContext is DeviceViewModel dev)
            {
                if (dev.DataFlow == EDataFlow.eRender)
                {
                    ViewModel.SetDefaultOutputDevice(dev.Id);
                }
                else
                {
                    ViewModel.SetDefaultInputDevice(dev.Id);
                }
                e.Handled = true;
            }
        }

        private void OnWindowDeactivated(object? sender, EventArgs e)
        {
            bool overTray = IsCursorOverTrayIcon?.Invoke() ?? IsCursorInsideTaskbar();
            _deactivatedOnTrayTimestamp = overTray ? Stopwatch.GetTimestamp() : 0;
            if (!ViewModel.IsPinned)
            {
                HideFlyout();
            }
        }

        private static bool IsCursorInsideTaskbar()
        {
            try
            {
                if (!MonitorPlacementHelper.TryGetCursorPos(out int cx, out int cy)) return false;
                nint hMon = MonitorPlacementHelper.GetMonitorFromCursor();
                var tb = MonitorPlacementHelper.GetTaskbarEdge(hMon);
                return cx >= tb.Rect.Left && cx <= tb.Rect.Right && cy >= tb.Rect.Top && cy <= tb.Rect.Bottom;
            }
            catch
            {
                return false;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _peakTimer.Stop();
            _peakTimer.Tick -= OnPeakTimerTick;
            ViewModel.RequestPaywall -= OnViewModelRequestPaywall;
            ViewModel.StopPeakMonitoring();
            ViewModel.Dispose();
        }
    }
}
