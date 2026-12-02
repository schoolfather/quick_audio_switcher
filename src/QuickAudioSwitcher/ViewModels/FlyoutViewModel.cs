using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.ViewModels
{
    public class DeviceViewModel : ViewModelBase
    {
        private string _id = "";
        private string _displayName = "";
        private bool _isDefaultConsole;
        private float _masterVolume;
        private bool _isMuted;
        private float _peakValue;
        private bool _isBluetooth;
        private int? _batteryLevelPercent;
        private EDataFlow _dataFlow = EDataFlow.eRender;
        private string? _interfaceName;
        private bool _showInterfaceSubLabel;
        private string? _audioFormatLabel;
        private bool _isFormatProHint;
        private bool _formatLoadAttempted;

        public string? InterfaceName
        {
            get => _interfaceName;
            set => SetProperty(ref _interfaceName, value);
        }

        public bool ShowInterfaceSubLabel
        {
            get => _showInterfaceSubLabel;
            set => SetProperty(ref _showInterfaceSubLabel, value);
        }

        public string? AudioFormatLabel
        {
            get => _audioFormatLabel;
            set
            {
                if (SetProperty(ref _audioFormatLabel, value))
                {
                    OnPropertyChanged(nameof(HasAudioFormatLabel));
                }
            }
        }

        public bool HasAudioFormatLabel => !string.IsNullOrWhiteSpace(AudioFormatLabel);

        public bool IsFormatProHint
        {
            get => _isFormatProHint;
            set => SetProperty(ref _isFormatProHint, value);
        }

        internal bool FormatLoadAttempted
        {
            get => _formatLoadAttempted;
            set => _formatLoadAttempted = value;
        }

        public EDataFlow DataFlow
        {
            get => _dataFlow;
            set
            {
                if (SetProperty(ref _dataFlow, value))
                {
                    OnPropertyChanged(nameof(Symbol));
                    OnPropertyChanged(nameof(MuteSymbol));
                }
            }
        }

        public string Id
        {
            get => _id;
            set => SetProperty(ref _id, value);
        }

        public string DisplayName
        {
            get => _displayName;
            set
            {
                if (SetProperty(ref _displayName, value))
                {
                    OnPropertyChanged(nameof(Symbol));
                }
            }
        }

        public bool IsDefaultConsole
        {
            get => _isDefaultConsole;
            set
            {
                if (SetProperty(ref _isDefaultConsole, value))
                {
                    OnPropertyChanged(nameof(BorderBrush));
                }
            }
        }

        public string BorderBrush => IsDefaultConsole ? "#0078D4" : "#22FFFFFF";

        /// <summary>Fluent vector icon for the device type (renders correctly in every theme, unlike emoji).</summary>
        private string? _customIcon;

        /// <summary>Icon chosen by the user in Settings → Devices ("Speaker"/"Microphone" = automatic).</summary>
        public string? CustomIcon
        {
            get => _customIcon;
            set
            {
                if (SetProperty(ref _customIcon, value))
                {
                    OnPropertyChanged(nameof(Symbol));
                }
            }
        }

        public Wpf.Ui.Controls.SymbolRegular Symbol => CustomIcon switch
        {
            "Headset" => Wpf.Ui.Controls.SymbolRegular.Headset24,
            "Headphones" => Wpf.Ui.Controls.SymbolRegular.Headphones24,
            "Speakers" => Wpf.Ui.Controls.SymbolRegular.Speaker224,
            "Monitor" => Wpf.Ui.Controls.SymbolRegular.Desktop24,
            "TV" => Wpf.Ui.Controls.SymbolRegular.DesktopSpeaker24,
            "Mic" => Wpf.Ui.Controls.SymbolRegular.Mic24,
            "Studio Mic" => Wpf.Ui.Controls.SymbolRegular.MicRecord24,
            _ => AutoSymbol,
        };

        private Wpf.Ui.Controls.SymbolRegular AutoSymbol => HardwareIcon switch
        {
            "🎙️" => Wpf.Ui.Controls.SymbolRegular.Mic24,
            "🎧" => Wpf.Ui.Controls.SymbolRegular.Headphones24,
            "📺" => Wpf.Ui.Controls.SymbolRegular.DesktopSpeaker24,
            _ => Wpf.Ui.Controls.SymbolRegular.Speaker224,
        };

        public Wpf.Ui.Controls.SymbolRegular MuteSymbol => DataFlow == EDataFlow.eCapture
            ? ((IsMuted || MasterVolumePercent <= 0) ? Wpf.Ui.Controls.SymbolRegular.MicOff24 : Wpf.Ui.Controls.SymbolRegular.Mic24)
            : ((IsMuted || MasterVolumePercent <= 0) ? Wpf.Ui.Controls.SymbolRegular.SpeakerMute24 : Wpf.Ui.Controls.SymbolRegular.Speaker224);

        public bool IsSilent => IsMuted || MasterVolumePercent <= 0;

        public string HardwareIcon
        {
            get
            {
                if (DataFlow == EDataFlow.eCapture) return "🎙️";
                if (IsBluetooth) return "🎧";
                string name = (DisplayName ?? "").ToLowerInvariant();
                if (name.Contains("headphone") || name.Contains("headset") || name.Contains("tai nghe") || name.Contains("earphone") || name.Contains("airpod") || name.Contains("buds"))
                    return "🎧";
                if (name.Contains("hdmi") || name.Contains("displayport") || name.Contains("tv") || name.Contains("monitor") || name.Contains("nvidia") || name.Contains("amd") || name.Contains("intel(r) display"))
                    return "📺";
                return "🔊";
            }
        }

        public float MasterVolume
        {
            get => _masterVolume;
            set
            {
                if (SetProperty(ref _masterVolume, value))
                {
                    OnPropertyChanged(nameof(MasterVolumePercent));
                    OnPropertyChanged(nameof(MasterVolumePercentText));
                    OnPropertyChanged(nameof(MuteIcon));
                    OnPropertyChanged(nameof(MuteSymbol));
                    OnPropertyChanged(nameof(IsSilent));
                    OnPropertyChanged(nameof(VolumeTextColor));
                }
            }
        }

        public double MasterVolumePercent
        {
            get => Math.Clamp(Math.Round(MasterVolume * 100.0), 0, 100);
            set
            {
                MasterVolume = (float)Math.Clamp(value / 100.0, 0.0, 1.0);
                OnPropertyChanged(nameof(MasterVolumePercent));
                OnPropertyChanged(nameof(MasterVolumePercentText));
                OnPropertyChanged(nameof(MuteIcon));
                OnPropertyChanged(nameof(VolumeTextColor));
            }
        }

        public float PeakValue
        {
            get => _peakValue;
            set => SetProperty(ref _peakValue, value);
        }

        private double _maxPercent = 100;

        /// <summary>Pro: the device's volume limit; the flyout slider ends here.</summary>
        public double MaxPercent
        {
            get => _maxPercent;
            set => SetProperty(ref _maxPercent, value);
        }

        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                if (SetProperty(ref _isMuted, value))
                {
                    OnPropertyChanged(nameof(MuteIcon));
                    OnPropertyChanged(nameof(MuteSymbol));
                    OnPropertyChanged(nameof(IsSilent));
                    OnPropertyChanged(nameof(MasterVolumePercentText));
                    OnPropertyChanged(nameof(VolumeTextColor));
                }
            }
        }

        public string MasterVolumePercentText => (IsMuted || MasterVolumePercent <= 0) ? Loc.Get("Common_Muted") : $"{(int)MasterVolumePercent}%";
        public string MuteIcon => (IsMuted || MasterVolumePercent <= 0) ? "🔇" : "🔊";
        public string VolumeTextColor => (IsMuted || MasterVolumePercent <= 0) ? "#34D399" : "#4CC2FF";

        public bool IsBluetooth
        {
            get => _isBluetooth;
            set
            {
                if (SetProperty(ref _isBluetooth, value))
                {
                    OnPropertyChanged(nameof(Symbol));
                    OnPropertyChanged(nameof(HasBatteryInfo));
                    OnPropertyChanged(nameof(BatteryText));
                }
            }
        }

        public int? BatteryLevelPercent
        {
            get => _batteryLevelPercent;
            set
            {
                if (SetProperty(ref _batteryLevelPercent, value))
                {
                    OnPropertyChanged(nameof(HasBatteryInfo));
                    OnPropertyChanged(nameof(BatteryText));
                }
            }
        }

        public bool HasBatteryInfo => IsBluetooth && BatteryLevelPercent.HasValue;
        public string BatteryText => HasBatteryInfo ? $"{BatteryLevelPercent}%" : "";
    }

    public class FlyoutViewModel : ViewModelBase, IDisposable
    {
        private readonly IAudioDeviceService _deviceService;
        private readonly IAudioSessionService _sessionService;
        private readonly IAudioRoutingService _routingService;
        private readonly ILicenseService? _licenseService;
        private readonly ISpatialAudioService? _spatialAudioService;
        private readonly AppSettings? _settings;
        private readonly Action<Action> _dispatcher;
        private readonly bool _applyVolumeSynchronously;
        private readonly EventHandler<QuickAudioSwitcher.Core.Models.LicenseStatus>? _licenseChangedHandler;
        private readonly EventHandler? _languageChangedHandler;
        private readonly EventHandler<bool>? _spatialAudioChangedHandler;
        private readonly IChatMixEngine? _chatMixEngine;
        private readonly EventHandler<ChatMixState>? _chatMixChangedHandler;
        private float _cachedChatMixBalance;
        private float? _pendingChatMixBalance;
        private bool _chatMixWriterRunning;
        private readonly object _chatMixWriteLock = new object();
        private bool _disposed;
        private bool _isCompactMode;
        private string? _softUnlockMessage;
        private bool _showSoftUnlockButton;
        private bool _chatMixUseGranted;
        private bool _perAppMixerUseGranted;

        public event EventHandler? RequestPaywall;
        public bool IsPro => _licenseService == null || _licenseService.IsPro;
        public bool IsTrialActive => _licenseService != null && _licenseService.IsTrialActive;
        public string TrialBadgeText => IsTrialActive
            ? Loc.Format("Trial_ActiveBadgeFormat", Math.Max(1, _licenseService!.DaysRemainingInTrial))
            : "";

        public string? SoftUnlockMessage
        {
            get => _softUnlockMessage;
            private set
            {
                if (SetProperty(ref _softUnlockMessage, value))
                {
                    OnPropertyChanged(nameof(HasSoftUnlockPrompt));
                }
            }
        }

        public bool HasSoftUnlockPrompt => !string.IsNullOrWhiteSpace(SoftUnlockMessage);

        public bool ShowSoftUnlockButton
        {
            get => _showSoftUnlockButton;
            private set => SetProperty(ref _showSoftUnlockButton, value);
        }

        public void DismissSoftUnlockPrompt()
        {
            SoftUnlockMessage = null;
            ShowSoftUnlockButton = false;
        }

        public void ResetSessionSoftTrialGrants()
        {
            _chatMixUseGranted = false;
            _perAppMixerUseGranted = false;
        }

        public bool EnsureFlyoutProFeature(ProFeature feature, string featureLocKey)
        {
            if (_licenseService == null || _licenseService.IsPro)
            {
                DismissSoftUnlockPrompt();
                return true;
            }

            if (feature == ProFeature.ChatMix && _chatMixUseGranted) return true;
            if (feature == ProFeature.PerAppMixer && _perAppMixerUseGranted) return true;

            if (_licenseService.TryConsumeFreeUse(feature))
            {
                if (feature == ProFeature.ChatMix) _chatMixUseGranted = true;
                else if (feature == ProFeature.PerAppMixer) _perAppMixerUseGranted = true;

                int remaining = _licenseService.GetRemainingFreeUses(feature);
                SoftUnlockMessage = Loc.Format("Pro_FreeTriesLeftFormat", remaining);
                ShowSoftUnlockButton = remaining == 0;
                return true;
            }

            SoftUnlockMessage = Loc.Format("Pro_SoftUnlockMessageFormat", Loc.Get(featureLocKey));
            ShowSoftUnlockButton = true;
            return false;
        }

        public bool IsCompactMode
        {
            get => _isCompactMode;
            set
            {
                if (SetProperty(ref _isCompactMode, value))
                {
                    OnPropertyChanged(nameof(CompactModeIcon));
                    OnPropertyChanged(nameof(CompactModeSymbol));
                    OnPropertyChanged(nameof(CompactModeTooltip));
                    OnPropertyChanged(nameof(ShowApplicationsSection));
                    if (_settings != null)
                    {
                        _settings.General.IsFlyoutCompactMode = value;
                    }
                }
            }
        }

        public bool ShowApplicationsSection => !IsCompactMode;
        public string CompactModeIcon => IsCompactMode ? "↕️" : "↔️";
        public Wpf.Ui.Controls.SymbolRegular CompactModeSymbol => IsCompactMode ? Wpf.Ui.Controls.SymbolRegular.ArrowMaximize24 : Wpf.Ui.Controls.SymbolRegular.ArrowMinimize24;
        public string CompactModeTooltip => Loc.Get(IsCompactMode ? "Flyout_ExpandTooltip" : "Flyout_CompactTooltip");

        public bool HasChatMix => _chatMixEngine != null;

        public float ChatMixBalance
        {
            get => _cachedChatMixBalance;
            set
            {
                if (Math.Abs(_cachedChatMixBalance - value) <= 0.0001f) return;
                if (!EnsureFlyoutProFeature(ProFeature.ChatMix, "Pro_FeatureChatMix"))
                {
                    NotifyChatMixProperties();
                    return;
                }

                _cachedChatMixBalance = value;
                NotifyChatMixProperties();

                if (_chatMixEngine == null || _disposed) return;

                if (_applyVolumeSynchronously)
                {
                    try { _chatMixEngine.SetBalance(value); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    return;
                }

                lock (_chatMixWriteLock)
                {
                    _pendingChatMixBalance = value;
                    if (_chatMixWriterRunning) return;
                    _chatMixWriterRunning = true;
                }

                System.Threading.Tasks.Task.Run(() =>
                {
                    while (true)
                    {
                        float target;
                        lock (_chatMixWriteLock)
                        {
                            if (_disposed || !_pendingChatMixBalance.HasValue)
                            {
                                _chatMixWriterRunning = false;
                                return;
                            }
                            target = _pendingChatMixBalance.Value;
                            _pendingChatMixBalance = null;
                        }
                        try { _chatMixEngine.SetBalance(target); }
                        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                        System.Threading.Thread.Sleep(15);
                    }
                });
            }
        }

        public int ChatMixGamePercent => (int)Math.Round(ChatMixEngine.CalculateScales(_cachedChatMixBalance).GameScale * 100f);

        public int ChatMixChatPercent => (int)Math.Round(ChatMixEngine.CalculateScales(_cachedChatMixBalance).ChatScale * 100f);

        public string ChatMixText => $"🎮 {ChatMixGamePercent}% · {ChatMixChatPercent}% 🎧";

        public void ResetChatMix()
        {
            ChatMixBalance = 0.0f;
        }

        private void NotifyChatMixProperties()
        {
            OnPropertyChanged(nameof(ChatMixBalance));
            OnPropertyChanged(nameof(ChatMixGamePercent));
            OnPropertyChanged(nameof(ChatMixChatPercent));
            OnPropertyChanged(nameof(ChatMixText));
        }

        public bool IsSpatialAudioEnabled => _spatialAudioService?.IsSpatialAudioEnabled ?? false;
        public string SpatialAudioStatusText => Loc.Get(IsSpatialAudioEnabled ? "Flyout_SpatialOn" : "Flyout_SpatialOff");

        private bool _isPinned;
        public bool IsPinned
        {
            get => _isPinned;
            set
            {
                if (SetProperty(ref _isPinned, value))
                {
                    OnPropertyChanged(nameof(PinIcon));
                    OnPropertyChanged(nameof(PinSymbol));
                    OnPropertyChanged(nameof(PinTooltip));
                }
            }
        }

        public string PinIcon => IsPinned ? "📌" : "📍";
        public Wpf.Ui.Controls.SymbolRegular PinSymbol => IsPinned ? Wpf.Ui.Controls.SymbolRegular.PinOff24 : Wpf.Ui.Controls.SymbolRegular.Pin24;
        public string PinTooltip => Loc.Get(IsPinned ? "Flyout_UnpinTooltip" : "Flyout_PinTooltip");

        public void TogglePin()
        {
            IsPinned = !IsPinned;
        }

        public ObservableCollection<DeviceViewModel> OutputDevices { get; } = [];
        public ObservableCollection<DeviceViewModel> InputDevices { get; } = [];
        public ObservableCollection<FlyoutSessionViewModel> Sessions { get; } = [];
        public ObservableCollection<RoutingDeviceOption> MasterPlaybackRoutes { get; } = [];

        public int ActiveAppsCount => Sessions.Count;
        public string ActiveAppsCountText => Loc.Format("Flyout_ActiveApps", Sessions.Count);
        public bool ShowProUpsell => !IsPro;
        public bool HasNoSessions => Sessions.Count == 0;

        private bool _isLoadingDevices;
        public bool IsLoadingDevices
        {
            get => _isLoadingDevices;
            private set
            {
                if (SetProperty(ref _isLoadingDevices, value))
                {
                    OnPropertyChanged(nameof(HasNoOutputDevices));
                    OnPropertyChanged(nameof(HasNoInputDevices));
                }
            }
        }

        public bool HasNoOutputDevices => !IsLoadingDevices && OutputDevices.Count == 0;
        public bool HasNoInputDevices => !IsLoadingDevices && InputDevices.Count == 0;
        public bool AlwaysShowAudioFormat => _settings?.General.AlwaysShowAudioFormat == true && IsPro;

        public async System.Threading.Tasks.Task LoadDeviceFormatAsync(DeviceViewModel? device)
        {
            if (_disposed || device == null || device.FormatLoadAttempted) return;
            device.FormatLoadAttempted = true;
            try
            {
                var info = await _deviceService.GetDeviceFormatAsync(device.Id);
                if (_disposed || info == null) return;
                _dispatcher(() =>
                {
                    if (_disposed) return;
                    if (IsPro)
                    {
                        device.AudioFormatLabel = info.DisplayLabel;
                        device.IsFormatProHint = false;
                    }
                    else
                    {
                        device.AudioFormatLabel = info.DisplayLabel;
                        device.IsFormatProHint = true;
                    }
                });
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        public FlyoutViewModel(
            IAudioDeviceService deviceService,
            IAudioSessionService sessionService,
            IAudioRoutingService routingService,
            ILicenseService? licenseService = null,
            ISpatialAudioService? spatialAudioService = null,
            AppSettings? settings = null,
            Action<Action>? dispatcher = null,
            IChatMixEngine? chatMixEngine = null)
        {
            _deviceService = deviceService ?? throw new ArgumentNullException(nameof(deviceService));
            _sessionService = sessionService ?? throw new ArgumentNullException(nameof(sessionService));
            _routingService = routingService ?? throw new ArgumentNullException(nameof(routingService));
            _licenseService = licenseService;
            _spatialAudioService = spatialAudioService;
            _settings = settings;
            _chatMixEngine = chatMixEngine;

            if (_settings != null)
            {
                _isCompactMode = _settings.General.IsFlyoutCompactMode;
            }

            // Tests pass a synchronous dispatcher: then volume writes apply immediately so assertions see them.
            _applyVolumeSynchronously = dispatcher != null;
            _dispatcher = dispatcher ?? (action =>
            {
                if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
                {
                    Application.Current.Dispatcher.BeginInvoke(action);
                }
                else
                {
                    action();
                }
            });

            if (_licenseService != null)
            {
                _licenseChangedHandler = (s, e) =>
                {
                    _dispatcher(() =>
                    {
                        OnPropertyChanged(nameof(IsPro));
                        OnPropertyChanged(nameof(ShowProUpsell));
                        OnPropertyChanged(nameof(IsTrialActive));
                        OnPropertyChanged(nameof(TrialBadgeText));
                        RefreshSessions();
                    });
                };
                _licenseService.LicenseChanged += _licenseChangedHandler;
            }

            _languageChangedHandler = (s, e) =>
            {
                _dispatcher(() =>
                {
                    OnPropertyChanged(nameof(TrialBadgeText));
                    OnPropertyChanged(nameof(ActiveAppsCountText));
                    OnPropertyChanged(nameof(CompactModeTooltip));
                    OnPropertyChanged(nameof(PinTooltip));
                    OnPropertyChanged(nameof(SpatialAudioStatusText));
                });
            };
            Loc.Instance.LanguageChanged += _languageChangedHandler;

            if (_spatialAudioService != null)
            {
                _spatialAudioChangedHandler = (s, e) =>
                {
                    _dispatcher(() =>
                    {
                        OnPropertyChanged(nameof(IsSpatialAudioEnabled));
                        OnPropertyChanged(nameof(SpatialAudioStatusText));
                    });
                };
                _spatialAudioService.SpatialAudioChanged += _spatialAudioChangedHandler;
            }

            if (_chatMixEngine != null)
            {
                _cachedChatMixBalance = _chatMixEngine.Balance;
                _chatMixChangedHandler = (s, e) =>
                {
                    _dispatcher(() =>
                    {
                        _cachedChatMixBalance = e.Balance;
                        NotifyChatMixProperties();
                    });
                };
                _chatMixEngine.BalanceChanged += _chatMixChangedHandler;
            }

            _deviceService.DevicesChanged += OnDevicesChanged;
            _deviceService.DefaultDeviceChanged += OnDefaultDeviceChanged;
            _deviceService.DeviceVolumeChanged += OnDeviceVolumeChanged;
            _deviceService.DeviceOperationFailed += OnDeviceOperationFailed;
            _sessionService.SessionsChanged += OnSessionsChanged;
            _sessionService.SessionVolumeChanged += OnSessionVolumeChanged;
            _routingService.ProcessRouteChanged += OnProcessRouteChanged;

            Refresh();
        }

        public void ToggleSpatialAudio()
        {
            if (_spatialAudioService != null)
            {
                _spatialAudioService.ToggleSpatialAudio();
                OnPropertyChanged(nameof(IsSpatialAudioEnabled));
                OnPropertyChanged(nameof(SpatialAudioStatusText));
            }
        }

        public void ToggleCompactMode()
        {
            IsCompactMode = !IsCompactMode;
        }

        public void UpdatePeakMeters()
        {
            if (_disposed) return;
            try
            {
                var activeSessions = _sessionService.GetActiveSessions();
                float highestSessionPeak = 0f;
                foreach (var s in activeSessions)
                {
                    var vm = Sessions.FirstOrDefault(x => x.GroupKey == s.GroupKey);
                    if (vm != null)
                    {
                        vm.PeakValue = s.PeakValue;
                    }
                    if (s.PeakValue > highestSessionPeak)
                    {
                        highestSessionPeak = s.PeakValue;
                    }
                }

                // Real endpoint meters (falls back to the loudest app when the endpoint reports nothing).
                var defaultOutput = OutputDevices.FirstOrDefault(d => d.IsDefaultConsole);
                if (defaultOutput != null)
                {
                    // Session peaks are already smoothed by the session service; only smooth the raw endpoint value.
                    float endpoint = _deviceService.GetDevicePeak(defaultOutput.Id);
                    defaultOutput.PeakValue = endpoint > 0f
                        ? AudioMath.SmoothPeakValue(endpoint, defaultOutput.PeakValue)
                        : highestSessionPeak;
                }

                var defaultInput = InputDevices.FirstOrDefault(d => d.IsDefaultConsole);
                if (defaultInput != null)
                {
                    float mic = defaultInput.IsMuted ? 0f : _deviceService.GetDevicePeak(defaultInput.Id);
                    defaultInput.PeakValue = AudioMath.SmoothPeakValue(mic, defaultInput.PeakValue);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private bool _holdsPeakMonitoring;

        public void StartPeakMonitoring()
        {
            if (_holdsPeakMonitoring) return;
            _holdsPeakMonitoring = true;
            _sessionService?.StartPeakMonitoring();
        }

        public void StopPeakMonitoring()
        {
            if (!_holdsPeakMonitoring) return;
            _holdsPeakMonitoring = false;
            _sessionService?.StopPeakMonitoring();
        }

        /// <summary>
        /// Called on every slider move: the row updates immediately, the COM write is queued (latest value wins)
        /// so the UI thread never blocks on the audio stack.
        /// </summary>
        public void SetMasterVolume(string deviceId, float volume)
        {
            // The slider reports every value change, including the ones we make ourselves when the volume was changed
            // elsewhere (Windows keys, tray mixer). Those must not be written back to the device.
            if (_applyingExternalVolume) return;
            volume = Math.Clamp(volume, 0f, 1f);
            _lastLocalVolumeWrite[deviceId] = Environment.TickCount64;
            var dev = OutputDevices.FirstOrDefault(d => d.Id == deviceId);
            if (dev != null)
            {
                dev.MasterVolume = volume;
                dev.IsMuted = volume <= 0.0001f;
            }
            QueueMasterVolumeWrite(deviceId, volume);
        }

        public Action<string, EDataFlow>? ManualDeviceSwitch { get; set; }

        public void SetDefaultOutputDevice(string deviceId)
        {
            if (ManualDeviceSwitch != null) ManualDeviceSwitch(deviceId, EDataFlow.eRender);
            else DeviceSwitch.SetOutput(_deviceService, deviceId, _settings?.Devices.KeepCommunicationsLinked ?? true);
            RefreshDevices();
        }

        public void SetDefaultInputDevice(string deviceId)
        {
            if (ManualDeviceSwitch != null) ManualDeviceSwitch(deviceId, EDataFlow.eCapture);
            else DeviceSwitch.SetInput(_deviceService, deviceId);
            RefreshDevices();
        }

        public void ToggleMasterMute(string deviceId)
        {
            if (_disposed) return;
            try
            {
                var dev = OutputDevices.FirstOrDefault(d => d.Id == deviceId) ?? InputDevices.FirstOrDefault(d => d.Id == deviceId);
                bool nextMuted = dev != null ? !dev.IsMuted : true;
                _deviceService.SetMasterMute(deviceId, nextMuted);
                if (dev != null)
                {
                    dev.IsMuted = nextMuted;
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private readonly Dictionary<string, float> _pendingSessionWrites = new(StringComparer.OrdinalIgnoreCase);
        private bool _sessionWriterRunning;

        /// <summary>Per-app volume: instant UI, coalesced background COM writes (latest value per app wins).</summary>
        public void SetSessionVolume(string groupKey, float linear)
        {
            if (_applyingExternalVolume || _disposed) return;
            var session = Sessions.FirstOrDefault(s => s.GroupKey == groupKey);
            if (session == null) return;

            if (!EnsureFlyoutProFeature(ProFeature.PerAppMixer, "Pro_FeaturePerAppMixer"))
            {
                // Revert UI slider back to actual session volume
                var actual = _sessionService.GetActiveSessions().FirstOrDefault(s => s.GroupKey == groupKey);
                if (actual != null)
                {
                    _applyingExternalVolume = true;
                    try { session.Volume = actual.Volume; }
                    finally { _applyingExternalVolume = false; }
                }
                return;
            }

            session.Volume = linear;

            if (_applyVolumeSynchronously)
            {
                try { _sessionService.SetSessionVolume(groupKey, linear); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                return;
            }

            lock (_volumeWriteLock)
            {
                _pendingSessionWrites[groupKey] = linear;
                if (_sessionWriterRunning) return;
                _sessionWriterRunning = true;
            }

            System.Threading.Tasks.Task.Run(() =>
            {
                while (true)
                {
                    KeyValuePair<string, float>[] batch;
                    lock (_volumeWriteLock)
                    {
                        if (_disposed || _pendingSessionWrites.Count == 0)
                        {
                            _sessionWriterRunning = false;
                            return;
                        }
                        batch = _pendingSessionWrites.ToArray();
                        _pendingSessionWrites.Clear();
                    }
                    foreach (var (key, value) in batch)
                    {
                        try { _sessionService.SetSessionVolume(key, value); }
                        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    }
                    System.Threading.Thread.Sleep(15);
                }
            });
        }

        public void SetSessionMute(string groupKey, bool isMuted)
        {
            if (_disposed) return;
            if (!EnsureFlyoutProFeature(ProFeature.PerAppMixer, "Pro_FeaturePerAppMixer"))
            {
                return;
            }

            try
            {
                var session = Sessions.FirstOrDefault(s => s.GroupKey == groupKey);
                if (session != null)
                {
                    session.IsMuted = isMuted;
                    _sessionService.SetSessionMute(groupKey, isMuted);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        public void Refresh()
        {
            RefreshDevices();
            RefreshSessions();
        }

        private void OnDevicesChanged(object? sender, EventArgs e)
        {
            _dispatcher(() =>
            {
                RefreshDevices();
                SyncAllSessionRoutes();
            });
        }

        private void OnDefaultDeviceChanged(object? sender, (string DeviceId, ERole Role) e)
        {
            _dispatcher(() =>
            {
                RefreshDevices();
            });
        }

        private void OnDeviceOperationFailed(object? sender, (string Operation, string DeviceId, int HResult) e)
        {
            _dispatcher(() =>
            {
                // H-10: Re-sync slider/mute state from actual COM endpoint after any failed write.
                _lastLocalVolumeWrite.Remove(e.DeviceId);
                RefreshDevices();
            });
        }

        // ---------- volume changed somewhere else (Windows keys, tray mixer, another app) ----------

        private bool _applyingExternalVolume;                       // UI thread only
        private readonly Dictionary<string, long> _lastLocalVolumeWrite = new(StringComparer.OrdinalIgnoreCase);
        private const long LocalEchoWindowMs = 600;

        /// <summary>
        /// Keeps the sliders in step with the real device volume. Ignored while the user drags a slider, and for a
        /// short moment after our own writes (the echo of a value we just set must not pull the slider backwards).
        /// </summary>
        private void OnDeviceVolumeChanged(object? sender, (string DeviceId, float Volume, bool IsMuted) e)
        {
            _dispatcher(() =>
            {
                if (IsUserAdjustingVolume) return;
                if (_lastLocalVolumeWrite.TryGetValue(e.DeviceId, out long at) && Environment.TickCount64 - at < LocalEchoWindowMs) return;

                var dev = OutputDevices.Concat(InputDevices)
                    .FirstOrDefault(d => string.Equals(d.Id, e.DeviceId, StringComparison.OrdinalIgnoreCase));
                if (dev == null) return;

                _applyingExternalVolume = true;
                try
                {
                    dev.MasterVolume = e.Volume;
                    dev.IsMuted = e.IsMuted;
                }
                finally { _applyingExternalVolume = false; }
            });
        }

        private void OnSessionsChanged(object? sender, EventArgs e)
        {
            _dispatcher(RefreshSessions);
        }

        private void OnSessionVolumeChanged(object? sender, (string GroupKey, float Volume, bool IsMuted) e)
        {
            _dispatcher(() =>
            {
                var session = Sessions.FirstOrDefault(s => s.GroupKey == e.GroupKey);
                if (session != null && !IsUserAdjustingVolume)
                {
                    _applyingExternalVolume = true;
                    try
                    {
                        session.Volume = e.Volume;
                        session.IsMuted = e.IsMuted;
                    }
                    finally { _applyingExternalVolume = false; }
                }
            });
        }

        private void OnProcessRouteChanged(object? sender, (string ProcessNameOrGroup, string? DeviceId) e)
        {
            _dispatcher(() =>
            {
                foreach (var session in Sessions)
                {
                    if (string.Equals(session.ProcessName, e.ProcessNameOrGroup, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(session.GroupKey, e.ProcessNameOrGroup, StringComparison.OrdinalIgnoreCase))
                    {
                        session.SyncRoutedEndpoint(e.DeviceId);
                    }
                }
            });
        }

        /// <summary>
        /// Updates the device lists in place (existing rows keep their controls, so a slider being dragged is never
        /// destroyed and re-created). Hidden devices are not shown. While the user is dragging a volume slider the
        /// refresh is deferred until the drag ends.
        /// </summary>
        public void RefreshDevices()
        {
            if (_disposed) return;
            if (IsUserAdjustingVolume)
            {
                _refreshDeferredWhileAdjusting = true;
                return;
            }

            try
            {
                var renders = _deviceService.GetActiveDevices(EDataFlow.eRender).Where(d => !d.IsHidden).ToList();
                var captures = _deviceService.GetActiveDevices(EDataFlow.eCapture).Where(d => !d.IsHidden).ToList();
                _applyingExternalVolume = true; // values come from the devices; the sliders must not echo them back
                try
                {
                    SyncDeviceList(OutputDevices, renders, EDataFlow.eRender, MaxPercentFor);
                    SyncDeviceList(InputDevices, captures, EDataFlow.eCapture, _ => 100);
                }
                finally { _applyingExternalVolume = false; }

                // Refresh Master Playback Routes: (Default) + Renders
                MasterPlaybackRoutes.Clear();
                MasterPlaybackRoutes.Add(RoutingDeviceOption.CreateDefault());
                foreach (var d in renders)
                {
                    MasterPlaybackRoutes.Add(RoutingDeviceOption.FromDeviceInfo(d));
                }

                OnPropertyChanged(nameof(HasNoOutputDevices));
                OnPropertyChanged(nameof(HasNoInputDevices));

                if (AlwaysShowAudioFormat)
                {
                    foreach (var vm in OutputDevices) _ = LoadDeviceFormatAsync(vm);
                    foreach (var vm in InputDevices) _ = LoadDeviceFormatAsync(vm);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private double MaxPercentFor(string deviceId)
        {
            if (_licenseService != null && !_licenseService.IsPro) return 100;
            var caps = _settings?.Devices.DeviceVolumeCaps;
            if (caps != null)
            {
                foreach (var pair in caps)
                    if (string.Equals(pair.Key, deviceId, StringComparison.OrdinalIgnoreCase) && pair.Value is >= 1 and < 100)
                        return pair.Value;
            }
            return 100;
        }

        private static void SyncDeviceList(ObservableCollection<DeviceViewModel> target, IReadOnlyList<AudioDeviceInfo> source, EDataFlow flow, Func<string, double> maxPercentFor)
        {
            for (int i = target.Count - 1; i >= 0; i--)
            {
                if (!source.Any(d => string.Equals(d.Id, target[i].Id, StringComparison.OrdinalIgnoreCase)))
                    target.RemoveAt(i);
            }

            var duplicateNames = source
                .GroupBy(d => d.DisplayName ?? "", StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            for (int index = 0; index < source.Count; index++)
            {
                var d = source[index];
                var vm = target.FirstOrDefault(x => string.Equals(x.Id, d.Id, StringComparison.OrdinalIgnoreCase));
                if (vm == null)
                {
                    vm = new DeviceViewModel { Id = d.Id, DataFlow = flow };
                    target.Insert(Math.Min(index, target.Count), vm);
                }
                else
                {
                    int current = target.IndexOf(vm);
                    if (current != index && index < target.Count) target.Move(current, index);
                }

                vm.DisplayName = d.DisplayName;
                vm.InterfaceName = d.InterfaceName;
                vm.ShowInterfaceSubLabel = !string.IsNullOrWhiteSpace(d.InterfaceName)
                    && duplicateNames.Contains(d.DisplayName ?? "");
                vm.IsDefaultConsole = d.IsDefaultConsole;
                vm.MasterVolume = d.MasterVolume;
                vm.IsMuted = d.IsMuted;
                vm.IsBluetooth = d.IsBluetooth;
                vm.BatteryLevelPercent = d.BatteryLevelPercent;
                vm.CustomIcon = d.CustomIcon;
                vm.MaxPercent = maxPercentFor(d.Id);
            }
        }

        // ---------- master volume: instant UI, coalesced COM writes ----------

        private readonly object _volumeWriteLock = new();
        private (string DeviceId, float Volume)? _pendingVolumeWrite;
        private bool _volumeWriterRunning;
        private bool _refreshDeferredWhileAdjusting;
        private bool _isUserAdjustingVolume;

        /// <summary>True while the user drags a volume slider (set by the view). Device refreshes wait until it ends.</summary>
        public bool IsUserAdjustingVolume
        {
            get => _isUserAdjustingVolume;
            set
            {
                if (_isUserAdjustingVolume == value) return;
                _isUserAdjustingVolume = value;
                if (!value && _refreshDeferredWhileAdjusting)
                {
                    _refreshDeferredWhileAdjusting = false;
                    RefreshDevices();
                }
            }
        }

        private void QueueMasterVolumeWrite(string deviceId, float volume)
        {
            if (_applyVolumeSynchronously)
            {
                ApplyMasterVolume(deviceId, volume);
                return;
            }

            lock (_volumeWriteLock)
            {
                _pendingVolumeWrite = (deviceId, volume);
                if (_volumeWriterRunning) return;
                _volumeWriterRunning = true;
            }

            System.Threading.Tasks.Task.Run(() =>
            {
                while (true)
                {
                    (string DeviceId, float Volume) next;
                    lock (_volumeWriteLock)
                    {
                        if (_disposed || _pendingVolumeWrite == null)
                        {
                            _volumeWriterRunning = false;
                            return;
                        }
                        next = _pendingVolumeWrite.Value;
                        _pendingVolumeWrite = null;
                    }
                    try
                    {
                        ApplyMasterVolume(next.DeviceId, next.Volume);
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogSwallowed(ex);
                    }
                    System.Threading.Thread.Sleep(15); // ~60 writes/s max; intermediate values are skipped
                }
            });
        }

        private void ApplyMasterVolume(string deviceId, float volume)
        {
            _deviceService.SetMasterVolume(deviceId, volume); // also unmutes when volume > 0
            if (volume <= 0.0001f)
            {
                _deviceService.SetMasterMute(deviceId, true); // 0% = muted, like the Windows volume flyout
            }
        }

        public void RefreshSessions()
        {
            if (_disposed) return;
            try
            {
                var activeSessions = _sessionService.GetActiveSessions();
                var existingMap = Sessions.GroupBy(s => s.GroupKey, StringComparer.OrdinalIgnoreCase)
                                          .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                var currentRoutes = _routingService.GetActiveRoutes();

                var updatedList = new List<FlyoutSessionViewModel>();

                foreach (var s in activeSessions)
                {
                    string? currentRoute = null;
                    if (currentRoutes.TryGetValue(s.ProcessName, out var r1)) currentRoute = r1;
                    else if (currentRoutes.TryGetValue(s.GroupKey, out var r2)) currentRoute = r2;
                    else currentRoute = _routingService.GetProcessRoute(s.ProcessName) ?? _routingService.GetProcessRoute(s.GroupKey);

                    if (existingMap.TryGetValue(s.GroupKey, out var existingVm))
                    {
                        existingVm.Volume = s.Volume;
                        existingVm.IsMuted = s.IsMuted;
                        existingVm.UpdateAvailableDevices(MasterPlaybackRoutes, currentRoute);
                        updatedList.Add(existingVm);
                    }
                    else
                    {
                        var newVm = new FlyoutSessionViewModel(
                            _routingService,
                            _licenseService,
                            () => RequestPaywall?.Invoke(this, EventArgs.Empty),
                            onTryConsumePerAppMixer: () => EnsureFlyoutProFeature(ProFeature.PerAppMixer, "Pro_FeaturePerAppMixer"))
                        {
                            GroupKey = s.GroupKey,
                            ProcessName = s.ProcessName,
                            DisplayName = s.DisplayName,
                            ProcessId = (uint)s.PrimaryProcessId,
                            Icon = s.GroupKey.StartsWith('#') ? null : AppIconProvider.GetIcon(s.IconPath, s.PrimaryProcessId),
                            Volume = s.Volume,
                            IsMuted = s.IsMuted,
                            PeakValue = s.PeakValue
                        };
                        newVm.UpdateAvailableDevices(MasterPlaybackRoutes, currentRoute);
                        updatedList.Add(newVm);
                    }
                }

                // Diff & patch in-place to preserve UI controls and prevent slider flicker
                var toRemove = Sessions.Where(s => !updatedList.Any(u => u.GroupKey == s.GroupKey)).ToList();
                foreach (var item in toRemove)
                {
                    Sessions.Remove(item);
                }

                for (int i = 0; i < updatedList.Count; i++)
                {
                    var target = updatedList[i];
                    int existingIdx = -1;
                    for (int j = 0; j < Sessions.Count; j++)
                    {
                        if (Sessions[j].GroupKey == target.GroupKey)
                        {
                            existingIdx = j;
                            break;
                        }
                    }

                    if (existingIdx == -1)
                    {
                        Sessions.Insert(Math.Min(i, Sessions.Count), target);
                    }
                    else if (existingIdx != i)
                    {
                        Sessions.Move(existingIdx, i);
                    }
                }

                OnPropertyChanged(nameof(ActiveAppsCount));
                OnPropertyChanged(nameof(ActiveAppsCountText));
                OnPropertyChanged(nameof(HasNoSessions));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void SyncAllSessionRoutes()
        {
            if (_disposed) return;
            try
            {
                var currentRoutes = _routingService.GetActiveRoutes();
                foreach (var session in Sessions)
                {
                    string? route = null;
                    if (currentRoutes.TryGetValue(session.ProcessName, out var r1)) route = r1;
                    else if (currentRoutes.TryGetValue(session.GroupKey, out var r2)) route = r2;
                    else route = _routingService.GetProcessRoute(session.ProcessName) ?? _routingService.GetProcessRoute(session.GroupKey);
                    session.UpdateAvailableDevices(MasterPlaybackRoutes, route);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _deviceService.DevicesChanged -= OnDevicesChanged;
            _deviceService.DefaultDeviceChanged -= OnDefaultDeviceChanged;
            _deviceService.DeviceVolumeChanged -= OnDeviceVolumeChanged;
            _deviceService.DeviceOperationFailed -= OnDeviceOperationFailed;
            _sessionService.SessionsChanged -= OnSessionsChanged;
            _sessionService.SessionVolumeChanged -= OnSessionVolumeChanged;
            _routingService.ProcessRouteChanged -= OnProcessRouteChanged;

            if (_licenseService != null && _licenseChangedHandler != null)
            {
                _licenseService.LicenseChanged -= _licenseChangedHandler;
            }
            if (_languageChangedHandler != null)
            {
                Loc.Instance.LanguageChanged -= _languageChangedHandler;
            }
            if (_spatialAudioService != null && _spatialAudioChangedHandler != null)
            {
                _spatialAudioService.SpatialAudioChanged -= _spatialAudioChangedHandler;
            }
            if (_chatMixEngine != null && _chatMixChangedHandler != null)
            {
                _chatMixEngine.BalanceChanged -= _chatMixChangedHandler;
            }

            Sessions.Clear();
            OutputDevices.Clear();
            InputDevices.Clear();
            MasterPlaybackRoutes.Clear();
        }
    }
}
