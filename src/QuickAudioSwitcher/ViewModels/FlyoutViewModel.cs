using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using QuickAudioSwitcher.Core;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.Ui;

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
            "Studio Mic" => Wpf.Ui.Controls.SymbolRegular.Mic24,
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
                    OnPropertyChanged(nameof(IsLowBattery));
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
                    OnPropertyChanged(nameof(IsLowBattery));
                    OnPropertyChanged(nameof(BatteryText));
                }
            }
        }

        public bool HasBatteryInfo => IsBluetooth && BatteryLevelPercent.HasValue;
        public bool IsLowBattery => HasBatteryInfo && BatteryLevelPercent!.Value <= 20;
        public string BatteryText => HasBatteryInfo ? $"{BatteryLevelPercent}%" : "";
    }

    public sealed class AudioDoctorIssueItem
    {
        public AudioDoctorIssue Issue { get; }
        public string Title => Issue.Title;
        public string Detail => Issue.Detail;
        public string FixLabel => Issue.FixLabel;
        public AudioDoctorSeverity Severity => Issue.Severity;

        public AudioDoctorIssueItem(AudioDoctorIssue issue)
        {
            Issue = issue ?? throw new ArgumentNullException(nameof(issue));
        }
    }

    public class FlyoutProfilePillViewModel : ViewModelBase
    {
        private string _id = "";
        private string _name = "";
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

        public bool IsActive
        {
            get => _isActive;
            set => SetProperty(ref _isActive, value);
        }
    }

    public partial class FlyoutViewModel : ViewModelBase, IDisposable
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
        private IAppFocusMixerService? _appFocusMixer;
        private EventHandler? _focusStateChangedHandler;
        private string _appSearchQuery = "";
        private int _totalActiveAppsCount;
        private INowPlayingService? _nowPlaying;
        private EventHandler? _nowPlayingChangedHandler;
        private NowPlayingInfo? _currentMedia;
        private byte[]? _cachedArtBytes;
        private System.Windows.Media.ImageSource? _cachedArtImage;
        private bool _isPresentationPrivacyActive;
        private ISoundEnhancerService? _soundEnhancer;
        private EventHandler<SoundPresetMode>? _soundModeChangedHandler;
        private BluetoothStereoGuardService? _btStereoGuard;
        private EventHandler<(string BluetoothHeadphoneName, string FallbackMicName)>? _btStereoProtectedHandler;
        private PublicSafeModeService? _publicSafeMode;
        private EventHandler<(string Reason, string DeviceName)>? _publicSafeTriggeredHandler;
        private SoundPresetMode _activeSoundMode = SoundPresetMode.Off;
        private SyncedLyricsService? _syncedLyrics;
        private EventHandler<string>? _lyricsUpdatedHandler;
        private Action<bool>? _floatingLyricsPillToggledCallback;
        private System.Windows.Media.Color _albumArtAccentColor = AlbumArtColorExtractor.DefaultDarkAccent;
        private System.Windows.Media.Brush? _nowPlayingBorderBrush;
        private System.Windows.Media.Brush? _nowPlayingGlowBrush;
        private System.Windows.Media.Brush? _nowPlayingVisualizerBrush;
        private double _visBar1 = 3.0;
        private double _visBar2 = 3.0;
        private double _visBar3 = 3.0;
        private double _visBar4 = 3.0;
        private double _visBar5 = 3.0;
        private int _visPhase;
        private IProfileManager? _profileManager;
        private EventHandler<AudioProfile?>? _activeProfileChangedHandler;
        private float _cachedChatMixBalance;
        private float? _pendingChatMixBalance;
        private bool _chatMixWriterRunning;
        private readonly object _chatMixWriteLock = new object();
        private bool _disposed;
        private bool _isCompactMode;
        private string? _softUnlockMessage;
        private bool _showSoftUnlockButton;
        private IAudioDoctorService? _audioDoctor;
        private AudioDoctorReport? _lastAudioDoctorReport;
        private bool _isAudioDoctorOpen;
        private bool _isAudioDoctorHealthy;
        private string _audioDoctorSummaryText = "";
        private string? _audioDoctorStatusText;

        public ObservableCollection<AudioDoctorIssueItem> AudioDoctorIssues { get; } = [];

        public bool IsAudioDoctorOpen
        {
            get => _isAudioDoctorOpen;
            private set => SetProperty(ref _isAudioDoctorOpen, value);
        }

        public bool IsAudioDoctorHealthy
        {
            get => _isAudioDoctorHealthy;
            private set => SetProperty(ref _isAudioDoctorHealthy, value);
        }

        public bool HasAudioDoctorIssues => AudioDoctorIssues.Count > 0;
        public bool HasMultipleAudioDoctorIssues => AudioDoctorIssues.Count > 1;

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

        public void AttachAudioDoctor(IAudioDoctorService? audioDoctor)
        {
            _audioDoctor = audioDoctor;
        }

        public void ToggleAudioDoctor()
        {
            if (IsAudioDoctorOpen)
            {
                IsAudioDoctorOpen = false;
                return;
            }

            AudioDoctorStatusText = null;
            RunAudioDoctorScan();
            IsAudioDoctorOpen = true;
        }

        public void CloseAudioDoctor()
        {
            IsAudioDoctorOpen = false;
        }

        public void RunAudioDoctorScan()
        {
            try
            {
                if (_audioDoctor == null)
                {
                    AudioDoctorIssues.Clear();
                    IsAudioDoctorHealthy = true;
                    AudioDoctorSummaryText = Loc.Format("AudioDoctor_AllClear", 0);
                    OnPropertyChanged(nameof(HasAudioDoctorIssues));
                    OnPropertyChanged(nameof(HasMultipleAudioDoctorIssues));
                    return;
                }

                var report = _audioDoctor.Scan();
                _lastAudioDoctorReport = report;
                AudioDoctorIssues.Clear();
                foreach (var issue in report.Issues)
                {
                    AudioDoctorIssues.Add(new AudioDoctorIssueItem(issue));
                }

                IsAudioDoctorHealthy = report.IsHealthy;
                AudioDoctorSummaryText = report.IsHealthy
                    ? Loc.Format("AudioDoctor_AllClear", report.ChecksRun)
                    : Loc.Format("AudioDoctor_IssuesFound", report.Issues.Count);
                OnPropertyChanged(nameof(HasAudioDoctorIssues));
                OnPropertyChanged(nameof(HasMultipleAudioDoctorIssues));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDoctor] Scan failed", ex);
                AudioDoctorStatusText = ex.Message;
            }
        }

        public void FixAudioDoctorIssue(AudioDoctorIssueItem? item)
        {
            if (_audioDoctor == null || item == null) return;
            try
            {
                var result = _audioDoctor.FixIssue(item.Issue);
                AudioDoctorStatusText = result.Summary;
                RefreshDevices();
                RefreshSessions();
                RunAudioDoctorScan();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDoctor] FixIssue failed", ex);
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
                AudioDoctorStatusText = Loc.Format("AudioDoctor_FixedSummary", fixedCount, results.Count);
                RefreshDevices();
                RefreshSessions();
                RunAudioDoctorScan();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDoctor] FixAll failed", ex);
                AudioDoctorStatusText = ex.Message;
            }
        }

        public event EventHandler? RequestPaywall;
        public event EventHandler? RateOnStoreRequested;
        public event EventHandler<bool>? FloatingLyricsPillToggled;

        public bool IsPro => _licenseService == null || _licenseService.IsPro;
        public bool IsOpenBetaFree => _licenseService?.IsOpenBetaFree == true;
        public bool ShowOpenBetaFooter => IsOpenBetaFree;
        public bool ShowProBadge => IsPro && !IsOpenBetaFree;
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
            DismissSoftUnlockPrompt();
        }

        public bool EnsureFlyoutProFeature(ProFeature feature, string featureLocKey)
        {
            // SoundBar v5.5.0.0: Free = 1-click switching, Now Playing, Per-App Volume Mixer & Output Routing,
            // Audio Doctor, Recent Sound Radar, PTT/Cough Mute, Basic Focus Soundscapes (Rain/Brown) & Timer,
            // Hearing Safety Cap, BT Guard, Lyrics.
            // Pro = Meeting/Gaming Automation (Call Autopilot, Auto-Ducking, Auto-Switch Rules & Profiles),
            // Virtual Chat-Mix & Smart Priority, Multi-Layer Focus Soundscapes, Scenes/Soundboard & Desk Visuals.
            if (_licenseService == null || _licenseService.HasFeatureAccess(feature))
            {
                DismissSoftUnlockPrompt();
                return true;
            }

            SoftUnlockMessage = Loc.Format("Pro_SoftUnlockMessageFormat", Loc.Get(featureLocKey));
            ShowSoftUnlockButton = true;
            return false;
        }

        // ---------- Module 2: Compact Now Playing & Presentation Privacy ----------

        public bool IsPresentationPrivacyActive => _isPresentationPrivacyActive;

        public bool HasNowPlaying => _currentMedia != null && (!string.IsNullOrWhiteSpace(_currentMedia.Title) || _currentMedia.IsPlaying);

        public bool ShowNowPlaying => HasNowPlaying;

        public string NowPlayingTitle => _isPresentationPrivacyActive
            ? Loc.Get("Flyout_PrivacyHiddenTitle")
            : (_currentMedia?.Title ?? "");

        public string NowPlayingSubtitle
        {
            get
            {
                if (_isPresentationPrivacyActive)
                    return Loc.Get("Flyout_PrivacyHiddenSubtitle");
                if (_currentMedia == null)
                    return "";
                bool hasArtist = !string.IsNullOrWhiteSpace(_currentMedia.Artist);
                bool hasSource = !string.IsNullOrWhiteSpace(_currentMedia.SourceApp);
                if (hasArtist && hasSource)
                    return $"{_currentMedia.Artist} · {_currentMedia.SourceApp}";
                return hasArtist ? _currentMedia.Artist : (_currentMedia.SourceApp ?? "");
            }
        }

        public bool IsMediaPlaying => _currentMedia?.IsPlaying == true;
        public bool CanMediaPrevious => _currentMedia?.CanPrevious == true;
        public bool CanMediaNext => _currentMedia?.CanNext == true;
        public bool CanMediaPlayPause => _currentMedia?.CanPlayPause ?? true;
        public Wpf.Ui.Controls.SymbolRegular PlayPauseSymbol => IsMediaPlaying
            ? Wpf.Ui.Controls.SymbolRegular.Pause24
            : Wpf.Ui.Controls.SymbolRegular.Play24;

        public System.Windows.Media.ImageSource? NowPlayingArtwork => _isPresentationPrivacyActive ? null : _cachedArtImage;
        public bool HasNowPlayingArtwork => NowPlayingArtwork != null;
        public bool ShowNowPlayingPrivacyIcon => _isPresentationPrivacyActive;

        // ---------- v5.1.1: Adaptive Album-Art Glow, Mini Visualizer & Synced Lyrics ----------

        public bool ShowAlbumArtVisualizer => !_isPresentationPrivacyActive && (_settings?.SoundLab?.ShowAlbumArtVisualizer ?? true);
        public bool ShowNowPlayingVisualizer => ShowNowPlaying && ShowAlbumArtVisualizer && IsMediaPlaying;

        public System.Windows.Media.Brush NowPlayingBorderBrush =>
            _nowPlayingBorderBrush ?? CreateFallbackBrush(ThemeManager.IsDarkTheme
                ? System.Windows.Media.Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)
                : System.Windows.Media.Color.FromArgb(0x18, 0x00, 0x00, 0x00));

        public System.Windows.Media.Brush NowPlayingGlowBrush =>
            _nowPlayingGlowBrush ?? System.Windows.Media.Brushes.Transparent;

        public System.Windows.Media.Brush NowPlayingVisualizerBrush =>
            _nowPlayingVisualizerBrush ?? CreateFallbackBrush(ThemeManager.IsDarkTheme
                ? AlbumArtColorExtractor.DefaultDarkAccent
                : AlbumArtColorExtractor.DefaultLightAccent);

        public double VisualizerBar1
        {
            get => _visBar1;
            private set
            {
                if (SetProperty(ref _visBar1, value))
                    OnPropertyChanged(nameof(VisualizerBar1Scale));
            }
        }

        public double VisualizerBar2
        {
            get => _visBar2;
            private set
            {
                if (SetProperty(ref _visBar2, value))
                    OnPropertyChanged(nameof(VisualizerBar2Scale));
            }
        }

        public double VisualizerBar3
        {
            get => _visBar3;
            private set
            {
                if (SetProperty(ref _visBar3, value))
                    OnPropertyChanged(nameof(VisualizerBar3Scale));
            }
        }

        public double VisualizerBar4
        {
            get => _visBar4;
            private set
            {
                if (SetProperty(ref _visBar4, value))
                    OnPropertyChanged(nameof(VisualizerBar4Scale));
            }
        }

        public double VisualizerBar5
        {
            get => _visBar5;
            private set
            {
                if (SetProperty(ref _visBar5, value))
                    OnPropertyChanged(nameof(VisualizerBar5Scale));
            }
        }

        public double VisualizerBar1Scale => Math.Clamp(_visBar1 / 15.0, 0.2, 1.0);
        public double VisualizerBar2Scale => Math.Clamp(_visBar2 / 15.0, 0.2, 1.0);
        public double VisualizerBar3Scale => Math.Clamp(_visBar3 / 15.0, 0.2, 1.0);
        public double VisualizerBar4Scale => Math.Clamp(_visBar4 / 15.0, 0.2, 1.0);
        public double VisualizerBar5Scale => Math.Clamp(_visBar5 / 15.0, 0.2, 1.0);

        public string SyncedLyricLine
        {
            get
            {
                if (_isPresentationPrivacyActive) return "";
                if (_settings?.SoundLab?.ShowSyncedLyrics == false) return "";
                if (_syncedLyrics == null || _syncedLyrics.IsPrivacyMasked) return "";
                return _syncedLyrics.CurrentLineText ?? "";
            }
        }

        public bool HasSyncedLyricLine => !string.IsNullOrWhiteSpace(SyncedLyricLine);

        public bool IsFloatingLyricsPillEnabled
        {
            get => _settings?.SoundLab?.FloatingLyricsPillEnabled == true;
            set
            {
                if (_settings?.SoundLab != null)
                {
                    if (_settings.SoundLab.FloatingLyricsPillEnabled == value) return;
                    _settings.SoundLab.FloatingLyricsPillEnabled = value;
                    try { SaveSettingsCallback?.Invoke(); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                }

                OnPropertyChanged(nameof(IsFloatingLyricsPillEnabled));
                try { _floatingLyricsPillToggledCallback?.Invoke(value); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                FloatingLyricsPillToggled?.Invoke(this, value);
            }
        }

        public ICommand ToggleFloatingLyricsPillCommand { get; }

        public void ToggleFloatingLyricsPill()
        {
            IsFloatingLyricsPillEnabled = !IsFloatingLyricsPillEnabled;
        }

        public void AttachSyncedLyrics(SyncedLyricsService? syncedLyrics, Action<bool>? onFloatingLyricsPillToggled = null)
        {
            if (_syncedLyrics != null && _lyricsUpdatedHandler != null)
            {
                _syncedLyrics.LyricsUpdated -= _lyricsUpdatedHandler;
            }

            _syncedLyrics = syncedLyrics;
            _lyricsUpdatedHandler = null;
            _floatingLyricsPillToggledCallback = onFloatingLyricsPillToggled;

            if (_syncedLyrics != null && !_disposed)
            {
                _lyricsUpdatedHandler = (_, _) => _dispatcher(() =>
                {
                    if (_disposed) return;
                    OnPropertyChanged(nameof(SyncedLyricLine));
                    OnPropertyChanged(nameof(HasSyncedLyricLine));
                });
                _syncedLyrics.LyricsUpdated += _lyricsUpdatedHandler;
            }

            OnPropertyChanged(nameof(SyncedLyricLine));
            OnPropertyChanged(nameof(HasSyncedLyricLine));
            OnPropertyChanged(nameof(IsFloatingLyricsPillEnabled));
        }

        // ---------- v5.1.1: 1-Click Sound Modes & SoundLab Status Chips ----------

        public SoundPresetMode ActiveSoundMode => _activeSoundMode;
        public bool IsSoundModeOff => _activeSoundMode == SoundPresetMode.Off;
        public bool IsSoundModeMusic => _activeSoundMode == SoundPresetMode.Music;
        public bool IsSoundModeFps => _activeSoundMode == SoundPresetMode.FpsGaming;
        public bool IsSoundModePodcast => _activeSoundMode == SoundPresetMode.PodcastVoice;
        public bool IsSoundModeNight => _activeSoundMode == SoundPresetMode.NightMode;

        public bool IsBtStereoGuardActive =>
            _btStereoGuard?.IsStereoProtectedActive == true ||
            (_btStereoGuard?.IsEnabled == true && OutputDevices.Any(d => d.IsDefaultConsole && d.IsBluetooth));

        public bool IsPublicSafeModeActive =>
            _publicSafeMode?.IsPublicSafeActive == true ||
            _publicSafeMode?.IsEnabled == true ||
            (_publicSafeMode == null && _settings?.SoundLab?.PublicSafeModeEnabled == true);

        public bool HasActiveSoundLabChips => IsBtStereoGuardActive || IsPublicSafeModeActive;

        public ICommand SetSoundModeCommand { get; }
        public ICommand RateOnStoreCommand { get; }

        public void AttachSoundLabServices(
            ISoundEnhancerService? soundEnhancer,
            BluetoothStereoGuardService? btGuard = null,
            PublicSafeModeService? publicSafe = null)
        {
            if (_soundEnhancer != null && _soundModeChangedHandler != null)
            {
                _soundEnhancer.ModeChanged -= _soundModeChangedHandler;
            }
            if (_btStereoGuard != null && _btStereoProtectedHandler != null)
            {
                _btStereoGuard.StereoProtected -= _btStereoProtectedHandler;
            }
            if (_publicSafeMode != null && _publicSafeTriggeredHandler != null)
            {
                _publicSafeMode.PublicSafeTriggered -= _publicSafeTriggeredHandler;
            }

            _soundEnhancer = soundEnhancer;
            _soundModeChangedHandler = null;
            _btStereoGuard = btGuard;
            _btStereoProtectedHandler = null;
            _publicSafeMode = publicSafe;
            _publicSafeTriggeredHandler = null;

            if (_soundEnhancer != null && !_disposed)
            {
                _activeSoundMode = _soundEnhancer.ActiveMode;
                _soundModeChangedHandler = (_, mode) => _dispatcher(() =>
                {
                    if (_disposed) return;
                    _activeSoundMode = mode;
                    NotifySoundModeProperties();
                });
                _soundEnhancer.ModeChanged += _soundModeChangedHandler;
            }
            else if (Enum.TryParse<SoundPresetMode>(_settings?.SoundLab?.ActiveSoundMode, ignoreCase: true, out var parsed))
            {
                _activeSoundMode = parsed;
            }

            if (_btStereoGuard != null && !_disposed)
            {
                _btStereoProtectedHandler = (_, _) => _dispatcher(NotifySoundLabChips);
                _btStereoGuard.StereoProtected += _btStereoProtectedHandler;
            }

            if (_publicSafeMode != null && !_disposed)
            {
                _publicSafeTriggeredHandler = (_, _) => _dispatcher(NotifySoundLabChips);
                _publicSafeMode.PublicSafeTriggered += _publicSafeTriggeredHandler;
            }

            NotifySoundModeProperties();
            NotifySoundLabChips();
            RefreshFocusAndScenes();
        }

        public void SetSoundMode(SoundPresetMode mode)
        {
            if (_disposed) return;
            _activeSoundMode = mode;

            try
            {
                _soundEnhancer?.SetMode(mode);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            if (_settings?.SoundLab != null)
            {
                _settings.SoundLab.ActiveSoundMode = mode.ToString();
                try { SaveSettingsCallback?.Invoke(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }

            NotifySoundModeProperties();
        }

        public void RequestRateOnStore()
        {
            if (_disposed) return;
            if (RateOnStoreRequested != null)
            {
                RateOnStoreRequested.Invoke(this, EventArgs.Empty);
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo($"ms-windows-store://review/?ProductId={StoreConstants.ProductId}")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        public void RefreshThemeAdaptiveBrushes()
        {
            if (_disposed) return;
            UpdateAlbumArtAdaptiveBrushes();
            OnPropertyChanged(nameof(NowPlayingBorderBrush));
            OnPropertyChanged(nameof(NowPlayingGlowBrush));
            OnPropertyChanged(nameof(NowPlayingVisualizerBrush));
        }

        private void NotifySoundModeProperties()
        {
            OnPropertyChanged(nameof(ActiveSoundMode));
            OnPropertyChanged(nameof(IsSoundModeOff));
            OnPropertyChanged(nameof(IsSoundModeMusic));
            OnPropertyChanged(nameof(IsSoundModeFps));
            OnPropertyChanged(nameof(IsSoundModePodcast));
            OnPropertyChanged(nameof(IsSoundModeNight));
        }

        private void NotifySoundLabChips()
        {
            OnPropertyChanged(nameof(IsBtStereoGuardActive));
            OnPropertyChanged(nameof(IsPublicSafeModeActive));
            OnPropertyChanged(nameof(HasActiveSoundLabChips));
        }

        private void UpdateAlbumArtAdaptiveBrushes()
        {
            bool isDark = ThemeManager.IsDarkTheme;
            bool allowArtGlow = ShowAlbumArtVisualizer && HasNowPlayingArtwork;

            if (allowArtGlow)
            {
                if (_cachedArtImage is System.Windows.Media.Imaging.BitmapSource bmp)
                {
                    _albumArtAccentColor = AlbumArtColorExtractor.ExtractDominantColor(bmp, isDark);
                }
                else if (_cachedArtBytes != null && _cachedArtBytes.Length > 0)
                {
                    _albumArtAccentColor = AlbumArtColorExtractor.ExtractDominantColor(_cachedArtBytes, isDark);
                }
                else
                {
                    _albumArtAccentColor = isDark ? AlbumArtColorExtractor.DefaultDarkAccent : AlbumArtColorExtractor.DefaultLightAccent;
                }

                var c = _albumArtAccentColor;
                _nowPlayingVisualizerBrush = CreateFallbackBrush(c);
                _nowPlayingBorderBrush = CreateFallbackBrush(System.Windows.Media.Color.FromArgb(isDark ? (byte)0x88 : (byte)0x66, c.R, c.G, c.B));

                var glow = new System.Windows.Media.LinearGradientBrush(
                    System.Windows.Media.Color.FromArgb(isDark ? (byte)0x30 : (byte)0x20, c.R, c.G, c.B),
                    System.Windows.Media.Colors.Transparent,
                    new System.Windows.Point(0, 0),
                    new System.Windows.Point(1, 1));
                glow.Freeze();
                _nowPlayingGlowBrush = glow;
            }
            else
            {
                _albumArtAccentColor = isDark ? AlbumArtColorExtractor.DefaultDarkAccent : AlbumArtColorExtractor.DefaultLightAccent;
                _nowPlayingVisualizerBrush = CreateFallbackBrush(_albumArtAccentColor);
                _nowPlayingBorderBrush = null;
                _nowPlayingGlowBrush = System.Windows.Media.Brushes.Transparent;
            }
        }

        private static System.Windows.Media.SolidColorBrush CreateFallbackBrush(System.Windows.Media.Color color)
        {
            var brush = new System.Windows.Media.SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private void UpdateMiniVisualizerBars(float peak)
        {
            const double minH = 3.0;
            const double maxH = 15.0;

            if (!ShowNowPlayingVisualizer || peak <= 0.005f)
            {
                VisualizerBar1 = LerpBar(_visBar1, minH, 0.35);
                VisualizerBar2 = LerpBar(_visBar2, minH, 0.35);
                VisualizerBar3 = LerpBar(_visBar3, minH, 0.35);
                VisualizerBar4 = LerpBar(_visBar4, minH, 0.35);
                VisualizerBar5 = LerpBar(_visBar5, minH, 0.35);
                return;
            }

            _visPhase++;
            double energy = Math.Clamp(peak * 1.45, 0.16, 1.0);
            double phase = _visPhase * 0.42;

            VisualizerBar1 = LerpBar(_visBar1, minH + (maxH - minH) * energy * (0.50 + 0.30 * Math.Abs(Math.Sin(phase + 0.2))), 0.45);
            VisualizerBar2 = LerpBar(_visBar2, minH + (maxH - minH) * energy * (0.65 + 0.32 * Math.Abs(Math.Sin(phase + 1.1))), 0.45);
            VisualizerBar3 = LerpBar(_visBar3, minH + (maxH - minH) * energy * (0.72 + 0.28 * Math.Abs(Math.Sin(phase + 2.0))), 0.45);
            VisualizerBar4 = LerpBar(_visBar4, minH + (maxH - minH) * energy * (0.62 + 0.32 * Math.Abs(Math.Sin(phase + 2.9))), 0.45);
            VisualizerBar5 = LerpBar(_visBar5, minH + (maxH - minH) * energy * (0.48 + 0.30 * Math.Abs(Math.Sin(phase + 3.8))), 0.45);
        }

        private static double LerpBar(double current, double target, double factor)
        {
            double next = current + (target - current) * factor;
            return Math.Abs(next - target) < 0.05 ? target : next;
        }

        private void ResetMiniVisualizerBars()
        {
            VisualizerBar1 = 3.0;
            VisualizerBar2 = 3.0;
            VisualizerBar3 = 3.0;
            VisualizerBar4 = 3.0;
            VisualizerBar5 = 3.0;
        }

        public void AttachNowPlaying(INowPlayingService? nowPlaying)
        {
            if (_nowPlaying != null && _nowPlayingChangedHandler != null)
            {
                _nowPlaying.Changed -= _nowPlayingChangedHandler;
            }

            _nowPlaying = nowPlaying;
            _nowPlayingChangedHandler = null;

            if (_nowPlaying != null && !_disposed)
            {
                _nowPlayingChangedHandler = (_, _) => _dispatcher(SyncNowPlaying);
                _nowPlaying.Changed += _nowPlayingChangedHandler;
            }

            SyncNowPlaying();
        }

        public void SetPresentationPrivacyActive(bool isActive)
        {
            if (_isPresentationPrivacyActive == isActive) return;
            _isPresentationPrivacyActive = isActive;
            UpdateAlbumArtAdaptiveBrushes();
            NotifyNowPlayingProperties();
        }

        public void SyncNowPlaying()
        {
            if (_disposed) return;
            _currentMedia = _nowPlaying?.Current;

            var art = _currentMedia?.Art;
            if (art == null || art.Length == 0)
            {
                _cachedArtBytes = null;
                _cachedArtImage = null;
            }
            else if (!AreArtBytesEqual(_cachedArtBytes, art))
            {
                _cachedArtBytes = art;
                _cachedArtImage = DecodeArtwork(art);
            }

            UpdateAlbumArtAdaptiveBrushes();
            NotifyNowPlayingProperties();
        }

        public async System.Threading.Tasks.Task TogglePlayPauseAsync()
        {
            if (_disposed || _nowPlaying == null) return;
            try { await _nowPlaying.TogglePlayPauseAsync(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        public async System.Threading.Tasks.Task NextMediaAsync()
        {
            if (_disposed || _nowPlaying == null) return;
            try { await _nowPlaying.NextAsync(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        public async System.Threading.Tasks.Task PreviousMediaAsync()
        {
            if (_disposed || _nowPlaying == null) return;
            try { await _nowPlaying.PreviousAsync(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private void NotifyNowPlayingProperties()
        {
            OnPropertyChanged(nameof(IsPresentationPrivacyActive));
            OnPropertyChanged(nameof(HasNowPlaying));
            OnPropertyChanged(nameof(ShowNowPlaying));
            OnPropertyChanged(nameof(NowPlayingTitle));
            OnPropertyChanged(nameof(NowPlayingSubtitle));
            OnPropertyChanged(nameof(IsMediaPlaying));
            OnPropertyChanged(nameof(CanMediaPrevious));
            OnPropertyChanged(nameof(CanMediaNext));
            OnPropertyChanged(nameof(CanMediaPlayPause));
            OnPropertyChanged(nameof(PlayPauseSymbol));
            OnPropertyChanged(nameof(NowPlayingArtwork));
            OnPropertyChanged(nameof(HasNowPlayingArtwork));
            OnPropertyChanged(nameof(ShowNowPlayingPrivacyIcon));
            OnPropertyChanged(nameof(ShowAlbumArtVisualizer));
            OnPropertyChanged(nameof(ShowNowPlayingVisualizer));
            OnPropertyChanged(nameof(NowPlayingBorderBrush));
            OnPropertyChanged(nameof(NowPlayingGlowBrush));
            OnPropertyChanged(nameof(NowPlayingVisualizerBrush));
            OnPropertyChanged(nameof(SyncedLyricLine));
            OnPropertyChanged(nameof(HasSyncedLyricLine));
            OnPropertyChanged(nameof(IsFloatingLyricsPillEnabled));
        }

        private static bool AreArtBytesEqual(byte[]? a, byte[]? b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            return a.AsSpan().SequenceEqual(b.AsSpan());
        }

        private static System.Windows.Media.ImageSource? DecodeArtwork(byte[] bytes)
        {
            try
            {
                using var ms = new System.IO.MemoryStream(bytes);
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 84;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return null;
            }
        }

        // ---------- Module 1: Quick Profile Pill Selector (Pro) ----------

        public ObservableCollection<FlyoutProfilePillViewModel> Profiles { get; } = [];
        public bool HasProfiles => Profiles.Count > 0;

        public void AttachProfileManager(IProfileManager? profileManager)
        {
            if (_profileManager != null && _activeProfileChangedHandler != null)
            {
                _profileManager.ActiveProfileChanged -= _activeProfileChangedHandler;
            }
            if (_soundEnhancer != null && _soundModeChangedHandler != null)
            {
                _soundEnhancer.ModeChanged -= _soundModeChangedHandler;
            }
            if (_btStereoGuard != null && _btStereoProtectedHandler != null)
            {
                _btStereoGuard.StereoProtected -= _btStereoProtectedHandler;
            }
            if (_publicSafeMode != null && _publicSafeTriggeredHandler != null)
            {
                _publicSafeMode.PublicSafeTriggered -= _publicSafeTriggeredHandler;
            }
            if (_syncedLyrics != null && _lyricsUpdatedHandler != null)
            {
                _syncedLyrics.LyricsUpdated -= _lyricsUpdatedHandler;
            }

            _profileManager = profileManager;
            _activeProfileChangedHandler = null;

            if (_profileManager != null && !_disposed)
            {
                _activeProfileChangedHandler = (_, _) => _dispatcher(RefreshProfiles);
                _profileManager.ActiveProfileChanged += _activeProfileChangedHandler;
            }

            RefreshProfiles();
        }

        public void RefreshProfiles()
        {
            if (_disposed) return;
            try
            {
                IReadOnlyList<AudioProfile> source = _profileManager?.Profiles
                    ?? (IReadOnlyList<AudioProfile>?)_settings?.Profiles
                    ?? Array.Empty<AudioProfile>();
                string? activeId = _profileManager?.ActiveProfile?.Id;

                for (int i = Profiles.Count - 1; i >= 0; i--)
                {
                    if (!source.Any(p => string.Equals(p.Id, Profiles[i].Id, StringComparison.OrdinalIgnoreCase)))
                        Profiles.RemoveAt(i);
                }

                for (int idx = 0; idx < source.Count; idx++)
                {
                    var p = source[idx];
                    var vm = Profiles.FirstOrDefault(x => string.Equals(x.Id, p.Id, StringComparison.OrdinalIgnoreCase));
                    if (vm == null)
                    {
                        vm = new FlyoutProfilePillViewModel { Id = p.Id, Name = p.Name };
                        Profiles.Insert(Math.Min(idx, Profiles.Count), vm);
                    }
                    else
                    {
                        int curr = Profiles.IndexOf(vm);
                        if (curr != idx && idx < Profiles.Count) Profiles.Move(curr, idx);
                        vm.Name = p.Name;
                    }
                    vm.IsActive = !string.IsNullOrEmpty(activeId) && string.Equals(p.Id, activeId, StringComparison.OrdinalIgnoreCase);
                }

                OnPropertyChanged(nameof(HasProfiles));
            OnPropertyChanged(nameof(ShowProfilesInFlyout));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        public void ActivateProfile(string profileId)
        {
            if (_disposed || string.IsNullOrWhiteSpace(profileId)) return;
            if (!EnsureFlyoutProFeature(ProFeature.AutoSwitchProfiles, "Pro_FeatureAutoSwitchProfiles"))
            {
                return;
            }

            try
            {
                _profileManager?.ActivateProfile(profileId);
                RefreshProfiles();
                RefreshDevices();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private int _activeTabIndex = 0; // 0 = Devices, 1 = Apps (Mixer), 2 = Focus, 3 = Chat-Mix
        public int ActiveTabIndex
        {
            get => _activeTabIndex;
            set
            {
                int clamped = Math.Clamp(value, 0, 3);
                if (SetProperty(ref _activeTabIndex, clamped))
                {
                    OnPropertyChanged(nameof(ShowDevicesTabContent));
                    OnPropertyChanged(nameof(IsDevicesTabActive));
                    OnPropertyChanged(nameof(IsMixerTabActive));
                    OnPropertyChanged(nameof(IsFocusTabActive));
                    OnPropertyChanged(nameof(IsChatMixTabActive));
                    UiMotionHelper.PlayUiSound(UiSound.Tap, _settings);
                    if (clamped == 3) EnsureChatMixPairSuggested();
                }
            }
        }

        public bool ShowDevicesTabContent => IsCompactMode || _activeTabIndex == 0;
        public bool IsDevicesTabActive => !IsCompactMode && _activeTabIndex == 0;
        public bool IsMixerTabActive => !IsCompactMode && _activeTabIndex == 1;
        public bool IsFocusTabActive => !IsCompactMode && _activeTabIndex == 2;
        public bool IsChatMixTabActive => !IsCompactMode && _activeTabIndex == 3;
        public double PopupWindowWidth => IsCompactMode ? 356.0 : 412.0; // 336px compact / 392px full + 20px shadow margin

        private string? _selectedChatMixGameKey;
        private string? _selectedChatMixVoiceKey;
        private bool _hasChatMixDuplicateWarning;

        public string? SelectedChatMixGameKey
        {
            get => _selectedChatMixGameKey;
            set
            {
                if (SetProperty(ref _selectedChatMixGameKey, value))
                {
                    ApplyChatMixPair();
                }
            }
        }

        public string? SelectedChatMixVoiceKey
        {
            get => _selectedChatMixVoiceKey;
            set
            {
                if (SetProperty(ref _selectedChatMixVoiceKey, value))
                {
                    ApplyChatMixPair();
                }
            }
        }

        public bool HasChatMixDuplicateWarning
        {
            get => _hasChatMixDuplicateWarning;
            private set => SetProperty(ref _hasChatMixDuplicateWarning, value);
        }

        public void EnsureChatMixPairSuggested()
        {
            if (_chatMixEngine is not ChatMixEngine engine) return;
            if (!string.IsNullOrWhiteSpace(_selectedChatMixGameKey) || !string.IsNullOrWhiteSpace(_selectedChatMixVoiceKey)) return;
            var (g, v) = engine.SuggestSessionPair();
            _selectedChatMixGameKey = g;
            _selectedChatMixVoiceKey = v;
            OnPropertyChanged(nameof(SelectedChatMixGameKey));
            OnPropertyChanged(nameof(SelectedChatMixVoiceKey));
            ApplyChatMixPair();
        }

        private void ApplyChatMixPair()
        {
            if (_chatMixEngine is not ChatMixEngine engine) return;
            bool ok = engine.SetSessionPair(_selectedChatMixGameKey, _selectedChatMixVoiceKey);
            HasChatMixDuplicateWarning = !ok;
            if (ok && _settings != null)
            {
                _settings.ChatMix.SelectedGameSessionKey = _selectedChatMixGameKey;
                _settings.ChatMix.SelectedVoiceSessionKey = _selectedChatMixVoiceKey;
            }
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
                    OnPropertyChanged(nameof(ShowDevicesTabContent));
                    OnPropertyChanged(nameof(ShowProfilesInFlyout));
                    OnPropertyChanged(nameof(IsDevicesTabActive));
                    OnPropertyChanged(nameof(IsMixerTabActive));
                    OnPropertyChanged(nameof(IsFocusTabActive));
                    OnPropertyChanged(nameof(IsChatMixTabActive));
                    OnPropertyChanged(nameof(PopupWindowWidth));
                    if (_settings != null)
                    {
                        _settings.General.IsFlyoutCompactMode = value;
                    }
                }
            }
        }

        public bool ShowApplicationsSection => !IsCompactMode;
        public bool ShowProfilesInFlyout => !IsCompactMode && HasProfiles;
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
            UiMotionHelper.PlayUiSound(IsPinned ? UiSound.On : UiSound.Off, _settings);
        }

        public ObservableCollection<DeviceViewModel> OutputDevices { get; } = [];
        public ObservableCollection<DeviceViewModel> InputDevices { get; } = [];
        public ObservableCollection<FlyoutSessionViewModel> Sessions { get; } = [];
        public ObservableCollection<RoutingDeviceOption> MasterPlaybackRoutes { get; } = [];

        public int ActiveAppsCount => Sessions.Count;
        public int TotalActiveAppsCount => _totalActiveAppsCount;
        public bool HasAnyActiveApps => _totalActiveAppsCount > 0;
        public string ActiveAppsCountText => Loc.Format("Flyout_ActiveApps", Sessions.Count);
        public bool ShowProUpsell => !IsPro && !IsOpenBetaFree;
        public bool HasNoSessions => _totalActiveAppsCount == 0;

        public string AppSearchQuery
        {
            get => _appSearchQuery;
            set
            {
                string next = value ?? "";
                if (SetProperty(ref _appSearchQuery, next))
                {
                    OnPropertyChanged(nameof(HasAppSearchQuery));
                    OnPropertyChanged(nameof(ShowAppSearchBox));
                    RefreshSessions();
                }
            }
        }

        public bool HasAppSearchQuery => !string.IsNullOrWhiteSpace(_appSearchQuery);
        public bool ShowAppSearchBox => _totalActiveAppsCount >= 5 || HasAppSearchQuery;

        public bool IsAppFocusActive => _appFocusMixer?.IsFocusActive == true;
        public string FocusedAppDisplayName => _appFocusMixer?.FocusedDisplayName ?? "";
        public string FocusBannerText => IsAppFocusActive
            ? string.Format(Loc.Get("Flyout_Apps_FocusingBanner"), FocusedAppDisplayName)
            : "";

        public Action? SaveSettingsCallback { get; set; }
        public ICommand HideSessionCommand { get; }
        public ICommand RestoreAllHiddenMixerAppsCommand { get; }
        public ICommand ToggleFocusSessionCommand { get; }
        public ICommand ExitFocusCommand { get; }
        public ICommand TogglePinSessionCommand { get; }
        public ICommand ResetAllSessionVolumesCommand { get; }
        public ICommand ClearAppSearchCommand { get; }

        public void AttachAppFocusMixer(IAppFocusMixerService? appFocusMixer)
        {
            if (_appFocusMixer != null && _focusStateChangedHandler != null)
            {
                _appFocusMixer.FocusStateChanged -= _focusStateChangedHandler;
            }

            DisposeFocusAndScenes();

            _appFocusMixer = appFocusMixer;
            _focusStateChangedHandler = null;

            if (_appFocusMixer != null && !_disposed)
            {
                _focusStateChangedHandler = (_, _) => _dispatcher(() =>
                {
                    if (_disposed) return;
                    SyncFocusState();
                    RefreshSessions();
                });
                _appFocusMixer.FocusStateChanged += _focusStateChangedHandler;
            }

            SyncFocusState();
        }

        public static string NormalizeMixerAppKey(string? key)
        {
            if (string.IsNullOrWhiteSpace(key)) return "";
            string trimmed = key.Trim();
            if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = System.IO.Path.GetFileNameWithoutExtension(trimmed);
            }
            return trimmed;
        }

        public bool IsMixerAppPinned(string? processKey)
        {
            var pinned = _settings?.General.PinnedMixerApps;
            if (pinned == null || pinned.Count == 0 || string.IsNullOrWhiteSpace(processKey))
                return false;

            string normalized = NormalizeMixerAppKey(processKey);
            if (string.IsNullOrEmpty(normalized)) return false;

            foreach (var entry in pinned)
            {
                if (string.Equals(NormalizeMixerAppKey(entry), normalized, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public void TogglePinMixerApp(string processKey)
        {
            if (_disposed || _settings == null || string.IsNullOrWhiteSpace(processKey)) return;
            string normalized = NormalizeMixerAppKey(processKey);
            if (string.IsNullOrEmpty(normalized)) return;

            _settings.General.PinnedMixerApps ??= [];
            int existingIdx = -1;
            for (int i = 0; i < _settings.General.PinnedMixerApps.Count; i++)
            {
                if (string.Equals(NormalizeMixerAppKey(_settings.General.PinnedMixerApps[i]), normalized, StringComparison.OrdinalIgnoreCase))
                {
                    existingIdx = i;
                    break;
                }
            }

            if (existingIdx >= 0)
            {
                _settings.General.PinnedMixerApps.RemoveAt(existingIdx);
            }
            else
            {
                _settings.General.PinnedMixerApps.Add(normalized);
            }

            try { SaveSettingsCallback?.Invoke(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            RefreshSessions();
        }

        public void ToggleFocusSession(FlyoutSessionViewModel? session)
        {
            if (_disposed || session == null) return;
            string key = !string.IsNullOrWhiteSpace(session.ProcessName) ? session.ProcessName : session.GroupKey;
            ToggleFocusSession(key, session.DisplayName);
        }

        public void ToggleFocusSession(string processKey, string displayName)
        {
            if (_disposed || _appFocusMixer == null || string.IsNullOrWhiteSpace(processKey)) return;
            try
            {
                _appFocusMixer.ToggleFocus(processKey, displayName);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            SyncFocusState();
            RefreshSessions();
        }

        public void ExitFocus()
        {
            if (_disposed || _appFocusMixer == null) return;
            try
            {
                _appFocusMixer.ExitFocus();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            SyncFocusState();
            RefreshSessions();
        }

        public void ResetAllSessionVolumes()
        {
            if (_disposed) return;
            try
            {
                if (_appFocusMixer != null)
                {
                    _appFocusMixer.ResetAllToFullVolume();
                }
                else
                {
                    foreach (var s in _sessionService.GetActiveSessions())
                    {
                        _sessionService.SetSessionVolume(s.GroupKey, 1.0f);
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            SyncFocusState();
            RefreshSessions();
        }

        private bool IsSessionFocused(string? processName, string? groupKey)
        {
            if (_appFocusMixer == null || !_appFocusMixer.IsFocusActive) return false;
            string? focusedKey = _appFocusMixer.FocusedProcessKey;
            if (string.IsNullOrWhiteSpace(focusedKey)) return false;

            string normalizedFocused = NormalizeMixerAppKey(focusedKey);
            if (string.IsNullOrEmpty(normalizedFocused)) return false;

            return (!string.IsNullOrWhiteSpace(processName) &&
                    string.Equals(NormalizeMixerAppKey(processName), normalizedFocused, StringComparison.OrdinalIgnoreCase)) ||
                   (!string.IsNullOrWhiteSpace(groupKey) &&
                    string.Equals(NormalizeMixerAppKey(groupKey), normalizedFocused, StringComparison.OrdinalIgnoreCase));
        }

        private void SyncFocusState()
        {
            foreach (var session in Sessions)
            {
                session.IsFocused = IsSessionFocused(session.ProcessName, session.GroupKey);
            }

            OnPropertyChanged(nameof(IsAppFocusActive));
            OnPropertyChanged(nameof(FocusedAppDisplayName));
            OnPropertyChanged(nameof(FocusBannerText));
        }

        public int HiddenMixerAppsCount => _settings?.General.HiddenMixerApps?.Count ?? 0;
        public bool HasHiddenMixerApps => HiddenMixerAppsCount > 0;
        public string ShowHiddenMixerAppsText => Loc.Format("Flyout_ShowHiddenAppsFormat", HiddenMixerAppsCount);

        public void HideMixerApp(string processKey)
        {
            if (_disposed || _settings == null || string.IsNullOrWhiteSpace(processKey)) return;
            string trimmed = processKey.Trim();
            _settings.General.HiddenMixerApps ??= [];
            if (!_settings.General.HiddenMixerApps.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                _settings.General.HiddenMixerApps.Add(trimmed);
                try { SaveSettingsCallback?.Invoke(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }

            OnPropertyChanged(nameof(HiddenMixerAppsCount));
            OnPropertyChanged(nameof(HasHiddenMixerApps));
            OnPropertyChanged(nameof(ShowHiddenMixerAppsText));
            RefreshSessions();
        }

        public void RestoreAllHiddenMixerApps()
        {
            if (_disposed || _settings?.General.HiddenMixerApps == null || _settings.General.HiddenMixerApps.Count == 0)
            {
                return;
            }

            _settings.General.HiddenMixerApps.Clear();
            try { SaveSettingsCallback?.Invoke(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            OnPropertyChanged(nameof(HiddenMixerAppsCount));
            OnPropertyChanged(nameof(HasHiddenMixerApps));
            OnPropertyChanged(nameof(ShowHiddenMixerAppsText));
            RefreshSessions();
        }

        private bool _isLoadingDevices;
        public bool IsLoadingDevices
        {
            get => _isLoadingDevices;
            private set
            {
                if (SetProperty(ref _isLoadingDevices, value))
                {
                    OnPropertyChanged(nameof(HasNoOutputDevices));
                RefreshDualOutputOptions();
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
            IChatMixEngine? chatMixEngine = null,
            Action? saveSettings = null,
            IAppFocusMixerService? appFocusMixer = null)
        {
            _deviceService = deviceService ?? throw new ArgumentNullException(nameof(deviceService));
            _sessionService = sessionService ?? throw new ArgumentNullException(nameof(sessionService));
            _routingService = routingService ?? throw new ArgumentNullException(nameof(routingService));
            _licenseService = licenseService;
            _spatialAudioService = spatialAudioService;
            _settings = settings;
            _chatMixEngine = chatMixEngine;
            SaveSettingsCallback = saveSettings;

            HideSessionCommand = new RelayCommand(param =>
            {
                if (param is string key && !string.IsNullOrWhiteSpace(key))
                {
                    HideMixerApp(key);
                }
                else if (param is FlyoutSessionViewModel sessionVm)
                {
                    string keyToHide = !string.IsNullOrWhiteSpace(sessionVm.ProcessName)
                        ? sessionVm.ProcessName
                        : sessionVm.GroupKey;
                    HideMixerApp(keyToHide);
                }
            });
            RestoreAllHiddenMixerAppsCommand = new RelayCommand(RestoreAllHiddenMixerApps);
            ToggleFocusSessionCommand = new RelayCommand(param =>
            {
                if (param is FlyoutSessionViewModel sessionVm)
                {
                    ToggleFocusSession(sessionVm);
                }
                else if (param is string key && !string.IsNullOrWhiteSpace(key))
                {
                    ToggleFocusSession(key, key);
                }
            });
            ExitFocusCommand = new RelayCommand(ExitFocus);
            TogglePinSessionCommand = new RelayCommand(param =>
            {
                if (param is FlyoutSessionViewModel sessionVm)
                {
                    string keyToPin = !string.IsNullOrWhiteSpace(sessionVm.ProcessName)
                        ? sessionVm.ProcessName
                        : sessionVm.GroupKey;
                    TogglePinMixerApp(keyToPin);
                }
                else if (param is string key && !string.IsNullOrWhiteSpace(key))
                {
                    TogglePinMixerApp(key);
                }
            });
            ResetAllSessionVolumesCommand = new RelayCommand(ResetAllSessionVolumes);
            ClearAppSearchCommand = new RelayCommand(() => AppSearchQuery = "");
            SetSoundModeCommand = new RelayCommand(param =>
            {
                if (param is SoundPresetMode mode)
                {
                    SetSoundMode(mode);
                }
                else if (param is string modeName && Enum.TryParse<SoundPresetMode>(modeName, ignoreCase: true, out var parsed))
                {
                    SetSoundMode(parsed);
                }
            });
            ToggleFloatingLyricsPillCommand = new RelayCommand(ToggleFloatingLyricsPill);
            RateOnStoreCommand = new RelayCommand(RequestRateOnStore);

            if (_settings != null)
            {
                _isCompactMode = _settings.General.IsFlyoutCompactMode;
                if (Enum.TryParse<SoundPresetMode>(_settings.SoundLab?.ActiveSoundMode, ignoreCase: true, out var savedMode))
                {
                    _activeSoundMode = savedMode;
                }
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
                        OnPropertyChanged(nameof(IsOpenBetaFree));
                        OnPropertyChanged(nameof(ShowOpenBetaFooter));
                        OnPropertyChanged(nameof(ShowProBadge));
                        OnPropertyChanged(nameof(ShowProUpsell));
                        OnPropertyChanged(nameof(IsTrialActive));
                        OnPropertyChanged(nameof(TrialBadgeText));
                        NotifyFocusAndScenesLicenseChanged();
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
                    OnPropertyChanged(nameof(NowPlayingTitle));
                    OnPropertyChanged(nameof(NowPlayingSubtitle));
                    OnPropertyChanged(nameof(ShowHiddenMixerAppsText));
                    OnPropertyChanged(nameof(FocusBannerText));
                    NotifyFocusAndScenesLocalizationChanged();
                    NotifyTourLocalizationChanged();
                    foreach (var s in Sessions)
                    {
                        s.NotifyLocalizationChanged();
                    }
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

            AttachAppFocusMixer(appFocusMixer ?? (Application.Current as App)?.AppFocusMixer);
            InitializeFocusAndScenes();

            Refresh();
        }

        public void ToggleSpatialAudio()
        {
            if (_spatialAudioService != null)
            {
                _spatialAudioService.ToggleSpatialAudio();
                OnPropertyChanged(nameof(IsSpatialAudioEnabled));
                OnPropertyChanged(nameof(SpatialAudioStatusText));
                UiMotionHelper.PlayUiSound(IsSpatialAudioEnabled ? UiSound.On : UiSound.Off, _settings);
            }
        }

        public void ToggleCompactMode()
        {
            IsCompactMode = !IsCompactMode;
            UiMotionHelper.PlayUiSound(IsCompactMode ? UiSound.Collapse : UiSound.Expand, _settings);
        }

        // ─── v5.2.4: 4-Step Interactive Flyout Tour Guide ────────────────────────────
        public const int TotalTourSteps = 4;

        private bool _isTourActive;
        private int _tourStep = 1;

        public bool IsTourActive
        {
            get => _isTourActive;
            private set
            {
                if (SetProperty(ref _isTourActive, value))
                {
                    NotifyTourProperties();
                }
            }
        }

        public int TourStep
        {
            get => _tourStep;
            private set
            {
                int clamped = Math.Clamp(value, 1, TotalTourSteps);
                if (SetProperty(ref _tourStep, clamped))
                {
                    SyncTabForTourStep(clamped);
                    NotifyTourProperties();
                }
            }
        }

        public string TourStepBadgeText => Loc.Format("Tour_StepBadge", _tourStep, TotalTourSteps);

        public string TourTitle => _tourStep switch
        {
            1 => Loc.Get("Tour_Step1Title"),
            2 => Loc.Get("Tour_Step2Title"),
            3 => Loc.Get("Tour_Step3Title"),
            _ => Loc.Get("Tour_Step4Title")
        };

        public string TourBody => _tourStep switch
        {
            1 => Loc.Get("Tour_Step1Body"),
            2 => Loc.Get("Tour_Step2Body"),
            3 => Loc.Get("Tour_Step3Body"),
            _ => Loc.Get("Tour_Step4Body")
        };

        public Wpf.Ui.Controls.SymbolRegular TourIcon => _tourStep switch
        {
            1 => Wpf.Ui.Controls.SymbolRegular.Speaker224,
            2 => Wpf.Ui.Controls.SymbolRegular.SoundWaveCircle24,
            3 => Wpf.Ui.Controls.SymbolRegular.Target24,
            _ => Wpf.Ui.Controls.SymbolRegular.Headphones24
        };

        public bool CanTourGoBack => _tourStep > 1;
        public bool IsTourLastStep => _tourStep >= TotalTourSteps;
        public bool ShowTourBluetoothPreview => _isTourActive && _tourStep == 4;
        public string TourNextButtonText => IsTourLastStep ? Loc.Get("Tour_Finish") : Loc.Get("Tour_Next");

        public void StartInteractiveTour()
        {
            if (IsCompactMode)
            {
                IsCompactMode = false;
            }
            _tourStep = 1;
            _isTourActive = true;
            SyncTabForTourStep(1);
            OnPropertyChanged(nameof(IsTourActive));
            OnPropertyChanged(nameof(TourStep));
            NotifyTourProperties();
        }

        public void NextTourStep()
        {
            if (!_isTourActive) return;
            if (_tourStep < TotalTourSteps)
            {
                TourStep = _tourStep + 1;
            }
            else
            {
                StopInteractiveTour(markCompleted: true);
            }
        }

        public void PrevTourStep()
        {
            if (!_isTourActive || _tourStep <= 1) return;
            TourStep = _tourStep - 1;
        }

        public void StopInteractiveTour(bool markCompleted = true)
        {
            if (markCompleted && _settings != null && !_settings.General.HasCompletedFlyoutTour)
            {
                _settings.General.HasCompletedFlyoutTour = true;
                try { SaveSettingsCallback?.Invoke(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
            IsTourActive = false;
        }

        private void SyncTabForTourStep(int step)
        {
            // Step 3 showcases the Supercharged Per-App Mixer (Apps tab = 1); all other steps use Devices tab = 0.
            ActiveTabIndex = step == 3 ? 1 : 0;
        }

        private void NotifyTourLocalizationChanged()
        {
            if (_isTourActive)
            {
                NotifyTourProperties();
            }
        }

        private void NotifyTourProperties()
        {
            OnPropertyChanged(nameof(TourStepBadgeText));
            OnPropertyChanged(nameof(TourTitle));
            OnPropertyChanged(nameof(TourBody));
            OnPropertyChanged(nameof(TourIcon));
            OnPropertyChanged(nameof(CanTourGoBack));
            OnPropertyChanged(nameof(IsTourLastStep));
            OnPropertyChanged(nameof(ShowTourBluetoothPreview));
            OnPropertyChanged(nameof(TourNextButtonText));
        }

        public void UpdatePeakMeters()
        {
            if (_disposed) return;
            try
            {
                var activeSessions = _sessionService.GetActiveSessions();
                float highestSessionPeak = 0f;
                float mediaSessionPeak = 0f;
                string? mediaSource = _currentMedia?.SourceApp;
                foreach (var s in activeSessions)
                {
                    var vm = Sessions.FirstOrDefault(x => x.GroupKey == s.GroupKey);
                    if (vm != null)
                    {
                        vm.PeakValue = s.PeakValue;
                        vm.IsRecentlyActive = s.IsRecentlyActive;
                    }
                    if (s.PeakValue > highestSessionPeak)
                    {
                        highestSessionPeak = s.PeakValue;
                    }
                    if (!string.IsNullOrWhiteSpace(mediaSource) &&
                        ((!string.IsNullOrWhiteSpace(s.DisplayName) && s.DisplayName.Contains(mediaSource, StringComparison.OrdinalIgnoreCase)) ||
                         (!string.IsNullOrWhiteSpace(s.ProcessName) && mediaSource.Contains(s.ProcessName, StringComparison.OrdinalIgnoreCase))))
                    {
                        if (s.PeakValue > mediaSessionPeak)
                        {
                            mediaSessionPeak = s.PeakValue;
                        }
                    }
                }

                // Real endpoint meters (falls back to the loudest app when the endpoint reports nothing).
                var defaultOutput = OutputDevices.FirstOrDefault(d => d.IsDefaultConsole);
                float outputPeak = highestSessionPeak;
                if (defaultOutput != null)
                {
                    // Session peaks are already smoothed by the session service; only smooth the raw endpoint value.
                    float endpoint = _deviceService.GetDevicePeak(defaultOutput.Id);
                    defaultOutput.PeakValue = endpoint > 0f
                        ? AudioMath.SmoothPeakValue(endpoint, defaultOutput.PeakValue)
                        : highestSessionPeak;
                    outputPeak = defaultOutput.PeakValue;
                }

                UpdateMiniVisualizerBars(mediaSessionPeak > 0.005f ? mediaSessionPeak : outputPeak);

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
            ResetMiniVisualizerBars();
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
                UiMotionHelper.PlayUiSound(nextMuted ? UiSound.Off : UiSound.On, _settings);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private readonly Dictionary<string, float> _pendingSessionWrites = new(StringComparer.OrdinalIgnoreCase);
        private bool _sessionWriterRunning;

        /// <summary>Per-app volume (Free): instant UI, coalesced background COM writes (latest value per app wins).</summary>
        public void SetSessionVolume(string groupKey, float linear)
        {
            if (_applyingExternalVolume || _disposed) return;
            var session = Sessions.FirstOrDefault(s => s.GroupKey == groupKey);
            if (session == null) return;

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
            RefreshProfiles();
            SyncNowPlaying();
            if (_soundEnhancer != null)
            {
                _activeSoundMode = _soundEnhancer.ActiveMode;
            }
            else if (Enum.TryParse<SoundPresetMode>(_settings?.SoundLab?.ActiveSoundMode, ignoreCase: true, out var savedMode))
            {
                _activeSoundMode = savedMode;
            }
            NotifySoundModeProperties();
            NotifySoundLabChips();
            RefreshFocusAndScenes();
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

                // Diff MasterPlaybackRoutes in place to stop ComboBox/UI thrashing
                SyncMasterPlaybackRoutes(renders);

                OnPropertyChanged(nameof(HasNoOutputDevices));
                RefreshDualOutputOptions();
                OnPropertyChanged(nameof(HasNoInputDevices));
                NotifySoundLabChips();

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
                var hiddenApps = _settings?.General.HiddenMixerApps;
                HashSet<string>? hiddenSet = hiddenApps != null && hiddenApps.Count > 0
                    ? new HashSet<string>(hiddenApps.Where(x => !string.IsNullOrWhiteSpace(x)), StringComparer.OrdinalIgnoreCase)
                    : null;
                var pinnedApps = _settings?.General.PinnedMixerApps;
                HashSet<string>? pinnedSet = pinnedApps != null && pinnedApps.Count > 0
                    ? new HashSet<string>(
                        pinnedApps.Select(NormalizeMixerAppKey).Where(x => !string.IsNullOrEmpty(x)),
                        StringComparer.OrdinalIgnoreCase)
                    : null;
                var existingMap = Sessions.GroupBy(s => s.GroupKey, StringComparer.OrdinalIgnoreCase)
                                          .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                var currentRoutes = _routingService.GetActiveRoutes();

                string searchTrimmed = _appSearchQuery.Trim();
                bool hasSearch = searchTrimmed.Length > 0;
                int totalNonHiddenCount = 0;

                var updatedList = new List<FlyoutSessionViewModel>();

                foreach (var s in activeSessions)
                {
                    if (hiddenSet != null &&
                        ((!string.IsNullOrWhiteSpace(s.ProcessName) && hiddenSet.Contains(s.ProcessName)) ||
                         (!string.IsNullOrWhiteSpace(s.GroupKey) && hiddenSet.Contains(s.GroupKey))))
                    {
                        continue;
                    }

                    totalNonHiddenCount++;

                    if (hasSearch)
                    {
                        bool matchesDisplay = !string.IsNullOrWhiteSpace(s.DisplayName) &&
                                              s.DisplayName.Contains(searchTrimmed, StringComparison.OrdinalIgnoreCase);
                        bool matchesProcess = !string.IsNullOrWhiteSpace(s.ProcessName) &&
                                              s.ProcessName.Contains(searchTrimmed, StringComparison.OrdinalIgnoreCase);
                        if (!matchesDisplay && !matchesProcess)
                        {
                            continue;
                        }
                    }

                    bool isPinned = pinnedSet != null &&
                                    ((!string.IsNullOrWhiteSpace(s.ProcessName) && pinnedSet.Contains(NormalizeMixerAppKey(s.ProcessName))) ||
                                     (!string.IsNullOrWhiteSpace(s.GroupKey) && pinnedSet.Contains(NormalizeMixerAppKey(s.GroupKey))));
                    bool isFocused = IsSessionFocused(s.ProcessName, s.GroupKey);

                    string? currentRoute = null;
                    if (currentRoutes.TryGetValue(s.ProcessName, out var r1)) currentRoute = r1;
                    else if (currentRoutes.TryGetValue(s.GroupKey, out var r2)) currentRoute = r2;
                    else currentRoute = _routingService.GetProcessRoute(s.ProcessName) ?? _routingService.GetProcessRoute(s.GroupKey);

                    if (existingMap.TryGetValue(s.GroupKey, out var existingVm))
                    {
                        existingVm.Volume = s.Volume;
                        existingVm.IsMuted = s.IsMuted;
                        existingVm.IsPinned = isPinned;
                        existingVm.IsFocused = isFocused;
                        existingVm.IsRecentlyActive = s.IsRecentlyActive;
                        existingVm.UpdateAvailableDevices(MasterPlaybackRoutes, currentRoute);
                        updatedList.Add(existingVm);
                    }
                    else
                    {
                        var newVm = new FlyoutSessionViewModel(
                            _routingService,
                            _licenseService,
                            () => RequestPaywall?.Invoke(this, EventArgs.Empty))
                        {
                            GroupKey = s.GroupKey,
                            ProcessName = s.ProcessName,
                            DisplayName = s.DisplayName,
                            ProcessId = (uint)s.PrimaryProcessId,
                            Icon = s.GroupKey.StartsWith('#') ? null : AppIconProvider.GetIcon(s.IconPath, s.PrimaryProcessId),
                            Volume = s.Volume,
                            IsMuted = s.IsMuted,
                            PeakValue = s.PeakValue,
                            IsPinned = isPinned,
                            IsFocused = isFocused,
                            IsRecentlyActive = s.IsRecentlyActive
                        };
                        newVm.UpdateAvailableDevices(MasterPlaybackRoutes, currentRoute);
                        updatedList.Add(newVm);
                    }
                }

                // Stable sort: pinned apps first, then unpinned active apps
                if (updatedList.Count > 1 && pinnedSet != null)
                {
                    updatedList = updatedList.OrderByDescending(x => x.IsPinned).ToList();
                }

                _totalActiveAppsCount = totalNonHiddenCount;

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
                OnPropertyChanged(nameof(TotalActiveAppsCount));
                OnPropertyChanged(nameof(HasAnyActiveApps));
                OnPropertyChanged(nameof(ActiveAppsCountText));
                OnPropertyChanged(nameof(ShowAppSearchBox));
                OnPropertyChanged(nameof(HasNoSessions));
                OnPropertyChanged(nameof(HiddenMixerAppsCount));
                OnPropertyChanged(nameof(HasHiddenMixerApps));
                OnPropertyChanged(nameof(ShowHiddenMixerAppsText));
                OnPropertyChanged(nameof(IsAppFocusActive));
                OnPropertyChanged(nameof(FocusedAppDisplayName));
                OnPropertyChanged(nameof(FocusBannerText));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void SyncMasterPlaybackRoutes(IReadOnlyList<AudioDeviceInfo> renders)
        {
            var desired = new List<RoutingDeviceOption>(renders.Count + 1)
            {
                RoutingDeviceOption.CreateDefault()
            };
            foreach (var d in renders)
            {
                desired.Add(RoutingDeviceOption.FromDeviceInfo(d));
            }

            for (int i = MasterPlaybackRoutes.Count - 1; i >= 0; i--)
            {
                var existing = MasterPlaybackRoutes[i];
                if (!desired.Any(d => d.IsSystemDefault == existing.IsSystemDefault &&
                                      string.Equals(d.Id, existing.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    MasterPlaybackRoutes.RemoveAt(i);
                }
            }

            for (int idx = 0; idx < desired.Count; idx++)
            {
                var target = desired[idx];
                int existingIdx = -1;
                for (int j = 0; j < MasterPlaybackRoutes.Count; j++)
                {
                    var cur = MasterPlaybackRoutes[j];
                    if (cur.IsSystemDefault == target.IsSystemDefault &&
                        string.Equals(cur.Id, target.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        existingIdx = j;
                        break;
                    }
                }

                if (existingIdx == -1)
                {
                    MasterPlaybackRoutes.Insert(Math.Min(idx, MasterPlaybackRoutes.Count), target);
                }
                else
                {
                    var cur = MasterPlaybackRoutes[existingIdx];
                    if (!string.Equals(cur.DisplayName, target.DisplayName, StringComparison.Ordinal) ||
                        !string.Equals(cur.Icon, target.Icon, StringComparison.Ordinal))
                    {
                        MasterPlaybackRoutes[existingIdx] = target;
                    }
                    if (existingIdx != idx && idx < MasterPlaybackRoutes.Count)
                    {
                        MasterPlaybackRoutes.Move(existingIdx, idx);
                    }
                }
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
            if (_nowPlaying != null && _nowPlayingChangedHandler != null)
            {
                _nowPlaying.Changed -= _nowPlayingChangedHandler;
            }
            if (_profileManager != null && _activeProfileChangedHandler != null)
            {
                _profileManager.ActiveProfileChanged -= _activeProfileChangedHandler;
            }
            if (_soundEnhancer != null && _soundModeChangedHandler != null)
            {
                _soundEnhancer.ModeChanged -= _soundModeChangedHandler;
            }
            if (_btStereoGuard != null && _btStereoProtectedHandler != null)
            {
                _btStereoGuard.StereoProtected -= _btStereoProtectedHandler;
            }
            if (_publicSafeMode != null && _publicSafeTriggeredHandler != null)
            {
                _publicSafeMode.PublicSafeTriggered -= _publicSafeTriggeredHandler;
            }
            if (_syncedLyrics != null && _lyricsUpdatedHandler != null)
            {
                _syncedLyrics.LyricsUpdated -= _lyricsUpdatedHandler;
            }
            if (_appFocusMixer != null && _focusStateChangedHandler != null)
            {
                _appFocusMixer.FocusStateChanged -= _focusStateChangedHandler;
            }

            DisposeFocusAndScenes();

            _cachedArtBytes = null;
            _cachedArtImage = null;
            Profiles.Clear();
            Sessions.Clear();
            OutputDevices.Clear();
            InputDevices.Clear();
            MasterPlaybackRoutes.Clear();
        }

        // Partial hooks implemented in FlyoutViewModel.Focus.cs & FlyoutViewModel.Scenes.cs
        partial void InitializeFocusAndScenes();
        partial void RefreshFocusAndScenes();
        partial void NotifyFocusAndScenesLocalizationChanged();
        partial void NotifyFocusAndScenesLicenseChanged();
        partial void DisposeFocusAndScenes();
    }
}
