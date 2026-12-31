using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using QuickAudioSwitcher.Core;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Views;
using Windows.Services.Store;

namespace QuickAudioSwitcher.Services
{
    public interface IStoreReviewService
    {
        int SuccessfulActionsCount { get; }
        bool HasPromptedReview { get; }
        void RecordAction();
        Task RequestReviewNowAsync();
        void OpenStoreReviewPage();
    }

    /// <summary>
    /// Asks for a Store rating via the native Rate &amp; Review dialog (<see cref="RequestReviewNowAsync"/>)
    /// once the user has switched devices at least <see cref="DeviceSwitchesThreshold"/> times (or completed
    /// the Flyout tour), used the app on at least <see cref="MinDistinctUsageDays"/> distinct day(s), and had
    /// no crash in the previous session, respecting a <see cref="ReviewCooldownDays"/>-day cooldown.
    ///
    /// Uses the system Rate &amp; Review dialog (StoreContext.RequestRateAndReviewAppAsync): it is localized by
    /// Windows, neutral (no "please give 5 stars", which Store policy treats as rating manipulation), and
    /// throttled by the Store itself.
    /// </summary>
    public class StoreReviewService : IStoreReviewService
    {
        public const string ProductId = StoreConstants.ProductId;
        public const int DeviceSwitchesThreshold = 3;
        public const int MinDistinctUsageDays = 1;
        public const int ReviewCooldownDays = 60;
        public const int ActionsThreshold = 30;
        public static readonly TimeSpan MinimumUsage = TimeSpan.FromDays(3);

        /// <summary>
        /// Eligibility check for requesting a native Microsoft Store rating dialog.
        /// Pure and deterministic for unit testing.
        /// </summary>
        public static bool ShouldRequestReview(AppSettings settings, bool isFullscreen, bool isNotchExpanded, DateTime utcNow)
        {
            if (settings?.General == null) return false;
            if (isFullscreen || isNotchExpanded) return false;

            var general = settings.General;
            if (general.LastSessionCrashed) return false;
            if (general.DeviceSwitchCount < DeviceSwitchesThreshold && !general.HasCompletedFlyoutTour) return false;
            if ((general.DistinctUsageDays?.Count ?? 0) < MinDistinctUsageDays) return false;

            if (general.LastReviewPromptUtc.HasValue &&
                (utcNow - general.LastReviewPromptUtc.Value).TotalDays < ReviewCooldownDays)
            {
                return false;
            }

            return true;
        }

        public static bool ShouldPromptRating(int deviceSwitchCount, bool hasPromptedStoreReview, bool hasDismissedRatingPrompt)
            => deviceSwitchCount >= DeviceSwitchesThreshold && !hasPromptedStoreReview && !hasDismissedRatingPrompt;

        private readonly SettingsManager _settingsManager;
        private readonly object _lock = new();
        private bool _promptInFlight;

        public int SuccessfulActionsCount { get; private set; }
        public bool HasPromptedReview { get; private set; }
        private readonly DateTime _firstRunUtc;

        public StoreReviewService(SettingsManager settingsManager)
        {
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            var license = _settingsManager.CurrentSettings.License ??= new LicenseSettings();

            SuccessfulActionsCount = license.SuccessfulActionsCount;
            HasPromptedReview = license.HasPromptedStoreReview;

            if (license.FirstRunUtc == null)
            {
                license.FirstRunUtc = DateTime.UtcNow;
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
            }
            _firstRunUtc = license.FirstRunUtc.Value;
        }

        public void RecordAction()
        {
            bool shouldPrompt;
            lock (_lock)
            {
                SuccessfulActionsCount++;
                if (SuccessfulActionsCount % 5 == 0)
                {
                    SaveState();
                }

                bool dismissed = _settingsManager.CurrentSettings.General?.HasDismissedRatingPrompt == true;
                shouldPrompt = !HasPromptedReview
                               && !dismissed
                               && !_promptInFlight
                               && SuccessfulActionsCount >= ActionsThreshold
                               && DateTime.UtcNow - _firstRunUtc >= MinimumUsage
                               && StoreLicenseService.IsRunningPackaged();
                if (shouldPrompt) _promptInFlight = true;
            }

            if (shouldPrompt)
            {
                Application.Current?.Dispatcher?.BeginInvoke(async () => await PromptAsync());
            }
        }

        /// <summary>
        /// Launches the native Microsoft Store in-app Rate &amp; Review dialog (<c>StoreContext.RequestRateAndReviewAppAsync</c>)
        /// and persists <c>GeneralSettings.LastReviewPromptUtc</c> so the 60-day cooldown is enforced.
        /// </summary>
        public async Task RequestReviewNowAsync()
        {
            lock (_lock)
            {
                if (_promptInFlight) return;
                _promptInFlight = true;
            }

            try
            {
                bool succeeded = false;
                if (StoreLicenseService.IsRunningPackaged())
                {
                    Window? ownerWindow = StoreWindowInterop.ResolveOwnerWpfWindow();
                    IntPtr owner = ownerWindow != null ? StoreWindowInterop.GetHandle(ownerWindow) : IntPtr.Zero;
                    if (owner == IntPtr.Zero)
                    {
                        DiagnosticLogger.Instance.LogInfo("[StoreReviewService] No interactive owner window visible; deferring Store rating dialog.");
                        return;
                    }

                    var context = StoreWindowInterop.CreateContextForUi(owner);
                    StoreRateAndReviewResult result;
                    using ((ownerWindow as FlyoutWindow)?.SuppressAutoHideDuringModal())
                    {
                        result = await context.RequestRateAndReviewAppAsync();
                    }
                    DiagnosticLogger.Instance.LogInfo($"[StoreReviewService] RequestReviewNowAsync result: {result.Status}");
                    succeeded = result.Status is StoreRateAndReviewStatus.Succeeded or StoreRateAndReviewStatus.CanceledByUser;
                }
                else
                {
                    DiagnosticLogger.Instance.LogInfo("[StoreReviewService] Unpackaged run; skipping StoreContext.RequestRateAndReviewAppAsync.");
                }

                if (succeeded)
                {
                    lock (_lock)
                    {
                        HasPromptedReview = true;
                        _settingsManager.CurrentSettings.General.LastReviewPromptUtc = DateTime.UtcNow;
                        SaveState();
                    }
                }
            }
            catch (Exception ex)
            {
                // M-8: Do NOT persist HasPromptedReview / LastReviewPromptUtc on failure so transient errors don't burn the 60-day cooldown.
                DiagnosticLogger.Instance.LogError("[StoreReviewService] RequestReviewNowAsync failed", ex);
            }
            finally
            {
                lock (_lock) { _promptInFlight = false; }
            }
        }

        private async Task PromptAsync()
        {
            try
            {
                // Only prompt while one of our interactive windows is in front, never on top of a game or a meeting.
                Window? ownerWindow = StoreWindowInterop.ResolveOwnerWpfWindow();
                IntPtr owner = ownerWindow != null ? StoreWindowInterop.GetHandle(ownerWindow) : IntPtr.Zero;
                if (owner == IntPtr.Zero)
                {
                    return; // try again on a later action
                }

                var context = StoreWindowInterop.CreateContextForUi(owner);
                StoreRateAndReviewResult result;
                using ((ownerWindow as FlyoutWindow)?.SuppressAutoHideDuringModal())
                {
                    result = await context.RequestRateAndReviewAppAsync();
                }
                DiagnosticLogger.Instance.LogInfo($"[StoreReviewService] Rate & review result: {result.Status}");

                if (result.Status is StoreRateAndReviewStatus.Succeeded or StoreRateAndReviewStatus.CanceledByUser)
                {
                    lock (_lock)
                    {
                        HasPromptedReview = true;
                        _settingsManager.CurrentSettings.General.LastReviewPromptUtc = DateTime.UtcNow;
                        SaveState();
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[StoreReviewService] RequestRateAndReviewAppAsync failed", ex);
            }
            finally
            {
                lock (_lock) { _promptInFlight = false; }
            }
        }

        /// <summary>Opens the Store review page directly (for an explicit "Rate this app" button).</summary>
        public void OpenStoreReviewPage()
        {
            try
            {
                Process.Start(new ProcessStartInfo(StoreConstants.ReviewUri) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[StoreReviewService] Failed to open review URI", ex);
                try
                {
                    Process.Start(new ProcessStartInfo(StoreConstants.StoreWebUrl) { UseShellExecute = true });
                }
                catch (Exception inner)
                {
                    DiagnosticLogger.Instance.LogError("[StoreReviewService] Failed to open web Store page", inner);
                }
            }
        }

        private void SaveState()
        {
            try
            {
                var settings = _settingsManager.CurrentSettings;
                settings.License ??= new LicenseSettings();
                settings.License.SuccessfulActionsCount = SuccessfulActionsCount;
                settings.License.HasPromptedStoreReview = HasPromptedReview;
                _ = _settingsManager.SaveSettingsAsync(settings);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[StoreReviewService] SaveState error", ex);
            }
        }
    }
}
