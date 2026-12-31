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
    public class GeneralTabViewModel : ViewModelBase
    {
        private readonly AppSettings _settings;
        private readonly IStartupService _startupService;
        private readonly Action _onChangedCallback;
        private readonly Action<string>? _showStatus;

        private bool _startWithWindows;
        private bool _startMinimized;
        private string _theme;
        private string _liquidGlassStyle = "Clear";
        private string _language = Loc.English;
        private string _osdPosition = "TopCenter";
        private bool _osdEnabled;
        private int _osdDurationMs;
        private bool _autoCheckUpdates;
        private int _volumeStepPercent;
        private bool _suppressAltMenu;
        private bool _enableDynamicTrayIcon;
        private bool _showMicMuteBadgeOnTray;
        private bool _enableFluentAudioGlow;
        private bool _pauseGlowOnBatterySaver;

        public IReadOnlyList<string> AvailableThemes { get; } = ["System", "Dark", "Light"];
        public IReadOnlyList<string> AvailableLiquidGlassStyles { get; } = ["Clear", "Tinted"];
        public IReadOnlyList<string> AvailableLanguages { get; } = [Loc.English, Loc.Vietnamese, Loc.German, Loc.PortugueseBrazil, Loc.System];
        public IReadOnlyList<string> AvailableOsdPositions { get; } = ["TopCenter", "TopLeft", "TopRight", "BottomCenter", "BottomRight"];
        public IReadOnlyList<int> AvailableHours { get; } = Enumerable.Range(0, 24).ToList();

        private bool _updatingStartupAsync;
        private string? _startupHintMessage;
        public string? StartupHintMessage
        {
            get => _startupHintMessage;
            private set
            {
                if (SetProperty(ref _startupHintMessage, value))
                {
                    OnPropertyChanged(nameof(HasStartupHint));
                }
            }
        }
        public bool HasStartupHint => !string.IsNullOrWhiteSpace(StartupHintMessage);
        public ICommand OpenWindowsStartupCommand { get; }

        public bool StartWithWindows
        {
            get => _startWithWindows;
            set
            {
                if (SetProperty(ref _startWithWindows, value) && !_updatingStartupAsync)
                {
                    _ = ApplyStartWithWindowsAsync(value);
                }
            }
        }

        public async Task RefreshStartupStateFromSystemAsync()
        {
            try
            {
                var state = await _startupService.GetStateAsync().ConfigureAwait(false);
                bool enabled = state is StartupActivationState.Enabled or StartupActivationState.EnabledByPolicy;
                string? hint = state switch
                {
                    StartupActivationState.DisabledByUser => Loc.Get("Startup_DisabledByUserHint"),
                    StartupActivationState.DisabledByPolicy => Loc.Get("Startup_DisabledByPolicyHint"),
                    _ => null
                };

                void Apply()
                {
                    _updatingStartupAsync = true;
                    try
                    {
                        _startWithWindows = enabled;
                        StartupHintMessage = hint;
                        OnPropertyChanged(nameof(StartWithWindows));
                    }
                    finally
                    {
                        _updatingStartupAsync = false;
                    }
                }

                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher != null && !dispatcher.CheckAccess())
                {
                    await dispatcher.InvokeAsync(Apply);
                }
                else
                {
                    Apply();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private async Task ApplyStartWithWindowsAsync(bool enable)
        {
            _updatingStartupAsync = true;
            try
            {
                if (enable)
                {
                    var state = await _startupService.RequestEnableAsync();
                    if (state is StartupActivationState.DisabledByUser or StartupActivationState.DisabledByPolicy)
                    {
                        _startWithWindows = false;
                        OnPropertyChanged(nameof(StartWithWindows));
                        _settings.General.StartWithWindows = false;
                        StartupHintMessage = Loc.Get(state == StartupActivationState.DisabledByUser
                            ? "Startup_DisabledByUserHint"
                            : "Startup_DisabledByPolicyHint");
                        _onChangedCallback();
                        return;
                    }
                    StartupHintMessage = null;
                    _settings.General.StartWithWindows = true;
                    _showStatus?.Invoke(Loc.Get("SettingsVm_StartupOn"));
                }
                else
                {
                    await _startupService.DisableAsync();
                    StartupHintMessage = null;
                    _settings.General.StartWithWindows = false;
                    _showStatus?.Invoke(Loc.Get("SettingsVm_StartupOff"));
                }
                _onChangedCallback();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
            finally
            {
                _updatingStartupAsync = false;
            }
        }

        public bool StartMinimized
        {
            get => _startMinimized;
            set
            {
                if (SetProperty(ref _startMinimized, value))
                {
                    _settings.General.StartMinimized = value;
                    _showStatus?.Invoke(value
                        ? Loc.Get("SettingsVm_MinimizedOn")
                        : Loc.Get("SettingsVm_MinimizedOff"));
                    _onChangedCallback();
                }
            }
        }

        public string Theme
        {
            get => _theme;
            set
            {
                if (SetProperty(ref _theme, value))
                {
                    _settings.General.Theme = value;
                    QuickAudioSwitcher.Services.ThemeManager.ApplyTheme(value);
                    string name = value switch
                    {
                        "Light" => Loc.Get("SettingsVm_ThemeLight"),
                        "Dark" => Loc.Get("SettingsVm_ThemeDark"),
                        _ => Loc.Get("SettingsVm_ThemeSystem")
                    };
                    _showStatus?.Invoke(Loc.Format("SettingsVm_ThemeApplied", name));
                    _onChangedCallback();
                }
            }
        }

        public string LiquidGlassStyle
        {
            get => _liquidGlassStyle;
            set
            {
                string normalized = string.Equals(value, "Tinted", StringComparison.OrdinalIgnoreCase)
                    ? "Tinted"
                    : "Clear";
                if (SetProperty(ref _liquidGlassStyle, normalized))
                {
                    _settings.General.LiquidGlassStyle = normalized;
                    QuickAudioSwitcher.Services.ThemeManager.ApplyLiquidGlassStyle(normalized);
                    string name = normalized == "Tinted"
                        ? Loc.Get("Settings_LiquidGlassTinted")
                        : Loc.Get("Settings_LiquidGlassClear");
                    _showStatus?.Invoke(Loc.Format("SettingsVm_ThemeApplied", name));
                    _onChangedCallback();
                }
            }
        }

        public string Language
        {
            get => _language;
            set
            {
                if (SetProperty(ref _language, value))
                {
                    _settings.General.Language = value;
                    var app = Application.Current;
                    if (app?.Dispatcher != null)
                    {
                        app.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            Loc.Instance.SetLanguage(value);
                            string langName = value switch
                            {
                                Loc.English => Loc.Get("Lang_English"),
                                Loc.Vietnamese => Loc.Get("Lang_Vietnamese"),
                                Loc.German => Loc.Get("Lang_German"),
                                Loc.PortugueseBrazil => Loc.Get("Lang_PortugueseBr"),
                                _ => Loc.Get("Lang_System"),
                            };
                            _showStatus?.Invoke(Loc.Format("SettingsVm_LanguageApplied", langName));
                        }), System.Windows.Threading.DispatcherPriority.Background);
                    }
                    else
                    {
                        Loc.Instance.SetLanguage(value);
                        string langName = value switch
                        {
                            Loc.English => Loc.Get("Lang_English"),
                            Loc.Vietnamese => Loc.Get("Lang_Vietnamese"),
                            Loc.German => Loc.Get("Lang_German"),
                            Loc.PortugueseBrazil => Loc.Get("Lang_PortugueseBr"),
                            _ => Loc.Get("Lang_System"),
                        };
                        _showStatus?.Invoke(Loc.Format("SettingsVm_LanguageApplied", langName));
                    }
                    _onChangedCallback();
                }
            }
        }

        public string OsdPosition
        {
            get => _osdPosition;
            set
            {
                if (SetProperty(ref _osdPosition, value))
                {
                    _settings.Osd.Position = value;
                    string name = value switch
                    {
                        "TopLeft" => Loc.Get("SettingsVm_OsdTopLeft"),
                        "TopRight" => Loc.Get("SettingsVm_OsdTopRight"),
                        "BottomCenter" => Loc.Get("SettingsVm_OsdBottomCenter"),
                        "BottomRight" => Loc.Get("SettingsVm_OsdBottomRight"),
                        _ => Loc.Get("SettingsVm_OsdTopCenter")
                    };
                    _showStatus?.Invoke(Loc.Format("SettingsVm_OsdPositionApplied", name));
                    _onChangedCallback();
                }
            }
        }

        public bool OsdEnabled
        {
            get => _osdEnabled;
            set
            {
                if (SetProperty(ref _osdEnabled, value))
                {
                    _settings.Osd.Enabled = value;
                    _showStatus?.Invoke(Loc.Get(value ? "SettingsVm_OsdOn" : "SettingsVm_OsdOff"));
                    _onChangedCallback();
                }
            }
        }

        public int OsdDurationMs
        {
            get => _osdDurationMs;
            set
            {
                int clamped = Math.Clamp(value, 500, 5000);
                if (SetProperty(ref _osdDurationMs, clamped))
                {
                    _settings.Osd.DurationMs = clamped;
                    OnPropertyChanged(nameof(OsdDurationText));
                    _onChangedCallback();
                }
            }
        }

        public string OsdDurationText => $"{OsdDurationMs} ms";

        public bool AutoCheckUpdates
        {
            get => _autoCheckUpdates;
            set
            {
                if (SetProperty(ref _autoCheckUpdates, value))
                {
                    _settings.General.AutoCheckUpdates = value;
                    _showStatus?.Invoke(value
                        ? Loc.Get("SettingsVm_UpdatesOn")
                        : Loc.Get("SettingsVm_UpdatesOff"));
                    _onChangedCallback();
                }
            }
        }

        public int VolumeStepPercent
        {
            get => _volumeStepPercent;
            set
            {
                int clamped = Math.Clamp(value, 1, 10);
                if (SetProperty(ref _volumeStepPercent, clamped))
                {
                    _settings.General.VolumeStepPercent = clamped;
                    OnPropertyChanged(nameof(VolumeStepText));
                    _onChangedCallback();
                }
            }
        }

        public string VolumeStepText => $"{VolumeStepPercent}%";

        public bool SuppressAltMenu
        {
            get => _suppressAltMenu;
            set
            {
                if (SetProperty(ref _suppressAltMenu, value))
                {
                    _settings.Hotkeys.FocusedAppVolumeScroll.SuppressAltMenuBar = value;
                    _onChangedCallback();
                }
            }
        }

        public bool EnableDynamicTrayIcon
        {
            get => _enableDynamicTrayIcon;
            set
            {
                if (SetProperty(ref _enableDynamicTrayIcon, value))
                {
                    _settings.General.EnableDynamicTrayIcon = value;
                    _onChangedCallback();
                }
            }
        }

        public bool ShowMicMuteBadgeOnTray
        {
            get => _showMicMuteBadgeOnTray;
            set
            {
                if (SetProperty(ref _showMicMuteBadgeOnTray, value))
                {
                    _settings.General.ShowMicMuteBadgeOnTray = value;
                    _onChangedCallback();
                }
            }
        }

        public bool EnableFluentAudioGlow
        {
            get => _enableFluentAudioGlow;
            set
            {
                if (SetProperty(ref _enableFluentAudioGlow, value))
                {
                    _settings.General.EnableFluentAudioGlow = value;
                    _onChangedCallback();
                }
            }
        }

        public bool PauseGlowOnBatterySaver
        {
            get => _pauseGlowOnBatterySaver;
            set
            {
                if (SetProperty(ref _pauseGlowOnBatterySaver, value))
                {
                    _settings.General.PauseGlowOnBatterySaver = value;
                    _onChangedCallback();
                }
            }
        }

        private bool _isFlyoutCompactMode;
        public bool IsFlyoutCompactMode
        {
            get => _isFlyoutCompactMode;
            set
            {
                if (SetProperty(ref _isFlyoutCompactMode, value))
                {
                    _settings.General.IsFlyoutCompactMode = value;
                    _onChangedCallback();
                }
            }
        }

        private bool _enableSpatialAudioToggle;
        public bool EnableSpatialAudioToggle
        {
            get => _enableSpatialAudioToggle;
            set
            {
                if (SetProperty(ref _enableSpatialAudioToggle, value))
                {
                    _settings.General.EnableSpatialAudioToggle = value;
                    _onChangedCallback();
                }
            }
        }

        private bool _nightModeEnabled;
        public bool NightModeEnabled
        {
            get => _nightModeEnabled;
            set
            {
                if (SetProperty(ref _nightModeEnabled, value))
                {
                    _settings.General.NightMode.Enabled = value;
                    _onChangedCallback();
                }
            }
        }

        private int _nightModeStartHour;
        public int NightModeStartHour
        {
            get => _nightModeStartHour;
            set
            {
                int clamped = Math.Clamp(value, 0, 23);
                if (SetProperty(ref _nightModeStartHour, clamped))
                {
                    _settings.General.NightMode.StartHour = clamped;
                    OnPropertyChanged(nameof(NightModeHoursText));
                    _onChangedCallback();
                }
            }
        }

        private int _nightModeEndHour;
        public int NightModeEndHour
        {
            get => _nightModeEndHour;
            set
            {
                int clamped = Math.Clamp(value, 0, 23);
                if (SetProperty(ref _nightModeEndHour, clamped))
                {
                    _settings.General.NightMode.EndHour = clamped;
                    OnPropertyChanged(nameof(NightModeHoursText));
                    _onChangedCallback();
                }
            }
        }

        private int _nightModeMaxVolumePercent;
        public int NightModeMaxVolumePercent
        {
            get => _nightModeMaxVolumePercent;
            set
            {
                int clamped = Math.Clamp(value, 5, 100);
                if (SetProperty(ref _nightModeMaxVolumePercent, clamped))
                {
                    _settings.General.NightMode.NightMaxVolumePercent = clamped;
                    OnPropertyChanged(nameof(NightModeMaxVolumeText));
                    _onChangedCallback();
                }
            }
        }

        public string NightModeMaxVolumeText => $"{NightModeMaxVolumePercent}%";
        public string NightModeHoursText => Loc.Format("SettingsVm_NightHours", NightModeStartHour, NightModeEndHour);

        // F-1: Safe Volume Cap settings
        private bool _safeVolumeEnabled;
        public bool SafeVolumeEnabled
        {
            get => _safeVolumeEnabled;
            set
            {
                if (SetProperty(ref _safeVolumeEnabled, value))
                {
                    (_settings.SafeVolume ??= new SafeVolumeSettings()).Enabled = value;
                    _onChangedCallback();
                }
            }
        }

        private int _safeVolumeCapPercent = 35;
        public int SafeVolumeCapPercent
        {
            get => _safeVolumeCapPercent;
            set
            {
                int clamped = Math.Clamp(value, 10, 80);
                if (SetProperty(ref _safeVolumeCapPercent, clamped))
                {
                    (_settings.SafeVolume ??= new SafeVolumeSettings()).CapPercent = clamped;
                    OnPropertyChanged(nameof(SafeVolumeCapText));
                    _onChangedCallback();
                }
            }
        }

        public string SafeVolumeCapText => $"{SafeVolumeCapPercent}%";

        private bool _safeVolumeNightModeEnabled;
        public bool SafeVolumeNightModeEnabled
        {
            get => _safeVolumeNightModeEnabled;
            set
            {
                if (SetProperty(ref _safeVolumeNightModeEnabled, value))
                {
                    (_settings.SafeVolume ??= new SafeVolumeSettings()).NightModeEnabled = value;
                    _onChangedCallback();
                }
            }
        }

        // F-3: Always show audio format badge (Pro)
        private bool _alwaysShowAudioFormat;
        public bool AlwaysShowAudioFormat
        {
            get => _alwaysShowAudioFormat;
            set
            {
                if (SetProperty(ref _alwaysShowAudioFormat, value))
                {
                    _settings.General.AlwaysShowAudioFormat = value;
                    _onChangedCallback();
                }
            }
        }

        private bool _presentationPrivacyEnabled;
        public bool PresentationPrivacyEnabled
        {
            get => _presentationPrivacyEnabled;
            set
            {
                if (SetProperty(ref _presentationPrivacyEnabled, value))
                {
                    _settings.General.PresentationPrivacyMode = value ? "NeutralPill" : "Off";
                    _onChangedCallback();
                }
            }
        }

        private bool _trayScrollVolumeEnabled;
        public bool TrayScrollVolumeEnabled
        {
            get => _trayScrollVolumeEnabled;
            set
            {
                if (SetProperty(ref _trayScrollVolumeEnabled, value))
                {
                    _settings.General.TrayScrollVolumeEnabled = value;
                    _onChangedCallback();
                }
            }
        }

        private bool _playDeviceSwitchChime;
        public bool PlayDeviceSwitchChime
        {
            get => _playDeviceSwitchChime;
            set
            {
                if (SetProperty(ref _playDeviceSwitchChime, value))
                {
                    _settings.General.PlayDeviceSwitchChime = value;
                    _onChangedCallback();
                }
            }
        }

        private bool _persistentMicMuteBanner;
        public bool PersistentMicMuteBanner
        {
            get => _persistentMicMuteBanner;
            set
            {
                if (SetProperty(ref _persistentMicMuteBanner, value))
                {
                    _settings.General.PersistentMicMuteBanner = value;
                    _onChangedCallback();
                }
            }
        }

        private bool _showAlbumArtVisualizer = true;
        public bool ShowAlbumArtVisualizer
        {
            get => _showAlbumArtVisualizer;
            set
            {
                if (SetProperty(ref _showAlbumArtVisualizer, value))
                {
                    (_settings.SoundLab ??= new SoundLabSettings()).ShowAlbumArtVisualizer = value;
                    _onChangedCallback();
                }
            }
        }

        private bool _enableUiSounds = true;
        public bool EnableUiSounds
        {
            get => _enableUiSounds;
            set
            {
                if (SetProperty(ref _enableUiSounds, value))
                {
                    _settings.General.EnableUiSounds = value;
                    _onChangedCallback();
                }
            }
        }

        public ObservableCollection<string> HiddenMixerApps { get; } = [];
        public bool HasHiddenMixerApps => HiddenMixerApps.Count > 0;
        public string HiddenMixerAppsCountText => Loc.Format("Settings_HiddenMixerAppsCountFormat", HiddenMixerApps.Count);
        public ICommand UnhideMixerAppCommand { get; }
        public ICommand UnhideAllMixerAppsCommand { get; }

        public void UnhideMixerApp(string? processKey)
        {
            if (string.IsNullOrWhiteSpace(processKey)) return;
            var match = HiddenMixerApps.FirstOrDefault(x => string.Equals(x, processKey, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                HiddenMixerApps.Remove(match);
            }
            _settings.General.HiddenMixerApps?.RemoveAll(x => string.Equals(x, processKey, StringComparison.OrdinalIgnoreCase));
            OnPropertyChanged(nameof(HasHiddenMixerApps));
            OnPropertyChanged(nameof(HiddenMixerAppsCountText));
            _onChangedCallback();
        }

        public void UnhideAllMixerApps()
        {
            if (HiddenMixerApps.Count == 0 && (_settings.General.HiddenMixerApps == null || _settings.General.HiddenMixerApps.Count == 0))
            {
                return;
            }
            HiddenMixerApps.Clear();
            _settings.General.HiddenMixerApps?.Clear();
            OnPropertyChanged(nameof(HasHiddenMixerApps));
            OnPropertyChanged(nameof(HiddenMixerAppsCountText));
            _onChangedCallback();
        }

        public GeneralTabViewModel(AppSettings settings, IStartupService startupService, Action onChangedCallback, Action<string>? showStatus = null)
        {
            _settings = settings;
            _startupService = startupService;
            _onChangedCallback = onChangedCallback;
            _showStatus = showStatus;

            OpenWindowsStartupCommand = new RelayCommand(() =>
            {
                try { Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true }); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            });
            UnhideMixerAppCommand = new RelayCommand(p => UnhideMixerApp(p as string));
            UnhideAllMixerAppsCommand = new RelayCommand(UnhideAllMixerApps);

            if (StoreLicenseService.IsRunningPackaged())
            {
                _startWithWindows = settings.General.StartWithWindows;
                _ = RefreshStartupStateFromSystemAsync();
            }
            else
            {
                _startWithWindows = _startupService.IsStartWithWindowsEnabled();
            }
            _startMinimized = settings.General.StartMinimized;
            _theme = string.IsNullOrWhiteSpace(settings.General.Theme) ? "System" : settings.General.Theme;
            _liquidGlassStyle = string.Equals(settings.General.LiquidGlassStyle, "Tinted", StringComparison.OrdinalIgnoreCase)
                ? "Tinted"
                : "Clear";
            _language = string.IsNullOrWhiteSpace(settings.General.Language) ? Loc.English : settings.General.Language;
            _osdPosition = string.IsNullOrWhiteSpace(settings.Osd.Position) ? "TopCenter" : settings.Osd.Position;
            _osdEnabled = settings.Osd.Enabled;
            _osdDurationMs = Math.Clamp(settings.Osd.DurationMs, 500, 5000);
            _autoCheckUpdates = settings.General.AutoCheckUpdates;
            _volumeStepPercent = Math.Clamp(settings.General.VolumeStepPercent, 1, 10);
            _suppressAltMenu = settings.Hotkeys.FocusedAppVolumeScroll.SuppressAltMenuBar;
            _enableDynamicTrayIcon = settings.General.EnableDynamicTrayIcon;
            _showMicMuteBadgeOnTray = settings.General.ShowMicMuteBadgeOnTray;
            _enableFluentAudioGlow = settings.General.EnableFluentAudioGlow;
            _pauseGlowOnBatterySaver = settings.General.PauseGlowOnBatterySaver;
            _isFlyoutCompactMode = settings.General.IsFlyoutCompactMode;
            _enableSpatialAudioToggle = settings.General.EnableSpatialAudioToggle;
            _nightModeEnabled = settings.General.NightMode.Enabled;
            _nightModeStartHour = settings.General.NightMode.StartHour;
            _nightModeEndHour = settings.General.NightMode.EndHour;
            _nightModeMaxVolumePercent = settings.General.NightMode.NightMaxVolumePercent;
            var sv = settings.SafeVolume ?? new SafeVolumeSettings();
            _safeVolumeEnabled = sv.Enabled;
            _safeVolumeCapPercent = Math.Clamp(sv.CapPercent, 10, 80);
            _safeVolumeNightModeEnabled = sv.NightModeEnabled;
            _alwaysShowAudioFormat = settings.General.AlwaysShowAudioFormat;
            _presentationPrivacyEnabled = !string.Equals(settings.General.PresentationPrivacyMode, "Off", StringComparison.OrdinalIgnoreCase);
            _trayScrollVolumeEnabled = settings.General.TrayScrollVolumeEnabled;
            _playDeviceSwitchChime = settings.General.PlayDeviceSwitchChime;
            _persistentMicMuteBanner = settings.General.PersistentMicMuteBanner;
            var sl = settings.SoundLab ?? new SoundLabSettings();
            _showAlbumArtVisualizer = sl.ShowAlbumArtVisualizer;
            _enableUiSounds = settings.General.EnableUiSounds;

            if (settings.General.HiddenMixerApps != null)
            {
                foreach (var app in settings.General.HiddenMixerApps
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    HiddenMixerApps.Add(app);
                }
            }
        }

        public void ApplyToModel(AppSettings settings)
        {
            settings.General.StartWithWindows = StartWithWindows;
            settings.General.StartMinimized = StartMinimized;
            settings.General.Theme = Theme;
            settings.General.LiquidGlassStyle = LiquidGlassStyle;
            settings.General.Language = Language;
            settings.Osd.Position = OsdPosition;
            settings.General.VolumeStepPercent = VolumeStepPercent;
            settings.General.AutoCheckUpdates = AutoCheckUpdates;
            settings.General.EnableDynamicTrayIcon = EnableDynamicTrayIcon;
            settings.General.ShowMicMuteBadgeOnTray = ShowMicMuteBadgeOnTray;
            settings.General.EnableFluentAudioGlow = EnableFluentAudioGlow;
            settings.General.PauseGlowOnBatterySaver = PauseGlowOnBatterySaver;
            settings.General.IsFlyoutCompactMode = IsFlyoutCompactMode;
            settings.General.EnableSpatialAudioToggle = EnableSpatialAudioToggle;
            settings.General.AlwaysShowAudioFormat = AlwaysShowAudioFormat;
            settings.General.PresentationPrivacyMode = PresentationPrivacyEnabled ? "NeutralPill" : "Off";
            settings.General.TrayScrollVolumeEnabled = TrayScrollVolumeEnabled;
            settings.General.PlayDeviceSwitchChime = PlayDeviceSwitchChime;
            settings.General.PersistentMicMuteBanner = PersistentMicMuteBanner;
            settings.SoundLab ??= new SoundLabSettings();
            settings.SoundLab.ShowAlbumArtVisualizer = ShowAlbumArtVisualizer;
            settings.General.EnableUiSounds = EnableUiSounds;
            settings.General.HiddenMixerApps = HiddenMixerApps.ToList();
            settings.General.NightMode.Enabled = NightModeEnabled;
            settings.General.NightMode.StartHour = NightModeStartHour;
            settings.General.NightMode.EndHour = NightModeEndHour;
            settings.General.NightMode.NightMaxVolumePercent = NightModeMaxVolumePercent;
            settings.SafeVolume ??= new SafeVolumeSettings();
            settings.SafeVolume.Enabled = SafeVolumeEnabled;
            settings.SafeVolume.CapPercent = SafeVolumeCapPercent;
            settings.SafeVolume.NightModeEnabled = SafeVolumeNightModeEnabled;
            settings.Osd.Enabled = OsdEnabled;
            settings.Osd.DurationMs = OsdDurationMs;
            settings.Hotkeys.FocusedAppVolumeScroll.SuppressAltMenuBar = SuppressAltMenu;
        }
    }
}
