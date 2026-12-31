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
    public class ProfileEditorViewModel : ViewModelBase
    {
        private string _name = "";
        private string _icon = "Headset";
        private string _renderDeviceId = "";
        private string _captureDeviceId = "";
        private int _defaultOutputVolume = 70;
        private int _defaultMicVolume = 90;
        private bool _forceMicUnmute = true;
        private string? _errorMessage;

        public IReadOnlyList<string> AvailableIcons { get; } =
            ["Headset", "Speakers", "Monitor", "TV", "Headphones", "Mic", "Studio Mic"];

        public ObservableCollection<AudioDeviceInfo> AvailableRenderDevices { get; } = [];
        public ObservableCollection<AudioDeviceInfo> AvailableCaptureDevices { get; } = [];
        public string FallbackRenderDeviceId { get; set; } = "";
        public string FallbackCaptureDeviceId { get; set; } = "";
        public ObservableCollection<AppVolumeOverrideItemViewModel> AppVolumeOverrides { get; } = [];

        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value);
        }

        public string Icon
        {
            get => _icon;
            set => SetProperty(ref _icon, value);
        }

        public string RenderDeviceId
        {
            get => _renderDeviceId;
            set => SetProperty(ref _renderDeviceId, value);
        }

        public string CaptureDeviceId
        {
            get => _captureDeviceId;
            set => SetProperty(ref _captureDeviceId, value);
        }

        public int DefaultOutputVolume
        {
            get => _defaultOutputVolume;
            set => SetProperty(ref _defaultOutputVolume, Math.Clamp(value, 0, 100));
        }

        public int DefaultMicVolume
        {
            get => _defaultMicVolume;
            set => SetProperty(ref _defaultMicVolume, Math.Clamp(value, 0, 100));
        }

        public bool ForceMicUnmute
        {
            get => _forceMicUnmute;
            set => SetProperty(ref _forceMicUnmute, value);
        }

        public string? ErrorMessage
        {
            get => _errorMessage;
            set => SetProperty(ref _errorMessage, value);
        }

        public ICommand AddAppOverrideCommand { get; }
        public ICommand RemoveAppOverrideCommand { get; }

        public ProfileEditorViewModel(IAudioDeviceService deviceService)
        {
            foreach (var dev in deviceService.GetActiveDevices(EDataFlow.eRender))
                AvailableRenderDevices.Add(dev);

            foreach (var dev in deviceService.GetActiveDevices(EDataFlow.eCapture))
                AvailableCaptureDevices.Add(dev);

            AddAppOverrideCommand = new RelayCommand(() =>
            {
                AppVolumeOverrides.Add(new AppVolumeOverrideItemViewModel("newapp.exe", 50, false));
            });

            RemoveAppOverrideCommand = new RelayCommand(param =>
            {
                if (param is AppVolumeOverrideItemViewModel item)
                    AppVolumeOverrides.Remove(item);
            });
        }

        public void LoadFromModel(AudioProfile profile)
        {
            Name = profile.Name;
            Icon = string.IsNullOrWhiteSpace(profile.Icon) ? "Headset" : profile.Icon;
            RenderDeviceId = profile.RenderDeviceId;
            CaptureDeviceId = profile.CaptureDeviceId;
            FallbackRenderDeviceId = profile.FallbackRenderDeviceId;
            FallbackCaptureDeviceId = profile.FallbackCaptureDeviceId;
            OnPropertyChanged(nameof(FallbackRenderDeviceId));
            OnPropertyChanged(nameof(FallbackCaptureDeviceId));
            DefaultOutputVolume = profile.DefaultOutputVolume;
            DefaultMicVolume = profile.DefaultMicVolume;
            ForceMicUnmute = profile.ForceMicUnmute;

            AppVolumeOverrides.Clear();
            foreach (var proc in profile.AppVolumeOverrides.Keys.Union(profile.AppRoutingOverrides.Keys, StringComparer.OrdinalIgnoreCase))
            {
                bool muted = profile.AppMuteOverrides.GetValueOrDefault(proc, false);
                AppVolumeOverrides.Add(new AppVolumeOverrideItemViewModel(proc,
                    profile.AppVolumeOverrides.GetValueOrDefault(proc, 100), muted)
                {
                    OutputDeviceId = profile.AppRoutingOverrides.GetValueOrDefault(proc, "")
                });
            }
        }

        public bool Validate(out string? error)
        {
            if (string.IsNullOrWhiteSpace(Name))
            {
                error = Loc.Get("SettingsVm_ErrProfileName");
                ErrorMessage = error;
                return false;
            }

            if (string.IsNullOrWhiteSpace(RenderDeviceId))
            {
                error = Loc.Get("SettingsVm_ErrPlayback");
                ErrorMessage = error;
                return false;
            }

            error = null;
            ErrorMessage = null;
            return true;
        }

        public void SaveToModel(AudioProfile profile)
        {
            profile.Name = Name.Trim();
            profile.Icon = Icon;
            profile.RenderDeviceId = RenderDeviceId;
            profile.CaptureDeviceId = CaptureDeviceId;
            profile.FallbackRenderDeviceId = FallbackRenderDeviceId ?? "";
            profile.FallbackCaptureDeviceId = FallbackCaptureDeviceId ?? "";
            profile.DefaultOutputVolume = DefaultOutputVolume;
            profile.DefaultMicVolume = DefaultMicVolume;
            profile.ForceMicUnmute = ForceMicUnmute;

            profile.AppVolumeOverrides.Clear();
            profile.AppMuteOverrides.Clear();
            profile.AppRoutingOverrides.Clear();
            foreach (var item in AppVolumeOverrides)
            {
                if (!string.IsNullOrWhiteSpace(item.ProcessName))
                {
                    string p = item.ProcessName.Trim().ToLowerInvariant();
                    profile.AppVolumeOverrides[p] = item.VolumePercent;
                    profile.AppMuteOverrides[p] = item.IsMuted;
                    if (!string.IsNullOrWhiteSpace(item.OutputDeviceId)) profile.AppRoutingOverrides[p] = item.OutputDeviceId;
                }
            }
        }
    }
}
