using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public record DeviceEnumResult(IReadOnlyList<AudioDeviceInfo> Devices, bool Succeeded, int HResult);

    public record DeviceSwitchResult(bool Success, ERole? FailedRole = null, int HResult = 0, bool RolledBack = false);

    public interface IAudioDeviceService : IDisposable
    {
        event EventHandler? DevicesChanged;
        event EventHandler<(string DeviceId, float Volume, bool IsMuted)>? DeviceVolumeChanged;
        event EventHandler<(string DeviceId, ERole Role)>? DefaultDeviceChanged;
        event EventHandler<(string Operation, string DeviceId, int HResult)>? DeviceOperationFailed { add { } remove { } }

        Task InitializeAsync() => Task.CompletedTask;

        IReadOnlyList<AudioDeviceInfo> GetActiveDevices(EDataFlow dataFlow);
        AudioDeviceInfo? GetDefaultDevice(EDataFlow dataFlow, ERole role = ERole.eMultimedia);
        void SetDefaultDevice(string deviceId, ERole role = ERole.eMultimedia);

        Task<DeviceSwitchResult> SetDefaultDeviceRolesAsync(string deviceId, EDataFlow flow, bool linkCommunications = true)
        {
            try
            {
                if (flow == EDataFlow.eRender)
                {
                    SetDefaultDevice(deviceId, ERole.eMultimedia);
                    SetDefaultDevice(deviceId, ERole.eConsole);
                    if (linkCommunications) SetDefaultDevice(deviceId, ERole.eCommunications);
                }
                else
                {
                    SetDefaultDevice(deviceId, ERole.eCommunications);
                    SetDefaultDevice(deviceId, ERole.eConsole);
                }
                return Task.FromResult(new DeviceSwitchResult(true));
            }
            catch (Exception ex)
            {
                return Task.FromResult(new DeviceSwitchResult(false, null, ex.HResult, false));
            }
        }

        void SetMasterVolume(string deviceId, float volumeLinear);
        void SetMasterMute(string deviceId, bool isMuted);
        bool ToggleMasterMute(string deviceId);
        bool ToggleDefaultMicMute();
        void SetDeviceAlias(string deviceId, string? alias);
        void SetDeviceHidden(string deviceId, bool isHidden);

        /// <summary>Live endpoint peak level 0..1 (0 when unknown). Default keeps older implementations compiling.</summary>
        float GetDevicePeak(string deviceId) => 0f;

        /// <summary>Ref-counted peak monitoring so BackgroundPeakLoop sleeps when no UI/service needs live peaks.</summary>
        void StartEndpointPeakMonitoring(string deviceId) { }
        void StopEndpointPeakMonitoring(string deviceId) { }

        /// <summary>Lazy audio format metadata (PKEY_AudioEngine_DeviceFormat), cached per device.</summary>
        Task<AudioFormatInfo?> GetDeviceFormatAsync(string deviceId, CancellationToken ct = default) => Task.FromResult<AudioFormatInfo?>(null);

        /// <summary>Stereo L/R balance in [-1..+1] (-1 = Full Left, 0 = Center, +1 = Full Right).</summary>
        float GetStereoBalance(string deviceId) => 0f;

        /// <summary>Sets stereo L/R balance in [-1..+1] (-1 = Full Left, 0 = Center, +1 = Full Right), preserving master volume.</summary>
        void SetStereoBalance(string deviceId, float balance) { }

        /// <summary>When the app itself last asked Windows to change a default device (UTC); MinValue = never.</summary>
        DateTime LastDefaultSetByAppUtc => DateTime.MinValue;

        /// <summary>Forgets everything cached about the devices and subscribes again (after sleep, a remote session or an audio service restart).</summary>
        void Rescan() { }
    }
}
