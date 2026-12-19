using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using QuickAudioSwitcher.Core;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;

namespace QuickAudioSwitcher.Views
{
    public partial class SupportStudioWindow : Window
    {
        private readonly ILicenseService? _licenseService;
        private readonly IStoreReviewService? _storeReviewService;

        public event EventHandler? UpgradeRequested;

        public SupportStudioWindow(
            ILicenseService? licenseService = null,
            IStoreReviewService? storeReviewService = null)
        {
            _licenseService = licenseService;
            _storeReviewService = storeReviewService;

            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();

            if (_licenseService?.IsPro == true)
            {
                BtnUpgradePro.Visibility = Visibility.Collapsed;
            }

            Loaded += (_, _) => ApplyBackdrop();
            SizeChanged += (_, _) => ApplyBackdrop();
            ThemeManager.ThemeChanged += OnThemeChanged;
            Closed += (_, _) => ThemeManager.ThemeChanged -= OnThemeChanged;
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            };
        }

        private void OnThemeChanged(object? sender, bool isDark)
        {
            Dispatcher.BeginInvoke(ApplyBackdrop);
        }

        private void ApplyBackdrop()
        {
            if (!IsLoaded) return;

            bool enableBlur = !WindowBackdropHelper.ShouldReduceTransparency();
            WindowBackdropHelper.ApplyGlassBackdrop(
                this,
                enableBlur,
                cornerRadiusDip: 18.0,
                abgrTintColor: WindowBackdropHelper.GetLiquidGlassAcrylicTint(
                    ThemeManager.IsDarkTheme,
                    ThemeManager.IsTintedLiquidGlass));
        }

        private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();

        private void OnRateStoreClicked(object sender, RoutedEventArgs e)
        {
            if (_storeReviewService != null)
            {
                _storeReviewService.OpenStoreReviewPage();
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(StoreConstants.ReviewUri) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                try
                {
                    Process.Start(new ProcessStartInfo(StoreConstants.StoreWebUrl) { UseShellExecute = true });
                }
                catch (Exception ex2)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex2);
                }
            }
        }

        private void OnUpgradeProClicked(object sender, RoutedEventArgs e)
        {
            if (_licenseService?.IsPro == true)
            {
                Close();
                return;
            }

            if (UpgradeRequested != null)
            {
                UpgradeRequested.Invoke(this, EventArgs.Empty);
                Close();
                return;
            }

            try
            {
                var parentOwner = Owner is { IsVisible: true } ? Owner : null;
                Close();
                var paywall = new PaywallWindow(_licenseService);
                if (parentOwner != null)
                {
                    paywall.Owner = parentOwner;
                }
                paywall.ShowDialog();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnDragWindow(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;

            var dep = e.OriginalSource as DependencyObject;
            while (dep != null)
            {
                if (dep is System.Windows.Controls.Primitives.ButtonBase)
                    return;
                dep = dep is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(dep)
                    : LogicalTreeHelper.GetParent(dep);
            }

            try { DragMove(); } catch { }
        }
    }
}
