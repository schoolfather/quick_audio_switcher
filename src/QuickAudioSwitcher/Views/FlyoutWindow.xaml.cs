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
using QuickAudioSwitcher.Core.Services.DualOutput;
using QuickAudioSwitcher.Core.Services.Ui;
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
            ViewModel.FloatingLyricsPillToggled += OnViewModelFloatingLyricsPillToggled;
            ViewModel.MiniNowPlayingPillToggled += OnViewModelMiniNowPlayingPillToggled;
            ViewModel.EdgeVisualizerToggled += OnViewModelEdgeVisualizerToggled;
            ViewModel.PropertyChanged += OnViewModelPropertyChanged;
            ThemeManager.ThemeChanged += OnThemeChanged;

            SyncTabRadioButtons(animate: false);

            _peakTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(50) // 20 FPS, never starves mouse/slider input
            };
            _peakTimer.Tick += OnPeakTimerTick;

            Loaded += (s, e) =>
            {
                ApplyDwmBackdrop();
                PositionBottomRight();
                SyncTabRadioButtons(animate: false);
            };

            // Note: Deactivated="OnWindowDeactivated" is already wired in FlyoutWindow.xaml; do not double-subscribe.

            // The flyout sizes to its content and the app list fills in after it opens, so the first placement can
            // be too high/low. Re-anchor to the taskbar and refresh the rounded DWM Acrylic region whenever the size changes.
            SizeChanged += (_, _) =>
            {
                if (IsVisible)
                {
                    PositionNextToTaskbar(updateLayout: false);
                    ApplyDwmBackdrop();
                }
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

        public void AttachNowPlaying(INowPlayingService? nowPlaying) => ViewModel.AttachNowPlaying(nowPlaying);

        public void SetPresentationPrivacyActive(bool isActive) => ViewModel.SetPresentationPrivacyActive(isActive);

        public void AttachProfileManager(IProfileManager? profileManager) => ViewModel.AttachProfileManager(profileManager);

        public void AttachSoundLabServices(
            ISoundEnhancerService? soundEnhancer,
            BluetoothStereoGuardService? btGuard = null,
            PublicSafeModeService? publicSafe = null) =>
            ViewModel.AttachSoundLabServices(soundEnhancer, btGuard, publicSafe);

        public void AttachSyncedLyrics(SyncedLyricsService? syncedLyrics, Action<bool>? onFloatingLyricsPillToggled = null) =>
            ViewModel.AttachSyncedLyrics(syncedLyrics, onFloatingLyricsPillToggled);

        public void AttachAppFocusMixer(IAppFocusMixerService? appFocusMixer) =>
            ViewModel.AttachAppFocusMixer(appFocusMixer);

        public void AttachFocusServices(IAmbientSoundscapeService? soundscape, IHearingSafetyService? hearingSafety = null) =>
            ViewModel.AttachFocusServices(soundscape, hearingSafety);

        public void AttachSoundboardService(ISoundboardService? soundboard) =>
            ViewModel.AttachSoundboardService(soundboard);

        public void AttachAudioDoctor(IAudioDoctorService? audioDoctor) =>
            ViewModel.AttachAudioDoctor(audioDoctor);

        public void AttachDualOutput(IDualOutputEngine? engine) =>
            ViewModel.AttachDualOutput(engine);

        public event Action? TourPreviewBluetoothRequested;

        public void StartInteractiveTour()
        {
            ViewModel.StartInteractiveTour();
            SyncTourTabRadioButtons();
        }

        public void StopInteractiveTour(bool markCompleted = true)
        {
            ViewModel.StopInteractiveTour(markCompleted);
        }

        private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_disposed) return;
            if (e.PropertyName == nameof(FlyoutViewModel.ActiveTabIndex))
            {
                if (Dispatcher.CheckAccess())
                {
                    SyncTabRadioButtons(animate: IsLoaded && IsVisible);
                }
                else
                {
                    Dispatcher.BeginInvoke(() => SyncTabRadioButtons(animate: IsLoaded && IsVisible));
                }
            }
        }

        private void SyncTourTabRadioButtons()
        {
            SyncTabRadioButtons(animate: IsLoaded && IsVisible);
        }

        private void SyncTabRadioButtons(bool animate)
        {
            if (_disposed) return;
            int idx = Math.Clamp(ViewModel.ActiveTabIndex, 0, 3);
            if (TabFlyoutDevices != null) TabFlyoutDevices.IsChecked = idx == 0;
            if (TabFlyoutMixer != null) TabFlyoutMixer.IsChecked = idx == 1;
            if (TabFlyoutFocus != null) TabFlyoutFocus.IsChecked = idx == 2;
            if (TabFlyoutChatMix != null) TabFlyoutChatMix.IsChecked = idx == 3;
            UpdateTabCapsulePosition(animate: animate);
        }

        private void OnSegmentedTabBarSizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateTabCapsulePosition(animate: false);
            SyncTabRadioButtons(animate: false);
        }

        private void UpdateTabCapsulePosition(bool animate)
        {
            if (_disposed || TabActiveCapsule == null || SegmentedTabBar == null || TabCapsuleTranslate == null)
                return;

            double innerWidth = SegmentedTabBar.ActualWidth - SegmentedTabBar.Padding.Left - SegmentedTabBar.Padding.Right -
                                (SegmentedTabBar.BorderThickness.Left + SegmentedTabBar.BorderThickness.Right);
            if (innerWidth <= 0) return;

            const int tabCount = 4;
            double tabWidth = innerWidth / tabCount;
            TabActiveCapsule.Width = Math.Max(1, tabWidth);
            double targetX = Math.Clamp(ViewModel.ActiveTabIndex, 0, tabCount - 1) * tabWidth;

            if (animate)
            {
                UiMotionHelper.AnimateSlideX(
                    TabCapsuleTranslate,
                    targetX,
                    durationMs: 200,
                    useSpring: true,
                    general: _settings?.General);
            }
            else
            {
                TabCapsuleTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
                TabCapsuleTranslate.X = targetX;
            }
        }

        private void OnTourNextClick(object sender, RoutedEventArgs e)
        {
            ViewModel.NextTourStep();
            SyncTourTabRadioButtons();
        }

        private void OnTourBackClick(object sender, RoutedEventArgs e)
        {
            ViewModel.PrevTourStep();
            SyncTourTabRadioButtons();
        }

        private void OnTourSkipClick(object sender, RoutedEventArgs e)
        {
            ViewModel.StopInteractiveTour(markCompleted: true);
        }

        private void OnTourPreviewBluetoothClick(object sender, RoutedEventArgs e)
        {
            TourPreviewBluetoothRequested?.Invoke();
        }

        public void ShowPaywall()
        {
            var paywall = new PaywallWindow(_licenseService);
            paywall.Owner = this;
            // The paywall buys and restores by itself (and shows the result); nothing more to do here.
            paywall.ShowDialog();
        }

        private void OnThemeChanged(object? sender, bool isDark)
        {
            if (_disposed) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_disposed) return;
                ApplyDwmBackdrop();
                ViewModel.RefreshThemeAdaptiveBrushes();
            });
        }

        private void ApplyDwmBackdrop()
        {
            if (_disposed || !IsLoaded) return;

            bool enableBlur = !WindowBackdropHelper.ShouldReduceTransparency(_settings?.General);
            double w = Math.Max(0, ActualWidth - 20);
            double h = Math.Max(0, ActualHeight - 20);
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
                    cornerRadiusDip: 24.0,
                    abgrTintColor: tint);
            }
            else
            {
                WindowBackdropHelper.ApplyGlassBackdrop(this, enableBlur: false);
            }

            if (ShadowBackdrop != null)
            {
                ShadowBackdrop.Visibility = applied ? Visibility.Collapsed : Visibility.Visible;
            }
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
                ApplyDwmBackdrop();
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

                double marginDip = 6;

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
        private int _visibilityTransitionId;

        /// <summary>Spring scale + slide + fade from the taskbar edge (macOS 26 Control Center feel).</summary>
        private void PlayOpenAnimation()
        {
            UiMotionHelper.AnimateScaleAndFade(
                Surface,
                fromScale: 0.96,
                toScale: 1.0,
                fromOpacity: 0.0,
                toOpacity: 1.0,
                fromY: _opensDownward ? -10 : 10,
                toY: 0,
                durationMs: 185,
                useSpring: true,
                easeIn: false,
                general: _settings?.General);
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
            _visibilityTransitionId++;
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
                ApplyDwmBackdrop();
            }
            UpdateTabCapsulePosition(animate: false);
            SyncTabRadioButtons(animate: false);
            PlayOpenAnimation();
            UiMotionHelper.PlayUiSound(UiSound.Expand, _settings);
            Activate();
            Focus();

            bool glowEnabled = (_settings?.General ?? App.Settings?.General)?.EnableFluentAudioGlow ?? true;
            if (glowEnabled || ViewModel.ShowAlbumArtVisualizer)
            {
                ViewModel.StartPeakMonitoring();
                _peakTimer.Start();
            }
        }

        public void HideFlyout()
        {
            if (_disposed || Visibility != Visibility.Visible)
            {
                return;
            }

            _peakTimer.Stop();
            ViewModel.StopPeakMonitoring();
            ViewModel.ResetSessionSoftTrialGrants();
            UiMotionHelper.PlayUiSound(UiSound.Collapse, _settings);

            int transitionId = ++_visibilityTransitionId;
            bool reduce = UiMotionHelper.ShouldReduceMotion(_settings?.General);
            if (reduce)
            {
                Visibility = Visibility.Hidden;
                return;
            }

            UiMotionHelper.AnimateScaleAndFade(
                Surface,
                fromScale: 1.0,
                toScale: 0.97,
                fromOpacity: Surface.Opacity,
                toOpacity: 0.0,
                fromY: 0,
                toY: _opensDownward ? -8 : 8,
                durationMs: 110,
                useSpring: false,
                easeIn: true,
                general: _settings?.General,
                completed: () =>
                {
                    if (_disposed || transitionId != _visibilityTransitionId) return;
                    Visibility = Visibility.Hidden;
                    Surface.Opacity = 1.0;
                    Surface.RenderTransform = null;
                });
        }

        private void OnViewModelRequestPaywall(object? sender, EventArgs e) => ShowPaywall();
        private void OnViewModelFloatingLyricsPillToggled(object? sender, bool enabled) => FloatingLyricsPillToggled?.Invoke(this, enabled);
        private void OnViewModelMiniNowPlayingPillToggled(bool enabled) => MiniNowPlayingPillToggled?.Invoke(enabled);
        private void OnViewModelEdgeVisualizerToggled(bool enabled) => EdgeVisualizerToggled?.Invoke(enabled);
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
                if (!enabled && !ViewModel.ShowNowPlayingVisualizer)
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
                    if (_peakTimer.Interval != TimeSpan.FromMilliseconds(50))
                    {
                        _peakTimer.Interval = TimeSpan.FromMilliseconds(50);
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

        private void OnAudioDoctorClick(object sender, RoutedEventArgs e)
        {
            ViewModel.ToggleAudioDoctor();
        }

        private void OnAudioDoctorRescanClick(object sender, RoutedEventArgs e)
        {
            ViewModel.RunAudioDoctorScan();
        }

        private void OnAudioDoctorCloseClick(object sender, RoutedEventArgs e)
        {
            ViewModel.CloseAudioDoctor();
        }

        private void OnAudioDoctorFixItemClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: AudioDoctorIssueItem item })
            {
                ViewModel.FixAudioDoctorIssue(item);
            }
        }

        private void OnAudioDoctorFixAllClick(object sender, RoutedEventArgs e)
        {
            ViewModel.FixAllAudioDoctorIssues();
        }

        private void OnDualOutputHeaderClick(object sender, RoutedEventArgs e)
        {
            ViewModel.ToggleDualOutputExpanded();
        }

        private void OnDualOutputSwapBtClick(object sender, RoutedEventArgs e)
        {
            ViewModel.ApplyDualOutputSwapToBluetoothPrimary();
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

        private void OnMediaPreviousClick(object sender, RoutedEventArgs e)
        {
            _ = ViewModel.PreviousMediaAsync();
        }

        private void OnMediaPlayPauseClick(object sender, RoutedEventArgs e)
        {
            _ = ViewModel.TogglePlayPauseAsync();
        }

        private void OnMediaNextClick(object sender, RoutedEventArgs e)
        {
            _ = ViewModel.NextMediaAsync();
        }

        private void OnProfilePillClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string profileId })
            {
                ViewModel.ActivateProfile(profileId);
            }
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
            if (ok && sender is Border b)
            {
                var accent = TryFindResource("MacAccentBrush") as System.Windows.Media.Brush
                    ?? TryFindResource("AccentFillColorDefaultBrush") as System.Windows.Media.Brush;
                if (accent != null) b.BorderBrush = accent;
            }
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
            if (_licenseService != null && !_licenseService.HasFeatureAccess(ProFeature.AudioStudio))
            {
                ShowPaywall();
                return;
            }

            ViewModel.ToggleSpatialAudio();
        }

        public event EventHandler? OpenSettingsRequested;
        public event EventHandler? RateOnStoreRequested;
        public event EventHandler<bool>? FloatingLyricsPillToggled;
        public event Action<bool>? MiniNowPlayingPillToggled;
        public event Action<bool>? EdgeVisualizerToggled;

        private void OnRateOnStoreClick(object sender, RoutedEventArgs e)
        {
            if (RateOnStoreRequested != null)
            {
                RateOnStoreRequested.Invoke(this, EventArgs.Empty);
            }
            else
            {
                ViewModel.RequestRateOnStore();
            }
        }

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

        private void OnFlyoutTabDevicesClick(object sender, RoutedEventArgs e)
        {
            ViewModel.ActiveTabIndex = 0;
            SyncTabRadioButtons(animate: IsLoaded && IsVisible);
        }

        private void OnFlyoutTabMixerClick(object sender, RoutedEventArgs e)
        {
            ViewModel.ActiveTabIndex = 1;
            SyncTabRadioButtons(animate: IsLoaded && IsVisible);
        }

        private void OnFlyoutTabFocusClick(object sender, RoutedEventArgs e)
        {
            ViewModel.ActiveTabIndex = 2;
            SyncTabRadioButtons(animate: IsLoaded && IsVisible);
        }

        private void OnFlyoutTabChatMixClick(object sender, RoutedEventArgs e)
        {
            ViewModel.ActiveTabIndex = 3;
            SyncTabRadioButtons(animate: IsLoaded && IsVisible);
        }

        private void OnFlyoutDevicesTabDragEnter(object sender, DragEventArgs e)
        {
            // Spring-loaded tab switch when dragging an app row onto the Devices tab
            ViewModel.ActiveTabIndex = 0;
            SyncTabRadioButtons(animate: IsLoaded && IsVisible);
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (ViewModel.HasAppSearchQuery && AppsSearchBox != null && AppsSearchBox.IsKeyboardFocusWithin)
                {
                    ViewModel.AppSearchQuery = "";
                    e.Handled = true;
                    return;
                }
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
            if (!ViewModel.IsPinned && !ViewModel.IsTourActive)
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
            ViewModel.FloatingLyricsPillToggled -= OnViewModelFloatingLyricsPillToggled;
            ViewModel.MiniNowPlayingPillToggled -= OnViewModelMiniNowPlayingPillToggled;
            ViewModel.EdgeVisualizerToggled -= OnViewModelEdgeVisualizerToggled;
            ViewModel.StopPeakMonitoring();
            ViewModel.Dispose();
        }
    }
}
