using System;
using System.Runtime.InteropServices;
using QuickAudioSwitcher.Core.Interop;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Free stereo L/R channel balance service backed by WASAPI <c>IAudioEndpointVolume::SetChannelVolumeLevelScalar</c>.
    /// </summary>
    public sealed class EndpointBalanceService
    {
        private const uint CLSCTX_ALL = 0x17;
        private readonly SettingsManager? _settingsManager;

        public EndpointBalanceService(SettingsManager? settingsManager = null)
        {
            _settingsManager = settingsManager;
        }

        /// <summary>
        /// Pure stereo balance calculation: preserves master scalar on the dominant side
        /// and attenuates the opposite side proportionally.
        /// </summary>
        public static (float Left, float Right) ComputeChannelScalars(float masterVolume01, int balancePercent)
        {
            float master = float.IsFinite(masterVolume01) ? Math.Clamp(masterVolume01, 0f, 1f) : 0f;
            int bal = Math.Clamp(balancePercent, -100, 100);
            if (bal == 0) return (master, master);
            if (bal < 0)
            {
                float rightScale = (100 + bal) / 100f;
                return (master, master * rightScale);
            }
            float leftScale = (100 - bal) / 100f;
            return (master * leftScale, master);
        }

        public int GetSavedBalance(string deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId) || _settingsManager == null) return 0;
            return _settingsManager.CurrentSettings.Devices.DeviceMetadata.TryGetValue(deviceId, out var meta)
                ? Math.Clamp(meta.BalancePercent, -100, 100)
                : 0;
        }

        public bool ApplyBalance(string deviceId, int balancePercent, float? masterOverride = null)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return false;
            int clamped = Math.Clamp(balancePercent, -100, 100);

            if (_settingsManager != null)
            {
                var metaMap = _settingsManager.CurrentSettings.Devices.DeviceMetadata;
                if (!metaMap.TryGetValue(deviceId, out var meta))
                {
                    meta = new Models.DeviceMetadata();
                    metaMap[deviceId] = meta;
                }
                meta.BalancePercent = clamped;
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
            }

            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? device = null;
            IAudioEndpointVolume? endpointVol = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                if (enumerator.GetDevice(deviceId, out device) != 0 || device == null)
                    return false;

                Guid iid = typeof(IAudioEndpointVolume).GUID;
                if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object volObj) != 0 || volObj is not IAudioEndpointVolume vol)
                    return false;
                endpointVol = vol;

                if (endpointVol.GetChannelCount(out uint channels) != 0 || channels < 2)
                    return false;

                float master;
                if (masterOverride.HasValue)
                {
                    master = Math.Clamp(masterOverride.Value, 0f, 1f);
                }
                else
                {
                    endpointVol.GetMasterVolumeLevelScalar(out master);
                }

                var (left, right) = ComputeChannelScalars(master, clamped);
                Guid ctx = Guid.Empty;
                endpointVol.SetChannelVolumeLevelScalar(0, left, ref ctx);
                endpointVol.SetChannelVolumeLevelScalar(1, right, ref ctx);
                return true;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return false;
            }
            finally
            {
                ComHelper.SafeRelease(endpointVol);
                ComHelper.SafeRelease(device);
                ComHelper.SafeRelease(enumerator);
            }
        }
    }
}
