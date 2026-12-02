using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Localization;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.ViewModels;

namespace QuickAudioSwitcher.Views
{
    public partial class SettingsWindow : Window
    {
        public SettingsViewModel ViewModel { get; }

        public event Action? PreviewProSurfacesRequested;
        public event Action? ReplayOnboardingRequested;

        public bool HideInsteadOfClose { get; set; }
        private bool _forceClosing;

        public void ForceClose()
        {
            _forceClosing = true;
            Close();
        }

        public SettingsWindow(SettingsViewModel viewModel, ILicenseService? licenseService = null)
        {
            ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            DataContext = viewModel;

            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();

            ViewModel.RequestClose += (s, e) => Close();
            ViewModel.RequestPaywall += (s, e) =>
            {
                var paywall = new PaywallWindow(licenseService);
                paywall.Owner = this;
                // The paywall buys and restores by itself (and shows the result); nothing more to do here.
                paywall.ShowDialog();
            };

            Loaded += (s, e) =>
            {
                QuickAudioSwitcher.Services.ThemeManager.ApplyTheme(ViewModel.GeneralTab.Theme, this);
                SyncTabButtons(ViewModel.CurrentTab, animate: false);
            };

            Closed += (s, e) =>
            {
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
            : this(new SettingsViewModel(settingsManager, deviceService, profileManager, ruleEngine, null, licenseService, hotkeyService), licenseService)
        {
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            ApplyDwmBackdrop();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            // H-16b: ForceClose (app exit) must NEVER block on an unsaved-changes modal dialog.
            if (_forceClosing)
            {
                base.OnClosing(e);
                return;
            }

            if (ViewModel.HasChanges)
            {
                var result = AppDialog.Show(
                    Loc.Get("SettingsWin_UnsavedPrompt"),
                    Loc.Get("SettingsWin_UnsavedTitle"),
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes)
                {
                    ViewModel.SaveAndApplySettings();
                }
                else if (result == MessageBoxResult.Cancel)
                {
                    e.Cancel = true;
                    return;
                }
                else
                {
                    ViewModel.DiscardChanges();
                }
            }
            if (HideInsteadOfClose && !_forceClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnClosing(e);
        }

        private void ApplyDwmBackdrop()
        {
            try
            {
                nint hwnd = new WindowInteropHelper(this).Handle;
                int build = Environment.OSVersion.Version.Build;

                // 1. DWMWA_USE_IMMERSIVE_DARK_MODE = 20
                bool isDark = QuickAudioSwitcher.Services.ThemeManager.IsDarkTheme;
                int darkMode = isDark ? 1 : 0;
                Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

                // 2. DWMWA_WINDOW_CORNER_PREFERENCE = 33 (DWMWCP_ROUND = 2)
                int cornerPref = Win32Native.DWMWCP_ROUND;
                Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

                if (build >= 22000)
                {
                    // Transparent composition target background for Mica
                    if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
                    {
                        target.BackgroundColor = Colors.Transparent;
                    }

                    // 3. DWMWA_SYSTEMBACKDROP_TYPE = 38 (DWMSBT_MAINWINDOW = 2)
                    int backdropType = Win32Native.DWMSBT_MAINWINDOW;
                    Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdropType, sizeof(int));
                }
                else
                {
                    // Windows 10 clean solid fallback
                    Background = (Brush)FindResource("ThemeWindowBackground");
                }
            }
            catch (System.Exception swallowedEx1) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx1); }
        }

        public void SelectTab(SettingsTab tab)
        {
            ViewModel.CurrentTab = tab;
            SyncTabButtons(tab, animate: IsVisible);
        }

        private void OnNavTabChanged(object sender, RoutedEventArgs e)
        {
            if (ViewModel == null) return;

            if (sender == NavGeneral) ViewModel.CurrentTab = SettingsTab.General;
            else if (sender == NavHotkeys) ViewModel.CurrentTab = SettingsTab.Hotkeys;
            else if (sender == NavDevices) ViewModel.CurrentTab = SettingsTab.Devices;
            else if (sender == NavProfilesAndRules) ViewModel.CurrentTab = SettingsTab.ProfilesAndRules;
            else if (sender == NavIntegrations) ViewModel.CurrentTab = SettingsTab.Integrations;

            SyncTabButtons(ViewModel.CurrentTab, animate: true);
        }

        private void SyncTabButtons(SettingsTab tab, bool animate = true)
        {
            if (NavGeneral == null || NavHotkeys == null || NavDevices == null || NavProfilesAndRules == null || NavIntegrations == null)
            {
                return;
            }

            NavGeneral.IsChecked = tab == SettingsTab.General;
            NavHotkeys.IsChecked = tab == SettingsTab.Hotkeys;
            NavDevices.IsChecked = tab == SettingsTab.Devices;
            NavProfilesAndRules.IsChecked = tab == SettingsTab.ProfilesAndRules;
            NavIntegrations.IsChecked = tab == SettingsTab.Integrations;

            if (PanelGeneral != null) PanelGeneral.Visibility = tab == SettingsTab.General ? Visibility.Visible : Visibility.Collapsed;
            if (PanelHotkeys != null) PanelHotkeys.Visibility = tab == SettingsTab.Hotkeys ? Visibility.Visible : Visibility.Collapsed;
            if (PanelDevices != null) PanelDevices.Visibility = tab == SettingsTab.Devices ? Visibility.Visible : Visibility.Collapsed;
            if (PanelProfilesAndRules != null) PanelProfilesAndRules.Visibility = tab == SettingsTab.ProfilesAndRules ? Visibility.Visible : Visibility.Collapsed;
            if (PanelIntegrations != null) PanelIntegrations.Visibility = tab == SettingsTab.Integrations ? Visibility.Visible : Visibility.Collapsed;

            UIElement? activePanel = tab switch
            {
                SettingsTab.General => PanelGeneral,
                SettingsTab.Hotkeys => PanelHotkeys,
                SettingsTab.Devices => PanelDevices,
                SettingsTab.ProfilesAndRules => PanelProfilesAndRules,
                SettingsTab.Integrations => PanelIntegrations,
                _ => PanelGeneral
            };

            if (animate && activePanel != null && SystemParameters.ClientAreaAnimation)
            {
                var tr = new TranslateTransform(0, 8);
                activePanel.RenderTransform = tr;
                var dur = TimeSpan.FromMilliseconds(130);
                var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
                activePanel.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease });
                tr.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(8.0, 0.0, dur) { EasingFunction = ease });
            }

            if (tab == SettingsTab.Devices)
            {
                // Run WASAPI device refresh at Background priority so tab transition renders immediately without stutter
                Dispatcher.BeginInvoke(() => ViewModel?.DevicesTab?.RefreshDevices(), System.Windows.Threading.DispatcherPriority.Background);
            }
        }

        private void OnPreviewProSurfacesClick(object sender, RoutedEventArgs e) => PreviewProSurfacesRequested?.Invoke();

        private void OnReplayOnboardingClick(object sender, RoutedEventArgs e) => ReplayOnboardingRequested?.Invoke();

        public void BringToFront()
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
            Activate();
            nint hwnd = new WindowInteropHelper(this).Handle;
            Win32Native.SetForegroundWindow(hwnd);
        }
    }
}
