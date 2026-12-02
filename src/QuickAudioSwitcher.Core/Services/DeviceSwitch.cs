using System;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// The single entry point for switching default playback / recording devices so every caller
    /// (flyout, hotkeys, tray, command palette, auto-switch, profiles, IPC, API) uses atomic multi-role
    /// switching with rollback.
    /// </summary>
    public static class DeviceSwitch
    {
        /// <summary>Atomically makes <paramref name="deviceId"/> the default playback device (and communications when linked).</summary>
        public static Task<DeviceSwitchResult> SetOutputAsync(IAudioDeviceService devices, string deviceId, bool linkCommunications = true)
        {
            bool shouldLink = linkCommunications && IsCommunicationsLinked(devices, EDataFlow.eRender);
            return devices.SetDefaultDeviceRolesAsync(deviceId, EDataFlow.eRender, shouldLink);
        }

        /// <summary>Atomically makes <paramref name="deviceId"/> the default microphone for apps and calls.</summary>
        public static Task<DeviceSwitchResult> SetInputAsync(IAudioDeviceService devices, string deviceId)
        {
            return devices.SetDefaultDeviceRolesAsync(deviceId, EDataFlow.eCapture, linkCommunications: true);
        }

        /// <summary>Synchronous convenience wrapper routing through <see cref="SetOutputAsync"/>.</summary>
        public static void SetOutput(IAudioDeviceService devices, string deviceId, bool linkCommunications = true)
        {
            var task = SetOutputAsync(devices, deviceId, linkCommunications);
            if (!task.IsCompleted)
            {
                _ = task.ContinueWith(
                    t => { if (t.Exception != null) DiagnosticLogger.Instance.LogError("[DeviceSwitch] SetOutputAsync failed", t.Exception); },
                    TaskContinuationOptions.OnlyOnFaulted);
            }
        }

        /// <summary>Synchronous convenience wrapper routing through <see cref="SetInputAsync"/>.</summary>
        public static void SetInput(IAudioDeviceService devices, string deviceId)
        {
            var task = SetInputAsync(devices, deviceId);
            if (!task.IsCompleted)
            {
                _ = task.ContinueWith(
                    t => { if (t.Exception != null) DiagnosticLogger.Instance.LogError("[DeviceSwitch] SetInputAsync failed", t.Exception); },
                    TaskContinuationOptions.OnlyOnFaulted);
            }
        }

        /// <summary>Direct role-level helper used only by DefaultDeviceOverride restore.</summary>
        internal static void SetRoleDirect(IAudioDeviceService devices, string deviceId, ERole role)
        {
            devices.SetDefaultDevice(deviceId, role);
        }

        /// <summary>True when the communications default is the same device as the media default (nobody split them).</summary>
        public static bool IsCommunicationsLinked(IAudioDeviceService devices, EDataFlow flow)
        {
            var media = devices.GetDefaultDevice(flow, ERole.eMultimedia);
            var comms = devices.GetDefaultDevice(flow, ERole.eCommunications);
            if (media == null || comms == null) return true;
            return string.Equals(media.Id, comms.Id, StringComparison.OrdinalIgnoreCase);
        }
    }
}
