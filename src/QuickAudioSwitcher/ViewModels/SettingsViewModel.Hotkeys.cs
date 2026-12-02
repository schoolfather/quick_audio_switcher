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
    public class KeyRecorderViewModel : ViewModelBase
    {
        private readonly Func<IEnumerable<HotkeyBinding>> _getAllActiveBindings;
        private readonly Action<HotkeyBinding?> _onBindingCommitted;

        private bool _isRecording;
        private string _displayString;
        private string? _conflictWarning;
        private HotkeyBinding? _currentBinding;
        private HotkeyStatus? _status;
        private readonly List<string> _pressedModifiers = [];

        public HotkeyStatus? Status
        {
            get => _status;
            set => SetProperty(ref _status, value);
        }

        public bool IsRecording
        {
            get => _isRecording;
            private set
            {
                if (SetProperty(ref _isRecording, value))
                {
                    OnPropertyChanged(nameof(StatusPrompt));
                }
            }
        }

        public string DisplayString
        {
            get => _displayString;
            private set => SetProperty(ref _displayString, value);
        }

        public string? ConflictWarning
        {
            get => _conflictWarning;
            private set
            {
                if (SetProperty(ref _conflictWarning, value))
                {
                    OnPropertyChanged(nameof(HasConflict));
                }
            }
        }

        public bool HasConflict => !string.IsNullOrEmpty(ConflictWarning);

        public string StatusPrompt => IsRecording ? Loc.Get("Hotkey_RecordingPrompt") : DisplayString;

        public HotkeyBinding? CurrentBinding
        {
            get => _currentBinding;
            set
            {
                if (SetProperty(ref _currentBinding, value))
                {
                    _displayString = value != null ? value.ToString() : Loc.Get("Hotkey_NotAssigned");
                    OnPropertyChanged(nameof(DisplayString));
                    OnPropertyChanged(nameof(StatusPrompt));
                    _onBindingCommitted?.Invoke(value);
                }
            }
        }

        public ICommand StartRecordingCommand { get; }
        public ICommand ClearCommand { get; }
        public ICommand CancelRecordingCommand { get; }

        public KeyRecorderViewModel(
            HotkeyBinding? initialBinding,
            Func<IEnumerable<HotkeyBinding>> getAllActiveBindings,
            Action<HotkeyBinding?> onBindingCommitted)
        {
            _currentBinding = initialBinding;
            _getAllActiveBindings = getAllActiveBindings;
            _onBindingCommitted = onBindingCommitted;
            _displayString = initialBinding != null ? initialBinding.ToString() : Loc.Get("Hotkey_NotAssigned");

            StartRecordingCommand = new RelayCommand(StartRecording);
            ClearCommand = new RelayCommand(Clear);
            CancelRecordingCommand = new RelayCommand(CancelRecording);
        }

        public void StartRecording()
        {
            IsRecording = true;
            _pressedModifiers.Clear();
            ConflictWarning = null;
        }

        public void PressModifier(string modifier)
        {
            if (!IsRecording) return;
            if (!_pressedModifiers.Contains(modifier, StringComparer.OrdinalIgnoreCase))
            {
                _pressedModifiers.Add(modifier);
            }
        }

        public void PressKey(string key)
        {
            if (!IsRecording) return;

            if (string.Equals(key, "Escape", StringComparison.OrdinalIgnoreCase))
            {
                CancelRecording();
                return;
            }

            var candidate = new HotkeyBinding(_pressedModifiers.ToList(), key, true);
            IsRecording = false;

            // Validate modifiers
            if (!HotkeyHelper.ValidateModifiers(key, _pressedModifiers, true, out var valError))
            {
                ConflictWarning = valError;
                _currentBinding = candidate;
                DisplayString = candidate.ToString();
                _onBindingCommitted(candidate);
                return;
            }

            // Conflict check
            if (HotkeyHelper.CheckConflict(candidate, _getAllActiveBindings(), out var conflictMsg))
            {
                ConflictWarning = conflictMsg;
            }
            else
            {
                ConflictWarning = null;
            }

            _currentBinding = candidate;
            DisplayString = candidate.ToString();
            _onBindingCommitted(candidate);
        }

        public void Clear()
        {
            _currentBinding = null;
            DisplayString = Loc.Get("Hotkey_NotAssigned");
            ConflictWarning = null;
            IsRecording = false;
            _onBindingCommitted(null);
        }

        public void CancelRecording()
        {
            IsRecording = false;
            _pressedModifiers.Clear();
            ConflictWarning = null;
        }
    }

    public class ProfileHotkeyItemViewModel : ViewModelBase
    {
        public string ProfileId { get; }
        public string ProfileName { get; }
        public KeyRecorderViewModel KeyRecorder { get; }

        public ProfileHotkeyItemViewModel(AudioProfile profile, Func<IEnumerable<HotkeyBinding>> getAllBindings, Action onProfileHotkeyChanged)
        {
            ProfileId = profile.Id;
            ProfileName = profile.Name;
            KeyRecorder = new KeyRecorderViewModel(profile.Hotkey, getAllBindings, binding =>
            {
                profile.Hotkey = binding;
                onProfileHotkeyChanged();
            });
        }
    }

    public class HotkeysTabViewModel : ViewModelBase
    {
        private readonly AppSettings _settings;
        private readonly IProfileManager _profileManager;
        private readonly Action _onChangedCallback;

        public KeyRecorderViewModel FlyoutRecorder { get; }
        public KeyRecorderViewModel CyclePlaybackRecorder { get; }
        public KeyRecorderViewModel CycleCaptureRecorder { get; }
        public KeyRecorderViewModel MicMuteRecorder { get; }
        public KeyRecorderViewModel SwapPlaybackRecorder { get; }
        public KeyRecorderViewModel FocusModeRecorder { get; }
        public KeyRecorderViewModel CommandPaletteRecorder { get; }
        public KeyRecorderViewModel RadialWheelRecorder { get; }
        public KeyRecorderViewModel GameChatRecorder { get; }
        public KeyRecorderViewModel IslandSwitchRecorder { get; }

        public ObservableCollection<ProfileHotkeyItemViewModel> ProfileHotkeys { get; } = [];

        public Func<HotkeyBinding, Task<int>>? ProbeHotkeyFunc { get; set; }

        private static HotkeyBinding DisabledBinding() => new([], "", false);

        public HotkeysTabViewModel(
            AppSettings settings,
            IProfileManager profileManager,
            Action onChangedCallback,
            Func<HotkeyBinding, Task<int>>? probeHotkeyFunc = null)
        {
            _settings = settings;
            _profileManager = profileManager;
            _onChangedCallback = onChangedCallback;
            ProbeHotkeyFunc = probeHotkeyFunc;

            FlyoutRecorder = new KeyRecorderViewModel(settings.Hotkeys.OpenFlyout, GetAllActiveBindings, b =>
            {
                settings.Hotkeys.OpenFlyout = b ?? DisabledBinding();
                _onChangedCallback();
            });

            CyclePlaybackRecorder = new KeyRecorderViewModel(settings.Hotkeys.CycleOutputDevices, GetAllActiveBindings, b =>
            {
                settings.Hotkeys.CycleOutputDevices = b ?? DisabledBinding();
                _onChangedCallback();
            });

            CycleCaptureRecorder = new KeyRecorderViewModel(settings.Hotkeys.CycleInputDevices, GetAllActiveBindings, b =>
            {
                settings.Hotkeys.CycleInputDevices = b ?? DisabledBinding();
                _onChangedCallback();
            });

            MicMuteRecorder = new KeyRecorderViewModel(settings.Hotkeys.ToggleGlobalMicMute, GetAllActiveBindings, b =>
            {
                settings.Hotkeys.ToggleGlobalMicMute = b ?? DisabledBinding();
                _onChangedCallback();
            });

            SwapPlaybackRecorder = new KeyRecorderViewModel(settings.Hotkeys.SwapPreviousPlayback, GetAllActiveBindings, b =>
            {
                settings.Hotkeys.SwapPreviousPlayback = b ?? DisabledBinding();
                _onChangedCallback();
            });

            FocusModeRecorder = new KeyRecorderViewModel(settings.Hotkeys.FocusMode, GetAllActiveBindings, b =>
            {
                settings.Hotkeys.FocusMode = b ?? DisabledBinding();
                _onChangedCallback();
            });

            CommandPaletteRecorder = new KeyRecorderViewModel(settings.Hotkeys.CommandPalette, GetAllActiveBindings, b =>
            {
                settings.Hotkeys.CommandPalette = b ?? DisabledBinding();
                _onChangedCallback();
            });

            RadialWheelRecorder = new KeyRecorderViewModel(settings.Hotkeys.RadialWheel, GetAllActiveBindings, b =>
            {
                settings.Hotkeys.RadialWheel = b ?? DisabledBinding();
                _onChangedCallback();
            });

            GameChatRecorder = new KeyRecorderViewModel(settings.Hotkeys.GameChatPriority, GetAllActiveBindings, b =>
            {
                settings.Hotkeys.GameChatPriority = b ?? DisabledBinding();
                _onChangedCallback();
            });

            IslandSwitchRecorder = new KeyRecorderViewModel(settings.Hotkeys.IslandQuickSwitch, GetAllActiveBindings, b =>
            {
                settings.Hotkeys.IslandQuickSwitch = b ?? DisabledBinding();
                _onChangedCallback();
            });

            RefreshProfileHotkeys();
        }

        public void UpdateStatuses(IReadOnlyDictionary<string, HotkeyStatus>? statuses)
        {
            if (statuses == null) return;
            HotkeyStatus? Get(string name) => statuses.TryGetValue(name, out var s) ? s : null;
            FlyoutRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_FLYOUT);
            CyclePlaybackRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_CYCLE_PLAYBACK);
            CycleCaptureRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_CYCLE_CAPTURE);
            MicMuteRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_MIC_MUTE);
            SwapPlaybackRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_SWAP_PLAYBACK);
            FocusModeRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_FOCUS_MODE);
            CommandPaletteRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_COMMAND_PALETTE);
            RadialWheelRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_RADIAL_WHEEL);
            IslandSwitchRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_ISLAND_SWITCH);
            GameChatRecorder.Status = Get("GameChatPriority");
        }

        public void RefreshProfileHotkeys()
        {
            ProfileHotkeys.Clear();
            foreach (var p in _profileManager.Profiles)
            {
                ProfileHotkeys.Add(new ProfileHotkeyItemViewModel(p, GetAllActiveBindings, _onChangedCallback));
            }
        }

        public IEnumerable<HotkeyBinding> ActiveBindings => GetAllActiveBindings();

        public IEnumerable<HotkeyBinding> GetAllActiveBindings()
        {
            var list = new List<HotkeyBinding>();
            if (_settings.Hotkeys.OpenFlyout != null) list.Add(_settings.Hotkeys.OpenFlyout);
            if (_settings.Hotkeys.CycleOutputDevices != null) list.Add(_settings.Hotkeys.CycleOutputDevices);
            if (_settings.Hotkeys.CycleInputDevices != null) list.Add(_settings.Hotkeys.CycleInputDevices);
            if (_settings.Hotkeys.ToggleGlobalMicMute != null) list.Add(_settings.Hotkeys.ToggleGlobalMicMute);
            if (_settings.Hotkeys.SwapPreviousPlayback != null) list.Add(_settings.Hotkeys.SwapPreviousPlayback);
            if (_settings.Hotkeys.FocusMode != null) list.Add(_settings.Hotkeys.FocusMode);
            if (_settings.Hotkeys.CommandPalette != null) list.Add(_settings.Hotkeys.CommandPalette);
            if (_settings.Hotkeys.RadialWheel != null) list.Add(_settings.Hotkeys.RadialWheel);
            if (_settings.Hotkeys.GameChatPriority != null) list.Add(_settings.Hotkeys.GameChatPriority);
            if (_settings.Hotkeys.IslandQuickSwitch != null) list.Add(_settings.Hotkeys.IslandQuickSwitch);

            foreach (var p in _profileManager.Profiles)
            {
                if (p.Hotkey != null) list.Add(p.Hotkey);
            }

            return list;
        }

        public void ApplyToModel(AppSettings settings)
        {
            settings.Hotkeys.OpenFlyout = FlyoutRecorder.CurrentBinding ?? DisabledBinding();
            settings.Hotkeys.CycleOutputDevices = CyclePlaybackRecorder.CurrentBinding ?? DisabledBinding();
            settings.Hotkeys.CycleInputDevices = CycleCaptureRecorder.CurrentBinding ?? DisabledBinding();
            settings.Hotkeys.ToggleGlobalMicMute = MicMuteRecorder.CurrentBinding ?? DisabledBinding();
            settings.Hotkeys.SwapPreviousPlayback = SwapPlaybackRecorder.CurrentBinding ?? DisabledBinding();
            settings.Hotkeys.FocusMode = FocusModeRecorder.CurrentBinding ?? DisabledBinding();
            settings.Hotkeys.CommandPalette = CommandPaletteRecorder.CurrentBinding ?? DisabledBinding();
            settings.Hotkeys.RadialWheel = RadialWheelRecorder.CurrentBinding ?? DisabledBinding();
            settings.Hotkeys.GameChatPriority = GameChatRecorder.CurrentBinding ?? DisabledBinding();
            settings.Hotkeys.IslandQuickSwitch = IslandSwitchRecorder.CurrentBinding ?? DisabledBinding();
        }
    }
}
