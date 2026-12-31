using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using QuickAudioSwitcher.Core;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.Ui;

namespace QuickAudioSwitcher.ViewModels
{
    public class DeviceViewModel : ViewModelBase
    {
        private string _id = "";
        private string _displayName = "";
        private bool _isDefaultConsole;
        private float _masterVolume;
        private bool _isMuted;
        private float _peakValue;
        private bool _isBluetooth;
        private int? _batteryLevelPercent;
        private EDataFlow _dataFlow = EDataFlow.eRender;
        private string? _interfaceName;
        private bool _showInterfaceSubLabel;
        private string? _audioFormatLabel;
        private bool _isFormatProHint;
        private bool _formatLoadAttempted;

        public string? InterfaceName
        {
            get => _interfaceName;
            set => SetProperty(ref _interfaceName, value);
        }

        public bool ShowInterfaceSubLabel
        {
            get => _showInterfaceSubLabel;
            set => SetProperty(ref _showInterfaceSubLabel, value);
        }

        public string? AudioFormatLabel
        {
            get => _audioFormatLabel;
            set
            {
                if (SetProperty(ref _audioFormatLabel, value))
                {
                    OnPropertyChanged(nameof(HasAudioFormatLabel));
                }
            }
        }

        public bool HasAudioFormatLabel => !string.IsNullOrWhiteSpace(AudioFormatLabel);

        public bool IsFormatProHint
        {
            get => _isFormatProHint;
            set => SetProperty(ref _isFormatProHint, value);
        }

        internal bool FormatLoadAttempted
        {
            get => _formatLoadAttempted;
            set => _formatLoadAttempted = value;
        }

        public EDataFlow DataFlow
        {
            get => _dataFlow;
            set
            {
                if (SetProperty(ref _dataFlow, value))
                {
                    OnPropertyChanged(nameof(Symbol));
                    OnPropertyChanged(nameof(MuteSymbol));
                }
            }
        }

        public string Id
        {
            get => _id;
            set => SetProperty(ref _id, value);
        }

        public string DisplayName
        {
            get => _displayName;
            set
            {
                if (SetProperty(ref _displayName, value))
                {
                    OnPropertyChanged(nameof(Symbol));
                }
            }
        }

        public bool IsDefaultConsole
        {
            get => _isDefaultConsole;
            set
            {
                if (SetProperty(ref _isDefaultConsole, value))
                {
                    OnPropertyChanged(nameof(BorderBrush));
                }
            }
        }

        public string BorderBrush => IsDefaultConsole ? "#0078D4" : "#22FFFFFF";

        /// <summary>Fluent vector icon for the device type (renders correctly in every theme, unlike emoji).</summary>
        private string? _customIcon;

        /// <summary>Icon chosen by the user in Settings → Devices ("Speaker"/"Microphone" = automatic).</summary>
        public string? CustomIcon
        {
            get => _customIcon;
            set
            {
                if (SetProperty(ref _customIcon, value))
                {
                    OnPropertyChanged(nameof(Symbol));
                }
            }
        }

        public Wpf.Ui.Controls.SymbolRegular Symbol => CustomIcon switch
        {
            "Headset" => Wpf.Ui.Controls.SymbolRegular.Headset24,
            "Headphones" => Wpf.Ui.Controls.SymbolRegular.Headphones24,
            "Speakers" => Wpf.Ui.Controls.SymbolRegular.Speaker224,
            "Monitor" => Wpf.Ui.Controls.SymbolRegular.Desktop24,
            "TV" => Wpf.Ui.Controls.SymbolRegular.DesktopSpeaker24,
            "Mic" => Wpf.Ui.Controls.SymbolRegular.Mic24,
            "Studio Mic" => Wpf.Ui.Controls.SymbolRegular.Mic24,
            _ => AutoSymbol,
        };

        private Wpf.Ui.Controls.SymbolRegular AutoSymbol => HardwareIcon switch
        {
            "🎙️" => Wpf.Ui.Controls.SymbolRegular.Mic24,
            "🎧" => Wpf.Ui.Controls.SymbolRegular.Headphones24,
            "📺" => Wpf.Ui.Controls.SymbolRegular.DesktopSpeaker24,
            _ => Wpf.Ui.Controls.SymbolRegular.Speaker224,
        };

        public Wpf.Ui.Controls.SymbolRegular MuteSymbol => DataFlow == EDataFlow.eCapture
            ? ((IsMuted || MasterVolumePercent <= 0) ? Wpf.Ui.Controls.SymbolRegular.MicOff24 : Wpf.Ui.Controls.SymbolRegular.Mic24)
            : ((IsMuted || MasterVolumePercent <= 0) ? Wpf.Ui.Controls.SymbolRegular.SpeakerMute24 : Wpf.Ui.Controls.SymbolRegular.Speaker224);

        public bool IsSilent => IsMuted || MasterVolumePercent <= 0;

        public string HardwareIcon
        {
            get
            {
                if (DataFlow == EDataFlow.eCapture) return "🎙️";
                if (IsBluetooth) return "🎧";
                string name = (DisplayName ?? "").ToLowerInvariant();
                if (name.Contains("headphone") || name.Contains("headset") || name.Contains("tai nghe") || name.Contains("earphone") || name.Contains("airpod") || name.Contains("buds"))
                    return "🎧";
                if (name.Contains("hdmi") || name.Contains("displayport") || name.Contains("tv") || name.Contains("monitor") || name.Contains("nvidia") || name.Contains("amd") || name.Contains("intel(r) display"))
                    return "📺";
                return "🔊";
            }
        }

        public float MasterVolume
        {
            get => _masterVolume;
            set
            {
                if (SetProperty(ref _masterVolume, value))
                {
                    OnPropertyChanged(nameof(MasterVolumePercent));
                    OnPropertyChanged(nameof(MasterVolumePercentText));
                    OnPropertyChanged(nameof(MuteIcon));
                    OnPropertyChanged(nameof(MuteSymbol));
                    OnPropertyChanged(nameof(IsSilent));
                    OnPropertyChanged(nameof(VolumeTextColor));
                }
            }
        }

        public double MasterVolumePercent
        {
            get => Math.Clamp(Math.Round(MasterVolume * 100.0), 0, 100);
            set
            {
                MasterVolume = (float)Math.Clamp(value / 100.0, 0.0, 1.0);
                OnPropertyChanged(nameof(MasterVolumePercent));
                OnPropertyChanged(nameof(MasterVolumePercentText));
                OnPropertyChanged(nameof(MuteIcon));
                OnPropertyChanged(nameof(VolumeTextColor));
            }
        }

        public float PeakValue
        {
            get => _peakValue;
            set => SetProperty(ref _peakValue, value);
        }

        private double _maxPercent = 100;

        /// <summary>Pro: the device's volume limit; the flyout slider ends here.</summary>
        public double MaxPercent
        {
            get => _maxPercent;
            set => SetProperty(ref _maxPercent, value);
        }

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
                    OnPropertyChanged(nameof(MasterVolumePercentText));
                    OnPropertyChanged(nameof(VolumeTextColor));
                }
            }
        }

        public string MasterVolumePercentText => (IsMuted || MasterVolumePercent <= 0) ? Loc.Get("Common_Muted") : $"{(int)MasterVolumePercent}%";
        public string MuteIcon => (IsMuted || MasterVolumePercent <= 0) ? "🔇" : "🔊";
        public string VolumeTextColor => (IsMuted || MasterVolumePercent <= 0) ? "#34D399" : "#4CC2FF";

        public bool IsBluetooth
        {
            get => _isBluetooth;
            set
            {
                if (SetProperty(ref _isBluetooth, value))
                {
                    OnPropertyChanged(nameof(Symbol));
                    OnPropertyChanged(nameof(HasBatteryInfo));
                    OnPropertyChanged(nameof(IsLowBattery));
                    OnPropertyChanged(nameof(BatteryText));
                }
            }
        }

        public int? BatteryLevelPercent
        {
            get => _batteryLevelPercent;
            set
            {
                if (SetProperty(ref _batteryLevelPercent, value))
                {
                    OnPropertyChanged(nameof(HasBatteryInfo));
                    OnPropertyChanged(nameof(IsLowBattery));
                    OnPropertyChanged(nameof(BatteryText));
                }
            }
        }

        public bool HasBatteryInfo => IsBluetooth && BatteryLevelPercent.HasValue;
        public bool IsLowBattery => HasBatteryInfo && BatteryLevelPercent!.Value <= 20;
        public string BatteryText => HasBatteryInfo ? $"{BatteryLevelPercent}%" : "";
    }
}
