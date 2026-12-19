using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Public Safe Mode (Cafe / Office Speaker Protection):
    /// Detects untrusted Wi-Fi SSIDs (via wlanapi.dll, catching all errors on desktop PCs without Wi-Fi)
    /// and external monitor unplug events. When triggered while playing through external speakers
    /// (not headphones/Bluetooth), immediately sets speaker volume to 0%, mutes it, pauses media,
    /// and raises PublicSafeTriggered for OSD notification.
    /// </summary>
    public sealed class PublicSafeModeService : IDisposable
    {
        private const uint WlanIntfOpcodeCurrentConnection = 7;

        private static readonly string[] PrivateAudioKeywords =
        [
            "headphone", "headset", "earbud", "airpod", "earphone", "buds",
            "bluetooth", "wh-1000", "wf-1000", "bose", "jabra", "arctis", "cloud"
        ];

        private readonly IAudioDeviceService _deviceService;
        private readonly SettingsManager _settingsManager;
        private readonly Action? _pauseMedia;
        private readonly Func<string?>? _ssidProvider;
        private readonly object _lock = new();

        private bool _started;
        private bool _disposed;
        private bool _isPublicSafeActive;
        private string? _lastDetectedSsid;

        public event EventHandler<(string Reason, string DeviceName)>? PublicSafeTriggered;

        public PublicSafeModeService(
            IAudioDeviceService deviceService,
            SettingsManager settingsManager,
            Action? pauseMedia = null,
            Func<string?>? ssidProvider = null)
        {
            _deviceService = deviceService ?? throw new ArgumentNullException(nameof(deviceService));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _pauseMedia = pauseMedia;
            _ssidProvider = ssidProvider;
        }

        public bool IsEnabled => _settingsManager.CurrentSettings.SoundLab.PublicSafeModeEnabled;

        public bool IsPublicSafeActive
        {
            get { lock (_lock) return _isPublicSafeActive; }
        }

        public string? LastDetectedSsid
        {
            get { lock (_lock) return _lastDetectedSsid; }
        }

        public void Start()
        {
            lock (_lock)
            {
                if (_started || _disposed) return;
                _started = true;
            }

            try
            {
                NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            _ = EvaluateContext(GetCurrentWifiSsid(), externalMonitorDisconnected: false);
        }

        public void Stop()
        {
            lock (_lock)
            {
                if (!_started) return;
                _started = false;
                _isPublicSafeActive = false;
            }

            try
            {
                NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        public string? GetCurrentWifiSsid()
        {
            if (_ssidProvider != null)
            {
                try
                {
                    string? injected = _ssidProvider();
                    lock (_lock) _lastDetectedSsid = injected;
                    return injected;
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                    return null;
                }
            }

            string? ssid = QueryWlanSsidSafe();
            lock (_lock) _lastDetectedSsid = ssid;
            return ssid;
        }

        public bool TrustCurrentWifi()
        {
            string? ssid = GetCurrentWifiSsid();
            if (string.IsNullOrWhiteSpace(ssid)) return false;

            string trimmed = ssid.Trim();
            var trusted = _settingsManager.CurrentSettings.SoundLab.TrustedHomeWifiSsids;
            if (!trusted.Any(s => string.Equals(s, trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                trusted.Add(trimmed);
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
            }

            lock (_lock) _isPublicSafeActive = false;
            return true;
        }

        public void OnMonitorCountChanged(int previousCount, int currentCount)
        {
            if (currentCount < previousCount)
            {
                _ = EvaluateContext(GetCurrentWifiSsid(), externalMonitorDisconnected: true);
            }
        }

        /// <summary>
        /// Evaluates whether Public Safe Mode should lock/mute external speakers for the given SSID or monitor disconnect.
        /// Returns true if speakers were muted and media paused.
        /// </summary>
        public bool EvaluateContext(string? currentSsid, bool externalMonitorDisconnected = false)
        {
            if (_disposed) return false;

            lock (_lock)
            {
                _lastDetectedSsid = currentSsid;
            }

            var lab = _settingsManager.CurrentSettings.SoundLab;
            if (!lab.PublicSafeModeEnabled)
            {
                lock (_lock) _isPublicSafeActive = false;
                return false;
            }

            bool monitorTrigger = externalMonitorDisconnected && lab.PublicSafeLockOnMonitorUnplug;
            bool wifiUntrusted = !string.IsNullOrWhiteSpace(currentSsid) && !IsTrustedSsid(currentSsid);

            if (!monitorTrigger && !wifiUntrusted)
            {
                lock (_lock) _isPublicSafeActive = false;
                return false;
            }

            AudioDeviceInfo? defaultRender;
            try
            {
                defaultRender = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)
                             ?? _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return false;
            }

            if (defaultRender == null || !IsSpeakerDevice(defaultRender))
            {
                // Headphones / Bluetooth headsets are private -> allow normal playback
                lock (_lock) _isPublicSafeActive = false;
                return false;
            }

            try
            {
                _deviceService.SetMasterVolume(defaultRender.Id, 0f);
                _deviceService.SetMasterMute(defaultRender.Id, true);
                _pauseMedia?.Invoke();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[PublicSafeMode] Failed to mute speaker or pause media", ex);
            }

            lock (_lock) _isPublicSafeActive = true;

            string deviceName = string.IsNullOrWhiteSpace(defaultRender.DisplayName) ? defaultRender.Name : defaultRender.DisplayName;
            string reason = monitorTrigger ? "Monitor Unplugged" : $"Wi-Fi: {currentSsid}";

            DiagnosticLogger.Instance.LogInfo($"[PublicSafeMode] Locked speakers '{deviceName}' ({reason}).");

            try
            {
                PublicSafeTriggered?.Invoke(this, (reason, deviceName));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[PublicSafeMode] PublicSafeTriggered subscriber error", ex);
            }

            return true;
        }

        public static bool IsSpeakerDevice(AudioDeviceInfo device)
        {
            if (device.IsBluetooth) return false;

            string text = $"{device.Name} {device.DisplayName} {device.CustomIcon} {device.InterfaceName}";
            foreach (var kw in PrivateAudioKeywords)
            {
                if (text.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return false;
                }
            }

            return true;
        }

        private bool IsTrustedSsid(string ssid)
        {
            var trusted = _settingsManager.CurrentSettings.SoundLab.TrustedHomeWifiSsids;
            return trusted != null && trusted.Any(s => string.Equals(s?.Trim(), ssid.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        private void OnNetworkAddressChanged(object? sender, EventArgs e)
        {
            try
            {
                string? ssid = GetCurrentWifiSsid();
                _ = EvaluateContext(ssid, externalMonitorDisconnected: false);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private static string? QueryWlanSsidSafe()
        {
            IntPtr clientHandle = IntPtr.Zero;
            IntPtr interfaceListPtr = IntPtr.Zero;

            try
            {
                if (WlanOpenHandle(2, IntPtr.Zero, out _, out clientHandle) != 0 || clientHandle == IntPtr.Zero)
                {
                    return null;
                }

                if (WlanEnumInterfaces(clientHandle, IntPtr.Zero, out interfaceListPtr) != 0 || interfaceListPtr == IntPtr.Zero)
                {
                    return null;
                }

                uint count = (uint)Marshal.ReadInt32(interfaceListPtr);
                if (count == 0) return null;

                // WLAN_INTERFACE_INFO_LIST: DWORD dwNumberOfItems; DWORD dwIndex; WLAN_INTERFACE_INFO InterfaceInfo[1];
                int headerSize = 8;
                int infoSize = Marshal.SizeOf<WLAN_INTERFACE_INFO>();

                for (int i = 0; i < count; i++)
                {
                    IntPtr itemPtr = IntPtr.Add(interfaceListPtr, headerSize + i * infoSize);
                    var info = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(itemPtr);
                    if (info.isState != 1) continue; // 1 = wlan_interface_state_connected

                    IntPtr dataPtr = IntPtr.Zero;
                    try
                    {
                        if (WlanQueryInterface(clientHandle, ref info.InterfaceGuid, WlanIntfOpcodeCurrentConnection,
                                IntPtr.Zero, out uint dataSize, out dataPtr, IntPtr.Zero) == 0 &&
                            dataPtr != IntPtr.Zero &&
                            dataSize >= (uint)Marshal.SizeOf<WLAN_CONNECTION_ATTRIBUTES>())
                        {
                            var attrs = Marshal.PtrToStructure<WLAN_CONNECTION_ATTRIBUTES>(dataPtr);
                            int ssidLen = (int)Math.Min(attrs.wlanAssociationAttributes.dot11Ssid.uSSIDLength, 32u);
                            if (ssidLen > 0 && attrs.wlanAssociationAttributes.dot11Ssid.ucSSID != null)
                            {
                                string ssid = Encoding.UTF8.GetString(attrs.wlanAssociationAttributes.dot11Ssid.ucSSID, 0, ssidLen).TrimEnd('\0');
                                if (!string.IsNullOrWhiteSpace(ssid))
                                {
                                    return ssid;
                                }
                            }
                        }
                    }
                    finally
                    {
                        if (dataPtr != IntPtr.Zero)
                        {
                            WlanFreeMemory(dataPtr);
                        }
                    }
                }
            }
            catch
            {
                // Desktop PCs without Wi-Fi service (wlansvc) or wlanapi.dll safely return null
                return null;
            }
            finally
            {
                if (interfaceListPtr != IntPtr.Zero)
                {
                    try { WlanFreeMemory(interfaceListPtr); } catch { }
                }
                if (clientHandle != IntPtr.Zero)
                {
                    try { WlanCloseHandle(clientHandle, IntPtr.Zero); } catch { }
                }
            }

            return null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
        }

        [DllImport("wlanapi.dll")]
        private static extern uint WlanOpenHandle(uint dwClientVersion, IntPtr pReserved, out uint pdwNegotiatedVersion, out IntPtr phClientHandle);

        [DllImport("wlanapi.dll")]
        private static extern uint WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);

        [DllImport("wlanapi.dll")]
        private static extern uint WlanEnumInterfaces(IntPtr hClientHandle, IntPtr pReserved, out IntPtr ppInterfaceList);

        [DllImport("wlanapi.dll")]
        private static extern uint WlanQueryInterface(IntPtr hClientHandle, ref Guid pInterfaceGuid, uint OpCode, IntPtr pReserved, out uint pdwDataSize, out IntPtr ppData, IntPtr pWlanOpcodeValueType);

        [DllImport("wlanapi.dll")]
        private static extern void WlanFreeMemory(IntPtr pMemory);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_INTERFACE_INFO
        {
            public Guid InterfaceGuid;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string strInterfaceDescription;
            public int isState;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DOT11_SSID
        {
            public uint uSSIDLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
            public byte[] ucSSID;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WLAN_ASSOCIATION_ATTRIBUTES
        {
            public DOT11_SSID dot11Ssid;
            public int dot11BssType;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
            public byte[] dot11Bssid;
            public int dot11PhyType;
            public uint uDot11PhyIndex;
            public uint wlanSignalQuality;
            public uint ulRxRate;
            public uint ulTxRate;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_CONNECTION_ATTRIBUTES
        {
            public int isState;
            public int wlanConnectionMode;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string strProfileName;
            public WLAN_ASSOCIATION_ATTRIBUTES wlanAssociationAttributes;
        }
    }
}
