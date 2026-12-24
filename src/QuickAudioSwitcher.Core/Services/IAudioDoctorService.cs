using System;
using System.Collections.Generic;

namespace QuickAudioSwitcher.Core.Services
{
    public enum AudioDoctorIssueKind
    {
        BluetoothHandsFreeMuffled = 0,
        ControllerOrDisplayHijack = 1,
        MicMutedOrTooLow = 2,
        HeadphoneVolumeUnsafe = 3,
        DefaultRolesDesynced = 4
    }

    public enum AudioDoctorSeverity
    {
        Info = 0,
        Warning = 1,
        Critical = 2
    }

    public sealed record AudioDoctorIssue(
        AudioDoctorIssueKind Kind,
        AudioDoctorSeverity Severity,
        string Title,
        string Detail,
        string FixLabel,
        string? AffectedDeviceId = null,
        string? AffectedDeviceName = null,
        string? RecommendedDeviceId = null,
        string? RecommendedDeviceName = null);

    public sealed record AudioDoctorReport(
        DateTime ScannedAtUtc,
        int ChecksRun,
        long ElapsedMs,
        IReadOnlyList<AudioDoctorIssue> Issues)
    {
        public bool IsHealthy => Issues.Count == 0;
    }

    public sealed record AudioDoctorFixResult(
        AudioDoctorIssueKind Kind,
        bool Fixed,
        string Summary);

    /// <summary>
    /// Fast (&lt;300 ms), non-blocking diagnostics and 1-click auto-fix service for common Windows audio bugs.
    /// </summary>
    public interface IAudioDoctorService
    {
        AudioDoctorReport Scan();
        AudioDoctorFixResult FixIssue(AudioDoctorIssue issue);
        IReadOnlyList<AudioDoctorFixResult> FixAll(AudioDoctorReport report);
    }
}
