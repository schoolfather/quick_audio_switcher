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
    public class MeetingModeSettingsViewModel : ViewModelBase
    {
        private readonly AppSettings _settings;
        private readonly IProfileManager _profileManager;
        private readonly Action _onChangedCallback;

        public ObservableCollection<AudioProfile> AvailableProfiles { get; } = [];

        public MeetingModeSettingsViewModel(AppSettings settings, IProfileManager profileManager, Action onChangedCallback)
        {
            _settings = settings;
            _profileManager = profileManager;
            _onChangedCallback = onChangedCallback;
            RefreshProfiles();
        }

        private MeetingModeSettings Model => _settings.MeetingMode ??= new MeetingModeSettings();

        public bool Enabled
        {
            get => Model.Enabled;
            set
            {
                if (Model.Enabled == value) return;
                Model.Enabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanConfigureAutoResume));
                _onChangedCallback();
            }
        }

        public MeetingMediaAction MediaAction
        {
            get => Model.MediaAction;
            set
            {
                if (Model.MediaAction == value) return;
                Model.MediaAction = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SelectedMediaActionIndex));
                OnPropertyChanged(nameof(IsDuckActionSelected));
                OnPropertyChanged(nameof(CanConfigureAutoResume));
                _onChangedCallback();
            }
        }

        public int SelectedMediaActionIndex
        {
            get => (int)Model.MediaAction;
            set
            {
                var action = Enum.IsDefined(typeof(MeetingMediaAction), value)
                    ? (MeetingMediaAction)value
                    : MeetingMediaAction.PauseMusic;
                MediaAction = action;
            }
        }

        public bool IsDuckActionSelected => Model.MediaAction == MeetingMediaAction.DuckToPercent;
        public bool CanConfigureAutoResume => Model.Enabled && Model.MediaAction == MeetingMediaAction.PauseMusic;

        public int DuckTargetPercent
        {
            get => Math.Clamp(Model.DuckTargetPercent, 0, 100);
            set
            {
                int clamped = Math.Clamp(value, 0, 100);
                if (Model.DuckTargetPercent == clamped) return;
                Model.DuckTargetPercent = clamped;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DuckTargetText));
                _onChangedCallback();
            }
        }

        public string DuckTargetText => $"{DuckTargetPercent}%";

        public bool AutoResumeAfterCall
        {
            get => Model.AutoResumeAfterCall;
            set
            {
                if (Model.AutoResumeAfterCall == value) return;
                Model.AutoResumeAfterCall = value;
                OnPropertyChanged();
                _onChangedCallback();
            }
        }

        public bool SwitchToMeetingProfile
        {
            get => Model.SwitchToMeetingProfile;
            set
            {
                if (Model.SwitchToMeetingProfile == value) return;
                Model.SwitchToMeetingProfile = value;
                if (value && string.IsNullOrWhiteSpace(Model.MeetingProfileId) && AvailableProfiles.Count > 0)
                {
                    Model.MeetingProfileId = AvailableProfiles[0].Id;
                    OnPropertyChanged(nameof(MeetingProfileId));
                }
                OnPropertyChanged();
                _onChangedCallback();
            }
        }

        public string MeetingProfileId
        {
            get => Model.MeetingProfileId ?? "";
            set
            {
                string next = value ?? "";
                if (string.Equals(Model.MeetingProfileId, next, StringComparison.Ordinal)) return;
                Model.MeetingProfileId = next;
                OnPropertyChanged();
                _onChangedCallback();
            }
        }

        public bool AutoLockMicLevel
        {
            get => Model.AutoLockMicLevel;
            set
            {
                if (Model.AutoLockMicLevel == value) return;
                Model.AutoLockMicLevel = value;
                OnPropertyChanged();
                _onChangedCallback();
            }
        }

        public bool PauseFocusSoundscape
        {
            get => Model.PauseFocusSoundscape;
            set
            {
                if (Model.PauseFocusSoundscape == value) return;
                Model.PauseFocusSoundscape = value;
                OnPropertyChanged();
                _onChangedCallback();
            }
        }

        public bool IncludeGameVoiceChat
        {
            get => Model.IncludeGameVoiceChat;
            set
            {
                if (Model.IncludeGameVoiceChat == value) return;
                Model.IncludeGameVoiceChat = value;
                OnPropertyChanged();
                _onChangedCallback();
            }
        }

        public string CustomCallAppsCsv
        {
            get => string.Join(", ", Model.CustomCallApps ?? []);
            set
            {
                Model.CustomCallApps = ParseCsv(value);
                OnPropertyChanged();
                _onChangedCallback();
            }
        }

        public string IgnoredProcessesCsv
        {
            get => string.Join(", ", Model.IgnoredProcesses ?? []);
            set
            {
                Model.IgnoredProcesses = ParseCsv(value);
                OnPropertyChanged();
                _onChangedCallback();
            }
        }

        public void RefreshProfiles()
        {
            string selectedId = Model.MeetingProfileId ?? "";
            AvailableProfiles.Clear();
            foreach (var p in _profileManager.Profiles)
            {
                AvailableProfiles.Add(p);
            }
            if (!string.IsNullOrEmpty(selectedId) && !AvailableProfiles.Any(p => string.Equals(p.Id, selectedId, StringComparison.Ordinal)))
            {
                Model.MeetingProfileId = AvailableProfiles.FirstOrDefault()?.Id ?? "";
            }
            OnPropertyChanged(nameof(MeetingProfileId));
        }

        public void Refresh()
        {
            RefreshProfiles();
            OnPropertyChanged(string.Empty);
        }

        private static List<string> ParseCsv(string? value) =>
            (value ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => s.ToLowerInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
    }
}
