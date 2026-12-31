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
    public class ProfileItemViewModel : ViewModelBase
    {
        public AudioProfile Model { get; }

        public string Id => Model.Id;
        public string Name => Model.Name;
        public string Description => string.IsNullOrWhiteSpace(Model.Description) ? Loc.Get("SettingsVm_ProfileDescriptionDefault") : Model.Description;
        public string Icon => Model.Icon;
        public int DefaultOutputVolume => Model.DefaultOutputVolume;
        public int DefaultMicVolume => Model.DefaultMicVolume;
        public string RenderDeviceName { get; set; } = Loc.Get("Common_SystemDefault");
        public string CaptureDeviceName { get; set; } = Loc.Get("Common_SystemDefault");

        private bool _isActive;
        public bool IsActive
        {
            get => _isActive;
            set
            {
                if (SetProperty(ref _isActive, value))
                {
                    OnPropertyChanged(nameof(ActiveBadgeVisibility));
                    OnPropertyChanged(nameof(ActivateButtonVisibility));
                }
            }
        }

        public string ActiveBadgeVisibility => IsActive ? "Visible" : "Collapsed";

        /// <summary>The active profile shows the "Active" badge instead of an "Activate" button.</summary>
        public string ActivateButtonVisibility => IsActive ? "Collapsed" : "Visible";

        public ProfileItemViewModel(AudioProfile model, bool isActive)
        {
            Model = model;
            _isActive = isActive;
        }
    }
}
