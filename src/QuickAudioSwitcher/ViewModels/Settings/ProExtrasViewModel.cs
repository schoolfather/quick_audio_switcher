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
    public class ProExtrasViewModel : ViewModelBase
    {
        private readonly AppSettings _settings;
        private readonly Action _onChangedCallback;

        public ProExtrasViewModel(AppSettings settings, Action onChangedCallback)
        {
            _settings = settings;
            _onChangedCallback = onChangedCallback;
        }

        /// <summary>Alt + mouse wheel changes the volume of the app in front. Off = the mouse hook is removed.</summary>
        public bool AltScrollVolumeEnabled
        {
            get => _settings.Hotkeys.FocusedAppVolumeScroll.Enabled;
            set { if (_settings.Hotkeys.FocusedAppVolumeScroll.Enabled == value) return; _settings.Hotkeys.FocusedAppVolumeScroll.Enabled = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        /// <summary>What a double-click on the tray icon does (see TrayDoubleClickAction).</summary>
        public string TrayDoubleClickAction
        {
            get => QuickAudioSwitcher.Core.Services.TrayDoubleClickAction.Normalize(_settings.General.TrayDoubleClickAction);
            set
            {
                string v = QuickAudioSwitcher.Core.Services.TrayDoubleClickAction.Normalize(value);
                if (_settings.General.TrayDoubleClickAction == v) return;
                _settings.General.TrayDoubleClickAction = v;
                OnPropertyChanged();
                _onChangedCallback();
            }
        }

        public bool KeepCommunicationsLinked
        {
            get => _settings.Devices.KeepCommunicationsLinked;
            set { if (_settings.Devices.KeepCommunicationsLinked == value) return; _settings.Devices.KeepCommunicationsLinked = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        public bool PauseMediaOnOutputDisconnect
        {
            get => _settings.Devices.PauseMediaOnOutputDisconnect;
            set { if (_settings.Devices.PauseMediaOnOutputDisconnect == value) return; _settings.Devices.PauseMediaOnOutputDisconnect = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        public bool AutoPauseMusicOnCall
        {
            get => _settings.Devices.AutoPauseMusicOnCall;
            set { if (_settings.Devices.AutoPauseMusicOnCall == value) return; _settings.Devices.AutoPauseMusicOnCall = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        public bool AutoResumeMusicAfterCall
        {
            get => _settings.Devices.AutoResumeMusicAfterCall;
            set { if (_settings.Devices.AutoResumeMusicAfterCall == value) return; _settings.Devices.AutoResumeMusicAfterCall = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        public bool BluetoothLowBatteryAlertEnabled
        {
            get => _settings.Devices.BluetoothLowBatteryAlertEnabled;
            set { if (_settings.Devices.BluetoothLowBatteryAlertEnabled == value) return; _settings.Devices.BluetoothLowBatteryAlertEnabled = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        public bool SafeTransitionEnabled
        {
            get => _settings.Devices.SafeTransitionEnabled;
            set { if (_settings.Devices.SafeTransitionEnabled == value) return; _settings.Devices.SafeTransitionEnabled = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        public bool RememberVolumeOnReconnect
        {
            get => _settings.Devices.RememberVolumeOnReconnect;
            set { if (_settings.Devices.RememberVolumeOnReconnect == value) return; _settings.Devices.RememberVolumeOnReconnect = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        public bool MicLockEnabled
        {
            get => _settings.Devices.MicLockEnabled;
            set { if (_settings.Devices.MicLockEnabled == value) return; _settings.Devices.MicLockEnabled = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        public int MicLockLevelPercent
        {
            get => Math.Clamp(_settings.Devices.MicLockLevelPercent, 1, 100);
            set
            {
                int clamped = Math.Clamp(value, 1, 100);
                if (_settings.Devices.MicLockLevelPercent == clamped) return;
                _settings.Devices.MicLockLevelPercent = clamped;
                OnPropertyChanged();
                OnPropertyChanged(nameof(MicLockLevelText));
                _onChangedCallback();
            }
        }

        public string MicLockLevelText => $"{MicLockLevelPercent}%";

        // Game / Chat Mix & Smart Auto-Ducking (Pro)
        public bool SmartDuckingEnabled
        {
            get => _settings.SmartDucking.Enabled;
            set
            {
                if (_settings.SmartDucking.Enabled == value) return;
                _settings.SmartDucking.Enabled = value;
                OnPropertyChanged();
                _onChangedCallback();
            }
        }

        public int SmartDuckingVolumePercent
        {
            get => Math.Clamp(_settings.SmartDucking.DuckedVolumePercent, 0, 100);
            set
            {
                int clamped = Math.Clamp(value, 0, 100);
                if (_settings.SmartDucking.DuckedVolumePercent == clamped) return;
                _settings.SmartDucking.DuckedVolumePercent = clamped;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SmartDuckingVolumeText));
                _onChangedCallback();
            }
        }

        public string SmartDuckingVolumeText => $"{SmartDuckingVolumePercent}%";

        public string ChatMixVoiceAppsCsv
        {
            get => string.Join(", ", _settings.SmartDucking.VoiceChatAppNames ?? []);
            set
            {
                var parsed = (value ?? "")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(s => s.ToLowerInvariant())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                _settings.SmartDucking.VoiceChatAppNames = parsed;
                OnPropertyChanged();
                _onChangedCallback();
            }
        }

        public void Refresh()
        {
            OnPropertyChanged(string.Empty);
        }
    }
}
