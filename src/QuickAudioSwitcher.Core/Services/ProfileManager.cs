using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public sealed class ProfileManager : IProfileManager, IDisposable
    {
        private readonly List<AudioProfile> _profiles = [];
        private readonly object _lock = new();
        private readonly SettingsManager? _settingsManager;
        private readonly IAudioDeviceService? _deviceService;
        private readonly IAudioSessionService? _sessionService;
        private readonly IAudioRoutingService? _routingService;
        private readonly ILicenseService? _licenseService;
        private readonly System.Threading.SemaphoreSlim _activationSemaphore = new(1, 1);
        private bool _disposed;
        private long _activationSequence = 0;
        private long _lastCommittedSequence = 0;

        public IReadOnlyList<AudioProfile> Profiles
        {
            get
            {
                lock (_lock)
                {
                    return _profiles.ToList();
                }
            }
        }

        public AudioProfile? ActiveProfile { get; private set; }
        public event EventHandler<AudioProfile?>? ActiveProfileChanged;

        // Diagnostic / Test Compatibility Properties
        public TimeSpan LastActivationDuration { get; private set; }
        public string? AppliedRenderDevice { get; private set; }
        public string? AppliedCaptureDevice { get; private set; }
        public int AppliedOutputVolume { get; private set; }
        public int AppliedMicVolume { get; private set; }
        public bool AppliedMicUnmute { get; private set; }

        public ProfileManager(
            SettingsManager? settingsManager = null,
            IAudioDeviceService? deviceService = null,
            IAudioSessionService? sessionService = null,
            IAudioRoutingService? routingService = null,
            IEnumerable<AudioProfile>? initialProfiles = null,
            ILicenseService? licenseService = null)
        {
            _settingsManager = settingsManager;
            _deviceService = deviceService;
            _sessionService = sessionService;
            _routingService = routingService;
            _licenseService = licenseService;

            if (initialProfiles != null)
            {
                _profiles.AddRange(initialProfiles);
            }
            else if (_settingsManager != null)
            {
                var settings = _settingsManager.CurrentSettings;
                if (settings?.Profiles != null && settings.Profiles.Count > 0)
                {
                    _profiles.AddRange(settings.Profiles);
                }
            }

            if (_profiles.Count > 0)
            {
                ActiveProfile = _profiles[0];
            }
        }

        public void AddProfile(AudioProfile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (string.IsNullOrWhiteSpace(profile.Id)) throw new ArgumentException("Profile Id cannot be empty", nameof(profile));

            bool shouldActivate = false;
            lock (_lock)
            {
                if (_profiles.Any(p => string.Equals(p.Id, profile.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidOperationException($"Profile with Id '{profile.Id}' already exists.");
                }

                _profiles.Add(profile);
                PersistProfiles();

                if (ActiveProfile == null)
                {
                    ActiveProfile = profile;
                    shouldActivate = true;
                }
            }

            if (shouldActivate)
            {
                DispatchActiveProfileChanged(profile);
            }
        }

        public void UpdateProfile(AudioProfile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (string.IsNullOrWhiteSpace(profile.Id)) throw new ArgumentException("Profile Id cannot be empty", nameof(profile));

            bool wasActive = false;
            lock (_lock)
            {
                int index = _profiles.FindIndex(p => string.Equals(p.Id, profile.Id, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                {
                    throw new KeyNotFoundException($"Profile with Id '{profile.Id}' not found.");
                }

                _profiles[index] = profile;
                PersistProfiles();

                if (ActiveProfile != null && string.Equals(ActiveProfile.Id, profile.Id, StringComparison.OrdinalIgnoreCase))
                {
                    ActiveProfile = profile;
                    wasActive = true;
                }
            }

            if (wasActive)
            {
                DispatchActiveProfileChanged(profile);
            }
        }

        public void DeleteProfile(string profileId)
        {
            if (string.IsNullOrWhiteSpace(profileId)) return;

            AudioProfile? nextActive = null;
            bool activeChanged = false;

            lock (_lock)
            {
                int index = _profiles.FindIndex(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                {
                    bool wasActive = ActiveProfile != null && string.Equals(ActiveProfile.Id, profileId, StringComparison.OrdinalIgnoreCase);
                    _profiles.RemoveAt(index);
                    PersistProfiles();

                    if (wasActive)
                    {
                        ActiveProfile = _profiles.FirstOrDefault();
                        nextActive = ActiveProfile;
                        activeChanged = true;
                    }
                }
            }

            if (activeChanged)
            {
                DispatchActiveProfileChanged(nextActive);
            }
        }

        public AudioProfile? GetProfile(string profileId)
        {
            if (string.IsNullOrWhiteSpace(profileId)) return null;
            lock (_lock)
            {
                return _profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
            }
        }

        public bool ActivateProfile(string profileId)
        {
            if (string.IsNullOrWhiteSpace(profileId)) return false;
            // v4 Entitlement: Manual profile activation is Free (automated rules remain Pro in AutoSwitchRuleEngine).

            if (!_activationSemaphore.Wait(3000))
            {
                Debug.WriteLine("[ProfileManager] Activation timed out waiting for prior activation to complete.");
                return false;
            }

            var sw = Stopwatch.StartNew();
            try
            {
                AudioProfile target;
                long activationId;
                bool isLatest = false;
                AudioProfile? committedProfile = null;

                lock (_lock)
                {
                    var found = _profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
                    if (found == null) return false;
                    target = found;
                    activationId = ++_activationSequence;

                    bool hasExternalOps =
                        ((!string.IsNullOrWhiteSpace(target.RenderDeviceId) || !string.IsNullOrWhiteSpace(target.FallbackRenderDeviceId)) && _deviceService != null) ||
                        ((!string.IsNullOrWhiteSpace(target.CaptureDeviceId) || !string.IsNullOrWhiteSpace(target.FallbackCaptureDeviceId)) && _deviceService != null) ||
                        (_sessionService != null && ((target.AppVolumeOverrides != null && target.AppVolumeOverrides.Count > 0) || (target.AppMuteOverrides != null && target.AppMuteOverrides.Count > 0))) ||
                        (_routingService != null && target.AppRoutingOverrides != null && target.AppRoutingOverrides.Count > 0);

                    if (!hasExternalOps)
                    {
                        _lastCommittedSequence = activationId;
                        ActiveProfile = target;
                        AppliedRenderDevice = target.RenderDeviceId;
                        AppliedCaptureDevice = target.CaptureDeviceId;
                        AppliedOutputVolume = target.DefaultOutputVolume;
                        AppliedMicVolume = target.DefaultMicVolume;
                        AppliedMicUnmute = target.ForceMicUnmute;
                        committedProfile = target;
                        isLatest = true;
                    }
                }

                if (isLatest && committedProfile != null)
                {
                    sw.Stop();
                    LastActivationDuration = sw.Elapsed;
                    DispatchActiveProfileChanged(committedProfile);
                    return true;
                }

                string renderId = _deviceService == null ? target.RenderDeviceId :
                    DefaultDeviceOverride.Resolve(_deviceService, EDataFlow.eRender, target.RenderDeviceId, target.FallbackRenderDeviceId);
                string captureId = _deviceService == null ? target.CaptureDeviceId :
                    DefaultDeviceOverride.Resolve(_deviceService, EDataFlow.eCapture, target.CaptureDeviceId, target.FallbackCaptureDeviceId);

                // 1. Playback device switch (H-3: route through DeviceSwitch)
                if (!string.IsNullOrWhiteSpace(renderId) && _deviceService != null)
                {
                    try
                    {
                        var activeRender = _deviceService.GetActiveDevices(EDataFlow.eRender);
                        if (activeRender.Any(d => string.Equals(d.Id, renderId, StringComparison.OrdinalIgnoreCase)))
                        {
                            bool linkComms = _settingsManager?.CurrentSettings.Devices.KeepCommunicationsLinked ?? true;
                            DeviceSwitch.SetOutput(_deviceService, renderId, linkComms);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[ProfileManager] Render device activation error: {ex.Message}");
                    }
                }

                // 2. Capture device switch (H-3: route through DeviceSwitch)
                if (!string.IsNullOrWhiteSpace(captureId) && _deviceService != null)
                {
                    try
                    {
                        var activeCapture = _deviceService.GetActiveDevices(EDataFlow.eCapture);
                        if (activeCapture.Any(d => string.Equals(d.Id, captureId, StringComparison.OrdinalIgnoreCase)))
                        {
                            DeviceSwitch.SetInput(_deviceService, captureId);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[ProfileManager] Capture device activation error: {ex.Message}");
                    }
                }

                // 3. Playback volume & mute
                if (!string.IsNullOrWhiteSpace(renderId) && _deviceService != null)
                {
                    try
                    {
                        float volScalar = AudioMath.PercentToAmplitude(target.DefaultOutputVolume);
                        _deviceService.SetMasterVolume(renderId, volScalar);
                        _deviceService.SetMasterMute(renderId, target.IsPlaybackMuted);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[ProfileManager] Render volume error: {ex.Message}");
                    }
                }

                // 4. Capture volume & unmute/mute (use resolved captureId so fallback capture device receives volume/mute)
                if (!string.IsNullOrWhiteSpace(captureId) && _deviceService != null)
                {
                    try
                    {
                        float volScalar = AudioMath.PercentToAmplitude(target.DefaultMicVolume);
                        _deviceService.SetMasterVolume(captureId, volScalar);

                        if (target.ForceMicUnmute)
                        {
                            _deviceService.SetMasterMute(captureId, false);
                        }
                        else
                        {
                            _deviceService.SetMasterMute(captureId, true);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[ProfileManager] Capture volume/unmute error: {ex.Message}");
                    }
                }

                // 5. Per-app volume overrides
                if (_sessionService != null && target.AppVolumeOverrides != null && target.AppVolumeOverrides.Count > 0)
                {
                    foreach (var (procKey, volPercent) in target.AppVolumeOverrides)
                    {
                        try
                        {
                            _sessionService.SetSessionVolume(procKey, AudioMath.PercentToAmplitude(volPercent));
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"[ProfileManager] App volume override error for {procKey}: {ex.Message}");
                        }
                    }
                }

                // 6. Per-app mute overrides
                if (_sessionService != null && target.AppMuteOverrides != null && target.AppMuteOverrides.Count > 0)
                {
                    foreach (var (procKey, isMuted) in target.AppMuteOverrides)
                    {
                        if (string.IsNullOrWhiteSpace(procKey)) continue;

                        try
                        {
                            _sessionService.SetSessionMute(procKey, isMuted);
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"[ProfileManager] App mute override error for {procKey}: {ex.Message}");
                        }
                    }
                }

                // 7. Per-app routing overrides
                if (_routingService != null && target.AppRoutingOverrides != null && target.AppRoutingOverrides.Count > 0)
                {
                    foreach (var (procKey, devId) in target.AppRoutingOverrides)
                    {
                        try
                        {
                            _routingService.RouteProcess(procKey, devId, persist: false);
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"[ProfileManager] App routing override error for {procKey}: {ex.Message}");
                        }
                    }
                }

                // 8. Update ActiveProfile state
                isLatest = false;
                committedProfile = null;
                lock (_lock)
                {
                    var currentInList = _profiles.FirstOrDefault(p => string.Equals(p.Id, target.Id, StringComparison.OrdinalIgnoreCase));
                    if (currentInList == null)
                    {
                        // Target was deleted concurrently; retain fallback ActiveProfile set by DeleteProfile
                        sw.Stop();
                        LastActivationDuration = sw.Elapsed;
                        return false;
                    }

                    if (activationId > _lastCommittedSequence)
                    {
                        _lastCommittedSequence = activationId;
                        ActiveProfile = currentInList;
                        AppliedRenderDevice = renderId;
                        AppliedCaptureDevice = captureId;
                        AppliedOutputVolume = target.DefaultOutputVolume;
                        AppliedMicVolume = target.DefaultMicVolume;
                        AppliedMicUnmute = target.ForceMicUnmute;
                        committedProfile = currentInList;
                        isLatest = true;
                    }

                }

                sw.Stop();
                LastActivationDuration = sw.Elapsed;

                // 9. Safely invoke ActiveProfileChanged only for latest committed activation
                if (isLatest && committedProfile != null)
                {
                    DispatchActiveProfileChanged(committedProfile);
                }

                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ProfileManager] Activation failed: {ex.Message}");
                sw.Stop();
                LastActivationDuration = sw.Elapsed;
                return false;
            }
            finally
            {
                _activationSemaphore.Release();
            }
        }

        public bool ActivateNextProfile()
        {
            string targetId;
            lock (_lock)
            {
                if (_profiles.Count == 0) return false;
                if (ActiveProfile == null)
                {
                    targetId = _profiles[0].Id;
                }
                else
                {
                    int currentIndex = _profiles.FindIndex(p => string.Equals(p.Id, ActiveProfile.Id, StringComparison.OrdinalIgnoreCase));
                    int nextIndex = (currentIndex < 0) ? 0 : (currentIndex + 1) % _profiles.Count;
                    targetId = _profiles[nextIndex].Id;
                }
            }

            return ActivateProfile(targetId);
        }

        public Task<bool> ActivateProfileAsync(string profileId)
        {
            return Task.Run(() => ActivateProfile(profileId));
        }

        private void DispatchActiveProfileChanged(AudioProfile? profile)
        {
            var handler = ActiveProfileChanged;
            if (handler == null) return;

            foreach (var subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((EventHandler<AudioProfile?>)subscriber).Invoke(this, profile);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[ProfileManager] ActiveProfileChanged subscriber threw exception: {ex.Message}");
                }
            }
        }

        private void PersistProfiles()
        {
            try
            {
                if (_settingsManager != null)
                {
                    var settings = _settingsManager.CurrentSettings;
                    settings.Profiles = _profiles.ToList();
                    _settingsManager.SaveSettings(settings);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ProfileManager] Failed to persist profiles: {ex.Message}");
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ComHelper.SafeDispose(_activationSemaphore);
            GC.SuppressFinalize(this);
        }
    }
}
