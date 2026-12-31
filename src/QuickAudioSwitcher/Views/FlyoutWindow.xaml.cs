using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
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
using QuickAudioSwitcher.Core.Services.DualOutput;
using QuickAudioSwitcher.Core.Services.Ui;
using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.ViewModels;
using QuickAudioSwitcher.Views.Flyout;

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
        private readonly Dictionary<FlyoutSubPage, UserControl> _subPageCache = new();
        private long _deactivatedOnTrayTimestamp;
        private int _suppressDeactivateHideCount;
        private bool _opensDownward;
        private int _visibilityTransitionId;
        private bool _disposed;

        /// <summary>Prevents deactivate auto-hide while a native Store modal dialog is owned by this flyout.</summary>
        internal IDisposable SuppressAutoHideDuringModal()
        {
            Interlocked.Increment(ref _suppressDeactivateHideCount);
            return new DeactivateSuppressionScope(this);
        }

        private sealed class DeactivateSuppressionScope(FlyoutWindow owner) : IDisposable
        {
            private FlyoutWindow? _owner = owner;

            public void Dispose()
            {
                var target = Interlocked.Exchange(ref _owner, null);
                if (target != null)
                {
                    Interlocked.Decrement(ref target._suppressDeactivateHideCount);
                }
            }
        }

        /// <summary>Optional hit-test supplied by TrayManager (Shell_NotifyIconGetRect) to suppress immediate reopen on tray click.</summary>
        public Func<bool>? IsCursorOverTrayIcon { get; set; }

        public FlyoutViewModel ViewModel { get; }

        public ObservableCollection<DeviceViewModel> OutputDevices => ViewModel.OutputDevices;
        public ObservableCollection<DeviceViewModel> InputDevices => ViewModel.InputDevices;
        public ObservableCollection<FlyoutSessionViewModel> Sessions => ViewModel.Sessions;

        public FlyoutWindow(FlyoutViewModel viewModel, ILicenseService? licenseService = null, AppSettings? settings = null)
        {
            InitializeComponent();
            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _licenseService = licenseService;
            _settings = settings;
            DataContext = ViewModel;

            ViewModel.RequestPaywall += OnViewModelRequestPaywall;
            ViewModel.PropertyChanged += OnViewModelPropertyChanged;
            ThemeManager.ThemeChanged += OnThemeChanged;

            _peakTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(50) // 20 FPS, never starves input
            };
            _peakTimer.Tick += OnPeakTimerTick;

            Loaded += (_, _) =>
            {
                ApplyDwmDarkCorners();
                PositionBottomRight();
            };

            SizeChanged += (_, _) =>
            {
                if (IsVisible)
                {
                    PositionNextToTaskbar(updateLayout: false);
                }
            };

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

        public void AttachNowPlaying(INowPlayingService? nowPlaying) => ViewModel.AttachNowPlaying(nowPlaying);

        public void SetPresentationPrivacyActive(bool isActive) => ViewModel.SetPresentationPrivacyActive(isActive);

        public void AttachProfileManager(IProfileManager? profileManager) => ViewModel.AttachProfileManager(profileManager);

        public void AttachSoundLabServices(
            ISoundEnhancerService? soundEnhancer,
            BluetoothStereoGuardService? btGuard = null,
            PublicSafeModeService? publicSafe = null) =>
            ViewModel.AttachSoundLabServices(soundEnhancer, btGuard, publicSafe);

        public void AttachAppFocusMixer(IAppFocusMixerService? appFocusMixer) =>
            ViewModel.AttachAppFocusMixer(appFocusMixer);

        public void AttachFocusServices(IAmbientSoundscapeService? soundscape, IHearingSafetyService? hearingSafety = null) =>
            ViewModel.AttachFocusServices(soundscape, hearingSafety);

        public void AttachAudioDoctor(IAudioDoctorService? audioDoctor) =>
            ViewModel.AttachAudioDoctor(audioDoctor);

        public void AttachDualOutput(IDualOutputEngine? engine) =>
            ViewModel.AttachDualOutput(engine);

        public void AttachDspEngine(Core.Services.Dsp.SoundBarDspEngine? dspEngine) =>
            ViewModel.AttachDspEngine(dspEngine);

        public event Action? TourPreviewBluetoothRequested;
        public event EventHandler? OpenSettingsRequested;
        public event EventHandler? RateOnStoreRequested;

        public void StartInteractiveTour()
        {
            ViewModel.NavigateBack();
            ViewModel.StartInteractiveTour();
        }

        public void StopInteractiveTour(bool markCompleted = true)
        {
            ViewModel.StopInteractiveTour(markCompleted);
        }

        private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_disposed) return;
            if (e.PropertyName == nameof(FlyoutViewModel.ActiveSubPage))
            {
                if (Dispatcher.CheckAccess())
                {
                    RenderActiveSubPage(ViewModel.ActiveSubPage, animate: IsLoaded && IsVisible);
                }
                else
                {
                    Dispatcher.BeginInvoke(() => RenderActiveSubPage(ViewModel.ActiveSubPage, animate: IsLoaded && IsVisible));
                }
            }
        }

        private void RenderActiveSubPage(FlyoutSubPage page, bool animate)
        {
            if (_disposed) return;

            bool enteringSub = page != FlyoutSubPage.Main;
            if (enteringSub)
            {
                if (!_subPageCache.TryGetValue(page, out var view))
                {
                    view = page switch
                    {
                        FlyoutSubPage.Devices => new FlyoutDevicesSubView(),
                        FlyoutSubPage.EqProfile => new FlyoutEqProfileSubView(),
                        FlyoutSubPage.Focus => new FlyoutFocusSubView(),
                        FlyoutSubPage.Doctor => new FlyoutDoctorSubView(),
                        _ => new FlyoutDevicesSubView()
                    };
                    view.DataContext = ViewModel;
                    _subPageCache[page] = view;
                }
                SubPageContentHost.Content = view;
            }
            else
            {
                SubPageContentHost.Content = null;
            }

            if (animate)
            {
                PlaySubPageTransition(enteringSub);
            }
            else
            {
                PageHostTranslate.BeginAnimation(TranslateTransform.XProperty, null);
                PageHostTranslate.X = 0;
                PageHostGrid.BeginAnimation(OpacityProperty, null);
                PageHostGrid.Opacity = 1;
            }
        }

        private void PlaySubPageTransition(bool enteringSubPage)
        {
            if (UiMotionHelper.ShouldReduceMotion(_settings?.General))
            {
                PageHostTranslate.X = 0;
                PageHostGrid.Opacity = 1;
                return;
            }

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(140);
            var slide = new DoubleAnimation(enteringSubPage ? 24.0 : -24.0, 0.0, dur) { EasingFunction = ease };
            var fade = new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease };
            PageHostTranslate.BeginAnimation(TranslateTransform.XProperty, slide);
            PageHostGrid.BeginAnimation(OpacityProperty, fade);
        }

        private void OnThemeChanged(object? sender, bool isDark)
        {
            if (_disposed) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_disposed) return;
                ApplyDwmDarkCorners();
                ViewModel.RefreshThemeAdaptiveBrushes();
            });
        }

        private void ApplyDwmDarkCorners()
        {
            if (_disposed || !IsLoaded) return;
            try
            {
                WindowBackdropHelper.ApplyGlassBackdrop(this, enableBlur: false);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        /// <summary>Re-anchors the flyout to the active monitor's taskbar work area.</summary>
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

        public void PositionBottomRight() => PositionNextToTaskbar(updateLayout: true);

        private void PositionNextToTaskbar(bool updateLayout)
        {
            try
            {
                if (updateLayout) UpdateLayout();

                nint hMonitor = MonitorPlacementHelper.GetMonitorFromCursor();
                var mon = MonitorPlacementHelper.GetMonitorInfo(hMonitor);
                double workDipHeight = mon.ScaleY > 0 ? mon.WorkArea.Height / mon.ScaleY : SystemParameters.WorkArea.Height;
                MaxHeight = Math.Max(260, Math.Min(540, workDipHeight - 20));

                double h = ActualHeight > 0 ? ActualHeight : (double.IsNaN(Height) || Height <= 0 ? 360 : Height);
                h = Math.Min(h, MaxHeight);
                double w = ActualWidth > 0 ? ActualWidth : (double.IsNaN(Width) || Width <= 0 ? 360 : Width);

                var taskbar = MonitorPlacementHelper.GetTaskbarEdge(hMonitor);
                _opensDownward = taskbar.Edge == TaskbarEdge.Top;

                nint hwnd = new WindowInteropHelper(this).EnsureHandle();
                if (hwnd != nint.Zero)
                {
                    MonitorPlacementHelper.PlaceWindowBottomRight(
                        hwnd,
                        hMonitor,
                        w,
                        h,
                        marginDip: 6,
                        keepSize: true,
                        noActivate: true);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        /// <summary>Snappy Tool Physics open animation (150ms CubicEaseOut slide + fade from taskbar edge).</summary>
        private void PlayOpenAnimation()
        {
            if (UiMotionHelper.ShouldReduceMotion(_settings?.General))
            {
                Surface.Opacity = 1.0;
                SurfaceSlideTransform.Y = 0.0;
                return;
            }

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(150);
            SurfaceSlideTransform.BeginAnimation(
                TranslateTransform.YProperty,
                new DoubleAnimation(_opensDownward ? -12.0 : 12.0, 0.0, dur) { EasingFunction = ease });
            Surface.BeginAnimation(
                OpacityProperty,
                new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease });
        }

        public void ToggleVisibility()
        {
            if (Visibility == Visibility.Visible)
            {
                HideFlyout();
            }
            else
            {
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
            _visibilityTransitionId++;
            ViewModel.Refresh();
            RenderActiveSubPage(ViewModel.ActiveSubPage, animate: false);

            PositionBottomRight();
            if (!IsLoaded)
            {
                Show();
            }
            else
            {
                Visibility = Visibility.Visible;
                ApplyDwmDarkCorners();
            }
            PlayOpenAnimation();
            UiMotionHelper.PlayUiSound(UiSound.Expand, _settings);
            Activate();
            Focus();

            ViewModel.StartPeakMonitoring();
            _peakTimer.Start();
        }

        public void HideFlyout()
        {
            if (_disposed || Visibility != Visibility.Visible)
            {
                return;
            }

            _peakTimer.Stop();
            ViewModel.StopPeakMonitoring();
            ViewModel.CloseAllSessionRoutePopups();
            ViewModel.ResetSessionSoftTrialGrants();
            UiMotionHelper.PlayUiSound(UiSound.Collapse, _settings);

            int transitionId = ++_visibilityTransitionId;
            if (UiMotionHelper.ShouldReduceMotion(_settings?.General))
            {
                Visibility = Visibility.Hidden;
                ViewModel.NavigateBack();
                return;
            }

            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var dur = TimeSpan.FromMilliseconds(100);
            var fade = new DoubleAnimation(Surface.Opacity, 0.0, dur) { EasingFunction = ease };
            fade.Completed += (_, _) =>
            {
                if (_disposed || transitionId != _visibilityTransitionId) return;
                Visibility = Visibility.Hidden;
                Surface.Opacity = 1.0;
                SurfaceSlideTransform.Y = 0.0;
                ViewModel.NavigateBack();
            };
            SurfaceSlideTransform.BeginAnimation(
                TranslateTransform.YProperty,
                new DoubleAnimation(0.0, _opensDownward ? -8.0 : 8.0, dur) { EasingFunction = ease });
            Surface.BeginAnimation(OpacityProperty, fade);
        }

        public void ShowPaywall()
        {
            var paywall = new PaywallWindow(_licenseService) { Owner = this };
            paywall.ShowDialog();
        }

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

        private void OnPeakTimerTick(object? sender, EventArgs e)
        {
            if (_disposed || Visibility != Visibility.Visible) return;
            if (ViewModel.ActiveSubPage is not (FlyoutSubPage.Main or FlyoutSubPage.Devices)) return;

            try
            {
                var gen = _settings?.General;
                bool pauseOnBattery = gen?.PauseGlowOnBatterySaver ?? true;
                var targetInterval = (pauseOnBattery && Win32Native.IsBatterySaverActive())
                    ? TimeSpan.FromMilliseconds(120)
                    : TimeSpan.FromMilliseconds(50);
                if (_peakTimer.Interval != targetInterval)
                {
                    _peakTimer.Interval = targetInterval;
                }
                ViewModel.UpdatePeakMeters();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        // ---- Smart Mouse Wheel (±2% on Master / Chat-Mix / App rows + brief Cyan row flash) ----

        private static readonly Brush WheelFlashBrush = FreezeBrush(Color.FromArgb(0x1C, 0x22, 0xD3, 0xEE));

        private static SolidColorBrush FreezeBrush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private void FlashRow(Border? row)
        {
            if (row == null || UiMotionHelper.ShouldReduceMotion(_settings?.General)) return;
            var flash = new SolidColorBrush(Color.FromArgb(0x22, 0x22, 0xD3, 0xEE));
            row.Background = flash;
            var anim = new ColorAnimation(Color.FromArgb(0x00, 0x22, 0xD3, 0xEE), TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            anim.Completed += (_, _) => row.ClearValue(Border.BackgroundProperty);
            flash.BeginAnimation(SolidColorBrush.ColorProperty, anim);
        }

        private void OnMasterRowMouseWheel(object sender, MouseWheelEventArgs e)
        {
            int delta = e.Delta > 0 ? 2 : -2;
            if (ViewModel.AdjustMasterVolumeDelta(delta))
            {
                FlashRow(sender as Border);
            }
            e.Handled = true;
        }

        private void OnChatMixMouseWheel(object sender, MouseWheelEventArgs e)
        {
            double delta = e.Delta > 0 ? 0.05 : -0.05;
            if (ViewModel.AdjustChatMixDelta(delta))
            {
                FlashRow(sender as Border);
            }
            e.Handled = true;
        }

        private void OnSessionRowMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not Border { DataContext: FlyoutSessionViewModel session }) return;
            int delta = e.Delta > 0 ? 2 : -2;
            if (ViewModel.AdjustSessionVolumeDelta(session.GroupKey, delta))
            {
                FlashRow(sender as Border);
            }
            e.Handled = true;
        }

        // ---- Master & Per-App event handlers ----

        private void OnMasterSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (sender is Slider { Tag: string deviceId })
            {
                float linear = (float)Math.Clamp(e.NewValue / 100.0, 0.0, 1.0);
                ViewModel.SetMasterVolume(deviceId, linear);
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
                if (s != null) ViewModel.SetSessionMute(groupKey, !s.IsMuted);
            }
        }

        private void OnSessionRouteToggleClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: FlyoutSessionViewModel session })
            {
                bool next = !session.IsRoutePopupOpen;
                ViewModel.CloseAllSessionRoutePopups();
                session.IsRoutePopupOpen = next;
            }
        }

        private void OnSessionRouteOptionClick(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: RoutingDeviceOption option } el) return;
            var parent = VisualTreeHelper.GetParent(el);
            while (parent != null)
            {
                if (parent is FrameworkElement { DataContext: FlyoutSessionViewModel session })
                {
                    session.SelectedPlaybackDevice = option;
                    session.IsRoutePopupOpen = false;
                    return;
                }
                parent = VisualTreeHelper.GetParent(parent);
            }
        }

        // ---- Quick-action strip & sub-page navigation ----

        private void OnOpenDevicesSubPageClick(object sender, RoutedEventArgs e) => ViewModel.NavigateToSubPage(FlyoutSubPage.Devices);
        private void OnOpenEqSubPageClick(object sender, RoutedEventArgs e) => ViewModel.NavigateToSubPage(FlyoutSubPage.EqProfile);
        private void OnOpenFocusSubPageClick(object sender, RoutedEventArgs e) => ViewModel.NavigateToSubPage(FlyoutSubPage.Focus);
        private void OnOpenDoctorSubPageClick(object sender, RoutedEventArgs e) => ViewModel.NavigateToSubPage(FlyoutSubPage.Doctor);
        private void OnQuickMicMuteClick(object sender, RoutedEventArgs e) => ViewModel.ToggleGlobalMicMute();

        private void OnPinClick(object sender, RoutedEventArgs e)
        {
            ViewModel.TogglePin();
            Topmost = ViewModel.IsPinned;
        }

        private void OnSettingsClick(object sender, RoutedEventArgs e)
        {
            if (!ViewModel.IsPinned) HideFlyout();
            OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
        }

        private void OnRateOnStoreClick(object sender, RoutedEventArgs e)
        {
            if (RateOnStoreRequested != null) RateOnStoreRequested.Invoke(this, EventArgs.Empty);
            else ViewModel.RequestRateOnStore();
        }

        private void OnChatMixSliderDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) ViewModel.ResetChatMix();
        }

        private void OnMediaPreviousClick(object sender, RoutedEventArgs e) => _ = ViewModel.PreviousMediaAsync();
        private void OnMediaPlayPauseClick(object sender, RoutedEventArgs e) => _ = ViewModel.TogglePlayPauseAsync();
        private void OnMediaNextClick(object sender, RoutedEventArgs e) => _ = ViewModel.NextMediaAsync();
        private void OnViewModelRequestPaywall(object? sender, EventArgs e) => ShowPaywall();
        private void OnUnlockProClick(object sender, RoutedEventArgs e) => ShowPaywall();
        private void OnDismissSoftUnlockClick(object sender, RoutedEventArgs e) => ViewModel.DismissSoftUnlockPrompt();
        private void OnTourNextClick(object sender, RoutedEventArgs e) => ViewModel.NextTourStep();
        private void OnTourBackClick(object sender, RoutedEventArgs e) => ViewModel.PrevTourStep();
        private void OnTourSkipClick(object sender, RoutedEventArgs e) => ViewModel.StopInteractiveTour(markCompleted: true);
        private void OnTourPreviewBluetoothClick(object sender, RoutedEventArgs e) => TourPreviewBluetoothRequested?.Invoke();

        private void OnOpenSoundSettingsClick(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true }); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            // Mouse back button (XButton1) returns from any sub-page to the Main Sheet
            if (e.ChangedButton == MouseButton.XButton1 && ViewModel.NavigateBack())
            {
                e.Handled = true;
            }
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (ViewModel.CloseAllSessionRoutePopups())
                {
                    e.Handled = true;
                    return;
                }
                if (ViewModel.HasAppSearchQuery && AppsSearchBox != null && AppsSearchBox.IsKeyboardFocusWithin)
                {
                    ViewModel.AppSearchQuery = "";
                    e.Handled = true;
                    return;
                }
                if (ViewModel.NavigateBack())
                {
                    e.Handled = true;
                    return;
                }
                HideFlyout();
                e.Handled = true;
            }
        }

        private void OnWindowDeactivated(object? sender, EventArgs e)
        {
            bool overTray = IsCursorOverTrayIcon?.Invoke() ?? IsCursorInsideTaskbar();
            _deactivatedOnTrayTimestamp = overTray ? Stopwatch.GetTimestamp() : 0;
            if (!ViewModel.IsPinned && !ViewModel.IsTourActive && Volatile.Read(ref _suppressDeactivateHideCount) <= 0)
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
            ThemeManager.ThemeChanged -= OnThemeChanged;
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            ViewModel.RequestPaywall -= OnViewModelRequestPaywall;
            _subPageCache.Clear();
            ViewModel.StopPeakMonitoring();
            ViewModel.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
