using System;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public enum ProFeature
    {
        PerAppMixer,
        AutoSwitchProfiles,
        AudioStudio,
        ChatMix
    }

    public interface ILicenseService
    {
        public const int MaxFreeUsesPerFeature = 3;

        LicenseStatus CurrentStatus { get; }
        bool IsPro { get; }
        bool IsTrialStarted { get; }
        bool IsTrialActive { get; }
        bool IsTrialExpired { get; }
        int DaysRemainingInTrial { get; }
        event EventHandler<LicenseStatus>? LicenseChanged;

        Task InitializeAsync();
        Task<bool> CheckLicenseAsync();
        Task<PurchaseResult> PurchaseProAsync();
        Task<bool> RestorePurchasesAsync();
        bool StartTrial();
        int GetRemainingFreeUses(ProFeature feature);
        bool TryConsumeFreeUse(ProFeature feature);
        bool CanUseFeature(ProFeature feature);
        /// <summary>The fixed day the free Pro programme ends (UTC), or null when there is no such date.</summary>
        DateTime? FreeProEndsUtc => null;
    }
}
