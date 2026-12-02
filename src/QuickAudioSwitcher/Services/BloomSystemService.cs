using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Media;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Radios;

namespace QuickAudioSwitcher.Services
{
    public enum ToggleCueKind
    {
        On,
        Off,
        Switch
    }

    public enum WindowsPowerMode
    {
        Efficiency,
        Balanced,
        Performance
    }

    public sealed record PowerDetailsSnapshot(
        int BatteryPercent,
        bool IsCharging,
        bool BatterySaverActive,
        int RemainingSeconds,
        WindowsPowerMode ActivePowerMode);

    public sealed record SystemTelemetrySnapshot(
        int BatteryPercent,
        bool IsCharging,
        bool BatterySaverActive,
        int CpuPercent,
        int RamPercent,
        int DiskFreeGb,
        bool WifiEnabled,
        bool WifiConnected,
        string WifiName,
        double RamUsedGb = 0.0,
        double RamTotalGb = 0.0);

    public sealed record WifiNetworkInfo(
        string Ssid,
        int SignalPercent,
        bool IsConnected,
        bool IsSecured);

    /// <summary>
    /// Provides real Windows system telemetry (Battery, CPU, RAM, Disk, Wi-Fi, Bluetooth),
    /// coalesced non-blocking Display Brightness (Laptop WMI + Desktop DDC/CI via dxva2.dll),
    /// non-blocking Wi-Fi network scanning &amp; connection, radio toggles,
    /// Pomodoro timer formatting + synthesized harmonic WAV bell chime, and Windows URI quick launchers
    /// for the Bloom Dynamic Island.
    /// </summary>
    public static class BloomSystemService
    {
        private static readonly object _cpuLock = new();
        private static ulong _lastIdleTicks;
        private static ulong _lastTotalTicks;
        private static DateTime _lastCpuSampleUtc = DateTime.MinValue;
        private static double _smoothedCpu;
        private static bool _hasCpuSample;
        private static int _lastCpuPercent;

        private static DateTime _lastDiskCheckUtc = DateTime.MinValue;
        private static int _cachedDiskFreeGb = 64;

        // Coalesced Display Brightness state
        private static readonly object _brightnessLock = new();
        private static volatile int _cachedBrightness = 80;
        private static volatile bool _brightnessInitialized;
        private static volatile bool _brightnessUserSet;
        private static int? _pendingBrightness;
        private static bool _brightnessWriterRunning;

        // Non-blocking Wi-Fi & Network state
        private static readonly object _wifiLock = new();
        private static volatile bool _wifiRadioEnabled = true;
        private static volatile bool _wifiConnected = true;
        private static volatile string _cachedWifiName = "Wi-Fi";
        private static volatile bool _wifiInitialized;
        private static volatile bool _wifiRefreshInProgress;
        private static DateTime _lastWifiRefreshUtc = DateTime.MinValue;
        private static IReadOnlyList<WifiNetworkInfo> _cachedWifiNetworks = Array.Empty<WifiNetworkInfo>();

        // Non-blocking Bluetooth Radio state
        private static readonly object _btLock = new();
        private static volatile bool _btRadioEnabled = true;
        private static volatile bool _btInitialized;
        private static volatile bool _btUserToggled;
        private static DateTime _lastBtCheckUtc = DateTime.MinValue;

        public static SystemTelemetrySnapshot GetTelemetrySnapshot()
        {
            (int batteryPercent, bool isCharging, bool batterySaver) = ReadBatteryStatus();
            int cpuPercent = ReadCpuPercent();
            (int ramPercent, double ramUsedGb, double ramTotalGb) = ReadRamDetails();
            int diskFreeGb = ReadDiskFreeGb();
            (bool wifiEnabled, bool wifiConnected, string wifiName) = ReadNetworkStatus();

            return new SystemTelemetrySnapshot(
                BatteryPercent: batteryPercent,
                IsCharging: isCharging,
                BatterySaverActive: batterySaver,
                CpuPercent: cpuPercent,
                RamPercent: ramPercent,
                DiskFreeGb: diskFreeGb,
                WifiEnabled: wifiEnabled,
                WifiConnected: wifiConnected,
                WifiName: wifiName,
                RamUsedGb: ramUsedGb,
                RamTotalGb: ramTotalGb);
        }

        // ------------------------------------------------------------------ 1. Coalesced Display Brightness (WMI + DDC/CI)

        public static int GetBrightness()
        {
            if (!_brightnessInitialized)
            {
                _brightnessInitialized = true;
                _ = Task.Run(TryReadHardwareBrightness);
            }
            return Math.Clamp(_cachedBrightness, 0, 100);
        }

        public static void SetBrightness(int percent)
        {
            int clamped = Math.Clamp(percent, 0, 100);
            _brightnessUserSet = true;
            _cachedBrightness = clamped;
            _brightnessInitialized = true;

            lock (_brightnessLock)
            {
                _pendingBrightness = clamped;
                if (_brightnessWriterRunning)
                {
                    return;
                }
                _brightnessWriterRunning = true;
            }

            _ = Task.Run(BrightnessWriterLoop);
        }

        private static async Task BrightnessWriterLoop()
        {
            try
            {
                while (true)
                {
                    int target;
                    lock (_brightnessLock)
                    {
                        if (!_pendingBrightness.HasValue)
                        {
                            _brightnessWriterRunning = false;
                            return;
                        }
                        target = _pendingBrightness.Value;
                        _pendingBrightness = null;
                    }

                    TrySetHardwareBrightness(target);

                    await Task.Delay(40).ConfigureAwait(false);
                }
            }
            catch
            {
                lock (_brightnessLock)
                {
                    _brightnessWriterRunning = false;
                }
            }
        }

        private static void TryReadHardwareBrightness()
        {
            if (TryReadWmiBrightness(out int wmiValue))
            {
                if (!_brightnessUserSet)
                {
                    _cachedBrightness = Math.Clamp(wmiValue, 0, 100);
                }
                return;
            }

            if (TryReadDdcBrightness(out int ddcValue))
            {
                if (!_brightnessUserSet)
                {
                    _cachedBrightness = Math.Clamp(ddcValue, 0, 100);
                }
            }
        }

        private static void TrySetHardwareBrightness(int percent)
        {
            bool wmiSuccess = TrySetWmiBrightness(percent);
            if (!wmiSuccess)
            {
                TrySetDdcBrightness(percent);
            }
        }

        private static void ReleaseComObjectSafe(object? comObj)
        {
            if (comObj != null && Marshal.IsComObject(comObj))
            {
                try { Marshal.ReleaseComObject(comObj); }
                catch { }
            }
        }

        private static bool TryReadWmiBrightness(out int brightness)
        {
            brightness = _cachedBrightness;
            object? locator = null;
            object? scope = null;
            object? items = null;
            try
            {
                Type? locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
                if (locatorType == null) return false;

                locator = Activator.CreateInstance(locatorType);
                if (locator == null) return false;

                scope = locatorType.InvokeMember(
                    "ConnectServer",
                    BindingFlags.InvokeMethod,
                    null,
                    locator,
                    new object[] { ".", @"root\WMI" });
                if (scope == null) return false;

                items = scope.GetType().InvokeMember(
                    "ExecQuery",
                    BindingFlags.InvokeMethod,
                    null,
                    scope,
                    new object[] { "SELECT CurrentBrightness FROM WmiMonitorBrightness" });

                if (items is IEnumerable enumerable)
                {
                    foreach (object item in enumerable)
                    {
                        try
                        {
                            object? val = item.GetType().InvokeMember(
                                "CurrentBrightness",
                                BindingFlags.GetProperty,
                                null,
                                item,
                                null);
                            if (val != null)
                            {
                                brightness = Math.Clamp(Convert.ToInt32(val), 0, 100);
                                return true;
                            }
                        }
                        finally
                        {
                            ReleaseComObjectSafe(item);
                        }
                    }
                }
            }
            catch
            {
                // Desktop monitors without WMI brightness support fall back to DDC/CI
            }
            finally
            {
                ReleaseComObjectSafe(items);
                ReleaseComObjectSafe(scope);
                ReleaseComObjectSafe(locator);
            }
            return false;
        }

        private static bool TrySetWmiBrightness(int percent)
        {
            object? locator = null;
            object? scope = null;
            object? items = null;
            try
            {
                Type? locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
                if (locatorType == null) return false;

                locator = Activator.CreateInstance(locatorType);
                if (locator == null) return false;

                scope = locatorType.InvokeMember(
                    "ConnectServer",
                    BindingFlags.InvokeMethod,
                    null,
                    locator,
                    new object[] { ".", @"root\WMI" });
                if (scope == null) return false;

                items = scope.GetType().InvokeMember(
                    "ExecQuery",
                    BindingFlags.InvokeMethod,
                    null,
                    scope,
                    new object[] { "SELECT * FROM WmiMonitorBrightnessMethods" });

                if (items is IEnumerable enumerable)
                {
                    foreach (object item in enumerable)
                    {
                        try
                        {
                            item.GetType().InvokeMember(
                                "WmiSetBrightness",
                                BindingFlags.InvokeMethod,
                                null,
                                item,
                                new object[] { (int)1, (int)Math.Clamp(percent, 0, 100) });
                            return true;
                        }
                        finally
                        {
                            ReleaseComObjectSafe(item);
                        }
                    }
                }
            }
            catch
            {
                // Desktop monitors without WMI brightness support fall back to DDC/CI
            }
            finally
            {
                ReleaseComObjectSafe(items);
                ReleaseComObjectSafe(scope);
                ReleaseComObjectSafe(locator);
            }
            return false;
        }

        private static bool TryReadDdcBrightness(out int brightness)
        {
            brightness = _cachedBrightness;
            try
            {
                nint hMonitor = MonitorFromPoint(new POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTOPRIMARY);
                if (hMonitor == 0) return false;

                if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0 || count > 16)
                    return false;

                var monitors = new PHYSICAL_MONITOR[count];
                if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
                    return false;

                try
                {
                    for (int i = 0; i < monitors.Length; i++)
                    {
                        if (monitors[i].hPhysicalMonitor != 0 &&
                            GetMonitorBrightness(monitors[i].hPhysicalMonitor, out uint min, out uint cur, out uint max) &&
                            max > min)
                        {
                            double ratio = (double)(cur - min) / (max - min);
                            brightness = Math.Clamp((int)Math.Round(ratio * 100.0), 0, 100);
                            return true;
                        }
                    }
                }
                finally
                {
                    DestroyPhysicalMonitors(count, monitors);
                }
            }
            catch
            {
            }
            return false;
        }

        private static bool TrySetDdcBrightness(int percent)
        {
            bool anySucceeded = false;
            try
            {
                nint hMonitor = MonitorFromPoint(new POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTOPRIMARY);
                if (hMonitor == 0) return false;

                if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0 || count > 16)
                    return false;

                var monitors = new PHYSICAL_MONITOR[count];
                if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
                    return false;

                try
                {
                    uint targetPct = (uint)Math.Clamp(percent, 0, 100);
                    for (int i = 0; i < monitors.Length; i++)
                    {
                        nint handle = monitors[i].hPhysicalMonitor;
                        if (handle == 0) continue;

                        uint writeVal = targetPct;
                        if (GetMonitorBrightness(handle, out uint min, out _, out uint max) && max > min)
                        {
                            writeVal = min + (uint)Math.Round((targetPct / 100.0) * (max - min));
                        }

                        if (SetMonitorBrightness(handle, writeVal))
                        {
                            anySucceeded = true;
                        }
                    }
                }
                finally
                {
                    DestroyPhysicalMonitors(count, monitors);
                }
            }
            catch
            {
            }
            return anySucceeded;
        }

        // ------------------------------------------------------------------ 2. Real Wi-Fi SSID, Nearby Networks & Radio Toggle

        public static IReadOnlyList<WifiNetworkInfo> GetAvailableWifiNetworks()
        {
            if (!_wifiInitialized)
            {
                RefreshWifiNetworksAsync();
            }

            IReadOnlyList<WifiNetworkInfo> list = _cachedWifiNetworks;
            if (list.Count > 0)
            {
                return list;
            }

            if (_wifiRadioEnabled && _wifiConnected && !string.IsNullOrWhiteSpace(_cachedWifiName) &&
                !string.Equals(_cachedWifiName, "Disconnected", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(_cachedWifiName, "Offline", StringComparison.OrdinalIgnoreCase))
            {
                return new[]
                {
                    new WifiNetworkInfo(_cachedWifiName, 100, IsConnected: true, IsSecured: true)
                };
            }

            return Array.Empty<WifiNetworkInfo>();
        }

        public static void ForceRefreshAllHardwareAsync(Action? onCompleted = null)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    _brightnessUserSet = false;
                    TryReadHardwareBrightness();
                    _btUserToggled = false;
                    RefreshBluetoothRadioStateWorker();
                    RefreshWifiStateWorker();
                }
                catch
                {
                }
                finally
                {
                    try { onCompleted?.Invoke(); } catch { }
                }
            });
        }

        public static void RefreshWifiNetworksAsync(Action? onUpdated = null)
        {
            _wifiInitialized = true;
            if (_wifiRefreshInProgress && onUpdated == null)
            {
                return;
            }

            _wifiRefreshInProgress = true;
            _lastWifiRefreshUtc = DateTime.UtcNow;

            _ = Task.Run(() =>
            {
                try
                {
                    RefreshWifiStateWorker();
                }
                catch
                {
                }
                finally
                {
                    _wifiRefreshInProgress = false;
                    try { onUpdated?.Invoke(); } catch { }
                }
            });
        }

        public static void ToggleWifiRadio(bool? targetState = null, Action? onCompleted = null)
        {
            bool next = targetState ?? !_wifiRadioEnabled;
            _wifiRadioEnabled = next;
            if (!next)
            {
                _wifiConnected = false;
                _cachedWifiName = "Off";
            }
            else if (string.Equals(_cachedWifiName, "Off", StringComparison.OrdinalIgnoreCase))
            {
                _cachedWifiName = "Wi-Fi";
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    // Native WinRT Radio API toggles Wi-Fi instantaneously (<50ms) without Admin elevation.
                    bool ok = await TrySetWinRtRadioStateAsync(RadioKind.WiFi, next).ConfigureAwait(false);
                    if (!ok)
                    {
                        string adminState = next ? "enabled" : "disabled";
                        var (exitCode, output) = RunCommandOutput("netsh", $"interface set interface name=\"Wi-Fi\" admin={adminState}", 2500);
                        if (exitCode != 0 && (output.Contains("elevation", StringComparison.OrdinalIgnoreCase) ||
                                              output.Contains("administrator", StringComparison.OrdinalIgnoreCase) ||
                                              output.Contains("access is denied", StringComparison.OrdinalIgnoreCase)))
                        {
                            OpenUri("ms-settings:network-wifi");
                        }
                    }
                    await Task.Delay(250).ConfigureAwait(false);
                    RefreshWifiStateWorker();
                }
                catch
                {
                }
                finally
                {
                    try { onCompleted?.Invoke(); } catch { }
                }
            });
        }

        public static void ConnectWifiNetwork(string ssid, Action? onCompleted = null)
        {
            if (string.IsNullOrWhiteSpace(ssid))
            {
                try { onCompleted?.Invoke(); } catch { }
                return;
            }

            string cleanSsid = ssid.Trim();
            _wifiRadioEnabled = true;
            _wifiConnected = true;
            _cachedWifiName = cleanSsid;

            _ = Task.Run(() =>
            {
                try
                {
                    string safeArg = cleanSsid.Replace("\"", "");
                    var (exitCode, output) = RunCommandOutput("netsh", $"wlan connect name=\"{safeArg}\"", 4000);
                    if (exitCode != 0 ||
                        output.Contains("no profile", StringComparison.OrdinalIgnoreCase) ||
                        output.Contains("not found", StringComparison.OrdinalIgnoreCase))
                    {
                        OpenUri("ms-availablenetworks:");
                    }
                    RefreshWifiStateWorker();
                }
                catch
                {
                }
                finally
                {
                    try { onCompleted?.Invoke(); } catch { }
                }
            });
        }

        private static (bool Enabled, bool Connected, string Name) ReadNetworkStatus()
        {
            DateTime now = DateTime.UtcNow;
            if (!_wifiInitialized)
            {
                _wifiInitialized = true;
                SeedFastNetworkInterfaceSnapshot();
                RefreshWifiNetworksAsync();
            }
            else if (!_wifiRefreshInProgress && (now - _lastWifiRefreshUtc).TotalSeconds >= 4.0)
            {
                RefreshWifiNetworksAsync();
            }

            if (!_wifiRadioEnabled)
            {
                return (false, false, "Off");
            }

            return (_wifiRadioEnabled, _wifiConnected, _cachedWifiName);
        }

        private static void SeedFastNetworkInterfaceSnapshot()
        {
            try
            {
                NetworkInterface[] interfaces = NetworkInterface.GetAllNetworkInterfaces();
                bool anyWifiFound = false;
                string? activeEthernetName = null;

                foreach (NetworkInterface ni in interfaces)
                {
                    if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                        continue;

                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                    {
                        anyWifiFound = true;
                        if (ni.OperationalStatus == OperationalStatus.Up)
                        {
                            _wifiRadioEnabled = true;
                            _wifiConnected = true;
                            if (string.IsNullOrWhiteSpace(_cachedWifiName) || _cachedWifiName == "Wi-Fi")
                            {
                                _cachedWifiName = string.IsNullOrWhiteSpace(ni.Name) ? "Wi-Fi" : ni.Name;
                            }
                            return;
                        }
                    }
                    else if (ni.OperationalStatus == OperationalStatus.Up && activeEthernetName == null)
                    {
                        activeEthernetName = string.IsNullOrWhiteSpace(ni.Name) ? "Ethernet" : ni.Name;
                    }
                }

                if (activeEthernetName != null)
                {
                    _wifiRadioEnabled = true;
                    _wifiConnected = true;
                    _cachedWifiName = activeEthernetName;
                    return;
                }

                if (anyWifiFound)
                {
                    _wifiRadioEnabled = true;
                    _wifiConnected = false;
                    _cachedWifiName = "Disconnected";
                }
            }
            catch
            {
            }
        }

        private static void RefreshWifiStateWorker()
        {
            string? connectedSsid = null;
            int connectedSignal = 100;
            bool radioOffDetected = false;
            bool interfaceFound = false;
            bool interfaceConnected = false;

            bool? winRtWifiOn = TryReadWinRtRadioStateAsync(RadioKind.WiFi).GetAwaiter().GetResult();
            if (winRtWifiOn.HasValue && !winRtWifiOn.Value)
            {
                radioOffDetected = true;
            }

            var (ifExit, ifOutput) = RunCommandOutput("netsh", "wlan show interfaces", 2500);
            if (ifExit == 0 && !string.IsNullOrWhiteSpace(ifOutput))
            {
                string[] lines = ifOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string rawLine in lines)
                {
                    string line = rawLine.Trim();
                    if (line.StartsWith("Radio status", StringComparison.OrdinalIgnoreCase) ||
                        line.StartsWith("Software Off", StringComparison.OrdinalIgnoreCase) ||
                        line.StartsWith("Hardware Off", StringComparison.OrdinalIgnoreCase))
                    {
                        if (line.Contains("Off", StringComparison.OrdinalIgnoreCase))
                        {
                            radioOffDetected = true;
                        }
                    }

                    int colon = line.IndexOf(':');
                    if (colon <= 0) continue;

                    string key = line[..colon].Trim();
                    string val = line[(colon + 1)..].Trim();
                    if (string.IsNullOrEmpty(val)) continue;

                    if (key.Equals("Name", StringComparison.OrdinalIgnoreCase))
                    {
                        interfaceFound = true;
                    }
                    else if (key.Equals("State", StringComparison.OrdinalIgnoreCase))
                    {
                        interfaceFound = true;
                        if (val.Equals("connected", StringComparison.OrdinalIgnoreCase))
                        {
                            interfaceConnected = true;
                        }
                    }
                    else if (key.Equals("SSID", StringComparison.OrdinalIgnoreCase))
                    {
                        // Avoid matching BSSID
                        connectedSsid = val;
                    }
                    else if (key.Equals("Signal", StringComparison.OrdinalIgnoreCase))
                    {
                        string pctStr = val.TrimEnd('%').Trim();
                        if (int.TryParse(pctStr, out int sig))
                        {
                            connectedSignal = Math.Clamp(sig, 0, 100);
                        }
                    }
                }
            }

            var networksBySsid = new Dictionary<string, WifiNetworkInfo>(StringComparer.OrdinalIgnoreCase);

            var (netExit, netOutput) = RunCommandOutput("netsh", "wlan show networks mode=bssid", 3000);
            if (netExit == 0 && !string.IsNullOrWhiteSpace(netOutput))
            {
                string? currentSsid = null;
                bool currentSecured = true;
                int currentBestSignal = 0;

                void CommitCurrent()
                {
                    if (string.IsNullOrWhiteSpace(currentSsid)) return;
                    bool isConn = !string.IsNullOrWhiteSpace(connectedSsid) &&
                                  string.Equals(currentSsid, connectedSsid, StringComparison.OrdinalIgnoreCase);
                    int sig = currentBestSignal > 0 ? currentBestSignal : (isConn ? connectedSignal : 65);
                    if (networksBySsid.TryGetValue(currentSsid, out var existing))
                    {
                        networksBySsid[currentSsid] = new WifiNetworkInfo(
                            currentSsid,
                            Math.Max(existing.SignalPercent, sig),
                            existing.IsConnected || isConn,
                            existing.IsSecured || currentSecured);
                    }
                    else
                    {
                        networksBySsid[currentSsid] = new WifiNetworkInfo(
                            currentSsid,
                            sig,
                            isConn,
                            currentSecured);
                    }
                }

                string[] lines = netOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string rawLine in lines)
                {
                    string line = rawLine.Trim();
                    int colon = line.IndexOf(':');
                    if (colon <= 0) continue;

                    string key = line[..colon].Trim();
                    string val = line[(colon + 1)..].Trim();

                    if (key.StartsWith("SSID ", StringComparison.OrdinalIgnoreCase))
                    {
                        CommitCurrent();
                        currentSsid = string.IsNullOrWhiteSpace(val) ? null : val;
                        currentSecured = true;
                        currentBestSignal = 0;
                    }
                    else if (key.Equals("Authentication", StringComparison.OrdinalIgnoreCase))
                    {
                        if (val.Equals("Open", StringComparison.OrdinalIgnoreCase))
                        {
                            currentSecured = false;
                        }
                    }
                    else if (key.Equals("Signal", StringComparison.OrdinalIgnoreCase))
                    {
                        string pctStr = val.TrimEnd('%').Trim();
                        if (int.TryParse(pctStr, out int sig))
                        {
                            currentBestSignal = Math.Max(currentBestSignal, Math.Clamp(sig, 0, 100));
                        }
                    }
                }
                CommitCurrent();
            }

            if (!string.IsNullOrWhiteSpace(connectedSsid))
            {
                if (networksBySsid.TryGetValue(connectedSsid, out var existingConn))
                {
                    networksBySsid[connectedSsid] = existingConn with
                    {
                        IsConnected = true,
                        SignalPercent = Math.Max(existingConn.SignalPercent, connectedSignal)
                    };
                }
                else
                {
                    networksBySsid[connectedSsid] = new WifiNetworkInfo(
                        connectedSsid,
                        connectedSignal,
                        IsConnected: true,
                        IsSecured: true);
                }
            }

            var orderedNetworks = networksBySsid.Values
                .OrderByDescending(n => n.IsConnected)
                .ThenByDescending(n => n.SignalPercent)
                .ThenBy(n => n.Ssid, StringComparer.OrdinalIgnoreCase)
                .ToList();

            lock (_wifiLock)
            {
                if (radioOffDetected)
                {
                    _wifiRadioEnabled = false;
                    _wifiConnected = false;
                    _cachedWifiName = "Off";
                }
                else if (interfaceConnected && !string.IsNullOrWhiteSpace(connectedSsid))
                {
                    _wifiRadioEnabled = true;
                    _wifiConnected = true;
                    _cachedWifiName = connectedSsid;
                }
                else if (interfaceFound && !interfaceConnected)
                {
                    _wifiConnected = false;
                    _cachedWifiName = _wifiRadioEnabled ? "Disconnected" : "Off";
                }
                else
                {
                    SeedFastNetworkInterfaceSnapshot();
                }

                if (orderedNetworks.Count > 0 || !_wifiConnected)
                {
                    _cachedWifiNetworks = orderedNetworks;
                }
            }
        }

        // ------------------------------------------------------------------ 3. Real Bluetooth Radio Status & Toggle

        private static async Task<bool> TrySetWinRtRadioStateAsync(RadioKind kind, bool targetOn)
        {
            try
            {
                var access = await Radio.RequestAccessAsync();
                if (access != RadioAccessStatus.Allowed) return false;
                var radios = await Radio.GetRadiosAsync();
                bool changed = false;
                foreach (var r in radios)
                {
                    if (r.Kind != kind) continue;
                    var res = await r.SetStateAsync(targetOn ? RadioState.On : RadioState.Off);
                    if (res == RadioAccessStatus.Allowed) changed = true;
                }
                return changed;
            }
            catch
            {
                return false;
            }
        }

        private static async Task<bool?> TryReadWinRtRadioStateAsync(RadioKind kind)
        {
            try
            {
                var radios = await Radio.GetRadiosAsync();
                foreach (var r in radios)
                {
                    if (r.Kind == kind) return r.State == RadioState.On;
                }
            }
            catch
            {
            }
            return null;
        }

        public static bool IsBluetoothRadioEnabled()
        {
            DateTime now = DateTime.UtcNow;
            if (!_btInitialized || (now - _lastBtCheckUtc).TotalSeconds >= 4.0)
            {
                _btInitialized = true;
                _lastBtCheckUtc = now;
                _ = Task.Run(RefreshBluetoothRadioStateWorker);
            }
            return _btRadioEnabled;
        }

        public static void ToggleBluetoothRadio(bool? targetState = null, Action? onCompleted = null)
        {
            bool next = targetState ?? !_btRadioEnabled;
            _btUserToggled = true;
            _btInitialized = true;
            _btRadioEnabled = next;
            _lastBtCheckUtc = DateTime.UtcNow;

            _ = Task.Run(async () =>
            {
                try
                {
                    // Native WinRT Radio API toggles Bluetooth instantaneously (<50ms) without spawning PowerShell.
                    bool ok = await TrySetWinRtRadioStateAsync(RadioKind.Bluetooth, next).ConfigureAwait(false);
                    if (!ok)
                    {
                        OpenUri("ms-settings:bluetooth");
                    }
                    await Task.Delay(200).ConfigureAwait(false);
                    bool? actual = await TryReadWinRtRadioStateAsync(RadioKind.Bluetooth).ConfigureAwait(false);
                    if (actual.HasValue)
                    {
                        _btRadioEnabled = actual.Value;
                    }
                    _btUserToggled = false;
                    _lastBtCheckUtc = DateTime.UtcNow;
                }
                catch
                {
                    _btUserToggled = false;
                }
                finally
                {
                    try { onCompleted?.Invoke(); } catch { }
                }
            });
        }

        private static void RefreshBluetoothRadioStateWorker()
        {
            try
            {
                if (_btUserToggled) return;
                bool? winRtState = TryReadWinRtRadioStateAsync(RadioKind.Bluetooth).GetAwaiter().GetResult();
                if (winRtState.HasValue)
                {
                    _btRadioEnabled = winRtState.Value;
                    return;
                }

                BLUETOOTH_FIND_RADIO_PARAMS findParams = new()
                {
                    dwSize = (uint)Marshal.SizeOf<BLUETOOTH_FIND_RADIO_PARAMS>()
                };

                nint hFind = BluetoothFindFirstRadio(ref findParams, out nint hRadio);
                if (hFind != 0 && hRadio != 0)
                {
                    try
                    {
                        _btRadioEnabled = BluetoothIsConnectable(hRadio);
                    }
                    finally
                    {
                        CloseHandle(hRadio);
                        BluetoothFindRadioClose(hFind);
                    }
                }
                else
                {
                    _btRadioEnabled = false;
                }
            }
            catch
            {
            }
        }

        // ------------------------------------------------------------------ Timer, Audio Chime & URI Helpers

        public static string FormatTimerClock(int totalSeconds)
        {
            int clamped = Math.Max(0, totalSeconds);
            int hours = clamped / 3600;
            int minutes = (clamped % 3600) / 60;
            int seconds = clamped % 60;

            return hours > 0
                ? $"{hours}:{minutes:D2}:{seconds:D2}"
                : $"{minutes:D2}:{seconds:D2}";
        }

        public static void PlayTimerChime()
        {
            _ = Task.Run(() =>
            {
                try
                {
                    byte[] wavBytes = SynthesizeTwoNoteBellWav();
                    using var ms = new MemoryStream(wavBytes);
                    using var player = new SoundPlayer(ms);
                    player.PlaySync();
                }
                catch
                {
                    // Fallback: ignore audio playback errors on headless/muted systems
                }
            });
        }

        public static void OpenUri(string uri)
        {
            if (string.IsNullOrWhiteSpace(uri)) return;
            try
            {
                Process.Start(new ProcessStartInfo(uri)
                {
                    UseShellExecute = true
                });
            }
            catch
            {
                // Ignore if URI handler is unavailable
            }
        }

        private static (int ExitCode, string Output) RunCommandOutput(string fileName, string arguments, int timeoutMs)
        {
            try
            {
                var psi = new ProcessStartInfo(fileName, arguments)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8
                };

                using var proc = Process.Start(psi);
                if (proc == null) return (-1, string.Empty);

                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(timeoutMs))
                {
                    try { proc.Kill(); } catch { }
                }

                return (proc.HasExited ? proc.ExitCode : -1, stdout + "\n" + stderr);
            }
            catch
            {
                return (-1, string.Empty);
            }
        }

        // ------------------------------------------------------------------ Battery, CPU, RAM, Disk Telemetry

        private static (int Percent, bool IsCharging, bool BatterySaver) ReadBatteryStatus()
        {
            try
            {
                if (GetSystemPowerStatus(out SYSTEM_POWER_STATUS status))
                {
                    int pct = status.BatteryLifePercent == 255
                        ? 100
                        : Math.Clamp((int)status.BatteryLifePercent, 0, 100);
                    bool isCharging = status.ACLineStatus == 1 || (status.BatteryFlag & 8) != 0;
                    bool batterySaver = status.SystemStatusFlag == 1;
                    return (pct, isCharging, batterySaver);
                }
            }
            catch
            {
            }
            return (100, true, false);
        }

        private static int ReadCpuPercent()
        {
            try
            {
                DateTime now = DateTime.UtcNow;
                lock (_cpuLock)
                {
                    // Enforce a >= 800ms sampling window so rapid UI calls (layout/SizeChanged/Morph)
                    // never shrink the delta to 1-15ms and cause wild aliasing spikes.
                    if (_lastTotalTicks != 0 && (now - _lastCpuSampleUtc).TotalMilliseconds < 800.0)
                    {
                        return _lastCpuPercent;
                    }

                    if (GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime))
                    {
                        ulong idle = FileTimeToUlong(idleTime);
                        ulong kernel = FileTimeToUlong(kernelTime);
                        ulong user = FileTimeToUlong(userTime);
                        ulong total = kernel + user;

                        if (_lastTotalTicks != 0 && total > _lastTotalTicks)
                        {
                            ulong totalDiff = total - _lastTotalTicks;
                            ulong idleDiff = idle >= _lastIdleTicks ? idle - _lastIdleTicks : 0;
                            ulong busyDiff = totalDiff > idleDiff ? totalDiff - idleDiff : 0;
                            double raw = Math.Clamp((double)busyDiff * 100.0 / totalDiff, 0.0, 100.0);
                            _smoothedCpu = _hasCpuSample ? (_smoothedCpu * 0.45 + raw * 0.55) : raw;
                            _hasCpuSample = true;
                            _lastCpuPercent = Math.Clamp((int)Math.Round(_smoothedCpu), 0, 100);
                        }

                        _lastIdleTicks = idle;
                        _lastTotalTicks = total;
                        _lastCpuSampleUtc = now;
                        return _lastCpuPercent;
                    }
                }
            }
            catch
            {
            }
            return _lastCpuPercent;
        }

        private static (int Percent, double UsedGb, double TotalGb) ReadRamDetails()
        {
            try
            {
                MEMORYSTATUSEX mem = new()
                {
                    dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>()
                };
                if (GlobalMemoryStatusEx(ref mem))
                {
                    const double bytesPerGb = 1024.0 * 1024.0 * 1024.0;
                    double totalGb = mem.ullTotalPhys / bytesPerGb;
                    double availGb = mem.ullAvailPhys / bytesPerGb;
                    double usedGb = Math.Max(0.0, totalGb - availGb);
                    return (Math.Clamp((int)mem.dwMemoryLoad, 0, 100), usedGb, totalGb);
                }
            }
            catch
            {
            }
            return (45, 0.0, 0.0);
        }

        private static int ReadDiskFreeGb()
        {
            DateTime now = DateTime.UtcNow;
            if ((now - _lastDiskCheckUtc).TotalSeconds < 30)
            {
                return _cachedDiskFreeGb;
            }

            try
            {
                string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
                var drive = new DriveInfo(sysRoot);
                if (drive.IsReady)
                {
                    _cachedDiskFreeGb = Math.Max(0, (int)(drive.AvailableFreeSpace / (1024L * 1024L * 1024L)));
                    _lastDiskCheckUtc = now;
                }
            }
            catch
            {
            }
            return _cachedDiskFreeGb;
        }

        private static byte[] SynthesizeTwoNoteBellWav()
        {
            const int sampleRate = 44100;
            const double durationSeconds = 0.9;
            int numSamples = (int)(sampleRate * durationSeconds);
            int dataSize = numSamples * 2; // 16-bit mono PCM

            using var ms = new MemoryStream(44 + dataSize);
            using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

            // RIFF WAV header
            bw.Write(Encoding.ASCII.GetBytes("RIFF"));
            bw.Write(36 + dataSize);
            bw.Write(Encoding.ASCII.GetBytes("WAVE"));
            bw.Write(Encoding.ASCII.GetBytes("fmt "));
            bw.Write(16); // PCM chunk size
            bw.Write((short)1); // AudioFormat = 1 (PCM)
            bw.Write((short)1); // NumChannels = 1
            bw.Write(sampleRate);
            bw.Write(sampleRate * 2); // ByteRate
            bw.Write((short)2); // BlockAlign
            bw.Write((short)16); // BitsPerSample
            bw.Write(Encoding.ASCII.GetBytes("data"));
            bw.Write(dataSize);

            // Two-note harmonic bell: C6 (1046.5 Hz) at t=0.0s, G6 (1568.0 Hz) at t=0.18s
            for (int i = 0; i < numSamples; i++)
            {
                double t = (double)i / sampleRate;
                double sample = 0.0;

                // Note 1: C6 + octave overtone with exponential decay
                double env1 = Math.Exp(-t * 5.5) * Math.Min(1.0, t / 0.008);
                sample += env1 * (0.65 * Math.Sin(2.0 * Math.PI * 1046.50 * t) +
                                  0.25 * Math.Sin(2.0 * Math.PI * 2093.00 * t));

                // Note 2: G6 + harmonic overtone starting at 0.18s
                if (t >= 0.18)
                {
                    double t2 = t - 0.18;
                    double env2 = Math.Exp(-t2 * 4.8) * Math.Min(1.0, t2 / 0.008);
                    sample += env2 * (0.75 * Math.Sin(2.0 * Math.PI * 1567.98 * t2) +
                                      0.20 * Math.Sin(2.0 * Math.PI * 3135.96 * t2));
                }

                double scaled = Math.Clamp(sample * 0.45, -0.98, 0.98);
                short pcm = (short)(scaled * short.MaxValue);
                bw.Write(pcm);
            }

            bw.Flush();
            return ms.ToArray();
        }

        private static ulong FileTimeToUlong(FILETIME ft)
        {
            return ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;
        }

        // ------------------------------------------------------------------ Win32 & DDC/CI & Bluetooth P/Invoke

        private const uint MONITOR_DEFAULTTOPRIMARY = 1;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PHYSICAL_MONITOR
        {
            public nint hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szPhysicalMonitorDescription;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BLUETOOTH_FIND_RADIO_PARAMS
        {
            public uint dwSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint dwLowDateTime;
            public uint dwHighDateTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("user32.dll")]
        private static extern nint MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint hMonitor, out uint pdwNumberOfPhysicalMonitors);

        [DllImport("dxva2.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool GetPhysicalMonitorsFromHMONITOR(nint hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetMonitorBrightness(nint hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool SetMonitorBrightness(nint hMonitor, uint dwNewBrightness);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

        [DllImport("BluetoothApis.dll", SetLastError = true)]
        private static extern nint BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS pbtfrp, out nint phRadio);

        [DllImport("BluetoothApis.dll", SetLastError = true)]
        private static extern bool BluetoothFindRadioClose(nint hFind);

        [DllImport("BluetoothApis.dll", SetLastError = true)]
        private static extern bool BluetoothIsConnectable(nint hRadio);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(nint hObject);

        private static readonly Guid GuidPowerOverlayEfficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
        private static readonly Guid GuidPowerOverlayBalanced = Guid.Empty;
        private static readonly Guid GuidPowerOverlayPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");

        public static PowerDetailsSnapshot GetPowerDetails()
        {
            int pct = 100;
            bool isCharging = true;
            bool batterySaver = false;
            int remainingSeconds = -1;

            try
            {
                if (GetSystemPowerStatus(out SYSTEM_POWER_STATUS status))
                {
                    pct = status.BatteryLifePercent == 255
                        ? 100
                        : Math.Clamp((int)status.BatteryLifePercent, 0, 100);
                    isCharging = status.ACLineStatus == 1 || (status.BatteryFlag & 8) != 0;
                    batterySaver = status.SystemStatusFlag == 1;
                    remainingSeconds = !isCharging && status.BatteryLifeTime > 0 ? status.BatteryLifeTime : -1;
                }
            }
            catch
            {
            }

            WindowsPowerMode mode = WindowsPowerMode.Balanced;
            try
            {
                Guid active = Guid.Empty;
                uint rc = PowerGetActualOverlayScheme(out active);
                if (rc != 0)
                {
                    rc = PowerGetEffectiveOverlayScheme(out active);
                }
                if (rc == 0)
                {
                    if (active == GuidPowerOverlayEfficiency) mode = WindowsPowerMode.Efficiency;
                    else if (active == GuidPowerOverlayPerformance) mode = WindowsPowerMode.Performance;
                    else mode = WindowsPowerMode.Balanced;
                }
            }
            catch
            {
            }

            return new PowerDetailsSnapshot(pct, isCharging, batterySaver, remainingSeconds, mode);
        }

        public static bool SetWindowsPowerMode(WindowsPowerMode mode)
        {
            try
            {
                Guid target = mode switch
                {
                    WindowsPowerMode.Efficiency => GuidPowerOverlayEfficiency,
                    WindowsPowerMode.Performance => GuidPowerOverlayPerformance,
                    _ => GuidPowerOverlayBalanced
                };
                return PowerSetActiveOverlayScheme(ref target) == 0;
            }
            catch
            {
                return false;
            }
        }

        private static byte[]? _cueOnWav;
        private static byte[]? _cueOffWav;
        private static byte[]? _cueSwitchWav;

        /// <summary>
        /// Plays a crisp, tactile ~45ms mechanical/haptic click ("tạch") cue (non-blocking) for On/Off/Switch feedback.
        /// </summary>
        public static void PlayToggleCue(ToggleCueKind kind)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    byte[] wavBytes = kind switch
                    {
                        ToggleCueKind.On => _cueOnWav ??= SynthesizeTactileClickWav(
                            durationSeconds: 0.048, clickFreq: 2150.0, bodyStartFreq: 340.0, bodyEndFreq: 165.0,
                            bodyDecay: 92.0, clickDecay: 420.0, noiseMix: 0.30, peakGain: 0.34, seed: 101),
                        ToggleCueKind.Off => _cueOffWav ??= SynthesizeTactileClickWav(
                            durationSeconds: 0.046, clickFreq: 1180.0, bodyStartFreq: 215.0, bodyEndFreq: 105.0,
                            bodyDecay: 102.0, clickDecay: 380.0, noiseMix: 0.22, peakGain: 0.32, seed: 202),
                        _ => _cueSwitchWav ??= SynthesizeTactileClickWav(
                            durationSeconds: 0.036, clickFreq: 1580.0, bodyStartFreq: 270.0, bodyEndFreq: 145.0,
                            bodyDecay: 122.0, clickDecay: 460.0, noiseMix: 0.26, peakGain: 0.28, seed: 303)
                    };
                    using var ms = new MemoryStream(wavBytes);
                    using var player = new SoundPlayer(ms);
                    player.PlaySync();
                }
                catch
                {
                }
            });
        }

        /// <summary>
        /// Synthesizes a dry, hardware-like mechanical switch / haptic "tạch" (no musical sustain):
        /// sharp filtered micro-transient click + fast pitch-dropping damped body thock.
        /// </summary>
        private static byte[] SynthesizeTactileClickWav(
            double durationSeconds,
            double clickFreq,
            double bodyStartFreq,
            double bodyEndFreq,
            double bodyDecay,
            double clickDecay,
            double noiseMix,
            double peakGain,
            int seed)
        {
            const int sampleRate = 44100;
            int numSamples = (int)(sampleRate * durationSeconds);
            int dataSize = numSamples * 2;

            using var ms = new MemoryStream(44 + dataSize);
            using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

            bw.Write(Encoding.ASCII.GetBytes("RIFF"));
            bw.Write(36 + dataSize);
            bw.Write(Encoding.ASCII.GetBytes("WAVE"));
            bw.Write(Encoding.ASCII.GetBytes("fmt "));
            bw.Write(16);
            bw.Write((short)1);
            bw.Write((short)1);
            bw.Write(sampleRate);
            bw.Write(sampleRate * 2);
            bw.Write((short)2);
            bw.Write((short)16);
            bw.Write(Encoding.ASCII.GetBytes("data"));
            bw.Write(dataSize);

            var rng = new Random(seed);
            double prevNoise = 0.0;
            double bodyPhase = 0.0;

            for (int i = 0; i < numSamples; i++)
            {
                double t = (double)i / sampleRate;

                // 0.8ms smooth attack ramp avoids hard DC step while staying razor crisp
                double attack = Math.Min(1.0, t / 0.0008);
                // Smooth fade-out in final 4ms
                double tailFade = t > (durationSeconds - 0.004)
                    ? Math.Max(0.0, (durationSeconds - t) / 0.004)
                    : 1.0;

                // 1. High-frequency mechanical contact transient (first ~3-5ms)
                double clickEnv = Math.Exp(-t * clickDecay);
                double rawNoise = (rng.NextDouble() * 2.0) - 1.0;
                // Simple 1-pole high-pass on noise for crisp plastic/switch snap
                double hpNoise = rawNoise - (0.65 * prevNoise);
                prevNoise = rawNoise;
                double clickTone = Math.Sin(2.0 * Math.PI * clickFreq * t);
                double transient = clickEnv * ((1.0 - noiseMix) * clickTone + noiseMix * hpNoise);

                // 2. Damped pitch-dropping haptic body knock ("tạch" / "tục")
                double bodyEnv = Math.Exp(-t * bodyDecay);
                double instFreq = bodyEndFreq + ((bodyStartFreq - bodyEndFreq) * Math.Exp(-t * 140.0));
                bodyPhase += (2.0 * Math.PI * instFreq) / sampleRate;
                double body = bodyEnv * Math.Sin(bodyPhase);

                double sample = (0.58 * transient + 0.62 * body) * attack * tailFade;
                // Gentle soft-clipping keeps punchy hardware texture without harshness
                sample = Math.Tanh(sample * 1.35) * peakGain;

                short pcm = (short)Math.Clamp(sample * short.MaxValue, short.MinValue, short.MaxValue);
                bw.Write(pcm);
            }

            bw.Flush();
            return ms.ToArray();
        }

        public static void OpenNotificationCenter()
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(70).ConfigureAwait(false);
                    const byte VK_LWIN = 0x5B;
                    const byte VK_N = 0x4E;
                    const uint KEYEVENTF_KEYUP = 0x0002;
                    keybd_event(VK_LWIN, 0, 0, 0);
                    keybd_event(VK_N, 0, 0, 0);
                    keybd_event(VK_N, 0, KEYEVENTF_KEYUP, 0);
                    keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, 0);
                }
                catch
                {
                }
            });
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, nuint dwExtraInfo);

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetEffectiveOverlayScheme(out Guid activeOverlayGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetActualOverlayScheme(out Guid actualOverlayGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerSetActiveOverlayScheme(ref Guid overlaySchemeGuid);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
    }
}
