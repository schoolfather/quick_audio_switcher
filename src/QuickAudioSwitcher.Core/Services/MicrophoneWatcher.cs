using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using QuickAudioSwitcher.Core.Interop;

namespace QuickAudioSwitcher.Core.Services;

public class MicrophoneWatcher : IMicrophoneWatcher
{
    private const string ConsentStorePath = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
    private const uint REG_NOTIFY_CHANGE_NAME = 0x00000001;
    private const uint REG_NOTIFY_CHANGE_LAST_SET = 0x00000004;
    private const uint REG_NOTIFY_THREAD_AGNOSTIC = 0x10000000;
    private const uint RegistryNotifyFilter = REG_NOTIFY_CHANGE_NAME | REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC;

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern int RegNotifyChangeKeyValue(
        SafeRegistryHandle hKey,
        [MarshalAs(UnmanagedType.Bool)] bool bWatchSubtree,
        uint dwNotifyFilter,
        SafeWaitHandle hEvent,
        [MarshalAs(UnmanagedType.Bool)] bool fAsynchronous);

    private readonly IAudioDeviceService? _deviceService;
    private readonly bool _ownsEnumerator;
    private IMMDeviceEnumerator? _deviceEnumerator;
    private readonly object _syncLock = new();
    private readonly object _comLock = new();
    private readonly object _regLock = new();
    private readonly CaptureSessionCallback _sessionCallback;

    private CancellationTokenSource? _runCts;
    private volatile bool _isRunning;
    private bool _isMicActive;
    private bool _disposed;
    private int _refreshQueued;

    private readonly Dictionary<string, IAudioSessionManager2> _cachedSessionManagers = new(StringComparer.Ordinal);
    private readonly List<IAudioSessionControl> _trackedSessions = [];

    private RegistryKey? _consentRegKey;
    private AutoResetEvent? _registryChangeEvent;
    private RegisteredWaitHandle? _registryWaitHandle;

    public bool IsRunning => _isRunning;
    public bool IsMicActive => _isMicActive;
    public IReadOnlyList<string> ActiveMicProcesses { get; private set; } = [];
    public string? PrimaryActiveProcessName => ActiveMicProcesses.FirstOrDefault();

    public event EventHandler<bool>? MicActiveStateChanged;
    public event EventHandler<IReadOnlyList<string>>? ActiveProcessesChanged;

    public MicrophoneWatcher(
        IAudioDeviceService? deviceService = null,
        IMMDeviceEnumerator? deviceEnumerator = null)
    {
        _deviceService = deviceService;
        _deviceEnumerator = deviceEnumerator;
        _ownsEnumerator = deviceEnumerator == null;
        _sessionCallback = new CaptureSessionCallback(this);
    }

    private static IMMDeviceEnumerator? CreateDefaultEnumeratorSafe()
    {
        try
        {
            return (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
            return null; // Environments where COM is uninitialized or mocked
        }
    }

    private IMMDeviceEnumerator? EnsureEnumeratorOnMta()
    {
        var existing = Volatile.Read(ref _deviceEnumerator);
        if (existing != null || !_ownsEnumerator || _disposed) return existing;

        // Always create the COM enumerator on an MTA thread (never STA).
        IMMDeviceEnumerator? created = Thread.CurrentThread.GetApartmentState() == ApartmentState.STA
            ? Task.Run(CreateDefaultEnumeratorSafe).GetAwaiter().GetResult()
            : CreateDefaultEnumeratorSafe();

        if (created == null) return null;

        var prev = Interlocked.CompareExchange(ref _deviceEnumerator, created, null);
        if (prev != null)
        {
            ComHelper.SafeRelease(created);
            return prev;
        }
        return created;
    }

    public void Start()
    {
        CancellationToken token;
        lock (_syncLock)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(MicrophoneWatcher));
            if (_isRunning) return;

            _isRunning = true;
            _runCts = new CancellationTokenSource();
            token = _runCts.Token;
        }

        if (_deviceService != null)
        {
            _deviceService.DefaultDeviceChanged += OnDefaultDeviceChanged;
            _deviceService.DevicesChanged += OnDevicesChanged;
        }

        StartRegistryWatcher();

        // Perform COM enumerator creation, WASAPI notification registration, and initial scan on MTA thread pool.
        _ = Task.Run(() =>
        {
            if (token.IsCancellationRequested || _disposed || !_isRunning) return;
            try
            {
                EnsureEnumeratorOnMta();
                RefreshEventDrivenState(rebindManager: true);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }, token);
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_syncLock)
        {
            if (!_isRunning && _runCts == null) return;
            _isRunning = false;
            cts = _runCts;
            _runCts = null;
        }

        if (_deviceService != null)
        {
            _deviceService.DefaultDeviceChanged -= OnDefaultDeviceChanged;
            _deviceService.DevicesChanged -= OnDevicesChanged;
        }

        ComHelper.SafeCancelAndDispose(cts);

        StopRegistryWatcher();
        ReleaseWasapiSessionSubscriptions();
        Interlocked.Exchange(ref _refreshQueued, 0);
        UpdateState(false, []);
    }

    private void OnDefaultDeviceChanged(object? sender, (string DeviceId, ERole Role) e)
    {
        if (!_isRunning || _disposed) return;
        ScheduleRefresh(rebindManager: true);
    }

    private void OnDevicesChanged(object? sender, EventArgs e)
    {
        if (!_isRunning || _disposed) return;
        ScheduleRefresh(rebindManager: true);
    }

    private void ScheduleRefresh(bool rebindManager = false)
    {
        if (!_isRunning || _disposed) return;
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 1) return;

        var cts = _runCts;
        var token = cts?.Token ?? CancellationToken.None;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(50, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Exchange(ref _refreshQueued, 0);
                return;
            }
            catch (ObjectDisposedException)
            {
                Interlocked.Exchange(ref _refreshQueued, 0);
                return;
            }

            Interlocked.Exchange(ref _refreshQueued, 0);
            if (!_isRunning || _disposed) return;

            try
            {
                RefreshEventDrivenState(rebindManager);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        });
    }

    private void RefreshEventDrivenState(bool rebindManager)
    {
        var activeApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var wasapiApps = EnumerateAndSubscribeWasapiCaptureSessions(rebindManager);
            foreach (var app in wasapiApps) activeApps.Add(app);
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
            ReleaseWasapiSessionSubscriptions();
        }

        try
        {
            var registryApps = ReadConsentStoreRegistry();
            foreach (var app in registryApps) activeApps.Add(app);
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
        }

        var list = activeApps.ToList();
        UpdateState(list.Count > 0, list);
    }

    private void StartRegistryWatcher()
    {
        lock (_regLock)
        {
            StopRegistryWatcherLocked();
            try
            {
                var key = Registry.CurrentUser.OpenSubKey(ConsentStorePath);
                if (key == null) return;

                var evt = new AutoResetEvent(false);
                int status = RegNotifyChangeKeyValue(key.Handle, true, RegistryNotifyFilter, evt.SafeWaitHandle, true);
                if (status != 0)
                {
                    evt.Dispose();
                    key.Dispose();
                    return;
                }

                _consentRegKey = key;
                _registryChangeEvent = evt;
                _registryWaitHandle = ThreadPool.RegisterWaitForSingleObject(
                    evt,
                    OnRegistryChangedCallback,
                    null,
                    Timeout.Infinite,
                    executeOnlyOnce: false);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                StopRegistryWatcherLocked();
            }
        }
    }

    private void OnRegistryChangedCallback(object? state, bool timedOut)
    {
        if (!_isRunning || _disposed) return;

        lock (_regLock)
        {
            if (!_isRunning || _disposed || _consentRegKey == null || _registryChangeEvent == null) return;
            try
            {
                int status = RegNotifyChangeKeyValue(
                    _consentRegKey.Handle,
                    true,
                    RegistryNotifyFilter,
                    _registryChangeEvent.SafeWaitHandle,
                    true);
                if (status != 0)
                {
                    StopRegistryWatcherLocked();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                StopRegistryWatcherLocked();
            }
        }

        ScheduleRefresh(rebindManager: false);
    }

    private void StopRegistryWatcher()
    {
        lock (_regLock)
        {
            StopRegistryWatcherLocked();
        }
    }

    private void StopRegistryWatcherLocked()
    {
        var waitHandle = _registryWaitHandle;
        _registryWaitHandle = null;
        if (waitHandle != null)
        {
            try { waitHandle.Unregister(null); }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        var key = _consentRegKey;
        _consentRegKey = null;
        if (key != null)
        {
            ComHelper.SafeDispose(key);
        }

        var evt = _registryChangeEvent;
        _registryChangeEvent = null;
        if (evt != null)
        {
            ComHelper.SafeDispose(evt);
        }
    }

    /// <summary>One manual refresh tick (preserved for compatibility with existing callers/tests).</summary>
    public void Poll()
    {
        RefreshEventDrivenState(rebindManager: false);
    }

    private void ReleaseWasapiSessionSubscriptions()
    {
        lock (_comLock)
        {
            ReleaseTrackedSessionsLocked();
            ReleaseCachedSessionManagerLocked();
        }
    }

    private void ReleaseTrackedSessionsLocked()
    {
        foreach (var session in _trackedSessions)
        {
            try { session.UnregisterAudioSessionNotification(_sessionCallback); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            SafeReleaseComObject(session);
        }
        _trackedSessions.Clear();
    }

    private void ReleaseCachedSessionManagerLocked()
    {
        foreach (var mgr in _cachedSessionManagers.Values)
        {
            try { mgr.UnregisterSessionNotification(_sessionCallback); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            SafeReleaseComObject(mgr);
        }
        _cachedSessionManagers.Clear();
    }

    private static void SafeReleaseComObject(object? obj) => ComHelper.SafeRelease(obj);

    /// <summary>
    /// Preserved for 100% backward compatibility with existing tests and SLA (&lt; 3000 ms for 1000 cycles).
    /// </summary>
    public void CheckConsentStoreRegistry()
    {
        var activeApps = ReadConsentStoreRegistry();
        bool active = activeApps.Count > 0;
        UpdateState(active, activeApps);
    }

    /// <summary>
    /// Unified dual-path resolution: WASAPI capture session enumeration + ConsentStore registry.
    /// </summary>
    public void CheckActiveMicrophoneProcesses()
    {
        var activeApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Path 1: Instant WASAPI Capture Session Enumeration
        try
        {
            var wasapiApps = EnumerateWasapiCaptureSessions();
            for (int i = 0; i < wasapiApps.Count; i++)
            {
                activeApps.Add(wasapiApps[i]);
            }
        }
        catch (Exception swallowedEx1) { DiagnosticLogger.Instance.LogSwallowed(swallowedEx1); }

        // Path 2: Windows Privacy ConsentStore Registry (UWP + Win32)
        try
        {
            var consentApps = ReadConsentStoreRegistry();
            for (int i = 0; i < consentApps.Count; i++)
            {
                activeApps.Add(consentApps[i]);
            }
        }
        catch (Exception swallowedEx2) { DiagnosticLogger.Instance.LogSwallowed(swallowedEx2); }

        var appList = activeApps.ToList();
        bool active = appList.Count > 0;
        UpdateState(active, appList);
    }

    public List<string> ReadConsentStoreRegistry()
    {
        var activeApps = new List<string>();
        try
        {
            using var baseKey = Registry.CurrentUser.OpenSubKey(ConsentStorePath);
            if (baseKey != null)
            {
                // 1. Packaged Store Apps
                foreach (var subKeyName in baseKey.GetSubKeyNames())
                {
                    if (string.Equals(subKeyName, "NonPackaged", StringComparison.OrdinalIgnoreCase))
                        continue;

                    using var appKey = baseKey.OpenSubKey(subKeyName);
                    if (appKey != null && IsSubKeyMicActive(appKey))
                    {
                        activeApps.Add(NormalizePackageName(subKeyName));
                    }
                }

                // 2. NonPackaged Win32 Apps
                using var nonPackagedKey = baseKey.OpenSubKey("NonPackaged");
                if (nonPackagedKey != null)
                {
                    foreach (var pathKeyName in nonPackagedKey.GetSubKeyNames())
                    {
                        using var appKey = nonPackagedKey.OpenSubKey(pathKeyName);
                        if (appKey != null && IsSubKeyMicActive(appKey))
                        {
                            string fileName = Path.GetFileName(pathKeyName.Replace('#', '\\'));
                            if (!string.Equals(fileName, "QuickAudioSwitcher.exe", StringComparison.OrdinalIgnoreCase))
                            {
                                activeApps.Add(fileName);
                            }
                        }
                    }
                }
            }
        }
        catch (Exception swallowedEx3) { DiagnosticLogger.Instance.LogSwallowed(swallowedEx3); }

        return activeApps;
    }

    private List<IMMDevice> EnumerateActiveCaptureEndpoints(IMMDeviceEnumerator enumerator)
    {
        var devices = new List<IMMDevice>();
        int hr = enumerator.EnumAudioEndpoints(EDataFlow.eCapture, DeviceState.Active, out var collection);
        if (AudioHResults.IsSuccess(hr) && collection != null)
        {
            try
            {
                hr = collection.GetCount(out uint count);
                if (AudioHResults.IsSuccess(hr))
                {
                    for (uint i = 0; i < count; i++)
                    {
                        hr = collection.Item(i, out var dev);
                        if (AudioHResults.IsSuccess(hr) && dev != null)
                        {
                            devices.Add(dev);
                        }
                    }
                }
            }
            finally
            {
                SafeReleaseComObject(collection);
            }
        }

        // Fallback to default endpoint if EnumAudioEndpoints is unsupported or returned none
        if (devices.Count == 0)
        {
            hr = enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, ERole.eCommunications, out var fallbackDev);
            if (!AudioHResults.IsSuccess(hr) || fallbackDev == null)
            {
                hr = enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, ERole.eConsole, out fallbackDev);
            }
            if (AudioHResults.IsSuccess(hr) && fallbackDev != null)
            {
                devices.Add(fallbackDev);
            }
        }

        return devices;
    }

    private static string? TryExtractActiveProcessName(IAudioSessionControl sessionControl)
    {
        if (sessionControl is not IAudioSessionControl2 ctrl2)
            return null;

        if (ctrl2.IsSystemSoundsSession() == AudioHResults.S_OK)
            return null;

        ctrl2.GetProcessId(out uint pid);
        if (pid == 0)
            return null;

        string? procName = ResolveProcessNameSafe((int)pid);
        if (string.IsNullOrEmpty(procName) ||
            string.Equals(procName, "QuickAudioSwitcher.exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return procName;
    }

    private List<string> EnumerateAndSubscribeWasapiCaptureSessions(bool rebindManager)
    {
        var results = new List<string>();
        var enumerator = EnsureEnumeratorOnMta();
        if (enumerator == null) return results;

        lock (_comLock)
        {
            if (_disposed) return results;

            var captureDevices = EnumerateActiveCaptureEndpoints(enumerator);
            if (captureDevices.Count == 0)
            {
                ReleaseTrackedSessionsLocked();
                ReleaseCachedSessionManagerLocked();
                return results;
            }

            try
            {
                var activeIds = new HashSet<string>(StringComparer.Ordinal);
                ReleaseTrackedSessionsLocked();

                if (rebindManager)
                {
                    ReleaseCachedSessionManagerLocked();
                }

                Guid iid = typeof(IAudioSessionManager2).GUID;

                foreach (var captureDev in captureDevices)
                {
                    string captureId = string.Empty;
                    try
                    {
                        captureDev.GetId(out captureId);
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogSwallowed(ex);
                    }
                    if (string.IsNullOrEmpty(captureId))
                        continue;

                    activeIds.Add(captureId);

                    if (!_cachedSessionManagers.TryGetValue(captureId, out var sessionMgr) || sessionMgr == null)
                    {
                        int hr = captureDev.Activate(ref iid, ClsCtx.CLSCTX_ALL, IntPtr.Zero, out object sessionMgrObj);
                        if (AudioHResults.IsSuccess(hr) && sessionMgrObj is IAudioSessionManager2 activated)
                        {
                            int regHr = activated.RegisterSessionNotification(_sessionCallback);
                            if (!AudioHResults.IsSuccess(regHr))
                            {
                                DiagnosticLogger.Instance.LogWarning($"[MicrophoneWatcher] RegisterSessionNotification failed for '{captureId}' (hr=0x{regHr:X8})");
                            }
                            _cachedSessionManagers[captureId] = activated;
                            sessionMgr = activated;
                        }
                    }

                    if (sessionMgr == null) continue;

                    int enumHr = sessionMgr.GetSessionEnumerator(out var sessionEnum);
                    if (!AudioHResults.IsSuccess(enumHr) || sessionEnum == null) continue;

                    try
                    {
                        enumHr = sessionEnum.GetCount(out int count);
                        if (!AudioHResults.IsSuccess(enumHr)) continue;

                        for (int i = 0; i < count; i++)
                        {
                            enumHr = sessionEnum.GetSession(i, out var sessionControl);
                            if (!AudioHResults.IsSuccess(enumHr) || sessionControl == null) continue;

                            bool kept = false;
                            try
                            {
                                sessionControl.GetState(out AudioSessionState state);
                                if (state != AudioSessionState.AudioSessionStateExpired)
                                {
                                    // Subscribe to session state changes on every active capture endpoint
                                    if (_isRunning && AudioHResults.IsSuccess(sessionControl.RegisterAudioSessionNotification(_sessionCallback)))
                                    {
                                        _trackedSessions.Add(sessionControl);
                                        kept = true;
                                    }
                                }

                                if (state == AudioSessionState.AudioSessionStateActive)
                                {
                                    string? procName = TryExtractActiveProcessName(sessionControl);
                                    if (!string.IsNullOrEmpty(procName))
                                    {
                                        results.Add(procName);
                                    }
                                }
                            }
                            finally
                            {
                                if (!kept)
                                {
                                    SafeReleaseComObject(sessionControl);
                                }
                            }
                        }
                    }
                    finally
                    {
                        SafeReleaseComObject(sessionEnum);
                    }
                }

                // Prune cached session managers for disconnected capture endpoints
                if (!rebindManager && _cachedSessionManagers.Count > activeIds.Count)
                {
                    var staleIds = _cachedSessionManagers.Keys.Where(id => !activeIds.Contains(id)).ToList();
                    foreach (var staleId in staleIds)
                    {
                        if (_cachedSessionManagers.Remove(staleId, out var staleMgr))
                        {
                            try { staleMgr.UnregisterSessionNotification(_sessionCallback); }
                            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                            SafeReleaseComObject(staleMgr);
                        }
                    }
                }
            }
            finally
            {
                foreach (var dev in captureDevices)
                {
                    SafeReleaseComObject(dev);
                }
            }
        }

        return results;
    }

    private List<string> EnumerateWasapiCaptureSessions()
    {
        var results = new List<string>();
        var enumerator = EnsureEnumeratorOnMta();
        if (enumerator == null) return results;

        var captureDevices = EnumerateActiveCaptureEndpoints(enumerator);
        if (captureDevices.Count == 0) return results;

        Guid iid = typeof(IAudioSessionManager2).GUID;
        try
        {
            foreach (var captureDev in captureDevices)
            {
                int hr = captureDev.Activate(ref iid, ClsCtx.CLSCTX_ALL, IntPtr.Zero, out object sessionMgrObj);
                if (!AudioHResults.IsSuccess(hr) || sessionMgrObj is not IAudioSessionManager2 sessionMgr)
                    continue;

                try
                {
                    hr = sessionMgr.GetSessionEnumerator(out var sessionEnum);
                    if (!AudioHResults.IsSuccess(hr) || sessionEnum == null)
                        continue;

                    try
                    {
                        hr = sessionEnum.GetCount(out int count);
                        if (!AudioHResults.IsSuccess(hr))
                            continue;

                        for (int i = 0; i < count; i++)
                        {
                            hr = sessionEnum.GetSession(i, out var sessionControl);
                            if (!AudioHResults.IsSuccess(hr) || sessionControl == null) continue;

                            try
                            {
                                sessionControl.GetState(out AudioSessionState state);
                                if (state == AudioSessionState.AudioSessionStateActive)
                                {
                                    string? procName = TryExtractActiveProcessName(sessionControl);
                                    if (!string.IsNullOrEmpty(procName))
                                    {
                                        results.Add(procName);
                                    }
                                }
                            }
                            finally
                            {
                                SafeReleaseComObject(sessionControl);
                            }
                        }
                    }
                    finally
                    {
                        SafeReleaseComObject(sessionEnum);
                    }
                }
                finally
                {
                    SafeReleaseComObject(sessionMgr);
                }
            }
        }
        finally
        {
            foreach (var dev in captureDevices)
            {
                SafeReleaseComObject(dev);
            }
        }

        return results;
    }

    private static string? ResolveProcessNameSafe(int pid)
    {
        if (pid <= 0) return null;
        try
        {
            using var proc = Process.GetProcessById(pid);
            string name = proc.ProcessName;
            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                name += ".exe";
            return name;
        }
        catch (Exception swallowedEx7)
        {
            DiagnosticLogger.Instance.LogSwallowed(swallowedEx7);
            return null;
        }
    }

    public static string NormalizePackageName(string packageKey)
    {
        if (string.IsNullOrWhiteSpace(packageKey)) return packageKey;
        int underscoreIdx = packageKey.IndexOf('_');
        string baseName = underscoreIdx > 0 ? packageKey[..underscoreIdx] : packageKey;
        if (baseName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase))
            baseName = baseName["Microsoft.".Length..];
        if (baseName.EndsWith("App", StringComparison.OrdinalIgnoreCase))
            baseName = baseName[..^3];
        return baseName + ".exe";
    }

    private static bool IsSubKeyMicActive(RegistryKey key)
    {
        object? startObj = key.GetValue("LastUsedTimeStart");
        object? stopObj = key.GetValue("LastUsedTimeStop");
        if (startObj is long start && stopObj is long stop)
        {
            return stop == 0 || start > stop;
        }
        return false;
    }

    private void UpdateState(bool active, List<string> activeApps)
    {
        bool stateChanged = false;
        bool listChanged = false;
        IReadOnlyList<string> currentList;

        lock (_syncLock)
        {
            listChanged = ActiveMicProcesses.Count != activeApps.Count ||
                          !ActiveMicProcesses.SequenceEqual(activeApps, StringComparer.OrdinalIgnoreCase);

            if (_isMicActive != active)
            {
                _isMicActive = active;
                stateChanged = true;
            }

            if (listChanged || stateChanged)
            {
                ActiveMicProcesses = activeApps.AsReadOnly();
            }

            currentList = ActiveMicProcesses;
        }

        if (stateChanged)
        {
            MicActiveStateChanged?.Invoke(this, active);
        }

        if (listChanged)
        {
            ActiveProcessesChanged?.Invoke(this, currentList);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();

        if (_ownsEnumerator)
        {
            var enumerator = Interlocked.Exchange(ref _deviceEnumerator, null);
            if (enumerator != null)
            {
                try { Marshal.ReleaseComObject(enumerator); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
        }

        GC.SuppressFinalize(this);
    }

    private sealed class CaptureSessionCallback : IAudioSessionNotification, IAudioSessionEvents
    {
        private readonly MicrophoneWatcher _owner;

        public CaptureSessionCallback(MicrophoneWatcher owner)
        {
            _owner = owner;
        }

        public int OnSessionCreated(IAudioSessionControl newSession)
        {
            _owner.ScheduleRefresh(rebindManager: false);
            return AudioHResults.S_OK;
        }

        public int OnDisplayNameChanged(string newDisplayName, ref Guid eventContext) => AudioHResults.S_OK;
        public int OnIconPathChanged(string newIconPath, ref Guid eventContext) => AudioHResults.S_OK;
        public int OnSimpleVolumeChanged(float newVolume, bool newMute, ref Guid eventContext) => AudioHResults.S_OK;
        public int OnChannelVolumeChanged(uint channelCount, IntPtr newChannelVolumeArray, uint changedChannel, ref Guid eventContext) => AudioHResults.S_OK;
        public int OnGroupingParamChanged(ref Guid newGroupingParam, ref Guid eventContext) => AudioHResults.S_OK;

        public int OnStateChanged(AudioSessionState newState)
        {
            _owner.ScheduleRefresh(rebindManager: false);
            return AudioHResults.S_OK;
        }

        public int OnSessionDisconnected(AudioSessionDisconnectReason disconnectReason)
        {
            _owner.ScheduleRefresh(rebindManager: false);
            return AudioHResults.S_OK;
        }
    }
}
