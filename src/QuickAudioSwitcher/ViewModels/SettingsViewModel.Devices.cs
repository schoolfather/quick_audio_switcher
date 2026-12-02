using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace QuickAudioSwitcher.ViewModels
{
    public class DeviceItemViewModel : ViewModelBase
    {
        private readonly DevicesSettings _devicesSettings;
        private readonly Action _onChangedCallback;

        private string _customAlias;
        private string _customIcon;
        private bool _isHidden;
        private bool _preventAutoHijack;

        public string Id { get; }
        public string HardwareName { get; }
        public EDataFlow DataFlow { get; }
        public bool IsPlayback => DataFlow == EDataFlow.eRender;
        public bool IsCapture => DataFlow == EDataFlow.eCapture;
        public bool IsDefault { get; }
        public bool IsControllerAudio { get; }

        public const string AutoIcon = "Auto";

        public IReadOnlyList<string> AvailableIcons { get; } =
            [AutoIcon, "Headset", "Speakers", "Monitor", "TV", "Headphones", "Mic", "Studio Mic"];

        public string CustomAlias
        {
            get => _customAlias;
            set
            {
                if (SetProperty(ref _customAlias, value))
                {
                    OnPropertyChanged(nameof(EffectiveDisplayName));
                    UpdateMetadata();
                    _onChangedCallback();
                }
            }
        }

        public string EffectiveDisplayName => !string.IsNullOrWhiteSpace(CustomAlias) ? CustomAlias : HardwareName;

        public string CustomIcon
        {
            get => _customIcon;
            set
            {
                if (SetProperty(ref _customIcon, value))
                {
                    UpdateMetadata();
                    _onChangedCallback();
                }
            }
        }

        public bool IsHidden
        {
            get => _isHidden;
            set
            {
                if (SetProperty(ref _isHidden, value))
                {
                    if (value && !_devicesSettings.HiddenDeviceIds.Contains(Id))
                    {
                        _devicesSettings.HiddenDeviceIds.Add(Id);
                    }
                    else if (!value)
                    {
                        _devicesSettings.HiddenDeviceIds.Remove(Id);
                    }
                    _onChangedCallback();
                }
            }
        }

        public bool PreventAutoHijack
        {
            get => _preventAutoHijack;
            set
            {
                if (SetProperty(ref _preventAutoHijack, value))
                {
                    UpdateMetadata();
                    _onChangedCallback();
                }
            }
        }

        private int _maxVolumePercent = 100;

        /// <summary>Pro: maximum volume of this playback device in percent; 100 = no limit.</summary>
        public int MaxVolumePercent
        {
            get => _maxVolumePercent;
            set
            {
                int v = Math.Clamp(value, 10, 100);
                if (!SetProperty(ref _maxVolumePercent, v)) return;
                OnPropertyChanged(nameof(MaxVolumeText));
                // Copy-on-write: the limiter reads this dictionary from audio callback threads.
                var copy = new Dictionary<string, int>(_devicesSettings.DeviceVolumeCaps);
                if (v >= 100) copy.Remove(Id); else copy[Id] = v;
                _devicesSettings.DeviceVolumeCaps = copy;
                _onChangedCallback();
            }
        }

        public string MaxVolumeText => _maxVolumePercent >= 100 ? Loc.Get("Settings_NoLimit") : $"{_maxVolumePercent}%";

        private readonly Action? _onPinChanged;

        /// <summary>Pro: Windows or a driver changing the default output is undone by switching back to this device.</summary>
        public bool IsPinnedDefault
        {
            get => string.Equals(IsPlayback ? _devicesSettings.PinnedPlaybackDeviceId : _devicesSettings.PinnedCaptureDeviceId, Id, StringComparison.OrdinalIgnoreCase);
            set
            {
                if (IsPinnedDefault == value) return;
                string? pinned = value ? Id : null;
                if (IsPlayback) _devicesSettings.PinnedPlaybackDeviceId = pinned; else _devicesSettings.PinnedCaptureDeviceId = pinned;
                OnPropertyChanged();
                _onChangedCallback();
                _onPinChanged?.Invoke();   // only one device can be the home device: the other rows uncheck
            }
        }

        public void RefreshPinState() => OnPropertyChanged(nameof(IsPinnedDefault));

        public DeviceItemViewModel(
            AudioDeviceInfo info,
            DevicesSettings devicesSettings,
            Action onChangedCallback,
            Action? onPinChanged = null)
        {
            _devicesSettings = devicesSettings;
            _onChangedCallback = onChangedCallback;
            _onPinChanged = onPinChanged;

            Id = info.Id;
            HardwareName = info.Name;
            DataFlow = info.DataFlow;
            IsDefault = info.IsDefaultConsole || info.IsDefaultCommunications;

            devicesSettings.DeviceMetadata.TryGetValue(Id, out var meta);
            _customAlias = meta?.CustomAlias ?? "";
            // No stored icon = "Auto": the flyout picks headset/TV/speaker from the device itself.
            _customIcon = string.IsNullOrWhiteSpace(meta?.CustomIcon) ? AutoIcon : meta.CustomIcon;
            _isHidden = devicesSettings.HiddenDeviceIds.Contains(Id);
            _preventAutoHijack = meta?.PreventAutoHijack ?? false;
            _maxVolumePercent = devicesSettings.DeviceVolumeCaps.TryGetValue(Id, out int cap) ? Math.Clamp(cap, 10, 100) : 100;

            IsControllerAudio = DevicesTabViewModel.IsControllerAudioEndpoint(Id, HardwareName);
        }

        private void UpdateMetadata()
        {
            if (!_devicesSettings.DeviceMetadata.TryGetValue(Id, out var meta))
            {
                meta = new DeviceMetadata();
                _devicesSettings.DeviceMetadata[Id] = meta;
            }
            meta.CustomAlias = _customAlias;
            // Saving must not freeze an explicit icon onto devices the user never customized.
            meta.CustomIcon = _customIcon == AutoIcon ? "" : _customIcon;
            meta.PreventAutoHijack = _preventAutoHijack;
        }
    }


    public class DevicesTabViewModel : ViewModelBase
    {
        private static readonly string[] ControllerSignatures =
        [
            "054C", // Sony DualSense
            "045E", // Microsoft Xbox Controller
            "DualSense",
            "Wireless Controller",
            "Xbox Controller",
            "USB Audio Device"
        ];

        public static bool IsControllerAudioEndpoint(string deviceId, string deviceName)
        {
            if (string.IsNullOrWhiteSpace(deviceId) && string.IsNullOrWhiteSpace(deviceName))
                return false;

            return ControllerSignatures.Any(sig =>
                deviceId.Contains(sig, StringComparison.OrdinalIgnoreCase) ||
                deviceName.Contains(sig, StringComparison.OrdinalIgnoreCase));
        }

        private readonly AppSettings _settings;
        private readonly IAudioDeviceService _deviceService;
        private readonly Action _onChangedCallback;

        private bool _globalPreventAutoHijack;
        private bool _enableBluetoothHfpMitigation;
        private bool _showHiddenDevices;

        public ObservableCollection<DeviceItemViewModel> RenderDevices { get; } = [];
        public ObservableCollection<DeviceItemViewModel> CaptureDevices { get; } = [];

        public bool AutoSwitchOnConnect
        {
            get => _settings.Devices.AutoSwitchOnConnect;
            set
            {
                if (_settings.Devices.AutoSwitchOnConnect == value) return;
                _settings.Devices.AutoSwitchOnConnect = value;
                OnPropertyChanged();
                _onChangedCallback();
            }
        }

        public bool GlobalPreventAutoHijack
        {
            get => _globalPreventAutoHijack;
            set
            {
                if (SetProperty(ref _globalPreventAutoHijack, value))
                {
                    _settings.General.PreventAutoHijack = value;
                    _onChangedCallback();
                }
            }
        }

        public bool EnableBluetoothHfpMitigation
        {
            get => _enableBluetoothHfpMitigation;
            set
            {
                if (SetProperty(ref _enableBluetoothHfpMitigation, value))
                {
                    _settings.General.EnableBluetoothHfpMitigation = value;
                    _onChangedCallback();
                }
            }
        }

        public bool ShowHiddenDevices
        {
            get => _showHiddenDevices;
            set
            {
                if (SetProperty(ref _showHiddenDevices, value))
                {
                    RefreshDevices();
                }
            }
        }

        public DevicesTabViewModel(AppSettings settings, IAudioDeviceService deviceService, Action onChangedCallback)
        {
            _settings = settings;
            _deviceService = deviceService;
            _onChangedCallback = onChangedCallback;
            _globalPreventAutoHijack = settings.General.PreventAutoHijack;
            _enableBluetoothHfpMitigation = settings.General.EnableBluetoothHfpMitigation;

            RefreshDevices();
        }

        public void RefreshDevices()
        {
            RenderDevices.Clear();
            CaptureDevices.Clear();

            var renders = _deviceService.GetActiveDevices(EDataFlow.eRender);
            foreach (var r in renders)
            {
                if (!_showHiddenDevices && _settings.Devices.HiddenDeviceIds.Contains(r.Id))
                    continue;

                RenderDevices.Add(new DeviceItemViewModel(r, _settings.Devices, _onChangedCallback, RefreshPinStates));
            }

            var captures = _deviceService.GetActiveDevices(EDataFlow.eCapture);
            foreach (var c in captures)
            {
                if (!_showHiddenDevices && _settings.Devices.HiddenDeviceIds.Contains(c.Id))
                    continue;

                CaptureDevices.Add(new DeviceItemViewModel(c, _settings.Devices, _onChangedCallback, RefreshPinStates));
            }
        }

        private void RefreshPinStates()
        {
            foreach (var device in RenderDevices) device.RefreshPinState();
            foreach (var device in CaptureDevices) device.RefreshPinState();
        }

        public void ApplyToModel(AppSettings settings)
        {
            settings.General.PreventAutoHijack = GlobalPreventAutoHijack;
            settings.General.EnableBluetoothHfpMitigation = EnableBluetoothHfpMitigation;
        }
    }
}
