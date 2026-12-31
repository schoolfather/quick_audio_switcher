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
