using System;
using System.Windows;
using System.Windows.Input;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.Ui;
using QuickAudioSwitcher.Localization;
using QuickAudioSwitcher.Services;

namespace QuickAudioSwitcher.ViewModels
{
    public partial class FlyoutViewModel
    {
        private IAmbientSoundscapeService? _ambientSoundscape;
        private IHearingSafetyService? _hearingSafety;
        private EventHandler? _soundscapeStateChangedHandler;
        private EventHandler? _soundscapeTimerTickHandler;
        private EventHandler? _soundscapeTimerFinishedHandler;
        private EventHandler<int>? _hearingVolumeClampedHandler;
        private int _selectedTimerMinutes = 25;

        public event Action<bool>? MiniNowPlayingPillToggled;
        public event Action<bool>? EdgeVisualizerToggled;

        public ICommand? StartOrStopFocusTimerCommand { get; private set; }
        public ICommand? SetTimerPresetCommand { get; private set; }

        public bool HasSoundscapeStudioAccess =>
            _licenseService == null || _licenseService.HasFeatureAccess(ProFeature.SoundscapeStudio);

        public bool HasDeskVisualsAccess =>
            _licenseService == null || _licenseService.HasFeatureAccess(ProFeature.DeskVisuals);

        public bool ShowProLockOnStudioLayers => !HasSoundscapeStudioAccess;
        public bool ShowProLockOnDeskVisuals => !HasDeskVisualsAccess;

        public bool IsSoundscapeEnabled
        {
            get => _ambientSoundscape?.IsEnabled ?? _settings?.Soundscape?.Enabled ?? false;
            set
            {
                if (_disposed) return;
                if (_settings?.Soundscape != null)
                {
                    _settings.Soundscape.Enabled = value;
                    SaveSettingsSafe();
                }

                try { _ambientSoundscape?.SetEnabled(value); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

                UiMotionHelper.PlayUiSound(value ? UiSound.On : UiSound.Off, _settings);
                OnPropertyChanged();
            }
        }

        public double SoundscapeMasterVolumePercent
        {
            get => Math.Round((_ambientSoundscape?.MasterVolume ?? _settings?.Soundscape?.MasterVolume ?? 0.65) * 100.0);
            set
            {
                if (_disposed) return;
                double clamped01 = Math.Clamp(value / 100.0, 0.0, 1.0);
                if (_settings?.Soundscape != null)
                {
                    _settings.Soundscape.MasterVolume = clamped01;
                    SaveSettingsSafe();
                }

                try { _ambientSoundscape?.SetMasterVolume(clamped01); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

                OnPropertyChanged();
                OnPropertyChanged(nameof(SoundscapeMasterVolumeText));
            }
        }

        public string SoundscapeMasterVolumeText => $"{(int)SoundscapeMasterVolumePercent}%";

        // ── Free DSP Layers (Rain, Brown Noise) ───────────────────────────────
        public double SoundscapeRainPercent
        {
            get => GetChannelPercent(SoundscapeChannel.Rain, _settings?.Soundscape?.RainVolume ?? 0.0);
            set => SetChannelPercent(SoundscapeChannel.Rain, value, isPro: false);
        }

        public double SoundscapeBrownPercent
        {
            get => GetChannelPercent(SoundscapeChannel.Brown, _settings?.Soundscape?.BrownVolume ?? 0.0);
            set => SetChannelPercent(SoundscapeChannel.Brown, value, isPro: false);
        }

        // ── Pro DSP Layers (Pink, Warm Wind, Cafe, Gamma 40Hz) ────────────────
        public double SoundscapePinkPercent
        {
            get => GetChannelPercent(SoundscapeChannel.Pink, _settings?.Soundscape?.PinkVolume ?? 0.0);
            set => SetChannelPercent(SoundscapeChannel.Pink, value, isPro: true);
        }

        public double SoundscapeWarmWindPercent
        {
            get => GetChannelPercent(SoundscapeChannel.WarmWind, _settings?.Soundscape?.WarmWindVolume ?? 0.0);
            set => SetChannelPercent(SoundscapeChannel.WarmWind, value, isPro: true);
        }

        public double SoundscapeCafePercent
        {
            get => GetChannelPercent(SoundscapeChannel.Cafe, _settings?.Soundscape?.CafeVolume ?? 0.0);
            set => SetChannelPercent(SoundscapeChannel.Cafe, value, isPro: true);
        }

        public double SoundscapeGamma40HzPercent
        {
            get => GetChannelPercent(SoundscapeChannel.Gamma40Hz, _settings?.Soundscape?.Gamma40HzVolume ?? 0.0);
            set => SetChannelPercent(SoundscapeChannel.Gamma40Hz, value, isPro: true);
        }

        public bool IsSoundscapeOscillationEnabled
        {
            get => _ambientSoundscape?.EnableOscillation ?? _settings?.Soundscape?.EnableOscillation ?? false;
            set
            {
                if (_disposed) return;
                if (value && !EnsureFlyoutProFeature(ProFeature.SoundscapeStudio, "Focus_Oscillation"))
                {
                    OnPropertyChanged();
                    return;
                }

                if (_settings?.Soundscape != null)
                {
                    _settings.Soundscape.EnableOscillation = value;
                    SaveSettingsSafe();
                }

                try { _ambientSoundscape?.SetOscillation(value); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

                UiMotionHelper.PlayUiSound(value ? UiSound.On : UiSound.Off, _settings);
                OnPropertyChanged();
            }
        }

        public string FocusTaskHeadline
        {
            get => _settings?.Soundscape?.TaskHeadline ?? "";
            set
            {
                if (_disposed) return;
                string next = value ?? "";
                if (_settings?.Soundscape != null)
                {
                    if (string.Equals(_settings.Soundscape.TaskHeadline, next, StringComparison.Ordinal))
                        return;
                    _settings.Soundscape.TaskHeadline = next;
                    SaveSettingsSafe();
                }
                OnPropertyChanged();
            }
        }

        // ── Sleep / Pomodoro Countdown Timer (15 / 25 / 45 / 60 min) ──────────
        public int SelectedTimerMinutes
        {
            get => _selectedTimerMinutes;
            set
            {
                int clamped = value is 15 or 25 or 45 or 60 ? value : Math.Clamp(value, 1, 240);
                if (SetProperty(ref _selectedTimerMinutes, clamped))
                {
                    if (_settings?.SleepTimer != null)
                    {
                        _settings.SleepTimer.DurationMinutes = clamped;
                        SaveSettingsSafe();
                    }
                    OnPropertyChanged(nameof(IsTimerPreset15));
                    OnPropertyChanged(nameof(IsTimerPreset25));
                    OnPropertyChanged(nameof(IsTimerPreset45));
                    OnPropertyChanged(nameof(IsTimerPreset60));
                    OnPropertyChanged(nameof(FocusTimerRemainingText));
                    UiMotionHelper.PlayUiSound(UiSound.Tap, _settings);
                }
            }
        }

        public bool IsTimerPreset15 => _selectedTimerMinutes == 15;
        public bool IsTimerPreset25 => _selectedTimerMinutes == 25;
        public bool IsTimerPreset45 => _selectedTimerMinutes == 45;
        public bool IsTimerPreset60 => _selectedTimerMinutes == 60;

        public bool IsFocusTimerRunning => _ambientSoundscape?.IsTimerRunning == true;

        public string FocusTimerRemainingText
        {
            get
            {
                TimeSpan remaining = IsFocusTimerRunning
                    ? (_ambientSoundscape?.Remaining ?? TimeSpan.Zero)
                    : TimeSpan.FromMinutes(_selectedTimerMinutes);
                if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
                string formatted = remaining.TotalHours >= 1
                    ? remaining.ToString(@"h\:mm\:ss")
                    : remaining.ToString(@"mm\:ss");
                return IsFocusTimerRunning
                    ? Loc.Format("Focus_TimerRemaining", formatted)
                    : formatted;
            }
        }

        public string FocusTimerButtonText => Loc.Get(IsFocusTimerRunning ? "Focus_TimerStop" : "Focus_TimerStart");

        public void ToggleFocusTimer()
        {
            if (_disposed) return;
            if (IsFocusTimerRunning)
            {
                try { _ambientSoundscape?.CancelTimer(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                UiMotionHelper.PlayUiSound(UiSound.Off, _settings);
            }
            else
            {
                try { _ambientSoundscape?.StartTimer(_selectedTimerMinutes); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                UiMotionHelper.PlayUiSound(UiSound.On, _settings);
            }
            NotifyTimerProperties();
        }

        // ── Desk Visuals Pro Toggles (Mini Player & Edge Visualizer) ──────────
        public bool IsMiniNowPlayingPillEnabled
        {
            get => _settings?.DeskVisuals?.EnableMiniNowPlayingPill == true;
            set
            {
                if (_disposed) return;
                if (value && !EnsureFlyoutProFeature(ProFeature.DeskVisuals, "Focus_MiniPlayerToggle"))
                {
                    OnPropertyChanged();
                    return;
                }

                if (_settings?.DeskVisuals != null)
                {
                    if (_settings.DeskVisuals.EnableMiniNowPlayingPill == value) return;
                    _settings.DeskVisuals.EnableMiniNowPlayingPill = value;
                    SaveSettingsSafe();
                }

                UiMotionHelper.PlayUiSound(value ? UiSound.On : UiSound.Off, _settings);
                OnPropertyChanged();
                MiniNowPlayingPillToggled?.Invoke(value);
            }
        }

        public bool IsEdgeVisualizerEnabled
        {
            get => _settings?.DeskVisuals?.EnableEdgeVisualizer == true;
            set
            {
                if (_disposed) return;
                if (value && !EnsureFlyoutProFeature(ProFeature.DeskVisuals, "Focus_EdgeVisualizerToggle"))
                {
                    OnPropertyChanged();
                    return;
                }

                if (_settings?.DeskVisuals != null)
                {
                    if (_settings.DeskVisuals.EnableEdgeVisualizer == value) return;
                    _settings.DeskVisuals.EnableEdgeVisualizer = value;
                    SaveSettingsSafe();
                }

                UiMotionHelper.PlayUiSound(value ? UiSound.On : UiSound.Off, _settings);
                OnPropertyChanged();
                EdgeVisualizerToggled?.Invoke(value);
            }
        }

        // ── Hearing Safety Max Volume Cap Badge ───────────────────────────────
        public bool IsHearingCapEnabled =>
            _hearingSafety?.IsMaxVolumeCapEnabled ?? _settings?.HearingSafety?.EnableMaxVolumeCap ?? false;

        public int HearingCapPercent =>
            _hearingSafety?.MaxVolumeCapPercent ?? _settings?.HearingSafety?.MaxVolumeCapPercent ?? 85;

        public bool HasHearingCapBadge => IsHearingCapEnabled;

        public string HearingCapBadgeText => Loc.Format("Focus_HearingCapBadge", HearingCapPercent);

        public void AttachFocusServices(
            IAmbientSoundscapeService? soundscape,
            IHearingSafetyService? hearingSafety = null)
        {
            DetachFocusHandlers();

            _ambientSoundscape = soundscape;
            _hearingSafety = hearingSafety;

            if (_ambientSoundscape != null && !_disposed)
            {
                _soundscapeStateChangedHandler = (_, _) => _dispatcher(NotifySoundscapeProperties);
                _soundscapeTimerTickHandler = (_, _) => _dispatcher(NotifyTimerProperties);
                _soundscapeTimerFinishedHandler = (_, _) => _dispatcher(() =>
                {
                    UiMotionHelper.PlayUiSound(UiSound.TimerDone, _settings);
                    NotifyTimerProperties();
                });

                _ambientSoundscape.StateChanged += _soundscapeStateChangedHandler;
                _ambientSoundscape.TimerTick += _soundscapeTimerTickHandler;
                _ambientSoundscape.TimerFinished += _soundscapeTimerFinishedHandler;
            }

            if (_hearingSafety != null && !_disposed)
            {
                _hearingVolumeClampedHandler = (_, _) => _dispatcher(NotifyHearingCapProperties);
                _hearingSafety.VolumeClamped += _hearingVolumeClampedHandler;
            }

            NotifySoundscapeProperties();
            NotifyTimerProperties();
            NotifyHearingCapProperties();
        }

        private double GetChannelPercent(SoundscapeChannel channel, double fallback)
        {
            double val = _ambientSoundscape?.GetChannelVolume(channel) ?? fallback;
            return Math.Round(Math.Clamp(val, 0.0, 1.0) * 100.0);
        }

        private void SetChannelPercent(SoundscapeChannel channel, double percent, bool isPro)
        {
            if (_disposed) return;
            double clamped01 = Math.Clamp(percent / 100.0, 0.0, 1.0);

            if (isPro && clamped01 > 0.001 && !EnsureFlyoutProFeature(ProFeature.SoundscapeStudio, "Focus_SoundscapesTitle"))
            {
                NotifySoundscapeChannelProperty(channel);
                return;
            }

            if (_settings?.Soundscape != null)
            {
                switch (channel)
                {
                    case SoundscapeChannel.Rain: _settings.Soundscape.RainVolume = clamped01; break;
                    case SoundscapeChannel.Brown: _settings.Soundscape.BrownVolume = clamped01; break;
                    case SoundscapeChannel.Pink: _settings.Soundscape.PinkVolume = clamped01; break;
                    case SoundscapeChannel.WarmWind: _settings.Soundscape.WarmWindVolume = clamped01; break;
                    case SoundscapeChannel.Cafe: _settings.Soundscape.CafeVolume = clamped01; break;
                    case SoundscapeChannel.Gamma40Hz: _settings.Soundscape.Gamma40HzVolume = clamped01; break;
                }
                SaveSettingsSafe();
            }

            try { _ambientSoundscape?.SetChannelVolume(channel, clamped01); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            NotifySoundscapeChannelProperty(channel);
        }

        private void NotifySoundscapeChannelProperty(SoundscapeChannel channel)
        {
            switch (channel)
            {
                case SoundscapeChannel.Rain: OnPropertyChanged(nameof(SoundscapeRainPercent)); break;
                case SoundscapeChannel.Brown: OnPropertyChanged(nameof(SoundscapeBrownPercent)); break;
                case SoundscapeChannel.Pink: OnPropertyChanged(nameof(SoundscapePinkPercent)); break;
                case SoundscapeChannel.WarmWind: OnPropertyChanged(nameof(SoundscapeWarmWindPercent)); break;
                case SoundscapeChannel.Cafe: OnPropertyChanged(nameof(SoundscapeCafePercent)); break;
                case SoundscapeChannel.Gamma40Hz: OnPropertyChanged(nameof(SoundscapeGamma40HzPercent)); break;
            }
        }

        private void NotifySoundscapeProperties()
        {
            OnPropertyChanged(nameof(IsSoundscapeEnabled));
            OnPropertyChanged(nameof(SoundscapeMasterVolumePercent));
            OnPropertyChanged(nameof(SoundscapeMasterVolumeText));
            OnPropertyChanged(nameof(SoundscapeRainPercent));
            OnPropertyChanged(nameof(SoundscapeBrownPercent));
            OnPropertyChanged(nameof(SoundscapePinkPercent));
            OnPropertyChanged(nameof(SoundscapeWarmWindPercent));
            OnPropertyChanged(nameof(SoundscapeCafePercent));
            OnPropertyChanged(nameof(SoundscapeGamma40HzPercent));
            OnPropertyChanged(nameof(IsSoundscapeOscillationEnabled));
            OnPropertyChanged(nameof(FocusTaskHeadline));
        }

        private void NotifyTimerProperties()
        {
            OnPropertyChanged(nameof(SelectedTimerMinutes));
            OnPropertyChanged(nameof(IsTimerPreset15));
            OnPropertyChanged(nameof(IsTimerPreset25));
            OnPropertyChanged(nameof(IsTimerPreset45));
            OnPropertyChanged(nameof(IsTimerPreset60));
            OnPropertyChanged(nameof(IsFocusTimerRunning));
            OnPropertyChanged(nameof(FocusTimerRemainingText));
            OnPropertyChanged(nameof(FocusTimerButtonText));
        }

        private void NotifyHearingCapProperties()
        {
            OnPropertyChanged(nameof(IsHearingCapEnabled));
            OnPropertyChanged(nameof(HearingCapPercent));
            OnPropertyChanged(nameof(HasHearingCapBadge));
            OnPropertyChanged(nameof(HearingCapBadgeText));
        }

        private void SaveSettingsSafe()
        {
            try { SaveSettingsCallback?.Invoke(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private void DetachFocusHandlers()
        {
            if (_ambientSoundscape != null)
            {
                if (_soundscapeStateChangedHandler != null)
                    _ambientSoundscape.StateChanged -= _soundscapeStateChangedHandler;
                if (_soundscapeTimerTickHandler != null)
                    _ambientSoundscape.TimerTick -= _soundscapeTimerTickHandler;
                if (_soundscapeTimerFinishedHandler != null)
                    _ambientSoundscape.TimerFinished -= _soundscapeTimerFinishedHandler;
            }
            if (_hearingSafety != null && _hearingVolumeClampedHandler != null)
            {
                _hearingSafety.VolumeClamped -= _hearingVolumeClampedHandler;
            }
            _soundscapeStateChangedHandler = null;
            _soundscapeTimerTickHandler = null;
            _soundscapeTimerFinishedHandler = null;
            _hearingVolumeClampedHandler = null;
        }

        partial void InitializeFocusAndScenes()
        {
            StartOrStopFocusTimerCommand = new RelayCommand(ToggleFocusTimer);
            SetTimerPresetCommand = new RelayCommand(param =>
            {
                if (param is int mins)
                {
                    SelectedTimerMinutes = mins;
                }
                else if (param is string s && int.TryParse(s, out int parsed))
                {
                    SelectedTimerMinutes = parsed;
                }
            });

            if (_settings?.SleepTimer != null && _settings.SleepTimer.DurationMinutes > 0)
            {
                _selectedTimerMinutes = _settings.SleepTimer.DurationMinutes;
            }

            InitializeScenesCommands();

            var app = Application.Current as App;
            AttachFocusServices(app?.AmbientSoundscape, app?.HearingSafety);
            AttachSoundboardService(app?.Soundboard);
        }

        partial void RefreshFocusAndScenes()
        {
            NotifySoundscapeProperties();
            NotifyTimerProperties();
            NotifyHearingCapProperties();
            OnPropertyChanged(nameof(IsMiniNowPlayingPillEnabled));
            OnPropertyChanged(nameof(IsEdgeVisualizerEnabled));
            RefreshScenesAndSoundboard();
        }

        partial void NotifyFocusAndScenesLocalizationChanged()
        {
            NotifyTimerProperties();
            NotifyHearingCapProperties();
            NotifyScenesLocalizationChanged();
        }

        partial void NotifyFocusAndScenesLicenseChanged()
        {
            OnPropertyChanged(nameof(HasSoundscapeStudioAccess));
            OnPropertyChanged(nameof(HasDeskVisualsAccess));
            OnPropertyChanged(nameof(ShowProLockOnStudioLayers));
            OnPropertyChanged(nameof(ShowProLockOnDeskVisuals));
            NotifyScenesLicenseChanged();
        }

        partial void DisposeFocusAndScenes()
        {
            DetachFocusHandlers();
            DetachSoundboardHandlers();
        }
    }
}
