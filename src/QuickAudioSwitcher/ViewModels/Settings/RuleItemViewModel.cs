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
    public class RuleItemViewModel : ViewModelBase
    {
        public AutoSwitchRule Model { get; }

        public string Id => Model.Id;
        public string Name => Model.Name;
        public int Priority => Model.Priority;
        public string PriorityText => Loc.Format("SettingsVm_Priority", Priority);
        public string TriggerDescription { get; set; } = "";
        public string ActionDescription { get; set; } = "";

        public bool IsEnabled
        {
            get => Model.IsEnabled;
            set
            {
                if (Model.IsEnabled != value)
                {
                    Model.IsEnabled = value;
                    OnPropertyChanged();
                }
            }
        }

        public RuleItemViewModel(AutoSwitchRule model)
        {
            Model = model;
        }
    }
}
