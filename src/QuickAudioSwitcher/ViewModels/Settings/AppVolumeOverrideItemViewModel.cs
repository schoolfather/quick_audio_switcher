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
    public class AppVolumeOverrideItemViewModel : ViewModelBase
    {
        public string OutputDeviceId { get; set; } = "";
        private string _processName;
        private int _volumePercent;
        private bool _isMuted;

        public string ProcessName
        {
            get => _processName;
            set => SetProperty(ref _processName, value);
        }

        public int VolumePercent
        {
            get => _volumePercent;
            set => SetProperty(ref _volumePercent, Math.Clamp(value, 0, 100));
        }

        public bool IsMuted
        {
            get => _isMuted;
            set => SetProperty(ref _isMuted, value);
        }

        public AppVolumeOverrideItemViewModel(string processName, int volumePercent, bool isMuted)
        {
            _processName = processName;
            _volumePercent = volumePercent;
            _isMuted = isMuted;
        }
    }
}
