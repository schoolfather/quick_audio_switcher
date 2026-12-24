using QuickAudioSwitcher.Localization;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;

namespace QuickAudioSwitcher.Views
{
    public partial class PaywallWindow : Window
    {
        public event EventHandler? TrialRequested;
        public event EventHandler? PurchaseRequested;
        public event EventHandler? RestoreRequested;

        private readonly ILicenseService? _licenseService;

        public PaywallWindow(ILicenseService? licenseService = null)
        {
            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();
            _licenseService = licenseService;
            ApplySafeInitialPriceLabel();
            UpdateTrialUi();
            Loaded += async (_, _) =>
            {
                ApplyBackdrop();
                try
                {
                    await LoadStorePriceAsync();
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogError("[Paywall] Loaded price refresh failed", ex);
                }
            };
            SizeChanged += (_, _) => ApplyBackdrop();
            ThemeManager.ThemeChanged += OnThemeChanged;
            Closed += (_, _) => ThemeManager.ThemeChanged -= OnThemeChanged;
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
                cornerRadiusDip: 20.0,
                abgrTintColor: WindowBackdropHelper.GetLiquidGlassAcrylicTint(
                    ThemeManager.IsDarkTheme,
                    ThemeManager.IsTintedLiquidGlass));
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

            try { DragMove(); }
            catch (InvalidOperationException ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private static string GetLocOrFallback(string key, string fallback)
        {
            string value = Loc.Get(key);
            return string.Equals(value, key, StringComparison.Ordinal) ? fallback : value;
        }

        private static string FormatLocOrFallback(string key, string fallbackFormat, params object[] args)
        {
            string template = Loc.Get(key);
            if (string.Equals(template, key, StringComparison.Ordinal))
            {
                return string.Format(Loc.Instance.Culture, fallbackFormat, args);
            }
            return Loc.Format(key, args);
        }

        private const string PortableUpgradeUrl = "https://apps.microsoft.com/detail/9PC7TTDCCN2V?cid=portable-upgrade";

        private static bool IsPortableMode => !StoreLicenseService.IsRunningPackaged();

        private void ApplySafeInitialPriceLabel()
        {
            if (IsPortableMode)
            {
                TxtPrice.Text = GetLocOrFallback("Paywall_PortableBadge", "Microsoft Store");
                TxtPrice.FontSize = 13.5;
                TxtPrice.FontWeight = FontWeights.SemiBold;
                TxtPrice.SetResourceReference(TextBlock.ForegroundProperty, "MacTextSecondaryBrush");
                TxtBuyButton.Text = GetLocOrFallback("Paywall_PortableUpgradeBtn", "Get Pro on Microsoft Store");
                return;
            }

            TxtPrice.Text = GetLocOrFallback("Paywall_PriceLoading", "Loading price...");
            TxtPrice.FontSize = 13.5;
            TxtPrice.FontWeight = FontWeights.SemiBold;
            TxtPrice.SetResourceReference(TextBlock.ForegroundProperty, "MacTextSecondaryBrush");
            TxtBuyButton.Text = GetLocOrFallback("Pro_UnlockButton", "Unlock Pro");
        }

        private void UpdateTrialUi()
        {
            if (IsPortableMode)
            {
                TrialStatusBanner.Visibility = Visibility.Collapsed;
                BtnStartTrial.Visibility = Visibility.Collapsed;
                return;
            }

            if (_licenseService == null)
            {
                TrialStatusBanner.Visibility = Visibility.Collapsed;
                return;
            }

            if (_licenseService.IsTrialActive)
            {
                int days = Math.Max(1, _licenseService.TrialDaysRemaining);
                string daysText = FormatLocOrFallback("Paywall_TrialDaysLeft", "{0} days left in trial", days);
                TxtTrialStatus.Text = _licenseService.IsReturningBetaTrial
                    ? $"{GetLocOrFallback("Paywall_BetaThankYouTrial", "14-day Pro Thank-You Trial")} · {daysText}"
                    : daysText;
                TrialStatusBanner.Visibility = Visibility.Visible;

                TxtTrialButton.Text = daysText;
                BtnStartTrial.IsEnabled = false;
                BtnStartTrial.Opacity = 0.72;
            }
            else if (_licenseService.IsTrialExpired)
            {
                TrialStatusBanner.Visibility = Visibility.Collapsed;
                TxtTrialButton.Text = GetLocOrFallback("Trial_Expired", "Trial ended");
                BtnStartTrial.IsEnabled = false;
                BtnStartTrial.Opacity = 0.5;
            }
            else
            {
                TrialStatusBanner.Visibility = Visibility.Collapsed;
                TxtTrialButton.Text = GetLocOrFallback("Paywall_015", "Start free trial");
                BtnStartTrial.IsEnabled = true;
                BtnStartTrial.Opacity = 1.0;
            }
        }

        /// <summary>Loads the live, localized price from the Microsoft Store (no hardcoded price strings).</summary>
        private async System.Threading.Tasks.Task LoadStorePriceAsync()
        {
            if (IsPortableMode || _licenseService is not StoreLicenseService store) return;
            try
            {
                string? price = await store.GetProFormattedPriceAsync();
                if (!string.IsNullOrWhiteSpace(price))
                {
                    TxtPrice.Text = price;
                    TxtPrice.FontSize = 22;
                    TxtPrice.FontWeight = FontWeights.Bold;
                    TxtPrice.SetResourceReference(TextBlock.ForegroundProperty, "MacTextPrimaryBrush");
                    TxtBuyButton.Text = $"{GetLocOrFallback("Pro_UnlockButton", "Unlock Pro")} · {price}";
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Paywall] Failed to load Store price", ex);
            }
        }

        private void OnCloseClicked(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void OnStartTrialClicked(object sender, RoutedEventArgs e)
        {
            if (_licenseService != null && !_licenseService.IsTrialStarted)
            {
                bool ok = _licenseService.StartTrial();
                if (ok)
                {
                    TrialRequested?.Invoke(this, EventArgs.Empty);
                    AppDialog.Show(
                        Loc.Get("Trial_StartedMessage"),
                        Loc.Get("Trial_StartedTitle"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    Close();
                    return;
                }
            }

            TrialRequested?.Invoke(this, EventArgs.Empty);
        }

        private bool _isPurchasing;

        private async void OnPurchaseClicked(object sender, RoutedEventArgs e)
        {
            if (_isPurchasing) return;
            _isPurchasing = true;

            var clickedBtn = sender as Button;
            if (clickedBtn != null) clickedBtn.IsEnabled = false;

            try
            {
                PurchaseRequested?.Invoke(this, EventArgs.Empty);
                if (IsPortableMode)
                {
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(PortableUpgradeUrl)
                        {
                            UseShellExecute = true
                        });
                    }
                    catch (Exception openEx)
                    {
                        DiagnosticLogger.Instance.LogError("[Paywall] Failed to open portable upgrade Store URL", openEx);
                    }
                    return;
                }

                if (_licenseService != null)
                {
                    if (_licenseService is StoreLicenseService store)
                    {
                        store.SetWindowHandle(StoreWindowInterop.GetHandle(this));
                    }
                    var res = await _licenseService.PurchaseProAsync();
                    if (res.IsSuccess)
                    {
                        AppDialog.Show(
                            Loc.Get("Pro_PurchaseSuccess"),
                            Loc.Get("Pro_UpgradeTitle"),
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                        Close();
                    }
                    else if (res.Status == PurchaseStatus.NotAvailable)
                    {
                        AppDialog.Show(
                            Loc.Get("Pro_NotYetAvailable"),
                            Loc.Get("Pro_Title"),
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                    }
                    else if (res.Status != PurchaseStatus.NotPurchased)
                    {
                        AppDialog.Show(
                            Loc.Format("Pro_PurchaseFailed", res.ErrorMessage ?? res.Status.ToString()),
                            Loc.Get("Pro_PurchaseFailedTitle"),
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                }
                else
                {
                    AppDialog.Show(
                        Loc.Get("Pro_StoreUnavailable"),
                        Loc.Get("Pro_Title"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Paywall] OnPurchaseClicked failed", ex);
            }
            finally
            {
                _isPurchasing = false;
                if (clickedBtn != null) clickedBtn.IsEnabled = true;
            }
        }

        private async void OnRestorePurchasesClicked(object sender, RoutedEventArgs e)
        {
            try
            {
                RestoreRequested?.Invoke(this, EventArgs.Empty);
                if (IsPortableMode)
                {
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(PortableUpgradeUrl)
                        {
                            UseShellExecute = true
                        });
                    }
                    catch (Exception openEx)
                    {
                        DiagnosticLogger.Instance.LogError("[Paywall] Failed to open portable restore Store URL", openEx);
                    }
                    return;
                }

                if (_licenseService != null)
                {
                    bool ok = await _licenseService.RestorePurchasesAsync();
                    if (ok && _licenseService.IsPro)
                    {
                        AppDialog.Show(
                            Loc.Get("Pro_RestoreSuccess"),
                            Loc.Get("Pro_RestoreTitle"),
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                        Close();
                    }
                    else
                    {
                        AppDialog.Show(
                            Loc.Get("Pro_RestoreNotFound"),
                            Loc.Get("Pro_RestoreTitle"),
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                    }
                }
                else
                {
                    AppDialog.Show(
                        Loc.Get("Pro_StoreUnavailable"),
                        Loc.Get("Pro_RestoreTitle"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Paywall] OnRestorePurchasesClicked failed", ex);
            }
        }
    }
}
