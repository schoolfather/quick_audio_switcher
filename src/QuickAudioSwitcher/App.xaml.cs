using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using QuickAudioSwitcher.Core;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Network;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.ViewModels;
using QuickAudioSwitcher.Views;
using System.Threading.Tasks;
using System.Windows.Interop;

namespace QuickAudioSwitcher
{
    public partial class App : Application
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);
        private const int ATTACH_PARENT_PROCESS = -1;
        private static string GetUserScopedWakeupEventName() => $"Local\\QuickAudioSwitcher_ShowFlyout_{Environment.UserName}";

        private static Mutex? _singleInstanceMutex;
        private static bool _ownsMutex;
        private static EventWaitHandle? _wakeupEvent;
        private static CancellationTokenSource? _cts;
        private static Thread? _wakeupThread;

        private NamedPipeIpcServer? _ipcServer;
        private IpcCommandHandler? _ipcCommandHandler;
        private UriSchemeRegistrar? _uriSchemeRegistrar;
        private LocalApiServer? _localApiServer;
        private string? _localApiLastError;
        private readonly object _localApiLock = new();
        private readonly SemaphoreSlim _localApiGate = new(1, 1);
        public static event Action? LocalApiStateChanged;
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
        private MicStatusPillViewModel? _micPillViewModel;
        private MicStatusPillWindow? _micPillWindow;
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
        private MicLevelLock? _micLock;
        private VolumeMemory? _volumeMemory;
        private DefaultDevicePin? _devicePin;
        private SafeTransition? _safeTransition;
        private SleepTimerService? _sleepTimer;
        private DefaultDevicePin? _micPin;
        private DeviceVolumeLimiter? _volumeLimiter;
        private bool _volumeNoticeOpen;
        private INowPlayingService? _nowPlaying;
        private DynamicIslandWindow? _island;
        private ProSurfacesManager? _proSurfaces;
        private PaywallWindow? _paywallWindow;
        private OnboardingWindow? _onboardingWindow;
        private FocusModeController? _focusMode;
        private CallAutopilotService? _callAutopilot;
        private SoloFocusService? _soloFocus;
        private BluetoothBatteryGuard? _btBatteryGuard;
        private readonly ForegroundWindowResolver _foregroundResolver = new();
        private bool _crashNoticeShown;
        private ChatMixEngine? _chatMixEngine;
        public IChatMixEngine? ChatMixEngine => _chatMixEngine;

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

            // H-5: Non-initially-owned mutex + WaitOne(0, false) + user-scoped wakeup event
            string mutexName = IpcConstants.GetUserScopedMutexName();
            bool isOnlyInstance;

            try
            {
                _singleInstanceMutex = new Mutex(false, mutexName);
                try
                {
                    isOnlyInstance = _singleInstanceMutex.WaitOne(0, false);
                }
                catch (AbandonedMutexException)
                {
                    isOnlyInstance = true;
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Startup] Single-instance mutex check failed", ex);
                isOnlyInstance = true;
            }

            _ownsMutex = isOnlyInstance;

            if (!isOnlyInstance)
            {
                // Secondary instance fast-path exit (<150 ms turnaround, zero WPF UI loaded)
                ExecuteSecondaryInstanceFastPath(e);
                Environment.Exit(Environment.ExitCode);
                return;
            }

            // Create user-scoped wakeup event immediately after acquiring mutex so rapid second launches never miss it
            _wakeupEvent = new EventWaitHandle(false, EventResetMode.AutoReset, GetUserScopedWakeupEventName());

            AttachConsole(ATTACH_PARENT_PROCESS);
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
            DiagnosticLogger.Instance.LogInfo("Quick Audio Switcher started.");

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
                DiagnosticLogger.Instance.LogError("TaskScheduler.UnobservedTaskException caught by CrashGuard", args.Exception);
                MarkSessionCrashedSafe(allowDiskWrite: false);
                args.SetObserved();
            };

            try
            {
                // 1. Khởi tạo cấu hình & Dịch vụ Bản quyền (IAP)
                _settingsManager = new SettingsManager(Environment.GetEnvironmentVariable("QAS_TEST_CONFIG_DIRECTORY"));
                Settings = _settingsManager.CurrentSettings;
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
                    DiagnosticLogger.Instance.LogInfo($"[License] Unpackaged run, mock license: {(devPro ? "Pro (QAS_DEV_LICENSE)" : "Free")}");
                }
                _ = _licenseService.InitializeAsync();
                _reviewService = new StoreReviewService(_settingsManager);
                _batteryService = new BluetoothBatteryService();
                _batteryService.StartMonitoring(TimeSpan.FromSeconds(30));
                _spatialAudioService = new SpatialAudioService();

                // 2. Khởi tạo dịch vụ Core Audio & Routing
                _deviceService = new AudioDeviceService(_settingsManager, batteryService: _batteryService);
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

                // 3. Khởi tạo giao diện OSD và Flyout
                _osdOverlay = new OsdOverlayWindow(Settings);
                _nowPlaying = new NowPlayingService();
                _island = new DynamicIslandWindow(Settings, _licenseService, _nowPlaying);
                _osdService = new OsdNotificationService(
                    _osdOverlay,
                    _island,
                    isSuppressed: () => (_island?.IsAudioDndActive == true) ||
                                        (Settings.Osd.SuppressInFullscreenExclusive && FullscreenDetector.IsExclusiveFullscreen()),
                    tryShowSideEdgeVolume: () =>
                    {
                        if (_proSurfaces?.IsSideEdgeNotchActive == true)
                        {
                            _proSurfaces.PopSideEdgeVolume();
                            return true;
                        }
                        return false;
                    });
                _island.AttachDeviceService(_deviceService);
                _island.AttachProAudioServices(_routingService, _spatialAudioService, _profileManager);
                _island.AccentColorChanged += color => Dispatcher.BeginInvoke(() => _proSurfaces?.ApplyAccentColor(color));
                _island.UseDeviceRequested += (id, flow) => Dispatcher.BeginInvoke(() =>
                {
                    SwitchDeviceManually(id, flow);
                });
                _island.QuickSwitchRequested += () => Dispatcher.BeginInvoke(QuickSwitchOutput);
                _island.OpenSettingsRequested += () => Dispatcher.BeginInvoke(() => ShowSettings(SettingsTab.General));
                _island.ToggleFlyoutRequested += () => Dispatcher.BeginInvoke(() => _flyout?.ToggleVisibility());
                _island.OpenPaywallRequested += () => Dispatcher.BeginInvoke(ShowPaywall);
                _island.PreviewProSurfacesRequested += () => Dispatcher.BeginInvoke(() => _proSurfaces?.StartLivePreview(TimeSpan.FromSeconds(10)));
                _island.SettingsEdited += () => _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
                Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
                Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
                _displayChangedDebouncer = new TrailingDebouncer(() =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        _flyout?.Reanchor();
                        _island?.Reanchor();
                        _osdOverlay?.Reanchor();
                    });
                }, quietPeriodMs: 300, maxLatencyMs: 600);
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
                _ = _nowPlaying.StartAsync();
                // The island follows the settings toggle and the licence (trial ending turns it back into the classic OSD).
                _settingsManager.SettingsChanged += (_, _) => Dispatcher.BeginInvoke(() => { _island?.Refresh(); _proSurfaces?.Refresh(); _micPillWindow?.RefreshLayoutFromSettings(); _ = SyncLocalApiServerAsync(); });
                _licenseService.LicenseChanged += (_, _) => Dispatcher.BeginInvoke(() => { _island?.Refresh(); _proSurfaces?.Refresh(); _micPillWindow?.RefreshLayoutFromSettings(); _ = SyncLocalApiServerAsync(); });

                // Pro: pause the music when the output in use disappears (headphones unplugged / Bluetooth off)
                _mediaPause = new MediaPauseOnDisconnect(_deviceService, _settingsManager,
                    pauseMedia: () => _ = _nowPlaying.PauseAllAsync(), _licenseService,
                    dispatch: action => Dispatcher.BeginInvoke(action));
                _mediaPause.Paused += (_, _) => Dispatcher.BeginInvoke(() =>
                    _osdService.ShowInfo(Loc.Get("Osd_MediaPaused"), Wpf.Ui.Controls.SymbolRegular.Pause24));
                _mediaPause.Start();

                // Pro: keep the default microphone at the chosen input level
                _micLock = new MicLevelLock(_deviceService, _settingsManager, _licenseService);
                _micLock.Start();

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

                // Pro: sleep timer fades the output out, pauses the media and puts the volume back
                _sleepTimer = new SleepTimerService(_deviceService, () => _nowPlaying?.PauseAllAsync() ?? System.Threading.Tasks.Task.CompletedTask, _licenseService);
                _sleepTimer.StateChanged += (_, st) => Dispatcher.BeginInvoke(() =>
                {
                    if (st == SleepTimerState.Fading)
                        _osdService.ShowInfo(Loc.Get("Sleep_Fading"), Wpf.Ui.Controls.SymbolRegular.WeatherMoon24);
                });
                _sleepTimer.Finished += (_, _) => Dispatcher.BeginInvoke(() =>
                    _osdService.ShowInfo(Loc.Get("Sleep_Done"), Wpf.Ui.Controls.SymbolRegular.WeatherMoon24));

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

                _flyout = new FlyoutWindow(_deviceService, _sessionService, _routingService, _licenseService, Settings, _spatialAudioService, _chatMixEngine);

                // The app lives hidden in the tray: when none of its windows has been in use for a minute, hand back unused memory.
                _memoryTrimmer = new MemoryTrimmer(isBusy: IsUserUsingAWindow);
                _flyout.IsVisibleChanged += (_, ev) => { if (ev.NewValue is false) _memoryTrimmer?.TrimSoon(); };
                _memoryTrimmer.TrimSoon();

                // 4. Khởi tạo Khay hệ thống
                _flyout.ViewModel.ManualDeviceSwitch = SwitchDeviceManually;
                _trayManager = new TrayManager(_flyout, _deviceService, _osdService, Settings, _profileManager)
                {
                    ManualDeviceSwitch = SwitchDeviceManually
                };
                _trayManager.IsSleepTimerActive = () => _sleepTimer?.IsActive == true;
                _trayManager.SleepTimerRequested += (_, req) => Dispatcher.BeginInvoke(() => HandleSleepRequest(req.Minutes, req.EndOfTrack));
                _trayManager.OverlaysSettingsChanged += (_, _) => Dispatcher.BeginInvoke(() =>
                {
                    _settingsManager.SaveSettings(Settings);
                    _island?.Refresh();
                    _proSurfaces?.Refresh();
                });
                _trayManager.UnlockStreamerHudRequested += (_, _) => Dispatcher.BeginInvoke(() =>
                {
                    _proSurfaces?.UnlockStreamerHudClickThrough();
                    _settingsManager.SaveSettings(Settings);
                });
                _trayManager.ReplayOnboardingRequested += (_, _) => ShowOnboarding();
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
                _microphoneWatcher.Start();
                _island?.AttachMicrophoneWatcher(_microphoneWatcher);

                // v3.4.0.1 Pro Audio Automation: Call Autopilot, Solo Focus, Bluetooth Battery Guard
                _callAutopilot = new CallAutopilotService(
                    micWatcher: _microphoneWatcher,
                    settingsManager: _settingsManager,
                    isMediaPlaying: () => _nowPlaying?.Current?.IsPlaying == true,
                    pauseMediaAsync: () => _nowPlaying?.PauseAllAsync() ?? System.Threading.Tasks.Task.CompletedTask,
                    resumeMediaAsync: () => _nowPlaying != null && _nowPlaying.Current?.IsPlaying != true
                        ? _nowPlaying.TogglePlayPauseAsync()
                        : System.Threading.Tasks.Task.CompletedTask,
                    licenseService: _licenseService);
                _callAutopilot.PausedForCall += (_, _) => Dispatcher.BeginInvoke(() =>
                    _osdService.ShowInfo(Loc.Get("Island_CallAutopilotPaused"), Wpf.Ui.Controls.SymbolRegular.Pause24));

                _soloFocus = new SoloFocusService(_sessionService, _licenseService);

                _btBatteryGuard = new BluetoothBatteryGuard(_deviceService, _settingsManager, _licenseService);
                _btBatteryGuard.LowBatteryDetected += (_, ev) => Dispatcher.BeginInvoke(() =>
                    _island?.ShowLowBatteryAlert(ev.Device, ev.FallbackSpeaker));

                _island?.AttachV3401ProServices(_soloFocus, _callAutopilot, GetForegroundProcessName);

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
                    routingService: _routingService);

                _ruleEngine.Start();

                // 5.1 Khởi tạo Audio Chimes, PTT & Session Lock Watcher (Milestone 2)
                _chimeService = new AudioChimeService(_settingsManager);
                _keyboardHookService = new KeyboardHookService();
                _pttService = new PushToTalkService(_deviceService, _keyboardHookService, Settings.Hotkeys.PushToTalk, _chimeService);
                if (Settings.Hotkeys.PushToTalk.Enabled)
                {
                    _pttService.Start();
                }

                _sessionLockWatcher = new SessionLockWatcher(_deviceService, _settingsManager, _pttService);
                _sessionLockWatcher.Start();

                // 5.2 Khởi tạo Mic Status Pill Widget (Milestone 2)
                _micPillViewModel = new MicStatusPillViewModel(_deviceService, _microphoneWatcher, _settingsManager, pttService: _pttService);
                _micPillWindow = new MicStatusPillWindow(_micPillViewModel);
                _micPillWindow.OpenSettingsRequested += (s, ev) => ShowSettings(SettingsTab.General);
                if (Settings.Osd.ShowMicStatusPill)
                {
                    _micPillWindow.Show();
                }

                _flyout.OpenSettingsRequested += (s, ev) => ShowSettings(SettingsTab.General);
                _trayManager.OpenSettingsRequested += (s, ev) => ShowSettings(SettingsTab.General);

                // 5.3 Khởi tạo Smart Real-Time Audio Ducking Engine (Milestone 3)
                _smartDuckingEngine = new SmartDuckingEngine(_sessionService, _settingsManager, licenseService: _licenseService);
                // Runs only while Smart Ducking is switched on (and Pro): a running engine polls 40x/s and keeps the
                // peak meters going, which must not cost CPU for users who never enabled it.
                _duckingLifecycle = new DuckingLifecycle(_smartDuckingEngine, _settingsManager, _licenseService);
                _duckingLifecycle.Start();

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
                    _inputHook?.HotkeyService.Rebind(current.Hotkeys, current.Profiles);
                    _pttService?.UpdateSettings(current.Hotkeys.PushToTalk);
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

                // Pro focus mode: mute everything except the foreground app (press again to restore)
                _focusMode = new FocusModeController(_sessionService, new ForegroundWindowResolver(), _licenseService);
                _inputHook.FocusModeShortcutTriggered += (s, ev) => Dispatcher.BeginInvoke(ToggleFocusMode);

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

                // Pro command palette: type to switch device / profile / run an action
                _inputHook.CommandPaletteShortcutTriggered += (s, ev) => Dispatcher.BeginInvoke(ShowCommandPalette);
                _inputHook.HotkeyService.RadialWheelShortcutTriggered += (s, ev) => Dispatcher.BeginInvoke(ShowRadialWheel);
                _inputHook.HotkeyService.GameChatPriorityShortcutTriggered += (s, ev) =>
                {
                    if (_licenseService.IsPro) _ruleEngine.ToggleGameChatPriority();
                };
                _inputHook.HotkeyService.IslandSwitchShortcutTriggered += (s, ev) => Dispatcher.BeginInvoke(QuickSwitchOutput);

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
                        _osdService.ShowMicMute(isMuted);
                    }),
                    onShowFlyout: () => Dispatcher.BeginInvoke(() => _flyout.ShowFlyout()),
                    onShowSettings: () => Dispatcher.BeginInvoke(() => ShowSettings(SettingsTab.General))
                );

                _ipcServer = new NamedPipeIpcServer(IpcConstants.GetUserScopedPipeName());
                _ipcServer.Start(req => _ipcCommandHandler.HandleAsync(req));

                // 7.1 Start Local Control REST & WebSocket Server asynchronously if enabled and Pro (M-7)
                _ = SyncLocalApiServerAsync();

                // 8. M-6: Register HKCU qas:// URI scheme only when unpackaged (MSIX uses manifest protocol declaration)
                if (!StoreLicenseService.IsRunningPackaged())
                {
                    _uriSchemeRegistrar = new UriSchemeRegistrar();
                    _uriSchemeRegistrar.EnsureRegistered();
                }

                // 9. Nếu Primary instance được khởi chạy cùng tham số CLI, thực thi tham số đó
                if (e.Args.Length > 0)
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
                _nightModeTimer.Start();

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

                _proSurfaces = new ProSurfacesManager(
                    Settings,
                    _licenseService,
                    _deviceService,
                    _sessionService,
                    _chatMixEngine,
                    _microphoneWatcher,
                    QuickSwitchOutput,
                    () => _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings));
                _proSurfaces.OpenPaywallRequested += () => Dispatcher.BeginInvoke(ShowPaywall);
                _proSurfaces.ApplyAccentColor(IslandThemeEngine.ResolveAccentColor(Settings.DynamicIsland.AccentTheme, null));
                _proSurfaces.Refresh();

                _island?.AttachSessionServices(_sessionService, _chatMixEngine);
                _island?.Refresh();
                _btBatteryGuard?.CheckNow();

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
                var island = new DynamicIslandWindow(settings, license, null, null);
                var paywall = new PaywallWindow(license);
                var support = new SupportStudioWindow();
                osd.Close();
                flyout.Close();
                island.Close();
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

        private void ExecuteSecondaryInstanceFastPath(StartupEventArgs e)
        {
            AttachConsole(ATTACH_PARENT_PROCESS);

            if (e.Args == null || e.Args.Length == 0)
            {
                Console.WriteLine(Loc.Get("App_ConsoleAlreadyRunning"));
                string wakeupName = GetUserScopedWakeupEventName();
                try
                {
                    if (EventWaitHandle.TryOpenExisting(wakeupName, out var handle))
                    {
                        handle.Set();
                        handle.Dispose();
                    }
                    else
                    {
                        var client = new NamedPipeIpcClient(IpcConstants.GetUserScopedPipeName());
                        client.SendCommand(new IpcRequest("flyout"), TimeSpan.FromMilliseconds(IpcConstants.FastConnectTimeoutMs));
                    }
                }
                catch (System.Exception swallowedEx5)
                {
                    QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx5);
                }
                Environment.ExitCode = 0;
            }
            else
            {
                var parser = new CommandLineParser();
                var command = parser.Parse(e.Args);

                if (command is InvalidCommand inv)
                {
                    Console.Error.WriteLine($"\n[Quick Audio Switcher Error] {inv.ErrorMessage}");
                    if (!string.IsNullOrWhiteSpace(inv.Usage))
                    {
                        Console.Error.WriteLine(inv.Usage);
                    }
                    Environment.ExitCode = 1;
                }
                else if (command is HelpCommand help)
                {
                    Console.WriteLine(parser.GetHelpText(help.Topic));
                    Environment.ExitCode = 0;
                }
                else if (command is VersionCommand)
                {
                    Console.WriteLine(parser.GetVersionText());
                    Environment.ExitCode = 0;
                }
                else
                {
                    var request = command.ToIpcRequest();
                    var client = new NamedPipeIpcClient(IpcConstants.GetUserScopedPipeName());
                    try
                    {
                        var response = client.SendCommand(request, TimeSpan.FromMilliseconds(IpcConstants.DefaultClientTimeoutMs));
                        if (response.Success)
                        {
                            Console.WriteLine($"[Quick Audio Switcher] {response.Message}");
                            Environment.ExitCode = response.ExitCode;
                        }
                        else
                        {
                            Console.Error.WriteLine($"\n[Quick Audio Switcher Error] {response.Message}");
                            Environment.ExitCode = response.ExitCode != 0 ? response.ExitCode : 1;
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"\n[Quick Audio Switcher Error] Failed to connect to running instance: {ex.Message}");
                        Environment.ExitCode = 1;
                    }
                }
            }

            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;

            Current.Shutdown(Environment.ExitCode);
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
            try
            {
                return Dispatcher.Invoke(() => Windows.OfType<Window>().Any(w => w.IsVisible &&
                        (w is FlyoutWindow || w is SettingsWindow || w is PaywallWindow || w is OnboardingWindow ||
                         w is CommandPaletteWindow || w is NoticeDialog)),
                    System.Windows.Threading.DispatcherPriority.Background, CancellationToken.None, TimeSpan.FromSeconds(2));
            }
            catch
            {
                return true; // when in doubt, do not trim
            }
        }

        /// <summary>Starts or cancels the sleep timer from the tray menu or the command palette.</summary>
        private void HandleSleepRequest(int minutes, bool endOfTrack)
        {
            if (_sleepTimer == null) return;
            if (minutes <= 0 && !endOfTrack)
            {
                _sleepTimer.Cancel();
                _osdService.ShowInfo(Loc.Get("Sleep_Cancelled"), Wpf.Ui.Controls.SymbolRegular.WeatherMoon24);
                return;
            }

            if (_licenseService != null && !_licenseService.IsPro)
            {
                _osdService.ShowInfo(Loc.Format("Osd_ProOnly", Loc.Get("Tray_Sleep")), Wpf.Ui.Controls.SymbolRegular.Premium24);
                return;
            }

            TimeSpan duration;
            if (endOfTrack)
            {
                var playing = _nowPlaying?.Current;
                if (playing == null || playing.Duration <= TimeSpan.Zero)
                {
                    _osdService.ShowInfo(Loc.Get("Sleep_NoTrack"), Wpf.Ui.Controls.SymbolRegular.WeatherMoon24);
                    return;
                }
                duration = playing.Duration - playing.PositionNow(DateTime.UtcNow);
            }
            else
            {
                duration = TimeSpan.FromMinutes(minutes);
            }

            if (_sleepTimer.Start(duration))
            {
                int shown = Math.Max(1, (int)Math.Ceiling(duration.TotalMinutes));
                _osdService.ShowInfo(Loc.Format("Sleep_Started", shown), Wpf.Ui.Controls.SymbolRegular.WeatherMoon24);
            }
        }

        private string DeviceNameFor(string deviceId) =>
            _deviceService.GetActiveDevices(EDataFlow.eRender).Concat(_deviceService.GetActiveDevices(EDataFlow.eCapture))
                .FirstOrDefault(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? "";

        /// <summary>One-time dialogs on the first visible launch: the Pro trial offer, then the volume memory notice.</summary>
        private void ShowFirstRunNotices()
        {
            ShowPromoEndNoticeIfNeeded();
            ShowTrialOfferIfNeeded();
            ShowVolumeMemoryNoticeIfNeeded();
        }

        /// <summary>One-time apology: the free Pro month programme has ended, 3 days of offer are left, then Pro is paid.</summary>
        private void ShowPromoEndNoticeIfNeeded()
        {
            try
            {
                var license = _settingsManager.CurrentSettings.License;
                if (!PromoEndNotice.ShouldShow(license, _licenseService?.IsPro == true)) return;

                license.PromoEndNoticeShownUtc = DateTime.UtcNow;
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);

                var endUtc = _licenseService?.FreeProEndsUtc ?? license.FreeProEndsUtc;
                var endDate = endUtc.HasValue ? endUtc.Value.ToLocalTime().Date : PromoEndNotice.OfferEndsOn(DateTime.Now);
                AppDialog.Show(new DialogOptions
                {
                    Title = Loc.Get("Promo_EndTitle"),
                    Message = Loc.Format("Promo_EndMessage", PromoEndNotice.OfferDaysLeft, endDate.ToString("d", System.Globalization.CultureInfo.CurrentUICulture)),
                    Buttons = MessageBoxButton.OK,
                    Icon = Wpf.Ui.Controls.SymbolRegular.Heart24,
                    PrimaryText = Loc.Get("Promo_EndButton"),
                });
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Promo] End notice failed", ex);
            }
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

        private void ToggleFocusMode()
        {
            var (result, kept, _) = _focusMode.Toggle();
            string message = result switch
            {
                FocusModeController.Result.Enabled when !string.IsNullOrWhiteSpace(kept) => Loc.Format("Osd_FocusOnKeeping", kept),
                FocusModeController.Result.Enabled => Loc.Get("Osd_FocusOn"),
                FocusModeController.Result.Disabled => Loc.Get("Osd_FocusOff"),
                _ => Loc.Format("Osd_ProOnly", Loc.Get("Settings_FocusTitle")),
            };
            _osdService.ShowInfo(message, result == FocusModeController.Result.Enabled
                ? Wpf.Ui.Controls.SymbolRegular.SpeakerMute24
                : Wpf.Ui.Controls.SymbolRegular.Speaker224);
            if (result != FocusModeController.Result.NotAllowed) _reviewService?.RecordAction();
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

        /// <summary>Mute/unmute the default microphone with chime and OSD.</summary>
        private void ToggleMicMute()
        {
            bool isMuted = _deviceService.ToggleDefaultMicMute();
            if (isMuted)
                _chimeService?.PlayMicMutedChime();
            else
                _chimeService?.PlayMicUnmutedChime();

            _osdService.ShowMicMute(isMuted);
            _reviewService?.RecordAction();
        }

        private CommandPaletteWindow? _commandPalette;
        private RadialWheelWindow? _radialWheel;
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
                // H-16b: Release PTT, pause display timers, and flush settings before sleep
                try { _pttService?.Stop(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                Dispatcher.BeginInvoke(() => _island?.PauseDisplayTimers());
                try { _settingsManager?.SaveSettings(Settings); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
            else if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            {
                Dispatcher.BeginInvoke(() => _island?.ResumeDisplayTimers());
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
                    _deviceService?.Rescan();
                    _inputHook?.HotkeyService.Rebind(Settings.Hotkeys, Settings.Profiles);
                    if (Settings.Hotkeys.PushToTalk.Enabled)
                    {
                        try { _pttService?.Start(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    }
                    if (_batteryService != null)
                    {
                        try { await _batteryService.RefreshAllAsync(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    }
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            });
        }
        private DateTime _radialClosedAt = DateTime.MinValue;

        /// <summary>Pro: hold the shortcut to show the wheel at the pointer, release over a slice to act.</summary>
        private void ShowRadialWheel()
        {
            if (_radialWheel != null || DateTime.UtcNow - _radialClosedAt < TimeSpan.FromMilliseconds(400)) return; // key auto-repeat
            if (_licenseService != null && !_licenseService.IsPro)
            {
                _osdService.ShowInfo(Loc.Format("Osd_ProOnly", Loc.Get("Settings_RadialTitle")), Wpf.Ui.Controls.SymbolRegular.Premium24);
                return;
            }

            var binding = Settings.Hotkeys.RadialWheel;
            if (!Enum.TryParse<System.Windows.Input.Key>(MapKeyName(binding.Key), true, out var key)) return;
            int vk = System.Windows.Input.KeyInterop.VirtualKeyFromKey(key);
            if (vk == 0 || (Core.Interop.Win32Native.GetAsyncKeyState(vk) & 0x8000) == 0) return;      // released already: a tap, not a hold

            var wheel = new RadialWheelWindow(vk, a => Loc.Get(a switch
            {
                RadialAction.Headphones => "Radial_Headphones",
                RadialAction.Speakers => "Radial_Speakers",
                RadialAction.MicMute => "Radial_MicMute",
                _ => "Radial_AppDown",
            }));
            wheel.Chosen += ExecuteRadialAction;
            wheel.Closed += (_, _) => { _radialWheel = null; _radialClosedAt = DateTime.UtcNow; };
            _radialWheel = wheel;
            wheel.ShowAtPointer();
        }

        private static string MapKeyName(string key) => key switch { "Win" => "LWin", _ => key };

        private void ExecuteRadialAction(RadialAction action)
        {
            try
            {
                switch (action)
                {
                    case RadialAction.Headphones:
                    case RadialAction.Speakers:
                    {
                        bool personal = action == RadialAction.Headphones;
                        var current = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);
                        var target = RadialWheel.PickOutput(_deviceService.GetActiveDevices(EDataFlow.eRender), personal, current?.Id);
                        if (target == null)
                        {
                            _osdService.ShowInfo(Loc.Get(current != null && DeviceKinds.IsPersonalAudio(current) == personal ? "Radial_AlreadyThere" : "Radial_NoDevice"),
                                Wpf.Ui.Controls.SymbolRegular.Headphones24);
                            return;
                        }
                        SwitchDeviceManually(target.Id, EDataFlow.eRender);
                        break;
                    }
                    case RadialAction.MicMute:
                        ToggleMicMute();
                        break;
                    case RadialAction.AppVolumeDown:
                    {
                        int pid = new ForegroundWindowResolver().ResolveActiveSessionProcessId(_sessionService.GetActiveSessions());
                        if (pid > 0)
                        {
                            _sessionService.AdjustSessionVolumeByProcessId(pid, RadialWheel.AppVolumeStepPercent);
                            _osdService.ShowInfo(Loc.Format("Radial_AppDownDone", (int)-RadialWheel.AppVolumeStepPercent), Wpf.Ui.Controls.SymbolRegular.SpeakerMute24);
                        }
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[RadialWheel] Action failed", ex);
            }
        }

        /// <summary>Opens the command palette (Pro). Items are rebuilt each time so they match current devices/profiles.</summary>
        private void ShowCommandPalette()
        {
            if (_licenseService != null && !_licenseService.IsPro)
            {
                _osdService.ShowInfo(Loc.Format("Osd_ProOnly", Loc.Get("Settings_PaletteTitle")), Wpf.Ui.Controls.SymbolRegular.Premium24);
                return;
            }
            if (_commandPalette != null)
            {
                _commandPalette.Activate();
                return;
            }

            var items = new List<CommandPaletteItem>();
            string current = Loc.Get("Palette_Current");

            var defaultOut = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id;
            foreach (var d in _deviceService.GetActiveDevices(EDataFlow.eRender).Where(d => !d.IsHidden))
            {
                var dev = d;
                bool isCurrent = string.Equals(dev.Id, defaultOut, StringComparison.OrdinalIgnoreCase);
                items.Add(new CommandPaletteItem(
                    Loc.Format("Palette_OutputTo", dev.DisplayName),
                    Loc.Get("Palette_KindOutput") + (isCurrent ? $" · {current}" : ""),
                    dev.IsBluetooth ? Wpf.Ui.Controls.SymbolRegular.Headphones24 : Wpf.Ui.Controls.SymbolRegular.Speaker224,
                    () =>
                    {
                        SwitchDeviceManually(dev.Id, EDataFlow.eRender);
                    }, Loc.Get("Palette_KeywordsOutput")));
            }

            var defaultMic = _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)?.Id;
            foreach (var d in _deviceService.GetActiveDevices(EDataFlow.eCapture).Where(d => !d.IsHidden))
            {
                var dev = d;
                bool isCurrent = string.Equals(dev.Id, defaultMic, StringComparison.OrdinalIgnoreCase);
                items.Add(new CommandPaletteItem(
                    Loc.Format("Palette_MicTo", dev.DisplayName),
                    Loc.Get("Palette_KindMic") + (isCurrent ? $" · {current}" : ""),
                    Wpf.Ui.Controls.SymbolRegular.Mic24,
                    () =>
                    {
                        SwitchDeviceManually(dev.Id, EDataFlow.eCapture);
                    }, Loc.Get("Palette_KeywordsMic")));
            }

            foreach (var p in _profileManager.Profiles)
            {
                var profile = p;
                items.Add(new CommandPaletteItem(
                    Loc.Format("Palette_Profile", profile.Name), Loc.Get("Palette_KindProfile"),
                    Wpf.Ui.Controls.SymbolRegular.Flash24,
                    () => _profileManager.ActivateProfile(profile.Id)));
            }

            string action = Loc.Get("Palette_KindAction");
            items.Add(new CommandPaletteItem(Loc.Get("Tray_ToggleMic"), action, Wpf.Ui.Controls.SymbolRegular.MicOff24, ToggleMicMute));
            foreach (int minutes in new[] { 15, 30, 45, 60 })
            {
                int m = minutes;
                items.Add(new CommandPaletteItem(Loc.Format("Sleep_PaletteTitle", m), action,
                    Wpf.Ui.Controls.SymbolRegular.WeatherMoon24, () => HandleSleepRequest(m, false)));
            }
            items.Add(new CommandPaletteItem(Loc.Get("Sleep_PaletteEndOfTrack"), action, Wpf.Ui.Controls.SymbolRegular.WeatherMoon24, () => HandleSleepRequest(0, true)));
            if (_sleepTimer?.IsActive == true)
                items.Add(new CommandPaletteItem(Loc.Get("Sleep_Cancel"), action, Wpf.Ui.Controls.SymbolRegular.WeatherMoon24, () => HandleSleepRequest(0, false)));
            items.Add(new CommandPaletteItem(Loc.Get("Settings_SwapTitle"), action, Wpf.Ui.Controls.SymbolRegular.ArrowSwap24, SwapToPreviousOutput));
            items.Add(new CommandPaletteItem(Loc.Get("Settings_FocusTitle"), action, Wpf.Ui.Controls.SymbolRegular.SpeakerMute24, ToggleFocusMode));
            items.Add(new CommandPaletteItem(Loc.Get("Tray_Open"), action, Wpf.Ui.Controls.SymbolRegular.Window24, () => _flyout.ShowFlyout()));
            items.Add(new CommandPaletteItem(Loc.Get("Tray_Settings").TrimEnd('.', '…'), action, Wpf.Ui.Controls.SymbolRegular.Settings24, () => ShowSettings(SettingsTab.General)));

            _commandPalette = new CommandPaletteWindow(new CommandPaletteViewModel(items));
            _commandPalette.Closed += (_, _) => _commandPalette = null;
            _commandPalette.Show();
            _reviewService?.RecordAction();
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
                if (_island != null && _island.IsIslandEnabled)
                {
                    _osdService.ShowDeviceSwitch(deviceName, playback);
                }
                else
                {
                    _osdService.ShowDeviceSwitch(deviceName, playback);
                }

                _proSurfaces?.NotifyDeviceSwitched();

                if (playback)
                {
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

                // After 1st successful output switch: prompt to launch at startup (once, if not already enabled in Windows).
                if (general.DeviceSwitchCount >= 1
                    && !general.HasPromptedStartupAfterFirstSwitch
                    && !_startupService.IsStartWithWindowsEnabled()
                    && _island != null && _island.IsIslandEnabled)
                {
                    general.HasPromptedStartupAfterFirstSwitch = true;
                    _ = _settingsManager.SaveSettingsAsync(Settings);

                    Dispatcher.BeginInvoke(async () =>
                    {
                        await System.Threading.Tasks.Task.Delay(1800);
                        _island?.ShowStartupPrompt(
                            onEnable: () =>
                            {
                                _startupService.SetStartWithWindows(true);
                                Settings.General.StartWithWindows = true;
                                _ = _settingsManager.SaveSettingsAsync(Settings);
                            },
                            onDismiss: () => { });
                    });
                    return;
                }

                // Prompt 3: strict native Microsoft Store rating request (no custom notch rating popup)
                if (StoreReviewService.ShouldRequestReview(
                        Settings,
                        isFullscreen: FullscreenDetector.IsExclusiveFullscreen(),
                        isNotchExpanded: _island?.IsPanelExpanded == true,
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
                _paywallWindow.Closed += (_, _) => { _paywallWindow = null; _memoryTrimmer?.TrimSoon(); };
                _paywallWindow.Show();
                _paywallWindow.Activate();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("Could not open Paywall", ex);
            }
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
                        _settingsWindow.HideInsteadOfClose = true;
                        _settingsWindow.PreviewProSurfacesRequested += () => Dispatcher.BeginInvoke(() => _proSurfaces?.StartLivePreview(TimeSpan.FromSeconds(10)));
                        _settingsWindow.ReplayOnboardingRequested += () => ShowOnboarding();
                        _settingsWindow.Closed += (s, ev) => { _settingsWindow = null; _memoryTrimmer?.TrimSoon(); };
                        _settingsWindow.SelectTab(tab);
                        _settingsWindow.Show();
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

        private string? GetForegroundProcessName()
        {
            try
            {
                var (_, pid, name) = _foregroundResolver.GetForegroundWindowInfo();
                if (pid <= 0 || string.IsNullOrWhiteSpace(name) || string.Equals(name, "Unknown", StringComparison.OrdinalIgnoreCase))
                    return null;
                return name;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return null;
            }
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
                    onboarding.DemoDynamicIslandRequested += () => Dispatcher.BeginInvoke(() =>
                    {
                        if (!Settings.DynamicIsland.Enabled)
                        {
                            Settings.DynamicIsland.Enabled = true;
                            _settingsManager.SaveSettings(Settings);
                            _island?.Refresh();
                        }
                        _island?.ExpandPanel();
                    });
                    onboarding.HotkeyChanged += () => Dispatcher.BeginInvoke(() =>
                    {
                        _settingsManager.SaveSettings(Settings);
                        _inputHook?.HotkeyService.Rebind(Settings.Hotkeys);
                    });
                    onboarding.Closed += (_, _) =>
                    {
                        _onboardingWindow = null;
                        if (isFirstRun)
                        {
                            _flyout.ShowFlyout();
                            ShowFirstRunNotices();
                        }
                        _memoryTrimmer?.TrimSoon();
                    };
                    _onboardingWindow = onboarding;
                    onboarding.Show();
                    onboarding.Activate();
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogError("Could not open OnboardingWindow", ex);
                }
            });
        }

        public static (bool IsRunning, int Port, int ConnectedClients, string? LastError) GetLocalApiStatusSnapshot()
        {
            if (Current is App app)
            {
                lock (app._localApiLock)
                {
                    return (
                        app._localApiServer?.IsRunning == true,
                        app._localApiServer?.Port ?? app._settingsManager?.CurrentSettings.LocalApiPort ?? 49152,
                        app._localApiServer?.ConnectedClientsCount ?? 0,
                        app._localApiLastError);
                }
            }
            return (false, 49152, 0, null);
        }

        public static void SyncLocalApiServerNow()
        {
            if (Current is App app)
            {
                _ = app.SyncLocalApiServerAsync();
            }
        }

        private async Task SyncLocalApiServerAsync()
        {
            if (_settingsManager == null || _licenseService == null || _deviceService == null)
            {
                return;
            }

            var current = _settingsManager.CurrentSettings;
            bool shouldRun = current.IsLocalApiEnabled && _licenseService.IsPro;
            int desiredPort = Math.Clamp(current.LocalApiPort, 1024, 65535);

            await _localApiGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!shouldRun)
                {
                    LocalApiServer? toDispose;
                    lock (_localApiLock)
                    {
                        toDispose = _localApiServer;
                        _localApiServer = null;
                        _localApiLastError = null;
                    }
                    if (toDispose != null)
                    {
                        try { toDispose.Dispose(); }
                        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    }
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(current.LocalApiToken))
                    {
                        current.LocalApiToken = AppSettings.GenerateApiToken();
                    }

                    bool alreadyMatching;
                    lock (_localApiLock)
                    {
                        alreadyMatching = _localApiServer != null && _localApiServer.IsRunning && _localApiServer.Port == desiredPort;
                        if (alreadyMatching) _localApiLastError = null;
                    }

                    if (!alreadyMatching)
                    {
                        LocalApiServer? oldServer;
                        lock (_localApiLock)
                        {
                            oldServer = _localApiServer;
                            _localApiServer = null;
                        }
                        if (oldServer != null)
                        {
                            try { oldServer.Dispose(); }
                            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                        }

                        try
                        {
                            var server = new LocalApiServer(
                                current,
                                _deviceService,
                                _sessionService,
                                _chatMixEngine,
                                _profileManager,
                                _licenseService);
                            await server.StartAsync().ConfigureAwait(false);
                            lock (_localApiLock)
                            {
                                _localApiServer = server;
                                _localApiLastError = null;
                            }
                        }
                        catch (Exception ex)
                        {
                            lock (_localApiLock) { _localApiLastError = ex.Message; }
                            DiagnosticLogger.Instance.LogError($"[LocalApi] Failed to start server on port {desiredPort}", ex);
                        }
                    }
                }
            }
            finally
            {
                _localApiGate.Release();
            }

            try { LocalApiStateChanged?.Invoke(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            DiagnosticLogger.Instance.LogInfo($"Quick Audio Switcher shutdown requested (exit code {e.ApplicationExitCode}).");

            // H-16b Ordered shutdown:
            // 1. Stop hooks & hotkeys first so no new user triggers arrive mid-teardown
            try { _inputHook?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _pttService?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _keyboardHookService?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _settingsRebindDebouncer?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _displayChangedDebouncer?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;

            // 2. Close & dispose UI windows cleanly (ForceClose skips unsaved-changes modal)
            try { _island?.RestoreAudioDndIfNeeded(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _settingsWindow?.ForceClose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _settingsWindow = null;
            try { _onboardingWindow?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _onboardingWindow = null;
            try { _paywallWindow?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _paywallWindow = null;
            try { _commandPalette?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _commandPalette = null;
            try { _radialWheel?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _radialWheel = null;
            try { _flyout?.Dispose(); _flyout?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _island?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _osdOverlay?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _micPillWindow?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _micPillViewModel?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _proSurfaces?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _proSurfaces = null;

            // 3. Flush settings with clean-exit flag
            try
            {
                if (Settings?.General != null)
                {
                    Settings.General.SessionCleanExit = true;
                    _settingsManager?.SaveSettings(Settings);
                }
            }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            // 4. Stop background servers, timers & audio feature services
            try { _localApiServer?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _localApiServer = null;
            try { _ipcServer?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _ipcServer = null;
            try { _nightModeTimer?.Stop(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _nightModeTimer = null;

            try { _callAutopilot?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _callAutopilot = null;
            try { _btBatteryGuard?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _btBatteryGuard = null;
            try { _soloFocus?.RestoreAll(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _soloFocus = null;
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
            try { _micLock?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _safeVolumeService?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _volumeMemory?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _volumeLimiter?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _devicePin?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _safeTransition?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _sleepTimer?.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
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
            try { _localApiGate.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            if (_ownsMutex && _singleInstanceMutex != null)
            {
                try { _singleInstanceMutex.ReleaseMutex(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                try { _singleInstanceMutex.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                _singleInstanceMutex = null;
            }

            base.OnExit(e);
        }
    }
}
