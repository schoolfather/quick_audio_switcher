using System;
using System.Collections.Generic;

namespace QuickAudioSwitcher.Core.Models
{
    public record AudioSessionGroupInfo(
        string GroupKey,
        int PrimaryProcessId,
        string ProcessName,
        string DisplayName,
        string? IconPath,
        float Volume,
        bool IsMuted,
        float PeakValue,
        IReadOnlyCollection<int>? ProcessIds = null,
        DateTime? LastActiveAudioUtc = null
    )
    {
        /// <summary>Window in seconds during which a recently audible app stays highlighted in Recent Sound Radar.</summary>
        public const double RecentAudioWindowSeconds = 60.0;

        /// <summary>True when the session has live peak signal or emitted audio within the last 60 seconds.</summary>
        public bool IsRecentlyActive =>
            PeakValue > 0.001f ||
            (LastActiveAudioUtc.HasValue && (DateTime.UtcNow - LastActiveAudioUtc.Value).TotalSeconds <= RecentAudioWindowSeconds);
    }
}
