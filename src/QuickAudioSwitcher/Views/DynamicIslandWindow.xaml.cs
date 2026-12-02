using QuickAudioSwitcher.Localization;
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;
using Wpf.Ui.Controls;

namespace QuickAudioSwitcher.Views
{
    /// <summary>
    /// 1:1 Bloom Dynamic Island for Windows:
    ///  - Top Bar (Main Row): Live Clock / Pomodoro Countdown in center, 5-Bar Spring Visualizer + 22x22 Album Art wings
    ///    when media is active, Battery/CPU &amp; RAM/Disk telemetry wings on hover, or Device + Volume + Mic status when idle.
    ///  - Floating Side Activity Bubble: Right MusicBubble (album art).
    ///  - Expanded Panels: Command Center (Wi-Fi/Output/Bluetooth/Notch Mode tiles, 6 circular quick actions, Volume + Per-App
    ///    Mixer + App Route Pill + Chat-Mix drawer, Display Brightness, Audio Studio Bar), Calendar &amp; Pomodoro Timer Split View
    ///    with Focus Mute &amp; Sleep Fade, Connected Devices with 1-Click Audio Profiles, and Classic/Compact Music Player.
    /// </summary>
    public partial class DynamicIslandWindow : Window
    {
        private enum Mode { Hidden, Rest, Peek, Compact, Event, Media, Panel }

        private const double MinimalRestMediaWidth = 236;
        private const double RestWidth = 236, RestMediaWidth = 304, RestMediaMicMutedWidth = 326, RestHoverTelemetryWidth = 340, RestHeight = 36, RestRadius = 18;
        private const double PeekWidth = 360, PeekHeight = 56, PeekRadius = 28;
        private const double CompactWidth = 264, CompactHeight = 36, CompactRadius = 18;
        private const double EventWidth = 340, EventPromptWidth = 416, EventRadius = 28;
        private const double MediaWidth = 380, MediaHeight = 168, MediaRadius = 30;

        private static readonly Brush Blue = Frozen("#FF4CC2FF");
        private static readonly Brush Red = Frozen("#FFFF99A4");
        private static readonly Brush Green = Frozen("#FF6CCB5F");
        private static readonly Brush Orange = Frozen("#FFFF9F43");
        private static readonly Brush Purple = Frozen("#FFA78BFA");

        private readonly AppSettings _settings;
        private readonly ILicenseService? _license;
        private readonly INowPlayingService? _nowPlaying;
        private IMicrophoneWatcher? _micWatcher;
        private IAudioDeviceService? _devices;
        private IAudioSessionService? _sessions;
        private IChatMixEngine? _chatMix;
        private IAudioRoutingService? _routing;
        private ISpatialAudioService? _spatial;
        private IProfileManager? _profiles;
        private SoloFocusService? _soloFocus;
        private CallAutopilotService? _callAutopilot;
        private Func<string?>? _getForegroundProcessName;
        private readonly DispatcherTimer _restTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
        private readonly IslandStateMachine _machine = new();
        private readonly DispatcherTimer _machineTimer = new();
        private readonly DeviceChangeDetector _detector = new();
        private DateTime _lastAppDeviceNoticeUtc = DateTime.MinValue;
        private double _eventWidth = EventWidth;
        private double _eventHeight = 60;
        private Action? _eventAction;
        private Action? _eventDismissAction;
        private bool _draggingVolume;

        /// <summary>True when Pro features are unlocked (Pro license or active trial, or no license service attached).</summary>
        public bool IsProUnlocked => _license == null || _license.IsPro;

        /// <summary>True when the expanded Dynamic Island panel is currently open.</summary>
        public bool IsPanelExpanded => _mode == Mode.Panel;

        private bool _isClosed;
        private bool _displayPaused;

        // M-1: stored singleton event delegates for deterministic unsubscription on Closed
        private EventHandler? _nowPlayingChangedHandler;
        private EventHandler<bool>? _micActiveChangedHandler;
        private EventHandler<LicenseStatus>? _licenseChangedHandler;
        private EventHandler<(string DeviceId, float Volume, bool IsMuted)>? _deviceVolumeChangedHandler;
        private EventHandler<(string DeviceId, ERole Role)>? _defaultDeviceChangedHandler;
        private EventHandler? _devicesChangedHandler;
        private EventHandler? _sessionsChangedHandler;
        private EventHandler<(string GroupKey, float Volume, bool IsMuted)>? _sessionVolumeChangedHandler;
        private EventHandler<ChatMixState>? _chatMixBalanceChangedHandler;
        private EventHandler<(string ProcessNameOrGroup, string? DeviceId)>? _processRouteChangedHandler;
        private EventHandler<bool>? _spatialAudioChangedHandler;
        private EventHandler<AudioProfile?>? _activeProfileChangedHandler;
        private EventHandler? _soloFocusChangedHandler;
        private EventHandler? _callAutopilotPausedHandler;
        private EventHandler? _callAutopilotResumedHandler;

        /// <summary>The user pressed "Use now" on a connected device (id, playback or recording).</summary>
        public event Action<string, EDataFlow>? UseDeviceRequested;
        /// <summary>The user pressed the quick-switch button in the peek or Command Center Output tile.</summary>
        public event Action? QuickSwitchRequested;
        /// <summary>A Free user interacted with a Pro module and requested opening the Pro upgrade / trial paywall.</summary>
        public event Action? OpenPaywallRequested;
        /// <summary>A Free user clicked the 10-second live preview CTA for the 4 floating Pro surfaces.</summary>
        public event Action? PreviewProSurfacesRequested;
        /// <summary>Raised whenever the active Dynamic Island accent color changes (theme switch or adaptive album art).</summary>
        public event Action<Color>? AccentColorChanged;

        private Color _accentColor = Color.FromRgb(0x4C, 0xC2, 0xFF);
        private Brush _accentBrush = Blue;
        private Brush _accentBgSoft = Frozen("#284CC2FF");
        private Brush _accentBgMedium = Frozen("#334CC2FF");
        private Brush _accentBorder = Frozen("#884CC2FF");

        private double _restRatio;
        private double _peekRatio;
        private readonly DispatcherTimer _eventTimer;
        private readonly DispatcherTimer _leaveTimer;
        private readonly DispatcherTimer _hoverEnterTimer = new() { Interval = TimeSpan.FromMilliseconds(65) };
        private readonly DispatcherTimer _hoverOpenPanelTimer = new() { Interval = TimeSpan.FromMilliseconds(160) };
        private readonly DispatcherTimer _hoverLeaveTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
        private readonly DispatcherTimer _panelLeaveTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
        private readonly DispatcherTimer _timelineTimer;
        private readonly UIElement[] _panels;

        private Mode _mode = Mode.Hidden;
        private UIElement? _activePanel;
        private bool _pointerInside;
        private bool _hoverTelemetryActive;
        private bool _hoverPreExpandActive;
        private double _targetRadius = CompactRadius;
        private double _springW = RestWidth, _springH = RestHeight, _springR = RestRadius;
        private double _velW, _velH, _velR;
        private double _targetW = RestWidth, _targetH = RestHeight, _targetR = RestRadius;
        private bool _springRunning;
        private long _lastSpringTimestamp;
        private readonly object _islandVolLock = new();
        private (string DeviceId, float Level, bool Unmute)? _pendingIslandMasterVol;
        private bool _islandVolWriterRunning;
        private byte[]? _artBytes;
        private BitmapSource? _artImage;

        public static readonly DependencyProperty PillRadiusProperty = DependencyProperty.Register(
            nameof(PillRadius), typeof(double), typeof(DynamicIslandWindow),
            new PropertyMetadata(CompactRadius, (d, e) =>
            {
                var w = (DynamicIslandWindow)d;
                double r = (double)e.NewValue;
                w._springR = r;
                w.PillContent.CornerRadius = new CornerRadius(r);
                if (!w._springRunning) w.UpdateContourGeometry();
            }));

        public double PillRadius
        {
            get => (double)GetValue(PillRadiusProperty);
            set => SetValue(PillRadiusProperty, value);
        }

        public DynamicIslandWindow(AppSettings settings, ILicenseService? license = null, INowPlayingService? nowPlaying = null,
            IMicrophoneWatcher? micWatcher = null)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _license = license;
            _nowPlaying = nowPlaying;
            _micWatcher = micWatcher;
            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();
            _panels = [RestPanel, PeekPanel, PanelPanel, CompactPanel, EventPanel, MediaPanel];
            Pill.SizeChanged += (_, _) =>
            {
                if (_springRunning) return;
                UpdateContourGeometry();
                UpdateActivityBubblePositions();
            };
            ApplyNotchStyle();
            InitializePanel();
            InitializeExtras();
            ApplyAccentTheme(notify: false);

            _eventTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };

            _machine.StateChanged += OnMachineState;
            _machine.NoticeAbsorbed += _ => { if (_mode == Mode.Peek) UpdatePeek(); };
            _machineTimer.Tick += (_, _) =>
            {
                try { _machineTimer.Stop(); _machine.Tick(DateTime.UtcNow); ArmMachineTimer(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            };

            _leaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _leaveTimer.Tick += (_, _) =>
            {
                try
                {
                    _leaveTimer.Stop();
                    if (!_pointerInside && _mode == Mode.Media) SettleToIdle();
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            };

            _timelineTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _timelineTimer.Tick += (_, _) =>
            {
                try { UpdateTimeline(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            };

            _restTimer.Tick += (_, _) =>
            {
                try
                {
                    _restTimer.Stop();
                    RunDeviceDetector(announce: true);
                    if (_mode == Mode.Peek) { if (!_draggingVolume) UpdatePeek(); }
                    else if (_mode == Mode.Panel)
                    {
                        if (_renameBox == null && !_menuOpen && !_draggingRowVolume)
                        {
                            if (_activeTab == NotchTab.CommandCenter)
                            {
                                if (!_draggingNotchVol && !_draggingBrightness) UpdateCommandCenterUi();
                            }
                            else if (_activeTab == NotchTab.Media)
                            {
                                if (!_draggingNotchVol) UpdateNotchVolume();
                            }
                            else if (_activeTab == NotchTab.Devices) { BuildPanel(); Morph(CurrentPanelWidth(), PanelPixelHeight(), PanelRadius, PanelPanel); }
                        }
                    }
                    else if (_mode == Mode.Rest || _mode == Mode.Hidden) OnNowPlayingChanged();
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            };

            RestTrack.SizeChanged += (_, _) => RestFill.Width = _restRatio * RestTrack.ActualWidth;
            PeekTrack.SizeChanged += (_, _) => PeekFill.Width = _peekRatio * PeekTrack.ActualWidth;

            _hoverEnterTimer.Tick += (_, _) =>
            {
                try
                {
                    _hoverEnterTimer.Stop();
                    if (!_pointerInside) return;
                    if (_mode == Mode.Compact && _nowPlaying?.Current != null)
                    {
                        OpenNotchView(ParseDefaultTab());
                    }
                    else if (_mode == Mode.Rest)
                    {
                        if (_settings.DynamicIsland.OpenOnHover)
                        {
                            _hoverTelemetryActive = false;
                            _hoverPreExpandActive = true;
                            Morph(GetDesiredRestWidth(), GetDesiredRestHeight(), GetDesiredRestHeight() / 2.0, RestPanel);
                        }
                        else
                        {
                            _hoverPreExpandActive = false;
                            _hoverTelemetryActive = true;
                            UpdateRest();
                            Morph(GetDesiredRestWidth(), RestHeight, RestRadius, RestPanel);
                        }
                    }
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            };

            _hoverOpenPanelTimer.Tick += (_, _) =>
            {
                try
                {
                    _hoverOpenPanelTimer.Stop();
                    if (_pointerInside && _mode is Mode.Rest or Mode.Compact && IsIslandEnabled)
                    {
                        OpenNotchView(ParseDefaultTab());
                    }
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            };

            _hoverLeaveTimer.Tick += (_, _) =>
            {
                try
                {
                    _hoverLeaveTimer.Stop();
                    if (_pointerInside) return;
                    _hoverTelemetryActive = false;
                    _hoverPreExpandActive = false;
                    if (_mode == Mode.Rest)
                    {
                        UpdateRest();
                        Morph(GetDesiredRestWidth(), RestHeight, RestRadius, RestPanel);
                    }
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            };

            _panelLeaveTimer.Tick += (_, _) =>
            {
                try
                {
                    _panelLeaveTimer.Stop();
                    if (_mode == Mode.Panel &&
                        !_proPreviewActive &&
                        !Pill.IsMouseOver &&
                        !_menuOpen &&
                        _renameBox == null &&
                        !_isEditingTimer &&
                        !_isEditingNote &&
                        !_draggingNotchVol &&
                        !_draggingRowVolume &&
                        !_draggingBrightness &&
                        !_draggingChatMix &&
                        !_draggingStereoBalance &&
                        !_draggingNotchSeek &&
                        _draggingTileKey == null)
                    {
                        CloseDevicePanel();
                    }
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            };

            Pill.MouseEnter += (_, _) =>
            {
                _pointerInside = true;
                _leaveTimer.Stop();
                _hoverLeaveTimer.Stop();
                _panelLeaveTimer.Stop();
                if (_mode is Mode.Rest or Mode.Compact or Mode.Peek or Mode.Event && !_displayPaused)
                {
                    if (!_altGhostTimer.IsEnabled) _altGhostTimer.Start();
                }
                if (_mode is Mode.Rest or Mode.Compact)
                {
                    _hoverEnterTimer.Stop();
                    _hoverEnterTimer.Start();
                    if (_settings.DynamicIsland.OpenOnHover)
                    {
                        _hoverOpenPanelTimer.Stop();
                        _hoverOpenPanelTimer.Start();
                    }
                }
            };
            Pill.MouseLeave += (_, _) =>
            {
                _pointerInside = false;
                _hoverEnterTimer.Stop();
                _hoverOpenPanelTimer.Stop();
                _altGhostTimer.Stop();
                if (_altGhostActive) ResetAltGhostState();
                if (_mode == Mode.Media) _leaveTimer.Start();
                if (_mode == Mode.Panel)
                {
                    _panelLeaveTimer.Stop();
                    _panelLeaveTimer.Start();
                }
                if (_draggingVolume) return;
                if (_mode == Mode.Rest)
                {
                    _hoverLeaveTimer.Stop();
                    _hoverLeaveTimer.Start();
                }
                _machine.PointerLeft(DateTime.UtcNow);
                ArmMachineTimer();
            };

            _nowPlayingChangedHandler = (_, _) => { if (!_isClosed) Dispatcher.BeginInvoke(OnNowPlayingChanged); };
            _micActiveChangedHandler = (_, _) => { if (!_isClosed) Dispatcher.BeginInvoke(OnNowPlayingChanged); };
            _licenseChangedHandler = (_, _) => { if (!_isClosed) Dispatcher.BeginInvoke(RefreshProBadgesUi); };

            if (_nowPlaying != null)
            {
                _nowPlaying.Changed += _nowPlayingChangedHandler;
            }
            if (_micWatcher != null)
            {
                _micWatcher.MicActiveStateChanged += _micActiveChangedHandler;
            }
            if (_license != null)
            {
                _license.LicenseChanged += _licenseChangedHandler;
            }
            Closed += (_, _) =>
            {
                _isClosed = true;
                _proPreviewActive = false;
                _eventTimer.Stop();
                _machineTimer.Stop();
                _leaveTimer.Stop();
                _timelineTimer.Stop();
                _restTimer.Stop();
                _volSyncTimer?.Stop();
                _loopbackSpectrum.Dispose();
                _eventAction = null;
                _eventDismissAction = null;
                UnsubscribeAllSingletons();
            };
        }

        private void UnsubscribeAllSingletons()
        {
            if (_nowPlaying != null && _nowPlayingChangedHandler != null) _nowPlaying.Changed -= _nowPlayingChangedHandler;
            if (_micWatcher != null && _micActiveChangedHandler != null) _micWatcher.MicActiveStateChanged -= _micActiveChangedHandler;
            if (_license != null && _licenseChangedHandler != null) _license.LicenseChanged -= _licenseChangedHandler;
            if (_devices != null)
            {
                if (_deviceVolumeChangedHandler != null) _devices.DeviceVolumeChanged -= _deviceVolumeChangedHandler;
                if (_defaultDeviceChangedHandler != null) _devices.DefaultDeviceChanged -= _defaultDeviceChangedHandler;
                if (_devicesChangedHandler != null) _devices.DevicesChanged -= _devicesChangedHandler;
            }
            if (_sessions != null)
            {
                if (_sessionsChangedHandler != null) _sessions.SessionsChanged -= _sessionsChangedHandler;
                if (_sessionVolumeChangedHandler != null) _sessions.SessionVolumeChanged -= _sessionVolumeChangedHandler;
            }
            if (_chatMix != null && _chatMixBalanceChangedHandler != null) _chatMix.BalanceChanged -= _chatMixBalanceChangedHandler;
            if (_routing != null && _processRouteChangedHandler != null) _routing.ProcessRouteChanged -= _processRouteChangedHandler;
            if (_spatial != null && _spatialAudioChangedHandler != null) _spatial.SpatialAudioChanged -= _spatialAudioChangedHandler;
            if (_profiles != null && _activeProfileChangedHandler != null) _profiles.ActiveProfileChanged -= _activeProfileChangedHandler;
            if (_soloFocus != null && _soloFocusChangedHandler != null) _soloFocus.StateChanged -= _soloFocusChangedHandler;
            if (_callAutopilot != null)
            {
                if (_callAutopilotPausedHandler != null) _callAutopilot.PausedForCall -= _callAutopilotPausedHandler;
                if (_callAutopilotResumedHandler != null) _callAutopilot.ResumedAfterCall -= _callAutopilotResumedHandler;
            }
        }

        /// <summary>The resting pill shows the default output and its volume; it follows the device service.</summary>
        public void AttachDeviceService(IAudioDeviceService devices)
        {
            if (ReferenceEquals(_devices, devices)) return;
            if (_devices != null)
            {
                if (_deviceVolumeChangedHandler != null) _devices.DeviceVolumeChanged -= _deviceVolumeChangedHandler;
                if (_defaultDeviceChangedHandler != null) _devices.DefaultDeviceChanged -= _defaultDeviceChangedHandler;
                if (_devicesChangedHandler != null) _devices.DevicesChanged -= _devicesChangedHandler;
            }
            _devices = devices;
            _deviceVolumeChangedHandler ??= (_, args) =>
            {
                QueueVolumeSync(args.Volume, args.IsMuted);
                QueueRestRefresh();
            };
            _defaultDeviceChangedHandler ??= (_, _) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (_isClosed) return;
                    if (_mode == Mode.Panel && (_activeTab == NotchTab.Media || _activeTab == NotchTab.CommandCenter || _activeTab == NotchTab.Devices))
                    {
                        UpdateNotchVolume();
                        if (_activeTab == NotchTab.Devices) BuildPanel();
                    }
                });
                QueueRestRefresh();
            };
            _devicesChangedHandler ??= (_, _) => QueueRestRefresh();
            RunDeviceDetector(announce: false);
            devices.DeviceVolumeChanged += _deviceVolumeChangedHandler;
            devices.DefaultDeviceChanged += _defaultDeviceChangedHandler;
            devices.DevicesChanged += _devicesChangedHandler;
            QueueRestRefresh();
        }

        private DispatcherTimer? _volSyncTimer;
        private (float Volume, bool Muted)? _pendingVolSync;

        private void QueueVolumeSync(float volume, bool isMuted)
        {
            if (_isClosed) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosed) return;
                _pendingVolSync = (volume, isMuted);
                if (_volSyncTimer == null)
                {
                    _volSyncTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(20) };
                    _volSyncTimer.Tick += (_, _) =>
                    {
                        _volSyncTimer.Stop();
                        if (_isClosed || _draggingNotchVol) return;
                        if (_pendingVolSync is { } latest)
                        {
                            _pendingVolSync = null;
                            if (_mode == Mode.Panel && (_activeTab == NotchTab.Media || _activeTab == NotchTab.CommandCenter || _activeTab == NotchTab.Devices))
                            {
                                UpdateNotchVolume();
                            }
                            else if (_mode == Mode.Rest)
                            {
                                UpdateRest();
                            }
                        }
                    };
                }
                if (!_volSyncTimer.IsEnabled) _volSyncTimer.Start();
            });
        }

        /// <summary>Windows raises several events for one change (one per role): update the pill once, 150 ms after the first.</summary>
        private void QueueRestRefresh()
        {
            if (_isClosed) return;
            Dispatcher.BeginInvoke(() => { if (!_isClosed && !_restTimer.IsEnabled) _restTimer.Start(); });
        }

        private bool HasActiveMedia =>
            _settings.DynamicIsland.ShowNowPlaying && _nowPlaying?.Current != null &&
            (!string.IsNullOrWhiteSpace(_nowPlaying.Current.Title) || _nowPlaying.Current.IsPlaying);

        private bool ShouldShowRest =>
            IsIslandEnabled && BaseAllowed && _settings.DynamicIsland.ShowRest &&
            (_devices != null || !string.Equals(_settings.DynamicIsland.NotchMode, "peek", StringComparison.OrdinalIgnoreCase) ||
             _pointerInside || HasActiveMedia || _timerRemainingSeconds > 0 || _timerFinished);

        private double GetDesiredRestWidth()
        {
            double boost = _hoverPreExpandActive ? 14.0 : 0.0;
            if (HasActiveMedia)
            {
                bool micMuted = PeekInput?.IsMuted == true;
                // Minimal style drops the track title (bars + clock + artwork only), so the pill is narrower.
                double mediaWidth = IsMinimalStyle ? MinimalRestMediaWidth : RestMediaWidth;
                return mediaWidth + (micMuted ? RestMediaMicMutedWidth - RestMediaWidth : 0) + boost;
            }
            if (_hoverTelemetryActive) return RestHoverTelemetryWidth;
            if (string.Equals(_settings.DynamicIsland.NotchMode, "peek", StringComparison.OrdinalIgnoreCase) &&
                _timerRemainingSeconds <= 0 && !_timerFinished && !MicInUse)
            {
                return 164 + boost;
            }
            return RestWidth + boost;
        }

        private double GetDesiredRestHeight() => _hoverPreExpandActive ? RestHeight + 2.0 : RestHeight;

        private void UpdateRest()
        {
            UpdateTopClockAndTimerUi();

            bool media = HasActiveMedia;
            bool hoverTelemetry = !media && _hoverTelemetryActive;

            // Left Wing: Visualizer + short track title (media) | Telemetry Battery+CPU (hover) | Device+Volume+% (idle)
            RestMediaLeftPanel.Visibility = media ? Visibility.Visible : Visibility.Collapsed;
            TelemetryLeftPanel.Visibility = hoverTelemetry ? Visibility.Visible : Visibility.Collapsed;
            RestDeviceWing.Visibility = (!media && !hoverTelemetry) ? Visibility.Visible : Visibility.Collapsed;

            // Right Wing: Red Mic-Muted Badge + 22x22 Album Art (media) | Telemetry RAM+Disk (hover) | Mic Status (idle)
            RestMediaRightPanel.Visibility = media ? Visibility.Visible : Visibility.Collapsed;
            TelemetryRightPanel.Visibility = hoverTelemetry ? Visibility.Visible : Visibility.Collapsed;
            RestRightIdlePanel.Visibility = (!media && !hoverTelemetry) ? Visibility.Visible : Visibility.Collapsed;

            if (media)
            {
                bool hasArt = _artImage != null;
                RestArtImage.Visibility = hasArt ? Visibility.Visible : Visibility.Collapsed;
                RestArtGlow.Visibility = hasArt && _settings.DynamicIsland.AmbienceGlowEnabled && !IsMinimalStyle ? Visibility.Visible : Visibility.Collapsed;
                RestArtPlaceholder.Visibility = hasArt ? Visibility.Collapsed : Visibility.Visible;
                RestTrackTitle.Text = _nowPlaying?.Current?.Title ?? string.Empty;
            }
            else if (hoverTelemetry)
            {
                UpdateTelemetryStrip();
            }

            if (_devices != null)
            {
                var output = PeekOutput;
                var input = PeekInput;

                bool muted = output?.IsMuted == true;
                SetRestIcon(muted ? SymbolRegular.SpeakerMute24
                    : output == null ? SymbolRegular.Warning24
                    : DeviceKinds.IsPersonalAudio(output) ? SymbolRegular.Headphones24
                    : SymbolRegular.Speaker224);
                double percent = output == null ? 0 : Math.Clamp(output.MasterVolume, 0f, 1f) * 100.0;
                RestFill.Background = muted ? Frozen("#FF8A8A8A") : RestVolumeBrush;
                _restRatio = muted ? 0 : percent / 100.0;
                RestFill.Width = _restRatio * RestTrack.ActualWidth;
                RestVolPercent.Text = muted ? "0%" : $"{(int)Math.Round(percent)}%";
                RestVolPercent.Foreground = muted ? Red : (Brush)FindResource("IslandSubtext");

                bool micMuted = input?.IsMuted == true;
                bool micActive = MicInUse;
                RestMicDot.Fill = micMuted ? Red : Orange;
                RestMicDot.Visibility = (micMuted || micActive) ? Visibility.Visible : Visibility.Collapsed;
                RestRightStatusIcon.Symbol = micMuted ? SymbolRegular.MicOff24 : SymbolRegular.Mic24;
                RestRightStatusIcon.Foreground = micMuted ? Red : micActive ? Orange : Frozen("#77FFFFFF");
                RestMediaMicMutedBadge.Visibility = micMuted ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                RestMediaMicMutedBadge.Visibility = Visibility.Collapsed;
            }

            UpdateAmbientGlow();
            UpdateActivityBubbles();
        }

        private void UpdateTelemetryStrip()
        {
            var snap = BloomSystemService.GetTelemetrySnapshot();
            TelemetryBatteryText.Text = $"{snap.BatteryPercent}%";
            TelemetryBatteryIcon.Symbol = snap.IsCharging ? SymbolRegular.Flash24 : SymbolRegular.Battery524;
            TelemetryBatteryIcon.Foreground = snap.IsCharging ? Green : snap.BatteryPercent <= 20 ? Red : Green;
            TelemetryCpuText.Text = $"{snap.CpuPercent}%";
            TelemetryRamText.Text = $"{snap.RamPercent}%";
            TelemetryDiskText.Text = $"{snap.DiskFreeGb}GB";
        }

        /// <summary>The microphone watcher is created after the island at start-up; hook it up once it exists.</summary>
        public void AttachMicrophoneWatcher(IMicrophoneWatcher watcher)
        {
            if (ReferenceEquals(_micWatcher, watcher)) return;
            if (_micWatcher != null && _micActiveChangedHandler != null)
            {
                _micWatcher.MicActiveStateChanged -= _micActiveChangedHandler;
            }
            _micWatcher = watcher;
            _micActiveChangedHandler ??= (_, _) => { if (!_isClosed) Dispatcher.BeginInvoke(OnNowPlayingChanged); };
            watcher.MicActiveStateChanged += _micActiveChangedHandler;
            if (!_isClosed) Dispatcher.BeginInvoke(OnNowPlayingChanged);
        }

        /// <summary>Attaches the per-app session service and optional Chat-Mix engine for the Mixer drawer.</summary>
        public void AttachSessionServices(IAudioSessionService sessions, IChatMixEngine? chatMix = null)
        {
            if (!ReferenceEquals(_sessions, sessions))
            {
                if (_sessions != null)
                {
                    if (_sessionsChangedHandler != null) _sessions.SessionsChanged -= _sessionsChangedHandler;
                    if (_sessionVolumeChangedHandler != null) _sessions.SessionVolumeChanged -= _sessionVolumeChangedHandler;
                }
                _sessions = sessions;
                _sessionsChangedHandler ??= (_, _) =>
                {
                    if (_isClosed) return;
                    Dispatcher.BeginInvoke(() =>
                    {
                        OnSessionsUpdated();
                        if (_mode == Mode.Panel && _activeTab == NotchTab.Media) UpdateMediaAppVolumeRow();
                    });
                };
                _sessionVolumeChangedHandler ??= (_, ev) =>
                {
                    if (_isClosed) return;
                    Dispatcher.BeginInvoke(() =>
                    {
                        OnSessionVolumeUpdated(ev.GroupKey, ev.Volume, ev.IsMuted);
                        if (_mode == Mode.Panel && _activeTab == NotchTab.Media) UpdateMediaAppVolumeRow();
                    });
                };
                sessions.SessionsChanged += _sessionsChangedHandler;
                sessions.SessionVolumeChanged += _sessionVolumeChangedHandler;
            }
            if (chatMix != null && !ReferenceEquals(_chatMix, chatMix))
            {
                if (_chatMix != null && _chatMixBalanceChangedHandler != null)
                {
                    _chatMix.BalanceChanged -= _chatMixBalanceChangedHandler;
                }
                _chatMix = chatMix;
                _chatMixBalanceChangedHandler ??= (_, _) => { if (!_isClosed) Dispatcher.BeginInvoke(UpdateChatMixUi); };
                chatMix.BalanceChanged += _chatMixBalanceChangedHandler;
            }
            if (!_isClosed)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (_mode == Mode.Panel && _activeTab == NotchTab.CommandCenter && _appMixerOpen) BuildMixerTab();
                });
            }
        }

        /// <summary>Attaches Pro audio services (per-app routing, spatial 3D audio, and 1-click profiles).</summary>
        public void AttachProAudioServices(IAudioRoutingService? routing, ISpatialAudioService? spatial, IProfileManager? profiles)
        {
            if (routing != null && !ReferenceEquals(_routing, routing))
            {
                if (_routing != null && _processRouteChangedHandler != null) _routing.ProcessRouteChanged -= _processRouteChangedHandler;
                _routing = routing;
                _processRouteChangedHandler ??= (_, _) =>
                {
                    if (!_isClosed) Dispatcher.BeginInvoke(() =>
                    {
                        if (_mode == Mode.Panel && _activeTab == NotchTab.CommandCenter && _appMixerOpen && _draggingTileKey == null)
                            BuildMixerTab();
                    });
                };
                routing.ProcessRouteChanged += _processRouteChangedHandler;
            }
            if (spatial != null && !ReferenceEquals(_spatial, spatial))
            {
                if (_spatial != null && _spatialAudioChangedHandler != null) _spatial.SpatialAudioChanged -= _spatialAudioChangedHandler;
                _spatial = spatial;
                _spatialAudioChangedHandler ??= (_, _) =>
                {
                    if (!_isClosed) Dispatcher.BeginInvoke(() =>
                    {
                        if (_mode == Mode.Panel && _activeTab == NotchTab.CommandCenter)
                            UpdateAudioStudioUi();
                    });
                };
                spatial.SpatialAudioChanged += _spatialAudioChangedHandler;
            }
            if (profiles != null && !ReferenceEquals(_profiles, profiles))
            {
                if (_profiles != null && _activeProfileChangedHandler != null) _profiles.ActiveProfileChanged -= _activeProfileChangedHandler;
                _profiles = profiles;
                _activeProfileChangedHandler ??= (_, _) =>
                {
                    if (!_isClosed) Dispatcher.BeginInvoke(() =>
                    {
                        if (_mode == Mode.Panel && _activeTab == NotchTab.Devices)
                            BuildProfilesBar();
                    });
                };
                profiles.ActiveProfileChanged += _activeProfileChangedHandler;
            }
            if (!_isClosed)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (_mode == Mode.Panel && _activeTab == NotchTab.CommandCenter)
                    {
                        UpdateAudioStudioUi();
                        if (_appMixerOpen) BuildMixerTab();
                    }
                    else if (_mode == Mode.Panel && _activeTab == NotchTab.Devices)
                    {
                        BuildProfilesBar();
                    }
                });
            }
        }

        /// <summary>Attaches v3.4.0.1 Pro automation services (Solo Focus &amp; Call Autopilot).</summary>
        public void AttachV3401ProServices(
            SoloFocusService? soloFocus,
            CallAutopilotService? callAutopilot,
            Func<string?>? getForegroundProcessName = null)
        {
            if (soloFocus != null && !ReferenceEquals(_soloFocus, soloFocus))
            {
                if (_soloFocus != null && _soloFocusChangedHandler != null) _soloFocus.StateChanged -= _soloFocusChangedHandler;
                _soloFocus = soloFocus;
                _soloFocusChangedHandler ??= (_, _) =>
                {
                    if (!_isClosed) Dispatcher.BeginInvoke(() =>
                    {
                        if (_mode == Mode.Panel && _activeTab == NotchTab.CommandCenter)
                        {
                            UpdateAudioStudioUi();
                            if (_appMixerOpen && _draggingTileKey == null) BuildMixerTab();
                        }
                    });
                };
                soloFocus.StateChanged += _soloFocusChangedHandler;
            }
            if (callAutopilot != null && !ReferenceEquals(_callAutopilot, callAutopilot))
            {
                if (_callAutopilot != null)
                {
                    if (_callAutopilotPausedHandler != null) _callAutopilot.PausedForCall -= _callAutopilotPausedHandler;
                    if (_callAutopilotResumedHandler != null) _callAutopilot.ResumedAfterCall -= _callAutopilotResumedHandler;
                }
                _callAutopilot = callAutopilot;
                _callAutopilotPausedHandler ??= (_, _) =>
                {
                    if (!_isClosed) Dispatcher.BeginInvoke(() =>
                    {
                        if (_mode == Mode.Panel && _activeTab == NotchTab.CommandCenter)
                            UpdateAudioStudioUi();
                    });
                };
                _callAutopilotResumedHandler ??= (_, _) =>
                {
                    if (!_isClosed) Dispatcher.BeginInvoke(() =>
                    {
                        if (_mode == Mode.Panel && _activeTab == NotchTab.CommandCenter)
                            UpdateAudioStudioUi();
                    });
                };
                callAutopilot.PausedForCall += _callAutopilotPausedHandler;
                callAutopilot.ResumedAfterCall += _callAutopilotResumedHandler;
            }
            if (getForegroundProcessName != null)
            {
                _getForegroundProcessName = getForegroundProcessName;
            }
            if (!_isClosed)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (_mode == Mode.Panel && _activeTab == NotchTab.CommandCenter)
                        UpdateAudioStudioUi();
                });
            }
        }

        private static SolidColorBrush FrozenAlpha(Color color, byte alpha) =>
            IslandThemeEngine.CreateFrozenBrush(Color.FromArgb(alpha, color.R, color.G, color.B));

        private static Brush ContrastForegroundFor(Color color)
        {
            double luminance = (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255.0;
            return luminance < 0.5 ? Frozen("#FFFFFFFF") : Frozen("#FF000000");
        }

        private static RadialGradientBrush CreateAmbientTintGlowBrush(Color color)
        {
            var brush = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.0),
                GradientOrigin = new Point(0.5, 0.0),
                RadiusX = 0.85,
                RadiusY = 0.85
            };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x28, color.R, color.G, color.B), 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x0E, color.R, color.G, color.B), 0.55));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, color.R, color.G, color.B), 1.0));
            brush.Freeze();
            return brush;
        }

        private void ApplyAccentTheme(bool notify = true)
        {
            Color themeColor = IslandThemeEngine.ResolveAccentColor(_settings.DynamicIsland.AccentTheme, _artImage);
            // Minimal style is monochrome: everything that follows the accent (fills, active states, today cell,
            // tab lens, play button) turns white. Other windows still get the real theme colour (see notify below).
            Color color = IsMinimalStyle ? MinimalAccentColor : themeColor;
            _accentColor = color;
            _accentBrush = IslandThemeEngine.CreateFrozenBrush(color);
            _accentBgSoft = FrozenAlpha(color, 0x28);
            _accentBgMedium = FrozenAlpha(color, 0x33);
            _accentBorder = FrozenAlpha(color, 0x88);

            EdgeContourFill.Fill = IslandEdgeContour.CreateSmokedGlassFillBrush(color);
            NotchAmbientTintGlow.Background = CreateAmbientTintGlowBrush(color);
            ApplyVisualizerAccentBrush(IslandThemeEngine.CreateVisualizerGradientBrush(color));

            NotchBtnPlayPause.Background = IslandEdgeContour.CreateLiquidLensBrush(color);
            NotchBtnPlayPause.BorderBrush = IslandEdgeContour.CreateLiquidLensBorderBrush(color);

            NotchSeekFill.Background = _accentBrush;
            SeekFill.Background = _accentBrush;
            PeekFill.Background = _accentBrush;
            MusicBubbleIcon.Foreground = _accentBrush;
            RestArtPlaceholder.Foreground = _accentBrush;
            TimerEditBox.CaretBrush = _accentBrush;
            TimerEditBox.BorderBrush = _accentBrush;
            EventAction.Background = _accentBrush;
            EventAction.Foreground = ContrastForegroundFor(color);

            CcWifiIcon.Foreground = _accentBrush;
            CcWifiIconBg.Background = _accentBgSoft;
            CcOutputIcon.Foreground = _accentBrush;
            CcOutputIconBg.Background = _accentBgSoft;
            CcBtIcon.Foreground = _accentBrush;
            CcBtIconBg.Background = _accentBgSoft;
            ChatMixLeftFill.Background = _accentBrush;
            StereoBalanceFill.Background = _accentBrush;

            if (_calendarTodayCell != null)
            {
                _calendarTodayCell.Background = _accentBrush;
                if (_calendarTodayCell.Child is System.Windows.Controls.TextBlock tb)
                {
                    tb.Foreground = ContrastForegroundFor(color);
                }
            }

            if (PeekOutput?.IsMuted != true)
            {
                RestFill.Background = _accentBrush;
                NotchVolFill.Background = InBarSliderFill;
                NotchMediaVolFill.Background = InBarSliderFill;
                AudioCompactVolFill.Background = _accentBrush;
                AudioCompactMeterFill.Background = _accentBgSoft;
            }

            foreach (var tile in _mixerTiles.Values)
            {
                if (!tile.IsMuted)
                {
                    tile.Fill.Background = _accentBrush;
                }
            }

            if (_mode == Mode.Compact)
            {
                UpdateCompact();
            }
            else if (_mode == Mode.Panel)
            {
                StyleMainTabButton(TabBtnCommandCenter, _activeTab == NotchTab.CommandCenter);
                StyleMainTabButton(TabBtnCalendar, _activeTab == NotchTab.Calendar);
                StyleMainTabButton(TabBtnDevices, _activeTab == NotchTab.Devices);
                StyleMainTabButton(TabBtnMedia, _activeTab == NotchTab.Media);

                if (_activeTab == NotchTab.CommandCenter) UpdateCommandCenterUi();
                else if (_activeTab == NotchTab.Calendar) UpdatePomodoroUi();
                else if (_activeTab == NotchTab.Devices) BuildPanel();
            }

            // The minimal style overrides some accent brushes set above (shell fill, bars, volume fill).
            ApplyVisualStyle();

            if (notify)
            {
                AccentColorChanged?.Invoke(themeColor);
            }
        }

        private nint _islandHwnd;

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            _islandHwnd = new WindowInteropHelper(this).Handle;
            int ex = Win32Native.GetWindowLong(_islandHwnd, Win32Native.GWL_EXSTYLE);
            Win32Native.SetWindowLong(_islandHwnd, Win32Native.GWL_EXSTYLE,
                ex | Win32Native.WS_EX_TOPMOST | Win32Native.WS_EX_TOOLWINDOW | Win32Native.WS_EX_NOACTIVATE);
        }

        /// <summary>True when the Dynamic Island is enabled in settings (renamed from IsActive to avoid shadowing Window.IsActive).</summary>
        public bool IsIslandEnabled => _settings.DynamicIsland.Enabled;

        /// <summary>Re-anchors the Dynamic Island onto the active monitor in physical pixels.</summary>
        public void Reanchor() => PositionTopCenter();

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            PositionTopCenter();
        }

        /// <summary>Pauses all visual/polling timers during system suspend or display-off (C-1 / H-16b).</summary>
        public void PauseDisplayTimers()
        {
            _displayPaused = true;
            StopSpringLoop();
            _meterTimer.Stop();
            _altGhostTimer.Stop();
            _clockTimer.Stop();
            _timelineTimer.Stop();
            SetPeakMonitoring(false);
            SetEndpointPeakMonitoring(null);
            StopDetailRowPeakMonitoring();
        }

        /// <summary>Resumes visual timers after system resume or display-on (C-1 / H-16b).</summary>
        public void ResumeDisplayTimers()
        {
            if (_isClosed) return;
            _displayPaused = false;
            if (!_clockTimer.IsEnabled) _clockTimer.Start();
            Reanchor();
            _ = _nowPlaying?.RefreshNowAsync();
            OnNowPlayingChanged();
            UpdateMeterTimer();
        }

        private static Brush Frozen(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            b.Freeze();
            return b;
        }

        // ------------------------------------------------------------------ visual style: "glass" (default) or "minimal"

        private bool IsMinimalStyle =>
            string.Equals(_settings.DynamicIsland.VisualStyle, "minimal", StringComparison.OrdinalIgnoreCase);

        private static readonly Brush MinimalShellFill = Frozen("#FF000000");
        private static readonly Brush MinimalInk = Frozen("#FFFFFFFF");
        // On the edge the shell melts into the bezel, so no outline; a floating pill keeps a faint hairline to stay visible on dark wallpapers.
        private static readonly Brush MinimalFloatingRim = Frozen("#22FFFFFF");

        private Brush CurrentRimBrush() => IsMinimalStyle
            ? (_settings.DynamicIsland.UseEdgeNotchStyle ? Brushes.Transparent : MinimalFloatingRim)
            : IslandEdgeContour.CreateRimBrush();

        /// <summary>Volume fill of the resting pill: monochrome in the minimal style, accent otherwise.</summary>
        private Brush RestVolumeBrush => IsMinimalStyle ? MinimalInk : _accentBrush;

        /// <summary>
        /// Applies the parts of the look that differ between the two styles. Runs after the accent theme so the
        /// minimal style wins over accent-coloured brushes, and restores the glass values when switched back.
        /// </summary>
        private void ApplyVisualStyle()
        {
            bool minimal = IsMinimalStyle;

            EdgeContourFill.Fill = minimal ? MinimalShellFill : IslandEdgeContour.CreateSmokedGlassFillBrush(_accentColor);
            EdgeContourRim.Stroke = CurrentRimBrush();
            NotchGlassSheen.Visibility = minimal ? Visibility.Collapsed : Visibility.Visible;
            NotchAmbientTintGlow.Visibility = minimal ? Visibility.Collapsed : Visibility.Visible;

            // Sound bars: thicker, white, a little more space between them.
            System.Windows.Controls.Border[] bars = [RestViz0, RestViz1, RestViz2, RestViz3, RestViz4, CompactViz0, CompactViz1, CompactViz2, CompactViz3, CompactViz4];
            Brush barBrush = minimal ? MinimalInk : IslandThemeEngine.CreateVisualizerGradientBrush(_accentColor);
            foreach (var bar in bars)
            {
                bar.Width = minimal ? 3.4 : 2.5;
                bar.CornerRadius = new CornerRadius(minimal ? 1.7 : 1.25);
                bar.Margin = new Thickness(minimal ? 1.6 : 1.2, 0, minimal ? 1.6 : 1.2, 0);
                bar.Background = barBrush;
            }

            // Bars + clock + artwork only: the track title goes, the clock gets bolder.
            RestTrackTitle.Visibility = minimal ? Visibility.Collapsed : Visibility.Visible;
            TopClockText.FontSize = minimal ? 13.5 : 12.5;
            TopClockText.FontWeight = minimal ? FontWeights.Bold : FontWeights.SemiBold;
            TopClockText.Foreground = minimal ? MinimalInk : (Brush)FindResource("IslandText");
            RestArtPlaceholder.Foreground = minimal ? MinimalInk : _accentBrush;

            if (PeekOutput?.IsMuted != true) RestFill.Background = RestVolumeBrush;
            RestIcon.Foreground = minimal ? MinimalInk : (Brush)FindResource("IslandText");

            // Expanded panel: flat monochrome cards instead of frosted glass (see DynamicIslandWindow.Style.cs).
            ApplyMinimalSurfaces(minimal);
        }

        private void ApplyNotchStyle()
        {
            bool edge = _settings.DynamicIsland.UseEdgeNotchStyle;
            Pill.Margin = edge ? new Thickness(0) : new Thickness(0, 4, 0, 0);
            ApplyVisualStyle();
            UpdateContourGeometry();
            UpdateActivityBubblePositions();
        }

        private void UpdateContourGeometry()
        {
            if (_isClosed) return;
            try
            {
                double w = _springRunning ? _springW : (Pill.ActualWidth > 0 ? Pill.ActualWidth : Pill.Width);
                double h = _springRunning ? _springH : (Pill.ActualHeight > 0 ? Pill.ActualHeight : Pill.Height);
                if (double.IsNaN(w) || w <= 0 || double.IsNaN(h) || h <= 0) return;
                double r = _springR > 0 ? _springR : PillRadius;
                bool flares = _settings.DynamicIsland.UseEdgeNotchStyle;
                var geom = IslandEdgeContour.BuildGeometry(w, h, r, flares);
                var margin = flares
                    ? new Thickness(-IslandEdgeContour.FlareWidth, 0, -IslandEdgeContour.FlareWidth, 0)
                    : new Thickness(0);
                EdgeContourShadow.Margin = margin;
                EdgeContourFill.Margin = margin;
                EdgeContourRim.Margin = margin;
                EdgeContourShadow.Data = geom;
                EdgeContourFill.Data = geom;
                EdgeContourRim.Data = geom;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void PositionTopCenter()
        {
            if (_isClosed) return;
            try
            {
                var d = _settings.DynamicIsland;
                double topOffset = d.UseEdgeNotchStyle ? 0 : d.TopOffsetDip;
                nint hwnd = new WindowInteropHelper(this).EnsureHandle();
                nint hMon = IslandScreenMode.Normalize(d.ScreenMode) == IslandScreenMode.Cursor
                    ? MonitorPlacementHelper.GetMonitorFromCursor()
                    : MonitorPlacementHelper.GetPrimaryMonitor();
                var mon = MonitorPlacementHelper.GetMonitorInfo(hMon);

                // Support both new work-area ratio (-0.45..0.45) and legacy DIP pixel offset (> 1.0)
                double ratio = Math.Abs(d.HorizontalOffset) > 1.0
                    ? Math.Clamp(d.HorizontalOffset / Math.Max(1.0, mon.WorkArea.Width / mon.ScaleX), -0.45, 0.45)
                    : Math.Clamp(d.HorizontalOffset, -0.45, 0.45);

                if (!MonitorPlacementHelper.PlaceWindowTopCenter(hwnd, hMon, Width, topOffset, ratio, keepSize: true, noActivate: true))
                {
                    Left = (mon.WorkArea.Left + (mon.WorkArea.Width - Width * mon.ScaleX) / 2.0) / mon.ScaleX;
                    Top = (mon.WorkArea.Top + topOffset * mon.ScaleY) / mon.ScaleY;
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        // ------------------------------------------------------------------ events (OSD replacement)

        public void ShowVolume(string title, int percent, bool isMuted)
        {
            SymbolRegular icon = isMuted || percent == 0 ? SymbolRegular.SpeakerMute24
                : percent < 34 ? SymbolRegular.Speaker024
                : percent < 67 ? SymbolRegular.Speaker124
                : SymbolRegular.Speaker224;
            ShowEvent(icon, title, isMuted ? Loc.Get("Common_Muted") : $"{percent}%", isMuted ? 0 : percent, isMuted ? Red : _accentBrush);
        }

        public void ShowDeviceSwitch(string deviceName, bool isPlayback, int? batteryPercent = null)
        {
            _lastAppDeviceNoticeUtc = DateTime.UtcNow;
            ShowEvent(isPlayback ? SymbolRegular.Speaker224 : SymbolRegular.Mic24,
                Loc.Get(isPlayback ? "Osd_Playback" : "Osd_Capture"),
                Loc.Format("Island_SwitchedToFormat", deviceName), null, _accentBrush, batteryPercent);
        }

        public void ShowMicMute(bool isMuted) =>
            ShowEvent(isMuted ? SymbolRegular.MicOff24 : SymbolRegular.Mic24,
                Loc.Get("Common_Microphone"), Loc.Get(isMuted ? "Osd_MicMuted" : "Osd_MicLive"), null, isMuted ? Red : Green);

        public void ShowProfileSwitch(AudioProfile profile)
        {
            SymbolRegular icon = profile.Icon switch
            {
                "Headset" or "Headphones" => SymbolRegular.Headphones24,
                "Speaker" or "Speakers" => SymbolRegular.Speaker224,
                "Mic" or "Microphone" => SymbolRegular.Mic24,
                "GameController" => SymbolRegular.Games24,
                _ => SymbolRegular.Options24
            };
            ShowEvent(icon, Loc.Get("Osd_Profile"), profile.Name, null, _accentBrush);
        }

        public void ShowInfo(string message, SymbolRegular icon) =>
            ShowEvent(icon, "Quick Audio Switcher", message, null, _accentBrush);

        public void ShowChatMix(float balance, int gamePercent, int chatPercent)
        {
            double level = Math.Clamp((balance + 1.0) * 50.0, 0, 100);
            ShowEvent(SymbolRegular.Games24, "Chat-Mix", $"🎮 {gamePercent}% | {chatPercent}% 🎧", level, _accentBrush);
        }

        /// <summary>Shows a Bluetooth low-battery alert with a 1-click "Switch to Speaker" action when a fallback speaker exists.</summary>
        public void ShowLowBatteryAlert(AudioDeviceInfo device, AudioDeviceInfo? fallbackSpeaker)
        {
            if (device == null) return;
            string devName = DeviceChangeDetector.NameOf(device);
            string value = device.BatteryLevelPercent.HasValue
                ? $"{devName} · {device.BatteryLevelPercent.Value}%"
                : devName;
            string? actionLabel = fallbackSpeaker != null ? Loc.Get("Island_BtLowBatterySwitch") : null;
            Action? action = fallbackSpeaker != null
                ? () => UseDeviceRequested?.Invoke(fallbackSpeaker.Id, EDataFlow.eRender)
                : null;
            ShowEvent(
                SymbolRegular.Battery524,
                Loc.Get("Island_BtLowBatteryTitle"),
                value,
                null,
                Red,
                batteryPercent: device.BatteryLevelPercent,
                actionLabel: actionLabel,
                action: action);
        }

        /// <summary>Shows an interactive in-notch pill asking once to enable Launch at Startup.</summary>
        public void ShowStartupPrompt(Action onEnable, Action onDismiss)
        {
            ShowEvent(
                SymbolRegular.Power24,
                "Quick Audio Switcher",
                Loc.Get("Prompt_StartupTitle"),
                null,
                _accentBrush,
                actionLabel: Loc.Get("Prompt_StartupEnable"),
                action: onEnable,
                dismissLabel: Loc.Get("Prompt_StartupNotNow"),
                dismissAction: onDismiss);
        }

        /// <summary>Shows an interactive in-notch pill asking once to rate Quick Audio Switcher on Microsoft Store.</summary>
        public void ShowRatingPrompt(Action onRate, Action onDismiss)
        {
            ShowEvent(
                SymbolRegular.Star24,
                "Quick Audio Switcher",
                Loc.Get("Prompt_RatingTitle"),
                null,
                Orange,
                actionLabel: Loc.Get("Prompt_RatingRate"),
                action: onRate,
                dismissLabel: Loc.Get("Prompt_RatingDismiss"),
                dismissAction: onDismiss);
        }

        /// <summary>Shows a small dismissible inline "Unlock Pro" prompt in the collapsed notch after the 10s Pro preview ends.</summary>
        private void ShowProPreviewUnlockPrompt()
        {
            if (_isClosed || IsProUnlocked) return;
            ShowEvent(
                SymbolRegular.Star24,
                "Quick Audio Switcher",
                Loc.Format("Pro_SoftUnlockMessageFormat", Loc.Get("Pro_FeatureAudioStudio")),
                null,
                _accentBrush,
                actionLabel: Loc.Get("Pro_UnlockButton"),
                action: () => OpenPaywallRequested?.Invoke(),
                dismissLabel: Loc.Get("Prompt_RatingDismiss"),
                dismissAction: null);
        }

        private void ShowEvent(SymbolRegular icon, string title, string value, double? levelPercent, Brush tone, int? batteryPercent = null,
            string? actionLabel = null, Action? action = null, string? dismissLabel = null, Action? dismissAction = null)
        {
            if (_isClosed) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosed) return;
                try
                {
                    RecordActivityEvent(icon, title, value, levelPercent, tone);
                    if (!IsIslandEnabled || (!_settings.Osd.Enabled && actionLabel == null && dismissLabel == null)) return;

                    EventIcon.Symbol = icon;
                    EventIcon.Foreground = icon == SymbolRegular.MicOff24 || tone == Red ? Red : (Brush)FindResource("IslandText");
                    EventTitle.Text = title;
                    EventValue.Text = value;
                    EventFill.Background = tone;

                    _eventAction = action;
                    _eventDismissAction = dismissAction;
                    EventAction.Visibility = actionLabel != null ? Visibility.Visible : Visibility.Collapsed;
                    if (actionLabel != null) EventAction.Content = actionLabel;
                    EventDismiss.Visibility = dismissLabel != null ? Visibility.Visible : Visibility.Collapsed;
                    if (dismissLabel != null) EventDismiss.Content = dismissLabel;

                    bool hasButtons = actionLabel != null || dismissLabel != null;
                    if (batteryPercent.HasValue && !hasButtons)
                    {
                        var color = batteryPercent.Value < 20 ? Red : Green;
                        var c = ((SolidColorBrush)color).Color;
                        EventBattery.Visibility = Visibility.Visible;
                        EventBatteryText.Text = $"{batteryPercent.Value}%";
                        EventBatteryText.Foreground = color;
                        EventBattery.Background = new SolidColorBrush(c) { Opacity = 0.18 };
                    }
                    else
                    {
                        EventBattery.Visibility = Visibility.Collapsed;
                    }

                    bool hasLevel = levelPercent.HasValue;
                    EventTrack.Visibility = hasLevel ? Visibility.Visible : Visibility.Collapsed;
                    bool dualPrompt = actionLabel != null && dismissLabel != null;
                    _eventWidth = dualPrompt ? EventPromptWidth : EventWidth;
                    double height = hasLevel ? 76 : (dualPrompt || value.Length > 34 ? 72 : 60);
                    EventValue.TextWrapping = !hasLevel && (dualPrompt || value.Length > 34) ? TextWrapping.Wrap : TextWrapping.NoWrap;
                    EventValue.MaxHeight = 42;
                    if (hasLevel)
                    {
                        double track = _eventWidth - 42;
                        EventFill.Width = Math.Max(0, Math.Min(100, levelPercent!.Value)) / 100.0 * track;
                    }

                    _eventHeight = height;
                    _leaveTimer.Stop();
                    var notice = new IslandNotice("event", title, value, ActionLabel: actionLabel,
                        Duration: TimeSpan.FromSeconds(Math.Clamp(_settings.DynamicIsland.NoticeSeconds, 1.5, 5.0)));
                    if (hasButtons) notice = notice with { Duration = null };
                    _machine.Notify(notice, DateTime.UtcNow);
                    ArmMachineTimer();
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            });
        }

        // ------------------------------------------------------------------ now playing / microphone

        private bool MicInUse =>
            IsIslandEnabled && _settings.DynamicIsland.ShowMicInUse && _micWatcher is { IsMicActive: true };

        private bool ShouldShowCompact =>
            IsIslandEnabled && BaseAllowed && !_settings.DynamicIsland.ShowRest &&
            ((_settings.DynamicIsland.ShowNowPlaying && _nowPlaying?.Current is { IsPlaying: true }) || MicInUse);

        /// <summary>Re-evaluates what to show (setting toggled, style changed). Call on the UI thread.</summary>
        public void Refresh()
        {
            if (IsIslandEnabled && !_wasActive) _hiddenByUser = false;
            _wasActive = IsIslandEnabled;
            if (!IsIslandEnabled)
            {
                _eventTimer.Stop();
                _machine.Reset();
                _mode = Mode.Hidden;
                HideIsland();
                return;
            }
            ApplyNotchStyle();
            ApplyAccentTheme(notify: true);
            RefreshProBadgesUi();
            if (IsVisible) PositionTopCenter();
            OnNowPlayingChanged();
        }

        private string MicAppName()
        {
            string? raw = _micWatcher?.ActiveMicProcesses.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
            string name = string.IsNullOrWhiteSpace(raw) ? "" : Path.GetFileNameWithoutExtension(raw.Trim());
            if (string.IsNullOrWhiteSpace(name)) return Loc.Get("Island_MicSomeApp");
            return char.ToUpperInvariant(name[0]) + name[1..];
        }

        private void UpdateCompact()
        {
            var np = _nowPlaying?.Current;
            bool music = _settings.DynamicIsland.ShowNowPlaying && np is { IsPlaying: true };
            bool mic = MicInUse;

            if (music)
            {
                CompactText.Text = string.IsNullOrWhiteSpace(np!.Artist) ? np.Title : $"{np.Title} · {np.Artist}";
                bool hasArt = _artImage != null;
                CompactArtFrame.Visibility = hasArt ? Visibility.Visible : Visibility.Collapsed;
                CompactIcon.Visibility = hasArt ? Visibility.Collapsed : Visibility.Visible;
                CompactIcon.Symbol = SymbolRegular.MusicNote124;
                CompactIcon.Foreground = IsMinimalStyle ? MinimalInk : _accentBrush;
                CompactMicDot.Visibility = mic ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (mic)
            {
                CompactText.Text = Loc.Format("Island_MicInUse", MicAppName());
                CompactArtFrame.Visibility = Visibility.Collapsed;
                CompactIcon.Visibility = Visibility.Visible;
                CompactIcon.Symbol = SymbolRegular.Mic24;
                CompactIcon.Foreground = Orange;
                CompactMicDot.Visibility = Visibility.Collapsed;
            }
        }

        private readonly Dictionary<string, LinkedListNode<(string Key, BitmapSource Image)>> _artCacheMap = new(StringComparer.Ordinal);
        private readonly LinkedList<(string Key, BitmapSource Image)> _artCacheLru = new();
        private const int MaxArtCacheEntries = 24;

        private void SetArt(byte[]? art, string cacheKey = "")
        {
            if (ReferenceEquals(art, _artBytes)) return;
            _artBytes = art;
            if (art == null)
            {
                _artImage = null;
            }
            else if (!string.IsNullOrEmpty(cacheKey) && _artCacheMap.TryGetValue(cacheKey, out var cachedNode))
            {
                _artCacheLru.Remove(cachedNode);
                _artCacheLru.AddFirst(cachedNode);
                _artImage = cachedNode.Value.Image;
            }
            else
            {
                _artImage = DecodeArt(art);
                if (_artImage != null && !string.IsNullOrEmpty(cacheKey))
                {
                    if (_artCacheMap.Count >= MaxArtCacheEntries && _artCacheLru.Last != null)
                    {
                        var oldest = _artCacheLru.Last;
                        _artCacheLru.RemoveLast();
                        _artCacheMap.Remove(oldest.Value.Key);
                    }
                    var node = new LinkedListNode<(string, BitmapSource)>((cacheKey, _artImage));
                    _artCacheLru.AddFirst(node);
                    _artCacheMap[cacheKey] = node;
                }
            }

            MediaArt.Source = _artImage;
            NotchMediaArt.Source = _artImage;
            NotchMediaArtGlow.Source = _artImage;
            NotchMediaArtGlow.Visibility = _artImage != null && _settings.DynamicIsland.AmbienceGlowEnabled
                ? Visibility.Visible
                : Visibility.Collapsed;
            CompactArt.Source = _artImage;
            RestArtImage.Source = _artImage;
            RestArtGlow.Source = _artImage;
            NotchAmbientGlow.Source = _artImage;
            MusicBubbleArt.Source = _artImage;
            MusicBubbleArtFrame.Visibility = _artImage != null ? Visibility.Visible : Visibility.Collapsed;
            MusicBubbleIcon.Visibility = _artImage != null ? Visibility.Collapsed : Visibility.Visible;

            ApplyMediaLayout();

            // 200ms smooth crossfade on track/art change
            if (SystemParameters.ClientAreaAnimation && _mode == Mode.Panel && _activeTab == NotchTab.Media)
            {
                var fade = new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(200))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                NotchMediaArt.BeginAnimation(OpacityProperty, fade);
                if (NotchAmbientGlow.Visibility == Visibility.Visible)
                {
                    NotchAmbientGlow.BeginAnimation(OpacityProperty, new DoubleAnimation(0.1, 0.35, TimeSpan.FromMilliseconds(220)));
                }
            }

            ApplyAccentTheme(notify: true);
            UpdateAmbientGlow();
            UpdateActivityBubbles();
        }

        private void UpdateAmbientGlow()
        {
            bool showGlow = _settings.DynamicIsland.AmbienceGlowEnabled && _artImage != null &&
                            (_mode == Mode.Media || (_mode == Mode.Panel && _activeTab == NotchTab.Media));
            NotchAmbientGlow.Visibility = showGlow ? Visibility.Visible : Visibility.Collapsed;
            NotchAmbientScrim.Visibility = showGlow ? Visibility.Visible : Visibility.Collapsed;
            NotchMediaArtGlow.Visibility = _settings.DynamicIsland.AmbienceGlowEnabled && _artImage != null
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private static BitmapSource? DecodeArt(byte[] bytes)
        {
            try
            {
                var bmp = new BitmapImage();
                using var ms = new MemoryStream(bytes);
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 160;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        private static string FormatTime(TimeSpan t) =>
            t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

        private bool _showTotalDuration;

        private void UpdateTimeline()
        {
            var np = _nowPlaying?.Current;
            bool show = np != null && np.Duration > TimeSpan.Zero;
            TimelineRow.Visibility = show ? Visibility.Visible : Visibility.Hidden;
            NotchTimelineRow.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;

            var pos = np!.PositionNow(DateTime.UtcNow);
            var remaining = np.Duration > pos ? np.Duration - pos : TimeSpan.Zero;
            string elapsedStr = FormatTime(pos);
            string rightStr = _showTotalDuration ? FormatTime(np.Duration) : $"-{FormatTime(remaining)}";
            double ratio = Math.Clamp(pos.TotalSeconds / np.Duration.TotalSeconds, 0, 1);

            ElapsedText.Text = elapsedStr;
            DurationText.Text = FormatTime(np.Duration);
            SeekFill.Width = SeekHit.ActualWidth * ratio;
            SeekHit.Cursor = np.CanSeek ? Cursors.Hand : Cursors.Arrow;

            NotchElapsedText.Text = elapsedStr;
            NotchRemainingText.Text = rightStr;
            if (!_draggingNotchSeek)
            {
                double fillW = NotchSeekHit.ActualWidth * ratio;
                NotchSeekFill.Width = fillW;
                NotchSeekThumbX.X = Math.Clamp(fillW - 5, 0, Math.Max(0, NotchSeekHit.ActualWidth - 10));
            }
            NotchSeekThumb.Visibility = np.CanSeek ? Visibility.Visible : Visibility.Collapsed;
            NotchSeekHit.Cursor = np.CanSeek ? Cursors.Hand : Cursors.Arrow;
        }

        private void OnNotchRemainingClicked(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _showTotalDuration = !_showTotalDuration;
            UpdateTimeline();
        }

        private void OnNotchSeekHoverEnter(object sender, MouseEventArgs e)
        {
            NotchSeekTrackBg.Height = 7;
            NotchSeekTrackBg.CornerRadius = new CornerRadius(3.5);
            NotchSeekFill.Height = 7;
            NotchSeekFill.CornerRadius = new CornerRadius(3.5);
        }

        private void OnNotchSeekHoverLeave(object sender, MouseEventArgs e)
        {
            NotchSeekTrackBg.Height = 5;
            NotchSeekTrackBg.CornerRadius = new CornerRadius(2.5);
            NotchSeekFill.Height = 5;
            NotchSeekFill.CornerRadius = new CornerRadius(2.5);
        }

        private void OnNowPlayingChanged()
        {
            bool wasEmpty = NotchMediaEmptyCard.Visibility == Visibility.Visible;
            var np = _nowPlaying?.Current;
            string artKey = np == null ? "" : $"{np.SourceAppId}|{np.Title}|{np.Artist}";
            SetArt(np?.Art, artKey);
            if (np != null)
            {
                string artistText = string.IsNullOrWhiteSpace(np.SourceApp) ? np.Artist
                    : string.IsNullOrWhiteSpace(np.Artist) ? np.SourceApp : $"{np.Artist} · {np.SourceApp}";

                MediaTitle.Text = np.Title;
                MediaArtist.Text = artistText;
                PlayPauseIcon.Symbol = np.IsPlaying ? SymbolRegular.Pause24 : SymbolRegular.Play24;
                BtnPrevious.IsEnabled = np.CanPrevious;
                BtnNext.IsEnabled = np.CanNext;

                NotchMediaEmptyCard.Visibility = Visibility.Collapsed;
                NotchMediaActiveCard.Visibility = Visibility.Visible;

                NotchMediaTitle.Text = string.IsNullOrWhiteSpace(np.Title) ? Loc.Get("Island_MusicNothingPlaying") : np.Title;
                NotchMediaArtist.Text = !string.IsNullOrWhiteSpace(np.Artist)
                    ? np.Artist
                    : (np.IsPlaying ? Loc.Get("Island_MusicPlaying") : Loc.Get("Island_MusicPaused"));
                NotchPlayPauseIcon.Symbol = np.IsPlaying ? SymbolRegular.Pause24 : SymbolRegular.Play24;
                NotchBtnPlayPause.IsEnabled = np.CanPlayPause;
                NotchBtnPrevious.IsEnabled = np.CanPrevious;
                NotchBtnNext.IsEnabled = np.CanNext;

                NotchBtnShuffle.IsEnabled = np.CanShuffle;
                NotchBtnShuffle.Opacity = np.CanShuffle ? 1.0 : 0.32;
                NotchShuffleIcon.Foreground = np.IsShuffleActive ? _accentBrush : (Brush)FindResource("IslandSubtext");

                NotchBtnRepeat.IsEnabled = np.CanRepeat;
                NotchBtnRepeat.Opacity = np.CanRepeat ? 1.0 : 0.32;
                NotchRepeatIcon.Symbol = np.RepeatMode == MediaRepeatMode.Track
                    ? SymbolRegular.ArrowRepeat124
                    : SymbolRegular.ArrowRepeatAll24;
                NotchRepeatIcon.Foreground = np.RepeatMode != MediaRepeatMode.None
                    ? _accentBrush
                    : (Brush)FindResource("IslandSubtext");

                NotchMediaArtBorder.Opacity = np.IsPlaying ? 1.0 : 0.85;

                // Real Windows app icon for source chip & art corner badge (no green dot)
                var activeAudioSessions = _sessions?.GetActiveSessions();
                var appIcon = AppIconProvider.GetIconForSource(np.SourceAppId, np.SourceApp, activeAudioSessions);

                if (!string.IsNullOrWhiteSpace(np.SourceApp))
                {
                    NotchMediaArtSourceBadge.Visibility = Visibility.Visible;
                    if (appIcon != null)
                    {
                        NotchMediaArtSourceImg.Source = appIcon;
                        NotchMediaArtSourceImg.Visibility = Visibility.Visible;
                        NotchMediaArtSourceIcon.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        NotchMediaArtSourceImg.Visibility = Visibility.Collapsed;
                        NotchMediaArtSourceIcon.Visibility = Visibility.Visible;
                        NotchMediaArtSourceIcon.Symbol = np.SourceApp.Contains("Spotify", StringComparison.OrdinalIgnoreCase)
                            ? SymbolRegular.MusicNote224
                            : SymbolRegular.Play24;
                    }
                }
                else
                {
                    NotchMediaArtSourceBadge.Visibility = Visibility.Collapsed;
                }

                if (appIcon != null)
                {
                    NotchMediaSourceIconImg.Source = appIcon;
                    NotchMediaSourceIconImg.Visibility = Visibility.Visible;
                    NotchMediaSourceFallbackIcon.Visibility = Visibility.Collapsed;
                }
                else
                {
                    NotchMediaSourceIconImg.Visibility = Visibility.Collapsed;
                    NotchMediaSourceFallbackIcon.Visibility = Visibility.Visible;
                }

                NotchMediaSourceText.Text = string.IsNullOrWhiteSpace(np.SourceApp)
                    ? (np.IsPlaying ? Loc.Get("Island_MusicPlaying") : Loc.Get("Island_MusicPaused"))
                    : np.SourceApp;
                var sessions = _nowPlaying?.Sessions;
                NotchMediaSessionChips.Children.Clear();
                if (sessions != null && sessions.Count >= 2)
                {
                    int selIdx = 1;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        var sess = sessions[i];
                        if (sess.IsSelected) selIdx = i + 1;
                        var chip = new Button
                        {
                            Style = (Style)FindResource("ProPillToggleButton"),
                            Height = 22,
                            Padding = new Thickness(9, 0, 9, 0),
                            Margin = new Thickness(0, 0, 6, 0),
                            Background = sess.IsSelected ? _accentBgMedium : Frozen("#14FFFFFF"),
                            BorderBrush = sess.IsSelected ? _accentBrush : Frozen("#22FFFFFF"),
                            Content = new TextBlock
                            {
                                Text = string.IsNullOrWhiteSpace(sess.Title)
                                    ? sess.SourceApp
                                    : $"{sess.SourceApp} · {QuickAudioSwitcher.Core.CoreText.TruncateGraphemes(sess.Title, 18)}",
                                FontSize = 10,
                                FontWeight = sess.IsSelected ? FontWeights.Bold : FontWeights.SemiBold,
                                Foreground = sess.IsSelected ? Frozen("#FFFFFFFF") : (Brush)FindResource("IslandSubtext")
                            }
                        };
                        string sid = sess.Id;
                        chip.Click += (_, ev) => { ev.Handled = true; _nowPlaying?.SelectSession(sid); };
                        NotchMediaSessionChips.Children.Add(chip);
                    }
                    NotchMediaChipsScroll.Visibility = Visibility.Visible;
                    NotchMediaMultiBadge.Visibility = Visibility.Visible;
                    NotchMediaMultiCount.Text = $"{selIdx}/{sessions.Count}";
                    NotchMediaSourceBtn.Cursor = Cursors.Hand;
                }
                else
                {
                    NotchMediaChipsScroll.Visibility = Visibility.Collapsed;
                    NotchMediaMultiBadge.Visibility = Visibility.Collapsed;
                    NotchMediaSourceBtn.Cursor = Cursors.Arrow;
                }

                UpdateTimeline();
                UpdateTitleMarquee();
                UpdateMediaAppVolumeRow();
            }
            else
            {
                NotchMediaEmptyCard.Visibility = Visibility.Visible;
                NotchMediaActiveCard.Visibility = Visibility.Collapsed;
                NotchMediaChipsScroll.Visibility = Visibility.Collapsed;
                NotchMediaArtSourceBadge.Visibility = Visibility.Collapsed;
                NotchMediaTitle.Text = Loc.Get("Island_MusicNothingPlaying");
                NotchMediaArtist.Text = "";
                NotchPlayPauseIcon.Symbol = SymbolRegular.Play24;
                NotchBtnPrevious.IsEnabled = false;
                NotchBtnNext.IsEnabled = false;
                NotchBtnShuffle.IsEnabled = false;
                NotchBtnShuffle.Opacity = 0.32;
                NotchBtnRepeat.IsEnabled = false;
                NotchBtnRepeat.Opacity = 0.32;
                UpdateTitleMarquee();
                UpdateMediaAppVolumeRow();
            }
            UpdateMeterTimer();
            UpdateCompact();
            UpdateActivityBubbles();

            bool isEmpty = np == null;
            if (_mode == Mode.Panel && _activeTab == NotchTab.Media && wasEmpty != isEmpty)
            {
                Morph(CurrentPanelWidth(), PanelPixelHeight(), PanelRadius, PanelPanel);
            }

            if (_mode is Mode.Event or Mode.Peek or Mode.Panel) return;
            if (_mode == Mode.Media && _pointerInside) return;

            ShowBase();
        }

        /// <summary>The pill that stays on screen: the Bloom top row (RestPanel), else CompactPanel, else nothing.</summary>
        private void ShowBase()
        {
            if (ShouldShowRest)
            {
                UpdateRest();
                double desiredW = GetDesiredRestWidth();
                if (_mode != Mode.Rest || Math.Abs(Pill.Width - desiredW) > 1)
                {
                    _mode = Mode.Rest;
                    Morph(desiredW, RestHeight, RestRadius, RestPanel);
                }
            }
            else if (ShouldShowCompact)
            {
                if (_mode != Mode.Compact)
                {
                    _mode = Mode.Compact;
                    Morph(CompactWidth, CompactHeight, CompactRadius, CompactPanel);
                }
            }
            else if (_mode != Mode.Hidden)
            {
                _mode = Mode.Hidden;
                HideIsland();
            }
            UpdateMeterTimer();
            UpdateActivityBubbles();
        }

        /// <summary>Grows the pill into the media card (also what hovering does in compact mode). Public for the snapshot tool.</summary>
        public void ExpandMedia()
        {
            _mode = Mode.Media;
            UpdateTimeline();
            UpdateAmbientGlow();
            Morph(MediaWidth, MediaHeight, MediaRadius, MediaPanel);
        }

        // ------------------------------------------------------------------ state machine glue

        private void ArmMachineTimer()
        {
            _machineTimer.Stop();
            var next = _machine.NextDeadline;
            if (next == null) return;
            _machineTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(10, (next.Value - DateTime.UtcNow).TotalMilliseconds));
            _machineTimer.Start();
        }

        private void OnMachineState(IslandState state)
        {
            switch (state)
            {
                case IslandState.Notice:
                    _mode = Mode.Event;
                    Morph(_eventWidth, _eventHeight, EventRadius, EventPanel);
                    break;
                case IslandState.Panel:
                    OpenPanelUi();
                    break;
                case IslandState.Peek:
                    if (_mode == Mode.Panel) ClosePanelUi();
                    _mode = Mode.Peek;
                    UpdatePeek();
                    Morph(PeekWidth, PeekHeight, PeekRadius, PeekPanel);
                    break;
                default:
                    if (_mode == Mode.Panel) ClosePanelUi();
                    EventAction.Visibility = Visibility.Collapsed;
                    EventDismiss.Visibility = Visibility.Collapsed;
                    _eventAction = null;
                    _eventDismissAction = null;
                    SettleToIdle();
                    break;
            }
        }

        // ------------------------------------------------------------------ device announcements

        private void RunDeviceDetector(bool announce)
        {
            if (_devices == null) return;
            try
            {
                var active = _devices.GetActiveDevices(EDataFlow.eRender).Concat(_devices.GetActiveDevices(EDataFlow.eCapture)).ToList();
                string? renderDefault = _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id;
                string? captureDefault = (_devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                                          ?? _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eMultimedia))?.Id;
                var changes = _detector.Update(active, renderDefault, captureDefault);
                if (!announce || !IsIslandEnabled) return;

                var d = _settings.DynamicIsland;
                foreach (var c in changes)
                {
                    bool playback = c.Flow == EDataFlow.eRender;
                    switch (c.Kind)
                    {
                        case DeviceChangeKind.Plugged when d.NoticePlugUnplug:
                            ShowPlugged(c.Name, c.DeviceId, c.Flow);
                            break;
                        case DeviceChangeKind.UnpluggedWasDefault when d.NoticePlugUnplug:
                            ShowEvent(SymbolRegular.PlugDisconnected24, Loc.Get("Island_Disconnected"),
                                c.ReplacementName != null ? Loc.Format("Island_DisconnectedMoved", c.Name, c.ReplacementName) : c.Name, null, Orange);
                            break;
                        case DeviceChangeKind.DefaultChanged when d.NoticeDeviceChange:
                            if (DateTime.UtcNow - _lastAppDeviceNoticeUtc < TimeSpan.FromMilliseconds(1500)) break;
                            ShowEvent(playback ? SymbolRegular.Speaker224 : SymbolRegular.Mic24,
                                Loc.Get(playback ? "Osd_Playback" : "Osd_Capture"), c.Name, null, _accentBrush);
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        /// <summary>"Connected: X" with a "Use now" button. Public for the snapshot tool.</summary>
        public void ShowPlugged(string name, string deviceId, EDataFlow flow) =>
            ShowEvent(flow == EDataFlow.eRender ? SymbolRegular.PlugConnected24 : SymbolRegular.Mic24, Loc.Get("Island_Connected"), name, null, Green,
                actionLabel: Loc.Get("Island_UseNow"), action: () => UseDeviceRequested?.Invoke(deviceId, flow));

        /// <summary>Opens the quick controls as if the pointer had rested on the pill. Public for the snapshot tool.</summary>
        public void ExpandPeek()
        {
            var t = DateTime.UtcNow;
            _machine.PointerEntered(t);
            _machine.Tick(t + IslandStateMachine.HoverDelay);
        }

        // ------------------------------------------------------------------ peek (quick controls)

        private AudioDeviceInfo? PeekOutput => _devices == null ? null
            : _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole) ?? _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);
        private AudioDeviceInfo? PeekInput => _devices == null ? null
            : _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications) ?? _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eMultimedia);

        private static string Shorten(string name) => QuickAudioSwitcher.Core.CoreText.TruncateGraphemes(name, 22);

        private void UpdatePeek()
        {
            if (_devices == null) return;
            var output = PeekOutput;
            var input = PeekInput;
            bool muted = output?.IsMuted == true;

            PeekName.Text = output == null ? Loc.Get("Island_NoDevice") : Shorten(DeviceChangeDetector.NameOf(output));
            PeekIcon.Symbol = output == null ? SymbolRegular.Warning24 : DeviceKinds.IsPersonalAudio(output) ? SymbolRegular.Headphones24 : SymbolRegular.Speaker224;
            PeekMuteIcon.Symbol = muted ? SymbolRegular.SpeakerMute24 : SymbolRegular.Speaker224;
            PeekMuteIcon.Foreground = muted ? Red : (Brush)FindResource("IslandText");
            PeekMicIcon.Symbol = input?.IsMuted == true ? SymbolRegular.MicOff24 : SymbolRegular.Mic24;
            PeekMicIcon.Foreground = input?.IsMuted == true ? Red : (Brush)FindResource("IslandText");
            BtnPeekMic.IsEnabled = input != null;
            BtnPeekMute.IsEnabled = output != null;
            BtnPeekSwitch.Visibility = _devices.GetActiveDevices(EDataFlow.eRender).Count > 1 ? Visibility.Visible : Visibility.Collapsed;

            if (!_draggingVolume) SetPeekLevel(muted ? 0 : (output?.MasterVolume ?? 0), showPercent: false);
        }

        private void SetPeekLevel(double ratio, bool showPercent)
        {
            ratio = Math.Clamp(ratio, 0, 1);
            _peekRatio = ratio;
            PeekFill.Width = ratio * PeekTrack.ActualWidth;
            PeekPercent.Text = showPercent ? $"{(int)Math.Round(ratio * 100)}%" : "";
        }

        private void QueueIslandMasterVolume(string deviceId, float level, bool unmute)
        {
            lock (_islandVolLock)
            {
                _pendingIslandMasterVol = (deviceId, level, unmute);
                if (_islandVolWriterRunning) return;
                _islandVolWriterRunning = true;
            }
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                while (true)
                {
                    (string DeviceId, float Level, bool Unmute)? next;
                    lock (_islandVolLock)
                    {
                        next = _pendingIslandMasterVol;
                        _pendingIslandMasterVol = null;
                        if (next == null)
                        {
                            _islandVolWriterRunning = false;
                            return;
                        }
                    }
                    try
                    {
                        if (next.Value.Unmute) _devices?.SetMasterMute(next.Value.DeviceId, false);
                        _devices?.SetMasterVolume(next.Value.DeviceId, next.Value.Level);
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogSwallowed(ex);
                    }
                    await System.Threading.Tasks.Task.Delay(15).ConfigureAwait(false);
                }
            });
        }

        private void ApplyPeekPointer(MouseEventArgs e)
        {
            var output = PeekOutput;
            if (_devices == null || output == null || PeekTrackHit.ActualWidth <= 0) return;
            double ratio = Math.Clamp(e.GetPosition(PeekTrackHit).X / PeekTrackHit.ActualWidth, 0, 1);
            SetPeekLevel(ratio, showPercent: true);
            QueueIslandMasterVolume(output.Id, (float)ratio, output.IsMuted);
        }

        private void OnPeekTrackDown(object sender, MouseButtonEventArgs e)
        {
            _draggingVolume = true;
            PeekTrackHit.CaptureMouse();
            ApplyPeekPointer(e);
            e.Handled = true;
        }

        private void OnPeekTrackMove(object sender, MouseEventArgs e)
        {
            if (_draggingVolume && e.LeftButton == MouseButtonState.Pressed) ApplyPeekPointer(e);
        }

        private void OnPeekTrackUp(object sender, MouseButtonEventArgs e)
        {
            if (!_draggingVolume) return;
            _draggingVolume = false;
            PeekTrackHit.ReleaseMouseCapture();
            PeekPercent.Text = "";
            if (!Pill.IsMouseOver) { _machine.PointerLeft(DateTime.UtcNow); ArmMachineTimer(); }
            e.Handled = true;
        }

        private void OnPeekMuteClicked(object sender, RoutedEventArgs e)
        {
            var output = PeekOutput;
            if (_devices == null || output == null) return;
            bool nextMute = !output.IsMuted;
            float savedVol = Math.Clamp(output.MasterVolume, 0f, 1f);
            PulseControl(sender as UIElement);

            // Smoothly animate volume capsule to 0 (Mute) or back to savedVol (Unmute) immediately
            ApplyNotchVolumeVisual(nextMute ? 0.0 : savedVol, nextMute, animateMs: 160);
            _lastVolEditUtc = DateTime.UtcNow;
            _targetVolRatio = nextMute ? 0.0 : savedVol;

            // Update Output tile mute icon immediately
            CcOutputIcon.Symbol = nextMute
                ? SymbolRegular.SpeakerMute24
                : (DeviceKinds.IsPersonalAudio(output) ? SymbolRegular.Headphones24 : SymbolRegular.Speaker224);
            CcOutputIcon.Foreground = nextMute ? Red : _accentBrush;

            string devId = output.Id;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try { _devices?.SetMasterMute(devId, nextMute); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            });
            if (!nextMute) PlayUiCue(ToggleCueKind.On);
            UpdatePeek();
        }

        private void OnPeekMicClicked(object sender, RoutedEventArgs e)
        {
            var input = PeekInput;
            if (_devices == null || input == null) return;
            bool nextMute = !input.IsMuted;
            PulseControl(sender as UIElement);
            _devices.SetMasterMute(input.Id, nextMute);
            PlayUiCue(nextMute ? ToggleCueKind.Off : ToggleCueKind.On);
            UpdatePeek();
        }

        private void OnPeekSwitchClicked(object sender, RoutedEventArgs e)
        {
            PulseControl(sender as UIElement);
            PlayUiCue(ToggleCueKind.Switch);
            QuickSwitchRequested?.Invoke();
        }

        private void OnEventActionClicked(object sender, RoutedEventArgs e)
        {
            var action = _eventAction;
            _eventAction = null;
            _eventDismissAction = null;
            _machine.Reset();
            ArmMachineTimer();
            try { action?.Invoke(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private void OnEventDismissClicked(object sender, RoutedEventArgs e)
        {
            var dismiss = _eventDismissAction;
            _eventAction = null;
            _eventDismissAction = null;
            _machine.Reset();
            ArmMachineTimer();
            try { dismiss?.Invoke(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private void SettleToIdle()
        {
            UpdateCompact();
            _mode = Mode.Hidden;
            ShowBase();
        }

        private async void OnPlayPauseClicked(object sender, RoutedEventArgs e) { if (_nowPlaying != null) await _nowPlaying.TogglePlayPauseAsync(); }
        private async void OnNextClicked(object sender, RoutedEventArgs e) { if (_nowPlaying != null) await _nowPlaying.NextAsync(); }
        private async void OnPreviousClicked(object sender, RoutedEventArgs e) { if (_nowPlaying != null) await _nowPlaying.PreviousAsync(); }

        private async void OnSeekClicked(object sender, MouseButtonEventArgs e)
        {
            var np = _nowPlaying?.Current;
            if (_nowPlaying == null || np is not { CanSeek: true }) return;
            double width = SeekHit.ActualWidth;
            if (width <= 0) return;

            double ratio = Math.Clamp(e.GetPosition(SeekHit).X / width, 0, 1);
            var target = TimeSpan.FromTicks((long)(np.Duration.Ticks * ratio));
            SeekFill.Width = width * ratio;
            ElapsedText.Text = FormatTime(target);
            await _nowPlaying.SeekAsync(target);
        }

        // ------------------------------------------------------------------ animation (120 FPS damped spring physics)

        private void Morph(double width, double height, double radius, UIElement panel)
        {
            bool wasHidden = !IsVisible || Visibility != Visibility.Visible || Pill.Opacity < 0.05;
            if (!IsVisible)
            {
                PositionTopCenter();
                Show();
            }
            else if (Visibility != Visibility.Visible)
            {
                PositionTopCenter();
                Visibility = Visibility.Visible;
            }

            if (wasHidden || _springW < 1 || _springH < 1)
            {
                double curW = Pill.ActualWidth > 0 ? Pill.ActualWidth : Pill.Width;
                double curH = Pill.ActualHeight > 0 ? Pill.ActualHeight : Pill.Height;
                _springW = wasHidden ? Math.Max(90, width * 0.55) : (curW > 1 ? curW : width);
                _springH = wasHidden ? Math.Max(26, height * 0.6) : (curH > 1 ? curH : height);
                _springR = radius;
                _velW = 0;
                _velH = 0;
                _velR = 0;
            }

            _targetW = width;
            _targetH = height;
            _targetR = radius;
            _targetRadius = radius;

            bool edge = _settings.DynamicIsland.UseEdgeNotchStyle;
            Pill.Margin = edge ? new Thickness(0) : new Thickness(0, 4, 0, 0);
            EdgeContourRim.Stroke = CurrentRimBrush();

            double fromOpacity = Pill.Opacity;
            Pill.Opacity = 1;
            if (fromOpacity < 0.99 && SystemParameters.ClientAreaAnimation)
            {
                Pill.BeginAnimation(OpacityProperty, new DoubleAnimation(fromOpacity, 1, TimeSpan.FromMilliseconds(75)) { FillBehavior = FillBehavior.Stop });
            }

            SwitchPanel(panel);
            _timelineTimer.IsEnabled = _mode == Mode.Media || (_mode == Mode.Panel && _activeTab == NotchTab.Media);
            UpdateMeterTimer();
            UpdateAmbientGlow();
            UpdateActivityBubbles();

            if (!SystemParameters.ClientAreaAnimation)
            {
                SkipAnimations();
            }
            else
            {
                StartSpringLoop();
            }
        }

        private void StartSpringLoop()
        {
            Pill.Width = _springW;
            Pill.Height = _springH;
            PillContent.CornerRadius = new CornerRadius(_springR);
            UpdateContourGeometry();
            UpdateActivityBubblePositions();

            if (_springRunning) return;
            _springRunning = true;
            _lastSpringTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnSpringRendering;
        }

        private void StopSpringLoop()
        {
            if (!_springRunning) return;
            _springRunning = false;
            CompositionTarget.Rendering -= OnSpringRendering;
        }

        private void OnSpringRendering(object? sender, EventArgs e)
        {
            try
            {
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                double dt = (now - _lastSpringTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency;
                _lastSpringTimestamp = now;
                dt = Math.Clamp(dt, 0.001, 0.033);

                if (double.IsNaN(_springW) || double.IsInfinity(_springW) ||
                    double.IsNaN(_springH) || double.IsInfinity(_springH) ||
                    double.IsNaN(_springR) || double.IsInfinity(_springR) ||
                    double.IsNaN(_targetW) || double.IsInfinity(_targetW) ||
                    double.IsNaN(_targetH) || double.IsInfinity(_targetH))
                {
                    _springW = double.IsFinite(_targetW) ? Math.Max(40.0, _targetW) : RestWidth;
                    _springH = double.IsFinite(_targetH) ? Math.Max(20.0, _targetH) : RestHeight;
                    _springR = double.IsFinite(_targetR) ? Math.Max(4.0, _targetR) : RestRadius;
                    _velW = _velH = _velR = 0;
                    StopSpringLoop();
                    Pill.Width = _springW;
                    Pill.Height = _springH;
                    PillRadius = _springR;
                    PillContent.CornerRadius = new CornerRadius(_springR);
                    UpdateContourGeometry();
                    UpdateActivityBubblePositions();
                    return;
                }

                // Tuned damped spring: fluid morph across Compact <-> Detailed & tab transitions
                bool growing = (_targetW * _targetH) >= (_springW * _springH);
                double stiffness = growing ? 420.0 : 480.0;
                double damping = growing ? 29.0 : 33.0;

                double forceW = (_targetW - _springW) * stiffness - _velW * damping;
                _velW += forceW * dt;
                _springW = Math.Max(40.0, _springW + _velW * dt);

                double forceH = (_targetH - _springH) * stiffness - _velH * damping;
                _velH += forceH * dt;
                _springH = Math.Max(20.0, _springH + _velH * dt);

                double forceR = (_targetR - _springR) * stiffness - _velR * damping;
                _velR += forceR * dt;
                _springR = Math.Max(4.0, _springR + _velR * dt);

                if (Math.Abs(_targetW - _springW) < 0.45 &&
                    Math.Abs(_targetH - _springH) < 0.45 &&
                    Math.Abs(_velW) < 3.0 &&
                    Math.Abs(_velH) < 3.0)
                {
                    _springW = _targetW;
                    _springH = _targetH;
                    _springR = _targetR;
                    _velW = 0;
                    _velH = 0;
                    _velR = 0;
                    StopSpringLoop();
                    PillRadius = _targetR;
                }

                Pill.Width = _springW;
                Pill.Height = _springH;
                PillContent.CornerRadius = new CornerRadius(_springR);
                UpdateContourGeometry();
                UpdateActivityBubblePositions();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                StopSpringLoop();
            }
        }

        private void SwitchPanel(UIElement target)
        {
            if (ReferenceEquals(_activePanel, target)) return;
            _activePanel = target;
            foreach (var p in _panels)
            {
                if (ReferenceEquals(p, target))
                {
                    p.Visibility = Visibility.Visible;
                    p.Opacity = 1;
                    if (SystemParameters.ClientAreaAnimation)
                    {
                        p.BeginAnimation(OpacityProperty, new DoubleAnimation(0.45, 1, TimeSpan.FromMilliseconds(70))
                        {
                            FillBehavior = FillBehavior.Stop
                        });
                    }
                }
                else if (p.Visibility == Visibility.Visible)
                {
                    if (SystemParameters.ClientAreaAnimation)
                    {
                        var capture = p;
                        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(45)) { FillBehavior = FillBehavior.Stop };
                        fade.Completed += (_, _) =>
                        {
                            if (!ReferenceEquals(_activePanel, capture)) capture.Visibility = Visibility.Collapsed;
                        };
                        capture.Opacity = 0;
                        capture.BeginAnimation(OpacityProperty, fade);
                    }
                    else
                    {
                        p.Visibility = Visibility.Collapsed;
                    }
                }
            }
        }

        /// <summary>Jumps every running animation to its end state. Used by the UI snapshot tool.</summary>
        public void SkipAnimations()
        {
            StopSpringLoop();
            Pill.BeginAnimation(WidthProperty, null);
            Pill.BeginAnimation(HeightProperty, null);
            Pill.BeginAnimation(OpacityProperty, null);
            BeginAnimation(PillRadiusProperty, null);

            _springW = _targetW;
            _springH = _targetH;
            _springR = _targetR;
            _velW = 0;
            _velH = 0;
            _velR = 0;

            Pill.Width = _targetW;
            Pill.Height = _targetH;
            PillRadius = _targetR;
            PillContent.CornerRadius = new CornerRadius(_targetR);

            foreach (var p in _panels) p.BeginAnimation(OpacityProperty, null);
            if (_activePanel != null)
            {
                foreach (var p in _panels) p.Visibility = ReferenceEquals(p, _activePanel) ? Visibility.Visible : Visibility.Collapsed;
                _activePanel.Opacity = 1;
                Pill.Opacity = 1;
            }
            UpdateLayout();
            UpdateContourGeometry();
            UpdateTimeline();
            UpdateActivityBubblePositions();
        }

        private void HideIsland()
        {
            StopSpringLoop();
            _hoverEnterTimer.Stop();
            _hoverOpenPanelTimer.Stop();
            _hoverLeaveTimer.Stop();
            _panelLeaveTimer.Stop();
            _hoverTelemetryActive = false;
            _hoverPreExpandActive = false;
            _timelineTimer.Stop();
            UpdateMeterTimer();
            MusicBubble.Visibility = Visibility.Collapsed;
            if (!IsVisible || Visibility != Visibility.Visible) return;
            _activePanel = null;
            var fade = new DoubleAnimation(Pill.Opacity, 0, TimeSpan.FromMilliseconds(180)) { FillBehavior = FillBehavior.Stop };
            fade.Completed += (_, _) =>
            {
                if (_mode == Mode.Hidden)
                {
                    Visibility = Visibility.Hidden;
                    foreach (var p in _panels) p.Visibility = Visibility.Collapsed;
                }
            };
            Pill.Opacity = 0;
            Pill.BeginAnimation(OpacityProperty, fade);
        }
    }
}
