using QuickAudioSwitcher.Services;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.DualOutput;
using QuickAudioSwitcher.ViewModels;

namespace QuickAudioSwitcher.Views
{
    public partial class SettingsWindow : Window
    {
        public SettingsViewModel ViewModel { get; }

        public event Action? ReplayOnboardingRequested;
        public event Action? ReplayTourRequested;

        public bool HideInsteadOfClose { get; set; }
        private bool _forceClosing;
        private readonly SettingsSearchIndex _searchIndex = SettingsSearchIndex.CreateDefault();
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
        }

        public void AttachAudioDoctor(IAudioDoctorService? audioDoctor)
        {
            ViewModel.AttachAudioDoctor(audioDoctor);
        }

        public void AttachDualOutput(IDualOutputEngine? engine)
        {
            ViewModel.AttachDualOutput(engine);
        }

        private void OnDualOutputSwapBtClick(object sender, RoutedEventArgs e)
        {
            ViewModel.DualOutput.ApplySwapToBluetoothPrimary();
        }

        private void OnDualOutputRefreshClick(object sender, RoutedEventArgs e)
        {
            ViewModel.DualOutput.RefreshDevices();
        }

        public SettingsWindow(SettingsViewModel viewModel, ILicenseService? licenseService = null)
        {
            ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            DataContext = viewModel;

            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();
            PreviewKeyDown += OnWindowPreviewKeyDown;

            _themeChangedHandler = (_, _) =>
            {
                if (Dispatcher.CheckAccess())
                {
                    ApplyDwmBackdrop();
                }
                else
                {
                    Dispatcher.BeginInvoke(ApplyDwmBackdrop);
                }
            };
            QuickAudioSwitcher.Services.ThemeManager.ThemeChanged += _themeChangedHandler;

            ViewModel.RequestClose += (s, e) => Close();
            ViewModel.RequestPaywall += (s, e) =>
            {
                var paywall = new PaywallWindow(licenseService);
                paywall.Owner = this;
                paywall.ShowDialog();
            };

            StateChanged += (s, e) =>
            {
                UpdateWindowChromeState();
                ApplyDwmBackdrop();
            };

            Loaded += (s, e) =>
            {
                QuickAudioSwitcher.Services.ThemeManager.ApplyTheme(ViewModel.GeneralTab.Theme, this);
                QuickAudioSwitcher.Services.ThemeManager.ApplyLiquidGlassStyle(ViewModel.GeneralTab.LiquidGlassStyle, this);
                UpdateWindowChromeState();
                ApplyDwmBackdrop();
                SyncTabButtons(ViewModel.CurrentTab, animate: false);
            };

            Closed += (s, e) =>
            {
                QuickAudioSwitcher.Services.ThemeManager.ThemeChanged -= _themeChangedHandler;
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
            // Instant-Apply: silently flush any debounced changes without blocking dialogs
            ViewModel.FlushPendingChanges();

            if (_forceClosing)
            {
                base.OnClosing(e);
                return;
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
                if (hwnd == nint.Zero)
                {
                    return;
                }

                int build = Environment.OSVersion.Version.Build;
                bool isDark = QuickAudioSwitcher.Services.ThemeManager.IsDarkTheme;
                bool reduceTransparency = WindowBackdropHelper.ShouldReduceTransparency();

                Background = Brushes.Transparent;

                int darkMode = isDark ? 1 : 0;
                Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

                int cornerPref = WindowState == WindowState.Maximized
                    ? Win32Native.DWMWCP_DONOTROUND
                    : Win32Native.DWMWCP_ROUND;
                Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

                if (build >= 22621)
                {
                    if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
                    {
                        target.BackgroundColor = Colors.Transparent;
                    }

                    int backdropType = reduceTransparency
                        ? Win32Native.DWMSBT_NONE
                        : Win32Native.DWMSBT_TRANSIENTWINDOW; // Desktop Acrylic (3)
                    Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdropType, sizeof(int));
                }
                else
                {
                    double cornerRadius = WindowState == WindowState.Maximized ? 0.0 : 8.0;
                    WindowBackdropHelper.ApplyGlassBackdrop(
                        this,
                        !reduceTransparency,
                        cornerRadiusDip: cornerRadius,
                        abgrTintColor: WindowBackdropHelper.GetLiquidGlassAcrylicTint(
                            isDark,
                            QuickAudioSwitcher.Services.ThemeManager.IsTintedLiquidGlass));
                }
            }
            catch (System.Exception swallowedEx1)
            {
                QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx1);
            }
        }

        private void UpdateWindowChromeState()
        {
            if (WindowShell == null)
            {
                return;
            }

            if (WindowState == WindowState.Maximized)
            {
                WindowShell.CornerRadius = new CornerRadius(0);
                WindowShell.Margin = new Thickness(7);
            }
            else
            {
                WindowShell.CornerRadius = new CornerRadius(8);
                WindowShell.Margin = new Thickness(0);
            }

            UpdateWindowShellClip();
        }

        private void OnWindowShellSizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateWindowShellClip();
        }

        private void UpdateWindowShellClip()
        {
            if (WindowShell == null || WindowShell.ActualWidth <= 0 || WindowShell.ActualHeight <= 0)
            {
                return;
            }

            double radius = WindowState == WindowState.Maximized ? 0.0 : 8.0;
            var clip = new RectangleGeometry(new Rect(0, 0, WindowShell.ActualWidth, WindowShell.ActualHeight), radius, radius);
            clip.Freeze();
            WindowShell.Clip = clip;
        }

        private void OnTitleBarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleMaximizeRestore();
                e.Handled = true;
                return;
            }

            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try
                {
                    DragMove();
                }
                catch (InvalidOperationException)
                {
                    // DragMove can throw if mouse button was released before dispatch
                }
            }
        }

        private void OnTrafficCloseClick(object sender, RoutedEventArgs e) => Close();

        private void OnTrafficMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void OnTrafficMaximizeClick(object sender, RoutedEventArgs e) => ToggleMaximizeRestore();

        private void ToggleMaximizeRestore()
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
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
            else if (sender == NavSoundHeadphones) ViewModel.CurrentTab = SettingsTab.SoundHeadphones;
            else if (sender == NavAudioRouting) ViewModel.CurrentTab = SettingsTab.AudioRouting;
            else if (sender == NavAutomation) ViewModel.CurrentTab = SettingsTab.Automation;
            else if (sender == NavHotkeys) ViewModel.CurrentTab = SettingsTab.Hotkeys;

            SyncTabButtons(ViewModel.CurrentTab, animate: true);
        }

        private void SyncTabButtons(SettingsTab tab, bool animate = true)
        {
            if (NavGeneral == null || NavSoundHeadphones == null || NavAudioRouting == null || NavAutomation == null || NavHotkeys == null)
            {
                return;
            }

            NavGeneral.IsChecked = tab == SettingsTab.General;
            NavSoundHeadphones.IsChecked = tab == SettingsTab.SoundHeadphones;
            NavAudioRouting.IsChecked = tab == SettingsTab.AudioRouting;
            NavAutomation.IsChecked = tab == SettingsTab.Automation;
            NavHotkeys.IsChecked = tab == SettingsTab.Hotkeys;

            if (PanelGeneral != null) PanelGeneral.Visibility = tab == SettingsTab.General ? Visibility.Visible : Visibility.Collapsed;
            if (PanelSoundHeadphones != null) PanelSoundHeadphones.Visibility = tab == SettingsTab.SoundHeadphones ? Visibility.Visible : Visibility.Collapsed;
            if (PanelAudioRouting != null) PanelAudioRouting.Visibility = tab == SettingsTab.AudioRouting ? Visibility.Visible : Visibility.Collapsed;
            if (PanelAutomation != null) PanelAutomation.Visibility = tab == SettingsTab.Automation ? Visibility.Visible : Visibility.Collapsed;
            if (PanelHotkeys != null) PanelHotkeys.Visibility = tab == SettingsTab.Hotkeys ? Visibility.Visible : Visibility.Collapsed;

            UIElement? activePanel = tab switch
            {
                SettingsTab.General => PanelGeneral,
                SettingsTab.SoundHeadphones => PanelSoundHeadphones,
                SettingsTab.AudioRouting => PanelAudioRouting,
                SettingsTab.Automation => PanelAutomation,
                SettingsTab.Hotkeys => PanelHotkeys,
                _ => PanelGeneral
            };

            if (animate && activePanel != null && !WindowBackdropHelper.ShouldReduceMotion(ViewModel?.GeneralSettings))
            {
                var tr = new TranslateTransform(0, 6);
                activePanel.RenderTransform = tr;
                var dur = TimeSpan.FromMilliseconds(130);
                var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
                activePanel.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease });
                tr.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(6.0, 0.0, dur) { EasingFunction = ease });
            }

            if (tab == SettingsTab.SoundHeadphones)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    ViewModel?.SoundLabTab?.RefreshFallbackMics();
                    ViewModel?.SoundLabTab?.RefreshPreferredOutputDevices();
                }, System.Windows.Threading.DispatcherPriority.Background);
            }
            else if (tab == SettingsTab.AudioRouting)
            {
                Dispatcher.BeginInvoke(() => ViewModel?.DevicesTab?.RefreshDevices(), System.Windows.Threading.DispatcherPriority.Background);
            }
            else if (tab == SettingsTab.Automation)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    ViewModel?.SoundLabTab?.RefreshWifiStatus();
                    ViewModel?.SoundLabTab?.RefreshAudioScenes();
                    ViewModel?.SoundLabTab?.RefreshSoundboardPads();
                }, System.Windows.Threading.DispatcherPriority.Background);
            }
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.K && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (SettingsSearchBox != null)
                {
                    SettingsSearchBox.Focus();
                    SettingsSearchBox.SelectAll();
                    e.Handled = true;
                }
            }
        }

        private void OnSettingsSearchTextChanged(object sender, TextChangedEventArgs e)
        {
            if (SettingsSearchBox == null || SettingsSearchResults == null) return;
            var results = _searchIndex.Search(SettingsSearchBox.Text, maxResults: 8);
            SettingsSearchResults.ItemsSource = results;
            SettingsSearchResults.Visibility = results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            SettingsSearchResults.SelectedIndex = -1;
        }

        private void OnSettingsSearchKeyDown(object sender, KeyEventArgs e)
        {
            if (SettingsSearchResults == null) return;
            if (e.Key == Key.Escape)
            {
                SettingsSearchResults.Visibility = Visibility.Collapsed;
                SettingsSearchBox.Text = string.Empty;
                e.Handled = true;
                return;
            }
            if (SettingsSearchResults.Visibility != Visibility.Visible || SettingsSearchResults.Items.Count == 0)
                return;

            if (e.Key == Key.Down)
            {
                SettingsSearchResults.SelectedIndex = 0;
                if (SettingsSearchResults.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem item)
                    item.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                int last = SettingsSearchResults.Items.Count - 1;
                SettingsSearchResults.SelectedIndex = last;
                if (SettingsSearchResults.ItemContainerGenerator.ContainerFromIndex(last) is ListBoxItem item)
                    item.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                if (SettingsSearchResults.Items[0] is SearchableSettingEntry entry)
                {
                    JumpToSearchResult(entry);
                    e.Handled = true;
                }
            }
        }

        private void OnSettingsSearchResultsKeyDown(object sender, KeyEventArgs e)
        {
            if (SettingsSearchResults == null) return;
            if (e.Key == Key.Escape)
            {
                SettingsSearchResults.Visibility = Visibility.Collapsed;
                SettingsSearchBox?.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && SettingsSearchResults.SelectedItem is SearchableSettingEntry entry)
            {
                JumpToSearchResult(entry);
                e.Handled = true;
            }
        }

        private void OnSettingsSearchResultSelected(object sender, SelectionChangedEventArgs e)
        {
            // Wait for Enter on keyboard navigation; only auto-jump on direct mouse selection
            if (Keyboard.FocusedElement is ListBoxItem && Mouse.LeftButton != MouseButtonState.Pressed)
                return;
            if (SettingsSearchResults?.SelectedItem is not SearchableSettingEntry entry) return;
            JumpToSearchResult(entry);
        }

        private void JumpToSearchResult(SearchableSettingEntry entry)
        {
            if (SettingsSearchResults != null)
            {
                SettingsSearchResults.SelectedItem = null;
                SettingsSearchResults.Visibility = Visibility.Collapsed;
            }

            ViewModel.CurrentTab = entry.PageName switch
            {
                "NavSoundHeadphones" => SettingsTab.SoundHeadphones,
                "NavAudioRouting" => SettingsTab.AudioRouting,
                "NavAutomation" => SettingsTab.Automation,
                "NavHotkeys" => SettingsTab.Hotkeys,
                _ => SettingsTab.General
            };
            SyncTabButtons(ViewModel.CurrentTab, animate: true);

            if (!string.IsNullOrWhiteSpace(entry.TargetElementName))
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (FindName(entry.TargetElementName) is FrameworkElement target)
                    {
                        ExpandAncestorExpanders(target);
                        target.BringIntoView();
                        target.Focus();
                        PulseTargetHighlight(target);
                    }
                }, System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }

        private void PulseTargetHighlight(FrameworkElement target)
        {
            if (WindowBackdropHelper.ShouldReduceMotion(ViewModel?.GeneralSettings))
                return;

            try
            {
                FrameworkElement host = target;
                DependencyObject? cur = target;
                while (cur != null)
                {
                    if (cur is Grid g && g.Style == FindResource("MacInsetRow") as Style)
                    {
                        host = g;
                        break;
                    }
                    cur = LogicalTreeHelper.GetParent(cur) ?? VisualTreeHelper.GetParent(cur);
                }

                var accent = TryFindResource("MacGlassAccentBrush") as SolidColorBrush;
                Color baseColor = accent?.Color ?? Color.FromRgb(10, 132, 255);
                var pulseBrush = new SolidColorBrush(Color.FromArgb(72, baseColor.R, baseColor.G, baseColor.B));
                var anim = new System.Windows.Media.Animation.DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(900))
                {
                    EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
                };

                if (host is Panel panel)
                {
                    var prevBg = panel.Background;
                    panel.Background = pulseBrush;
                    anim.Completed += (_, _) => panel.Background = prevBg;
                    pulseBrush.BeginAnimation(Brush.OpacityProperty, anim);
                }
                else
                {
                    host.BeginAnimation(OpacityProperty,
                        new System.Windows.Media.Animation.DoubleAnimation(0.55, 1.0, TimeSpan.FromMilliseconds(450)));
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private static void ExpandAncestorExpanders(DependencyObject element)
        {
            DependencyObject? current = element;
            while (current != null)
            {
                if (current is Expander expander && !expander.IsExpanded)
                {
                    expander.IsExpanded = true;
                }
                current = LogicalTreeHelper.GetParent(current) ?? VisualTreeHelper.GetParent(current);
            }
        }

        private void OnReplayOnboardingClick(object sender, RoutedEventArgs e) => ReplayOnboardingRequested?.Invoke();

        private void OnReplayTourClick(object sender, RoutedEventArgs e) => ReplayTourRequested?.Invoke();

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
