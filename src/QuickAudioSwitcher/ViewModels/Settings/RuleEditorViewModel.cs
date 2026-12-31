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
    public class RuleEditorViewModel : ViewModelBase
    {
        private string _name = "";
        private int _priority = 1;
        private AutoSwitchTriggerType _triggerType = AutoSwitchTriggerType.ForegroundFocus;
        private string _processNamesCsv = "";
        private string _targetProfileId = "";
        private bool _duckBackgroundApps = false;
        private bool _muteSystemSounds = false;
        private int _duckingVolumePercent = 20;
        private string _fallbackProfileId = "previous";
        private double _cooldownSeconds = 5.0;
        private string? _errorMessage;

        public IReadOnlyList<AutoSwitchTriggerType> AvailableTriggerTypes { get; } =
            [AutoSwitchTriggerType.ForegroundFocus, AutoSwitchTriggerType.ProcessLaunch, AutoSwitchTriggerType.MicActive, AutoSwitchTriggerType.TimeOfDay, AutoSwitchTriggerType.GameMode];

        public ObservableCollection<AudioProfile> AvailableProfiles { get; } = [];

        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value);
        }

        public int Priority
        {
            get => _priority;
            set => SetProperty(ref _priority, value);
        }

        public AutoSwitchTriggerType TriggerType
        {
            get => _triggerType;
            set
            {
                if (SetProperty(ref _triggerType, value))
                {
                    OnPropertyChanged(nameof(IsProcessTrigger));
                    OnPropertyChanged(nameof(IsTimeTrigger));
                    OnPropertyChanged(nameof(IsGameTrigger));
                    OnPropertyChanged(nameof(ShowStandardRuleActions));
                }
            }
        }

        public bool IsProcessTrigger => TriggerType is not AutoSwitchTriggerType.MicActive and not AutoSwitchTriggerType.TimeOfDay;
        public bool IsGameTrigger => TriggerType == AutoSwitchTriggerType.GameMode;
        public bool ShowStandardRuleActions => !IsGameTrigger;
        public bool IsTimeTrigger => TriggerType == AutoSwitchTriggerType.TimeOfDay;

        public IReadOnlyList<int> AvailableHours { get; } = Enumerable.Range(0, 24).ToList();

        private int _timeStartHour = 9;
        public int TimeStartHour
        {
            get => _timeStartHour;
            set => SetProperty(ref _timeStartHour, Math.Clamp(value, 0, 23));
        }

        private int _timeEndHour = 18;
        public int TimeEndHour
        {
            get => _timeEndHour;
            set => SetProperty(ref _timeEndHour, Math.Clamp(value, 0, 23));
        }

        public string ProcessNamesCsv
        {
            get => _processNamesCsv;
            set => SetProperty(ref _processNamesCsv, value);
        }

        public string TargetProfileId
        {
            get => _targetProfileId;
            set => SetProperty(ref _targetProfileId, value);
        }

        public bool DuckBackgroundApps
        {
            get => _duckBackgroundApps;
            set => SetProperty(ref _duckBackgroundApps, value);
        }

        public bool MuteSystemSounds
        {
            get => _muteSystemSounds;
            set => SetProperty(ref _muteSystemSounds, value);
        }

        public int DuckingVolumePercent
        {
            get => _duckingVolumePercent;
            set => SetProperty(ref _duckingVolumePercent, Math.Clamp(value, 0, 100));
        }

        public string FallbackProfileId
        {
            get => _fallbackProfileId;
            set => SetProperty(ref _fallbackProfileId, value);
        }

        public double CooldownSeconds
        {
            get => _cooldownSeconds;
            set => SetProperty(ref _cooldownSeconds, Math.Clamp(value, 0.0, 30.0));
        }

        public string? ErrorMessage
        {
            get => _errorMessage;
            set => SetProperty(ref _errorMessage, value);
        }

        private readonly IProfileManager _profileManager;

        public RuleEditorViewModel(IProfileManager profileManager)
        {
            _profileManager = profileManager;
            RefreshProfiles();
        }

        /// <summary>Reload the profile list (profiles can be created after the editor was constructed).</summary>
        public void RefreshProfiles()
        {
            AvailableProfiles.Clear();
            foreach (var p in _profileManager.Profiles)
                AvailableProfiles.Add(p);
        }

        public void LoadFromModel(AutoSwitchRule rule)
        {
            Name = rule.Name;
            Priority = rule.Priority;
            TriggerType = rule.TriggerType;
            TimeStartHour = rule.Triggers.TimeStartHour;
            TimeEndHour = rule.Triggers.TimeEndHour;
            ProcessNamesCsv = string.Join(", ", rule.TargetProcesses);
            TargetProfileId = rule.TargetProfileId;
            DuckBackgroundApps = rule.DuckBackgroundApps;
            MuteSystemSounds = rule.Actions.MuteSystemSounds;
            DuckingVolumePercent = rule.DuckingVolumeReductionPercent;
            FallbackProfileId = rule.RevertOnExit.FallbackProfileId;
            CooldownSeconds = rule.CooldownSeconds;
        }

        public bool Validate(out string? error)
        {
            if (string.IsNullOrWhiteSpace(Name))
            {
                error = Loc.Get("SettingsVm_ErrRuleName");
                ErrorMessage = error;
                return false;
            }

            if (string.IsNullOrWhiteSpace(TargetProfileId))
            {
                error = Loc.Get("SettingsVm_ErrRuleProfile");
                ErrorMessage = error;
                return false;
            }

            if (IsGameTrigger && !AvailableProfiles.Any(profile => profile.Id == TargetProfileId &&
                !string.IsNullOrWhiteSpace(profile.RenderDeviceId) && !string.IsNullOrWhiteSpace(profile.CaptureDeviceId)))
            {
                error = Loc.Get("Editor_GameNeedsDevices");
                ErrorMessage = error;
                return false;
            }

            if (IsProcessTrigger)
            {
                var processes = ProcessNamesCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (processes.Length == 0)
                {
                    error = Loc.Get("SettingsVm_ErrRuleProcess");
                    ErrorMessage = error;
                    return false;
                }
            }

            error = null;
            ErrorMessage = null;
            return true;
        }

        public void SaveToModel(AutoSwitchRule rule)
        {
            rule.Name = Name.Trim();
            rule.Priority = Priority;
            rule.TriggerType = TriggerType;
            rule.Triggers.TimeStartHour = TimeStartHour;
            rule.Triggers.TimeEndHour = TimeEndHour;
            rule.TargetProfileId = TargetProfileId;
            rule.DuckBackgroundApps = DuckBackgroundApps;
            rule.Actions.MuteSystemSounds = MuteSystemSounds;
            rule.DuckingVolumeReductionPercent = DuckingVolumePercent;
            rule.RevertOnExit.FallbackProfileId = FallbackProfileId;
            rule.CooldownSeconds = CooldownSeconds;

            if (IsProcessTrigger)
            {
                rule.TargetProcesses = ProcessNamesCsv
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList();
            }
            else
            {
                rule.TargetProcesses.Clear();
            }
        }
    }
}
