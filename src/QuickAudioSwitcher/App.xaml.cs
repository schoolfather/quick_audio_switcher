using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using QuickAudioSwitcher.Core;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.DualOutput;
using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.ViewModels;
using QuickAudioSwitcher.Views;
using System.Threading.Tasks;
using System.Windows.Interop;

namespace QuickAudioSwitcher
{
    public partial class App : Application
    {
        private static string GetUserScopedWakeupEventName() => SingleInstanceBootstrap.GetUserScopedWakeupEventName();

        private static EventWaitHandle? _wakeupEvent;
        private static CancellationTokenSource? _cts;
        private static Thread? _wakeupThread;

        private NamedPipeIpcServer? _ipcServer;
        private IpcCommandHandler? _ipcCommandHandler;
        private UriSchemeRegistrar? _uriSchemeRegistrar;
        private readonly Queue<long> _uiExceptionTimestamps = new();
        private TrailingDebouncer? _settingsRebindDebouncer;
        private TrailingDebouncer? _displayChangedDebouncer;
        private SafeVolumeService? _safeVolumeService;
        private string? _lastHotkeyConflictHash;

        private SettingsManager _settingsManager = null!;
        public static AppSettings Settings { get; private set; } = new();

        private AudioDeviceService _deviceService = null!;
        private AudioSessionService _sessionService = null!;
        private AudioRoutingService _routingService = null!;
        private ProfileManager _profileManager = null!;
        private AutoSwitchRuleEngine? _ruleEngine;
        private ForegroundWatcher? _foregroundWatcher;
        private MicrophoneWatcher? _microphoneWatcher;
        private AudioChimeService? _chimeService;
        private KeyboardHookService? _keyboardHookService;
        private PushToTalkService? _pttService;
        private SessionLockWatcher? _sessionLockWatcher;
        private SettingsWindow? _settingsWindow;
        private SmartDuckingEngine? _smartDuckingEngine;
        private DuckingLifecycle? _duckingLifecycle;
        private MemoryTrimmer? _memoryTrimmer;
        private InputHookService _inputHook = null!;
        private ILicenseService _licenseService = null!;
        private StoreReviewService? _reviewService;
        private readonly IStartupService _startupService = new MsixAwareStartupService();
        private BluetoothBatteryService? _batteryService;
        private SpatialAudioService? _spatialAudioService;
        private System.Windows.Threading.DispatcherTimer? _nightModeTimer;
        private readonly DeviceSwapHistory _swapHistory = new();
        private DeviceConnectAutoSwitcher? _connectAutoSwitcher;
        private MediaPauseOnDisconnect? _mediaPause;
        private VolumeMemory? _volumeMemory;
        private DefaultDevicePin? _devicePin;
        private SafeTransition? _safeTransition;
        private DefaultDevicePin? _micPin;
        private DeviceVolumeLimiter? _volumeLimiter;
        private bool _volumeNoticeOpen;
        private INowPlayingService? _nowPlaying;
        private PaywallWindow? _paywallWindow;
        private OnboardingWindow? _onboardingWindow;
        private CallAutopilotService? _callAutopilot;
        private CallDetectorService? _callDetector;
        private MeetingModeService? _meetingMode;
        private readonly object _callAutomationSync = new();
        private BluetoothBatteryGuard? _btBatteryGuard;
        private bool _crashNoticeShown;
        private ChatMixEngine? _chatMixEngine;
        private SmartGameModeDetector? _gameModeDetector;
        private SessionOwnershipLedger? _sessionLedger;
        private PresentationPrivacyController? _presentationPrivacy;
        private AppFocusMixerService? _appFocusMixer;
        private AudioWorkspaceStateStore? _workspaceStateStore;
        private SoundEnhancerService? _soundEnhancer;
        private BluetoothStereoGuardService? _btStereoGuard;
        private MicSidetoneService? _micSidetone;
        private PublicSafeModeService? _publicSafeMode;
        private SyncedLyricsService? _syncedLyrics;
        private FloatingLyricsPillWindow? _floatingLyricsPill;
        private MiniNowPlayingPillWindow? _miniNowPlayingPill;
        private EdgeVisualizerWindow? _edgeVisualizer;
        private byte[]? _lastDeskVisualsArtRef;
        private BluetoothConnectPopupWindow? _btConnectPopup;
        private AmbientSoundscapeService? _ambientSoundscape;
        private HearingSafetyService? _hearingSafety;
        private AudioDoctorService? _audioDoctor;
        private DualOutputEngine? _dualOutputEngine;
        private SoundboardService? _soundboard;
        private BatteryServiceProxy? _batteryServiceProxy;
        private string? _peakMonitoredRenderId;
        private string? _peakMonitoredCaptureId;
        private long _lastHearingClampOsdTicks;
        private int _isInteractiveWindowOpen;
        private bool _isInGameMode;
        private int _lastMonitorCount;
        private Action<bool>? _hotkeyRecordingHandler;
        public IChatMixEngine? ChatMixEngine => _chatMixEngine;
        public ISoundEnhancerService? SoundEnhancer => _soundEnhancer;
        public AudioWorkspaceStateStore? WorkspaceStateStore => _workspaceStateStore;
        public PresentationPrivacyController? PresentationPrivacy => _presentationPrivacy;
        public IAppFocusMixerService? AppFocusMixer => _appFocusMixer;
        public IAmbientSoundscapeService? AmbientSoundscape => _ambientSoundscape;
        public IHearingSafetyService? HearingSafety => _hearingSafety;
        public IAudioDoctorService? AudioDoctor => _audioDoctor;
        public IDualOutputEngine? DualOutput => _dualOutputEngine;
        public IPushToTalkService? PushToTalk => _pttService;
        public ISoundboardService? Soundboard => _soundboard;

        private OsdOverlayWindow _osdOverlay = null!;
        private OsdNotificationService _osdService = null!;
        private FlyoutWindow _flyout = null!;
        private TrayManager _trayManager = null!;

        protected override void OnStartup(StartupEventArgs e)
        {
            // --smoke-test: headless validation gate for build/package.ps1
            if (e.Args != null && e.Args.Any(a => string.Equals(a, "--smoke-test", StringComparison.OrdinalIgnoreCase)))
            {
                base.OnStartup(e);
                RunSmokeTestAndExit();
                return;
            }

            // H-5: Non-initially-owned mutex + WaitOne(0, false) + user-scoped wakeup event.
            // Program.Main acquires this before WPF boots so secondary instances never load App.xaml/TaskbarIcon.
            bool isOnlyInstance = SingleInstanceBootstrap.OwnsMutex || SingleInstanceBootstrap.TryAcquireSingleInstanceMutex();

            if (!isOnlyInstance)
            {
                // Fallback if OnStartup was entered directly without Program.Main
                int exitCode = SingleInstanceBootstrap.ExecuteSecondaryInstanceFastPathHeadless(e.Args ?? Array.Empty<string>());
                Environment.Exit(exitCode);
                return;
            }

            // Create user-scoped wakeup event immediately after acquiring mutex so rapid second launches never miss it
            _wakeupEvent = new EventWaitHandle(false, EventResetMode.AutoReset, GetUserScopedWakeupEventName());

            SingleInstanceBootstrap.AttachParentConsoleIfNeeded();
            // Core strings (hotkey errors, "System sounds") resolve through the app localizer.
            QuickAudioSwitcher.Core.CoreText.Resolver = key => Loc.Get(key);
            Loc.Instance.SetLanguage(Loc.English); // refined below once settings are loaded
            Console.WriteLine("\n========================================================");
            Console.WriteLine(Loc.Get("App_ConsoleRunning"));
            Console.WriteLine("========================================================");
            Console.WriteLine(Loc.Get("App_ConsoleFlyout"));
            Console.WriteLine(Loc.Get("App_ConsoleScroll"));
            Console.WriteLine(Loc.Get("App_ConsoleMic"));
            Console.WriteLine(Loc.Get("App_ConsolePlayback"));
            Console.WriteLine(Loc.Get("App_ConsoleCapture"));
            Console.WriteLine(Loc.Get("App_ConsoleTray"));
            Console.WriteLine("========================================================\n");

            base.OnStartup(e);
            DiagnosticLogger.Instance.LogInfo("SoundBar started.");

            // 0. Anti-Crash Guard (H-13): rate-limited UI exception recovery (>3 errors in 10s -> controlled exit)
            DispatcherUnhandledException += (s, args) =>
            {
                DiagnosticLogger.Instance.LogError("DispatcherUnhandledException caught by CrashGuard", args.Exception);
                MarkSessionCrashedSafe();

                long now = Environment.TickCount64;
                _uiExceptionTimestamps.Enqueue(now);
                while (_uiExceptionTimestamps.Count > 0 && now - _uiExceptionTimestamps.Peek() > 10_000)
                {
                    _uiExceptionTimestamps.Dequeue();
                }

                if (_uiExceptionTimestamps.Count > 3)
                {
                    DiagnosticLogger.Instance.LogError("[CrashGuard] More than 3 unhandled UI exceptions in 10s; initiating controlled exit.");
                    args.Handled = true;
                    try { Shutdown(1); } catch { Environment.Exit(1); }
                    return;
                }

                args.Handled = true; // keep the tray app alive
                if (!_crashNoticeShown && _osdService != null)
                {
                    _crashNoticeShown = true;
                    try { _osdService.ShowInfo(Loc.Get("Osd_UnexpectedError"), Wpf.Ui.Controls.SymbolRegular.ErrorCircle24); }
                    catch (Exception notifyEx) { DiagnosticLogger.Instance.LogSwallowed(notifyEx); }
                }
            };

            AppDomain.CurrentDomain.UnhandledException += (s, args) =>
            {
                if (args.ExceptionObject is Exception ex)
                {
                    DiagnosticLogger.Instance.LogError($"AppDomain.UnhandledException caught by CrashGuard (IsTerminating={args.IsTerminating})", ex);
                }
                else
                {
                    DiagnosticLogger.Instance.LogError($"AppDomain.UnhandledException caught by CrashGuard: {args.ExceptionObject}");
                }
                MarkSessionCrashedSafe(allowDiskWrite: false);
            };

            TaskScheduler.UnobservedTaskException += (s, args) =>
            {
                if (IsOnlyCancellationException(args.Exception))
                {
                    DiagnosticLogger.Instance.LogSwallowed(args.Exception);
                    args.SetObserved();
                    return;
                }
                DiagnosticLogger.Instance.LogError("TaskScheduler.UnobservedTaskException caught by CrashGuard", args.Exception);
                MarkSessionCrashedSafe(allowDiskWrite: false);
                args.SetObserved();
            };

            try
            {
                // 1. Khởi tạo cấu hình & Dịch vụ Bản quyền (IAP)
                _settingsManager = new SettingsManager(Environment.GetEnvironmentVariable("QAS_TEST_CONFIG_DIRECTORY"));
                Settings = _settingsManager.CurrentSettings;
                UiSounds.Initialize(() => _settingsManager?.CurrentSettings);
                SettingsMigrator.Migrate(Settings);

                // Prompt 3 & 5: track distinct usage days and detect unclean exit (crash) from the previous session
                Settings.General.DistinctUsageDays ??= [];
                string todayUtc = DateTime.UtcNow.ToString("yyyy-MM-dd");
                if (!Settings.General.DistinctUsageDays.Contains(todayUtc, StringComparer.OrdinalIgnoreCase))
                {
                    Settings.General.DistinctUsageDays.Add(todayUtc);
                }
                Settings.General.LastSessionCrashed = !Settings.General.SessionCleanExit;
                Settings.General.SessionCleanExit = false;
                _settingsManager.SaveSettings(Settings);

                Loc.Instance.SetLanguage(Settings.General.Language);
                QuickAudioSwitcher.Services.ThemeManager.ApplyTheme(Settings.General.Theme);

                // Ensure initial default audio profiles for end users
                if (Settings.Profiles == null || Settings.Profiles.Count == 0)
                {
                    Settings.Profiles =
                    [
                        new AudioProfile { Id = "profile_gaming", Name = Loc.Get("Profile_DefaultGaming"), Icon = "Headset", IsDefault = true },
                        new AudioProfile { Id = "profile_media", Name = Loc.Get("Profile_DefaultMedia"), Icon = "Speaker", IsDefault = false }
                    ];
                    _settingsManager.SaveSettings(Settings);
                }

                if (StoreLicenseService.IsRunningPackaged())
                {
                    _licenseService = new StoreLicenseService(settingsManager: _settingsManager);
                }
                else
                {
                    // Unpackaged (developer) runs have no Store license. QAS_DEV_LICENSE=pro unlocks Pro for local
                    // testing; it cannot affect Store builds because those always take the packaged branch above.
                    bool devPro = string.Equals(Environment.GetEnvironmentVariable("QAS_DEV_LICENSE"), "pro", StringComparison.OrdinalIgnoreCase);
                    _licenseService = new MockLicenseService(devPro ? LicenseStatus.ProLifetime : LicenseStatus.Free);
                    DiagnosticLogger.Instance.LogInfo($"[License] Unpackaged run, mock license: {(devPro ? "Pro (QAS_DEV_LICENSE)" : "Free")} — Free features remain 100% functional offline; Pro upgrade opens Microsoft Store.");
                }
                _ = _licenseService.InitializeAsync();
                _reviewService = new StoreReviewService(_settingsManager);
                _spatialAudioService = new SpatialAudioService();

                // 2. Initialize Core Audio & Routing (proxy breaks circular dependency so BluetoothBatteryService stays idle when no BT audio exists)
                _batteryServiceProxy = new BatteryServiceProxy();
                _deviceService = new AudioDeviceService(_settingsManager, batteryService: _batteryServiceProxy);
                _batteryService = new BluetoothBatteryService(_deviceService);
                _batteryServiceProxy.Attach(_batteryService);
                _batteryService.StartMonitoring(TimeSpan.FromMinutes(5));
                _sessionService = new AudioSessionService(_deviceService, _settingsManager);
                _routingService = new AudioRoutingService(
                    sessionService: _sessionService,
                    deviceService: _deviceService,
                    settingsManager: _settingsManager,
                    licenseService: _licenseService);
                _profileManager = new ProfileManager(
                    _settingsManager,
                    _deviceService,
                    _sessionService,
                    _routingService,
                    licenseService: _licenseService);

                // v4.0.6 Core wiring: SessionOwnershipLedger (with crash-journal recovery on startup),
                // FocusCalendarService (wake-safe Pomodoro/tasks), and PresentationPrivacyController.
                string ledgerPath = System.IO.Path.Combine(_settingsManager.ConfigDirectory, "session-ownership-ledger.json");
                _sessionLedger = new SessionOwnershipLedger(ledgerPath);
                if (_sessionLedger.HasOrphanedMutations)
                {
                    var recovered = _sessionLedger.RecoverOrphanedSessions(_deviceService, _sessionService, _routingService);
                    int restoredCount = recovered.Count(r => r.ShouldRestore);
                    DiagnosticLogger.Instance.LogInfo(
                        $"[SessionLedger] Startup crash-journal recovery evaluated {recovered.Count} orphaned mutation(s); restored {restoredCount}.");
                }

                _appFocusMixer = new AppFocusMixerService(
                    _sessionService,
                    _sessionLedger,
                    new ForegroundWindowResolver(),
                    () => _foregroundWatcher?.CurrentForegroundProcess);

                _presentationPrivacy = new PresentationPrivacyController(Settings);
                _presentationPrivacy.StateChanged += (_, state) =>
                {
                    bool active = state != PresentationPrivacyState.Off;
                    Dispatcher.BeginInvoke(() =>
                    {
                        _flyout?.SetPresentationPrivacyActive(active);
                        _syncedLyrics?.SetPresentationPrivacyActive(active);
                        _floatingLyricsPill?.SetPresentationPrivacyActive(active);
                        _miniNowPlayingPill?.SetPresentationPrivacyActive(active);
                        _edgeVisualizer?.SetPresentationPrivacyActive(active);
                    });
                };

                // 3. Khởi tạo giao diện macOS Pill OSD và Now Playing
                _osdOverlay = new OsdOverlayWindow(Settings);
                _nowPlaying = new NowPlayingService();
                _osdService = new OsdNotificationService(
                    _osdOverlay,
                    isSuppressed: () => Settings.Osd.SuppressInFullscreenExclusive && FullscreenDetector.IsExclusiveFullscreen());
                Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
                Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
                _lastMonitorCount = GetMonitorCount();
                _displayChangedDebouncer = new TrailingDebouncer(() =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        _flyout?.Reanchor();
                        _osdOverlay?.Reanchor();
                        _miniNowPlayingPill?.Reanchor();
                        _edgeVisualizer?.Reanchor();
                        int currentMonitors = GetMonitorCount();
                        int previousMonitors = _lastMonitorCount;
                        _lastMonitorCount = currentMonitors;
                        if (currentMonitors < previousMonitors)
                        {
                            _publicSafeMode?.OnMonitorCountChanged(previousMonitors, currentMonitors);
                        }
                    });
                }, quietPeriodMs: 300, maxLatencyMs: 600);
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
                _ = _nowPlaying.StartAsync();
                _settingsManager.SettingsChanged += (_, _) => Dispatcher.BeginInvoke(() =>
                {
                    SyncConfiguredGameProcesses();
                    _presentationPrivacy?.SyncFromSettings();
                    if (_soundEnhancer != null)
                    {
                        _soundEnhancer.NightModeCeilingPercent = Settings.SoundLab.NightModeCeilingPercent;
                    }
                    if (_micSidetone != null)
                    {
                        _micSidetone.VolumePercent = Settings.SoundLab.MicSidetoneVolumePercent;
                        _micSidetone.NoiseGatePercent = Settings.SoundLab.MicNoiseGatePercent;
                    }
                    _syncedLyrics?.SetEnabled(ShouldRunSyncedLyrics());
                    _floatingLyricsPill?.SetClickThrough(Settings.SoundLab.FloatingLyricsClickThrough);
                    _floatingLyricsPill?.SetEnabled(Settings.SoundLab.FloatingLyricsPillEnabled);
                    SyncDeskVisualsState();
                    SyncNightModeTimerState();
                    SyncPublicSafeModeState();
                });
                _licenseService.LicenseChanged += (_, _) => Dispatcher.BeginInvoke(() =>
                {
                    if (_inputHook != null)
                    {
                        _inputHook.HotkeyService.IsProEntitled = _licenseService.IsPro;
                        _settingsRebindDebouncer?.Trigger();
                    }
                    SyncDeskVisualsState();
                });

                // Pro: pause the music when the output in use disappears (headphones unplugged / Bluetooth off)
                _mediaPause = new MediaPauseOnDisconnect(_deviceService, _settingsManager,
                    pauseMedia: () => _ = _nowPlaying.PauseAllAsync(), _licenseService,
                    dispatch: action => Dispatcher.BeginInvoke(action));
                _mediaPause.Paused += (_, _) =>
                {
                    _sessionLedger?.NotifyOutputDisconnected();
                    _meetingMode?.NotifyOutputDisconnected();
                    Dispatcher.BeginInvoke(() =>
                        _osdService.ShowInfo(Loc.Get("Osd_MediaPaused"), Wpf.Ui.Controls.SymbolRegular.Pause24));
                };
                _mediaPause.Start();

                // Pro volume safety: bring a device that reconnects louder than before back down, and per-device maximum volume
                _volumeMemory = new VolumeMemory(_deviceService, _settingsManager, _licenseService);
                _volumeMemory.Restored += (_, ev) => Dispatcher.BeginInvoke(() =>
                    _osdService.ShowInfo(Loc.Format("Osd_VolumeRestored", DeviceNameFor(ev.DeviceId), (int)Math.Round(ev.To * 100)),
                        Wpf.Ui.Controls.SymbolRegular.Speaker224));
                _volumeMemory.Start();

                // F-1: Safe Volume Cap (runs after VolumeMemory; caps newly connected personal audio devices with 6s Undo toast)
                _safeVolumeService = new SafeVolumeService(_deviceService, _settingsManager, _licenseService);
                _safeVolumeService.VolumeCapped += (_, ev) => Dispatcher.BeginInvoke(() =>
                {
                    int pct = (int)Math.Round(ev.CappedVolume * 100);
                    _osdOverlay.ShowUndoToast(
                        Loc.Format("Osd_SafeVolumeCappedFormat", ev.DeviceName, pct),
                        Loc.Get("Osd_Undo"),
                        () => _safeVolumeService?.UndoCap(ev.DeviceId, ev.PreviousVolume),
                        TimeSpan.FromSeconds(6));
                });
                _safeVolumeService.Start();
                _volumeLimiter = new DeviceVolumeLimiter(_deviceService, _settingsManager, _licenseService);
                var lastLimitNotice = DateTime.MinValue;
                _volumeLimiter.Limited += (_, ev) => Dispatcher.BeginInvoke(() =>
                {
                    if ((DateTime.UtcNow - lastLimitNotice).TotalMilliseconds < 1500) return; // holding a volume key must not flood the OSD
                    lastLimitNotice = DateTime.UtcNow;
                    _osdService.ShowVolume(Loc.Format("Osd_VolumeLimit", DeviceNameFor(ev.DeviceId)), (int)Math.Round(ev.To * 100), false);
                });
                _volumeLimiter.Start();

                // Pro: speakers -> headphones fades the volume in instead of playing at the speaker level
                _safeTransition = new SafeTransition(_deviceService, _settingsManager, _licenseService);
                _safeTransition.Start();

                // Pro: a pinned output device is put back when Windows or a driver switches away from it on its own
                _devicePin = new DefaultDevicePin(_deviceService, _settingsManager, _licenseService);
                _devicePin.Reverted += (_, ev) => Dispatcher.BeginInvoke(() =>
                    _osdService.ShowInfo(Loc.Format("Osd_PinRestored", DeviceNameFor(ev.PinnedId)), Wpf.Ui.Controls.SymbolRegular.Pin24));
                _devicePin.Start();

                // ...and the same for the microphone (VR headsets, game controllers and Bluetooth headsets like to grab it)
                _micPin = new DefaultDevicePin(_deviceService, _settingsManager, _licenseService, flow: EDataFlow.eCapture);
                _micPin.Reverted += (_, ev) => Dispatcher.BeginInvoke(() =>
                    _osdService.ShowInfo(Loc.Format("Osd_PinRestored", DeviceNameFor(ev.PinnedId)), Wpf.Ui.Controls.SymbolRegular.Pin24));
                _micPin.Start();
                _licenseService.LicenseChanged += (_, _) => Dispatcher.BeginInvoke(ShowVolumeMemoryNoticeIfNeeded);

                // Pro: follow newly connected headphones/speakers and return when they disconnect
                _connectAutoSwitcher = new DeviceConnectAutoSwitcher(_deviceService, _settingsManager, _licenseService,
                    dispatch: action => Dispatcher.BeginInvoke(action));
                _connectAutoSwitcher.Switched += (s, ev) =>
                {
                    string verb = Loc.Get(ev.Connected ? "Osd_AutoConnected" : "Osd_AutoReturned");
                    Dispatcher.BeginInvoke(() => _osdService.ShowDeviceSwitch($"{verb}: {ev.Device.DisplayName}", true,
                        ev.Connected ? ev.Device.BatteryLevelPercent : null));
                };
                _connectAutoSwitcher.Start();

                // Pro: Chat-Mix engine for balancing game/media audio vs voice chat
                _chatMixEngine = new ChatMixEngine(_sessionService, Settings);
                _chatMixEngine.BalanceChanged += (s, state) =>
                {
                    int gamePercent = (int)Math.Round(state.GameVolumeScale * 100f);
                    int chatPercent = (int)Math.Round(state.ChatVolumeScale * 100f);
                    Dispatcher.BeginInvoke(() => _osdService.ShowChatMix(state.Balance, gamePercent, chatPercent));
                };

                // v5.1.1 SoundLab, Bluetooth Stereo Guard, Mic Sidetone, Public Safe Mode & Synced Lyrics
                _soundEnhancer = new SoundEnhancerService(_sessionService, _spatialAudioService, _settingsManager, _sessionLedger);

                _btConnectPopup = new BluetoothConnectPopupWindow(Settings);
                _btStereoGuard = new BluetoothStereoGuardService(_deviceService, _settingsManager,
                    dispatch: action => Dispatcher.BeginInvoke(action));
                _btStereoGuard.StereoProtected += (_, ev) => Dispatcher.BeginInvoke(() =>
                    _osdService.ShowInfo(Loc.Format("Osd_BtStereoProtected", ev.FallbackMicName), Wpf.Ui.Controls.SymbolRegular.Headphones24));
                _btStereoGuard.BluetoothHeadphoneConnected += (_, snapshot) => Dispatcher.BeginInvoke(() =>
                {
                    if (!Settings.SoundLab.ShowBluetoothConnectPopup || _isInGameMode) return;
                    _btConnectPopup?.ShowConnection(snapshot, onSwitchMic: () =>
                    {
                        var nextMic = _btStereoGuard?.CycleFallbackMicForHeadphone(snapshot.DeviceId);
                        if (nextMic == null) return null;
                        return _btStereoGuard?.BuildConnectionSnapshot(snapshot.DeviceId)
                            ?? snapshot with
                            {
                                ActiveMicId = nextMic.Id,
                                ActiveMicName = string.IsNullOrWhiteSpace(nextMic.DisplayName) ? nextMic.Name : nextMic.DisplayName,
                                IsStereoProtected = !BluetoothStereoGuardService.IsBluetoothHandsFreeMic(nextMic)
                            };
                    });
                });
                _btStereoGuard.Start();

                _micSidetone = new MicSidetoneService(_settingsManager);

                _publicSafeMode = new PublicSafeModeService(
                    _deviceService,
                    _settingsManager,
                    pauseMedia: () => _ = _nowPlaying?.PauseAllAsync());
                _publicSafeMode.PublicSafeTriggered += (_, ev) => Dispatcher.BeginInvoke(() =>
                    _osdService.ShowInfo(Loc.Format("Osd_PublicSafeTriggered", ev.Reason), Wpf.Ui.Controls.SymbolRegular.ShieldLock24));
                SyncPublicSafeModeState();

                _syncedLyrics = new SyncedLyricsService(
                    _nowPlaying,
                    isEnabledProvider: ShouldRunSyncedLyrics);
                if (_presentationPrivacy?.IsActive == true)
                {
                    _syncedLyrics.SetPresentationPrivacyActive(true);
                }

                _floatingLyricsPill = new FloatingLyricsPillWindow(
                    settings: Settings,
                    nowPlayingService: _nowPlaying,
                    lyricsService: _syncedLyrics,
                    peakValueProvider: GetActiveMediaPeakValue,
                    onPositionSaved: (left, top) =>
                    {
                        Settings.SoundLab.FloatingLyricsLeft = left;
                        Settings.SoundLab.FloatingLyricsTop = top;
                        _ = _settingsManager.SaveSettingsAsync(Settings);
                    });
                _floatingLyricsPill.SetClickThrough(Settings.SoundLab.FloatingLyricsClickThrough);
                if (_presentationPrivacy?.IsActive == true)
                {
                    _floatingLyricsPill.SetPresentationPrivacyActive(true);
                }
                _floatingLyricsPill.SetEnabled(Settings.SoundLab.FloatingLyricsPillEnabled);

                _flyout = new FlyoutWindow(_deviceService, _sessionService, _routingService, _licenseService, Settings, _spatialAudioService, _chatMixEngine);
                _flyout.AttachNowPlaying(_nowPlaying);
                _flyout.AttachProfileManager(_profileManager);
                _flyout.AttachSoundLabServices(_soundEnhancer, _btStereoGuard, _publicSafeMode);
                _flyout.AttachSyncedLyrics(_syncedLyrics, enabled =>
                {
                    Settings.SoundLab.FloatingLyricsPillEnabled = enabled;
                    _floatingLyricsPill?.SetEnabled(enabled);
                    _syncedLyrics?.SetEnabled(ShouldRunSyncedLyrics());
                    _ = _settingsManager.SaveSettingsAsync(Settings);
                });
                _flyout.MiniNowPlayingPillToggled += enabled => Dispatcher.BeginInvoke(() =>
                {
                    Settings.DeskVisuals.EnableMiniNowPlayingPill = enabled;
                    _ = _settingsManager.SaveSettingsAsync(Settings);
                    SyncDeskVisualsState();
                });
                _flyout.EdgeVisualizerToggled += enabled => Dispatcher.BeginInvoke(() =>
                {
                    Settings.DeskVisuals.EnableEdgeVisualizer = enabled;
                    _ = _settingsManager.SaveSettingsAsync(Settings);
                    SyncDeskVisualsState();
                });
                _nowPlaying.Changed += OnNowPlayingChangedForDeskVisuals;
                SyncDeskVisualsState();
                _flyout.RateOnStoreRequested += (_, _) => _reviewService?.OpenStoreReviewPage();
                _flyout.TourPreviewBluetoothRequested += PreviewBluetoothConnectPopupInternal;
                if (_presentationPrivacy?.IsActive == true)
                {
                    _flyout.SetPresentationPrivacyActive(true);
                }

                // v5.4.0 Ambient Soundscape, Hearing Safety, Soundboard & Scenes
                _ambientSoundscape = new AmbientSoundscapeService(_settingsManager);
                _ambientSoundscape.TimerFinished += (_, _) => Dispatcher.BeginInvoke(() =>
                {
                    if (Settings.SleepTimer?.PauseMediaOnFinish == true)
                    {
                        _ = _nowPlaying?.PauseAllAsync();
                    }
                    _osdService.ShowInfo("Focus timer finished", Wpf.Ui.Controls.SymbolRegular.Timer24);
                });

                _hearingSafety = new HearingSafetyService(_deviceService, _settingsManager, _licenseService);
                _hearingSafety.VolumeClamped += (_, capPct) => Dispatcher.BeginInvoke(() =>
                {
                    long now = Environment.TickCount64;
                    if (now - _lastHearingClampOsdTicks < 1500) return;
                    _lastHearingClampOsdTicks = now;
                    _osdService.ShowInfo(Loc.Format("Osd_HearingCapClamped", capPct), Wpf.Ui.Controls.SymbolRegular.Shield24);
                });
                _hearingSafety.PriorityDeviceSwitched += (_, deviceId) => Dispatcher.BeginInvoke(() =>
                    _osdService.ShowDeviceSwitch(DeviceNameFor(deviceId), true));
                _hearingSafety.Start();

                _audioDoctor = new AudioDoctorService(_deviceService, _settingsManager, _hearingSafety);

                _dualOutputEngine = new DualOutputEngine();
                _dualOutputEngine.Stopped += (_, ev) =>
                {
                    if (ev.DeviceInvalidated)
                    {
                        Dispatcher.BeginInvoke(() =>
                            _osdService.ShowInfo(Loc.Get("Osd_DualOutputDisconnected"), Wpf.Ui.Controls.SymbolRegular.PlugDisconnected24));
                    }
                };

                _soundboard = new SoundboardService(
                    _settingsManager,
                    _deviceService,
                    _soundEnhancer,
                    _ambientSoundscape,
                    _licenseService);
                _soundboard.SceneApplied += (_, sceneId) => Dispatcher.BeginInvoke(() =>
                {
                    var name = Settings.AudioScenes?.FirstOrDefault(sc => string.Equals(sc.Id, sceneId, StringComparison.OrdinalIgnoreCase))?.Name ?? sceneId;
                    _osdService.ShowInfo(name, Wpf.Ui.Controls.SymbolRegular.Sparkle24);
                });

                _flyout.AttachFocusServices(_ambientSoundscape, _hearingSafety);
                _flyout.AttachAudioDoctor(_audioDoctor);
                _flyout.AttachDualOutput(_dualOutputEngine);
                _flyout.AttachSoundboardService(_soundboard);

                // The app lives hidden in the tray: when none of its windows has been in use for a minute, hand back unused memory.
                // Also gate endpoint peak monitoring & synced lyrics polling to active UI visibility.
                _memoryTrimmer = new MemoryTrimmer(isBusy: IsUserUsingAWindow);
                _flyout.IsVisibleChanged += (_, ev) =>
                {
                    bool visible = ev.NewValue is true;
                    UpdateFlyoutEndpointPeakMonitoring(visible);
                    _syncedLyrics?.SetEnabled(ShouldRunSyncedLyrics());
                    UpdateInteractiveWindowOpenFlag();
                    if (!visible) _memoryTrimmer?.TrimSoon();
                };
                _memoryTrimmer.TrimSoon();

                // 4. Khởi tạo Khay hệ thống
                _flyout.ViewModel.ManualDeviceSwitch = SwitchDeviceManually;
                _flyout.ViewModel.SaveSettingsCallback = () => _settingsManager.SaveSettings(Settings);
                _trayManager = new TrayManager(_flyout, _deviceService, _osdService, Settings, _profileManager, _licenseService)
                {
                    ManualDeviceSwitch = SwitchDeviceManually,
                    ToggleMicMuteHandler = ToggleMicMute
                };
                _trayManager.UpgradeProRequested += (_, _) => Dispatcher.BeginInvoke(ShowPaywall);
                _trayManager.HotkeyConflictClicked += () => Dispatcher.BeginInvoke(() => ShowSettings(SettingsTab.Hotkeys));

                // Lắng nghe sự kiện chuyển Profile để hiển thị OSD
                _profileManager.ActiveProfileChanged += (s, activeProfile) =>
                {
                    if (activeProfile != null)
                    {
                        Dispatcher.BeginInvoke(() => _osdService.ShowProfileSwitch(activeProfile));
                        _reviewService?.RecordAction();
                    }
                };

                // 5. Khởi tạo Auto-Switch Rule Engine & Watchers
                _foregroundWatcher = new ForegroundWatcher();
                _microphoneWatcher = new MicrophoneWatcher(_deviceService);
                _microphoneWatcher.MicActiveStateChanged += (_, active) =>
                {
                    if (!IsMeetingModeManagingCalls())
                    {
                        _ambientSoundscape?.SetCallActive(active);
                    }
                };
                _microphoneWatcher.Start();

                // Unified Meeting Mode (Pro): multi-mic + browser listen-only detector + Ledger-backed coordinator.
                // When enabled (and Pro), it supersedes legacy standalone CallAutopilot & unconditional SmartDucking polling.
                _callDetector = new CallDetectorService(
                    micWatcher: _microphoneWatcher,
                    audioSessionService: _sessionService,
                    settingsManager: _settingsManager);

                _meetingMode = new MeetingModeService(
                    callDetector: _callDetector,
                    settingsManager: _settingsManager,
                    audioSessionService: _sessionService,
                    deviceService: _deviceService,
                    profileManager: _profileManager,
                    licenseService: _licenseService,
                    ledger: _sessionLedger,
                    pauseAndCaptureSessionsAsync: () =>
                        _nowPlaying != null
                            ? _nowPlaying.PauseAndCapturePlayingSessionsAsync()
                            : Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()),
                    resumeCapturedSessionsAsync: ids =>
                        _nowPlaying != null
                            ? _nowPlaying.ResumeCapturedSessionsAsync(ids)
                            : Task.CompletedTask,
                    setMicLockActive: active =>
                    {
                        Settings.Devices.MicLockEnabled = active;
                        if (active && _deviceService != null)
                        {
                            try
                            {
                                var mic = _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                                          ?? _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole);
                                if (mic != null)
                                {
                                    float target = Math.Clamp(Settings.Devices.MicLockLevelPercent, 1, 100) / 100f;
                                    if (Math.Abs(mic.MasterVolume - target) > 0.02f)
                                        _deviceService.SetMasterVolume(mic.Id, target);
                                }
                            }
                            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                        }
                    },
                    setSoundscapeCallActive: active => _ambientSoundscape?.SetCallActive(active),
                    activateProfile: profileId => _profileManager?.ActivateProfile(profileId) ?? false,
                    getActiveProfileId: () => _profileManager?.ActiveProfile?.Id);

                _meetingMode.MeetingStateChanged += (_, ev) =>
                {
                    if (!ev.IsActive) return;
                    string appLabel = string.IsNullOrWhiteSpace(ev.ActiveCallDisplayName)
                        ? (string.IsNullOrWhiteSpace(ev.ActiveCallApp) ? Loc.Get("MeetingMode_UnknownApp") : ev.ActiveCallApp)
                        : ev.ActiveCallDisplayName;
                    string message = ev.AppliedMediaAction switch
                    {
                        MeetingMediaAction.PauseMusic => Loc.Get("MeetingMode_ToastPaused"),
                        MeetingMediaAction.DuckToPercent => Loc.Format("MeetingMode_ToastDuckedFormat", Math.Clamp(Settings.MeetingMode.DuckTargetPercent, 0, 100)),
                        MeetingMediaAction.MuteMedia => Loc.Get("MeetingMode_ToastMuted"),
                        _ => Loc.Get("MeetingMode_ToastActive")
                    };
                    Dispatcher.BeginInvoke(() => _osdService.ShowActionToast(
                        Loc.Format("MeetingMode_ToastTitleFormat", appLabel),
                        message,
                        Loc.Get("MeetingMode_IgnoreThisCall"),
                        () => _meetingMode?.IgnoreCurrentCall(),
                        TimeSpan.FromSeconds(7),
                        Wpf.Ui.Controls.SymbolRegular.Call24));
                };

                _btBatteryGuard = new BluetoothBatteryGuard(_deviceService, _settingsManager, _licenseService);
                _btBatteryGuard.LowBatteryDetected += (_, ev) => Dispatcher.BeginInvoke(() =>
                    _osdService.ShowLowBatteryAlert(
                        ev.Device,
                        ev.FallbackSpeaker,
                        ev.FallbackSpeaker != null
                            ? () => SwitchDeviceManually(ev.FallbackSpeaker.Id, EDataFlow.eRender)
                            : null));

                _ruleEngine = new AutoSwitchRuleEngine(
                    profileManager: _profileManager,
                    settingsManager: _settingsManager,
                    duckingCoordinator: new AudioDuckingCoordinator(_sessionService),
                    cooldownFilter: new CooldownFilter(),
                    foregroundWatcher: _foregroundWatcher,
                    microphoneWatcher: _microphoneWatcher,
                    audioSessionService: _sessionService,
                    initialRules: Settings.AutoSwitchRules,
                    licenseService: _licenseService,
                    audioDeviceService: _deviceService,
                    routingService: _routingService,
                    ledger: _sessionLedger);

                _ruleEngine.Start();

                _workspaceStateStore = new AudioWorkspaceStateStore(
                    _deviceService,
                    _sessionService,
                    _profileManager,
                    _chatMixEngine,
                    _microphoneWatcher);

                // 5.1 Khởi tạo Audio Chimes, PTT & Session Lock Watcher
                _chimeService = new AudioChimeService(
                    _settingsManager,
                    isSwitchChimeEnabled: () => Settings.General.PlayDeviceSwitchChime);
                _keyboardHookService = new KeyboardHookService();
                _pttService = new PushToTalkService(_deviceService, _keyboardHookService, Settings.Hotkeys.PushToTalk, _chimeService);
                _pttService.StateChanged += (_, pttArgs) => Dispatcher.BeginInvoke(() =>
                {
                    if (pttArgs.Mode == PushToTalkMode.CoughMute)
                    {
                        _osdService.ShowInfo(
                            Loc.Get(pttArgs.IsMicMuted ? "Osd_CoughMuteOn" : "Osd_CoughMuteOff"),
                            pttArgs.IsMicMuted ? Wpf.Ui.Controls.SymbolRegular.MicOff24 : Wpf.Ui.Controls.SymbolRegular.Mic24);
                    }
                    else if (pttArgs.Mode == PushToTalkMode.PushToTalk)
                    {
                        _osdService.ShowInfo(
                            Loc.Get(pttArgs.IsKeyHeld ? "Osd_PushToTalkOn" : "Osd_PushToTalkOff"),
                            pttArgs.IsMicMuted ? Wpf.Ui.Controls.SymbolRegular.MicOff24 : Wpf.Ui.Controls.SymbolRegular.Mic24);
                    }
                });
                if (PushToTalkService.ResolveMode(Settings.Hotkeys.PushToTalk) != PushToTalkMode.Off)
                {
                    _pttService.Start();
                }

                _sessionLockWatcher = new SessionLockWatcher(_deviceService, _settingsManager, _pttService);
                _sessionLockWatcher.Start();

                _flyout.OpenSettingsRequested += (s, ev) => ShowSettings(SettingsTab.General);
                _trayManager.OpenSettingsRequested += (s, ev) => ShowSettings(SettingsTab.General);

                // 5.3 Khởi tạo Smart Real-Time Audio Ducking Engine (Milestone 3)
                _smartDuckingEngine = new SmartDuckingEngine(_sessionService, _settingsManager, licenseService: _licenseService, microphoneWatcher: _microphoneWatcher);
                // Reconcile Meeting Mode vs legacy CallAutopilot & unconditional SmartDucking polling so they never fight or waste CPU.
                ReconcileCallAutomationServices();
                _licenseService.LicenseChanged += (_, _) => ReconcileCallAutomationServices();

                // 6. Khởi tạo Input Hook & Phím tắt
                _inputHook = new InputHookService(
                    hotkeyService: new GlobalHotkeyService(Settings.Hotkeys),
                    mouseHookService: new MouseHookService(Settings.Hotkeys.FocusedAppVolumeScroll),
                    windowResolver: new ForegroundWindowResolver(),
                    sessionService: _sessionService);

                // C-4 & H-12: Rebind hotkeys & update PTT + mouse hook whenever settings change (300ms trailing debounce)
                _settingsRebindDebouncer = new TrailingDebouncer(() =>
                {
                    var current = _settingsManager.CurrentSettings;
                    _inputHook?.MouseHook.ApplySettings(current.Hotkeys.FocusedAppVolumeScroll);
                    _inputHook?.HotkeyService.Rebind(current.Hotkeys, current.Profiles, current.AudioScenes, current.SoundboardPads);
                    _pttService?.UpdateSettings(current.Hotkeys.PushToTalk);
                    ReconcileCallAutomationServices();
                }, quietPeriodMs: 300, maxLatencyMs: 600);
                _settingsManager.SettingsChanged += (_, _) => _settingsRebindDebouncer?.Trigger();

                // F-4: Surface hotkey registration conflicts on tray tooltip & once-per-conflict-hash warning toast
                _inputHook.HotkeyService.HotkeysRebound += (_, statuses) =>
                {
                    var conflicts = statuses.Where(st => st.Enabled && !st.IsRegistered && st.LastWin32Error == 1409).ToList();
                    Dispatcher.BeginInvoke(() =>
                    {
                        _trayManager?.SetHotkeyConflicts(conflicts);
                        if (conflicts.Count == 0)
                        {
                            _lastHotkeyConflictHash = null;
                            return;
                        }
                        string hash = string.Join("|", conflicts.Select(c => $"{c.Name}:{c.KeyCombination}"));
                        if (string.Equals(_lastHotkeyConflictHash, hash, StringComparison.Ordinal)) return;
                        _lastHotkeyConflictHash = hash;

                        string firstCombo = conflicts[0].KeyCombination;
                        _osdOverlay.ShowUndoToast(
                            Loc.Format("Hotkey_ConflictBannerFormat", conflicts.Count, firstCombo),
                            Loc.Get("Common_Settings"),
                            () => ShowSettings(SettingsTab.Hotkeys),
                            TimeSpan.FromSeconds(6));
                    });
                };
                _inputHook.HotkeyService.ProfileHotkeyTriggered += (_, profileId) =>
                    Dispatcher.BeginInvoke(() => _profileManager?.ActivateProfile(profileId));
                _inputHook.HotkeyService.SceneHotkeyTriggered += (_, sceneId) =>
                    Dispatcher.BeginInvoke(() => _soundboard?.ApplyScene(sceneId));
                _inputHook.HotkeyService.SoundboardPadHotkeyTriggered += (_, padId) =>
                    Dispatcher.BeginInvoke(() => _soundboard?.PlayPad(padId));

                // Đăng ký các sự kiện phím tắt (Non-blocking BeginInvoke chống AppHangB1)
                _inputHook.FlyoutShortcutTriggered += (s, ev) =>
                {
                    Dispatcher.BeginInvoke(() => _flyout.ToggleVisibility());
                };

                _inputHook.CyclePlaybackShortcutTriggered += (s, ev) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        CyclePlaybackDevice();
                        _reviewService?.RecordAction();
                    });
                };

                // "Alt+Tab for audio": flip back to the previously used playback device.
                _swapHistory.Record(_deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id);
                _deviceService.DefaultDeviceChanged += (s, ev) =>
                {
                    if (ev.Role != ERole.eMultimedia) return;
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_deviceService.GetActiveDevices(EDataFlow.eRender).Any(d => string.Equals(d.Id, ev.DeviceId, StringComparison.OrdinalIgnoreCase)))
                        {
                            _swapHistory.Record(ev.DeviceId);
                        }
                    });
                };
                _inputHook.SwapPlaybackShortcutTriggered += (s, ev) => Dispatcher.BeginInvoke(SwapToPreviousOutput);

                _inputHook.CycleCaptureShortcutTriggered += (s, ev) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        var captures = _deviceService.GetActiveDevices(EDataFlow.eCapture);
                        if (captures.Count > 1)
                        {
                            var current = _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                                       ?? _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole);
                            int nextIndex = 0;
                            if (current != null)
                            {
                                int idx = captures.ToList().FindIndex(d => d.Id == current.Id);
                                nextIndex = (idx + 1) % captures.Count;
                            }
                            var next = captures[nextIndex];
                            SwitchDeviceManually(next.Id, EDataFlow.eCapture);
                        }
                        else if (captures.Count == 1)
                        {
                            _osdService.ShowDeviceSwitch(captures[0].DisplayName, false);
                        }
                        _reviewService?.RecordAction();
                    });
                };

                _inputHook.MicMuteShortcutTriggered += (s, ev) => Dispatcher.BeginInvoke(ToggleMicMute);

                _inputHook.HotkeyService.GameChatPriorityShortcutTriggered += (s, ev) =>
                {
                    if (_licenseService.IsPro) _ruleEngine.ToggleGameChatPriority();
                };
                _inputHook.HotkeyService.CycleFavoritePlaybackShortcutTriggered += (s, ev) => Dispatcher.BeginInvoke(() =>
                {
                    QuickSwitchOutput();
                    _reviewService?.RecordAction();
                });
                _inputHook.HotkeyService.MasterMuteShortcutTriggered += (s, ev) => Dispatcher.BeginInvoke(ToggleMasterMute);
                _inputHook.HotkeyService.ToggleSelectedMediaShortcutTriggered += (s, ev) => Dispatcher.BeginInvoke(() => _ = SafeToggleSelectedMediaAsync());
                _inputHook.HotkeyService.CycleForegroundAppOutputShortcutTriggered += (s, ev) => Dispatcher.BeginInvoke(CycleForegroundAppOutput);
                _inputHook.HotkeyService.FocusActiveAppShortcutTriggered += (s, ev) => Dispatcher.BeginInvoke(ToggleFocusActiveApp);

                _hotkeyRecordingHandler = isRecording =>
                {
                    if (_inputHook != null) _inputHook.HotkeyService.IsRecordingSuspended = isRecording;
                };
                Views.Controls.HotKeyRecorderControl.AnyRecordingStateChanged += _hotkeyRecordingHandler;
                _inputHook.HotkeyService.IsProEntitled = _licenseService.IsPro;

                _inputHook.ActiveWindowScrollTriggered += (s, ev) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        // Điều chỉnh âm lượng riêng của ứng dụng đang active
                        float deltaPercent = (float)(ev.DeltaWheels * Settings.General.VolumeStepPercent) / 100.0f;
                        _sessionService.AdjustSessionVolumeByProcessId(ev.ProcessId, deltaPercent);

                        var session = _sessionService.GetSessionByProcessId(ev.ProcessId);
                        if (session != null)
                        {
                            int pct = AudioMath.AmplitudeToPercent(session.Volume);
                            if (Settings.General.NightMode.IsNightTime() && pct > Settings.General.NightMode.NightMaxVolumePercent)
                            {
                                float deltaToCap = (float)(Settings.General.NightMode.NightMaxVolumePercent - pct) / 100.0f;
                                _sessionService.AdjustSessionVolumeByProcessId(ev.ProcessId, deltaToCap);
                                pct = Settings.General.NightMode.NightMaxVolumePercent;
                                _osdService.ShowVolume(Loc.Format("Osd_SafeHearing", session.DisplayName), pct, session.IsMuted);
                            }
                            else
                            {
                                _osdService.ShowVolume(session.DisplayName, pct, session.IsMuted);
                            }
                        }
                        _reviewService?.RecordAction();
                    });
                };

                // Kích hoạt hooks
                _inputHook.Initialize();

                // Lắng nghe tín hiệu đánh thức từ instance thứ 2 (H-5: _wakeupEvent created right after mutex)
                _cts = new CancellationTokenSource();
                _wakeupEvent ??= new EventWaitHandle(false, EventResetMode.AutoReset, GetUserScopedWakeupEventName());
                _wakeupThread = new Thread(() =>
                {
                    try
                    {
                        while (!_cts.Token.IsCancellationRequested)
                        {
                            if (_wakeupEvent.WaitOne(500))
                            {
                                Dispatcher.BeginInvoke(() =>
                                {
                                    _flyout.ShowFlyout();
                                    nint hwnd = new WindowInteropHelper(_flyout).Handle;
                                    if (hwnd != nint.Zero) Win32Native.SetForegroundWindow(hwnd);
                                });
                            }
                        }
                    }
                    catch (System.Exception swallowedEx1) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx1); }
                })
                {
                    IsBackground = true,
                    Name = "QAS-WakeupListener"
                };
                _wakeupThread.Start();

                // 7. Khởi tạo IPC Command Handler & Server (Tất cả callback chuyển sang BeginInvoke)
                _ipcCommandHandler = new IpcCommandHandler(
                    deviceService: _deviceService,
                    profileManager: _profileManager,
                    sessionService: _sessionService,
                    onOsdDeviceSwitch: (name, isRender) => Dispatcher.BeginInvoke(() => _osdService.ShowDeviceSwitch(name, isRender)),
                    onOsdVolume: (name, pct, isMuted) => Dispatcher.BeginInvoke(() => _osdService.ShowVolume(name, pct, isMuted)),
                    onOsdMicMute: (isMuted) => Dispatcher.BeginInvoke(() =>
                    {
                        if (isMuted) _chimeService?.PlayMicMutedChime();
                        else _chimeService?.PlayMicUnmutedChime();
                        ShowMicMuteOsd(isMuted);
                    }),
                    onShowFlyout: () => Dispatcher.BeginInvoke(() => _flyout.ShowFlyout()),
                    onShowSettings: () => Dispatcher.BeginInvoke(() => ShowSettings(SettingsTab.General))
                );

                _ipcServer = new NamedPipeIpcServer(IpcConstants.GetUserScopedPipeName());
                _ipcServer.Start(req => _ipcCommandHandler.HandleAsync(req));

                // 8. M-6: Register HKCU qas:// URI scheme only when unpackaged (MSIX uses manifest protocol declaration)
                if (!StoreLicenseService.IsRunningPackaged())
                {
                    _uriSchemeRegistrar = new UriSchemeRegistrar();
                    _uriSchemeRegistrar.EnsureRegistered();
                }

                // 9. Nếu Primary instance được khởi chạy cùng tham số CLI, thực thi tham số đó
                if (e.Args is { Length: > 0 })
                {
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        var parser = new CommandLineParser();
                        var command = parser.Parse(e.Args);
                        if (command is not InvalidCommand and not HelpCommand and not VersionCommand)
                        {
                            var request = command.ToIpcRequest();
                            await _ipcCommandHandler.HandleAsync(request);
                        }
                    });
                }

                // 10. Khởi động Timer theo dõi và thực thi Night Mode an toàn
                // Runs on the UI thread like every other audio call (COM device objects are not thread-agile here).
                _nightModeTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
                _nightModeTimer.Tick += (_, _) =>
                {
                    try
                    {
                        if (Settings?.General?.NightMode != null && Settings.General.NightMode.IsNightTime())
                        {
                            var dev = _deviceService?.GetDefaultDevice(EDataFlow.eRender);
                            if (dev != null)
                            {
                                int cur = AudioMath.AmplitudeToPercent(dev.MasterVolume);
                                if (cur > Settings.General.NightMode.NightMaxVolumePercent)
                                {
                                    _deviceService?.SetMasterVolume(dev.Id, AudioMath.PercentToAmplitude(Settings.General.NightMode.NightMaxVolumePercent));
                                    _trayManager?.UpdateDynamicTrayIcon();
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogError("[NightMode] Volume cap tick failed", ex);
                    }
                };
                SyncNightModeTimerState();

                bool isStartupTaskActivation = false;
                if (StoreLicenseService.IsRunningPackaged())
                {
                    try
                    {
                        isStartupTaskActivation = global::Windows.ApplicationModel.AppInstance.GetActivatedEventArgs()?.Kind
                            == global::Windows.ApplicationModel.Activation.ActivationKind.StartupTask;
                    }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                }

                bool isExplicitlyMinimized = isStartupTaskActivation
                    || (e.Args != null && e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase)));
                if (!Settings.General.HasCompletedOnboarding && !isExplicitlyMinimized)
                {
                    // First run: interactive 5-step tour instead of the "ready" toast.
                    ShowOnboarding(isFirstRun: true);
                }
                else
                {
                    if (!isExplicitlyMinimized)
                    {
                        Dispatcher.BeginInvoke(StartupSplashWindow.ShowBrief);
                    }

                    _osdService.ShowInfo(Loc.Get("Osd_Ready"), Wpf.Ui.Controls.SymbolRegular.Headphones24);

                    // Start minimized or open the flyout according to StartMinimized
                    if (!isExplicitlyMinimized && !Settings.General.StartMinimized)
                    {
                        Dispatcher.BeginInvoke(() => _flyout.ShowFlyout());
                    }

                    // Visible launches only: a minimized autostart must never pop a dialog.
                    if (!isExplicitlyMinimized) Dispatcher.BeginInvoke(ShowFirstRunNotices, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }

                var configuredGames = Settings.AutoSwitchRules
                    .Where(r => r != null && r.IsGameMode && r.Triggers?.ProcessNames != null)
                    .SelectMany(r => r.Triggers.ProcessNames);
                _gameModeDetector = new SmartGameModeDetector(configuredGames);
                _gameModeDetector.GameModeChanged += (_, inGameMode) => Dispatcher.BeginInvoke(() =>
                {
                    _isInGameMode = inGameMode;
                    _floatingLyricsPill?.SetGameModeSuspended(inGameMode);
                    _miniNowPlayingPill?.SetGameModeSuspended(inGameMode);
                    _edgeVisualizer?.SetGameModeSuspended(inGameMode);
                    _btConnectPopup?.SetGameModeSuspended(inGameMode);
                });
                if (_foregroundWatcher != null)
                {
                    _foregroundWatcher.ForegroundProcessChanged += (_, fg) =>
                    {
                        _gameModeDetector?.Evaluate(fg.ProcessName, FullscreenDetector.IsExclusiveFullscreen());
                    };
                    _foregroundWatcher.ForegroundWindowLocationChanged += (_, fg) =>
                    {
                        _gameModeDetector?.EvaluateLocationChange(fg.ProcessName, FullscreenDetector.IsExclusiveFullscreen());
                    };
                    if (!string.IsNullOrWhiteSpace(_foregroundWatcher.CurrentForegroundProcess))
                    {
                        _gameModeDetector.Evaluate(_foregroundWatcher.CurrentForegroundProcess, FullscreenDetector.IsExclusiveFullscreen());
                    }
                }

                _btBatteryGuard?.CheckNow();

                // v5.0.1: Lightly pre-warm the hidden flyout HWND + template on ApplicationIdle
                // so the first tray click opens instantaneously without stealing focus or flashing.
                Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        if (_flyout != null && !_flyout.IsVisible && !_flyout.IsLoaded)
                        {
                            _ = new WindowInteropHelper(_flyout).EnsureHandle();
                            _flyout.ApplyTemplate();
                            _flyout.ViewModel.Refresh();
                        }
                    }
                    catch (Exception warmEx)
                    {
                        DiagnosticLogger.Instance.LogSwallowed(warmEx);
                    }
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                // M-9: AutoCheckUpdates with 8s CancellationTokenSource and clickable Store PDP toast
                if (Settings.General.AutoCheckUpdates)
                {
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        try
                        {
                            await System.Threading.Tasks.Task.Delay(3000);
                            if (StoreLicenseService.IsRunningPackaged())
                            {
                                using var updateCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                                var context = global::Windows.Services.Store.StoreContext.GetDefault();
                                var updates = await context.GetAppAndOptionalStorePackageUpdatesAsync().AsTask(updateCts.Token);
                                if (updates != null && updates.Count > 0)
                                {
                                    _ = Dispatcher.BeginInvoke(() =>
                                    {
                                        _osdOverlay?.ShowUndoToast(
                                            Loc.Format("Osd_UpdatesAvailable", updates.Count),
                                            "Microsoft Store",
                                            () =>
                                            {
                                                try
                                                {
                                                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo($"ms-windows-store://pdp/?ProductId={StoreConstants.ProductId}") { UseShellExecute = true });
                                                }
                                                catch (Exception openEx) { DiagnosticLogger.Instance.LogSwallowed(openEx); }
                                            },
                                            TimeSpan.FromSeconds(8));
                                    });
                                }
                                else
                                {
                                    DiagnosticLogger.Instance.LogInfo("[AutoCheckUpdates] Already on the latest Store version.");
                                }
                            }
                            else
                            {
                                DiagnosticLogger.Instance.LogInfo($"[AutoCheckUpdates] Running unpackaged v{QuickAudioSwitcher.Core.AppInfo.Version}; Store update check skipped.");
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            DiagnosticLogger.Instance.LogInfo("[AutoCheckUpdates] Timed out after 8s.");
                        }
                        catch (Exception ex)
                        {
                            DiagnosticLogger.Instance.LogError("[AutoCheckUpdates] Update check failed", ex);
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("Startup failed", ex);
                AppDialog.Show(Loc.Format("App_StartupError", ex.Message), Loc.Get("Common_Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown();
            }
        }

        private void RunSmokeTestAndExit()
        {
            try
            {
                QuickAudioSwitcher.Core.CoreText.Resolver = key => Loc.Get(key);
                Loc.Instance.SetLanguage(Loc.English);
                var settingsManager = new SettingsManager(Environment.GetEnvironmentVariable("QAS_TEST_CONFIG_DIRECTORY"));
                var settings = settingsManager.CurrentSettings;
                QuickAudioSwitcher.Services.ThemeManager.ApplyTheme(settings.General.Theme);

                using var deviceService = new AudioDeviceService(settingsManager);
                using var sessionService = new AudioSessionService(deviceService, settingsManager);
                var license = new MockLicenseService(LicenseStatus.Free);
                using var routing = new AudioRoutingService(
                    sessionService: sessionService,
                    deviceService: deviceService,
                    settingsManager: settingsManager,
                    licenseService: license);
                _ = new ProfileManager(
                    settingsManager,
                    deviceService,
                    sessionService,
                    routing,
                    licenseService: license);
                var osd = new OsdOverlayWindow(settings);
                using var flyout = new FlyoutWindow(deviceService, sessionService, routing, license, settings);
                var paywall = new PaywallWindow(license);
                var support = new SupportStudioWindow();
                osd.Close();
                flyout.Close();
                paywall.Close();
                support.Close();

                DiagnosticLogger.Instance.LogInfo("[SmokeTest] Passed cleanly.");
                Shutdown(0);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[SmokeTest] Failed", ex);
                Environment.ExitCode = 1;
                Shutdown(1);
            }
        }

        /// <summary>Pro focus mode toggle with OSD feedback.</summary>
        /// <summary>
        /// One-time offer: "try all Pro features free for 30 days". Shown once per install, only to people who are
        /// not Pro and have never started a trial. Accepting starts the trial; declining never asks again
        /// (the trial can still be started from the Pro window).
        /// </summary>
        private void ShowTrialOfferIfNeeded()
        {
            try
            {
                var license = _settingsManager.CurrentSettings.License;
                if (license.TrialOfferShown || _licenseService == null) return;
                if (_licenseService.IsPro || _licenseService.IsTrialStarted) return;
                if (FreeProProgram.IsOver(_licenseService.FreeProEndsUtc, DateTime.UtcNow)) return;   // programme over: nothing to offer

                license.TrialOfferShown = true;
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);

                var answer = AppDialog.Show(new DialogOptions
                {
                    Title = Loc.Get("Trial_OfferTitle"),
                    Message = Loc.Format("Trial_OfferMessage", Math.Max(1, (int)Math.Ceiling(((_licenseService.FreeProEndsUtc ?? DateTime.UtcNow.AddDays(FreeProProgram.OfferDays)) - DateTime.UtcNow).TotalDays))),
                    Buttons = MessageBoxButton.YesNo,
                    Icon = Wpf.Ui.Controls.SymbolRegular.Premium24,
                    PrimaryText = Loc.Get("Trial_OfferStart"),
                    SecondaryText = Loc.Get("Common_NotNow"),
                });
                if (answer == MessageBoxResult.Yes)
                {
                    _licenseService.StartTrial();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Trial] Offer failed", ex);
            }
        }

        /// <summary>True while one of the interactive windows (not the overlays) is open: memory trimming then waits.</summary>
        private bool IsUserUsingAWindow()
        {
            if (Dispatcher.CheckAccess())
            {
                return UpdateInteractiveWindowOpenFlag();
            }
            // Non-blocking volatile read from background MemoryTrimmer thread (avoids 2s UI Dispatcher.Invoke stall)
            return Volatile.Read(ref _isInteractiveWindowOpen) == 1;
        }

        private bool UpdateInteractiveWindowOpenFlag()
        {
            try
            {
                bool open = Windows.OfType<Window>().Any(w => w.IsVisible &&
                    (w is FlyoutWindow || w is SettingsWindow || w is PaywallWindow || w is OnboardingWindow ||
                     w is NoticeDialog));
                Volatile.Write(ref _isInteractiveWindowOpen, open ? 1 : 0);
                return open;
            }
            catch
            {
                return true;
            }
        }

        private string DeviceNameFor(string deviceId) =>
            _deviceService.GetActiveDevices(EDataFlow.eRender).Concat(_deviceService.GetActiveDevices(EDataFlow.eCapture))
                .FirstOrDefault(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? "";

        /// <summary>One-time dialogs on the first visible launch: the Pro trial offer, then the volume memory notice.</summary>
        private void ShowFirstRunNotices()
        {
            ShowTrialOfferIfNeeded();
            ShowVolumeMemoryNoticeIfNeeded();
        }

        /// <summary>
        /// Volume memory is on by default, but it never changes a volume before the user has been told about it:
        /// the feature waits for <c>VolumeMemoryNoticeShown</c>, which is set only after this dialog was answered.
        /// Pro users only (the feature is Pro), shown once.
        /// </summary>
        private void ShowVolumeMemoryNoticeIfNeeded()
        {
            try
            {
                var devices = _settingsManager.CurrentSettings.Devices;
                if (_volumeNoticeOpen || (devices.VolumeMemoryNoticeShown && devices.SafeTransitionNoticeShown)) return;
                if (_licenseService == null || !_licenseService.IsPro) return;

                _volumeNoticeOpen = true;
                var answer = AppDialog.Show(new DialogOptions
                {
                    Title = Loc.Get("VolMem_NoticeTitle"),
                    Message = Loc.Get("VolMem_NoticeText"),
                    Buttons = MessageBoxButton.YesNo,
                    Icon = Wpf.Ui.Controls.SymbolRegular.ShieldCheckmark24,
                    PrimaryText = Loc.Get("VolMem_KeepOn"),
                    SecondaryText = Loc.Get("VolMem_TurnOff"),
                });
                // One answer for both volume-safety features; they stay inactive until it was given.
                bool keep = answer != MessageBoxResult.No;
                devices.RememberVolumeOnReconnect = keep;
                devices.SafeTransitionEnabled = keep;
                devices.VolumeMemoryNoticeShown = true;
                devices.SafeTransitionNoticeShown = true;
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[VolumeMemory] Notice failed", ex);
            }
            finally
            {
                _volumeNoticeOpen = false;
            }
        }

        /// <summary>Flip to the previously used playback device (falls back to next device).</summary>
        private void SwapToPreviousOutput()
        {
            var renders = _deviceService.GetActiveDevices(EDataFlow.eRender);
            var current = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);
            string? previousId = _swapHistory.GetPrevious(current?.Id, renders.Select(d => d.Id));
            var target = previousId == null ? null : renders.FirstOrDefault(d => string.Equals(d.Id, previousId, StringComparison.OrdinalIgnoreCase));
            if (target == null)
            {
                CyclePlaybackDevice(); // nothing used before yet: behave like "next device"
            }
            else
            {
                SwitchDeviceManually(target.Id, EDataFlow.eRender);
                _swapHistory.Record(target.Id);
            }
            _reviewService?.RecordAction();
        }

        /// <summary>Mute/unmute the default playback device with OSD.</summary>
        private void ToggleMasterMute()
        {
            var dev = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)
                   ?? _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole);
            if (dev == null) return;
            bool isMuted = _deviceService.ToggleMasterMute(dev.Id);
            int pct = AudioMath.AmplitudeToPercent(dev.MasterVolume);
            _osdService.ShowVolume(dev.DisplayName, pct, isMuted);
            _trayManager?.UpdateDynamicTrayIcon();
            _reviewService?.RecordAction();
        }

        private async Task SafeToggleSelectedMediaAsync()
        {
            try
            {
                if (_nowPlaying != null)
                {
                    await _nowPlaying.TogglePlayPauseAsync();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        /// <summary>Mute/unmute the default microphone with chime and clickable/persistent OSD pill.</summary>
        private void ToggleMicMute()
        {
            bool isMuted = _deviceService.ToggleDefaultMicMute();
            if (isMuted)
                _chimeService?.PlayMicMutedChime();
            else
                _chimeService?.PlayMicUnmutedChime();

            ShowMicMuteOsd(isMuted);
            _trayManager?.UpdateDynamicTrayIcon();
            _reviewService?.RecordAction();
        }

        private void ShowMicMuteOsd(bool isMuted)
        {
            bool suppressed = Settings.Osd.SuppressInFullscreenExclusive && FullscreenDetector.IsExclusiveFullscreen();
            if (suppressed) return;

            Action? unmuteAction = isMuted
                ? () => Dispatcher.BeginInvoke(UnmuteMicFromBanner)
                : null;

            _osdOverlay.ShowMicMute(
                isMuted,
                unmuteAction: unmuteAction,
                persistent: isMuted && Settings.General.PersistentMicMuteBanner);
        }

        private void UnmuteMicFromBanner()
        {
            var mic = _deviceService.GetDefaultDevice(EDataFlow.eCapture);
            if (mic == null || !mic.IsMuted)
            {
                _osdOverlay.ShowMicMute(false);
                return;
            }

            bool isMuted = _deviceService.ToggleDefaultMicMute();
            if (isMuted)
                _chimeService?.PlayMicMutedChime();
            else
                _chimeService?.PlayMicUnmutedChime();

            ShowMicMuteOsd(isMuted);
            _trayManager?.UpdateDynamicTrayIcon();
        }

        /// <summary>v5.0.1 (Pro): Cycle the routed output device of the current foreground application.</summary>
        private void CycleForegroundAppOutput()
        {
            if (_licenseService == null || !_licenseService.IsPro) return;

            try
            {
                string? procName = _foregroundWatcher?.CurrentForegroundProcess;
                if (string.IsNullOrWhiteSpace(procName))
                {
                    nint fgHwnd = Win32Native.GetForegroundWindow();
                    if (fgHwnd != nint.Zero)
                    {
                        Win32Native.GetWindowThreadProcessId(fgHwnd, out uint pid);
                        if (pid != 0)
                        {
                            try
                            {
                                using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
                                procName = proc.ProcessName;
                            }
                            catch (Exception ex)
                            {
                                DiagnosticLogger.Instance.LogSwallowed(ex);
                            }
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(procName)) return;

                string appLabel = System.IO.Path.GetFileNameWithoutExtension(procName);
                if (string.IsNullOrWhiteSpace(appLabel) ||
                    string.Equals(appLabel, "QuickAudioSwitcher", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                var hidden = Settings.Devices.HiddenDeviceIds;
                var renders = _deviceService.GetActiveDevices(EDataFlow.eRender)
                    .Where(d => !d.IsHidden && !hidden.Contains(d.Id))
                    .ToList();

                if (renders.Count < 2)
                {
                    _osdService.ShowInfo(Loc.Get(renders.Count == 0 ? "Island_NoDevice" : "Island_OnlyOneDevice"), Wpf.Ui.Controls.SymbolRegular.Speaker224);
                    return;
                }

                string? currentDeviceId = _routingService.GetProcessRoute(procName)
                    ?? _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id
                    ?? _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole)?.Id;

                var next = DeviceCycler.Next(renders, currentDeviceId);
                if (next == null) return;

                _routingService.RouteProcess(procName, next.Id);
                _osdService.ShowDeviceSwitch($"{appLabel} → {next.DisplayName}", true);
                PlayDeviceSwitchChimeIfEnabled();
                _reviewService?.RecordAction();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[CycleForegroundAppOutput] Failed", ex);
            }
        }

        /// <summary>v5.2.3: Toggle Soft Focus (15% duck for other apps) on the current foreground application.</summary>
        private void ToggleFocusActiveApp()
        {
            if (_appFocusMixer == null) return;

            try
            {
                if (_appFocusMixer.ToggleFocusForForegroundApp(out string? appName, out bool isNowFocused))
                {
                    if (isNowFocused)
                    {
                        _osdService.ShowInfo(
                            Loc.Format("Osd_FocusAppOn", appName ?? string.Empty),
                            Wpf.Ui.Controls.SymbolRegular.Headphones24);
                    }
                    else
                    {
                        _osdService.ShowInfo(
                            Loc.Get("Osd_FocusAppOff"),
                            Wpf.Ui.Controls.SymbolRegular.Speaker224);
                    }
                    _reviewService?.RecordAction();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[ToggleFocusActiveApp] Failed", ex);
            }
        }

        private void PlayDeviceSwitchChimeIfEnabled()
        {
            if (!Settings.General.PlayDeviceSwitchChime) return;
            try
            {
                if (Settings.UiSounds.Enabled)
                    UiSounds.Play(QuickAudioSwitcher.Core.Services.Ui.UiSound.Switched);
                else
                    _chimeService?.PlayDeviceSwitchedChime();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private long _lastRescanTicks;

        /// <summary>Returns the favorite output devices when at least 2 active non-hidden favorites exist; otherwise all non-hidden active output devices.</summary>
        private List<AudioDeviceInfo> GetOutputCyclePool()
        {
            var hidden = Settings.Devices.HiddenDeviceIds;
            var allVisible = _deviceService.GetActiveDevices(EDataFlow.eRender)
                .Where(d => !d.IsHidden && !hidden.Contains(d.Id))
                .ToList();
            var favorites = allVisible
                .Where(d => Settings.Devices.FavoriteRenderDeviceIds.Contains(d.Id, StringComparer.OrdinalIgnoreCase))
                .ToList();
            return favorites.Count >= 2 ? favorites : allVisible;
        }

        /// <summary>The island's quick-switch button &amp; Ctrl+Alt+A (Free): next playback device, favorites first (when there are at least two).</summary>
        private void QuickSwitchOutput()
        {
            var pool = GetOutputCyclePool();
            if (pool.Count < 2)
            {
                _osdService.ShowInfo(Loc.Get(pool.Count == 0 ? "Island_NoDevice" : "Island_OnlyOneDevice"), Wpf.Ui.Controls.SymbolRegular.Speaker224);
                return;
            }

            var current = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)
                       ?? _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole);
            var next = DeviceCycler.Next(pool, current?.Id);
            if (next == null) return;
            try
            {
                SwitchDeviceManually(next.Id, EDataFlow.eRender);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                _osdService.ShowInfo(Loc.Format("Island_SwitchFailed", next.DisplayName), Wpf.Ui.Controls.SymbolRegular.Warning24);   // the old device stays
            }
        }

        private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        {
            _displayChangedDebouncer?.Trigger();
        }

        private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            DiagnosticLogger.Instance.LogInfo($"[Power] {e.Mode}");
            if (e.Mode == Microsoft.Win32.PowerModes.Suspend)
            {
                // H-16b: Release PTT and flush settings before sleep
                try { _pttService?.Stop(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                try { _settingsManager?.SaveSettings(Settings); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
            else if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            {
                RescanDevicesSoon("resume from sleep");
            }
        }

        private void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
        {
            if (e.Reason is Microsoft.Win32.SessionSwitchReason.SessionUnlock or Microsoft.Win32.SessionSwitchReason.RemoteConnect
                or Microsoft.Win32.SessionSwitchReason.ConsoleConnect or Microsoft.Win32.SessionSwitchReason.SessionLogon)
                RescanDevicesSoon("session " + e.Reason);
        }

        /// <summary>
        /// After sleep or a session change Windows needs a moment to bring its audio devices back; wait 2 s, then rescan
        /// devices, rebind hotkeys, restore PTT if enabled, and refresh Bluetooth battery status (H-16b).
        /// </summary>
        private void RescanDevicesSoon(string why)
        {
            long now = Environment.TickCount64;
            long last = System.Threading.Interlocked.Read(ref _lastRescanTicks);
            if (now - last < 4000) return;
            System.Threading.Interlocked.Exchange(ref _lastRescanTicks, now);
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    await System.Threading.Tasks.Task.Delay(2000);
                    DiagnosticLogger.Instance.LogInfo($"[Audio] Recovering audio/hotkeys/BT after {why}");
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        try { _deviceService?.Rescan(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                        try { _inputHook?.HotkeyService.Rebind(Settings.Hotkeys, Settings.Profiles, Settings.AudioScenes, Settings.SoundboardPads); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                        if (PushToTalkService.ResolveMode(Settings.Hotkeys.PushToTalk) != PushToTalkMode.Off)
                        {
                            try { _pttService?.Stop(); _pttService?.Start(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                        }
                    });
                    if (_batteryService != null)
                    {
                        try { await _batteryService.RefreshAllAsync(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    }
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            });
        }

        /// <summary>Make the next favorite (or active non-hidden) playback device the default (or the next profile when there are no output devices).</summary>
        private void CyclePlaybackDevice()
        {
            var pool = GetOutputCyclePool();
            if (pool.Count >= 2)
            {
                var current = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)
                           ?? _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole);
                var next = DeviceCycler.Next(pool, current?.Id);
                if (next != null)
                {
                    SwitchDeviceManually(next.Id, EDataFlow.eRender);
                }
            }
            else if (pool.Count == 1)
            {
                _osdService.ShowDeviceSwitch(pool[0].DisplayName, true);
            }
            else if (_profileManager.Profiles.Count > 0)
            {
                _profileManager.ActivateNextProfile();
            }
        }

        private void SwitchDeviceManually(string deviceId, EDataFlow flow)
        {
            _ = SwitchDeviceManuallyAsync(deviceId, flow);
        }

        private async Task SwitchDeviceManuallyAsync(string deviceId, EDataFlow flow)
        {
            bool playback = flow == EDataFlow.eRender;
            string deviceName = DeviceNameFor(deviceId);
            bool linkCommunications = !playback ||
                (Settings.Devices.KeepCommunicationsLinked && DeviceSwitch.IsCommunicationsLinked(_deviceService, flow));

            DeviceSwitchResult result;
            try
            {
                result = playback
                    ? await DeviceSwitch.SetOutputAsync(_deviceService, deviceId, linkCommunications)
                    : await DeviceSwitch.SetInputAsync(_deviceService, deviceId);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError($"[SwitchDeviceManually] Failed for {deviceId}", ex);
                result = new DeviceSwitchResult(false, null, ex.HResult, false);
            }

            if (!result.Success)
            {
                await Dispatcher.InvokeAsync(() =>
                    _osdOverlay.ShowWarning(Loc.Format("Osd_SwitchFailedFormat", deviceName), $"0x{result.HResult:X8}"));
                return;
            }

            await Dispatcher.InvokeAsync(() =>
            {
                _osdService.ShowDeviceSwitch(deviceName, playback);

                if (playback)
                {
                    PlayDeviceSwitchChimeIfEnabled();
                    RecordSuccessfulOutputSwitch();
                }
            });
        }

        private void RecordSuccessfulOutputSwitch()
        {
            try
            {
                var general = Settings.General;
                general.DeviceSwitchCount++;
                _ = _settingsManager.SaveSettingsAsync(Settings);

                // Prompt 3: strict native Microsoft Store rating request
                if (StoreReviewService.ShouldRequestReview(
                        Settings,
                        isFullscreen: FullscreenDetector.IsExclusiveFullscreen(),
                        isNotchExpanded: false,
                        utcNow: DateTime.UtcNow))
                {
                    _ = _reviewService?.RequestReviewNowAsync();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void MarkSessionCrashedSafe(bool allowDiskWrite = true)
        {
            try
            {
                if (Settings?.General != null)
                {
                    Settings.General.LastSessionCrashed = true;
                    Settings.General.SessionCleanExit = false;
                    if (allowDiskWrite && Dispatcher.CheckAccess())
                    {
                        _ = _settingsManager?.SaveSettingsAsync(Settings);
                    }
                }
            }
            catch
            {
                // Never throw from an unhandled exception handler.
            }
        }

        private void ShowPaywall()
        {
            try
            {
                if (_paywallWindow != null && _paywallWindow.IsLoaded)
                {
                    if (_paywallWindow.WindowState == WindowState.Minimized)
                    {
                        _paywallWindow.WindowState = WindowState.Normal;
                    }
                    _paywallWindow.Activate();
                    return;
                }

                _paywallWindow = new PaywallWindow(_licenseService);
                _paywallWindow.Closed += (_, _) => { _paywallWindow = null; UpdateInteractiveWindowOpenFlag(); _memoryTrimmer?.TrimSoon(); };
                _paywallWindow.Show();
                UpdateInteractiveWindowOpenFlag();
                _paywallWindow.Activate();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("Could not open Paywall", ex);
            }
        }

        public static void PreviewBluetoothConnectPopup()
        {
            if (Current is App app)
            {
                app.PreviewBluetoothConnectPopupInternal();
            }
        }

        private void PreviewBluetoothConnectPopupInternal()
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    _btConnectPopup?.ShowPreview(onSwitchMic: () =>
                    {
                        if (_deviceService == null || _btStereoGuard == null) return null;
                        var btRender = _deviceService.GetActiveDevices(EDataFlow.eRender)
                            .FirstOrDefault(BluetoothStereoGuardService.IsBluetoothRenderDevice);
                        if (btRender == null) return null;
                        var nextMic = _btStereoGuard.CycleFallbackMicForHeadphone(btRender.Id);
                        if (nextMic == null) return null;
                        return _btStereoGuard.BuildConnectionSnapshot(btRender.Id);
                    });
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            });
        }

        public static void ShowSettings(SettingsTab tab = SettingsTab.General)
        {
            if (Current is App app)
            {
                app.ShowSettingsInternal(tab);
            }
        }

        public void ShowSettingsInternal(SettingsTab tab = SettingsTab.General)
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    if (_settingsWindow == null || !_settingsWindow.IsLoaded)
                    {
                        DiagnosticLogger.Instance.LogInfo($"[ShowSettingsInternal] Creating new SettingsWindow for tab={tab}");
                        _settingsWindow = new SettingsWindow(_settingsManager, _deviceService, _profileManager, _ruleEngine!, _licenseService, _inputHook?.HotkeyService);
                        _settingsWindow.AttachSoundLabServices(_soundEnhancer, _btStereoGuard, _micSidetone, _publicSafeMode);
                        _settingsWindow.AttachAudioDoctor(_audioDoctor);
                        _settingsWindow.AttachDualOutput(_dualOutputEngine);
                        _settingsWindow.HideInsteadOfClose = true;
                        _settingsWindow.IsVisibleChanged += (_, _) => UpdateInteractiveWindowOpenFlag();
                        _settingsWindow.ReplayOnboardingRequested += () => ShowOnboarding();
                        _settingsWindow.ReplayTourRequested += StartFlyoutTour;
                        _settingsWindow.Closed += (s, ev) => { _settingsWindow = null; UpdateInteractiveWindowOpenFlag(); _memoryTrimmer?.TrimSoon(); };
                        _settingsWindow.SelectTab(tab);
                        _settingsWindow.Show();
                        UpdateInteractiveWindowOpenFlag();
                        _settingsWindow.BringToFront();
                    }
                    else
                    {
                        DiagnosticLogger.Instance.LogInfo($"[ShowSettingsInternal] Bringing existing SettingsWindow to front for tab={tab}");
                        bool wasHidden = !_settingsWindow.IsVisible;
                        _settingsWindow.SelectTab(tab);
                        if (wasHidden)
                        {
                            _settingsWindow.Opacity = 0;
                            _settingsWindow.Show();
                            UpdateInteractiveWindowOpenFlag();
                            _settingsWindow.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120))
                            {
                                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
                            });
                        }
                        _settingsWindow.BringToFront();
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogError("Could not open Settings", ex);
                    AppDialog.Show(Loc.Format("App_OpenSettingsError", ex.Message), Loc.Get("Common_Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            });
        }

        private void ShowOnboarding(bool isFirstRun = false)
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    if (_onboardingWindow != null && _onboardingWindow.IsLoaded)
                    {
                        if (_onboardingWindow.WindowState == WindowState.Minimized)
                        {
                            _onboardingWindow.WindowState = WindowState.Normal;
                        }
                        _onboardingWindow.Activate();
                        return;
                    }

                    var onboarding = new OnboardingWindow(
                        _settingsManager,
                        startupService: _startupService,
                        licenseService: _licenseService,
                        deviceService: _deviceService);
                    onboarding.DemoFlyoutOsdRequested += () => Dispatcher.BeginInvoke(() =>
                    {
                        _flyout.ShowFlyout();
                        var defOut = _deviceService.GetDefaultDevice(EDataFlow.eRender);
                        _osdService.ShowDeviceSwitch(defOut?.DisplayName ?? "SoundBar", true, defOut?.BatteryLevelPercent);
                    });
                    onboarding.HotkeyChanged += () => Dispatcher.BeginInvoke(() =>
                    {
                        _settingsManager.SaveSettings(Settings);
                        _inputHook?.HotkeyService.Rebind(Settings.Hotkeys);
                    });
                    bool startTourRequested = false;
                    onboarding.StartTourRequested += () => startTourRequested = true;
                    onboarding.Closed += (_, _) =>
                    {
                        _onboardingWindow = null;
                        UpdateInteractiveWindowOpenFlag();
                        if (startTourRequested)
                        {
                            StartFlyoutTour();
                            if (isFirstRun)
                            {
                                ShowFirstRunNotices();
                            }
                        }
                        else if (isFirstRun)
                        {
                            _flyout.ShowFlyout();
                            ShowFirstRunNotices();
                        }
                        _memoryTrimmer?.TrimSoon();
                    };
                    _onboardingWindow = onboarding;
                    onboarding.Show();
                    UpdateInteractiveWindowOpenFlag();
                    onboarding.Activate();
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogError("Could not open OnboardingWindow", ex);
                }
            });
        }

        private void StartFlyoutTour()
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    _flyout.ShowFlyout();
                    _flyout.StartInteractiveTour();
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogError("Could not start Flyout Tour", ex);
                }
            });
        }

        private void SyncConfiguredGameProcesses()
        {
            if (_gameModeDetector == null || Settings?.AutoSwitchRules == null) return;
            var configuredGames = Settings.AutoSwitchRules
                .Where(r => r != null && r.IsGameMode && r.Triggers?.ProcessNames != null)
                .SelectMany(r => r.Triggers.ProcessNames);
            _gameModeDetector.SetConfiguredGames(configuredGames);
        }

        private float GetActiveMediaPeakValue()
        {
            try
            {
                if (_sessionService == null) return 0f;
                float maxPeak = 0f;
                foreach (var s in _sessionService.GetActiveSessions())
                {
                    if (s.PeakValue > maxPeak) maxPeak = s.PeakValue;
                }
                return maxPeak;
            }
            catch
            {
                return 0f;
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        private static int GetMonitorCount()
        {
            try { return Math.Max(1, GetSystemMetrics(80)); } // SM_CMONITORS = 80
            catch { return 1; }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            DiagnosticLogger.Instance.LogInfo($"SoundBar shutdown requested (exit code {e.ApplicationExitCode}).");
            try { UiSounds.Shutdown(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            // H-16b Ordered shutdown:
            // 1. Stop hooks & hotkeys first so no new user triggers arrive mid-teardown
            if (_hotkeyRecordingHandler != null)
            {
                Views.Controls.HotKeyRecorderControl.AnyRecordingStateChanged -= _hotkeyRecordingHandler;
                _hotkeyRecordingHandler = null;
            }
            try { _inputHook?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _pttService?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _keyboardHookService?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _settingsRebindDebouncer?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _displayChangedDebouncer?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;

            // 2. Close & dispose UI windows cleanly (ForceClose skips unsaved-changes modal)
            try { _settingsWindow?.ForceClose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _settingsWindow = null;
            try { _onboardingWindow?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _onboardingWindow = null;
            try { _paywallWindow?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _paywallWindow = null;
            try { _flyout?.Dispose(); _flyout?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _floatingLyricsPill?.Dispose(); _floatingLyricsPill?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _floatingLyricsPill = null;
            try { _miniNowPlayingPill?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _miniNowPlayingPill = null;
            try { _edgeVisualizer?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _edgeVisualizer = null;
            if (_nowPlaying != null)
            {
                _nowPlaying.Changed -= OnNowPlayingChangedForDeskVisuals;
            }
            try { _btConnectPopup?.Dispose(); _btConnectPopup?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _btConnectPopup = null;
            try { _osdOverlay?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            // 3. Flush settings with clean-exit flag (preserve SessionCleanExit=false on CrashGuard exit)
            try
            {
                if (Settings?.General != null && e.ApplicationExitCode == 0)
                {
                    Settings.General.SessionCleanExit = true;
                    _settingsManager?.SaveSettings(Settings);
                }
            }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            // 4. Stop background servers, timers & audio feature services
            try { _ipcServer?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _ipcServer = null;
            try { _nightModeTimer?.Stop(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _nightModeTimer = null;

            UpdateFlyoutEndpointPeakMonitoring(false);
            try { _ambientSoundscape?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _ambientSoundscape = null;
            try { _dualOutputEngine?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _dualOutputEngine = null;
            try { _hearingSafety?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _hearingSafety = null;
            try { _soundboard?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _soundboard = null;
            _batteryServiceProxy?.Detach();
            _batteryServiceProxy = null;

            try { _workspaceStateStore?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _workspaceStateStore = null;
            try { _syncedLyrics?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _syncedLyrics = null;
            try { _micSidetone?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _micSidetone = null;
            try { _soundEnhancer?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _soundEnhancer = null;
            try { _btStereoGuard?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _btStereoGuard = null;
            try { _publicSafeMode?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _publicSafeMode = null;
            _presentationPrivacy = null;
            try { _meetingMode?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _meetingMode = null;
            try { _callDetector?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _callDetector = null;
            try { _callAutopilot?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _callAutopilot = null;
            try { _btBatteryGuard?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _btBatteryGuard = null;
            try { _appFocusMixer?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _appFocusMixer = null;
            _sessionLedger = null;
            try { _sessionLockWatcher?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _chimeService?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _chatMixEngine?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _chatMixEngine = null;
            try { _duckingLifecycle?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _memoryTrimmer?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _smartDuckingEngine?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _ruleEngine?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _foregroundWatcher?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _microphoneWatcher?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _trayManager?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _batteryService?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _connectAutoSwitcher?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _mediaPause?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _safeVolumeService?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _volumeMemory?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _volumeLimiter?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _devicePin?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _safeTransition?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _micPin?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _nowPlaying?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            // 5. Release Core Audio COM services
            try { _sessionService?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _routingService?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _deviceService?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            // 6. Stop wakeup listener thread & release single-instance mutex
            try { _cts?.Cancel(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _wakeupEvent?.Set(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _wakeupThread?.Join(500); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _wakeupEvent?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            SingleInstanceBootstrap.ReleaseSingleInstanceMutex();

            base.OnExit(e);
        }

        private static bool IsOnlyCancellationException(Exception? ex)
        {
            if (ex == null) return false;
            if (ex is OperationCanceledException) return true;
            if (ex is AggregateException agg)
            {
                var flattened = agg.Flatten().InnerExceptions;
                return flattened.Count > 0 && flattened.All(e => e is OperationCanceledException);
            }
            return false;
        }

        private void SyncDeskVisualsState()
        {
            try
            {
                var desk = Settings?.DeskVisuals;
                bool hasPro = _licenseService?.HasFeatureAccess(ProFeature.DeskVisuals) == true;
                bool wantMiniPill = hasPro && desk?.EnableMiniNowPlayingPill == true;
                bool wantEdgeVis = hasPro && desk?.EnableEdgeVisualizer == true;

                if (wantMiniPill)
                {
                    if (_miniNowPlayingPill == null)
                    {
                        _miniNowPlayingPill = new MiniNowPlayingPillWindow(
                            settings: Settings,
                            nowPlayingService: _nowPlaying,
                            onPositionSaved: (left, top) =>
                            {
                                if (Settings?.DeskVisuals != null)
                                {
                                    Settings.DeskVisuals.MiniPillLeft = left;
                                    Settings.DeskVisuals.MiniPillTop = top;
                                    _ = _settingsManager.SaveSettingsAsync(Settings);
                                }
                            });
                        if (_presentationPrivacy?.IsActive == true)
                            _miniNowPlayingPill.SetPresentationPrivacyActive(true);
                        if (_isInGameMode)
                            _miniNowPlayingPill.SetGameModeSuspended(true);
                    }
                    _miniNowPlayingPill.SetEnabled(true);
                }
                else
                {
                    _miniNowPlayingPill?.SetEnabled(false);
                }

                if (wantEdgeVis)
                {
                    if (_edgeVisualizer == null)
                    {
                        _edgeVisualizer = new EdgeVisualizerWindow(
                            settings: Settings,
                            peakValueProvider: GetActiveMediaPeakValue);
                        if (_presentationPrivacy?.IsActive == true)
                            _edgeVisualizer.SetPresentationPrivacyActive(true);
                        if (_isInGameMode)
                            _edgeVisualizer.SetGameModeSuspended(true);
                        UpdateEdgeVisualizerAccentAndPeak();
                    }
                    _edgeVisualizer.SetPosition(desk?.EdgeVisualizerPosition ?? "Bottom");
                    _edgeVisualizer.SetEnabled(true);
                }
                else
                {
                    _edgeVisualizer?.SetEnabled(false);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnNowPlayingChangedForDeskVisuals(object? sender, EventArgs e)
        {
            if (_edgeVisualizer == null || !_edgeVisualizer.IsVisualizerEnabled) return;
            Dispatcher.BeginInvoke(UpdateEdgeVisualizerAccentAndPeak);
        }

        private void UpdateEdgeVisualizerAccentAndPeak()
        {
            if (_edgeVisualizer == null || !_edgeVisualizer.IsVisualizerEnabled) return;
            var info = _nowPlaying?.Current;
            if (_presentationPrivacy?.IsActive == true || info?.Art == null || info.Art.Length == 0)
            {
                if (_lastDeskVisualsArtRef != null)
                {
                    _lastDeskVisualsArtRef = null;
                    _edgeVisualizer.SetAccentColor(AlbumArtColorExtractor.GetFallbackAccent(ThemeManager.IsDarkTheme));
                }
            }
            else if (!ReferenceEquals(_lastDeskVisualsArtRef, info.Art))
            {
                _lastDeskVisualsArtRef = info.Art;
                _edgeVisualizer.SetAccentColor(AlbumArtColorExtractor.ExtractDominantColor(info.Art, ThemeManager.IsDarkTheme));
            }

            if (info?.IsPlaying == true)
            {
                _edgeVisualizer.UpdatePeakLevel(GetActiveMediaPeakValue());
            }
        }

        private void SyncNightModeTimerState()
        {
            if (_nightModeTimer == null) return;
            bool shouldRun = Settings?.General?.NightMode?.Enabled == true;
            if (shouldRun && !_nightModeTimer.IsEnabled)
                _nightModeTimer.Start();
            else if (!shouldRun && _nightModeTimer.IsEnabled)
                _nightModeTimer.Stop();
        }

        private bool ShouldRunSyncedLyrics()
        {
            if (Settings?.SoundLab?.ShowSyncedLyrics != true) return false;
            return (_flyout?.IsVisible == true) || Settings.SoundLab.FloatingLyricsPillEnabled;
        }

        private void SyncPublicSafeModeState()
        {
            if (_publicSafeMode == null) return;
            if (Settings?.SoundLab?.PublicSafeModeEnabled == true)
            {
                _ = Task.Run(() =>
                {
                    try { _publicSafeMode?.Start(); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                });
            }
            else
            {
                try { _publicSafeMode.Stop(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
        }

        private void UpdateFlyoutEndpointPeakMonitoring(bool visible)
        {
            if (_deviceService == null) return;
            try
            {
                if (visible)
                {
                    string? newRender = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id;
                    string? newCapture = _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)?.Id
                                      ?? _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole)?.Id;

                    if (!string.Equals(_peakMonitoredRenderId, newRender, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrEmpty(_peakMonitoredRenderId))
                            _deviceService.StopEndpointPeakMonitoring(_peakMonitoredRenderId);
                        _peakMonitoredRenderId = newRender;
                        if (!string.IsNullOrEmpty(_peakMonitoredRenderId))
                            _deviceService.StartEndpointPeakMonitoring(_peakMonitoredRenderId);
                    }

                    if (!string.Equals(_peakMonitoredCaptureId, newCapture, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrEmpty(_peakMonitoredCaptureId))
                            _deviceService.StopEndpointPeakMonitoring(_peakMonitoredCaptureId);
                        _peakMonitoredCaptureId = newCapture;
                        if (!string.IsNullOrEmpty(_peakMonitoredCaptureId))
                            _deviceService.StartEndpointPeakMonitoring(_peakMonitoredCaptureId);
                    }
                }
                else
                {
                    if (!string.IsNullOrEmpty(_peakMonitoredRenderId))
                    {
                        _deviceService.StopEndpointPeakMonitoring(_peakMonitoredRenderId);
                        _peakMonitoredRenderId = null;
                    }
                    if (!string.IsNullOrEmpty(_peakMonitoredCaptureId))
                    {
                        _deviceService.StopEndpointPeakMonitoring(_peakMonitoredCaptureId);
                        _peakMonitoredCaptureId = null;
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private bool IsMeetingModeManagingCalls()
        {
            var mm = _settingsManager?.CurrentSettings.MeetingMode;
            return mm != null && mm.Enabled && ProFeatureGating.HasAccess(_licenseService, ProFeature.CallAutoDucking);
        }

        private void ReconcileCallAutomationServices()
        {
            lock (_callAutomationSync)
            {
                if (_settingsManager == null) return;

                if (IsMeetingModeManagingCalls())
                {
                    // Stop & dispose legacy standalone CallAutopilot and unconditional SmartDucking polling
                    // so MeetingModeService is the single owner (zero fights, 0% idle peak polling).
                    if (_callAutopilot != null)
                    {
                        try { _callAutopilot.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                        _callAutopilot = null;
                    }
                    if (_duckingLifecycle != null)
                    {
                        try { _duckingLifecycle.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                        _duckingLifecycle = null;
                    }
                    try { _smartDuckingEngine?.Stop(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

                    _callDetector?.Start();
                    _meetingMode?.Start();
                }
                else
                {
                    try { _meetingMode?.Stop(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    try { _callDetector?.Stop(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

                    if (_callAutopilot == null && _microphoneWatcher != null)
                    {
                        _callAutopilot = new CallAutopilotService(
                            micWatcher: _microphoneWatcher,
                            settingsManager: _settingsManager,
                            isMediaPlaying: () => _nowPlaying?.Current?.IsPlaying == true,
                            pauseMediaAsync: () => _nowPlaying?.PauseAllAsync() ?? Task.CompletedTask,
                            resumeMediaAsync: () => _nowPlaying != null && _nowPlaying.Current?.IsPlaying != true
                                ? _nowPlaying.TogglePlayPauseAsync()
                                : Task.CompletedTask,
                            licenseService: _licenseService,
                            ledger: _sessionLedger);
                        _callAutopilot.PausedForCall += (_, _) => Dispatcher.BeginInvoke(() =>
                            _osdService.ShowInfo(Loc.Get("Island_CallAutopilotPaused"), Wpf.Ui.Controls.SymbolRegular.Pause24));
                    }

                    if (_duckingLifecycle == null && _smartDuckingEngine != null)
                    {
                        _duckingLifecycle = new DuckingLifecycle(_smartDuckingEngine, _settingsManager, _licenseService);
                        _duckingLifecycle.Start();
                    }
                }
            }
        }

        private sealed class BatteryServiceProxy : IBluetoothBatteryService
        {
            private IBluetoothBatteryService? _inner;
            public event EventHandler<(string DeviceName, int BatteryLevel)>? BatteryLevelChanged;

            public void Attach(IBluetoothBatteryService inner)
            {
                _inner = inner;
                _inner.BatteryLevelChanged += OnInnerBatteryLevelChanged;
            }

            public void Detach()
            {
                if (_inner != null)
                {
                    _inner.BatteryLevelChanged -= OnInnerBatteryLevelChanged;
                    _inner = null;
                }
            }

            private void OnInnerBatteryLevelChanged(object? sender, (string DeviceName, int BatteryLevel) e)
                => BatteryLevelChanged?.Invoke(sender, e);

            public int? GetCachedBatteryLevel(string deviceName) => _inner?.GetCachedBatteryLevel(deviceName);
            public Task<int?> RefreshBatteryLevelAsync(string deviceName) => _inner?.RefreshBatteryLevelAsync(deviceName) ?? Task.FromResult<int?>(null);
            public Task RefreshAllAsync() => _inner?.RefreshAllAsync() ?? Task.CompletedTask;
            public void StartMonitoring(TimeSpan interval) => _inner?.StartMonitoring(interval);
            public void StopMonitoring() => _inner?.StopMonitoring();
            public void Dispose() => Detach();
        }
    }
}
