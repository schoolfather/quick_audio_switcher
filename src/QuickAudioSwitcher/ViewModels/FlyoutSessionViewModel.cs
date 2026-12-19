using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.ViewModels
{
    public class FlyoutSessionViewModel : ViewModelBase
    {
        private readonly IAudioRoutingService? _routingService;
        private readonly ILicenseService? _licenseService;
        private readonly Action? _onRequestPaywall;
        private readonly Func<bool>? _onTryConsumePerAppMixer;
        private float _volume;
        private bool _isMuted;
        private float _peakValue;
        private RoutingDeviceOption? _selectedPlaybackDevice;
        private bool _isUpdatingFromService;
        private bool _isRoutingPending;
        private bool _hasRoutingError;
        private string? _routingErrorMessage;
        private string? _customRoutedEndpointText;
        private bool _isPinned;
        private bool _isFocused;
        private bool _isRecentlyActive;

        public string GroupKey { get; set; } = "";
        public string ProcessName { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public uint ProcessId { get; set; }

        public bool IsRecentlyActive
        {
            get => _isRecentlyActive;
            set
            {
                if (SetProperty(ref _isRecentlyActive, value))
                {
                    OnPropertyChanged(nameof(ShowRecentSoundBadge));
                }
            }
        }

        public bool ShowRecentSoundBadge => _isRecentlyActive;
        public string RecentSoundBadgeText => Loc.Get("Flyout_Apps_RecentSoundBadge");

        public bool IsPinned
        {
            get => _isPinned;
            set
            {
                if (SetProperty(ref _isPinned, value))
                {
                    OnPropertyChanged(nameof(PinTooltip));
                    OnPropertyChanged(nameof(PinSymbol));
                }
            }
        }

        public string PinTooltip => Loc.Get(IsPinned ? "Flyout_Apps_UnpinTooltip" : "Flyout_Apps_PinTooltip");
        public Wpf.Ui.Controls.SymbolRegular PinSymbol => Wpf.Ui.Controls.SymbolRegular.Pin24;

        public bool IsFocused
        {
            get => _isFocused;
            set => SetProperty(ref _isFocused, value);
        }

        public void NotifyLocalizationChanged()
        {
            OnPropertyChanged(nameof(VolumePercentText));
            OnPropertyChanged(nameof(RoutedEndpointText));
            OnPropertyChanged(nameof(CurrentRouteTooltip));
            OnPropertyChanged(nameof(PinTooltip));
            OnPropertyChanged(nameof(RecentSoundBadgeText));
        }

        /// <summary>The application's icon, when it could be read.</summary>
        public System.Windows.Media.ImageSource? Icon { get; set; }
        public bool HasIcon => Icon != null;

        public float Volume
        {
            get => _volume;
            set
            {
                if (Math.Abs(_volume - value) > 0.0001f)
                {
                    if (SetProperty(ref _volume, value))
                    {
                        OnPropertyChanged(nameof(VolumePercent));
                        OnPropertyChanged(nameof(VolumePercentText));
                        OnPropertyChanged(nameof(MuteIcon));
                        OnPropertyChanged(nameof(MuteSymbol));
                        OnPropertyChanged(nameof(IsSilent));
                    }
                }
            }
        }

        public double VolumePercent
        {
            get => AudioMath.AmplitudeToPercent(Volume);
            set
            {
                Volume = AudioMath.PercentToAmplitude((int)value);
                OnPropertyChanged(nameof(VolumePercent));
                OnPropertyChanged(nameof(VolumePercentText));
                OnPropertyChanged(nameof(MuteIcon));
                OnPropertyChanged(nameof(MuteSymbol));
                OnPropertyChanged(nameof(IsSilent));
            }
        }

        public string VolumePercentText => (IsMuted || VolumePercent <= 0) ? Loc.Get("Common_Muted") : $"{(int)VolumePercent}%";

        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                if (SetProperty(ref _isMuted, value))
                {
                    OnPropertyChanged(nameof(MuteIcon));
                    OnPropertyChanged(nameof(MuteSymbol));
                    OnPropertyChanged(nameof(IsSilent));
                    OnPropertyChanged(nameof(VolumePercentText));
                }
            }
        }

        public string MuteIcon => (IsMuted || VolumePercent <= 0) ? "🔇" : "🔊";
        public Wpf.Ui.Controls.SymbolRegular MuteSymbol => (IsMuted || VolumePercent <= 0) ? Wpf.Ui.Controls.SymbolRegular.SpeakerMute24 : Wpf.Ui.Controls.SymbolRegular.Speaker224;
        public bool IsSilent => IsMuted || VolumePercent <= 0;

        public float PeakValue
        {
            get => _peakValue;
            set => SetProperty(ref _peakValue, value);
        }

        public ObservableCollection<RoutingDeviceOption> AvailablePlaybackDevices { get; } = [];

        /// <summary>Windows cannot route the shared "System sounds" session per app, so no output picker for it.</summary>
        public bool CanRoute => !string.Equals(GroupKey, "#systemsounds", StringComparison.OrdinalIgnoreCase);

        /// <summary>Routes this app to the given playback device (drag-and-drop target). False when it cannot.</summary>
        public bool RouteToDevice(string deviceId)
        {
            if (!CanRoute || string.IsNullOrEmpty(deviceId)) return false;
            var option = AvailablePlaybackDevices.FirstOrDefault(o => string.Equals(o.Id, deviceId, StringComparison.OrdinalIgnoreCase));
            if (option == null) return false;
            SelectedPlaybackDevice = option;
            return true;
        }

        // Alias for tests/compatibility
        public ObservableCollection<RoutingDeviceOption> AvailableDevices => AvailablePlaybackDevices;

        public RoutingDeviceOption? SelectedPlaybackDevice
        {
            get => _selectedPlaybackDevice;
            set
            {
                var previous = _selectedPlaybackDevice;
                if (SetProperty(ref _selectedPlaybackDevice, value))
                {
                    OnPropertyChanged(nameof(SelectedDevice));
                    OnPropertyChanged(nameof(SelectedDeviceId));
                    OnPropertyChanged(nameof(RoutedDeviceId));
                    OnPropertyChanged(nameof(RoutedEndpointText));
                    OnPropertyChanged(nameof(IsCustomRouted));
                    OnPropertyChanged(nameof(CurrentRouteTooltip));
                    OnPropertyChanged(nameof(RouteButtonIcon));
                    OnPropertyChanged(nameof(RouteButtonBackgroundBrush));
                    OnPropertyChanged(nameof(RouteButtonBorderBrush));

                    if (!_isUpdatingFromService && _routingService != null && value != null)
                    {
                        ApplyRoutingChange(value, previous);
                    }
                }
            }
        }

        // Aliases for tests/compatibility
        public RoutingDeviceOption? SelectedDevice
        {
            get => SelectedPlaybackDevice;
            set => SelectedPlaybackDevice = value;
        }

        public string SelectedDeviceId =>
            (SelectedPlaybackDevice != null && !SelectedPlaybackDevice.IsSystemDefault && !string.IsNullOrEmpty(SelectedPlaybackDevice.Id))
                ? SelectedPlaybackDevice.Id
                : "";

        public string? RoutedDeviceId
        {
            get => IsCustomRouted ? SelectedPlaybackDevice?.Id : null;
            set
            {
                if (value != RoutedDeviceId)
                {
                    SyncRoutedEndpoint(value);
                    OnPropertyChanged(nameof(RoutedDeviceId));
                    OnPropertyChanged(nameof(SelectedDeviceId));
                    OnPropertyChanged(nameof(IsCustomRouted));
                }
            }
        }

        public string RoutedEndpointText
        {
            get
            {
                if (_customRoutedEndpointText != null) return _customRoutedEndpointText;
                return IsCustomRouted ? $"🎧 {SelectedPlaybackDevice?.DisplayName}" : Loc.Get("Routing_DefaultShort");
            }
            set
            {
                if (SetProperty(ref _customRoutedEndpointText, value))
                {
                    OnPropertyChanged(nameof(RoutedEndpointText));
                }
            }
        }

        public bool IsCustomRouted =>
            SelectedPlaybackDevice != null && !SelectedPlaybackDevice.IsSystemDefault && !string.IsNullOrEmpty(SelectedPlaybackDevice.Id);

        public string CurrentRouteTooltip =>
            IsCustomRouted
                ? Loc.Format("Routing_RoutedTo", SelectedPlaybackDevice?.DisplayName)
                : Loc.Get("Routing_SystemDefault");

        public string RouteButtonIcon => IsCustomRouted ? (SelectedPlaybackDevice?.Icon ?? "🔀") : "🔀";
        public string RouteButtonBackgroundBrush => IsCustomRouted ? "#330078D4" : "#1AFFFFFF";
        public string RouteButtonBorderBrush => IsCustomRouted ? "#664CC2FF" : "#33FFFFFF";

        public bool IsRoutingPending
        {
            get => _isRoutingPending;
            private set => SetProperty(ref _isRoutingPending, value);
        }

        public bool IsRoutingEnabled => _routingService == null || _routingService.IsRoutingSupported;

        public bool HasRoutingError
        {
            get => _hasRoutingError;
            private set => SetProperty(ref _hasRoutingError, value);
        }

        public string? RoutingErrorMessage
        {
            get => _routingErrorMessage;
            private set => SetProperty(ref _routingErrorMessage, value);
        }

        public bool IsPro => _licenseService == null || _licenseService.IsPro;

        public FlyoutSessionViewModel(
            IAudioRoutingService? routingService = null,
            ILicenseService? licenseService = null,
            Action? onRequestPaywall = null,
            Func<bool>? onTryConsumePerAppMixer = null)
        {
            _routingService = routingService;
            _licenseService = licenseService;
            _onRequestPaywall = onRequestPaywall;
            _onTryConsumePerAppMixer = onTryConsumePerAppMixer;
        }

        public void UpdateAvailableDevices(IEnumerable<RoutingDeviceOption> devices, string? currentRouteDeviceId)
        {
            _isUpdatingFromService = true;
            try
            {
                var source = devices as IReadOnlyList<RoutingDeviceOption> ?? devices.ToList();

                // Diff in place to prevent ComboBox thrashing/closing on live updates.
                for (int i = AvailablePlaybackDevices.Count - 1; i >= 0; i--)
                {
                    var existing = AvailablePlaybackDevices[i];
                    if (!source.Any(d => RoutingOptionsMatch(d, existing)))
                    {
                        AvailablePlaybackDevices.RemoveAt(i);
                    }
                }

                for (int idx = 0; idx < source.Count; idx++)
                {
                    var d = source[idx];
                    int existingIdx = -1;
                    for (int j = 0; j < AvailablePlaybackDevices.Count; j++)
                    {
                        if (RoutingOptionsMatch(AvailablePlaybackDevices[j], d))
                        {
                            existingIdx = j;
                            break;
                        }
                    }

                    if (existingIdx == -1)
                    {
                        AvailablePlaybackDevices.Insert(Math.Min(idx, AvailablePlaybackDevices.Count), d);
                    }
                    else
                    {
                        var existing = AvailablePlaybackDevices[existingIdx];
                        if (!ReferenceEquals(existing, d) &&
                            (!string.Equals(existing.DisplayName, d.DisplayName, StringComparison.Ordinal) ||
                             !string.Equals(existing.Icon, d.Icon, StringComparison.Ordinal)))
                        {
                            AvailablePlaybackDevices[existingIdx] = d;
                        }
                        if (existingIdx != idx && idx < AvailablePlaybackDevices.Count)
                        {
                            AvailablePlaybackDevices.Move(existingIdx, idx);
                        }
                    }
                }

                RoutingDeviceOption? matched = null;
                if (string.IsNullOrEmpty(currentRouteDeviceId))
                {
                    matched = AvailablePlaybackDevices.FirstOrDefault(x => x.IsSystemDefault);
                }
                else
                {
                    matched = AvailablePlaybackDevices.FirstOrDefault(x =>
                        string.Equals(x.Id, currentRouteDeviceId, StringComparison.OrdinalIgnoreCase));
                }

                SelectedPlaybackDevice = matched
                    ?? AvailablePlaybackDevices.FirstOrDefault(x => x.IsSystemDefault)
                    ?? AvailablePlaybackDevices.FirstOrDefault();
            }
            finally
            {
                _isUpdatingFromService = false;
            }
        }

        private static bool RoutingOptionsMatch(RoutingDeviceOption a, RoutingDeviceOption b)
        {
            if (a.IsSystemDefault && b.IsSystemDefault) return true;
            if (a.IsSystemDefault != b.IsSystemDefault) return false;
            return string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
        }

        public void SyncRoutedEndpoint(string? deviceId)
        {
            _isUpdatingFromService = true;
            try
            {
                if (string.IsNullOrEmpty(deviceId))
                {
                    SelectedPlaybackDevice = AvailablePlaybackDevices.FirstOrDefault(d => d.IsSystemDefault) ?? AvailablePlaybackDevices.FirstOrDefault();
                }
                else
                {
                    SelectedPlaybackDevice = AvailablePlaybackDevices.FirstOrDefault(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase))
                                             ?? AvailablePlaybackDevices.FirstOrDefault(d => d.IsSystemDefault)
                                             ?? AvailablePlaybackDevices.FirstOrDefault();
                }
            }
            finally
            {
                _isUpdatingFromService = false;
            }
        }

        private void ApplyRoutingChange(RoutingDeviceOption option, RoutingDeviceOption? previousOption)
        {
            if (_routingService == null) return;

            if (!option.IsSystemDefault && !string.IsNullOrEmpty(option.Id))
            {
                bool allowed = _onTryConsumePerAppMixer != null
                    ? _onTryConsumePerAppMixer()
                    : (_licenseService == null || _licenseService.IsPro || _licenseService.TryConsumeFreeUse(ProFeature.PerAppMixer));

                if (!allowed)
                {
                    _isUpdatingFromService = true;
                    try
                    {
                        SelectedPlaybackDevice = previousOption ?? AvailablePlaybackDevices.FirstOrDefault(d => d.IsSystemDefault);
                    }
                    finally
                    {
                        _isUpdatingFromService = false;
                    }
                    if (_onTryConsumePerAppMixer == null)
                    {
                        _onRequestPaywall?.Invoke();
                    }
                    return;
                }
            }

            string targetKey = !string.IsNullOrWhiteSpace(ProcessName) ? ProcessName : GroupKey;
            IsRoutingPending = true;

            try
            {
                if (option.IsSystemDefault || string.IsNullOrEmpty(option.Id))
                {
                    _routingService.UnrouteProcess(targetKey);
                }
                else
                {
                    _routingService.RouteProcess(targetKey, option.Id);
                }

                HasRoutingError = false;
                RoutingErrorMessage = null;
                _customRoutedEndpointText = null;
            }
            catch (Exception ex)
            {
                QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogError($"[Routing] Could not route '{targetKey}' to '{option.DisplayName}'", ex);
                HasRoutingError = true;
                RoutingErrorMessage = ex.Message;

                _isUpdatingFromService = true;
                try
                {
                    SelectedPlaybackDevice = AvailablePlaybackDevices.FirstOrDefault(d => d.IsSystemDefault) ?? previousOption;
                }
                finally
                {
                    _isUpdatingFromService = false;
                }
            }
            finally
            {
                IsRoutingPending = false;
            }
        }
    }
}
