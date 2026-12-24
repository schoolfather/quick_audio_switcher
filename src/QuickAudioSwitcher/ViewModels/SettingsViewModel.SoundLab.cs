using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Localization;
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Input;

namespace QuickAudioSwitcher.ViewModels
{
    public sealed record FallbackMicOption(string? DeviceId, string DisplayName);

    public sealed class PreferredOutputDeviceItem : ViewModelBase
    {
        public string DeviceId { get; }
        public string DisplayName { get; }
        public int PriorityNumber { get; private set; }
        public string PriorityBadge => $"#{PriorityNumber}";

        public PreferredOutputDeviceItem(string deviceId, string displayName, int priorityNumber)
        {
            DeviceId = deviceId;
            DisplayName = displayName;
            PriorityNumber = priorityNumber;
        }

        public void SetPriority(int number)
        {
            PriorityNumber = number;
            OnPropertyChanged(nameof(PriorityNumber));
            OnPropertyChanged(nameof(PriorityBadge));
        }
    }

    public sealed record AudioSceneSummaryItem(string Id, string Name, string SoundMode);

    public sealed class SoundboardPadViewModel : ViewModelBase
    {
        private readonly SoundboardPadItem _item;
        private readonly Action _onChanged;

        public string Id => _item.Id;
        public string Name => _item.Name;

        public string FilePath
        {
            get => _item.FilePath;
            set
            {
                string normalized = value ?? "";
                if (!string.Equals(_item.FilePath, normalized, StringComparison.Ordinal))
                {
                    _item.FilePath = normalized;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(DisplayFileName));
                    OnPropertyChanged(nameof(HasFile));
                    _onChanged();
                }
            }
        }

        public bool HasFile => !string.IsNullOrWhiteSpace(_item.FilePath);
        public string DisplayFileName => HasFile
            ? System.IO.Path.GetFileName(_item.FilePath)
            : Loc.Get("Settings_SoundboardEmpty");

        public ICommand PickFileCommand { get; }
        public ICommand ClearFileCommand { get; }

        public SoundboardPadViewModel(SoundboardPadItem item, Action onChanged)
        {
            _item = item;
            _onChanged = onChanged;
            PickFileCommand = new RelayCommand(PickFile);
            ClearFileCommand = new RelayCommand(() => FilePath = "");
        }

        public void RefreshLabels() => OnPropertyChanged(nameof(DisplayFileName));

        private void PickFile()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Audio Clips (*.wav;*.mp3)|*.wav;*.mp3|All Files (*.*)|*.*",
                CheckFileExists = true
            };
            if (dlg.ShowDialog() == true)
            {
                FilePath = dlg.FileName;
            }
        }
    }

    public class SoundLabTabViewModel : ViewModelBase, IDisposable
    {
        private AppSettings _settings;
        private readonly IAudioDeviceService _deviceService;
        private readonly Action _onChangedCallback;
        private readonly Action<string>? _showStatus;

        private ISoundEnhancerService? _soundEnhancer;
        private BluetoothStereoGuardService? _btGuard;
        private MicSidetoneService? _micSidetone;
        private PublicSafeModeService? _publicSafe;
        private IAudioDoctorService? _audioDoctor;
        private AudioDoctorReport? _lastAudioDoctorReport;
        private readonly EventHandler _languageChangedHandler;

        private string _activeSoundMode = "Off";
        private int _nightModeCeilingPercent = 65;
        private bool _bluetoothStereoGuardEnabled = true;
        private string? _preferredFallbackMicId;
        private bool _showBluetoothConnectPopup = true;
        private bool _micSidetoneEnabled;
        private int _micSidetoneVolumePercent = 50;
        private int _micNoiseGatePercent = 15;
        private bool _publicSafeModeEnabled;
        private bool _publicSafeLockOnMonitorUnplug = true;
        private int _callDuckingTargetPercent = 15;
        private string? _currentWifiSsid;
        private bool _enableMaxVolumeCap;
        private int _maxVolumeCapPercent = 85;
        private bool _connectSafeVolumeEnabled;
        private int _connectSafeVolumeCapPercent = 35;
        private bool _hasScannedAudioDoctor;
        private bool _isAudioDoctorHealthy;
        private string _audioDoctorSummaryText = "";
        private string? _audioDoctorStatusText;

        public ObservableCollection<AudioDoctorIssueItem> AudioDoctorIssues { get; } = [];
        public ObservableCollection<FallbackMicOption> AvailableFallbackMics { get; } = [];
        public ObservableCollection<string> TrustedWifiSsids { get; } = [];
        public ObservableCollection<PreferredOutputDeviceItem> PreferredOutputDevices { get; } = [];
        public ObservableCollection<AudioSceneSummaryItem> AudioScenes { get; } = [];
        public ObservableCollection<SoundboardPadViewModel> SoundboardPads { get; } = [];

        public ICommand SetSoundModeCommand { get; }
        public ICommand OpenWindowsEnhancementsCommand { get; }
        public ICommand PreviewBluetoothPopupCommand { get; }
        public ICommand TrustCurrentWifiCommand { get; }
        public ICommand RemoveTrustedWifiCommand { get; }
        public ICommand MovePreferredDeviceUpCommand { get; }
        public ICommand MovePreferredDeviceDownCommand { get; }
        public ICommand RunAudioDoctorScanCommand { get; }
        public ICommand FixAudioDoctorIssueCommand { get; }
        public ICommand FixAllAudioDoctorIssuesCommand { get; }

        public bool HasScannedAudioDoctor
        {
            get => _hasScannedAudioDoctor;
            private set => SetProperty(ref _hasScannedAudioDoctor, value);
        }

        public bool IsAudioDoctorHealthy
        {
            get => _isAudioDoctorHealthy;
            private set => SetProperty(ref _isAudioDoctorHealthy, value);
        }

        public bool HasAudioDoctorIssues => AudioDoctorIssues.Count > 0;
        public bool ShowAudioDoctorAllClear => HasScannedAudioDoctor && IsAudioDoctorHealthy;

        public string AudioDoctorSummaryText
        {
            get => _audioDoctorSummaryText;
            private set => SetProperty(ref _audioDoctorSummaryText, value);
        }

        public string? AudioDoctorStatusText
        {
            get => _audioDoctorStatusText;
            private set
            {
                if (SetProperty(ref _audioDoctorStatusText, value))
                    OnPropertyChanged(nameof(HasAudioDoctorStatus));
            }
        }

        public bool HasAudioDoctorStatus => !string.IsNullOrWhiteSpace(AudioDoctorStatusText);

        public string ActiveSoundMode
        {
            get => _activeSoundMode;
            set
            {
                string normalized = NormalizeSoundMode(value);
                if (SetProperty(ref _activeSoundMode, normalized))
                {
                    (_settings.SoundLab ??= new SoundLabSettings()).ActiveSoundMode = normalized;
                    try { _soundEnhancer?.SetModeByName(normalized); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    RaiseSoundModeFlags();
                    _onChangedCallback();
                }
            }
        }

        public bool IsModeOff => string.Equals(_activeSoundMode, "Off", StringComparison.OrdinalIgnoreCase);
        public bool IsModeMusic => string.Equals(_activeSoundMode, "Music", StringComparison.OrdinalIgnoreCase);
        public bool IsModeFps => string.Equals(_activeSoundMode, "FpsGaming", StringComparison.OrdinalIgnoreCase);
        public bool IsModePodcast => string.Equals(_activeSoundMode, "PodcastVoice", StringComparison.OrdinalIgnoreCase);
        public bool IsModeNight => string.Equals(_activeSoundMode, "NightMode", StringComparison.OrdinalIgnoreCase);
        public bool IsNightModeSelected => IsModeNight;

        public int NightModeCeilingPercent
        {
            get => _nightModeCeilingPercent;
            set
            {
                int clamped = Math.Clamp(value, 20, 100);
                if (SetProperty(ref _nightModeCeilingPercent, clamped))
                {
                    (_settings.SoundLab ??= new SoundLabSettings()).NightModeCeilingPercent = clamped;
                    if (_soundEnhancer != null)
                    {
                        _soundEnhancer.NightModeCeilingPercent = clamped;
                    }
                    OnPropertyChanged(nameof(NightModeCeilingText));
                    _onChangedCallback();
                }
            }
        }

        public string NightModeCeilingText => $"{NightModeCeilingPercent}%";

        public bool BluetoothStereoGuardEnabled
        {
            get => _bluetoothStereoGuardEnabled;
            set
            {
                if (SetProperty(ref _bluetoothStereoGuardEnabled, value))
                {
                    (_settings.SoundLab ??= new SoundLabSettings()).BluetoothStereoGuardEnabled = value;
                    _settings.General.EnableBluetoothHfpMitigation = value;
                    try
                    {
                        if (value)
                        {
                            _btGuard?.Start();
                            _btGuard?.Evaluate();
                        }
                        else
                        {
                            _btGuard?.Stop();
                        }
                    }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    _onChangedCallback();
                }
            }
        }

        public string? PreferredFallbackMicId
        {
            get => _preferredFallbackMicId;
            set
            {
                string? normalized = string.IsNullOrWhiteSpace(value) ? null : value;
                if (SetProperty(ref _preferredFallbackMicId, normalized))
                {
                    (_settings.SoundLab ??= new SoundLabSettings()).PreferredFallbackMicId = normalized;
                    _onChangedCallback();
                }
            }
        }

        public bool ShowBluetoothConnectPopup
        {
            get => _showBluetoothConnectPopup;
            set
            {
                if (SetProperty(ref _showBluetoothConnectPopup, value))
                {
                    (_settings.SoundLab ??= new SoundLabSettings()).ShowBluetoothConnectPopup = value;
                    _onChangedCallback();
                }
            }
        }

        public bool MicSidetoneEnabled
        {
            get => _micSidetoneEnabled;
            set
            {
                if (SetProperty(ref _micSidetoneEnabled, value))
                {
                    (_settings.SoundLab ??= new SoundLabSettings()).MicSidetoneEnabled = value;
                    try { _micSidetone?.SetEnabled(value); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    _onChangedCallback();
                }
            }
        }

        public int MicSidetoneVolumePercent
        {
            get => _micSidetoneVolumePercent;
            set
            {
                int clamped = Math.Clamp(value, 0, 100);
                if (SetProperty(ref _micSidetoneVolumePercent, clamped))
                {
                    (_settings.SoundLab ??= new SoundLabSettings()).MicSidetoneVolumePercent = clamped;
                    if (_micSidetone != null)
                    {
                        _micSidetone.VolumePercent = clamped;
                    }
                    OnPropertyChanged(nameof(MicSidetoneVolumeText));
                    _onChangedCallback();
                }
            }
        }

        public string MicSidetoneVolumeText => $"{MicSidetoneVolumePercent}%";

        public int MicNoiseGatePercent
        {
            get => _micNoiseGatePercent;
            set
            {
                int clamped = Math.Clamp(value, 0, 100);
                if (SetProperty(ref _micNoiseGatePercent, clamped))
                {
                    (_settings.SoundLab ??= new SoundLabSettings()).MicNoiseGatePercent = clamped;
                    if (_micSidetone != null)
                    {
                        _micSidetone.NoiseGatePercent = clamped;
                    }
                    OnPropertyChanged(nameof(MicNoiseGateText));
                    _onChangedCallback();
                }
            }
        }

        public string MicNoiseGateText => $"{MicNoiseGatePercent}%";

        public bool PublicSafeModeEnabled
        {
            get => _publicSafeModeEnabled;
            set
            {
                if (SetProperty(ref _publicSafeModeEnabled, value))
                {
                    (_settings.SoundLab ??= new SoundLabSettings()).PublicSafeModeEnabled = value;
                    try
                    {
                        if (value) _publicSafe?.Start();
                        else _publicSafe?.Stop();
                    }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    _onChangedCallback();
                }
            }
        }

        public bool PublicSafeLockOnMonitorUnplug
        {
            get => _publicSafeLockOnMonitorUnplug;
            set
            {
                if (SetProperty(ref _publicSafeLockOnMonitorUnplug, value))
                {
                    (_settings.SoundLab ??= new SoundLabSettings()).PublicSafeLockOnMonitorUnplug = value;
                    _onChangedCallback();
                }
            }
        }

        public string? CurrentWifiSsid
        {
            get => _currentWifiSsid;
            private set
            {
                if (SetProperty(ref _currentWifiSsid, value))
                {
                    OnPropertyChanged(nameof(CurrentWifiLabel));
                    OnPropertyChanged(nameof(CanTrustCurrentWifi));
                }
            }
        }

        public string CurrentWifiLabel => !string.IsNullOrWhiteSpace(CurrentWifiSsid)
            ? Loc.Format("Settings_PublicSafeCurrentWifiFormat", CurrentWifiSsid!)
            : Loc.Get("Settings_PublicSafeNoWifi");

        public bool CanTrustCurrentWifi => !string.IsNullOrWhiteSpace(CurrentWifiSsid);
        public bool HasTrustedWifiSsids => TrustedWifiSsids.Count > 0;
        public bool HasNoTrustedWifiSsids => TrustedWifiSsids.Count == 0;

        public int CallDuckingTargetPercent
        {
            get => _callDuckingTargetPercent;
            set
            {
                int clamped = Math.Clamp(value, 5, 80);
                if (SetProperty(ref _callDuckingTargetPercent, clamped))
                {
                    (_settings.SoundLab ??= new SoundLabSettings()).CallDuckingTargetPercent = clamped;
                    OnPropertyChanged(nameof(CallDuckingTargetText));
                    _onChangedCallback();
                }
            }
        }

        public string CallDuckingTargetText => $"{CallDuckingTargetPercent}%";

        public bool EnableMaxVolumeCap
        {
            get => _enableMaxVolumeCap;
            set
            {
                if (SetProperty(ref _enableMaxVolumeCap, value))
                {
                    (_settings.HearingSafety ??= new HearingSafetySettings()).EnableMaxVolumeCap = value;
                    _onChangedCallback();
                }
            }
        }

        public int MaxVolumeCapPercent
        {
            get => _maxVolumeCapPercent;
            set
            {
                int clamped = Math.Clamp(value, 50, 95);
                if (SetProperty(ref _maxVolumeCapPercent, clamped))
                {
                    (_settings.HearingSafety ??= new HearingSafetySettings()).MaxVolumeCapPercent = clamped;
                    OnPropertyChanged(nameof(MaxVolumeCapText));
                    _onChangedCallback();
                }
            }
        }

        public string MaxVolumeCapText => $"{MaxVolumeCapPercent}%";

        public bool ConnectSafeVolumeEnabled
        {
            get => _connectSafeVolumeEnabled;
            set
            {
                if (SetProperty(ref _connectSafeVolumeEnabled, value))
                {
                    (_settings.SafeVolume ??= new SafeVolumeSettings()).Enabled = value;
                    _onChangedCallback();
                }
            }
        }

        public int ConnectSafeVolumeCapPercent
        {
            get => _connectSafeVolumeCapPercent;
            set
            {
                int clamped = Math.Clamp(value, 10, 80);
                if (SetProperty(ref _connectSafeVolumeCapPercent, clamped))
                {
                    (_settings.SafeVolume ??= new SafeVolumeSettings()).CapPercent = clamped;
                    OnPropertyChanged(nameof(ConnectSafeVolumeCapText));
                    _onChangedCallback();
                }
            }
        }

        public string ConnectSafeVolumeCapText => $"{ConnectSafeVolumeCapPercent}%";

        public bool HasPreferredOutputDevices => PreferredOutputDevices.Count > 0;
        public bool HasNoPreferredOutputDevices => PreferredOutputDevices.Count == 0;

        public SoundLabTabViewModel(
            AppSettings settings,
            IAudioDeviceService deviceService,
            Action onChangedCallback,
            Action<string>? showStatus = null)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _deviceService = deviceService ?? throw new ArgumentNullException(nameof(deviceService));
            _onChangedCallback = onChangedCallback ?? throw new ArgumentNullException(nameof(onChangedCallback));
            _showStatus = showStatus;

            SetSoundModeCommand = new RelayCommand(param =>
            {
                if (param is string mode && !string.IsNullOrWhiteSpace(mode))
                {
                    ActiveSoundMode = mode;
                }
            });

            OpenWindowsEnhancementsCommand = new RelayCommand(() =>
            {
                try
                {
                    if (_soundEnhancer != null)
                    {
                        _soundEnhancer.OpenDeviceEnhancementsDialog();
                    }
                    else
                    {
                        Process.Start(new ProcessStartInfo("mmsys.cpl") { UseShellExecute = true });
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            });

            PreviewBluetoothPopupCommand = new RelayCommand(() =>
            {
                try
                {
                    App.PreviewBluetoothConnectPopup();
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            });

            TrustCurrentWifiCommand = new RelayCommand(TrustCurrentWifi);
            RemoveTrustedWifiCommand = new RelayCommand(param => RemoveTrustedWifi(param as string));
            MovePreferredDeviceUpCommand = new RelayCommand(param => MovePreferredDevice(param as string, -1));
            MovePreferredDeviceDownCommand = new RelayCommand(param => MovePreferredDevice(param as string, +1));
            RunAudioDoctorScanCommand = new RelayCommand(RunAudioDoctorScan);
            FixAudioDoctorIssueCommand = new RelayCommand(param => FixAudioDoctorIssue(param as AudioDoctorIssueItem));
            FixAllAudioDoctorIssuesCommand = new RelayCommand(FixAllAudioDoctorIssues);

            _languageChangedHandler = (_, _) =>
            {
                RefreshFallbackMics();
                OnPropertyChanged(nameof(CurrentWifiLabel));
                foreach (var pad in SoundboardPads) pad.RefreshLabels();
            };
            Loc.Instance.LanguageChanged += _languageChangedHandler;

            RefreshFromModel(_settings);
            RefreshFallbackMics();
            RefreshWifiStatus();
        }

        public void AttachServices(
            ISoundEnhancerService? soundEnhancer,
            BluetoothStereoGuardService? btGuard = null,
            MicSidetoneService? micSidetone = null,
            PublicSafeModeService? publicSafe = null)
        {
            if (_soundEnhancer != null)
            {
                _soundEnhancer.ModeChanged -= OnSoundEnhancerModeChanged;
            }
            if (_micSidetone != null)
            {
                _micSidetone.EnabledChanged -= OnMicSidetoneEnabledChanged;
            }

            _soundEnhancer = soundEnhancer;
            _btGuard = btGuard;
            _micSidetone = micSidetone;
            _publicSafe = publicSafe;

            if (_soundEnhancer != null)
            {
                _soundEnhancer.ModeChanged += OnSoundEnhancerModeChanged;
                _activeSoundMode = _soundEnhancer.ActiveMode.ToString();
                OnPropertyChanged(nameof(ActiveSoundMode));
                RaiseSoundModeFlags();
            }

            if (_micSidetone != null)
            {
                _micSidetone.EnabledChanged += OnMicSidetoneEnabledChanged;
                _micSidetoneEnabled = _micSidetone.IsEnabled;
                OnPropertyChanged(nameof(MicSidetoneEnabled));
            }

            RefreshFallbackMics();
            RefreshWifiStatus();
        }

        public void AttachAudioDoctor(IAudioDoctorService? audioDoctor)
        {
            _audioDoctor = audioDoctor;
        }

        public void RunAudioDoctorScan()
        {
            try
            {
                AudioDoctorStatusText = null;
                if (_audioDoctor == null)
                {
                    AudioDoctorIssues.Clear();
                    HasScannedAudioDoctor = true;
                    IsAudioDoctorHealthy = true;
                    AudioDoctorSummaryText = Loc.Format("AudioDoctor_AllClear", 0);
                    OnPropertyChanged(nameof(HasAudioDoctorIssues));
                    OnPropertyChanged(nameof(ShowAudioDoctorAllClear));
                    return;
                }

                var report = _audioDoctor.Scan();
                _lastAudioDoctorReport = report;
                AudioDoctorIssues.Clear();
                foreach (var issue in report.Issues)
                {
                    AudioDoctorIssues.Add(new AudioDoctorIssueItem(issue));
                }

                HasScannedAudioDoctor = true;
                IsAudioDoctorHealthy = report.IsHealthy;
                AudioDoctorSummaryText = report.IsHealthy
                    ? Loc.Format("AudioDoctor_AllClear", report.ChecksRun)
                    : Loc.Format("AudioDoctor_IssuesFound", report.Issues.Count);
                OnPropertyChanged(nameof(HasAudioDoctorIssues));
                OnPropertyChanged(nameof(ShowAudioDoctorAllClear));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Settings AudioDoctor] Scan failed", ex);
                AudioDoctorStatusText = ex.Message;
            }
        }

        public void FixAudioDoctorIssue(AudioDoctorIssueItem? item)
        {
            if (_audioDoctor == null || item == null) return;
            try
            {
                var result = _audioDoctor.FixIssue(item.Issue);
                RefreshFromModel(_settings);
                RunAudioDoctorScan();
                AudioDoctorStatusText = result.Summary;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Settings AudioDoctor] FixIssue failed", ex);
                AudioDoctorStatusText = ex.Message;
            }
        }

        public void FixAllAudioDoctorIssues()
        {
            if (_audioDoctor == null || _lastAudioDoctorReport == null || _lastAudioDoctorReport.Issues.Count == 0)
                return;

            try
            {
                var results = _audioDoctor.FixAll(_lastAudioDoctorReport);
                int fixedCount = results.Count(r => r.Fixed);
                RefreshFromModel(_settings);
                RunAudioDoctorScan();
                AudioDoctorStatusText = Loc.Format("AudioDoctor_FixedSummary", fixedCount, results.Count);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Settings AudioDoctor] FixAll failed", ex);
                AudioDoctorStatusText = ex.Message;
            }
        }

        private void OnSoundEnhancerModeChanged(object? sender, SoundPresetMode mode)
        {
            void Update()
            {
                string next = mode.ToString();
                if (!string.Equals(_activeSoundMode, next, StringComparison.OrdinalIgnoreCase))
                {
                    _activeSoundMode = next;
                    OnPropertyChanged(nameof(ActiveSoundMode));
                    RaiseSoundModeFlags();
                }
            }

            if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.BeginInvoke(Update);
            }
            else
            {
                Update();
            }
        }

        private void OnMicSidetoneEnabledChanged(object? sender, bool enabled)
        {
            void Update()
            {
                if (_micSidetoneEnabled != enabled)
                {
                    _micSidetoneEnabled = enabled;
                    OnPropertyChanged(nameof(MicSidetoneEnabled));
                }
            }

            if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.BeginInvoke(Update);
            }
            else
            {
                Update();
            }
        }

        public void RefreshFallbackMics()
        {
            try
            {
                string? savedSelection = _preferredFallbackMicId;
                AvailableFallbackMics.Clear();
                AvailableFallbackMics.Add(new FallbackMicOption(null, Loc.Get("Settings_BtFallbackMicAuto")));

                var mics = _btGuard != null
                    ? _btGuard.GetNonBluetoothCaptureDevices()
                    : _deviceService.GetActiveDevices(EDataFlow.eCapture)
                        .Where(d => !d.IsBluetooth)
                        .ToList();

                foreach (var mic in mics)
                {
                    AvailableFallbackMics.Add(new FallbackMicOption(mic.Id, mic.DisplayName));
                }

                if (!string.IsNullOrWhiteSpace(savedSelection)
                    && !AvailableFallbackMics.Any(x => string.Equals(x.DeviceId, savedSelection, StringComparison.OrdinalIgnoreCase)))
                {
                    AvailableFallbackMics.Add(new FallbackMicOption(savedSelection, savedSelection));
                }

                OnPropertyChanged(nameof(PreferredFallbackMicId));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        public void RefreshWifiStatus()
        {
            try
            {
                CurrentWifiSsid = _publicSafe?.GetCurrentWifiSsid();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                CurrentWifiSsid = null;
            }
        }

        public void TrustCurrentWifi()
        {
            RefreshWifiStatus();
            string? ssid = CurrentWifiSsid;
            if (string.IsNullOrWhiteSpace(ssid)) return;

            try { _publicSafe?.TrustCurrentWifi(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            if (!TrustedWifiSsids.Any(x => string.Equals(x, ssid, StringComparison.OrdinalIgnoreCase)))
            {
                TrustedWifiSsids.Add(ssid);
            }

            var list = (_settings.SoundLab ??= new SoundLabSettings()).TrustedHomeWifiSsids;
            if (!list.Any(x => string.Equals(x, ssid, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(ssid);
            }

            OnPropertyChanged(nameof(HasTrustedWifiSsids));
            OnPropertyChanged(nameof(HasNoTrustedWifiSsids));
            _showStatus?.Invoke(Loc.Get("SettingsVm_Saved"));
            _onChangedCallback();
        }

        public void RemoveTrustedWifi(string? ssid)
        {
            if (string.IsNullOrWhiteSpace(ssid)) return;

            var match = TrustedWifiSsids.FirstOrDefault(x => string.Equals(x, ssid, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                TrustedWifiSsids.Remove(match);
            }

            _settings.SoundLab?.TrustedHomeWifiSsids?.RemoveAll(x => string.Equals(x, ssid, StringComparison.OrdinalIgnoreCase));
            OnPropertyChanged(nameof(HasTrustedWifiSsids));
            OnPropertyChanged(nameof(HasNoTrustedWifiSsids));
            _onChangedCallback();
        }

        public void RefreshFromModel(AppSettings settings)
        {
            _settings = settings;
            var sl = settings.SoundLab ??= new SoundLabSettings();

            _activeSoundMode = NormalizeSoundMode(sl.ActiveSoundMode);
            _nightModeCeilingPercent = Math.Clamp(sl.NightModeCeilingPercent, 20, 100);
            _bluetoothStereoGuardEnabled = sl.BluetoothStereoGuardEnabled;
            _preferredFallbackMicId = string.IsNullOrWhiteSpace(sl.PreferredFallbackMicId) ? null : sl.PreferredFallbackMicId;
            _showBluetoothConnectPopup = sl.ShowBluetoothConnectPopup;
            _micSidetoneEnabled = _micSidetone?.IsEnabled ?? sl.MicSidetoneEnabled;
            _micSidetoneVolumePercent = Math.Clamp(sl.MicSidetoneVolumePercent, 0, 100);
            _micNoiseGatePercent = Math.Clamp(sl.MicNoiseGatePercent, 0, 100);
            _publicSafeModeEnabled = sl.PublicSafeModeEnabled;
            _publicSafeLockOnMonitorUnplug = sl.PublicSafeLockOnMonitorUnplug;
            _callDuckingTargetPercent = Math.Clamp(sl.CallDuckingTargetPercent, 5, 80);

            var hs = settings.HearingSafety ??= new HearingSafetySettings();
            _enableMaxVolumeCap = hs.EnableMaxVolumeCap;
            _maxVolumeCapPercent = Math.Clamp(hs.MaxVolumeCapPercent, 50, 95);

            var sv = settings.SafeVolume ??= new SafeVolumeSettings();
            _connectSafeVolumeEnabled = sv.Enabled;
            _connectSafeVolumeCapPercent = Math.Clamp(sv.CapPercent, 10, 80);

            RefreshPreferredOutputDevices();
            RefreshAudioScenes();
            RefreshSoundboardPads();

            TrustedWifiSsids.Clear();
            if (sl.TrustedHomeWifiSsids != null)
            {
                foreach (var ssid in sl.TrustedHomeWifiSsids
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    TrustedWifiSsids.Add(ssid);
                }
            }

            OnPropertyChanged(nameof(ActiveSoundMode));
            RaiseSoundModeFlags();
            OnPropertyChanged(nameof(NightModeCeilingPercent));
            OnPropertyChanged(nameof(NightModeCeilingText));
            OnPropertyChanged(nameof(BluetoothStereoGuardEnabled));
            OnPropertyChanged(nameof(PreferredFallbackMicId));
            OnPropertyChanged(nameof(ShowBluetoothConnectPopup));
            OnPropertyChanged(nameof(MicSidetoneEnabled));
            OnPropertyChanged(nameof(MicSidetoneVolumePercent));
            OnPropertyChanged(nameof(MicSidetoneVolumeText));
            OnPropertyChanged(nameof(MicNoiseGatePercent));
            OnPropertyChanged(nameof(MicNoiseGateText));
            OnPropertyChanged(nameof(PublicSafeModeEnabled));
            OnPropertyChanged(nameof(PublicSafeLockOnMonitorUnplug));
            OnPropertyChanged(nameof(HasTrustedWifiSsids));
            OnPropertyChanged(nameof(HasNoTrustedWifiSsids));
            OnPropertyChanged(nameof(CallDuckingTargetPercent));
            OnPropertyChanged(nameof(CallDuckingTargetText));
            OnPropertyChanged(nameof(EnableMaxVolumeCap));
            OnPropertyChanged(nameof(MaxVolumeCapPercent));
            OnPropertyChanged(nameof(MaxVolumeCapText));
            OnPropertyChanged(nameof(ConnectSafeVolumeEnabled));
            OnPropertyChanged(nameof(ConnectSafeVolumeCapPercent));
            OnPropertyChanged(nameof(ConnectSafeVolumeCapText));
            OnPropertyChanged(nameof(HasPreferredOutputDevices));
            OnPropertyChanged(nameof(HasNoPreferredOutputDevices));
        }

        public void RefreshPreferredOutputDevices()
        {
            try
            {
                var hs = _settings.HearingSafety ??= new HearingSafetySettings();
                var active = _deviceService.GetActiveDevices(EDataFlow.eRender).ToList();
                var activeById = active.ToDictionary(d => d.Id, d => d, StringComparer.OrdinalIgnoreCase);

                var orderedIds = new System.Collections.Generic.List<string>();
                foreach (var id in hs.PreferredOutputDeviceIds)
                {
                    if (!string.IsNullOrWhiteSpace(id) && activeById.ContainsKey(id) && !orderedIds.Contains(id, StringComparer.OrdinalIgnoreCase))
                        orderedIds.Add(id);
                }
                foreach (var dev in active)
                {
                    if (!orderedIds.Contains(dev.Id, StringComparer.OrdinalIgnoreCase))
                        orderedIds.Add(dev.Id);
                }

                PreferredOutputDevices.Clear();
                for (int i = 0; i < orderedIds.Count; i++)
                {
                    string id = orderedIds[i];
                    var info = activeById[id];
                    PreferredOutputDevices.Add(new PreferredOutputDeviceItem(id, info.DisplayName, i + 1));
                }
                OnPropertyChanged(nameof(HasPreferredOutputDevices));
                OnPropertyChanged(nameof(HasNoPreferredOutputDevices));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void MovePreferredDevice(string? deviceId, int delta)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return;
            int idx = -1;
            for (int i = 0; i < PreferredOutputDevices.Count; i++)
            {
                if (string.Equals(PreferredOutputDevices[i].DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }
            if (idx < 0) return;
            int next = idx + delta;
            if (next < 0 || next >= PreferredOutputDevices.Count) return;

            PreferredOutputDevices.Move(idx, next);
            for (int i = 0; i < PreferredOutputDevices.Count; i++)
                PreferredOutputDevices[i].SetPriority(i + 1);

            (_settings.HearingSafety ??= new HearingSafetySettings()).PreferredOutputDeviceIds =
                PreferredOutputDevices.Select(d => d.DeviceId).ToList();
            _onChangedCallback();
        }

        public void RefreshAudioScenes()
        {
            AudioScenes.Clear();
            var scenes = _settings.AudioScenes ?? AppSettings.CreateDefaultAudioScenes();
            foreach (var s in scenes)
            {
                AudioScenes.Add(new AudioSceneSummaryItem(s.Id, s.Name, s.SoundMode));
            }
        }

        public void RefreshSoundboardPads()
        {
            SoundboardPads.Clear();
            _settings.SoundboardPads ??= AppSettings.CreateDefaultSoundboardPads();
            foreach (var pad in _settings.SoundboardPads)
            {
                SoundboardPads.Add(new SoundboardPadViewModel(pad, _onChangedCallback));
            }
        }

        public void ApplyToModel(AppSettings settings)
        {
            var sl = settings.SoundLab ??= new SoundLabSettings();
            sl.ActiveSoundMode = ActiveSoundMode;
            sl.NightModeCeilingPercent = NightModeCeilingPercent;
            sl.BluetoothStereoGuardEnabled = BluetoothStereoGuardEnabled;
            settings.General.EnableBluetoothHfpMitigation = BluetoothStereoGuardEnabled;
            sl.PreferredFallbackMicId = PreferredFallbackMicId;
            sl.ShowBluetoothConnectPopup = ShowBluetoothConnectPopup;
            sl.MicSidetoneEnabled = MicSidetoneEnabled;
            sl.MicSidetoneVolumePercent = MicSidetoneVolumePercent;
            sl.MicNoiseGatePercent = MicNoiseGatePercent;
            sl.PublicSafeModeEnabled = PublicSafeModeEnabled;
            sl.PublicSafeLockOnMonitorUnplug = PublicSafeLockOnMonitorUnplug;
            sl.TrustedHomeWifiSsids = TrustedWifiSsids.ToList();
            sl.CallDuckingTargetPercent = CallDuckingTargetPercent;

            var hs = settings.HearingSafety ??= new HearingSafetySettings();
            hs.EnableMaxVolumeCap = EnableMaxVolumeCap;
            hs.MaxVolumeCapPercent = MaxVolumeCapPercent;

            var sv = settings.SafeVolume ??= new SafeVolumeSettings();
            sv.Enabled = ConnectSafeVolumeEnabled;
            sv.CapPercent = ConnectSafeVolumeCapPercent;
            if (PreferredOutputDevices.Count > 0)
            {
                hs.PreferredOutputDeviceIds = PreferredOutputDevices.Select(d => d.DeviceId).ToList();
            }
        }

        private void RaiseSoundModeFlags()
        {
            OnPropertyChanged(nameof(IsModeOff));
            OnPropertyChanged(nameof(IsModeMusic));
            OnPropertyChanged(nameof(IsModeFps));
            OnPropertyChanged(nameof(IsModePodcast));
            OnPropertyChanged(nameof(IsModeNight));
            OnPropertyChanged(nameof(IsNightModeSelected));
        }

        private static string NormalizeSoundMode(string? mode) => mode?.Trim() switch
        {
            string s when s.Equals("Music", StringComparison.OrdinalIgnoreCase) => "Music",
            string s when s.Equals("FpsGaming", StringComparison.OrdinalIgnoreCase) => "FpsGaming",
            string s when s.Equals("PodcastVoice", StringComparison.OrdinalIgnoreCase) => "PodcastVoice",
            string s when s.Equals("NightMode", StringComparison.OrdinalIgnoreCase) => "NightMode",
            _ => "Off"
        };

        public void Dispose()
        {
            Loc.Instance.LanguageChanged -= _languageChangedHandler;
            if (_soundEnhancer != null)
            {
                _soundEnhancer.ModeChanged -= OnSoundEnhancerModeChanged;
            }
            if (_micSidetone != null)
            {
                _micSidetone.EnabledChanged -= OnMicSidetoneEnabledChanged;
            }
        }
    }
}
