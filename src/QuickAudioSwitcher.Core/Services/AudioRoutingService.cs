using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Coordinates per-app audio routing, process tree traversal for multi-process aggregation,
    /// fast default unrouting (&lt; 50 ms), and persistent app preferences (FT-01).
    /// </summary>
    public sealed class AudioRoutingService : IAudioRoutingService
    {
        private readonly IAudioPolicyConfigWrapper _policyConfig;
        private readonly IProcessTreeProvider _processTreeProvider;
        private readonly IAudioSessionService? _sessionService;
        private readonly IAudioDeviceService? _deviceService;
        private readonly SettingsManager _settingsManager;
        private readonly ILicenseService? _licenseService;

        private readonly ConcurrentDictionary<string, string> _routeMap = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _syncLock = new();
        private bool _disposed;

        public bool IsRoutingSupported => _policyConfig.IsSupported;

        public event EventHandler<(string ProcessNameOrGroup, string? DeviceId)>? ProcessRouteChanged;

        public AudioRoutingService(
            IAudioPolicyConfigWrapper? policyConfig = null,
            IAudioSessionService? sessionService = null,
            IAudioDeviceService? deviceService = null,
            IProcessTreeProvider? processTreeProvider = null,
            SettingsManager? settingsManager = null,
            ILicenseService? licenseService = null)
        {
            _policyConfig = policyConfig ?? AudioPolicyConfigWrapper.Instance;
            _sessionService = sessionService;
            _deviceService = deviceService;
            _processTreeProvider = processTreeProvider ?? new WindowsProcessTreeProvider();
            _settingsManager = settingsManager ?? new SettingsManager();
            _licenseService = licenseService;

            LoadPersistedRoutes();

            if (_sessionService != null)
            {
                _sessionService.SessionsChanged += OnSessionsChanged;
            }

            if (_deviceService != null)
            {
                _deviceService.DevicesChanged += OnDevicesChanged;
            }
        }

        public AudioRoutingService(
            IAudioPolicyConfigWrapper policyConfig,
            IProcessTreeProvider processTreeProvider,
            IAudioSessionService? sessionService = null,
            SettingsManager? settingsManager = null)
            : this(policyConfig, sessionService, null, processTreeProvider, settingsManager)
        {
        }

        private void LoadPersistedRoutes()
        {
            try
            {
                var settings = _settingsManager.CurrentSettings;
                if (settings?.PerAppMemory != null)
                {
                    foreach (var (procKey, entry) in settings.PerAppMemory)
                    {
                        if (!string.IsNullOrWhiteSpace(entry.PreferredRenderDeviceId))
                        {
                            _routeMap[NormalizeProcessKey(procKey)] = entry.PreferredRenderDeviceId;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioRoutingService] Failed to load persisted routes: {ex.Message}");
            }
        }

        private void OnSessionsChanged(object? sender, EventArgs e)
        {
            if (!IsRoutingSupported || _disposed || _sessionService == null) return;

            try
            {
                var activeSessions = _sessionService.GetActiveGroups();
                foreach (var session in activeSessions)
                {
                    string key = NormalizeProcessKey(session.ProcessName);
                    string groupKey = NormalizeProcessKey(session.GroupKey);

                    string? targetDevice = null;
                    if (_routeMap.TryGetValue(key, out var dev1)) targetDevice = dev1;
                    else if (_routeMap.TryGetValue(groupKey, out var dev2)) targetDevice = dev2;

                    if (!string.IsNullOrEmpty(targetDevice))
                    {
                        ApplyEndpointToSession(session, targetDevice);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioRoutingService] Error in OnSessionsChanged: {ex.Message}");
            }
        }

        private void OnDevicesChanged(object? sender, EventArgs e)
        {
            if (_disposed || _deviceService == null) return;

            try
            {
                var activeDevices = _deviceService.GetActiveDevices(EDataFlow.eRender);
                var activeIds = new HashSet<string>(activeDevices.Select(d => d.Id), StringComparer.OrdinalIgnoreCase);

                var keysToUnroute = new List<string>();
                foreach (var kvp in _routeMap)
                {
                    if (!string.IsNullOrEmpty(kvp.Value) && !activeIds.Contains(kvp.Value))
                    {
                        keysToUnroute.Add(kvp.Key);
                    }
                }

                foreach (var key in keysToUnroute)
                {
                    // Fix COM-06: Transient device disconnects should unroute in RAM without wiping settings on disk
                    UnrouteProcess(key, persist: false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioRoutingService] Error in OnDevicesChanged: {ex.Message}");
            }
        }

        private void ApplyEndpointToSession(AudioSessionGroupInfo session, string targetDeviceId)
        {
            try
            {
                if (session.PrimaryProcessId > 0)
                {
                    _policyConfig.SetPersistedDefaultAudioEndpoint((uint)session.PrimaryProcessId, targetDeviceId, ERole.eMultimedia);
                    _policyConfig.SetPersistedDefaultAudioEndpoint((uint)session.PrimaryProcessId, targetDeviceId, ERole.eConsole);
                }

                // Also ensure any child or sibling PIDs belonging to this group are updated
                var relatedPids = ResolveAllPidsForProcess(session.ProcessName);
                foreach (uint pid in relatedPids)
                {
                    if (pid != (uint)session.PrimaryProcessId)
                    {
                        _policyConfig.SetPersistedDefaultAudioEndpoint(pid, targetDeviceId, ERole.eMultimedia);
                        _policyConfig.SetPersistedDefaultAudioEndpoint(pid, targetDeviceId, ERole.eConsole);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioRoutingService] Failed to apply endpoint to session: {ex.Message}");
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(AudioRoutingService));
            }
        }

        public void RouteProcess(string processNameOrGroup, string deviceId)
        {
            RouteProcess(processNameOrGroup, deviceId, true);
        }

        public void RouteProcess(string processNameOrGroup, string deviceId, bool persist)
        {
            ThrowIfDisposed();
            if (!IsRoutingSupported) return;
            if (string.IsNullOrWhiteSpace(processNameOrGroup)) return;

            if (_licenseService != null && !_licenseService.IsPro)
            {
                Debug.WriteLine($"[AudioRoutingService] Blocked per-app routing for '{processNameOrGroup}': Pro license required.");
                return;
            }

            string cleanKey = NormalizeProcessKey(processNameOrGroup);

            if (string.IsNullOrWhiteSpace(deviceId))
            {
                UnrouteProcess(cleanKey, persist);
                return;
            }

            lock (_syncLock)
            {
                _routeMap[cleanKey] = deviceId;
                if (persist) SavePerAppMemoryRoute(cleanKey, deviceId);
            }

            try
            {
                var targetPids = ResolveAllPidsForProcess(cleanKey);
                foreach (uint pid in targetPids)
                {
                    _policyConfig.SetPersistedDefaultAudioEndpoint(pid, deviceId, ERole.eMultimedia);
                    _policyConfig.SetPersistedDefaultAudioEndpoint(pid, deviceId, ERole.eConsole);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioRoutingService] Error setting persisted audio endpoint: {ex.Message}");
            }

            ProcessRouteChanged?.Invoke(this, (cleanKey, deviceId));
        }

        public void RouteProcessId(uint processId, string deviceId)
        {
            ThrowIfDisposed();
            if (!IsRoutingSupported) return;
            if (processId == 0) return;

            if (_licenseService != null && !_licenseService.IsPro)
            {
                Debug.WriteLine($"[AudioRoutingService] Blocked per-app routing for PID '{processId}': Pro license required.");
                return;
            }

            if (string.IsNullOrWhiteSpace(deviceId))
            {
                UnrouteProcessId(processId);
                return;
            }

            try
            {
                _policyConfig.SetPersistedDefaultAudioEndpoint(processId, deviceId, ERole.eMultimedia);
                _policyConfig.SetPersistedDefaultAudioEndpoint(processId, deviceId, ERole.eConsole);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioRoutingService] Error setting endpoint for PID {processId}: {ex.Message}");
            }

            string? procName = ResolveProcessNameFromPid(processId);
            if (!string.IsNullOrEmpty(procName))
            {
                RouteProcess(procName, deviceId);
            }
            else
            {
                string key = $"process_{processId}";
                lock (_syncLock)
                {
                    _routeMap[key] = deviceId;
                    SavePerAppMemoryRoute(key, deviceId);
                }
                ProcessRouteChanged?.Invoke(this, (key, deviceId));
            }
        }

        public void UnrouteProcess(string processNameOrGroup)
        {
            UnrouteProcess(processNameOrGroup, true);
        }

        public void UnrouteProcess(string processNameOrGroup, bool persist)
        {
            ThrowIfDisposed();
            if (!IsRoutingSupported) return;
            if (string.IsNullOrWhiteSpace(processNameOrGroup)) return;
            string cleanKey = NormalizeProcessKey(processNameOrGroup);

            lock (_syncLock)
            {
                _routeMap.TryRemove(cleanKey, out _);
                if (persist) ClearPerAppMemoryRoute(cleanKey);
            }

            try
            {
                var targetPids = ResolveAllPidsForProcess(cleanKey);
                foreach (uint pid in targetPids)
                {
                    _policyConfig.ClearPersistedDefaultAudioEndpoint(pid, ERole.eMultimedia);
                    _policyConfig.ClearPersistedDefaultAudioEndpoint(pid, ERole.eConsole);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioRoutingService] Error clearing persisted endpoint: {ex.Message}");
            }

            ProcessRouteChanged?.Invoke(this, (cleanKey, null));
        }

        public void UnrouteProcessId(uint processId)
        {
            ThrowIfDisposed();
            if (!IsRoutingSupported) return;
            if (processId == 0) return;

            try
            {
                _policyConfig.ClearPersistedDefaultAudioEndpoint(processId, ERole.eMultimedia);
                _policyConfig.ClearPersistedDefaultAudioEndpoint(processId, ERole.eConsole);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioRoutingService] Error clearing endpoint for PID {processId}: {ex.Message}");
            }

            string? procName = ResolveProcessNameFromPid(processId);
            if (!string.IsNullOrEmpty(procName))
            {
                UnrouteProcess(procName);
            }
            else
            {
                string key = $"process_{processId}";
                lock (_syncLock)
                {
                    _routeMap.TryRemove(key, out _);
                    ClearPerAppMemoryRoute(key);
                }
                ProcessRouteChanged?.Invoke(this, (key, null));
            }
        }

        public string? GetProcessRoute(string processNameOrGroup)
        {
            ThrowIfDisposed();
            if (string.IsNullOrWhiteSpace(processNameOrGroup)) return null;
            string cleanKey = NormalizeProcessKey(processNameOrGroup);
            if (_routeMap.TryGetValue(cleanKey, out var devId) && !string.IsNullOrEmpty(devId))
            {
                return devId;
            }

            try
            {
                var settings = _settingsManager.CurrentSettings;
                if (settings.PerAppMemory.TryGetValue(cleanKey, out var entry) && !string.IsNullOrEmpty(entry.PreferredRenderDeviceId))
                {
                    if (_deviceService != null)
                    {
                        var active = _deviceService.GetActiveDevices(EDataFlow.eRender);
                        if (!active.Any(d => string.Equals(d.Id, entry.PreferredRenderDeviceId, StringComparison.OrdinalIgnoreCase)))
                        {
                            return null;
                        }
                    }
                    return entry.PreferredRenderDeviceId;
                }
            }
            catch (System.Exception swallowedEx1) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx1); }

            return null;
        }

        public string? GetProcessIdRoute(uint processId)
        {
            ThrowIfDisposed();
            if (processId == 0) return null;
            if (IsRoutingSupported)
            {
                return _policyConfig.GetPersistedDefaultAudioEndpoint(processId, ERole.eMultimedia);
            }
            return null;
        }

        public void ClearAllRoutes()
        {
            ThrowIfDisposed();
            if (!IsRoutingSupported) return;
            foreach (var key in _routeMap.Keys.ToList())
            {
                UnrouteProcess(key);
            }
            _routeMap.Clear();
            _policyConfig.ClearAllPersistedDefaultAudioEndpoints();
        }

        public IReadOnlyDictionary<string, string> GetActiveRoutes()
        {
            ThrowIfDisposed();
            return new Dictionary<string, string>(_routeMap, StringComparer.OrdinalIgnoreCase);
        }

        private HashSet<uint> ResolveAllPidsForProcess(string cleanKey)
        {
            var pids = new HashSet<uint>();

            // 1. Check active audio session groups (including primary and secondary/worker session PIDs)
            if (_sessionService != null)
            {
                try
                {
                    var groups = _sessionService.GetActiveGroups();
                    foreach (var group in groups)
                    {
                        if (string.Equals(NormalizeProcessKey(group.ProcessName), cleanKey, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(NormalizeProcessKey(group.GroupKey), cleanKey, StringComparison.OrdinalIgnoreCase))
                        {
                            if (group.PrimaryProcessId > 0)
                            {
                                pids.Add((uint)group.PrimaryProcessId);
                            }

                            if (group.ProcessIds != null)
                            {
                                foreach (int extraPid in group.ProcessIds)
                                {
                                    if (extraPid > 0) pids.Add((uint)extraPid);
                                }
                            }
                        }
                    }
                }
                catch (System.Exception swallowedEx2) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx2); }
            }

            // 2. Process Tree walk: find matching processes, descendants, and siblings
            bool hasTreeMatches = false;
            try
            {
                var parentMap = _processTreeProvider.GetProcessParentMap();
                if (parentMap != null && parentMap.Count > 0)
                {
                    var childrenMap = new Dictionary<int, List<int>>();
                    foreach (var kvp in parentMap)
                    {
                        if (kvp.Key != kvp.Value)
                        {
                            if (!childrenMap.TryGetValue(kvp.Value, out var list))
                            {
                                list = new List<int>();
                                childrenMap[kvp.Value] = list;
                            }
                            list.Add(kvp.Key);
                        }
                    }

                    var allTreePids = new HashSet<int>(parentMap.Keys);
                    foreach (var pPid in parentMap.Values)
                    {
                        if (pPid > 4) allTreePids.Add(pPid);
                    }

                    foreach (var pid in allTreePids)
                    {
                        if (!pids.Contains((uint)pid))
                        {
                            string? img = _processTreeProvider.GetProcessImagePath(pid);
                            if (!string.IsNullOrEmpty(img))
                            {
                                string name = NormalizeProcessKey(img);
                                if (string.Equals(name, cleanKey, StringComparison.OrdinalIgnoreCase))
                                {
                                    pids.Add((uint)pid);
                                    hasTreeMatches = true;
                                }
                            }
                        }
                        else
                        {
                            hasTreeMatches = true;
                        }
                    }

                    if (pids.Count > 0)
                    {
                        var initialPids = pids.ToList();
                        foreach (uint rootPid in initialPids)
                        {
                            // Add all descendants (children, grandchildren)
                            AddDescendants((int)rootPid, childrenMap, pids);

                            // Add siblings (e.g. Chrome utility audio worker sharing same parent broker)
                            if (parentMap.TryGetValue((int)rootPid, out int parentPid) && parentPid > 4)
                            {
                                if (childrenMap.TryGetValue(parentPid, out var siblings))
                                {
                                    foreach (int siblingPid in siblings)
                                    {
                                        if (siblingPid != (int)rootPid)
                                        {
                                            string? img = _processTreeProvider.GetProcessImagePath(siblingPid);
                                            if (!string.IsNullOrEmpty(img))
                                            {
                                                string siblingName = NormalizeProcessKey(img);
                                                if (string.Equals(siblingName, cleanKey, StringComparison.OrdinalIgnoreCase))
                                                {
                                                    pids.Add((uint)siblingPid);
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (System.Exception swallowedEx3) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx3); }

            // 3. Fallback: Query OS running processes matching cleanKey only if process tree didn't resolve any
            if (!hasTreeMatches && pids.Count == 0)
            {
                try
                {
                    var procs = Process.GetProcessesByName(cleanKey);
                    foreach (var p in procs)
                    {
                        pids.Add((uint)p.Id);
                        p.Dispose();
                    }
                }
                catch (System.Exception swallowedEx4) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx4); }
            }

            return pids;
        }

        private void AddDescendants(int parentPid, Dictionary<int, List<int>> childrenMap, HashSet<uint> result, int depth = 0)
        {
            if (depth > 32) return; // Prevent stack overflow on malformed process trees

            if (childrenMap.TryGetValue(parentPid, out var children))
            {
                foreach (int childPid in children)
                {
                    if (result.Add((uint)childPid))
                    {
                        AddDescendants(childPid, childrenMap, result, depth + 1);
                    }
                }
            }
        }

        private string? ResolveProcessNameFromPid(uint processId)
        {
            try
            {
                string? img = _processTreeProvider.GetProcessImagePath((int)processId);
                if (!string.IsNullOrEmpty(img))
                {
                    return NormalizeProcessKey(img);
                }
            }
            catch (System.Exception swallowedEx5) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx5); }

            try
            {
                using var p = Process.GetProcessById((int)processId);
                return NormalizeProcessKey(p.ProcessName);
            }
            catch (System.Exception swallowedEx6) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx6); }

            return null;
        }

        private void SavePerAppMemoryRoute(string cleanKey, string deviceId)
        {
            if (_disposed) return;
            try
            {
                var settings = _settingsManager.CurrentSettings;
                if (_disposed) return;
                int existingVolume = 100;
                if (settings.PerAppMemory.TryGetValue(cleanKey, out var existing))
                {
                    existingVolume = existing.LastVolumePercent;
                }
                settings.PerAppMemory[cleanKey] = new AppMemoryEntry(existingVolume, deviceId);
                if (_disposed) return;
                _settingsManager.SaveSettings(settings);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioRoutingService] Failed to persist per-app memory: {ex.Message}");
            }
        }

        private void ClearPerAppMemoryRoute(string cleanKey)
        {
            if (_disposed) return;
            try
            {
                var settings = _settingsManager.CurrentSettings;
                if (_disposed) return;
                if (settings.PerAppMemory.TryGetValue(cleanKey, out var existing))
                {
                    if (existing.LastVolumePercent == 100 || existing.LastVolumePercent <= 0)
                    {
                        settings.PerAppMemory.Remove(cleanKey);
                    }
                    else
                    {
                        settings.PerAppMemory[cleanKey] = new AppMemoryEntry(existing.LastVolumePercent, string.Empty);
                    }
                    if (_disposed) return;
                    _settingsManager.SaveSettings(settings);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioRoutingService] Failed to clear per-app memory: {ex.Message}");
            }
        }

        private static string NormalizeProcessKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return string.Empty;
            string trimmed = key.Trim();
            try
            {
                if (trimmed.Contains('/') || trimmed.Contains('\\'))
                {
                    trimmed = Path.GetFileName(trimmed);
                }
            }
            catch (System.Exception swallowedEx7)
            {
                QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx7);
                int lastSlash = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
                if (lastSlash >= 0 && lastSlash < trimmed.Length - 1)
                {
                    trimmed = trimmed[(lastSlash + 1)..];
                }
            }

            if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[..^4];
            }
            return trimmed.ToLowerInvariant();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_sessionService != null)
            {
                _sessionService.SessionsChanged -= OnSessionsChanged;
            }

            if (_deviceService != null)
            {
                _deviceService.DevicesChanged -= OnDevicesChanged;
            }
        }
    }
}
