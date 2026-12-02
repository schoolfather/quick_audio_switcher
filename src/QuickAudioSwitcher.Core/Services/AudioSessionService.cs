using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public sealed class AudioSessionService : IAudioSessionService, IAudioSessionNotification
    {
        private readonly IAudioDeviceService _deviceService;
        private readonly SettingsManager _settingsManager;
        private IMMDeviceEnumerator? _deviceEnumerator;
        private readonly object _initLock = new();
        private Task? _initTask;
        private readonly ConcurrentDictionary<string, float> _pendingVolumeMap = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, SessionGroupHolder> _activeGroups = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _refreshLock = new();
        private readonly object _peakLock = new();

        // Serializes swapping the session manager. Never taken by COM callbacks (see OnSessionCreated), so it
        // can be held while UnregisterSessionNotification waits for in-flight callbacks to finish.
        private readonly object _managerSwapLock = new();
        private int _sessionRefreshQueued;
        private int _managerRefreshQueued;

        private readonly ConcurrentDictionary<string, int> _dirtyAppMemory = new(StringComparer.OrdinalIgnoreCase);
        private readonly System.Threading.Timer _saveDebounceTimer;
        private readonly Channel<Action> _writeChannel = Channel.CreateBounded<Action>(new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest });
        private readonly CancellationTokenSource _globalCts = new();
        private readonly Task _bgWriteTask;
        private IAudioSessionManager2? _currentSessionManager;
        private CancellationTokenSource? _peakCts;
        private bool _isMonitoringPeak;
        /// <summary>How many parts of the app currently need live peak levels (the flyout, smart ducking...).</summary>
        private int _peakUsers;
        private bool _disposed;

        public event EventHandler? SessionsChanged;
        public event EventHandler<(string GroupKey, float Volume, bool IsMuted)>? SessionVolumeChanged;

        public AudioSessionService(IAudioDeviceService deviceService, SettingsManager? settingsManager = null)
        {
            _deviceService = deviceService;
            _settingsManager = settingsManager ?? new SettingsManager();
            _saveDebounceTimer = new System.Threading.Timer(_ => FlushSettings(), null, Timeout.Infinite, Timeout.Infinite);
            _bgWriteTask = Task.Run(BackgroundWriteLoop);

            _deviceService.DefaultDeviceChanged += OnDefaultDeviceChanged;
            _deviceService.DevicesChanged += OnDevicesChanged;
        }

        public Task InitializeAsync()
        {
            if (_disposed) return Task.CompletedTask;
            lock (_initLock)
            {
                _initTask ??= Task.Run(() =>
                {
                    if (_disposed) return;
                    // Create the enumerator (and therefore every session object) in the MTA: refreshes run on the thread
                    // pool and keeping every session object in one apartment avoids cross-apartment marshaling surprises.
                    EnsureDeviceEnumerator();
                    RefreshSessionManager();
                    RaiseSessionsChanged();
                });
                return _initTask;
            }
        }

        private IMMDeviceEnumerator? EnsureDeviceEnumerator()
        {
            if (_disposed) return null;
            var existing = Volatile.Read(ref _deviceEnumerator);
            if (existing != null) return existing;

            lock (_managerSwapLock)
            {
                if (_disposed) return null;
                if (_deviceEnumerator == null)
                {
                    try
                    {
                        _deviceEnumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                    }
                    catch (Exception ex)
                    {
                        LogComException("Create MMDeviceEnumerator", ex);
                    }
                }
                return _deviceEnumerator;
            }
        }

        private async Task BackgroundWriteLoop()
        {
            var ct = _globalCts.Token;
            try
            {
                while (await _writeChannel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
                {
                    while (_writeChannel.Reader.TryRead(out var work))
                    {
                        if (ct.IsCancellationRequested) return;
                        try
                        {
                            work();
                        }
                        catch (COMException comEx)
                        {
                            DiagnosticLogger.Instance.LogWarning($"[AudioSessionService] Background COM write failed (hr=0x{comEx.HResult:X8}): {comEx.Message}");
                        }
                        catch (Exception ex)
                        {
                            DiagnosticLogger.Instance.LogSwallowed(ex);
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private void RaiseSessionsChanged()
        {
            try
            {
                SessionsChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioSessionService] SessionsChanged subscriber error", ex);
            }
        }

        private void RaiseSessionVolumeChanged(string groupKey, float volume, bool isMuted)
        {
            try
            {
                SessionVolumeChanged?.Invoke(this, (groupKey, volume, isMuted));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioSessionService] SessionVolumeChanged subscriber error", ex);
            }
        }

        private static void LogComFailure(string operation, int hr)
        {
            DiagnosticLogger.Instance.LogWarning($"[AudioSessionService] {operation} failed (hr=0x{hr:X8})");
        }

        private static void LogComException(string operation, Exception ex)
        {
            if (ex is COMException comEx)
            {
                DiagnosticLogger.Instance.LogError($"[AudioSessionService] {operation} COM error (hr=0x{comEx.HResult:X8})", comEx);
            }
            else
            {
                DiagnosticLogger.Instance.LogError($"[AudioSessionService] {operation} error", ex);
            }
        }

        private static bool NeedsMta => Thread.CurrentThread.GetApartmentState() == ApartmentState.STA;

        // Device changes arrive on the UI thread (SetDefaultDevice) or inside IMMNotificationClient callbacks.
        // Re-binding the session manager there is unsafe (it can wait on audio callbacks), so do it in the background.
        private void OnDefaultDeviceChanged(object? sender, (string DeviceId, ERole Role) e)
        {
            if (e.Role == ERole.eMultimedia || e.Role == ERole.eConsole)
            {
                QueueManagerRefresh();
            }
        }

        private void OnDevicesChanged(object? sender, EventArgs e) => QueueManagerRefresh();

        private void QueueManagerRefresh()
        {
            if (_disposed) return;
            if (Interlocked.Exchange(ref _managerRefreshQueued, 1) == 1) return; // a refresh is already pending
            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(100, _globalCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    Interlocked.Exchange(ref _managerRefreshQueued, 0);
                    return;
                }

                Interlocked.Exchange(ref _managerRefreshQueued, 0);
                if (_disposed) return;
                try
                {
                    RefreshSessionManager();
                    RaiseSessionsChanged();
                }
                catch (Exception ex)
                {
                    LogComException("Session manager refresh", ex);
                }
            });
        }

        /// <summary>Re-enumerate sessions in the background (used from COM callbacks, which must not block).</summary>
        private void QueueSessionRefresh()
        {
            if (_disposed) return;
            if (Interlocked.Exchange(ref _sessionRefreshQueued, 1) == 1) return;
            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(100, _globalCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    Interlocked.Exchange(ref _sessionRefreshQueued, 0);
                    return;
                }

                Interlocked.Exchange(ref _sessionRefreshQueued, 0);
                if (_disposed) return;
                try
                {
                    lock (_refreshLock)
                    {
                        RefreshActiveSessionsInternal();
                    }
                    RaiseSessionsChanged();
                }
                catch (Exception ex)
                {
                    LogComException("Session refresh", ex);
                }
            });
        }

        private void RefreshSessionManager()
        {
            if (_disposed) return;
            lock (_managerSwapLock)
            {
                if (_disposed) return;

                // 1. Detach the old manager OUTSIDE _refreshLock: UnregisterSessionNotification blocks until running
                //    OnSessionCreated callbacks return, and those must never wait on a lock we hold (deadlock = app hang).
                IAudioSessionManager2? old;
                lock (_refreshLock)
                {
                    old = _currentSessionManager;
                    _currentSessionManager = null;
                }
                if (old != null)
                {
                    try { old.UnregisterSessionNotification(this); } catch (System.Exception swallowedEx1) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx1); }
                    try { Marshal.ReleaseComObject(old); } catch (System.Exception releaseEx) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(releaseEx); }
                }

                var enumerator = EnsureDeviceEnumerator();

                lock (_refreshLock)
                {
                    if (enumerator == null)
                    {
                        DisposeActiveGroups();
                        return;
                    }

                    try
                    {
                        int hr = enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out var device);
                        if (!AudioHResults.IsSuccess(hr))
                        {
                            LogComFailure("GetDefaultAudioEndpoint(eRender)", hr);
                        }
                        else if (device != null)
                        {
                            try
                            {
                                Guid iid = typeof(IAudioSessionManager2).GUID;
                                hr = device.Activate(ref iid, ClsCtx.CLSCTX_ALL, IntPtr.Zero, out object sessionMgrObj);
                                if (!AudioHResults.IsSuccess(hr) || sessionMgrObj == null)
                                {
                                    LogComFailure("Activate(IAudioSessionManager2)", hr);
                                }
                                else
                                {
                                    var manager = (IAudioSessionManager2)sessionMgrObj;
                                    int regHr = manager.RegisterSessionNotification(this);
                                    if (!AudioHResults.IsSuccess(regHr))
                                    {
                                        LogComFailure("RegisterSessionNotification", regHr);
                                        try { Marshal.ReleaseComObject(manager); } catch { }
                                    }
                                    else
                                    {
                                        _currentSessionManager = manager;
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                LogComException("Activate/RegisterSessionNotification", ex);
                            }
                            finally
                            {
                                try { Marshal.ReleaseComObject(device); } catch { }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        LogComException("GetDefaultAudioEndpoint", ex);
                    }

                    RefreshActiveSessionsInternal();
                }
            }
        }

        private void RefreshActiveSessionsInternal()
        {
            if (_currentSessionManager == null)
            {
                DisposeActiveGroups();
                return;
            }

            IAudioSessionEnumerator? sessionEnum = null;
            try
            {
                int hr = _currentSessionManager.GetSessionEnumerator(out sessionEnum);
                if (!AudioHResults.IsSuccess(hr) || sessionEnum == null)
                {
                    if (!AudioHResults.IsSuccess(hr)) LogComFailure("GetSessionEnumerator", hr);
                    DisposeActiveGroups();
                    return;
                }

                hr = sessionEnum.GetCount(out int count);
                if (!AudioHResults.IsSuccess(hr))
                {
                    LogComFailure("SessionEnumerator.GetCount", hr);
                    DisposeActiveGroups();
                    return;
                }

                var newGroups = new Dictionary<string, SessionGroupHolder>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl? sessionControl = null;
                    bool ownershipTransferred = false;
                    try
                    {
                        hr = sessionEnum.GetSession(i, out sessionControl);
                        if (!AudioHResults.IsSuccess(hr) || sessionControl == null)
                        {
                            if (!AudioHResults.IsSuccess(hr)) LogComFailure($"SessionEnumerator.GetSession({i})", hr);
                            continue;
                        }

                        hr = sessionControl.GetState(out var state);
                        if (!AudioHResults.IsSuccess(hr) || state == AudioSessionState.AudioSessionStateExpired)
                        {
                            continue;
                        }

                        int pid = 0;
                        bool isSystemSounds = false;

                        if (sessionControl is IAudioSessionControl2 control2)
                        {
                            if (control2.GetProcessId(out uint rawPid) == 0)
                            {
                                pid = (int)rawPid;
                            }
                            isSystemSounds = (control2.IsSystemSoundsSession() == 0);
                        }

                        string groupKey;
                        string procName;
                        string dispName;
                        string? iconPath = null;

                        if (isSystemSounds || pid == 0)
                        {
                            groupKey = "#systemsounds";
                            procName = "System Sounds";
                            dispName = CoreText.Get("Core_SystemSounds", "System sounds");
                        }
                        else
                        {
                            var info = ResolveProcessInfo(pid);
                            procName = info.ProcName;
                            groupKey = procName;
                            dispName = info.DispName;
                            iconPath = info.IconPath;
                        }

                        float volume = 1.0f;
                        bool isMuted = false;
                        ISimpleAudioVolume? simpleVol = sessionControl as ISimpleAudioVolume;
                        if (simpleVol != null)
                        {
                            int volHr = simpleVol.GetMasterVolume(out volume);
                            if (!AudioHResults.IsSuccess(volHr)) volume = 1.0f;
                            int muteHr = simpleVol.GetMute(out isMuted);
                            if (!AudioHResults.IsSuccess(muteHr)) isMuted = false;
                        }

                        IAudioMeterInformation? meter = sessionControl as IAudioMeterInformation;

                        if (!newGroups.TryGetValue(groupKey, out var holder))
                        {
                            float existingPeak = 0.0f;
                            if (_activeGroups.TryGetValue(groupKey, out var existingHolder))
                            {
                                existingPeak = existingHolder.SmoothedPeak;
                            }

                            holder = new SessionGroupHolder
                            {
                                GroupKey = groupKey,
                                PrimaryProcessId = pid,
                                ProcessName = procName,
                                DisplayName = dispName,
                                IconPath = iconPath,
                                Volume = volume,
                                IsMuted = isMuted,
                                SmoothedPeak = existingPeak
                            };
                            newGroups[groupKey] = holder;
                        }

                        if (pid != 0 && !holder.ProcessIds.Contains(pid))
                        {
                            holder.ProcessIds.Add(pid);
                        }

                        if (simpleVol != null)
                        {
                            holder.Volumes.Add(simpleVol);
                        }

                        if (meter != null)
                        {
                            holder.AddMeter(meter);
                        }

                        holder.Controls.Add(sessionControl);
                        ownershipTransferred = true;
                    }
                    catch (COMException comEx)
                    {
                        DiagnosticLogger.Instance.LogWarning($"[AudioSessionService] Skipping session[{i}] due to COM error (hr=0x{comEx.HResult:X8}): {comEx.Message}");
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogSwallowed(ex);
                    }
                    finally
                    {
                        if (!ownershipTransferred && sessionControl != null)
                        {
                            try { Marshal.ReleaseComObject(sessionControl); } catch { }
                        }
                    }
                }

                // Swap groups cleanly
                DisposeActiveGroups();
                foreach (var kvp in newGroups)
                {
                    _activeGroups[kvp.Key] = kvp.Value;
                }
            }
            catch (Exception ex)
            {
                LogComException("RefreshActiveSessionsInternal", ex);
            }
            finally
            {
                if (sessionEnum != null)
                {
                    try { Marshal.ReleaseComObject(sessionEnum); } catch { }
                }
            }
        }

        private void DisposeActiveGroups()
        {
            foreach (var g in _activeGroups.Values)
            {
                g.Dispose();
            }
            _activeGroups.Clear();
        }

        public IReadOnlyList<AudioSessionGroupInfo> GetActiveSessions()
        {
            return _activeGroups.Values.Select(g => new AudioSessionGroupInfo(
                GroupKey: g.GroupKey,
                PrimaryProcessId: g.PrimaryProcessId,
                ProcessName: g.ProcessName,
                DisplayName: g.DisplayName,
                IconPath: g.IconPath,
                Volume: g.Volume,
                IsMuted: g.IsMuted,
                PeakValue: g.SmoothedPeak,
                ProcessIds: g.ProcessIds.ToArray()
            )).ToList();
        }

        public IReadOnlyList<AudioSessionGroupInfo> GetActiveGroups() => GetActiveSessions();

        public AudioSessionGroupInfo? GetSessionByProcessId(int processId)
        {
            var group = _activeGroups.Values.FirstOrDefault(g => g.PrimaryProcessId == processId || g.ProcessIds.Contains(processId));
            if (group != null)
            {
                return new AudioSessionGroupInfo(
                    GroupKey: group.GroupKey,
                    PrimaryProcessId: group.PrimaryProcessId,
                    ProcessName: group.ProcessName,
                    DisplayName: group.DisplayName,
                    IconPath: group.IconPath,
                    Volume: group.Volume,
                    IsMuted: group.IsMuted,
                    PeakValue: group.SmoothedPeak,
                    ProcessIds: group.ProcessIds.ToArray()
                );
            }
            return null;
        }

        public void SetSessionVolume(string groupKey, float volumeLinear, bool isTransient = false)
        {
            if (_disposed || string.IsNullOrEmpty(groupKey)) return;
            float clamped = Math.Clamp(volumeLinear, 0.0f, 1.0f);

            // Never block the UI STA thread on _refreshLock or COM calls.
            if (NeedsMta)
            {
                if (_activeGroups.TryGetValue(groupKey, out var optimisticGroup))
                {
                    optimisticGroup.Volume = clamped;
                    if (!isTransient)
                    {
                        ScheduleAppMemorySave(groupKey, AudioMath.AmplitudeToPercent(clamped));
                    }
                    RaiseSessionVolumeChanged(groupKey, clamped, optimisticGroup.IsMuted);
                }
                else
                {
                    _pendingVolumeMap[groupKey] = clamped;
                    if (!isTransient)
                    {
                        ScheduleAppMemorySave(groupKey, AudioMath.AmplitudeToPercent(clamped));
                    }
                }

                _writeChannel.Writer.TryWrite(() => ApplySessionVolumeCom(groupKey, clamped, isTransient, raiseEvent: false));
                return;
            }

            ApplySessionVolumeCom(groupKey, clamped, isTransient, raiseEvent: true);
        }

        private void ApplySessionVolumeCom(string groupKey, float clamped, bool isTransient, bool raiseEvent)
        {
            if (_disposed) return;
            lock (_refreshLock)
            {
                if (_activeGroups.TryGetValue(groupKey, out var group))
                {
                    group.Volume = clamped;
                    Guid eventContext = Guid.Empty;
                    foreach (var vol in group.Volumes)
                    {
                        try
                        {
                            int hr = vol.SetMasterVolume(clamped, ref eventContext);
                            if (!AudioHResults.IsSuccess(hr))
                            {
                                LogComFailure($"SetMasterVolume({groupKey})", hr);
                            }
                        }
                        catch (COMException comEx)
                        {
                            DiagnosticLogger.Instance.LogWarning($"[AudioSessionService] SetMasterVolume({groupKey}) COM error (hr=0x{comEx.HResult:X8}): {comEx.Message}");
                        }
                        catch (System.Exception swallowedEx2) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx2); }
                    }

                    // Fix SVC-02: Transient ducking volume should not be scheduled for disk persistence
                    if (!isTransient && raiseEvent)
                    {
                        ScheduleAppMemorySave(groupKey, AudioMath.AmplitudeToPercent(clamped));
                    }

                    if (raiseEvent)
                    {
                        RaiseSessionVolumeChanged(groupKey, clamped, group.IsMuted);
                    }
                }
                else
                {
                    // Cache pending volume for inactive session
                    _pendingVolumeMap[groupKey] = clamped;
                    if (!isTransient && raiseEvent)
                    {
                        ScheduleAppMemorySave(groupKey, AudioMath.AmplitudeToPercent(clamped));
                    }
                }
            }
        }

        public void SetSessionMute(string groupKey, bool isMuted)
        {
            if (_disposed || string.IsNullOrEmpty(groupKey)) return;

            // Never block the UI STA thread on _refreshLock or COM calls.
            if (NeedsMta)
            {
                if (_activeGroups.TryGetValue(groupKey, out var optimisticGroup))
                {
                    optimisticGroup.IsMuted = isMuted;
                    RaiseSessionVolumeChanged(groupKey, optimisticGroup.Volume, isMuted);
                }

                _writeChannel.Writer.TryWrite(() => ApplySessionMuteCom(groupKey, isMuted, raiseEvent: false));
                return;
            }

            ApplySessionMuteCom(groupKey, isMuted, raiseEvent: true);
        }

        private void ApplySessionMuteCom(string groupKey, bool isMuted, bool raiseEvent)
        {
            if (_disposed) return;
            lock (_refreshLock)
            {
                if (_activeGroups.TryGetValue(groupKey, out var group))
                {
                    group.IsMuted = isMuted;
                    Guid eventContext = Guid.Empty;
                    foreach (var vol in group.Volumes)
                    {
                        try
                        {
                            int hr = vol.SetMute(isMuted, ref eventContext);
                            if (!AudioHResults.IsSuccess(hr))
                            {
                                LogComFailure($"SetMute({groupKey})", hr);
                            }
                        }
                        catch (COMException comEx)
                        {
                            DiagnosticLogger.Instance.LogWarning($"[AudioSessionService] SetMute({groupKey}) COM error (hr=0x{comEx.HResult:X8}): {comEx.Message}");
                        }
                        catch (System.Exception swallowedEx3) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx3); }
                    }

                    if (raiseEvent)
                    {
                        RaiseSessionVolumeChanged(groupKey, group.Volume, isMuted);
                    }
                }
            }
        }

        public void AdjustSessionVolumeByProcessId(int processId, float deltaPercent)
        {
            if (_disposed) return;
            float deltaLinear = deltaPercent;
            var group = GetSessionByProcessId(processId);
            if (group != null)
            {
                float newVolume = Math.Clamp(group.Volume + deltaLinear, 0.0f, 1.0f);
                SetSessionVolume(group.GroupKey, newVolume);
            }
            else if (NeedsMta)
            {
                _writeChannel.Writer.TryWrite(() => AdjustInactiveSessionVolume(processId, deltaLinear));
            }
            else
            {
                AdjustInactiveSessionVolume(processId, deltaLinear);
            }
        }

        private void AdjustInactiveSessionVolume(int processId, float deltaLinear)
        {
            if (_disposed) return;
            // Inactive session caching (EC-5) with atomic delta aggregation
            string? procName = ResolveProcessName(processId);
            string groupKey = !string.IsNullOrEmpty(procName) ? procName : $"process_{processId}";

            float newVol = _pendingVolumeMap.AddOrUpdate(
                groupKey,
                _ =>
                {
                    float baseVol = 1.0f;
                    try
                    {
                        var s = _settingsManager.CurrentSettings;
                        if (s.PerAppMemory.TryGetValue(groupKey, out var mem))
                        {
                            baseVol = AudioMath.PercentToAmplitude(mem.LastVolumePercent);
                        }
                    }
                    catch (System.Exception swallowedEx4) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx4); }
                    return Math.Clamp(baseVol + deltaLinear, 0.0f, 1.0f);
                },
                (_, current) => Math.Clamp(current + deltaLinear, 0.0f, 1.0f)
            );

            ScheduleAppMemorySave(groupKey, AudioMath.AmplitudeToPercent(newVol));
        }

        private void ScheduleAppMemorySave(string groupKey, int volumePercent)
        {
            _dirtyAppMemory[groupKey] = volumePercent;
            _saveDebounceTimer.Change(350, Timeout.Infinite);
        }

        public void FlushSettings()
        {
            if (_dirtyAppMemory.IsEmpty) return;

            lock (_refreshLock)
            {
                try
                {
                    var settings = _settingsManager.CurrentSettings;
                    bool changed = false;
                    foreach (var kvp in _dirtyAppMemory)
                    {
                        string existingDeviceId = "";
                        if (settings.PerAppMemory.TryGetValue(kvp.Key, out var existing))
                        {
                            existingDeviceId = existing.PreferredRenderDeviceId;
                        }
                        settings.PerAppMemory[kvp.Key] = new AppMemoryEntry(kvp.Value, existingDeviceId);
                        changed = true;
                    }
                    if (changed)
                    {
                        _settingsManager.SaveSettings(settings);
                    }
                    _dirtyAppMemory.Clear();
                }
                catch (System.Exception swallowedEx5) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx5); }
            }
        }

        public void StartPeakMonitoring()
        {
            lock (_peakLock)
            {
                _peakUsers++;
                if (_isMonitoringPeak) return;
                _isMonitoringPeak = true;
                _peakCts = new CancellationTokenSource();
                _ = RunPeakMonitoringLoopAsync(_peakCts.Token);
            }
        }

        public void StopPeakMonitoring()
        {
            lock (_peakLock)
            {
                // Reference counted: closing the flyout must not stop the measuring that smart ducking still needs.
                if (_peakUsers > 0) _peakUsers--;
                if (_peakUsers > 0) return;
                if (!_isMonitoringPeak) return;
                _isMonitoringPeak = false;
                _peakCts?.Cancel();
                _peakCts?.Dispose();
                _peakCts = null;

                foreach (var group in _activeGroups.Values)
                {
                    group.SmoothedPeak = 0.0f;
                }
            }
        }

        private async Task RunPeakMonitoringLoopAsync(CancellationToken ct)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(16.666));
            try
            {
                while (await timer.WaitForNextTickAsync(ct))
                {
                    try
                    {
                        var groups = _activeGroups.Values.ToArray();
                        foreach (var group in groups)
                        {
                            float maxRaw = 0.0f;
                            var meters = group.GetMetersSnapshot();
                            foreach (var meter in meters)
                            {
                                try
                                {
                                    if (meter.GetPeakValue(out float raw) == 0 && raw > maxRaw)
                                    {
                                        maxRaw = raw;
                                    }
                                }
                                catch (System.Exception swallowedEx10)
                                {
                                    QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx10);
                                    // COM error or session ended
                                }
                            }
                            group.SmoothedPeak = AudioMath.SmoothPeakValue(maxRaw, group.SmoothedPeak);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception)
                    {
                        // Defensive catch prevents background timer crash from COM or collection anomalies
                    }
                }
            }
            catch (OperationCanceledException) { }
        }

        public int OnSessionCreated(IAudioSessionControl newSession)
        {
            try
            {
                if (_disposed || newSession == null) return AudioHResults.S_OK;

                if (newSession is IAudioSessionControl2 control2)
                {
                    if (control2.GetProcessId(out uint pid) == 0 && pid != 0)
                    {
                        string? procName = ResolveProcessName((int)pid);
                        if (!string.IsNullOrEmpty(procName) && _pendingVolumeMap.TryRemove(procName, out float targetVol))
                        {
                            if (newSession is ISimpleAudioVolume simpleVol)
                            {
                                Guid eventContext = Guid.Empty;
                                int hr = simpleVol.SetMasterVolume(targetVol, ref eventContext);
                                if (!AudioHResults.IsSuccess(hr))
                                {
                                    LogComFailure($"OnSessionCreated.SetMasterVolume({procName})", hr);
                                }
                            }
                        }
                    }
                }

                // Never block inside this COM callback (UnregisterSessionNotification waits for it to return).
                QueueSessionRefresh();
            }
            catch (Exception ex)
            {
                LogComException("OnSessionCreated", ex);
            }
            return AudioHResults.S_OK;
        }

        private static readonly ConcurrentDictionary<int, (string ProcName, string DispName, string? IconPath)> _processInfoCache = new();

        private static (string ProcName, string DispName, string? IconPath) ResolveProcessInfo(int pid)
        {
            if (pid <= 0) return ($"process_{pid}", $"process_{pid}", null);

            if (_processInfoCache.TryGetValue(pid, out var cached))
            {
                return cached;
            }

            string procName = $"process_{pid}";
            string dispName = procName;
            string? iconPath = null;

            try
            {
                // Query image path using PROCESS_QUERY_LIMITED_INFORMATION
                // Safe kernel query: works on protected/elevated processes, zero window messages, never hangs.
                nint hProcess = Win32Native.OpenProcess(Win32Native.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
                if (hProcess != nint.Zero)
                {
                    try
                    {
                        var sb = new System.Text.StringBuilder(1024);
                        uint size = (uint)sb.Capacity;
                        if (Win32Native.QueryFullProcessImageName(hProcess, 0, sb, ref size))
                        {
                            iconPath = sb.ToString();
                        }
                    }
                    finally
                    {
                        Win32Native.CloseHandle(hProcess);
                    }
                }

                if (!string.IsNullOrEmpty(iconPath))
                {
                    procName = System.IO.Path.GetFileNameWithoutExtension(iconPath).ToLowerInvariant();
                    dispName = System.IO.Path.GetFileNameWithoutExtension(iconPath);

                    if (System.IO.File.Exists(iconPath))
                    {
                        try
                        {
                            var fvi = System.Diagnostics.FileVersionInfo.GetVersionInfo(iconPath);
                            if (!string.IsNullOrWhiteSpace(fvi.FileDescription))
                            {
                                dispName = fvi.FileDescription;
                            }
                        }
                        catch (System.Exception swallowedEx6) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx6); }
                    }
                }
                else
                {
                    using var proc = Process.GetProcessById(pid);
                    procName = proc.ProcessName.ToLowerInvariant();
                    dispName = proc.ProcessName;
                }
            }
            catch (System.Exception swallowedEx11)
            {
                QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx11);
                // Process protected or terminated
            }

            if (_processInfoCache.Count > 256)
            {
                _processInfoCache.Clear();
            }

            var result = (procName, dispName, iconPath);
            _processInfoCache[pid] = result;
            return result;
        }

        private static string? ResolveProcessName(int pid)
        {
            if (pid <= 0) return null;
            return ResolveProcessInfo(pid).ProcName;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                _globalCts.Cancel();
                _globalCts.Dispose();
            }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            _writeChannel.Writer.TryComplete();

            lock (_peakLock) { _peakUsers = 0; }
            StopPeakMonitoring();

            FlushSettings();
            _saveDebounceTimer.Dispose();

            _deviceService.DefaultDeviceChanged -= OnDefaultDeviceChanged;
            _deviceService.DevicesChanged -= OnDevicesChanged;

            // Unregister outside _refreshLock under _managerSwapLock so in-flight OnSessionCreated callbacks cannot deadlock.
            lock (_managerSwapLock)
            {
                IAudioSessionManager2? oldManager;
                lock (_refreshLock)
                {
                    oldManager = _currentSessionManager;
                    _currentSessionManager = null;
                }

                if (oldManager != null)
                {
                    try { oldManager.UnregisterSessionNotification(this); } catch (System.Exception swallowedEx7) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx7); }
                    try { Marshal.ReleaseComObject(oldManager); } catch (System.Exception releaseEx) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(releaseEx); }
                }
            }

            lock (_refreshLock)
            {
                DisposeActiveGroups();
            }

            var enumerator = Interlocked.Exchange(ref _deviceEnumerator, null);
            if (enumerator != null)
            {
                try
                {
                    Marshal.ReleaseComObject(enumerator);
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
        }

        private sealed class SessionGroupHolder : IDisposable
        {
            public string GroupKey { get; set; } = "";
            public int PrimaryProcessId { get; set; }
            public string ProcessName { get; set; } = "";
            public string DisplayName { get; set; } = "";
            public string? IconPath { get; set; }
            public float Volume { get; set; } = 1.0f;
            public bool IsMuted { get; set; }
            public float SmoothedPeak { get; set; }

            public object MeterLock { get; } = new();
            public List<ISimpleAudioVolume> Volumes { get; } = [];
            public List<IAudioMeterInformation> Meters { get; } = [];
            public List<IAudioSessionControl> Controls { get; } = [];
            public List<int> ProcessIds { get; } = [];

            public void AddMeter(IAudioMeterInformation meter)
            {
                lock (MeterLock)
                {
                    Meters.Add(meter);
                }
            }

            public IAudioMeterInformation[] GetMetersSnapshot()
            {
                lock (MeterLock)
                {
                    return Meters.ToArray();
                }
            }

            public void Dispose()
            {
                foreach (var c in Controls)
                {
                    try { Marshal.ReleaseComObject(c); } catch (System.Exception swallowedEx8) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx8); }
                }
                Controls.Clear();
                Volumes.Clear();
                lock (MeterLock)
                {
                    Meters.Clear();
                }
            }
        }
    }
}
