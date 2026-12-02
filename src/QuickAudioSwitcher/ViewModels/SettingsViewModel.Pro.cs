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

        public bool IslandEnabled
        {
            get => _settings.DynamicIsland.Enabled;
            set
            {
                if (_settings.DynamicIsland.Enabled == value) return;
                _settings.DynamicIsland.Enabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsClassicOsdActive));
                _onChangedCallback();
            }
        }

        public bool IsClassicOsdActive => !_settings.DynamicIsland.Enabled;

        public bool IslandShowNowPlaying
        {
            get => _settings.DynamicIsland.ShowNowPlaying;
            set { if (_settings.DynamicIsland.ShowNowPlaying == value) return; _settings.DynamicIsland.ShowNowPlaying = value; OnPropertyChanged(); _onChangedCallback(); }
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

        public double IslandNoticeSeconds
        {
            get => _settings.DynamicIsland.NoticeSeconds;
            set
            {
                double rounded = Math.Round(value, 1);
                if (Math.Abs(_settings.DynamicIsland.NoticeSeconds - rounded) < 0.001) return;
                _settings.DynamicIsland.NoticeSeconds = rounded;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IslandNoticeSecondsText));
                _onChangedCallback();
            }
        }

        public string IslandNoticeSecondsText => $"{_settings.DynamicIsland.NoticeSeconds:0.#} s";

        public bool IslandNoticeDeviceChange
        {
            get => _settings.DynamicIsland.NoticeDeviceChange;
            set { if (_settings.DynamicIsland.NoticeDeviceChange == value) return; _settings.DynamicIsland.NoticeDeviceChange = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        public bool IslandNoticePlugUnplug
        {
            get => _settings.DynamicIsland.NoticePlugUnplug;
            set { if (_settings.DynamicIsland.NoticePlugUnplug == value) return; _settings.DynamicIsland.NoticePlugUnplug = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        public bool IslandShowLevelMeter
        {
            get => _settings.DynamicIsland.ShowLevelMeter;
            set { if (_settings.DynamicIsland.ShowLevelMeter == value) return; _settings.DynamicIsland.ShowLevelMeter = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        public bool IslandShowRest
        {
            get => _settings.DynamicIsland.ShowRest;
            set { if (_settings.DynamicIsland.ShowRest == value) return; _settings.DynamicIsland.ShowRest = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        /// <summary>True: the island follows the screen the pointer is on; false: always the main screen.</summary>
        public bool IslandOnCursorScreen
        {
            get => QuickAudioSwitcher.Core.Services.IslandScreenMode.Normalize(_settings.DynamicIsland.ScreenMode) == QuickAudioSwitcher.Core.Services.IslandScreenMode.Cursor;
            set
            {
                string v = value ? QuickAudioSwitcher.Core.Services.IslandScreenMode.Cursor : QuickAudioSwitcher.Core.Services.IslandScreenMode.Primary;
                if (_settings.DynamicIsland.ScreenMode == v) return;
                _settings.DynamicIsland.ScreenMode = v;
                OnPropertyChanged();
                _onChangedCallback();
            }
        }

        public bool IslandShowMicInUse
        {
            get => _settings.DynamicIsland.ShowMicInUse;
            set { if (_settings.DynamicIsland.ShowMicInUse == value) return; _settings.DynamicIsland.ShowMicInUse = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        public bool IslandUseEdgeNotchStyle
        {
            get => _settings.DynamicIsland.UseEdgeNotchStyle;
            set { if (_settings.DynamicIsland.UseEdgeNotchStyle == value) return; _settings.DynamicIsland.UseEdgeNotchStyle = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        /// <summary>Minimal black island look instead of the default smoked glass.</summary>
        public bool IslandMinimalStyle
        {
            get => string.Equals(_settings.DynamicIsland.VisualStyle, "minimal", StringComparison.OrdinalIgnoreCase);
            set
            {
                string next = value ? "minimal" : "glass";
                if (string.Equals(_settings.DynamicIsland.VisualStyle, next, StringComparison.OrdinalIgnoreCase)) return;
                _settings.DynamicIsland.VisualStyle = next;
                OnPropertyChanged();
                _onChangedCallback();
            }
        }

        public bool IslandOpenOnHover
        {
            get => _settings.DynamicIsland.OpenOnHover;
            set { if (_settings.DynamicIsland.OpenOnHover == value) return; _settings.DynamicIsland.OpenOnHover = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        public IReadOnlyList<string> AvailableIslandAccentThemes { get; } =
            QuickAudioSwitcher.Services.IslandThemeEngine.ThemeKeys;

        public string IslandAccentTheme
        {
            get => NormalizeAccentTheme(_settings.DynamicIsland.AccentTheme);
            set
            {
                string normalized = NormalizeAccentTheme(value);
                if (string.Equals(_settings.DynamicIsland.AccentTheme, normalized, StringComparison.Ordinal)) return;
                _settings.DynamicIsland.AccentTheme = normalized;
                OnPropertyChanged();
                _onChangedCallback();
            }
        }

        private static string NormalizeAccentTheme(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                foreach (var key in QuickAudioSwitcher.Services.IslandThemeEngine.ThemeKeys)
                {
                    if (string.Equals(key, value, StringComparison.OrdinalIgnoreCase))
                        return key;
                }
            }
            return "ObsidianBlue";
        }

        public bool SideEdgeNotchEnabled
        {
            get => _settings.DynamicIsland.SideEdgeNotchEnabled;
            set { if (_settings.DynamicIsland.SideEdgeNotchEnabled == value) return; _settings.DynamicIsland.SideEdgeNotchEnabled = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        public string SideEdgePosition
        {
            get => string.Equals(_settings.DynamicIsland.SideEdgePosition, "Right", StringComparison.OrdinalIgnoreCase) ? "Right" : "Left";
            set
            {
                string normalized = string.Equals(value, "Right", StringComparison.OrdinalIgnoreCase) ? "Right" : "Left";
                if (string.Equals(_settings.DynamicIsland.SideEdgePosition, normalized, StringComparison.Ordinal)) return;
                _settings.DynamicIsland.SideEdgePosition = normalized;
                OnPropertyChanged();
                _onChangedCallback();
            }
        }

        public bool StreamerGlassHudEnabled
        {
            get => _settings.DynamicIsland.StreamerGlassHudEnabled;
            set { if (_settings.DynamicIsland.StreamerGlassHudEnabled == value) return; _settings.DynamicIsland.StreamerGlassHudEnabled = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        public bool StreamerHudClickThrough
        {
            get => _settings.DynamicIsland.StreamerHudClickThrough;
            set { if (_settings.DynamicIsland.StreamerHudClickThrough == value) return; _settings.DynamicIsland.StreamerHudClickThrough = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        public bool TaskbarSpectrumDockEnabled
        {
            get => _settings.DynamicIsland.TaskbarSpectrumDockEnabled;
            set { if (_settings.DynamicIsland.TaskbarSpectrumDockEnabled == value) return; _settings.DynamicIsland.TaskbarSpectrumDockEnabled = value; OnPropertyChanged(); _onChangedCallback(); }
        }

        public bool RoundedScreenCornersEnabled
        {
            get => _settings.DynamicIsland.RoundedScreenCornersEnabled;
            set { if (_settings.DynamicIsland.RoundedScreenCornersEnabled == value) return; _settings.DynamicIsland.RoundedScreenCornersEnabled = value; OnPropertyChanged(); _onChangedCallback(); }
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

        public void Refresh() => OnPropertyChanged(string.Empty);
    }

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

    public class ProfilesAndRulesTabViewModel : ViewModelBase
    {
        private readonly AppSettings _settings;
        private readonly IProfileManager _profileManager;
        private readonly IAutoSwitchRuleEngine _ruleEngine;
        private readonly IAudioDeviceService _deviceService;
        private readonly Action _onChangedCallback;
        private readonly Action<string> _showStatusCallback;

        public ObservableCollection<ProfileItemViewModel> Profiles { get; } = [];
        public ObservableCollection<RuleItemViewModel> Rules { get; } = [];

        public ProfileEditorViewModel ProfileEditor { get; }
        public RuleEditorViewModel RuleEditor { get; }

        private bool _isProfileEditorOpen;
        public bool IsProfileEditorOpen
        {
            get => _isProfileEditorOpen;
            set => SetProperty(ref _isProfileEditorOpen, value);
        }

        private bool _isRuleEditorOpen;
        public bool IsRuleEditorOpen
        {
            get => _isRuleEditorOpen;
            set => SetProperty(ref _isRuleEditorOpen, value);
        }

        private string? _editingProfileId;
        private string? _editingRuleId;

        // Commands
        public ICommand AddProfileCommand { get; }
        public ICommand EditProfileCommand { get; }
        public ICommand CloneProfileCommand { get; }
        public ICommand DeleteProfileCommand { get; }
        public ICommand TestActivateProfileCommand { get; }
        public ICommand SaveProfileEditorCommand { get; }
        public ICommand CancelProfileEditorCommand { get; }

        public ICommand AddRuleCommand { get; }
        public ICommand EditRuleCommand { get; }
        public ICommand CloneRuleCommand { get; }
        public ICommand PauseRulesCommand { get; }
        public ICommand ResumeRulesCommand { get; }
        public ICommand PreviewRuleCommand { get; }
        public ICommand LastRuleRunCommand { get; }
        public ICommand ExportProfilesCommand { get; }
        public ICommand ImportProfilesCommand { get; }
        public ICommand ObsAudioCommand { get; }

        private string _ruleStatus = "";
        public string RuleStatus
        {
            get => _ruleStatus;
            private set => SetProperty(ref _ruleStatus, value);
        }
        public ICommand DeleteRuleCommand { get; }
        public ICommand MoveRuleUpCommand { get; }
        public ICommand MoveRuleDownCommand { get; }
        public ICommand SaveRuleEditorCommand { get; }
        public ICommand CancelRuleEditorCommand { get; }

        public ProfilesAndRulesTabViewModel(
            AppSettings settings,
            IProfileManager profileManager,
            IAutoSwitchRuleEngine ruleEngine,
            IAudioDeviceService deviceService,
            Action onChangedCallback,
            Action<string> showStatusCallback)
        {
            _settings = settings;
            _profileManager = profileManager;
            _ruleEngine = ruleEngine;
            _deviceService = deviceService;
            _onChangedCallback = onChangedCallback;
            _showStatusCallback = showStatusCallback;

            ProfileEditor = new ProfileEditorViewModel(_deviceService);
            RuleEditor = new RuleEditorViewModel(_profileManager);

            // Profile Commands
            AddProfileCommand = new RelayCommand(OpenAddProfile);
            EditProfileCommand = new RelayCommand(param => OpenEditProfile(param as string));
            CloneProfileCommand = new RelayCommand(param => CloneProfile(param as string));
            DeleteProfileCommand = new RelayCommand(param => DeleteProfile(param as string));
            TestActivateProfileCommand = new AsyncRelayCommand(param => TestActivateProfileAsync(param as string));
            SaveProfileEditorCommand = new RelayCommand(SaveProfileEditor);
            CancelProfileEditorCommand = new RelayCommand(() => IsProfileEditorOpen = false);

            // Rule Commands
            AddRuleCommand = new RelayCommand(OpenAddRule);
            EditRuleCommand = new RelayCommand(param => OpenEditRule(param as string));
            CloneRuleCommand = new RelayCommand(param => CloneRule(param as string));
            DeleteRuleCommand = new RelayCommand(param => DeleteRule(param as string));
            MoveRuleUpCommand = new RelayCommand(param => MoveRule(param as string, -1));
            MoveRuleDownCommand = new RelayCommand(param => MoveRule(param as string, 1));
            SaveRuleEditorCommand = new RelayCommand(SaveRuleEditor);
            CancelRuleEditorCommand = new RelayCommand(() => IsRuleEditorOpen = false);

            PauseRulesCommand = new AsyncRelayCommand(async value =>
            {
                TimeSpan? duration = int.TryParse(value as string, out int minutes) ? TimeSpan.FromMinutes(minutes) : null;
                await Task.Run(() => _ruleEngine.PauseRules(duration));
                RuleStatus = duration.HasValue ? Loc.Format("Pro_RulesPausedFor", duration.Value.TotalMinutes) : Loc.Get("Pro_RulesPaused");
            });
            ResumeRulesCommand = new AsyncRelayCommand(async () =>
            {
                await Task.Run(_ruleEngine.ResumeRules);
                RuleStatus = Loc.Get("Pro_RulesResumed");
            });
            PreviewRuleCommand = new RelayCommand(() =>
            {
                var decision = _ruleEngine.PreviewRule();
                RuleStatus = decision == null ? Loc.Get("Pro_NoRuleMatch") :
                    Loc.Format(_ruleEngine.RulesPaused ? "Pro_RulePreviewPaused" : "Pro_RulePreview",
                        decision.RuleName, decision.Trigger, _profileManager.GetProfile(decision.ProfileId)?.Name ?? decision.ProfileId);
            });
            LastRuleRunCommand = new RelayCommand(value =>
            {
                var decision = value is string id ? _ruleEngine.LastRun(id) : null;
                RuleStatus = decision == null ? Loc.Get("Pro_NoRuleRun") : Loc.Format("Pro_RuleLastRun",
                    decision.RuleName, decision.Trigger, _profileManager.GetProfile(decision.ProfileId)?.Name ?? decision.ProfileId, decision.At);
            });
            ExportProfilesCommand = new AsyncRelayCommand(ExportProfilesAsync);
            ImportProfilesCommand = new AsyncRelayCommand(ImportProfilesAsync);
            ObsAudioCommand = new RelayCommand(() =>
            {
                var dialog = new QuickAudioSwitcher.Views.ObsAudioSetupWindow(_deviceService, _profileManager, _ruleEngine.Rules);
                dialog.Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive);
                dialog.ShowDialog();
            });

            RefreshProfiles();
            RefreshRules();
        }

        private async Task ExportProfilesAsync()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "qas-profiles-and-rules.json" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                string json = new ProfileRuleBundle(_profileManager.Profiles.ToList(), _ruleEngine.Rules.ToList()).Export();
                await System.IO.File.WriteAllTextAsync(dialog.FileName, json);
                RuleStatus = Loc.Get("Pro_ProfilesExported");
            }
            catch (Exception ex) { RuleStatus = Loc.Format("Pro_TransferError", ex.Message); }
        }

        private async Task ImportProfilesAsync()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "JSON (*.json)|*.json" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                var bundle = await Task.Run(async () =>
                {
                    if (new System.IO.FileInfo(dialog.FileName).Length > 4 * 1024 * 1024)
                        throw new System.IO.InvalidDataException("File exceeds 4 MB.");
                    return ProfileRuleBundle.Import(await System.IO.File.ReadAllTextAsync(dialog.FileName));
                });
                foreach (var profile in bundle.Profiles) _profileManager.AddProfile(profile);
                foreach (var rule in bundle.Rules) _ruleEngine.AddRule(rule);
                RefreshProfiles();
                RefreshRules();
                _onChangedCallback();
                RuleStatus = Loc.Format("Pro_ProfilesImported", bundle.Profiles.Count, bundle.Rules.Count);
            }
            catch (Exception ex) { RuleStatus = Loc.Format("Pro_TransferError", ex.Message); }
        }

        public void RefreshProfiles()
        {
            Profiles.Clear();
            var active = _profileManager.ActiveProfile;

            foreach (var p in _profileManager.Profiles)
            {
                bool isActive = active != null && string.Equals(active.Id, p.Id, StringComparison.OrdinalIgnoreCase);
                var vm = new ProfileItemViewModel(p, isActive);

                if (!string.IsNullOrEmpty(p.RenderDeviceId))
                {
                    var dev = _deviceService.GetActiveDevices(EDataFlow.eRender).FirstOrDefault(d => d.Id == p.RenderDeviceId);
                    vm.RenderDeviceName = dev?.DisplayName ?? dev?.Name ?? p.RenderDeviceId;
                }

                if (!string.IsNullOrEmpty(p.CaptureDeviceId))
                {
                    var dev = _deviceService.GetActiveDevices(EDataFlow.eCapture).FirstOrDefault(d => d.Id == p.CaptureDeviceId);
                    vm.CaptureDeviceName = dev?.DisplayName ?? dev?.Name ?? p.CaptureDeviceId;
                }

                Profiles.Add(vm);
            }
        }

        public void RefreshRules()
        {
            Rules.Clear();
            var sorted = _ruleEngine.Rules.OrderBy(r => r.Priority).ToList();

            foreach (var r in sorted)
            {
                var vm = new RuleItemViewModel(r);
                vm.TriggerDescription = r.TriggerType switch
                {
                    AutoSwitchTriggerType.ForegroundFocus => Loc.Format("SettingsVm_TriggerFocus", string.Join(", ", r.TargetProcesses)),
                    AutoSwitchTriggerType.GameMode => Loc.Format("SettingsVm_TriggerGame", string.Join(", ", r.TargetProcesses)),
                    AutoSwitchTriggerType.ProcessLaunch => Loc.Format("SettingsVm_TriggerLaunch", string.Join(", ", r.TargetProcesses)),
                    AutoSwitchTriggerType.MicActive => Loc.Get("SettingsVm_TriggerMic"),
                    AutoSwitchTriggerType.TimeOfDay => Loc.Format("SettingsVm_TriggerTime", r.Triggers.TimeStartHour, r.Triggers.TimeEndHour),
                    _ => Loc.Get("SettingsVm_TriggerAuto")
                };

                var prof = _profileManager.GetProfile(r.TargetProfileId);
                vm.ActionDescription = r.IsGameMode
                    ? Loc.Format("SettingsVm_GameAction", prof?.Name ?? r.TargetProfileId)
                    : Loc.Format("SettingsVm_RuleAction", prof?.Name ?? r.TargetProfileId, r.CooldownSeconds);
                Rules.Add(vm);
            }
        }

        private void OpenAddProfile()
        {
            _editingProfileId = null;
            var newProfile = new AudioProfile
            {
                Id = $"profile_{Guid.NewGuid():N}"[..18],
                Name = Loc.Format("SettingsVm_NewProfileName", Profiles.Count + 1),
                RenderDeviceId = _deviceService.GetDefaultDevice(EDataFlow.eRender)?.Id ?? "",
                CaptureDeviceId = _deviceService.GetDefaultDevice(EDataFlow.eCapture)?.Id ?? "",
                DefaultOutputVolume = 70,
                DefaultMicVolume = 90
            };
            ProfileEditor.LoadFromModel(newProfile);
            ProfileEditor.ErrorMessage = null;
            IsProfileEditorOpen = true;
        }

        private void OpenEditProfile(string? profileId)
        {
            if (string.IsNullOrWhiteSpace(profileId)) return;
            var prof = _profileManager.GetProfile(profileId);
            if (prof == null) return;

            _editingProfileId = prof.Id;
            ProfileEditor.LoadFromModel(prof);
            ProfileEditor.ErrorMessage = null;
            IsProfileEditorOpen = true;
        }

        private void CloneProfile(string? profileId)
        {
            if (string.IsNullOrWhiteSpace(profileId)) return;
            var source = _profileManager.GetProfile(profileId);
            if (source == null) return;

            var clone = new AudioProfile
            {
                Id = $"profile_{Guid.NewGuid():N}"[..18],
                Name = Loc.Format("SettingsVm_CopySuffix", source.Name),
                Icon = source.Icon,
                RenderDeviceId = source.RenderDeviceId,
                CaptureDeviceId = source.CaptureDeviceId,
                FallbackRenderDeviceId = source.FallbackRenderDeviceId,
                FallbackCaptureDeviceId = source.FallbackCaptureDeviceId,
                DefaultOutputVolume = source.DefaultOutputVolume,
                DefaultMicVolume = source.DefaultMicVolume,
                ForceMicUnmute = source.ForceMicUnmute,
                AppVolumeOverrides = new Dictionary<string, int>(source.AppVolumeOverrides),
                IsPlaybackMuted = source.IsPlaybackMuted,
                AppRoutingOverrides = new Dictionary<string, string>(source.AppRoutingOverrides),
                AppMuteOverrides = new Dictionary<string, bool>(source.AppMuteOverrides)
            };

            _profileManager.AddProfile(clone);
            RefreshProfiles();
            _onChangedCallback();
            _showStatusCallback(Loc.Format("SettingsVm_ProfileCloned", clone.Name));
        }

        private void DeleteProfile(string? profileId)
        {
            if (string.IsNullOrWhiteSpace(profileId)) return;
            if (_profileManager.Profiles.Count <= 1)
            {
                _showStatusCallback(Loc.Get("SettingsVm_CannotDeleteLastProfile"));
                return;
            }

            _profileManager.DeleteProfile(profileId);
            RefreshProfiles();
            _onChangedCallback();
            _showStatusCallback(Loc.Get("SettingsVm_ProfileDeleted"));
        }

        private async Task TestActivateProfileAsync(string? profileId)
        {
            if (string.IsNullOrWhiteSpace(profileId)) return;
            var sw = Stopwatch.StartNew();
            bool ok = await _profileManager.ActivateProfileAsync(profileId);
            sw.Stop();

            if (ok)
            {
                RefreshProfiles();
                _showStatusCallback(Loc.Format("SettingsVm_ProfileActivated", sw.ElapsedMilliseconds));
            }
            else
            {
                _showStatusCallback(Loc.Get("SettingsVm_ProfileActivateFailed"));
            }
        }

        private void SaveProfileEditor()
        {
            if (!ProfileEditor.Validate(out _)) return;

            if (_editingProfileId == null)
            {
                var newProfile = new AudioProfile
                {
                    Id = $"profile_{Guid.NewGuid():N}"[..18]
                };
                ProfileEditor.SaveToModel(newProfile);
                _profileManager.AddProfile(newProfile);
                _showStatusCallback(Loc.Get("SettingsVm_ProfileCreated"));
            }
            else
            {
                var existing = _profileManager.GetProfile(_editingProfileId);
                if (existing != null)
                {
                    ProfileEditor.SaveToModel(existing);
                    _profileManager.UpdateProfile(existing);
                    _showStatusCallback(Loc.Get("SettingsVm_ProfileUpdated"));
                }
            }

            IsProfileEditorOpen = false;
            RefreshProfiles();
            _onChangedCallback();
        }

        private void OpenAddRule()
        {
            var firstProf = _profileManager.Profiles.FirstOrDefault();
            if (firstProf == null)
            {
                _showStatusCallback(Loc.Get("SettingsVm_NeedProfileForRule"));
                return;
            }

            _editingRuleId = null;
            var newRule = new AutoSwitchRule
            {
                Id = $"rule_{Guid.NewGuid():N}"[..14],
                Name = Loc.Format("SettingsVm_NewRuleName", Rules.Count + 1),
                Priority = Rules.Count + 1,
                TargetProfileId = firstProf.Id,
                EnableCooldown = true,
                CooldownSeconds = 5.0
            };
            RuleEditor.RefreshProfiles();
            RuleEditor.LoadFromModel(newRule);
            RuleEditor.ErrorMessage = null;
            IsRuleEditorOpen = true;
        }

        private void OpenEditRule(string? ruleId)
        {
            if (string.IsNullOrWhiteSpace(ruleId)) return;
            var rule = _ruleEngine.Rules.FirstOrDefault(r => string.Equals(r.Id, ruleId, StringComparison.OrdinalIgnoreCase));
            if (rule == null) return;

            _editingRuleId = rule.Id;
            RuleEditor.RefreshProfiles();
            RuleEditor.LoadFromModel(rule);
            RuleEditor.ErrorMessage = null;
            IsRuleEditorOpen = true;
        }

        private void CloneRule(string? ruleId)
        {
            var source = _ruleEngine.Rules.FirstOrDefault(rule => rule.Id == ruleId);
            if (source == null) return;

            var clone = System.Text.Json.JsonSerializer.Deserialize<AutoSwitchRule>(
                System.Text.Json.JsonSerializer.Serialize(source))!;
            clone.Id = $"rule_{Guid.NewGuid():N}"[..14];
            clone.Name = Loc.Format("SettingsVm_CopySuffix", source.Name);
            clone.Enabled = false;
            _ruleEngine.AddRule(clone);
            RefreshRules();
            _onChangedCallback();
            OpenEditRule(clone.Id);
        }

        private void DeleteRule(string? ruleId)
        {
            if (string.IsNullOrWhiteSpace(ruleId)) return;
            _ruleEngine.RemoveRule(ruleId);
            RefreshRules();
            _onChangedCallback();
            _showStatusCallback(Loc.Get("SettingsVm_RuleDeleted"));
        }

        private void MoveRule(string? ruleId, int direction)
        {
            if (string.IsNullOrWhiteSpace(ruleId)) return;
            var list = _ruleEngine.Rules.OrderBy(r => r.Priority).ToList();
            int idx = list.FindIndex(r => string.Equals(r.Id, ruleId, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return;

            int targetIdx = idx + direction;
            if (targetIdx < 0 || targetIdx >= list.Count) return;

            // Swap priorities
            int currentPriority = list[idx].Priority;
            int targetPriority = list[targetIdx].Priority;

            list[idx].Priority = targetPriority;
            list[targetIdx].Priority = currentPriority;

            RefreshRules();
            _onChangedCallback();
        }

        private void SaveRuleEditor()
        {
            if (!RuleEditor.Validate(out _)) return;

            if (_editingRuleId == null)
            {
                var newRule = new AutoSwitchRule
                {
                    Id = $"rule_{Guid.NewGuid():N}"[..14]
                };
                RuleEditor.SaveToModel(newRule);
                _ruleEngine.AddRule(newRule);
                _showStatusCallback(Loc.Get("SettingsVm_RuleCreated"));
            }
            else
            {
                var existing = _ruleEngine.Rules.FirstOrDefault(r => string.Equals(r.Id, _editingRuleId, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    RuleEditor.SaveToModel(existing);
                    _showStatusCallback(Loc.Get("SettingsVm_RuleUpdated"));
                }
            }

            IsRuleEditorOpen = false;
            RefreshRules();
            _onChangedCallback();
        }

        public void ApplyToModel(AppSettings settings)
        {
            settings.Profiles = _profileManager.Profiles.ToList();
            settings.AutoSwitchRules = _ruleEngine.Rules.ToList();
        }
    }
}
