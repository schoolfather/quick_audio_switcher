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
        private BluetoothConnectPopupWindow? _btConnectPopup;
        private AmbientSoundscapeService? _ambientSoundscape;
        private HearingSafetyService? _hearingSafety;
        private AudioDoctorService? _audioDoctor;
        private DualOutputEngine? _dualOutputEngine;
        private Core.Services.Dsp.SoundBarDspEngine? _dspEngine;
        private Core.Services.Dsp.EqualizerApoBridge? _equalizerApoBridge;
        private MouseConfigService? _mouseConfig;
        private MouseSystemSnapshot? _baselineMouseSnapshot;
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
        public Core.Services.Dsp.SoundBarDspEngine? DspEngine => _dspEngine;
        public IPushToTalkService? PushToTalk => _pttService;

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
                // 1. Initialize configuration & Store license service (IAP)
                _settingsManager = new SettingsManager(Environment.GetEnvironmentVariable("QAS_TEST_CONFIG_DIRECTORY"));
                Settings = _settingsManager.CurrentSettings;
                UiSounds.Initialize(() => _settingsManager?.CurrentSettings);
                SettingsMigrator.Migrate(Settings);

                // Prompt 3 & 5: track distinct usage days and detect unclean exit (crash) from the previous session
                Settings.General.DistinctUsageDays ??= [];
                string todayUtc = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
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
                    });
                };

                // 3. Initialize macOS-style Pill OSD and Now Playing service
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

                _dspEngine = new Core.Services.Dsp.SoundBarDspEngine();
                _dspEngine.ApplySettings(Settings.Dsp);
                _equalizerApoBridge = new Core.Services.Dsp.EqualizerApoBridge();
                _mouseConfig = new MouseConfigService();

                _micSidetone = new MicSidetoneService(_settingsManager)
                {
                    DspEngine = _dspEngine
                };

                _publicSafeMode = new PublicSafeModeService(
                    _deviceService,
                    _settingsManager,
                    pauseMedia: () => _ = _nowPlaying?.PauseAllAsync());
                _publicSafeMode.PublicSafeTriggered += (_, ev) => Dispatcher.BeginInvoke(() =>
                    _osdService.ShowInfo(Loc.Format("Osd_PublicSafeTriggered", ev.Reason), Wpf.Ui.Controls.SymbolRegular.ShieldLock24));
                SyncPublicSafeModeState();

                _flyout = new FlyoutWindow(_deviceService, _sessionService, _routingService, _licenseService, Settings, _spatialAudioService, _chatMixEngine);
                _flyout.AttachNowPlaying(_nowPlaying);
                _flyout.AttachProfileManager(_profileManager);
                _flyout.AttachSoundLabServices(_soundEnhancer, _btStereoGuard, _publicSafeMode);
                _flyout.RateOnStoreRequested += (_, _) => _reviewService?.OpenStoreReviewPage();
                _flyout.TourPreviewBluetoothRequested += PreviewBluetoothConnectPopupInternal;
                if (_presentationPrivacy?.IsActive == true)
                {
                    _flyout.SetPresentationPrivacyActive(true);
                }

                // Ambient Soundscape, Hearing Safety, Audio Doctor & Dual Output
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

                _dualOutputEngine = new DualOutputEngine
                {
                    DspEngine = _dspEngine
                };
                _dualOutputEngine.Stopped += (_, ev) =>
                {
                    if (ev.DeviceInvalidated)
                    {
                        Dispatcher.BeginInvoke(() =>
                            _osdService.ShowInfo(Loc.Get("Osd_DualOutputDisconnected"), Wpf.Ui.Controls.SymbolRegular.PlugDisconnected24));
                    }
                };

                _flyout.AttachFocusServices(_ambientSoundscape, _hearingSafety);
                _flyout.AttachAudioDoctor(_audioDoctor);
                _flyout.AttachDualOutput(_dualOutputEngine);
                _flyout.AttachDspEngine(_dspEngine);
                _flyout.AttachAppFocusMixer(_appFocusMixer);

                // The app lives hidden in the tray: when none of its windows has been in use for 20s, engage EcoQoS & trim RAM.
                _memoryTrimmer = new MemoryTrimmer(isBusy: IsUserUsingAWindow);
                _flyout.IsVisibleChanged += (_, ev) =>
                {
                    bool visible = ev.NewValue is true;
                    UpdateFlyoutEndpointPeakMonitoring(visible);
                    UpdateInteractiveWindowOpenFlag();
                    if (!visible) _memoryTrimmer?.TrimSoon();
                };
                _memoryTrimmer.TrimSoon();

                // 4. Initialize system tray icon & menu
                _flyout.ViewModel.ManualDeviceSwitch = SwitchDeviceManually;
                _flyout.ViewModel.SaveSettingsCallback = () => _settingsManager.SaveSettings(Settings);
                _trayManager = new TrayManager(_flyout, _deviceService, _osdService, Settings, _profileManager, _licenseService)
                {
                    ManualDeviceSwitch = SwitchDeviceManually,
                    ToggleMicMuteHandler = ToggleMicMute
                };
                _trayManager.UpgradeProRequested += (_, _) => Dispatcher.BeginInvoke(ShowPaywall);
                _trayManager.HotkeyConflictClicked += () => Dispatcher.BeginInvoke(() => ShowSettings(SettingsTab.Hotkeys));

                // Listen for profile changes to show OSD feedback
                _profileManager.ActiveProfileChanged += (s, activeProfile) =>
                {
                    if (activeProfile != null)
                    {
                        Dispatcher.BeginInvoke(() => _osdService.ShowProfileSwitch(activeProfile));
                        _reviewService?.RecordAction();
                    }
                };

                // 5. Initialize Auto-Switch Rule Engine & background watchers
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

                _ruleEngine.ActiveRuleChanged += OnActiveRuleChangedForGamerDsp;
                _ruleEngine.Start();

                _workspaceStateStore = new AudioWorkspaceStateStore(
                    _deviceService,
                    _sessionService,
                    _profileManager,
                    _chatMixEngine,
                    _microphoneWatcher);

                // 5.1 Initialize Audio Chimes, PTT & Session Lock Watcher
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

                // 5.3 Initialize Smart Real-Time Audio Ducking Engine (Milestone 3)
                _smartDuckingEngine = new SmartDuckingEngine(_sessionService, _settingsManager, licenseService: _licenseService, microphoneWatcher: _microphoneWatcher);
                // Reconcile Meeting Mode vs legacy CallAutopilot & unconditional SmartDucking polling so they never fight or waste CPU.
                ReconcileCallAutomationServices();
                _licenseService.LicenseChanged += (_, _) => ReconcileCallAutomationServices();

                // 6. Initialize input hook & global hotkeys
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
                    _inputHook?.HotkeyService.Rebind(current.Hotkeys, current.Profiles);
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
                _inputHook.HotkeyService.DeviceHotkeyTriggered += (_, deviceId) =>
                    Dispatcher.BeginInvoke(() => SwitchDeviceManually(deviceId, EDataFlow.eRender));

                // Wire hotkey events (non-blocking BeginInvoke to prevent AppHangB1)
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
                        // Adjust per-app volume for the currently active foreground app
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

                // Start input hooks
                _inputHook.Initialize();

                // Listen for wakeup signals from secondary launches (H-5: _wakeupEvent created right after mutex)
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

                // 7. Initialize IPC command handler & named-pipe server (dispatch callbacks via BeginInvoke)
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

                // 9. If the primary instance was launched with CLI arguments, execute them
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

                // 10. Start timer monitoring and applying Night Mode safely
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
                     w is NoticeDialog))
                    || (_dualOutputEngine?.IsRunning == true)
                    || (_micSidetone?.IsEnabled == true)
                    || (_ambientSoundscape?.IsEnabled == true);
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

    }
}
