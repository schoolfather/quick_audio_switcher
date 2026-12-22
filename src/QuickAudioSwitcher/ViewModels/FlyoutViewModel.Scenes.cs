using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.Ui;
using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Localization;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace QuickAudioSwitcher.ViewModels
{
    public sealed class FlyoutScenePillViewModel : ViewModelBase
    {
        private string _id = "";
        private string _name = "";
        private string _icon = "Sparkle";
        private bool _isActive;

        public string Id
        {
            get => _id;
            set => SetProperty(ref _id, value);
        }

        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value);
        }

        public string Icon
        {
            get => _icon;
            set
            {
                if (SetProperty(ref _icon, value))
                    OnPropertyChanged(nameof(Symbol));
            }
        }

        public bool IsActive
        {
            get => _isActive;
            set => SetProperty(ref _isActive, value);
        }

        public SymbolRegular Symbol => _icon switch
        {
            "BrainCircuit" or "Brain" or "Focus" or "Book" or "DeepWork" => SymbolRegular.BrainCircuit24,
            "MicOn" or "OnAir" or "Broadcast" or "Live" => SymbolRegular.Live24,
            "Mic" => SymbolRegular.Mic24,
            "Games" or "Gaming" or "GameController" => SymbolRegular.Games24,
            "Video" or "Meeting" or "Call" or "People" => SymbolRegular.Video24,
            "Headset" => SymbolRegular.Headset24,
            "Headphones" => SymbolRegular.Headphones24,
            "Speaker" or "Speakers" => SymbolRegular.Speaker224,
            _ => SymbolRegular.Sparkle24
        };
    }

    public sealed class FlyoutSoundboardPadViewModel : ViewModelBase
    {
        private string _id = "";
        private string _name = "";
        private bool _hasFile;
        private bool _isPlaying;

        public string Id
        {
            get => _id;
            set => SetProperty(ref _id, value);
        }

        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value);
        }

        public bool HasFile
        {
            get => _hasFile;
            set => SetProperty(ref _hasFile, value);
        }

        public bool IsPlaying
        {
            get => _isPlaying;
            set => SetProperty(ref _isPlaying, value);
        }
    }

    public partial class FlyoutViewModel
    {
        private ISoundboardService? _soundboard;
        private EventHandler<string>? _sceneAppliedHandler;
        private EventHandler<string>? _padPlayedHandler;
        private string? _activeSceneId;

        public ObservableCollection<FlyoutScenePillViewModel> AudioScenes { get; } = [];
        public ObservableCollection<FlyoutSoundboardPadViewModel> SoundboardPads { get; } = [];

        public ICommand? ApplySceneCommand { get; private set; }
        public ICommand? PlaySoundboardPadCommand { get; private set; }
        public ICommand? StopSoundboardCommand { get; private set; }

        public bool HasScenesAndSoundboardAccess =>
            _licenseService == null || _licenseService.HasFeatureAccess(ProFeature.AudioScenesAndSoundboard);

        public bool ShowProLockOnScenesAndSoundboard => !HasScenesAndSoundboardAccess;
        public bool HasAudioScenes => AudioScenes.Count > 0;
        public bool HasSoundboardPads => SoundboardPads.Count > 0;

        public void AttachSoundboardService(ISoundboardService? soundboard)
        {
            DetachSoundboardHandlers();
            _soundboard = soundboard;

            if (_soundboard != null && !_disposed)
            {
                _sceneAppliedHandler = (_, sceneId) => _dispatcher(() =>
                {
                    if (_disposed) return;
                    _activeSceneId = sceneId;
                    foreach (var scene in AudioScenes)
                    {
                        scene.IsActive = string.Equals(scene.Id, sceneId, StringComparison.OrdinalIgnoreCase);
                    }
                });
                _padPlayedHandler = (_, padId) => _dispatcher(() =>
                {
                    if (_disposed) return;
                    foreach (var pad in SoundboardPads)
                    {
                        pad.IsPlaying = string.Equals(pad.Id, padId, StringComparison.OrdinalIgnoreCase);
                    }
                });

                _soundboard.SceneApplied += _sceneAppliedHandler;
                _soundboard.PadPlayed += _padPlayedHandler;
            }

            RefreshScenesAndSoundboard();
        }

        public void ApplyAudioScene(string? sceneId)
        {
            if (_disposed || string.IsNullOrWhiteSpace(sceneId)) return;
            if (!EnsureFlyoutProFeature(ProFeature.AudioScenesAndSoundboard, "Focus_ScenesTitle"))
            {
                return;
            }

            try
            {
                bool ok = _soundboard?.ApplyScene(sceneId) == true;
                if (ok || _soundboard == null)
                {
                    _activeSceneId = sceneId;
                    foreach (var s in AudioScenes)
                    {
                        s.IsActive = string.Equals(s.Id, sceneId, StringComparison.OrdinalIgnoreCase);
                    }
                }
                UiMotionHelper.PlayUiSound(UiSound.Switched, _settings);
                RefreshDevices();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        public void PlaySoundboardPad(string? padId)
        {
            if (_disposed || string.IsNullOrWhiteSpace(padId)) return;
            if (!EnsureFlyoutProFeature(ProFeature.AudioScenesAndSoundboard, "Focus_SoundboardTitle"))
            {
                return;
            }

            try
            {
                _soundboard?.PlayPad(padId);
                UiMotionHelper.PlayUiSound(UiSound.Tap, _settings);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        public void StopSoundboard()
        {
            if (_disposed) return;
            try
            {
                _soundboard?.StopAll();
                foreach (var pad in SoundboardPads)
                {
                    pad.IsPlaying = false;
                }
                UiMotionHelper.PlayUiSound(UiSound.Off, _settings);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void InitializeScenesCommands()
        {
            ApplySceneCommand = new RelayCommand(param =>
            {
                if (param is string sceneId)
                    ApplyAudioScene(sceneId);
                else if (param is FlyoutScenePillViewModel sceneVm)
                    ApplyAudioScene(sceneVm.Id);
            });

            PlaySoundboardPadCommand = new RelayCommand(param =>
            {
                if (param is string padId)
                    PlaySoundboardPad(padId);
                else if (param is FlyoutSoundboardPadViewModel padVm)
                    PlaySoundboardPad(padVm.Id);
            });

            StopSoundboardCommand = new RelayCommand(StopSoundboard);
        }

        private void RefreshScenesAndSoundboard()
        {
            if (_disposed) return;

            IReadOnlyList<AudioSceneItem> sceneSource = _settings?.AudioScenes is { Count: > 0 } configuredScenes
                ? configuredScenes
                : AppSettings.CreateDefaultAudioScenes();
            SyncScenesInPlace(sceneSource);

            IReadOnlyList<SoundboardPadItem> padSource = _settings?.SoundboardPads is { Count: > 0 } configuredPads
                ? configuredPads
                : AppSettings.CreateDefaultSoundboardPads();
            SyncSoundboardPadsInPlace(padSource);

            OnPropertyChanged(nameof(HasAudioScenes));
            OnPropertyChanged(nameof(HasSoundboardPads));
        }

        private void SyncScenesInPlace(IReadOnlyList<AudioSceneItem> source)
        {
            for (int i = AudioScenes.Count - 1; i >= 0; i--)
            {
                if (!source.Any(s => string.Equals(s.Id, AudioScenes[i].Id, StringComparison.OrdinalIgnoreCase)))
                    AudioScenes.RemoveAt(i);
            }

            for (int idx = 0; idx < source.Count && idx < 4; idx++)
            {
                var item = source[idx];
                var vm = AudioScenes.FirstOrDefault(x => string.Equals(x.Id, item.Id, StringComparison.OrdinalIgnoreCase));
                if (vm == null)
                {
                    vm = new FlyoutScenePillViewModel { Id = item.Id };
                    AudioScenes.Insert(Math.Min(idx, AudioScenes.Count), vm);
                }
                else
                {
                    int curr = AudioScenes.IndexOf(vm);
                    if (curr != idx && idx < AudioScenes.Count) AudioScenes.Move(curr, idx);
                }

                vm.Name = ResolveSceneDisplayName(item);
                vm.Icon = item.Icon;
                vm.IsActive = !string.IsNullOrEmpty(_activeSceneId) &&
                              string.Equals(item.Id, _activeSceneId, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static string ResolveSceneDisplayName(AudioSceneItem item)
        {
            string? locKey = item.Id switch
            {
                "scene_deep_work" => "Focus_SceneDeepWork",
                "scene_on_air" => "Focus_SceneOnAir",
                "scene_fps_gaming" => "Focus_SceneFpsGaming",
                "scene_meeting" => "Focus_SceneMeeting",
                _ => null
            };

            if (locKey != null && IsDefaultSceneName(item.Id, item.Name))
            {
                return Loc.Get(locKey);
            }

            return item.Name;
        }

        private static bool IsDefaultSceneName(string id, string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            return id switch
            {
                "scene_deep_work" => string.Equals(name, "Deep Work", StringComparison.OrdinalIgnoreCase),
                "scene_on_air" => string.Equals(name, "On-Air Stream", StringComparison.OrdinalIgnoreCase),
                "scene_fps_gaming" => string.Equals(name, "FPS Gaming", StringComparison.OrdinalIgnoreCase),
                "scene_meeting" => string.Equals(name, "Meeting", StringComparison.OrdinalIgnoreCase),
                _ => false
            };
        }

        private void SyncSoundboardPadsInPlace(IReadOnlyList<SoundboardPadItem> source)
        {
            for (int i = SoundboardPads.Count - 1; i >= 0; i--)
            {
                if (!source.Any(p => string.Equals(p.Id, SoundboardPads[i].Id, StringComparison.OrdinalIgnoreCase)))
                    SoundboardPads.RemoveAt(i);
            }

            for (int idx = 0; idx < source.Count && idx < 8; idx++)
            {
                var item = source[idx];
                var vm = SoundboardPads.FirstOrDefault(x => string.Equals(x.Id, item.Id, StringComparison.OrdinalIgnoreCase));
                if (vm == null)
                {
                    vm = new FlyoutSoundboardPadViewModel { Id = item.Id };
                    SoundboardPads.Insert(Math.Min(idx, SoundboardPads.Count), vm);
                }
                else
                {
                    int curr = SoundboardPads.IndexOf(vm);
                    if (curr != idx && idx < SoundboardPads.Count) SoundboardPads.Move(curr, idx);
                }

                vm.Name = item.Name;
                vm.HasFile = !string.IsNullOrWhiteSpace(item.FilePath);
            }
        }

        private void NotifyScenesLocalizationChanged()
        {
            OnPropertyChanged(nameof(HasScenesAndSoundboardAccess));
            RefreshScenesAndSoundboard();
        }

        private void NotifyScenesLicenseChanged()
        {
            OnPropertyChanged(nameof(HasScenesAndSoundboardAccess));
            OnPropertyChanged(nameof(ShowProLockOnScenesAndSoundboard));
        }

        private void DetachSoundboardHandlers()
        {
            if (_soundboard != null)
            {
                if (_sceneAppliedHandler != null)
                    _soundboard.SceneApplied -= _sceneAppliedHandler;
                if (_padPlayedHandler != null)
                    _soundboard.PadPlayed -= _padPlayedHandler;
            }
            _sceneAppliedHandler = null;
            _padPlayedHandler = null;
        }
    }
}
