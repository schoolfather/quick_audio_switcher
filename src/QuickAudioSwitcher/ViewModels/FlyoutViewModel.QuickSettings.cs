using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.Dsp;
using QuickAudioSwitcher.Localization;

namespace QuickAudioSwitcher.ViewModels
{
    public partial class FlyoutViewModel
    {
        private FlyoutSubPage _activeSubPage = FlyoutSubPage.Main;
        private readonly BluetoothConnectionService _btConnection = new();
        private readonly EqualizerApoBridge _equalizerApoBridge = new();
        private SoundBarDspEngine? _dspEngine;

        public void AttachDspEngine(SoundBarDspEngine? dspEngine) => _dspEngine = dspEngine;

        public ICommand? NavigateToSubPageCommand { get; private set; }
        public ICommand? NavigateBackCommand { get; private set; }
        public ICommand? ToggleGlobalMicMuteCommand { get; private set; }
        public ICommand? ApplyDspEqPresetCommand { get; private set; }
        public ICommand? ReconnectBluetoothCommand { get; private set; }

        public FlyoutSubPage ActiveSubPage
        {
            get => _activeSubPage;
            set
            {
                if (SetProperty(ref _activeSubPage, value))
                {
                    OnPropertyChanged(nameof(IsOnMainSheet));
                    OnPropertyChanged(nameof(IsOnSubPage));
                    OnPropertyChanged(nameof(IsDevicesSubPage));
                    OnPropertyChanged(nameof(IsEqProfileSubPage));
                    OnPropertyChanged(nameof(IsFocusSubPage));
                    OnPropertyChanged(nameof(IsDoctorSubPage));
                }
            }
        }

        public bool IsOnMainSheet => _activeSubPage == FlyoutSubPage.Main;
        public bool IsOnSubPage => _activeSubPage != FlyoutSubPage.Main;
        public bool IsDevicesSubPage => _activeSubPage == FlyoutSubPage.Devices;
        public bool IsEqProfileSubPage => _activeSubPage == FlyoutSubPage.EqProfile;
        public bool IsFocusSubPage => _activeSubPage == FlyoutSubPage.Focus;
        public bool IsDoctorSubPage => _activeSubPage == FlyoutSubPage.Doctor;

        public void NavigateToSubPage(FlyoutSubPage page)
        {
            CloseAllSessionRoutePopups();
            if (_activeSubPage == page)
            {
                ActiveSubPage = FlyoutSubPage.Main;
                return;
            }

            if (page == FlyoutSubPage.Doctor)
            {
                RunAudioDoctorScan();
            }

            ActiveSubPage = page;
        }

        public bool NavigateBack()
        {
            if (_activeSubPage == FlyoutSubPage.Main)
                return false;

            ActiveSubPage = FlyoutSubPage.Main;
            return true;
        }

        public bool CloseAllSessionRoutePopups()
        {
            bool closedAny = false;
            foreach (var s in Sessions)
            {
                if (s.IsRoutePopupOpen)
                {
                    s.IsRoutePopupOpen = false;
                    closedAny = true;
                }
            }
            return closedAny;
        }

        public DeviceViewModel? ActiveOutputDevice =>
            OutputDevices.FirstOrDefault(d => d.IsDefaultConsole) ?? OutputDevices.FirstOrDefault();

        public bool HasActiveOutputDevice => ActiveOutputDevice != null;

        public DeviceViewModel? ActiveInputDevice =>
            InputDevices.FirstOrDefault(d => d.IsDefaultConsole) ?? InputDevices.FirstOrDefault();

        public bool IsDefaultMicMuted => ActiveInputDevice?.IsMuted ?? false;

        public string ActiveApplicationsHeaderText =>
            Loc.Format("FlyoutV6_ApplicationsCount", Sessions.Count);

        public string ChatMixRatioText => $"{ChatMixGamePercent}/{ChatMixChatPercent}";

        public string ActiveEqPresetId =>
            string.IsNullOrWhiteSpace(_settings?.Dsp?.ActivePresetId) ? "Flat" : _settings!.Dsp.ActivePresetId;

        public string ActiveEqPresetShortLabel => ActiveEqPresetId switch
        {
            "FpsFootsteps" => "FPS",
            "MusicHiFi" => "Hi-Fi",
            "VoiceClarity" => "Voice",
            "BassPunch" => "Bass",
            "NightCinema" => "Night",
            _ => "Flat"
        };

        public string QuickEqButtonLabel => $"EQ · {ActiveEqPresetShortLabel}";

        public bool IsEqActive =>
            (_settings?.Dsp?.EqEnabled ?? false) &&
            !string.Equals(ActiveEqPresetId, "Flat", StringComparison.OrdinalIgnoreCase);

        public bool IsEqPresetFlat => string.Equals(ActiveEqPresetId, "Flat", StringComparison.OrdinalIgnoreCase);
        public bool IsEqPresetFps => string.Equals(ActiveEqPresetId, "FpsFootsteps", StringComparison.OrdinalIgnoreCase);
        public bool IsEqPresetHiFi => string.Equals(ActiveEqPresetId, "MusicHiFi", StringComparison.OrdinalIgnoreCase);
        public bool IsEqPresetVoice => string.Equals(ActiveEqPresetId, "VoiceClarity", StringComparison.OrdinalIgnoreCase);
        public bool IsEqPresetBass => string.Equals(ActiveEqPresetId, "BassPunch", StringComparison.OrdinalIgnoreCase);
        public bool IsEqPresetNight => string.Equals(ActiveEqPresetId, "NightCinema", StringComparison.OrdinalIgnoreCase);

        public bool IsAiMicDenoiseEnabled
        {
            get => _settings?.Dsp?.AiMicDenoiseEnabled ?? false;
            set
            {
                if (_settings?.Dsp != null)
                {
                    if (_settings.Dsp.AiMicDenoiseEnabled == value) return;
                    _settings.Dsp.AiMicDenoiseEnabled = value;
                    SaveSettingsSafe();
                }

                try
                {
                    _dspEngine?.SetAiMicDenoiseEnabled(value);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }

                OnPropertyChanged();
            }
        }

        public bool HasAudioDoctorWarningBadge => HasAudioDoctorIssues;

        public void ToggleGlobalMicMute()
        {
            var mic = ActiveInputDevice;
            if (mic != null)
            {
                ToggleMasterMute(mic.Id);
            }
            else
            {
                try { _deviceService.ToggleDefaultMicMute(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
            RefreshDevices();
            OnPropertyChanged(nameof(IsDefaultMicMuted));
        }

        public void ApplyDspEqPreset(string? presetId)
        {
            if (string.IsNullOrWhiteSpace(presetId)) return;

            var preset = SoundBarDspEngine.ResolvePreset(presetId, _settings?.Dsp?.CustomPresets);
            bool eqEnabled = !string.Equals(preset.Id, "Flat", StringComparison.OrdinalIgnoreCase);

            if (_settings?.Dsp != null)
            {
                _settings.Dsp.ActivePresetId = preset.Id;
                _settings.Dsp.EqEnabled = eqEnabled;
                for (int i = 0; i < 10 && i < preset.BandsDb.Length; i++)
                {
                    if (i < _settings.Dsp.CustomBandsDb.Length)
                    {
                        _settings.Dsp.CustomBandsDb[i] = preset.BandsDb[i];
                    }
                }
                SaveSettingsSafe();
            }

            try
            {
                _dspEngine?.ApplyPresetById(preset.Id, _settings?.Dsp?.CustomPresets);
                string? apoPath = _equalizerApoBridge.DetectInstallPath();
                if (apoPath != null)
                {
                    _equalizerApoBridge.WritePresetFile(Path.Combine(apoPath, "config"), preset, eqEnabled);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            NotifyEqProperties();
        }

        public void ReconnectBluetoothDevice(string? deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return;
            _ = Task.Run(async () =>
            {
                try { await _btConnection.ConnectAsync(deviceId).ConfigureAwait(false); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            });
        }

        /// <summary>Adjusts the active master output volume by deltaPercent (clamped 0..MaxPercent), auto-unmuting when scrolling up.</summary>
        public bool AdjustMasterVolumeDelta(int deltaPercent)
        {
            var dev = ActiveOutputDevice;
            if (dev == null || deltaPercent == 0) return false;

            int current = (int)Math.Round(dev.MasterVolumePercent);
            int max = (int)Math.Round(dev.MaxPercent);
            int next = Math.Clamp(current + deltaPercent, 0, Math.Max(0, max));

            if (deltaPercent > 0 && dev.IsMuted)
            {
                dev.IsMuted = false;
                try { _deviceService.SetMasterMute(dev.Id, false); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }

            if (next == current) return deltaPercent > 0;

            dev.MasterVolumePercent = next;
            SetMasterVolume(dev.Id, (float)Math.Clamp(next / 100.0, 0.0, 1.0));
            return true;
        }

        /// <summary>Adjusts an application session volume by deltaPercent (clamped 0..100), auto-unmuting when scrolling up.</summary>
        public bool AdjustSessionVolumeDelta(string groupKey, int deltaPercent)
        {
            if (string.IsNullOrWhiteSpace(groupKey) || deltaPercent == 0) return false;
            var session = Sessions.FirstOrDefault(s => string.Equals(s.GroupKey, groupKey, StringComparison.OrdinalIgnoreCase));
            if (session == null) return false;

            int current = (int)Math.Round(session.VolumePercent);
            int next = Math.Clamp(current + deltaPercent, 0, 100);

            if (deltaPercent > 0 && session.IsMuted)
            {
                SetSessionMute(groupKey, false);
            }

            if (next == current) return deltaPercent > 0;

            session.VolumePercent = next;
            SetSessionVolume(groupKey, AudioMath.PercentToAmplitude(next));
            return true;
        }

        /// <summary>Adjusts Game/Chat Mix balance by delta (clamped -1.0..1.0).</summary>
        public bool AdjustChatMixDelta(double delta)
        {
            if (!HasChatMix || Math.Abs(delta) < 0.0001) return false;
            float next = (float)Math.Clamp(ChatMixBalance + delta, -1.0, 1.0);
            if (Math.Abs(next - ChatMixBalance) < 0.0001f) return false;
            ChatMixBalance = next;
            OnPropertyChanged(nameof(ChatMixRatioText));
            return true;
        }

        partial void InitializeQuickSettings()
        {
            NavigateToSubPageCommand = new RelayCommand(param =>
            {
                if (param is FlyoutSubPage page)
                {
                    NavigateToSubPage(page);
                }
                else if (param is string name && Enum.TryParse<FlyoutSubPage>(name, ignoreCase: true, out var parsed))
                {
                    NavigateToSubPage(parsed);
                }
            });
            NavigateBackCommand = new RelayCommand(() => NavigateBack());
            ToggleGlobalMicMuteCommand = new RelayCommand(ToggleGlobalMicMute);
            ApplyDspEqPresetCommand = new RelayCommand(param =>
            {
                if (param is string id) ApplyDspEqPreset(id);
            });
            ReconnectBluetoothCommand = new RelayCommand(param =>
            {
                if (param is string id) ReconnectBluetoothDevice(id);
            });
        }

        partial void NotifyQuickSettingsRefreshed()
        {
            OnPropertyChanged(nameof(ActiveOutputDevice));
            OnPropertyChanged(nameof(HasActiveOutputDevice));
            OnPropertyChanged(nameof(ActiveInputDevice));
            OnPropertyChanged(nameof(IsDefaultMicMuted));
            OnPropertyChanged(nameof(ActiveApplicationsHeaderText));
            OnPropertyChanged(nameof(ChatMixRatioText));
            OnPropertyChanged(nameof(HasAudioDoctorWarningBadge));
            NotifyEqProperties();
        }

        private void NotifyEqProperties()
        {
            OnPropertyChanged(nameof(ActiveEqPresetId));
            OnPropertyChanged(nameof(ActiveEqPresetShortLabel));
            OnPropertyChanged(nameof(QuickEqButtonLabel));
            OnPropertyChanged(nameof(IsEqActive));
            OnPropertyChanged(nameof(IsEqPresetFlat));
            OnPropertyChanged(nameof(IsEqPresetFps));
            OnPropertyChanged(nameof(IsEqPresetHiFi));
            OnPropertyChanged(nameof(IsEqPresetVoice));
            OnPropertyChanged(nameof(IsEqPresetBass));
            OnPropertyChanged(nameof(IsEqPresetNight));
            OnPropertyChanged(nameof(IsAiMicDenoiseEnabled));
        }
    }
}
