using System;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Legacy Open Beta cutoff helpers plus SoundBar v6.1.0.0 versioned trial rules:
    /// returning Beta users automatically receive a 14-day Pro Thank-You Trial, while
    /// brand-new installs receive a 3-day Pro Trial (never locked out by the legacy cutoff).
    /// </summary>
    public static class FreeProProgram
    {
        public const int OfferDays = 3;
        public const int WelcomeTrialDays = 3;

        /// <summary>Trial length for brand-new installs (shortened from 7 to 3 days in v6.1).</summary>
        public const int NewInstallTrialDays = 3;

        /// <summary>v5.4.0.0 Thank-You trial length for returning Beta users.</summary>
        public const int ReturningBetaTrialDays = 14;

        /// <summary>Returns true when settings indicate an existing Beta/pre-v5.4 install.</summary>
        public static bool IsReturningBetaUser(AppSettings? settings)
        {
            if (settings == null) return false;
            var general = settings.General;
            var license = settings.License;
            return (general != null && (general.HasCompletedOnboarding
                                        || (general.DistinctUsageDays?.Count ?? 0) >= 1
                                        || general.DeviceSwitchCount >= 1))
                   || (license != null && license.FirstRunUtc.HasValue);
        }

        /// <summary>Resolves the v5.4.0.0 trial duration in days (14 for returning Beta, 7 for new installs).</summary>
        public static int GetV540TrialDays(AppSettings? settings) =>
            IsReturningBetaUser(settings) ? ReturningBetaTrialDays : NewInstallTrialDays;

        /// <summary>When a v5.4.0.0 trial expires (UTC). Never truncated by legacy FreeProEndsUtc.</summary>
        public static DateTime V540TrialEnd(DateTime startUtc, int trialDays) =>
            startUtc.AddDays(Math.Max(0, trialDays));

        public static bool IsV540TrialActive(DateTime startUtc, int trialDays, DateTime nowUtc) =>
            nowUtc < V540TrialEnd(startUtc, trialDays);

        public static int GetV540TrialDaysRemaining(DateTime startUtc, int trialDays, DateTime nowUtc)
        {
            double remaining = (V540TrialEnd(startUtc, trialDays) - nowUtc).TotalDays;
            return remaining > 0 ? (int)Math.Ceiling(remaining) : 0;
        }

        /// <summary>The date to use on first run of this version: now + OfferDays (the earliest known date always wins).</summary>
        public static DateTime NewCutoff(DateTime nowUtc) => nowUtc.AddDays(OfferDays);

        public static DateTime? Earliest(DateTime? a, DateTime? b) =>
            a.HasValue && b.HasValue ? (a.Value <= b.Value ? a : b) : a ?? b;

        /// <summary>When a trial that started at <paramref name="start"/> really stops giving Pro (never exceeds start + durationDays).</summary>
        public static DateTime EffectiveTrialEnd(DateTime start, int durationDays, DateTime? cutoff)
        {
            var natural = start.AddDays(Math.Max(0, durationDays));
            return cutoff.HasValue && cutoff.Value < natural ? cutoff.Value : natural;
        }

        public static bool IsOver(DateTime? cutoff, DateTime nowUtc) => cutoff.HasValue && nowUtc >= cutoff.Value;
    }
}
