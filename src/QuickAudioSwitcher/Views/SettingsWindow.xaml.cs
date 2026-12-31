using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.DualOutput;
using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.ViewModels;
using QuickAudioSwitcher.Views.Hub;

namespace QuickAudioSwitcher.Views
{
    public partial class SettingsWindow : Window
    {
        public SettingsViewModel ViewModel { get; }
        public HubViewModel Hub { get; }

        public event Action? ReplayOnboardingRequested;
        public event Action? ReplayTourRequested;

        public bool HideInsteadOfClose { get; set; }
        private bool _forceClosing;
        private readonly Dictionary<HubPage, UserControl> _pageCache = new();
        private readonly EventHandler<bool> _themeChangedHandler;

        public void ForceClose()
        {
            _forceClosing = true;
            Close();
        }

        public void AttachSoundLabServices(
            ISoundEnhancerService? soundEnhancer,
            BluetoothStereoGuardService? btGuard = null,
            MicSidetoneService? micSidetone = null,
            PublicSafeModeService? publicSafe = null)
        {
            ViewModel.AttachSoundLabServices(soundEnhancer, btGuard, micSidetone, publicSafe);
            Hub.AttachServices(micSidetone: micSidetone);
        }

        public void AttachAudioDoctor(IAudioDoctorService? audioDoctor)
        {
            ViewModel.AttachAudioDoctor(audioDoctor);
            Hub.AttachServices(audioDoctor: audioDoctor);
        }

        public void AttachFocusServices(IAmbientSoundscapeService? ambientSoundscape)
        {
            Hub.AttachServices(ambientSoundscape: ambientSoundscape);
        }

        public void AttachDualOutput(IDualOutputEngine? engine)
        {
            ViewModel.AttachDualOutput(engine);
        }

        public SettingsWindow(SettingsViewModel viewModel, ILicenseService? licenseService = null)
        {
            ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            Hub = new HubViewModel(viewModel, viewModel.SettingsManager, viewModel.DeviceService, viewModel.RuleEngine, licenseService);
            DataContext = Hub;

            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();

            _themeChangedHandler = (_, _) =>
            {
                if (Dispatcher.CheckAccess()) ApplyDwm();
                else Dispatcher.BeginInvoke(ApplyDwm);
            };
            ThemeManager.ThemeChanged += _themeChangedHandler;

            Hub.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(HubViewModel.CurrentPage))
                {
                    Dispatcher.BeginInvoke(() => ShowPage(Hub.CurrentPage));
                }
                else if (e.PropertyName == nameof(HubViewModel.RamReadout))
                {
                    if (TxtRamReadout != null) TxtRamReadout.Text = Hub.RamReadout;
                }
            };

            ViewModel.RequestClose += (_, _) => Close();
            ViewModel.RequestPaywall += (_, _) =>
            {
                var paywall = new PaywallWindow(licenseService) { Owner = this };
                paywall.ShowDialog();
            };

            MouseMove += (_, _) =>
            {
                if (Hub.CurrentPage is HubPage.Home or HubPage.Mouse)
                {
                    Hub.MouseService.RecordInputTimestamp();
                }
            };

            Loaded += (_, _) =>
            {
                ThemeManager.ApplyTheme(ViewModel.GeneralTab.Theme, this);
                ApplyDwm();
                UpdateShellClip();
                if (TxtTierBadge != null) TxtTierBadge.Text = Hub.TierBadgeText;
                if (TxtRamReadout != null) TxtRamReadout.Text = Hub.RamReadout;
                Hub.SetWindowVisible(true);
                ShowPage(Hub.CurrentPage);
            };

            IsVisibleChanged += (_, _) =>
            {
                Hub.SetWindowVisible(IsVisible);
            };

            Closed += (_, _) =>
            {
                ThemeManager.ThemeChanged -= _themeChangedHandler;
                Hub.Dispose();
                (ViewModel as IDisposable)?.Dispose();
            };
        }

        public SettingsWindow(
            SettingsManager settingsManager,
            IAudioDeviceService deviceService,
            IProfileManager profileManager,
            IAutoSwitchRuleEngine ruleEngine,
            ILicenseService? licenseService = null,
            IGlobalHotkeyService? hotkeyService = null)
        {
            ViewModel = new SettingsViewModel(settingsManager, deviceService, profileManager, ruleEngine, null, licenseService, hotkeyService);
            Hub = new HubViewModel(ViewModel, settingsManager, deviceService, ruleEngine, licenseService);
            DataContext = Hub;

            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();

            _themeChangedHandler = (_, _) =>
            {
                if (Dispatcher.CheckAccess()) ApplyDwm();
                else Dispatcher.BeginInvoke(ApplyDwm);
            };
            ThemeManager.ThemeChanged += _themeChangedHandler;

            Hub.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(HubViewModel.CurrentPage))
                {
                    Dispatcher.BeginInvoke(() => ShowPage(Hub.CurrentPage));
                }
                else if (e.PropertyName == nameof(HubViewModel.RamReadout) && TxtRamReadout != null)
                {
                    TxtRamReadout.Text = Hub.RamReadout;
                }
            };

            ViewModel.RequestClose += (_, _) => Close();
            ViewModel.RequestPaywall += (_, _) =>
            {
                var paywall = new PaywallWindow(licenseService) { Owner = this };
                paywall.ShowDialog();
            };

            MouseMove += (_, _) =>
            {
                if (Hub.CurrentPage is HubPage.Home or HubPage.Mouse)
                {
                    Hub.MouseService.RecordInputTimestamp();
                }
            };

            Loaded += (_, _) =>
            {
                ThemeManager.ApplyTheme(ViewModel.GeneralTab.Theme, this);
                ApplyDwm();
                UpdateShellClip();
                if (TxtTierBadge != null) TxtTierBadge.Text = Hub.TierBadgeText;
                if (TxtRamReadout != null) TxtRamReadout.Text = Hub.RamReadout;
                Hub.SetWindowVisible(true);
                ShowPage(Hub.CurrentPage);
            };

            IsVisibleChanged += (_, _) => Hub.SetWindowVisible(IsVisible);

            Closed += (_, _) =>
            {
                ThemeManager.ThemeChanged -= _themeChangedHandler;
                Hub.Dispose();
                (ViewModel as IDisposable)?.Dispose();
            };
        }

        public void SelectTab(SettingsTab tab)
        {
            ViewModel.CurrentTab = tab;
            Hub.CurrentPage = tab switch
            {
                SettingsTab.SoundHeadphones => HubPage.Headset,
                SettingsTab.AudioRouting => HubPage.Headset,
                SettingsTab.Automation => HubPage.GameProfiles,
                SettingsTab.Hotkeys => HubPage.Settings,
                _ => HubPage.Home
            };
            ShowPage(Hub.CurrentPage);
        }

        public void TriggerReplayOnboarding() => ReplayOnboardingRequested?.Invoke();
        public void TriggerReplayTour() => ReplayTourRequested?.Invoke();

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            ApplyDwm();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            ViewModel.FlushPendingChanges();
            if (_forceClosing)
            {
                base.OnClosing(e);
                return;
            }
            if (HideInsteadOfClose)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnClosing(e);
        }

        private void OnNavChecked(object sender, RoutedEventArgs e)
        {
            if (Hub == null) return;
            if (sender == NavHome) Hub.CurrentPage = HubPage.Home;
            else if (sender == NavProfiles) Hub.CurrentPage = HubPage.GameProfiles;
            else if (sender == NavHeadset) Hub.CurrentPage = HubPage.Headset;
            else if (sender == NavController) Hub.CurrentPage = HubPage.Controller;
            else if (sender == NavMouse) Hub.CurrentPage = HubPage.Mouse;
            else if (sender == NavSettings) Hub.CurrentPage = HubPage.Settings;
        }

        private void ShowPage(HubPage page)
        {
            if (PageHost == null) return;
            if (!_pageCache.TryGetValue(page, out var control))
            {
                control = page switch
                {
                    HubPage.GameProfiles => new GameProfilesPage(),
                    HubPage.Headset => new HeadsetDspPage(),
                    HubPage.Controller => new ControllerPage(),
                    HubPage.Mouse => new MousePage(),
                    HubPage.Settings => new SettingsPage(),
                    _ => new HomePage()
                };
                control.DataContext = Hub;
                _pageCache[page] = control;
            }
            PageHost.Content = control;

            if (NavHome != null) NavHome.IsChecked = page == HubPage.Home;
            if (NavProfiles != null) NavProfiles.IsChecked = page == HubPage.GameProfiles;
            if (NavHeadset != null) NavHeadset.IsChecked = page == HubPage.Headset;
            if (NavController != null) NavController.IsChecked = page == HubPage.Controller;
            if (NavMouse != null) NavMouse.IsChecked = page == HubPage.Mouse;
            if (NavSettings != null) NavSettings.IsChecked = page == HubPage.Settings;
        }

        private void ApplyDwm()
        {
            try
            {
                nint hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == nint.Zero) return;
                int darkMode = ThemeManager.IsDarkTheme ? 1 : 0;
                Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));
                int cornerPref = WindowState == WindowState.Maximized ? Win32Native.DWMWCP_DONOTROUND : Win32Native.DWMWCP_ROUND;
                Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnWindowShellSizeChanged(object sender, SizeChangedEventArgs e) => UpdateShellClip();

        private void UpdateShellClip()
        {
            if (WindowShell == null || WindowShell.ActualWidth <= 0 || WindowShell.ActualHeight <= 0) return;
            double radius = WindowState == WindowState.Maximized ? 0.0 : 10.0;
            var clip = new RectangleGeometry(new Rect(0, 0, WindowShell.ActualWidth, WindowShell.ActualHeight), radius, radius);
            clip.Freeze();
            WindowShell.Clip = clip;
        }

        private void OnTitleBarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleMaximize();
                e.Handled = true;
                return;
            }
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch (InvalidOperationException) { }
            }
        }

        private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void OnMaximizeClick(object sender, RoutedEventArgs e) => ToggleMaximize();
        private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

        private void ToggleMaximize()
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            if (WindowShell != null)
            {
                WindowShell.CornerRadius = WindowState == WindowState.Maximized ? new CornerRadius(0) : new CornerRadius(10);
            }
            UpdateShellClip();
        }

        public void BringToFront()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            nint hwnd = new WindowInteropHelper(this).Handle;
            Win32Native.SetForegroundWindow(hwnd);
        }
    }
}
