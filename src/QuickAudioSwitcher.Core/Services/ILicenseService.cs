using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Features gated behind SoundBar Pro (or active Pro trial).
    /// </summary>
    public enum ProFeature
    {
        PerAppMixer,
        AutoSwitchProfiles,
        AudioStudio,
        ChatMix,
        SoundscapeStudio,
        PreferredDevicePriority,
        PerAppOutputRouting,
        CallAutoDucking,
        SoundLabCompressor,
        AutoSwitchRules,
        DualOutput,
        RustEqAndAiMic,
        GamepadShortcuts,
        CloudSyncAndThemes
    }

    /// <summary>
    /// Core SoundBar features that remain free forever in v6.0.0.0+.
    /// </summary>
    public enum FreeFeature
    {
        DeviceSwitching,
        PerAppVolumeMuteFocus,
        PerAppOutputRouting,
        RecentSoundRadar,
        PushToTalkAndCoughMute,
        BasicFocusSoundscapesAndTimer,
        HearingSafetyMaxVolumeCap,
        BluetoothStereoGuardAndPopup,
        EndpointBalanceAndBtToggle,
        ControllerDriftAndMouseSpeed
    }

    /// <summary>
    /// Central Free vs. Pro feature classification and gating helper for SoundBar v5.5.0.0.
    /// </summary>
    public static class ProFeatureGating
    {
        public static IReadOnlyList<ProFeature> AllProFeatures { get; } = Enum.GetValues<ProFeature>();
        public static IReadOnlyList<FreeFeature> AllFreeFeatures { get; } = Enum.GetValues<FreeFeature>();

        public static bool IsProFeature(ProFeature feature) => true;
        public static bool IsFreeFeature(FreeFeature feature) => true;

        public static bool HasAccess(ILicenseService? license, ProFeature feature) =>
            feature is ProFeature.PerAppOutputRouting or ProFeature.PerAppMixer
            || (license != null && license.HasFeatureAccess(feature));

        public static bool HasAccess(ILicenseService? license, FreeFeature feature) => true;
    }

    public interface ILicenseService
    {
        public const int MaxFreeUsesPerFeature = 3;

        LicenseStatus CurrentStatus { get; }
        bool IsPro { get; }
        /// <summary>True when running under the Open Beta all-free release programme.</summary>
        bool IsOpenBetaFree => false;
        bool IsTrialStarted { get; }
        bool IsTrialActive { get; }
        bool IsTrialExpired { get; }
        int DaysRemainingInTrial { get; }
        /// <summary>True when the active or granted v5.4.0.0 trial is the 14-day returning Beta Thank-You Trial.</summary>
        bool IsReturningBetaTrial => false;
        /// <summary>Remaining days in the v5.4.0.0 trial (7-day new install or 14-day returning Beta Thank-You Trial).</summary>
        int TrialDaysRemaining => DaysRemainingInTrial;
        /// <summary>True if the user has full access to the requested Pro feature (Pro lifetime or active trial).</summary>
        bool HasFeatureAccess(ProFeature feature) => IsPro;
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
