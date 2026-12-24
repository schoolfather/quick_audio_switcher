using System;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services.DualOutput
{
    public enum DualOutputState
    {
        Stopped = 0,
        Starting = 1,
        Running = 2,
        Faulted = 3
    }

    public sealed record DualOutputDeviceEndpoint(
        string Id,
        string FriendlyName,
        bool IsBluetooth,
        int SampleRate,
        int Channels,
        string? InstanceId);

    public sealed record DualOutputPairingRecommendation(
        string RecommendedPrimaryId,
        string RecommendedSecondaryId,
        bool ShouldSwap,
        double RecommendedSyncDelayOffsetMs,
        string Reason);

    public sealed class DualOutputStoppedEventArgs : EventArgs
    {
        public DualOutputStoppedEventArgs(
            string reason,
            bool deviceInvalidated = false,
            int? hResult = null,
            string? failedEndpointId = null)
        {
            Reason = reason;
            DeviceInvalidated = deviceInvalidated;
            HResult = hResult;
            FailedEndpointId = failedEndpointId;
        }

        public string Reason { get; }
        public bool DeviceInvalidated { get; }
        public int? HResult { get; }
        public string? FailedEndpointId { get; }
    }

    /// <summary>
    /// Recommends Primary/Secondary ordering and default Sync Delay Offset for a render endpoint pair.
    /// When pairing Bluetooth + Wired/USB, recommends putting Bluetooth as Primary with a 180 ms
    /// Sync Delay Offset on the Wired/USB Secondary so the faster wired path aligns with BT A2DP latency.
    /// </summary>
    public static class DualOutputPairingAdvisor
    {
        public const double DefaultBluetoothSyncDelayOffsetMs = 180.0;

        public static DualOutputPairingRecommendation RecommendPairing(AudioDeviceInfo primary, AudioDeviceInfo secondary)
        {
            ArgumentNullException.ThrowIfNull(primary);
            ArgumentNullException.ThrowIfNull(secondary);

            bool primaryBt = primary.IsBluetooth || DetectBluetooth(primary.Id, primary.FriendlyNameOrDisplay(), primary.InstanceId);
            bool secondaryBt = secondary.IsBluetooth || DetectBluetooth(secondary.Id, secondary.FriendlyNameOrDisplay(), secondary.InstanceId);

            return RecommendPairingCore(
                primary.Id,
                primaryBt,
                secondary.Id,
                secondaryBt);
        }

        public static DualOutputPairingRecommendation RecommendPairing(
            DualOutputDeviceEndpoint primary,
            DualOutputDeviceEndpoint secondary)
        {
            ArgumentNullException.ThrowIfNull(primary);
            ArgumentNullException.ThrowIfNull(secondary);

            bool primaryBt = primary.IsBluetooth || DetectBluetooth(primary.Id, primary.FriendlyName, primary.InstanceId);
            bool secondaryBt = secondary.IsBluetooth || DetectBluetooth(secondary.Id, secondary.FriendlyName, secondary.InstanceId);

            return RecommendPairingCore(
                primary.Id,
                primaryBt,
                secondary.Id,
                secondaryBt);
        }

        public static DualOutputPairingRecommendation RecommendPairing(
            string primaryId,
            bool primaryIsBluetooth,
            string secondaryId,
            bool secondaryIsBluetooth)
        {
            if (string.IsNullOrWhiteSpace(primaryId)) throw new ArgumentException("Primary device ID is required.", nameof(primaryId));
            if (string.IsNullOrWhiteSpace(secondaryId)) throw new ArgumentException("Secondary device ID is required.", nameof(secondaryId));

            return RecommendPairingCore(primaryId, primaryIsBluetooth, secondaryId, secondaryIsBluetooth);
        }

        private static DualOutputPairingRecommendation RecommendPairingCore(
            string primaryId,
            bool primaryIsBluetooth,
            string secondaryId,
            bool secondaryIsBluetooth)
        {
            if (primaryIsBluetooth && !secondaryIsBluetooth)
            {
                return new DualOutputPairingRecommendation(
                    RecommendedPrimaryId: primaryId,
                    RecommendedSecondaryId: secondaryId,
                    ShouldSwap: false,
                    RecommendedSyncDelayOffsetMs: DefaultBluetoothSyncDelayOffsetMs,
                    Reason: "Bluetooth endpoint is already Primary; apply 180 ms Sync Delay Offset to Wired/USB Secondary.");
            }

            if (!primaryIsBluetooth && secondaryIsBluetooth)
            {
                return new DualOutputPairingRecommendation(
                    RecommendedPrimaryId: secondaryId,
                    RecommendedSecondaryId: primaryId,
                    ShouldSwap: true,
                    RecommendedSyncDelayOffsetMs: DefaultBluetoothSyncDelayOffsetMs,
                    Reason: "Swap Bluetooth endpoint to Primary and delay Wired/USB Secondary by 180 ms to align A2DP latency.");
            }

            if (primaryIsBluetooth && secondaryIsBluetooth)
            {
                return new DualOutputPairingRecommendation(
                    RecommendedPrimaryId: primaryId,
                    RecommendedSecondaryId: secondaryId,
                    ShouldSwap: false,
                    RecommendedSyncDelayOffsetMs: 0.0,
                    Reason: "Both endpoints are Bluetooth; keep order with 0 ms offset and tune manually if needed.");
            }

            return new DualOutputPairingRecommendation(
                RecommendedPrimaryId: primaryId,
                RecommendedSecondaryId: secondaryId,
                ShouldSwap: false,
                RecommendedSyncDelayOffsetMs: 0.0,
                Reason: "Both endpoints are Wired/USB; keep order with 0 ms extra Sync Delay Offset.");
        }

        private static bool DetectBluetooth(string id, string name, string? instanceId)
        {
            var guard = new DeviceHijackGuard();
            return guard.IsBluetoothDevice(id, name, instanceId);
        }

        private static string FriendlyNameOrDisplay(this AudioDeviceInfo info) =>
            !string.IsNullOrWhiteSpace(info.DisplayName) ? info.DisplayName : info.Name;
    }

    public interface IDualOutputEngine : IDisposable
    {
        DualOutputState State { get; }
        bool IsRunning { get; }
        string? PrimaryDeviceId { get; }
        string? SecondaryDeviceId { get; }
        double SyncDelayOffsetMs { get; set; }
        float SecondaryVolume { get; set; }

        event EventHandler<DualOutputStoppedEventArgs>? Stopped;

        bool Start(
            string primaryDeviceId,
            string secondaryDeviceId,
            double syncDelayOffsetMs = 0.0,
            float secondaryVolume = 1.0f);

        void Stop(string reason = "Stopped by user");

        DualOutputTelemetrySnapshot GetTelemetry();
    }
}
