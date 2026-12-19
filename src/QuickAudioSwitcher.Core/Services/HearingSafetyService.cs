using System;
using System.Collections.Generic;
using System.Linq;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services;

/// <summary>
/// v5.4.0 Hearing Safety &amp; Priority Failover Service:
/// - Max Volume Cap (Free): monitors active default render volume and clamps above MaxVolumeCapPercent (50..95%).
/// - Preferred Device Priority Order (Pro): when the active default output device disconnects/unplugs,
///   deterministically switches via DeviceSwitch.SetOutput to the highest-priority active device in PreferredOutputDeviceIds.
/// </summary>
public sealed class HearingSafetyService : IHearingSafetyService
{
    private readonly IAudioDeviceService _deviceService;
    private readonly SettingsManager _settingsManager;
    private readonly ILicenseService? _licenseService;
    private readonly object _lock = new();

    private string? _lastDefaultRenderId;
    private HashSet<string> _lastActiveRenderIds = new(StringComparer.OrdinalIgnoreCase);
    private bool _started;
    private bool _disposed;

    public event EventHandler<int>? VolumeClamped;
    public event EventHandler<string>? PriorityDeviceSwitched;

    public HearingSafetyService(
        IAudioDeviceService deviceService,
        SettingsManager settingsManager,
        ILicenseService? licenseService = null)
    {
        _deviceService = deviceService ?? throw new ArgumentNullException(nameof(deviceService));
        _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        _licenseService = licenseService;
    }

    public bool IsMaxVolumeCapEnabled => _settingsManager.CurrentSettings.HearingSafety?.EnableMaxVolumeCap == true;

    public int MaxVolumeCapPercent => Math.Clamp(_settingsManager.CurrentSettings.HearingSafety?.MaxVolumeCapPercent ?? 85, 50, 95);

    private bool IsProEntitled => _licenseService == null || _licenseService.IsPro;

    public void Start()
    {
        lock (_lock)
        {
            if (_started || _disposed) return;
            _started = true;
            SnapshotRenderDevicesLocked();
        }

        _deviceService.DeviceVolumeChanged += OnDeviceVolumeChanged;
        _deviceService.DefaultDeviceChanged += OnDefaultDeviceChanged;
        _deviceService.DevicesChanged += OnDevicesChanged;
        _settingsManager.SettingsChanged += OnSettingsChanged;

        EnforceCurrentDefaultVolume();
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (!_started) return;
            _started = false;
        }

        _deviceService.DeviceVolumeChanged -= OnDeviceVolumeChanged;
        _deviceService.DefaultDeviceChanged -= OnDefaultDeviceChanged;
        _deviceService.DevicesChanged -= OnDevicesChanged;
        _settingsManager.SettingsChanged -= OnSettingsChanged;
    }

    public void EnforceCurrentDefaultVolume()
    {
        if (_disposed || !IsMaxVolumeCapEnabled) return;

        try
        {
            var defaultRender = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)
                             ?? _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole);
            if (defaultRender == null) return;

            int cap = MaxVolumeCapPercent;
            float capLinear = cap / 100f;
            if (defaultRender.MasterVolume > capLinear + 0.005f)
            {
                _deviceService.SetMasterVolume(defaultRender.Id, capLinear);
                RaiseVolumeClamped(cap);
            }
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogError("[HearingSafety] EnforceCurrentDefaultVolume failed", ex);
        }
    }

    private void OnSettingsChanged(object? sender, AppSettings e)
    {
        EnforceCurrentDefaultVolume();
    }

    private void OnDefaultDeviceChanged(object? sender, (string DeviceId, ERole Role) e)
    {
        if (_disposed) return;

        try
        {
            var defaultRender = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);
            if (defaultRender != null)
            {
                lock (_lock)
                {
                    _lastDefaultRenderId = defaultRender.Id;
                }
            }
            EnforceCurrentDefaultVolume();
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
        }
    }

    private void OnDeviceVolumeChanged(object? sender, (string DeviceId, float Volume, bool IsMuted) e)
    {
        if (_disposed || !IsMaxVolumeCapEnabled) return;

        try
        {
            var defaultRender = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)
                             ?? _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole);
            if (defaultRender == null || !string.Equals(defaultRender.Id, e.DeviceId, StringComparison.OrdinalIgnoreCase))
                return;

            int cap = MaxVolumeCapPercent;
            float capLinear = cap / 100f;
            if (e.Volume > capLinear + 0.005f)
            {
                _deviceService.SetMasterVolume(e.DeviceId, capLinear);
                RaiseVolumeClamped(cap);
            }
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogError("[HearingSafety] OnDeviceVolumeChanged clamp failed", ex);
        }
    }

    private void OnDevicesChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;

        string? switchTargetId = null;
        try
        {
            var activeDevices = _deviceService.GetActiveDevices(EDataFlow.eRender);
            var activeIds = new HashSet<string>(activeDevices.Select(d => d.Id), StringComparer.OrdinalIgnoreCase);

            string? previousDefaultId;
            bool wasActiveBefore;
            lock (_lock)
            {
                previousDefaultId = _lastDefaultRenderId;
                wasActiveBefore = !string.IsNullOrEmpty(previousDefaultId) && _lastActiveRenderIds.Contains(previousDefaultId);
                _lastActiveRenderIds = activeIds;
            }

            bool previousDefaultDisconnected = wasActiveBefore && !string.IsNullOrEmpty(previousDefaultId) && !activeIds.Contains(previousDefaultId);
            if (previousDefaultDisconnected && IsProEntitled)
            {
                var priorityList = _settingsManager.CurrentSettings.HearingSafety?.PreferredOutputDeviceIds;
                if (priorityList is { Count: > 0 })
                {
                    foreach (var preferredId in priorityList)
                    {
                        if (!string.IsNullOrWhiteSpace(preferredId) && activeIds.Contains(preferredId))
                        {
                            switchTargetId = preferredId;
                            break;
                        }
                    }
                }
            }

            if (switchTargetId != null)
            {
                var currentDefault = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);
                if (currentDefault == null || !string.Equals(currentDefault.Id, switchTargetId, StringComparison.OrdinalIgnoreCase))
                {
                    bool linkComms = _settingsManager.CurrentSettings.Devices?.KeepCommunicationsLinked ?? true;
                    DeviceSwitch.SetOutput(_deviceService, switchTargetId, linkComms);
                    lock (_lock)
                    {
                        _lastDefaultRenderId = switchTargetId;
                    }
                }
                else
                {
                    switchTargetId = null;
                }
            }
            else
            {
                var currentDefault = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);
                lock (_lock)
                {
                    _lastDefaultRenderId = currentDefault?.Id;
                }
            }
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogError("[HearingSafety] OnDevicesChanged failed", ex);
        }

        if (switchTargetId != null)
        {
            try { PriorityDeviceSwitched?.Invoke(this, switchTargetId); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }
    }

    private void SnapshotRenderDevicesLocked()
    {
        try
        {
            var activeDevices = _deviceService.GetActiveDevices(EDataFlow.eRender);
            _lastActiveRenderIds = new HashSet<string>(activeDevices.Select(d => d.Id), StringComparer.OrdinalIgnoreCase);
            var currentDefault = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)
                              ?? _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole);
            _lastDefaultRenderId = currentDefault?.Id;
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
        }
    }

    private void RaiseVolumeClamped(int capPercent)
    {
        try { VolumeClamped?.Invoke(this, capPercent); }
        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        GC.SuppressFinalize(this);
    }
}
