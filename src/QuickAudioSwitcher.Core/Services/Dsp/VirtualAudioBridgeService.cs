using System;
using System.Collections.Generic;
using System.Linq;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services.Dsp
{
    public sealed record VirtualBridgeStatus(
        bool HasVirtualRenderBus,
        bool HasVirtualMicBus,
        string? VirtualRenderBusName,
        string? VirtualMicBusName,
        bool IsEqualizerApoInstalled);

    /// <summary>
    /// Detects user-installed virtual audio cables (e.g. VB-Audio Virtual Cable) and Equalizer APO
    /// so SoundBar remains 100% Microsoft Store compliant (zero kernel drivers bundled) while enabling
    /// global 10-band EQ and AI-denoised microphone routing into Discord, Zoom, Teams, Meet, and games.
    /// </summary>
    public sealed class VirtualAudioBridgeService
    {
        private static readonly string[] VirtualCableHints =
        [
            "vb-audio", "cable input", "cable output", "virtual cable", "voicemeeter", "hi-fi cable"
        ];

        private readonly EqualizerApoBridge _apoBridge = new();

        public VirtualBridgeStatus Inspect(IReadOnlyList<AudioDeviceInfo> devices)
        {
            AudioDeviceInfo? renderBus = devices.FirstOrDefault(d =>
                d.DataFlow == EDataFlow.eRender && IsVirtualCableEndpoint(d.DisplayName, d.Name));
            AudioDeviceInfo? micBus = devices.FirstOrDefault(d =>
                d.DataFlow == EDataFlow.eCapture && IsVirtualCableEndpoint(d.DisplayName, d.Name));

            return new VirtualBridgeStatus(
                HasVirtualRenderBus: renderBus != null,
                HasVirtualMicBus: micBus != null,
                VirtualRenderBusName: renderBus?.DisplayName,
                VirtualMicBusName: micBus?.DisplayName,
                IsEqualizerApoInstalled: _apoBridge.IsInstalled);
        }

        public static bool IsVirtualCableEndpoint(params string?[] names)
        {
            foreach (var name in names)
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                foreach (var hint in VirtualCableHints)
                {
                    if (name.IndexOf(hint, StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            return false;
        }
    }
}
