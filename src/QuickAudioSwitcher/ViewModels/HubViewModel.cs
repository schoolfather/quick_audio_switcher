using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.Dsp;
using QuickAudioSwitcher.Localization;
using QuickAudioSwitcher.Services;

namespace QuickAudioSwitcher.ViewModels
{
    public enum HubPage
    {
        Home = 0,
        GameProfiles = 1,
        Headset = 2,
        Controller = 3,
        Mouse = 4,
        Settings = 5
    }

    public sealed class EqBandItem : ViewModelBase
    {
        private float _gainDb;
        private readonly Action<int, float> _onChanged;

        public int Index { get; }
        public string FreqLabel { get; }

        public float GainDb
        {
            get => _gainDb;
            set
            {
                float clamped = Math.Clamp(value, -12f, 12f);
                if (SetProperty(ref _gainDb, clamped))
                {
                    OnPropertyChanged(nameof(GainText));
                    _onChanged(Index, clamped);
                }
            }
        }

        public string GainText => _gainDb > 0.05f ? $"+{_gainDb:0.#}" : $"{_gainDb:0.#}";

        public EqBandItem(int index, string freqLabel, float initialDb, Action<int, float> onChanged)
        {
            Index = index;
            FreqLabel = freqLabel;
            _gainDb = initialDb;
            _onChanged = onChanged;
        }

        public void SetSilent(float db)
        {
            _gainDb = Math.Clamp(db, -12f, 12f);
            OnPropertyChanged(nameof(GainDb));
            OnPropertyChanged(nameof(GainText));
        }
    }

    public sealed class HubViewModel : ViewModelBase, IDisposable
    {
        private static readonly string[] BandLabels = ["62", "116", "214", "397", "735", "1.3k", "2.5k", "4.6k", "8.6k", "16k"];
        private static readonly string AppVersionLabel = GetAppVersionLabel();

        private static string GetAppVersionLabel()
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            return version is not null
                ? string.Format(CultureInfo.InvariantCulture, "v{0}.{1}.{2}", version.Major, version.Minor, version.Build)
                : "v6.1.0";
        }

        private readonly SettingsManager _settingsManager;
        private readonly IAudioDeviceService _deviceService;
        private readonly IAutoSwitchRuleEngine _ruleEngine;
        private readonly ILicenseService? _licenseService;
        private readonly SoundBarDspEngine _dspEngine;
        private readonly EqualizerApoBridge _apoBridge = new();
        private readonly VirtualAudioBridgeService _bridgeService = new();
        private readonly ControllerDiagnosticsService _controllerService = new();
        private readonly MouseConfigService _mouseService = new();
        private readonly EndpointBalanceService _balanceService;
        private readonly BluetoothConnectionService _btConnectionService = new();
        private readonly CloudSyncService _cloudSyncService = new();
        private readonly DispatcherTimer _liveTimer;

        private IAudioDoctorService? _audioDoctor;
        private MicSidetoneService? _micSidetone;
        private IAmbientSoundscapeService? _ambientSoundscape;
        private string _newCustomPresetName = "";
        private HubPage _currentPage = HubPage.Home;
        private string _activeOutputName = "";
        private string _activeOutputId = "";
        private string _activeMicName = "";
        private string _activeMicId = "";
        private bool _isMicMuted;
        private int? _activeBatteryPercent;
        private double _chatMixBalance = 0;
        private int _balancePercent;
        private string _warningMessage = "";
        private bool _hasWarning;
        private bool _warningFixed;
        private AudioDoctorIssue? _topAudioIssue;

        private bool _isControllerConnected;
        private string _controllerName = "";
        private double _leftStickX = 50;
        private double _leftStickY = 50;
        private double _rightStickX = 50;
        private double _rightStickY = 50;
        private string _leftStickText = "+0.00 / +0.00";
        private string _rightStickText = "+0.00 / +0.00";
        private string _driftStatusText = "";
        private bool _isCheckingDrift;
        private int? _controllerBatteryPercent;

        private int _mousePollingHz;
        private int _mousePeakHz;
        private double _mouseIntervalMs;
        private int _mouseNotch1To11 = 6;
        private bool _mouseAccelEnabled;
        private string _ramReadout = "";
        private string _bridgeStatusText = "";
        private string _cloudSyncStatusText = "";
        private bool _disposed;

        public SettingsViewModel Settings { get; }
        public ObservableCollection<EqBandItem> EqBands { get; } = [];
        public ObservableCollection<DspEqPreset> CustomEqPresets { get; } = [];
        public bool HasCustomEqPresets => CustomEqPresets.Count > 0;
        public string NewCustomPresetName
        {
            get => _newCustomPresetName;
            set => SetProperty(ref _newCustomPresetName, value);
        }
        public SoundBarDspEngine DspEngine => _dspEngine;
        public ControllerDiagnosticsService ControllerService => _controllerService;
        public MouseConfigService MouseService => _mouseService;
        public CloudSyncService CloudSyncService => _cloudSyncService;

        public HubPage CurrentPage
        {
            get => _currentPage;
            set
            {
                if (SetProperty(ref _currentPage, value))
                {
                    OnPropertyChanged(nameof(IsHomeActive));
                    OnPropertyChanged(nameof(IsProfilesActive));
                    OnPropertyChanged(nameof(IsHeadsetActive));
                    OnPropertyChanged(nameof(IsControllerActive));
                    OnPropertyChanged(nameof(IsMouseActive));
                    OnPropertyChanged(nameof(IsSettingsActive));
                    UpdateLivePollingState();
                }
            }
        }

        public bool IsHomeActive => CurrentPage == HubPage.Home;
        public bool IsProfilesActive => CurrentPage == HubPage.GameProfiles;
        public bool IsHeadsetActive => CurrentPage == HubPage.Headset;
        public bool IsControllerActive => CurrentPage == HubPage.Controller;
        public bool IsMouseActive => CurrentPage == HubPage.Mouse;
        public bool IsSettingsActive => CurrentPage == HubPage.Settings;

        public bool IsPro => _licenseService?.IsPro == true;
        public string TierBadgeText => IsPro ? Loc.Get("Hub_ProBadge") : Loc.Get("Hub_FreeBadge");
        public string RamReadout { get => _ramReadout; set => SetProperty(ref _ramReadout, value); }

        // Hero Card (Active Game)
        public bool HasActiveGame => ActiveGameRule != null;
        private AutoSwitchRule? ActiveGameRule =>
            _settingsManager.CurrentSettings.AutoSwitchRules.FirstOrDefault(r => r.Enabled && r.IsGameMode && !string.IsNullOrWhiteSpace(r.ProcessName));
        public string ActiveGameTitle => ActiveGameRule?.Name ?? Loc.Get("Hub_HeroEmptyTitle");
        public string ActiveGameExe => ActiveGameRule?.ProcessName ?? "";
        public bool IsAutomationEnabled
        {
            get => _settingsManager.CurrentSettings.AutoSwitchRules.Any(r => r.Enabled);
            set
            {
                var rule = ActiveGameRule;
                if (rule != null)
                {
                    rule.Enabled = value;
                    _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
                }
                OnPropertyChanged();
                OnPropertyChanged(nameof(HeroToggleLabel));
            }
        }
        public string HeroToggleLabel => IsAutomationEnabled ? Loc.Get("Hub_HeroToggleOn") : Loc.Get("Hub_HeroToggleOff");

        // Headset Card
        public string ActiveOutputName { get => _activeOutputName; set => SetProperty(ref _activeOutputName, value); }
        public string ActiveMicName { get => _activeMicName; set => SetProperty(ref _activeMicName, value); }
        public bool IsMicMuted { get => _isMicMuted; set { if (SetProperty(ref _isMicMuted, value)) OnPropertyChanged(nameof(MicButtonLabel)); } }
        public string MicButtonLabel => IsMicMuted ? Loc.Get("Hub_MicMuted") : Loc.Get("Hub_MicOn");
        public bool HasBattery => _activeBatteryPercent.HasValue;
        public string BatteryText => _activeBatteryPercent.HasValue ? Loc.Format("Hub_BatteryFmt", _activeBatteryPercent.Value) : "";

        public double ChatMixBalance
        {
            get => _chatMixBalance;
            set
            {
                if (SetProperty(ref _chatMixBalance, Math.Clamp(value, -100, 100)))
                {
                    OnPropertyChanged(nameof(ChatMixSummary));
                }
            }
        }

        public string ChatMixSummary
        {
            get
            {
                int n = (int)Math.Round(_chatMixBalance);
                int g = n <= 0 ? 100 : Math.Max(0, 100 - n);
                int v = n >= 0 ? 100 : Math.Max(0, 100 + n);
                return $"{Loc.Get("Hub_GameLabel")} {g}% · {Loc.Get("Hub_VoiceLabel")} {v}%";
            }
        }

        public int BalancePercent
        {
            get => _balancePercent;
            set
            {
                int clamped = Math.Clamp(value, -100, 100);
                if (SetProperty(ref _balancePercent, clamped))
                {
                    if (!string.IsNullOrWhiteSpace(_activeOutputId))
                    {
                        _balanceService.ApplyBalance(_activeOutputId, clamped);
                    }
                    OnPropertyChanged(nameof(BalanceLabel));
                }
            }
        }

        public string BalanceLabel => _balancePercent == 0
            ? "0"
            : (_balancePercent < 0 ? $"L {Math.Abs(_balancePercent)}%" : $"R +{_balancePercent}%");

        // Warning Banner
        public bool HasWarning { get => _hasWarning; set => SetProperty(ref _hasWarning, value); }
        public bool WarningFixed { get => _warningFixed; set => SetProperty(ref _warningFixed, value); }
        public string WarningMessage { get => _warningMessage; set => SetProperty(ref _warningMessage, value); }

        // Controller Card
        public bool IsControllerConnected { get => _isControllerConnected; set => SetProperty(ref _isControllerConnected, value); }
        public string ControllerName { get => _controllerName; set => SetProperty(ref _controllerName, value); }
        public double LeftStickX { get => _leftStickX; set => SetProperty(ref _leftStickX, value); }
        public double LeftStickY { get => _leftStickY; set => SetProperty(ref _leftStickY, value); }
        public double RightStickX { get => _rightStickX; set => SetProperty(ref _rightStickX, value); }
        public double RightStickY { get => _rightStickY; set => SetProperty(ref _rightStickY, value); }
        public string LeftStickText { get => _leftStickText; set => SetProperty(ref _leftStickText, value); }
        public string RightStickText { get => _rightStickText; set => SetProperty(ref _rightStickText, value); }
        public string DriftStatusText { get => _driftStatusText; set => SetProperty(ref _driftStatusText, value); }
        public bool IsCheckingDrift { get => _isCheckingDrift; set { if (SetProperty(ref _isCheckingDrift, value)) OnPropertyChanged(nameof(DriftButtonLabel)); } }
        public string DriftButtonLabel => IsCheckingDrift ? Loc.Get("Hub_CheckingDrift") : Loc.Get("Hub_CheckDrift");
        public string ControllerBatteryText => _controllerBatteryPercent.HasValue ? Loc.Format("Hub_BatteryFmt", _controllerBatteryPercent.Value) : "";

        // Mouse Card
        public int MousePollingHz { get => _mousePollingHz; set => SetProperty(ref _mousePollingHz, value); }
        public int MousePeakHz { get => _mousePeakHz; set => SetProperty(ref _mousePeakHz, value); }
        public double MouseIntervalMs { get => _mouseIntervalMs; set => SetProperty(ref _mouseIntervalMs, value); }
        public int MouseNotch1To11
        {
            get => _mouseNotch1To11;
            set
            {
                int clamped = Math.Clamp(value, 1, 11);
                if (SetProperty(ref _mouseNotch1To11, clamped))
                {
                    _mouseService.SetWindowsPointerSpeed(MouseConfigService.Notch1To11ToWin32Speed(clamped));
                    OnPropertyChanged(nameof(MouseSpeedText));
                }
            }
        }
        public string MouseSpeedText => _mouseNotch1To11 == 6
            ? $"6/11{Loc.Get("Hub_Speed1To1")}"
            : $"{_mouseNotch1To11}/11";

        public bool MouseAccelEnabled
        {
            get => _mouseAccelEnabled;
            set
            {
                if (SetProperty(ref _mouseAccelEnabled, value))
                {
                    _mouseService.SetEnhancePointerPrecision(value);
                    OnPropertyChanged(nameof(MouseAccelText));
                }
            }
        }
        public string MouseAccelText => _mouseAccelEnabled ? Loc.Get("Hub_AccelOn") : Loc.Get("Hub_AccelOff");

        // Rust DSP Bindings
        public bool EqEnabled
        {
            get => _settingsManager.CurrentSettings.Dsp.EqEnabled;
            set
            {
                _settingsManager.CurrentSettings.Dsp.EqEnabled = value;
                _dspEngine.ApplySettings(_settingsManager.CurrentSettings.Dsp);
                SyncApoIfEnabled();
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
                OnPropertyChanged();
            }
        }

        public bool AiMicDenoiseEnabled
        {
            get => _settingsManager.CurrentSettings.Dsp.AiMicDenoiseEnabled;
            set
            {
                _settingsManager.CurrentSettings.Dsp.AiMicDenoiseEnabled = value;
                _dspEngine.SetAiMicDenoiseEnabled(value);
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
                OnPropertyChanged();
            }
        }

        public bool SyncToEqualizerApo
        {
            get => _settingsManager.CurrentSettings.Dsp.SyncToEqualizerApo;
            set
            {
                _settingsManager.CurrentSettings.Dsp.SyncToEqualizerApo = value;
                SyncApoIfEnabled();
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
                OnPropertyChanged();
            }
        }

        public float FootstepBoost
        {
            get => _settingsManager.CurrentSettings.Dsp.FootstepBoost;
            set { UpdateMacro(d => d.FootstepBoost = Math.Clamp(value, 0f, 1f)); OnPropertyChanged(); }
        }
        public float Clarity
        {
            get => _settingsManager.CurrentSettings.Dsp.Clarity;
            set { UpdateMacro(d => d.Clarity = Math.Clamp(value, 0f, 1f)); OnPropertyChanged(); }
        }
        public float BassBoost
        {
            get => _settingsManager.CurrentSettings.Dsp.BassBoost;
            set { UpdateMacro(d => d.BassBoost = Math.Clamp(value, 0f, 1f)); OnPropertyChanged(); }
        }
        public float DynamicBoost
        {
            get => _settingsManager.CurrentSettings.Dsp.DynamicBoost;
            set { UpdateMacro(d => d.DynamicBoost = Math.Clamp(value, 0f, 1f)); OnPropertyChanged(); }
        }

        public string ActivePresetId => _settingsManager.CurrentSettings.Dsp.ActivePresetId;
        public string BridgeStatusText { get => _bridgeStatusText; set => SetProperty(ref _bridgeStatusText, value); }
        public string CloudSyncStatusText { get => _cloudSyncStatusText; set => SetProperty(ref _cloudSyncStatusText, value); }

        public bool SidetoneEnabled
        {
            get => _micSidetone?.IsEnabled == true;
            set
            {
                _micSidetone?.SetEnabled(value);
                OnPropertyChanged();
            }
        }

        // Focus Soundscape controls
        public bool FocusSoundscapeEnabled
        {
            get => _settingsManager.CurrentSettings.Soundscape.Enabled;
            set
            {
                _settingsManager.CurrentSettings.Soundscape.Enabled = value;
                _ambientSoundscape?.SetEnabled(value);
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
                OnPropertyChanged();
            }
        }

        public int FocusMasterVolumePercent
        {
            get => (int)Math.Round(Math.Clamp(_settingsManager.CurrentSettings.Soundscape.MasterVolume, 0.0, 1.0) * 100.0);
            set
            {
                double clamped = Math.Clamp(value, 0, 100) / 100.0;
                _settingsManager.CurrentSettings.Soundscape.MasterVolume = clamped;
                _ambientSoundscape?.SetMasterVolume(clamped);
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
                OnPropertyChanged();
            }
        }

        public int FocusRainPercent
        {
            get => (int)Math.Round(Math.Clamp(_settingsManager.CurrentSettings.Soundscape.RainVolume, 0.0, 1.0) * 100.0);
            set
            {
                double clamped = Math.Clamp(value, 0, 100) / 100.0;
                _settingsManager.CurrentSettings.Soundscape.RainVolume = clamped;
                _ambientSoundscape?.SetChannelVolume(SoundscapeChannel.Rain, clamped);
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
                OnPropertyChanged();
            }
        }

        public int FocusBrownNoisePercent
        {
            get => (int)Math.Round(Math.Clamp(_settingsManager.CurrentSettings.Soundscape.BrownVolume, 0.0, 1.0) * 100.0);
            set
            {
                double clamped = Math.Clamp(value, 0, 100) / 100.0;
                _settingsManager.CurrentSettings.Soundscape.BrownVolume = clamped;
                _ambientSoundscape?.SetChannelVolume(SoundscapeChannel.Brown, clamped);
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
                OnPropertyChanged();
            }
        }

        public int FocusCafePercent
        {
            get => (int)Math.Round(Math.Clamp(_settingsManager.CurrentSettings.Soundscape.CafeVolume, 0.0, 1.0) * 100.0);
            set
            {
                double clamped = Math.Clamp(value, 0, 100) / 100.0;
                _settingsManager.CurrentSettings.Soundscape.CafeVolume = clamped;
                _ambientSoundscape?.SetChannelVolume(SoundscapeChannel.Cafe, clamped);
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
                OnPropertyChanged();
            }
        }

        public bool FocusOscillationEnabled
        {
            get => _settingsManager.CurrentSettings.Soundscape.EnableOscillation;
            set
            {
                _settingsManager.CurrentSettings.Soundscape.EnableOscillation = value;
                _ambientSoundscape?.SetOscillation(value);
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
                OnPropertyChanged();
            }
        }

        public int OsdOpacityPercent
        {
            get => _settingsManager.CurrentSettings.Osd.OpacityPercent;
            set
            {
                _settingsManager.CurrentSettings.Osd.OpacityPercent = Math.Clamp(value, 40, 100);
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
                OnPropertyChanged();
            }
        }

        public bool GamepadChordsEnabled
        {
            get => _settingsManager.CurrentSettings.Hotkeys.GamepadShortcuts.Enabled;
            set
            {
                _settingsManager.CurrentSettings.Hotkeys.GamepadShortcuts.Enabled = value;
                _controllerService.SetChordMonitoringEnabled(value && IsPro);
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
                OnPropertyChanged();
            }
        }

        public string CustomAccentHex
        {
            get => _settingsManager.CurrentSettings.CustomTheme.AccentHex;
            set
            {
                _settingsManager.CurrentSettings.CustomTheme.AccentHex = value;
                _settingsManager.CurrentSettings.CustomTheme.Enabled = true;
                QuickAudioSwitcher.Services.ThemeManager.ApplyCustomAccent(value);
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
                OnPropertyChanged();
            }
        }

        // Commands
        public ICommand CycleOutputCommand { get; }
        public ICommand ToggleMicCommand { get; }
        public ICommand CheckDriftCommand { get; }
        public ICommand FixWarningCommand { get; }
        public ICommand ResetMouseSpeedCommand { get; }
        public ICommand ApplyEqPresetCommand { get; }
        public ICommand SaveCustomEqPresetCommand { get; }
        public ICommand DeleteCustomEqPresetCommand { get; }
        public ICommand ConnectBtCommand { get; }
        public ICommand DisconnectBtCommand { get; }
        public ICommand SwitchBtStereoCommand { get; }
        public ICommand PushCloudSyncCommand { get; }
        public ICommand PullCloudSyncCommand { get; }
        public ICommand ResetBalanceCommand { get; }

        public HubViewModel(
            SettingsViewModel settingsVm,
            SettingsManager settingsManager,
            IAudioDeviceService deviceService,
            IAutoSwitchRuleEngine ruleEngine,
            ILicenseService? licenseService,
            SoundBarDspEngine? dspEngine = null)
        {
            Settings = settingsVm ?? throw new ArgumentNullException(nameof(settingsVm));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _deviceService = deviceService ?? throw new ArgumentNullException(nameof(deviceService));
            _ruleEngine = ruleEngine ?? throw new ArgumentNullException(nameof(ruleEngine));
            _licenseService = licenseService;
            _dspEngine = dspEngine ?? new SoundBarDspEngine();
            _balanceService = new EndpointBalanceService(_settingsManager);

            _driftStatusText = Loc.Get("Hub_DriftHint");

            var dsp = _settingsManager.CurrentSettings.Dsp;
            for (int i = 0; i < 10; i++)
            {
                float val = i < dsp.CustomBandsDb.Length ? dsp.CustomBandsDb[i] : 0f;
                EqBands.Add(new EqBandItem(i, BandLabels[i], val, OnEqBandChanged));
            }
            _dspEngine.ApplySettings(dsp);
            RefreshCustomEqPresets();

            CycleOutputCommand = new RelayCommand(CycleOutput);
            ToggleMicCommand = new RelayCommand(ToggleMic);
            CheckDriftCommand = new RelayCommand(() => _ = RunDriftCheckAsync());
            FixWarningCommand = new RelayCommand(FixTopWarning);
            ResetMouseSpeedCommand = new RelayCommand(() => MouseNotch1To11 = 6);
            ApplyEqPresetCommand = new RelayCommand(p => ApplyEqPreset(p as string ?? "Flat"));
            SaveCustomEqPresetCommand = new RelayCommand(SaveCustomEqPreset);
            DeleteCustomEqPresetCommand = new RelayCommand(p => DeleteCustomEqPreset(p as string ?? (p as DspEqPreset)?.Id));
            ConnectBtCommand = new RelayCommand(() => _ = _btConnectionService.ConnectAsync(_activeOutputId));
            DisconnectBtCommand = new RelayCommand(() => _ = _btConnectionService.DisconnectAsync(_activeOutputId));
            SwitchBtStereoCommand = new RelayCommand(() =>
            {
                if (_btConnectionService.TrySwitchToStereoA2dp(_audioDoctor))
                {
                    HasWarning = false;
                    WarningFixed = true;
                    WarningMessage = Loc.Get("Hub_WarnBtFixed");
                }
            });
            PushCloudSyncCommand = new RelayCommand(() =>
            {
                var res = _cloudSyncService.PushToCloud(_settingsManager.CurrentSettings);
                CloudSyncStatusText = res.Success ? $"OK ({res.FilePath})" : (res.ErrorMessage ?? "Error");
            });
            PullCloudSyncCommand = new RelayCommand(() =>
            {
                var res = _cloudSyncService.PullFromCloud(_settingsManager.CurrentSettings);
                CloudSyncStatusText = res.Success ? $"OK ({res.FilePath})" : (res.ErrorMessage ?? "Error");
                if (res.Success) _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
            });
            ResetBalanceCommand = new RelayCommand(() => BalancePercent = 0);

            _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _liveTimer.Tick += OnLiveTimerTick;

            RefreshAll();
        }

        public void AttachServices(
            IAudioDoctorService? audioDoctor = null,
            MicSidetoneService? micSidetone = null,
            IAmbientSoundscapeService? ambientSoundscape = null)
        {
            if (audioDoctor != null)
            {
                _audioDoctor = audioDoctor;
                RefreshWarning();
            }
            if (micSidetone != null)
            {
                _micSidetone = micSidetone;
                OnPropertyChanged(nameof(SidetoneEnabled));
            }
            if (ambientSoundscape != null)
            {
                _ambientSoundscape = ambientSoundscape;
                OnPropertyChanged(nameof(FocusSoundscapeEnabled));
                OnPropertyChanged(nameof(FocusMasterVolumePercent));
                OnPropertyChanged(nameof(FocusRainPercent));
                OnPropertyChanged(nameof(FocusBrownNoisePercent));
                OnPropertyChanged(nameof(FocusCafePercent));
                OnPropertyChanged(nameof(FocusOscillationEnabled));
            }
        }

        public void SetWindowVisible(bool visible)
        {
            if (visible)
            {
                MemoryTrimmer.SetProcessEfficiencyMode(false);
                RefreshAll();
                UpdateLivePollingState();
            }
            else
            {
                _liveTimer.Stop();
            }
        }

        private void UpdateLivePollingState()
        {
            bool needLive = CurrentPage is HubPage.Home or HubPage.Controller or HubPage.Mouse;
            if (needLive && !_disposed)
            {
                _liveTimer.Start();
            }
            else
            {
                _liveTimer.Stop();
            }
        }

        public void RefreshAll()
        {
            try
            {
                var renders = _deviceService.GetActiveDevices(EDataFlow.eRender);
                var captures = _deviceService.GetActiveDevices(EDataFlow.eCapture);
                var defOut = renders.FirstOrDefault(d => d.IsDefaultConsole) ?? renders.FirstOrDefault();
                var defMic = captures.FirstOrDefault(d => d.IsDefaultConsole) ?? captures.FirstOrDefault();

                _activeOutputId = defOut?.Id ?? "";
                ActiveOutputName = defOut?.DisplayName ?? "-";
                _activeBatteryPercent = defOut?.BatteryLevelPercent;
                OnPropertyChanged(nameof(HasBattery));
                OnPropertyChanged(nameof(BatteryText));

                _activeMicId = defMic?.Id ?? "";
                ActiveMicName = defMic?.DisplayName ?? "-";
                IsMicMuted = defMic?.IsMuted == true;

                _balancePercent = string.IsNullOrWhiteSpace(_activeOutputId) ? 0 : _balanceService.GetSavedBalance(_activeOutputId);
                OnPropertyChanged(nameof(BalancePercent));
                OnPropertyChanged(nameof(BalanceLabel));

                var mouseSnap = _mouseService.ReadSystemMouseSettings();
                _mouseNotch1To11 = mouseSnap.Notch1To11;
                _mouseAccelEnabled = mouseSnap.EnhancePointerPrecision;
                OnPropertyChanged(nameof(MouseNotch1To11));
                OnPropertyChanged(nameof(MouseSpeedText));
                OnPropertyChanged(nameof(MouseAccelEnabled));
                OnPropertyChanged(nameof(MouseAccelText));

                var bridge = _bridgeService.Inspect(renders.Concat(captures).ToList());
                BridgeStatusText = bridge.IsEqualizerApoInstalled
                    ? "Equalizer APO: OK (0 ms)"
                    : (bridge.HasVirtualMicBus ? $"Virtual Cable: {bridge.VirtualMicBusName}" : "Native DSP (Dual Output / Sidetone)");

                using var self = Process.GetCurrentProcess();
                RamReadout = string.Format(CultureInfo.InvariantCulture, "RAM {0} MB · {1}", Math.Round(self.WorkingSet64 / 1048576.0), AppVersionLabel);

                RefreshWarning();
                PollControllerOnce();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void RefreshWarning()
        {
            if (_audioDoctor == null)
            {
                HasWarning = false;
                return;
            }
            try
            {
                var report = _audioDoctor.Scan();
                _topAudioIssue = report.Issues.FirstOrDefault();
                if (_topAudioIssue != null)
                {
                    HasWarning = true;
                    WarningFixed = false;
                    WarningMessage = _topAudioIssue.Detail;
                }
                else
                {
                    HasWarning = false;
                }
            }
            catch
            {
                HasWarning = false;
            }
        }

        private void FixTopWarning()
        {
            if (_audioDoctor == null || _topAudioIssue == null) return;
            try
            {
                var result = _audioDoctor.FixIssue(_topAudioIssue);
                if (result.Fixed)
                {
                    HasWarning = false;
                    WarningFixed = true;
                    WarningMessage = Loc.Get("Hub_WarnBtFixed");
                    RefreshAll();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnLiveTimerTick(object? sender, EventArgs e)
        {
            if (_disposed) return;
            if (CurrentPage is HubPage.Home or HubPage.Controller)
            {
                PollControllerOnce();
            }
            if (CurrentPage is HubPage.Home or HubPage.Mouse)
            {
                var stats = _mouseService.GetCurrentPollingStats();
                if (stats.CurrentHz > 0)
                {
                    MousePollingHz = stats.CurrentHz;
                    MousePeakHz = stats.PeakHz;
                    MouseIntervalMs = stats.AverageIntervalMs;
                }
            }
        }

        private void PollControllerOnce()
        {
            var snap = _controllerService.GetSnapshot();
            IsControllerConnected = snap.IsConnected;
            ControllerName = snap.IsConnected ? snap.Name : Loc.Get("Hub_ControllerDisconnected");
            _controllerBatteryPercent = snap.BatteryPercent;
            OnPropertyChanged(nameof(ControllerBatteryText));

            if (snap.IsConnected)
            {
                LeftStickX = 50 + snap.LeftX * 36;
                LeftStickY = 50 + snap.LeftY * 36;
                RightStickX = 50 + snap.RightX * 36;
                RightStickY = 50 + snap.RightY * 36;
                LeftStickText = $"{snap.LeftX:+0.00;-0.00;+0.00} / {snap.LeftY:+0.00;-0.00;+0.00}";
                RightStickText = $"{snap.RightX:+0.00;-0.00;+0.00} / {snap.RightY:+0.00;-0.00;+0.00}";
            }
        }

        public async Task RunDriftCheckAsync()
        {
            if (IsCheckingDrift) return;
            IsCheckingDrift = true;
            DriftStatusText = Loc.Get("Hub_CheckingDrift");
            try
            {
                var report = await _controllerService.RunDriftCheckAsync(1500);
                if (report == null)
                {
                    DriftStatusText = Loc.Get("Hub_ControllerDisconnected");
                    IsControllerConnected = false;
                }
                else
                {
                    string verdict = report.IsHealthy ? Loc.Get("Hub_DriftGood") : Loc.Get("Hub_DriftWarn");
                    DriftStatusText = Loc.Format("Hub_DriftResultFmt",
                        report.LeftOffsetPercent.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
                        report.RightOffsetPercent.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
                        verdict);
                }
            }
            finally
            {
                IsCheckingDrift = false;
            }
        }

        private void CycleOutput()
        {
            var renders = _deviceService.GetActiveDevices(EDataFlow.eRender);
            if (renders.Count < 2) return;
            int idx = renders.ToList().FindIndex(d => d.Id == _activeOutputId);
            var next = renders[(idx + 1) % renders.Count];
            DeviceSwitch.SetOutput(_deviceService, next.Id, _settingsManager.CurrentSettings.Devices.KeepCommunicationsLinked);
            RefreshAll();
        }

        private void ToggleMic()
        {
            if (string.IsNullOrWhiteSpace(_activeMicId)) return;
            bool next = !IsMicMuted;
            _deviceService.SetMasterMute(_activeMicId, next);
            IsMicMuted = next;
        }

        private void RefreshCustomEqPresets()
        {
            CustomEqPresets.Clear();
            var list = _settingsManager.CurrentSettings.Dsp.CustomPresets;
            if (list != null)
            {
                foreach (var p in list)
                {
                    CustomEqPresets.Add(p);
                }
            }
            OnPropertyChanged(nameof(HasCustomEqPresets));
        }

        public void SaveCustomEqPreset()
        {
            var dsp = _settingsManager.CurrentSettings.Dsp;
            dsp.CustomPresets ??= [];
            string name = (NewCustomPresetName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                name = $"Custom {dsp.CustomPresets.Count + 1}";
            }

            string id = $"custom_{name.ToLowerInvariant().Replace(' ', '_')}";
            var existing = dsp.CustomPresets.FirstOrDefault(p =>
                string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

            var bands = new float[10];
            for (int i = 0; i < 10 && i < EqBands.Count; i++)
            {
                bands[i] = EqBands[i].GainDb;
            }

            if (existing != null)
            {
                existing.Name = name;
                existing.BandsDb = bands;
                existing.FootstepBoost = dsp.FootstepBoost;
                existing.Clarity = dsp.Clarity;
                existing.BassBoost = dsp.BassBoost;
                existing.DynamicBoost = dsp.DynamicBoost;
                existing.PreampDb = dsp.PreampDb;
                dsp.ActivePresetId = existing.Id;
            }
            else
            {
                var created = new DspEqPreset
                {
                    Id = id,
                    Name = name,
                    BandsDb = bands,
                    FootstepBoost = dsp.FootstepBoost,
                    Clarity = dsp.Clarity,
                    BassBoost = dsp.BassBoost,
                    DynamicBoost = dsp.DynamicBoost,
                    PreampDb = dsp.PreampDb
                };
                dsp.CustomPresets.Add(created);
                dsp.ActivePresetId = created.Id;
            }

            NewCustomPresetName = "";
            RefreshCustomEqPresets();
            _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
            OnPropertyChanged(nameof(ActivePresetId));
        }

        public void DeleteCustomEqPreset(string? presetId)
        {
            if (string.IsNullOrWhiteSpace(presetId)) return;
            var dsp = _settingsManager.CurrentSettings.Dsp;
            if (dsp.CustomPresets == null) return;

            int removed = dsp.CustomPresets.RemoveAll(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase));
            if (removed == 0) return;

            RefreshCustomEqPresets();
            if (string.Equals(dsp.ActivePresetId, presetId, StringComparison.OrdinalIgnoreCase))
            {
                ApplyEqPreset("Flat");
            }
            else
            {
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
            }
        }

        public void ApplyEqPreset(string presetId)
        {
            var preset = SoundBarDspEngine.ResolvePreset(presetId, _settingsManager.CurrentSettings.Dsp.CustomPresets);
            var dsp = _settingsManager.CurrentSettings.Dsp;
            dsp.ActivePresetId = preset.Id;
            dsp.EqEnabled = !string.Equals(preset.Id, "Flat", StringComparison.OrdinalIgnoreCase);
            for (int i = 0; i < 10; i++)
            {
                float db = i < preset.BandsDb.Length ? preset.BandsDb[i] : 0f;
                dsp.CustomBandsDb[i] = db;
                EqBands[i].SetSilent(db);
            }
            dsp.FootstepBoost = preset.FootstepBoost;
            dsp.Clarity = preset.Clarity;
            dsp.BassBoost = preset.BassBoost;
            dsp.DynamicBoost = preset.DynamicBoost;
            dsp.PreampDb = preset.PreampDb;

            _dspEngine.ApplySettings(dsp);
            SyncApoIfEnabled();
            _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);

            OnPropertyChanged(nameof(ActivePresetId));
            OnPropertyChanged(nameof(EqEnabled));
            OnPropertyChanged(nameof(FootstepBoost));
            OnPropertyChanged(nameof(Clarity));
            OnPropertyChanged(nameof(BassBoost));
            OnPropertyChanged(nameof(DynamicBoost));
        }

        private void OnEqBandChanged(int index, float gainDb)
        {
            var dsp = _settingsManager.CurrentSettings.Dsp;
            dsp.ActivePresetId = "Custom";
            dsp.EqEnabled = true;
            if (index >= 0 && index < dsp.CustomBandsDb.Length)
            {
                dsp.CustomBandsDb[index] = gainDb;
            }
            _dspEngine.ApplySettings(dsp);
            SyncApoIfEnabled();
            _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
            OnPropertyChanged(nameof(ActivePresetId));
            OnPropertyChanged(nameof(EqEnabled));
        }

        private void UpdateMacro(Action<DspSettings> mutate)
        {
            var dsp = _settingsManager.CurrentSettings.Dsp;
            dsp.ActivePresetId = "Custom";
            dsp.EqEnabled = true;
            mutate(dsp);
            _dspEngine.ApplySettings(dsp);
            SyncApoIfEnabled();
            _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
        }

        private void SyncApoIfEnabled()
        {
            var dsp = _settingsManager.CurrentSettings.Dsp;
            if (!dsp.SyncToEqualizerApo) return;
            string? path = _apoBridge.DetectInstallPath();
            if (path == null) return;
            var preset = new DspEqPreset
            {
                Id = dsp.ActivePresetId,
                BandsDb = dsp.CustomBandsDb,
                FootstepBoost = dsp.FootstepBoost,
                Clarity = dsp.Clarity,
                BassBoost = dsp.BassBoost,
                DynamicBoost = dsp.DynamicBoost,
                PreampDb = dsp.PreampDb
            };
            _apoBridge.WritePresetFile(System.IO.Path.Combine(path, "config"), preset, dsp.EqEnabled);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _liveTimer.Stop();
            _liveTimer.Tick -= OnLiveTimerTick;
            _controllerService.Dispose();
        }
    }
}
