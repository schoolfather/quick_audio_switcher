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
    /// Supports Durable In-App Purchase (qas_pro_lifetime), 3-day Trial, offline license caching, and Desktop Bridge window initialization.
    /// </summary>
    public class StoreLicenseService : ILicenseService
    {
        /// <summary>
        /// Product ID (InAppOfferToken) defined in Partner Center. This is NOT the Store ID that
        /// RequestPurchaseAsync needs; the Store ID is resolved at runtime via GetAssociatedStoreProductsAsync.
        /// </summary>
        public const string ProAddOnProductId = "qas_pro_lifetime";

        private StoreContext? _storeContext;
        private StoreProduct? _proProduct;
        private LicenseStatus _currentStatus = LicenseStatus.Free;
        private readonly object _lock = new();
        private IntPtr _windowHandle = IntPtr.Zero;
        private bool _isInitialized = false;
        private readonly SettingsManager? _settingsManager;

        private bool _isTrialStarted;
        private DateTime? _trialStartDateUtc;
        /// <summary>Length of the free Pro trial (3 days, automatically activated on first launch).</summary>
        public const int TrialLengthDays = 3;

        private int _trialDurationDays = TrialLengthDays;
        private DateTime? _freeProEndsUtc;
        private readonly Dictionary<string, int> _freeUsesUsed = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The fixed day the free Pro programme ends for everyone.</summary>
        public DateTime? FreeProEndsUtc { get { lock (_lock) return _freeProEndsUtc; } }

        private DateTime TrialEndUtc => FreeProProgram.EffectiveTrialEnd(_trialStartDateUtc!.Value, _trialDurationDays, _freeProEndsUtc);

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

        public bool IsPro
        {
            get
            {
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
                    return DateTime.UtcNow < TrialEndUtc;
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
                    return DateTime.UtcNow >= TrialEndUtc;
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
                    double remaining = (TrialEndUtc - DateTime.UtcNow).TotalDays;
                    return remaining > 0 ? (int)Math.Ceiling(remaining) : 0;
                }
            }
        }

        public StoreLicenseService(IntPtr windowHandle = default, SettingsManager? settingsManager = null)
        {
            _windowHandle = windowHandle;
            _settingsManager = settingsManager;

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
                // The trial start is kept in two places (settings.json and the package LocalSettings hive);
                // the EARLIEST one wins, so deleting or editing settings.json no longer restarts the trial.
                DateTime? fromJson = null;
                var license = _settingsManager?.CurrentSettings.License;
                if (license != null && license.IsTrialStarted && license.TrialStartDateUtc.HasValue)
                {
                    fromJson = license.TrialStartDateUtc.Value;
                }

                DateTime? fromPackage = ReadPackageTrialStart();
                DateTime? earliest = Earliest(fromJson, fromPackage);

                if (earliest.HasValue)
                {
                    _isTrialStarted = true;
                    _trialStartDateUtc = earliest;
                    if (IsTrialActive)
                    {
                        _currentStatus = LicenseStatus.TrialActive;
                    }

                    // Heal whichever copy is missing or newer.
                    if (fromPackage != earliest) WritePackageTrialStart(earliest.Value);
                    if (fromJson != earliest && license != null && _settingsManager != null)
                    {
                        license.IsTrialStarted = true;
                        license.TrialStartDateUtc = earliest;
                        _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
                    }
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
                DiagnosticLogger.Instance.LogError("[StoreLicenseService] Error loading trial state", ex);
            }
        }

        private const string PackageTrialKey = "TrialStartUtcTicks";
        private const string PackageFreeProEndKey = "FreeProEndsUtcTicks";

        /// <summary>
        /// Reads the programme end date from settings.json and the package hive (earliest wins, like the trial start);
        /// the first run of this version fixes it at now + 3 days and writes it to both.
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

        private static DateTime? ReadPackageTrialStart()
        {
            if (!IsRunningPackaged()) return null;
            try
            {
                var values = global::Windows.Storage.ApplicationData.Current.LocalSettings.Values;
                if (values.TryGetValue(PackageTrialKey, out var raw) && raw is long ticks && ticks > 0)
                {
                    return new DateTime(ticks, DateTimeKind.Utc);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[StoreLicenseService] ReadPackageTrialStart failed", ex);
            }
            return null;
        }

        private static void WritePackageTrialStart(DateTime startUtc)
        {
            if (!IsRunningPackaged()) return;
            try
            {
                global::Windows.Storage.ApplicationData.Current.LocalSettings.Values[PackageTrialKey] = startUtc.ToUniversalTime().Ticks;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[StoreLicenseService] WritePackageTrialStart failed", ex);
            }
        }

        public bool StartTrial()
        {
            lock (_lock)
            {
                if (_isTrialStarted) return false;
                if (FreeProProgram.IsOver(_freeProEndsUtc, DateTime.UtcNow)) return false;   // the programme has ended
                _isTrialStarted = true;
                _trialStartDateUtc = DateTime.UtcNow;

                if (_currentStatus != LicenseStatus.ProLifetime)
                {
                    _currentStatus = LicenseStatus.TrialActive;
                }

                WritePackageTrialStart(_trialStartDateUtc.Value);

                if (_settingsManager != null)
                {
                    try
                    {
                        var settings = _settingsManager.CurrentSettings;
                        settings.License.IsTrialStarted = true;
                        settings.License.TrialStartDateUtc = _trialStartDateUtc;
                        settings.License.TrialDurationDays = _trialDurationDays;
                        _ = _settingsManager.SaveSettingsAsync(settings);
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogError("[StoreLicenseService] Error saving trial settings", ex);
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
            await CheckLicenseAsync();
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
