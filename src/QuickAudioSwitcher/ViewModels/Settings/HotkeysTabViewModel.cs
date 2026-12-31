using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using System.Windows.Input;

namespace QuickAudioSwitcher.ViewModels
{
    public class HotkeysTabViewModel : ViewModelBase
    {
        private readonly AppSettings _settings;
        private readonly IProfileManager _profileManager;
        private readonly Action _onChangedCallback;

        public KeyRecorderViewModel FlyoutRecorder { get; }
        public KeyRecorderViewModel CyclePlaybackRecorder { get; }
        public KeyRecorderViewModel CycleFavoritePlaybackRecorder { get; }
        public KeyRecorderViewModel CycleCaptureRecorder { get; }
        public KeyRecorderViewModel MicMuteRecorder { get; }
        public KeyRecorderViewModel MasterMuteRecorder { get; }
        public KeyRecorderViewModel SwapPlaybackRecorder { get; }
        public KeyRecorderViewModel GameChatRecorder { get; }
        public KeyRecorderViewModel ToggleMediaRecorder { get; }
        public KeyRecorderViewModel CycleForegroundAppOutputRecorder { get; }
        public KeyRecorderViewModel FocusActiveAppRecorder { get; }

        private string _pttMode = "Off";
        public string PttMode
        {
            get => _pttMode;
            set
            {
                string normalized = NormalizePttMode(value);
                if (SetProperty(ref _pttMode, normalized))
                {
                    var ptt = _settings.Hotkeys.PushToTalk ??= new PushToTalkSettings();
                    ptt.Mode = normalized;
                    ptt.Enabled = !string.Equals(normalized, "Off", StringComparison.OrdinalIgnoreCase);
                    _onChangedCallback();
                }
            }
        }

        private static string NormalizePttMode(string? mode, bool legacyEnabled = false)
        {
            if (string.Equals(mode, "CoughMute", StringComparison.OrdinalIgnoreCase)) return "CoughMute";
            if (string.Equals(mode, "PushToTalk", StringComparison.OrdinalIgnoreCase)) return "PushToTalk";
            if (string.Equals(mode, "RawInput", StringComparison.OrdinalIgnoreCase) && legacyEnabled) return "PushToTalk";
            return "Off";
        }

        public void RefreshFromModel(AppSettings settings)
        {
            var ptt = settings.Hotkeys.PushToTalk ?? new PushToTalkSettings();
            _pttMode = NormalizePttMode(ptt.Mode, ptt.Enabled);
            OnPropertyChanged(nameof(PttMode));
        }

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

            CycleFavoritePlaybackRecorder = new KeyRecorderViewModel(settings.Hotkeys.CycleFavoriteOutputDevices, GetAllActiveBindings, b =>
            {
                settings.Hotkeys.CycleFavoriteOutputDevices = b ?? DisabledBinding();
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

            MasterMuteRecorder = new KeyRecorderViewModel(settings.Hotkeys.ToggleMasterMute, GetAllActiveBindings, b =>
            {
                settings.Hotkeys.ToggleMasterMute = b ?? DisabledBinding();
                _onChangedCallback();
            });

            SwapPlaybackRecorder = new KeyRecorderViewModel(settings.Hotkeys.SwapPreviousPlayback, GetAllActiveBindings, b =>
            {
                settings.Hotkeys.SwapPreviousPlayback = b ?? DisabledBinding();
                _onChangedCallback();
            });

            GameChatRecorder = new KeyRecorderViewModel(settings.Hotkeys.GameChatPriority, GetAllActiveBindings, b =>
            {
                settings.Hotkeys.GameChatPriority = b ?? DisabledBinding();
                _onChangedCallback();
            });

            ToggleMediaRecorder = new KeyRecorderViewModel(settings.Hotkeys.ToggleSelectedMedia, GetAllActiveBindings, b =>
            {
                settings.Hotkeys.ToggleSelectedMedia = b ?? DisabledBinding();
                _onChangedCallback();
            });

            CycleForegroundAppOutputRecorder = new KeyRecorderViewModel(settings.Hotkeys.CycleForegroundAppOutput, GetAllActiveBindings, b =>
            {
                settings.Hotkeys.CycleForegroundAppOutput = b;
                _onChangedCallback();
            });

            FocusActiveAppRecorder = new KeyRecorderViewModel(settings.Hotkeys.FocusActiveApp, GetAllActiveBindings, b =>
            {
                settings.Hotkeys.FocusActiveApp = b ?? DisabledBinding();
                _onChangedCallback();
            });

            RefreshFromModel(settings);
            RefreshProfileHotkeys();
        }

        public void UpdateStatuses(IReadOnlyDictionary<string, HotkeyStatus>? statuses)
        {
            if (statuses == null) return;
            HotkeyStatus? Get(string name) => statuses.TryGetValue(name, out var s) ? s : null;
            FlyoutRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_FLYOUT);
            CyclePlaybackRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_CYCLE_PLAYBACK);
            CycleFavoritePlaybackRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_CYCLE_FAV_PLAYBACK);
            CycleCaptureRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_CYCLE_CAPTURE);
            MicMuteRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_MIC_MUTE);
            MasterMuteRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_MASTER_MUTE);
            SwapPlaybackRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_SWAP_PLAYBACK);
            GameChatRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_GAME_CHAT);
            ToggleMediaRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_SELECTED_MEDIA);
            CycleForegroundAppOutputRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_CYCLE_FOREGROUND_OUTPUT);
            FocusActiveAppRecorder.Status = Get(GlobalHotkeyService.HOTKEY_NAME_FOCUS_ACTIVE_APP);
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
            if (_settings.Hotkeys.CycleFavoriteOutputDevices != null) list.Add(_settings.Hotkeys.CycleFavoriteOutputDevices);
            if (_settings.Hotkeys.CycleInputDevices != null) list.Add(_settings.Hotkeys.CycleInputDevices);
            if (_settings.Hotkeys.ToggleGlobalMicMute != null) list.Add(_settings.Hotkeys.ToggleGlobalMicMute);
            if (_settings.Hotkeys.ToggleMasterMute != null) list.Add(_settings.Hotkeys.ToggleMasterMute);
            if (_settings.Hotkeys.SwapPreviousPlayback != null) list.Add(_settings.Hotkeys.SwapPreviousPlayback);
            if (_settings.Hotkeys.GameChatPriority != null) list.Add(_settings.Hotkeys.GameChatPriority);
            if (_settings.Hotkeys.ToggleSelectedMedia != null) list.Add(_settings.Hotkeys.ToggleSelectedMedia);
            if (_settings.Hotkeys.CycleForegroundAppOutput != null) list.Add(_settings.Hotkeys.CycleForegroundAppOutput);
            if (_settings.Hotkeys.FocusActiveApp != null) list.Add(_settings.Hotkeys.FocusActiveApp);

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
            settings.Hotkeys.CycleFavoriteOutputDevices = CycleFavoritePlaybackRecorder.CurrentBinding ?? DisabledBinding();
            settings.Hotkeys.CycleInputDevices = CycleCaptureRecorder.CurrentBinding ?? DisabledBinding();
            settings.Hotkeys.ToggleGlobalMicMute = MicMuteRecorder.CurrentBinding ?? DisabledBinding();
            settings.Hotkeys.ToggleMasterMute = MasterMuteRecorder.CurrentBinding ?? DisabledBinding();
            settings.Hotkeys.SwapPreviousPlayback = SwapPlaybackRecorder.CurrentBinding ?? DisabledBinding();
            settings.Hotkeys.GameChatPriority = GameChatRecorder.CurrentBinding ?? DisabledBinding();
            settings.Hotkeys.ToggleSelectedMedia = ToggleMediaRecorder.CurrentBinding ?? DisabledBinding();
            settings.Hotkeys.CycleForegroundAppOutput = CycleForegroundAppOutputRecorder.CurrentBinding;
            settings.Hotkeys.FocusActiveApp = FocusActiveAppRecorder.CurrentBinding ?? DisabledBinding();
            var ptt = settings.Hotkeys.PushToTalk ??= new PushToTalkSettings();
            ptt.Mode = PttMode;
            ptt.Enabled = !string.Equals(PttMode, "Off", StringComparison.OrdinalIgnoreCase);
        }
    }
}
