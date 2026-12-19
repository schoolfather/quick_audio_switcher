using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Services.Store;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Services
{
    /// <summary>
    /// Production implementation of ILicenseService using Microsoft Store Commerce API (Windows.Services.Store).
    /// Supports Durable In-App Purchase (qas_pro_lifetime), versioned v5.4.0.0 Pro trials (14-day returning Beta
    /// Thank-You Trial / 7-day new install Trial), offline license caching, and Desktop Bridge window initialization.
    /// </summary>
    public class StoreLicenseService : ILicenseService
    {
        /// <summary>
        /// Product ID (InAppOfferToken) defined in Partner Center. This is NOT the Store ID that
        /// RequestPurchaseAsync needs; the Store ID is resolved at runtime via GetAssociatedStoreProductsAsync.
        /// </summary>
        public const string ProAddOnProductId = "qas_pro_lifetime";

        /// <summary>Official Free+Pro transition flag (v5.4.0.0+): false by default.</summary>
        public const bool DefaultOpenBetaAllFree = false;

        /// <summary>Legacy trial length constant preserved for compatibility.</summary>
        public const int TrialLengthDays = 3;

        /// <summary>v5.4.0.0 trial length for brand-new installs (days).</summary>
        public const int V540NewInstallTrialDays = FreeProProgram.NewInstallTrialDays;

        /// <summary>v5.4.0.0 Thank-You trial length for returning Beta users (days).</summary>
        public const int V540ReturningBetaTrialDays = FreeProProgram.ReturningBetaTrialDays;

        private readonly bool _openBetaAllFree;
        private StoreContext? _storeContext;
        private StoreProduct? _proProduct;
        private LicenseStatus _currentStatus = LicenseStatus.Free;
        private readonly object _lock = new();
        private IntPtr _windowHandle = IntPtr.Zero;
        private bool _isInitialized = false;
        private readonly SettingsManager? _settingsManager;

        private bool _isTrialStarted;
        private DateTime? _trialStartDateUtc;
        private int _trialDurationDays = V540NewInstallTrialDays;
        private bool _isReturningBetaTrial;
        private DateTime? _freeProEndsUtc;
        private readonly Dictionary<string, int> _freeUsesUsed = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Legacy free Pro programme end date (retained for migration/info; never locks out v5.4.0.0 trials).</summary>
        public DateTime? FreeProEndsUtc { get { lock (_lock) return _freeProEndsUtc; } }

        private DateTime TrialEndUtc => FreeProProgram.V540TrialEnd(_trialStartDateUtc!.Value, _trialDurationDays);

        public event EventHandler<LicenseStatus>? LicenseChanged;

        public LicenseStatus CurrentStatus
        {
            get
            {
                lock (_lock)
                {
                    return _currentStatus;
                }
            }
        }

        public bool IsOpenBetaFree => _openBetaAllFree;

        public bool IsReturningBetaTrial
        {
            get
            {
                lock (_lock)
                {
                    return _isReturningBetaTrial;
                }
            }
        }

        public int TrialDaysRemaining => DaysRemainingInTrial;

        public bool IsPro
        {
            get
            {
                if (_openBetaAllFree) return true;
                lock (_lock)
                {
                    if (_currentStatus == LicenseStatus.ProLifetime) return true;
                    if (_currentStatus == LicenseStatus.TrialActive)
                    {
                        return IsTrialActive;
                    }
                    return false;
                }
            }
        }

        public bool IsTrialStarted
        {
            get
            {
                lock (_lock)
                {
                    return _isTrialStarted;
                }
            }
        }

        public bool IsTrialActive
        {
            get
            {
                lock (_lock)
                {
                    if (!_isTrialStarted || !_trialStartDateUtc.HasValue) return false;
                    return FreeProProgram.IsV540TrialActive(_trialStartDateUtc.Value, _trialDurationDays, DateTime.UtcNow);
                }
            }
        }

        public bool IsTrialExpired
        {
            get
            {
                lock (_lock)
                {
                    if (!_isTrialStarted || !_trialStartDateUtc.HasValue) return false;
                    return !FreeProProgram.IsV540TrialActive(_trialStartDateUtc.Value, _trialDurationDays, DateTime.UtcNow);
                }
            }
        }

        public int DaysRemainingInTrial
        {
            get
            {
                lock (_lock)
                {
                    if (!_isTrialStarted || !_trialStartDateUtc.HasValue) return 0;
                    return FreeProProgram.GetV540TrialDaysRemaining(_trialStartDateUtc.Value, _trialDurationDays, DateTime.UtcNow);
                }
            }
        }

        public bool HasFeatureAccess(ProFeature feature) => IsPro;

        public StoreLicenseService(IntPtr windowHandle = default, SettingsManager? settingsManager = null, bool openBetaAllFree = DefaultOpenBetaAllFree)
        {
            _windowHandle = windowHandle;
            _settingsManager = settingsManager;
            _openBetaAllFree = openBetaAllFree;

            try
            {
                LoadFreeProEnd();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[StoreLicenseService] Error loading the free Pro end date", ex);
            }

            try
            {
                var settings = _settingsManager?.CurrentSettings;
                var license = settings?.License;

                // v5.4.0.0 versioned trial: persisted in both settings.json and LocalSettings (when packaged).
                // Earliest start timestamp wins so editing/deleting settings.json cannot reset the trial.
                // Never truncated by the legacy 3-day FreeProEndsUtc cutoff.
                DateTime? fromJsonStart = null;
                int fromJsonDays = 0;
                if (license?.V540TrialStartUtcTicks is long jsonTicks && jsonTicks > 0)
                {
                    fromJsonStart = new DateTime(jsonTicks, DateTimeKind.Utc);
                    fromJsonDays = license.V540TrialDays;
                }

                var (fromPkgStart, fromPkgDays) = ReadPackageV540Trial();
                DateTime? earliestStart = Earliest(fromJsonStart, fromPkgStart);

                int resolvedDays;
                bool shouldPersistJson = false;
                bool shouldPersistPkg = false;

                if (earliestStart.HasValue)
                {
                    resolvedDays = Math.Max(fromJsonDays, fromPkgDays);
                    if (resolvedDays <= 0)
                    {
                        resolvedDays = FreeProProgram.GetV540TrialDays(settings);
                    }

                    if (fromPkgStart != earliestStart || fromPkgDays != resolvedDays)
                        shouldPersistPkg = true;
                    if (fromJsonStart != earliestStart || fromJsonDays != resolvedDays)
                        shouldPersistJson = true;
                }
                else
                {
                    // First launch of v5.4.0.0: auto-grant 14-day Pro Thank-You Trial for returning Beta users,
                    // or 7-day Pro Trial for brand-new installs.
                    resolvedDays = FreeProProgram.GetV540TrialDays(settings);
                    earliestStart = DateTime.UtcNow;
                    shouldPersistPkg = true;
                    shouldPersistJson = true;
                }

                _isTrialStarted = true;
                _trialStartDateUtc = earliestStart.Value;
                _trialDurationDays = resolvedDays;
                _isReturningBetaTrial = resolvedDays >= FreeProProgram.ReturningBetaTrialDays;

                if (IsTrialActive)
                {
                    _currentStatus = LicenseStatus.TrialActive;
                }
                else
                {
                    _currentStatus = LicenseStatus.Free;
                }

                if (shouldPersistPkg)
                {
                    WritePackageV540Trial(earliestStart.Value, resolvedDays);
                }
                if (shouldPersistJson && license != null && _settingsManager != null)
                {
                    license.V540TrialStartUtcTicks = earliestStart.Value.ToUniversalTime().Ticks;
                    license.V540TrialDays = resolvedDays;
                    license.IsTrialStarted = true;
                    license.TrialStartDateUtc = earliestStart.Value;
                    license.TrialDurationDays = resolvedDays;
                    _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
                }

                // Load persisted soft-Pro per-feature free usage counts.
                if (license?.ProFeatureFreeUsesUsed != null)
                {
                    foreach (var kvp in license.ProFeatureFreeUsesUsed)
                    {
                        if (!string.IsNullOrWhiteSpace(kvp.Key) && kvp.Value > 0)
                        {
                            _freeUsesUsed[kvp.Key] = kvp.Value;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[StoreLicenseService] Error loading v5.4.0.0 trial state", ex);
            }
        }

        private const string PackageV540TrialStartKey = "V540TrialStartUtcTicks";
        private const string PackageV540TrialDaysKey = "V540TrialDays";
        private const string PackageFreeProEndKey = "FreeProEndsUtcTicks";

        /// <summary>
        /// Reads the legacy programme end date from settings.json and the package hive for backward compatibility.
        /// </summary>
        private void LoadFreeProEnd()
        {
            var license = _settingsManager?.CurrentSettings.License;
            DateTime? fromPackage = null;
            if (IsRunningPackaged())
            {
                try
                {
                    var values = global::Windows.Storage.ApplicationData.Current.LocalSettings.Values;
                    if (values.TryGetValue(PackageFreeProEndKey, out var raw) && raw is long ticks && ticks > 0)
                        fromPackage = new DateTime(ticks, DateTimeKind.Utc);
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }

            var end = FreeProProgram.Earliest(license?.FreeProEndsUtc, fromPackage) ?? FreeProProgram.NewCutoff(DateTime.UtcNow);
            _freeProEndsUtc = end;

            if (IsRunningPackaged() && fromPackage != end)
            {
                try { global::Windows.Storage.ApplicationData.Current.LocalSettings.Values[PackageFreeProEndKey] = end.ToUniversalTime().Ticks; }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
            if (license != null && _settingsManager != null && license.FreeProEndsUtc != end)
            {
                license.FreeProEndsUtc = end;
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
            }
        }

        private static DateTime? Earliest(DateTime? a, DateTime? b) =>
            a.HasValue && b.HasValue ? (a.Value <= b.Value ? a : b) : a ?? b;

        private static (DateTime? startUtc, int days) ReadPackageV540Trial()
        {
            if (!IsRunningPackaged()) return (null, 0);
            try
            {
                var values = global::Windows.Storage.ApplicationData.Current.LocalSettings.Values;
                DateTime? startUtc = null;
                int days = 0;

                if (values.TryGetValue(PackageV540TrialStartKey, out var rawTicks) && rawTicks is long ticks && ticks > 0)
                {
                    startUtc = new DateTime(ticks, DateTimeKind.Utc);
                }
                if (values.TryGetValue(PackageV540TrialDaysKey, out var rawDays) && rawDays is int d && d > 0)
                {
                    days = d;
                }
                return (startUtc, days);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[StoreLicenseService] ReadPackageV540Trial failed", ex);
            }
            return (null, 0);
        }

        private static void WritePackageV540Trial(DateTime startUtc, int trialDays)
        {
            if (!IsRunningPackaged()) return;
            try
            {
                var values = global::Windows.Storage.ApplicationData.Current.LocalSettings.Values;
                values[PackageV540TrialStartKey] = startUtc.ToUniversalTime().Ticks;
                values[PackageV540TrialDaysKey] = trialDays;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[StoreLicenseService] WritePackageV540Trial failed", ex);
            }
        }

        public bool StartTrial()
        {
            lock (_lock)
            {
                if (_isTrialStarted) return false;
                var settings = _settingsManager?.CurrentSettings;
                _trialDurationDays = FreeProProgram.GetV540TrialDays(settings);
                _isReturningBetaTrial = _trialDurationDays >= FreeProProgram.ReturningBetaTrialDays;
                _isTrialStarted = true;
                _trialStartDateUtc = DateTime.UtcNow;

                if (_currentStatus != LicenseStatus.ProLifetime)
                {
                    _currentStatus = LicenseStatus.TrialActive;
                }

                WritePackageV540Trial(_trialStartDateUtc.Value, _trialDurationDays);

                if (_settingsManager != null)
                {
                    try
                    {
                        var current = _settingsManager.CurrentSettings;
                        current.License.V540TrialStartUtcTicks = _trialStartDateUtc.Value.ToUniversalTime().Ticks;
                        current.License.V540TrialDays = _trialDurationDays;
                        current.License.IsTrialStarted = true;
                        current.License.TrialStartDateUtc = _trialStartDateUtc;
                        current.License.TrialDurationDays = _trialDurationDays;
                        _ = _settingsManager.SaveSettingsAsync(current);
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogError("[StoreLicenseService] Error saving v5.4.0.0 trial settings", ex);
                    }
                }
            }

            LicenseChanged?.Invoke(this, _currentStatus);
            return true;
        }

        /// <summary>Owner window for the Store purchase dialog (e.g. the Paywall window).</summary>
        public void SetWindowHandle(IntPtr hwnd)
        {
            _windowHandle = hwnd;
        }

        /// <summary>Localized price from the Store (e.g. "$3.99", "89.000 ₫"), or null if unavailable.</summary>
        public async Task<string?> GetProFormattedPriceAsync()
        {
            var product = await ResolveProProductAsync();
            return product?.Price?.FormattedPrice;
        }

        private async Task<StoreProduct?> ResolveProProductAsync()
        {
            if (_proProduct != null) return _proProduct;
            if (_storeContext == null) return null;

            try
            {
                var result = await _storeContext.GetAssociatedStoreProductsAsync(new[] { "Durable" });
                if (result.ExtendedError != null)
                {
                    DiagnosticLogger.Instance.LogError("[StoreLicenseService] GetAssociatedStoreProductsAsync failed", result.ExtendedError);
                }

                foreach (var product in result.Products.Values)
                {
                    if (string.Equals(product.InAppOfferToken, ProAddOnProductId, StringComparison.OrdinalIgnoreCase))
                    {
                        _proProduct = product;
                        return product;
                    }
                }

                DiagnosticLogger.Instance.LogInfo($"[StoreLicenseService] Add-on '{ProAddOnProductId}' not found among {result.Products.Count} durable products.");
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[StoreLicenseService] ResolveProProductAsync error", ex);
            }
            return null;
        }

        public static bool IsRunningPackaged()
        {
            try
            {
                return Package.Current?.Id != null;
            }
            catch (System.Exception swallowedEx1)
            {
                QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx1);
                return false;
            }
        }

        public async Task InitializeAsync()
        {
            if (_isInitialized) return;

            if (!IsRunningPackaged())
            {
                Debug.WriteLine("[StoreLicenseService] Running unpackaged. StoreContext disabled.");
                _isInitialized = true;
                return;
            }

            try
            {
                // Background (non-UI) context: license queries and change notifications only.
                _storeContext = StoreContext.GetDefault();
                _storeContext.OfflineLicensesChanged += OnOfflineLicensesChanged;

                await CheckLicenseAsync();
                _isInitialized = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[StoreLicenseService] Initialization exception: {ex.Message}");
            }
        }

        public async Task<bool> CheckLicenseAsync()
        {
            if (_storeContext == null)
            {
                return IsPro;
            }

            try
            {
                await ResolveProProductAsync();
                StoreAppLicense appLicense = await _storeContext.GetAppLicenseAsync();
                bool hasPro = false;

                if (appLicense.AddOnLicenses != null)
                {
                    foreach (var pair in appLicense.AddOnLicenses)
                    {
                        bool matchesStoreId = _proProduct != null && pair.Key.StartsWith(_proProduct.StoreId, StringComparison.OrdinalIgnoreCase);
                        bool matchesToken = pair.Value != null && string.Equals(pair.Value.InAppOfferToken, ProAddOnProductId, StringComparison.OrdinalIgnoreCase);
                        if (matchesStoreId || matchesToken)
                        {
                            if (pair.Value != null && pair.Value.IsActive)
                            {
                                hasPro = true;
                                break;
                            }
                        }
                    }
                }

                if (hasPro)
                {
                    UpdateStatus(LicenseStatus.ProLifetime);
                }
                else if (IsTrialActive)
                {
                    UpdateStatus(LicenseStatus.TrialActive);
                }
                else
                {
                    UpdateStatus(LicenseStatus.Free);
                }

                return IsPro;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[StoreLicenseService] CheckLicense error: {ex.Message}");
                return IsPro;
            }
        }

        public async Task<PurchaseResult> PurchaseProAsync()
        {
            if (_storeContext == null)
            {
                return PurchaseResult.Failed(PurchaseStatus.ServerError, "StoreContext is not available (Unpackaged execution).");
            }

            try
            {
                var product = await ResolveProProductAsync();
                if (product == null)
                {
                    return PurchaseResult.Failed(PurchaseStatus.NotAvailable, "Pro add-on is not available from the Microsoft Store right now.");
                }

                // Purchase UI must be bound to an owner window in desktop apps.
                var uiContext = StoreWindowInterop.CreateContextForUi(_windowHandle);
                StorePurchaseResult purchaseResult = await uiContext.RequestPurchaseAsync(product.StoreId);
                if (purchaseResult.ExtendedError != null)
                {
                    DiagnosticLogger.Instance.LogError($"[StoreLicenseService] RequestPurchaseAsync status={purchaseResult.Status}", purchaseResult.ExtendedError);
                }

                switch (purchaseResult.Status)
                {
                    case StorePurchaseStatus.Succeeded:
                        UpdateStatus(LicenseStatus.ProLifetime);
                        return PurchaseResult.Success(PurchaseStatus.Succeeded);

                    case StorePurchaseStatus.AlreadyPurchased:
                        UpdateStatus(LicenseStatus.ProLifetime);
                        return PurchaseResult.Success(PurchaseStatus.AlreadyPurchased);

                    case StorePurchaseStatus.NotPurchased:
                        return PurchaseResult.Failed(PurchaseStatus.NotPurchased, "Purchase was cancelled by user.");

                    case StorePurchaseStatus.NetworkError:
                        return PurchaseResult.Failed(PurchaseStatus.NetworkError, "Network error during purchase.");

                    case StorePurchaseStatus.ServerError:
                        return PurchaseResult.Failed(PurchaseStatus.ServerError, "Microsoft Store server error.");

                    default:
                        return PurchaseResult.Failed(PurchaseStatus.UnknownError, purchaseResult.ExtendedError?.Message);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[StoreLicenseService] Purchase exception", ex);
                return PurchaseResult.Failed(PurchaseStatus.UnknownError, ex.Message);
            }
        }

        public async Task<bool> RestorePurchasesAsync()
        {
            return await CheckLicenseAsync();
        }

        public int GetRemainingFreeUses(ProFeature feature)
        {
            lock (_lock)
            {
                if (IsPro) return ILicenseService.MaxFreeUsesPerFeature;
                int used = GetFreeUsesUsedLocked(feature.ToString());
                return Math.Max(0, ILicenseService.MaxFreeUsesPerFeature - used);
            }
        }

        public bool TryConsumeFreeUse(ProFeature feature)
        {
            lock (_lock)
            {
                if (IsPro) return true;
                string key = feature.ToString();
                int used = GetFreeUsesUsedLocked(key);
                if (used >= ILicenseService.MaxFreeUsesPerFeature)
                {
                    return false;
                }

                int next = used + 1;
                _freeUsesUsed[key] = next;

                if (_settingsManager != null)
                {
                    try
                    {
                        var settings = _settingsManager.CurrentSettings;
                        settings.License.ProFeatureFreeUsesUsed ??= [];
                        settings.License.ProFeatureFreeUsesUsed[key] = next;
                        _ = _settingsManager.SaveSettingsAsync(settings);
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogError("[StoreLicenseService] Error saving soft Pro usage", ex);
                    }
                }

                return true;
            }
        }

        public bool CanUseFeature(ProFeature feature)
        {
            lock (_lock)
            {
                return IsPro || GetRemainingFreeUses(feature) > 0;
            }
        }

        private int GetFreeUsesUsedLocked(string key)
        {
            if (_freeUsesUsed.TryGetValue(key, out int count))
            {
                return Math.Max(0, count);
            }

            var persisted = _settingsManager?.CurrentSettings.License.ProFeatureFreeUsesUsed;
            if (persisted != null)
            {
                foreach (var kvp in persisted)
                {
                    if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase))
                    {
                        int val = Math.Max(0, kvp.Value);
                        _freeUsesUsed[key] = val;
                        return val;
                    }
                }
            }

            return 0;
        }

        private async void OnOfflineLicensesChanged(StoreContext sender, object args)
        {
            try
            {
                await CheckLicenseAsync();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[StoreLicenseService] OnOfflineLicensesChanged failed", ex);
            }
        }

        private void UpdateStatus(LicenseStatus newStatus)
        {
            LicenseStatus oldStatus;
            lock (_lock)
            {
                oldStatus = _currentStatus;
                if (oldStatus == newStatus) return;
                _currentStatus = newStatus;
            }

            LicenseChanged?.Invoke(this, newStatus);
        }
    }
}
