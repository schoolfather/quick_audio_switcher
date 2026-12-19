using System;
using System.Collections.Generic;
using System.Linq;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public sealed record ProfileRealDataSummary(
        string OutputDisplay,
        string InputDisplay,
        int AppOverrideCount,
        IReadOnlyList<string> MissingDeviceIds,
        bool FollowsWindowsOutput,
        bool FollowsWindowsInput);

    public sealed record ProfileDeleteImpact(
        IReadOnlyList<AutoSwitchRule> ReferencingRules,
        bool HasReferences);

    /// <summary>
    /// v4 Profile integrity &amp; real-data summary helper (PDF 1 p.17):
    /// builds live device summaries, detects missing devices before activation,
    /// and safely handles deleting profiles referenced by active automation rules.
    /// </summary>
    public static class ProfileRuleIntegrity
    {
        public static ProfileRealDataSummary BuildRealDataSummary(
            AudioProfile profile,
            IReadOnlyList<AudioDeviceInfo> liveDevices,
            AudioDeviceInfo? currentWindowsOutput,
            AudioDeviceInfo? currentWindowsInput)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            var missing = new List<string>();

            bool followsOut = string.IsNullOrWhiteSpace(profile.RenderDeviceId);
            string outName;
            if (followsOut)
            {
                outName = currentWindowsOutput?.DisplayName ?? "Windows Default";
            }
            else
            {
                var foundOut = liveDevices.FirstOrDefault(d =>
                    string.Equals(d.Id, profile.RenderDeviceId, StringComparison.OrdinalIgnoreCase));
                if (foundOut != null)
                {
                    outName = foundOut.DisplayName;
                }
                else
                {
                    missing.Add(profile.RenderDeviceId);
                    outName = profile.RenderDeviceId;
                }
            }

            bool followsIn = string.IsNullOrWhiteSpace(profile.CaptureDeviceId);
            string inName;
            if (followsIn)
            {
                inName = currentWindowsInput?.DisplayName ?? "Windows Default";
            }
            else
            {
                var foundIn = liveDevices.FirstOrDefault(d =>
                    string.Equals(d.Id, profile.CaptureDeviceId, StringComparison.OrdinalIgnoreCase));
                if (foundIn != null)
                {
                    inName = foundIn.DisplayName;
                }
                else
                {
                    missing.Add(profile.CaptureDeviceId);
                    inName = profile.CaptureDeviceId;
                }
            }

            int overrides = (profile.AppVolumeOverrides?.Count ?? 0) + (profile.AppMuteOverrides?.Count ?? 0);
            return new ProfileRealDataSummary(outName, inName, overrides, missing, followsOut, followsIn);
        }

        public static ProfileDeleteImpact AnalyzeDeleteImpact(string profileId, IEnumerable<AutoSwitchRule> rules)
        {
            var refs = rules
                .Where(r => r != null &&
                    (string.Equals(r.Actions?.ApplyProfileId, profileId, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(r.RevertOnExit?.FallbackProfileId, profileId, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            return new ProfileDeleteImpact(refs, refs.Count > 0);
        }

        /// <summary>
        /// Safely deletes a profile: rebinds referencing rules to <paramref name="replacementProfileId"/> if provided,
        /// or disables those rules when no replacement is selected.
        /// </summary>
        public static bool DeleteProfileSafely(
            string profileId,
            List<AudioProfile> profiles,
            List<AutoSwitchRule> rules,
            string? replacementProfileId = null)
        {
            if (string.IsNullOrWhiteSpace(profileId)) return false;
            int removed = profiles.RemoveAll(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
            if (removed == 0) return false;

            bool hasReplacement = !string.IsNullOrWhiteSpace(replacementProfileId) &&
                profiles.Any(p => string.Equals(p.Id, replacementProfileId, StringComparison.OrdinalIgnoreCase));

            foreach (var rule in rules)
            {
                if (rule == null) continue;
                bool refsApply = string.Equals(rule.Actions?.ApplyProfileId, profileId, StringComparison.OrdinalIgnoreCase);
                bool refsFallback = string.Equals(rule.RevertOnExit?.FallbackProfileId, profileId, StringComparison.OrdinalIgnoreCase);

                if (refsApply)
                {
                    if (hasReplacement)
                    {
                        rule.Actions!.ApplyProfileId = replacementProfileId!;
                    }
                    else
                    {
                        rule.Actions!.ApplyProfileId = "";
                        rule.Enabled = false;
                    }
                }

                if (refsFallback)
                {
                    rule.RevertOnExit!.FallbackProfileId = hasReplacement ? replacementProfileId! : "previous";
                }
            }

            return true;
        }
    }
}
