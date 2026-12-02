using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Hardcodet.Wpf.TaskbarNotification;
using Microsoft.Win32;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Localization;
using QuickAudioSwitcher.Services;

namespace QuickAudioSwitcher.Views
{
    public class TrayManager : IDisposable
    {
        private const int WM_SETTINGCHANGE = 0x001A;
        private const int MaxTooltipLength = 127;

        private readonly TaskbarIcon _trayIcon;
        private readonly FlyoutWindow _flyout;
        private readonly IAudioDeviceService _deviceService;
        private readonly IOsdNotificationService _osdService;
        private readonly AppSettings _settings;
        private readonly IProfileManager? _profileManager;
        private readonly MenuItem _profilesMenuItem;
        private readonly MenuItem _hotkeyConflictItem = new() { Visibility = Visibility.Collapsed };
        private readonly Separator _hotkeyConflictSep = new() { Visibility = Visibility.Collapsed };

        private Icon? _currentDynamicIcon;
        private int _lastRenderedVolume = -1;
        private bool _lastRenderedMasterMute;
        private bool _lastRenderedMicMute;
        private bool _lastRenderedConflict;
        private bool _lastRenderedLightTheme;
        private bool _lastRenderedHighContrast;
        private long _lastDynamicIconUpdateTicks;
        private readonly object _iconLock = new();
        private readonly DispatcherTimer _iconTrailingTimer;
        private IReadOnlyList<HotkeyStatus> _hotkeyConflicts = Array.Empty<HotkeyStatus>();

        private uint _taskbarCreatedMsg;
        private HwndSource? _hwndSource;
        private bool _disposed;

        public event EventHandler? OpenSettingsRequested;
        public event EventHandler? OverlaysSettingsChanged;
        public event EventHandler? UnlockStreamerHudRequested;
        public event EventHandler? ReplayOnboardingRequested;
        public event Action? HotkeyConflictClicked;

        /// <summary>A choice in the Sleep timer submenu (Minutes 0 and not EndOfTrack = cancel).</summary>
        public sealed record SleepTimerRequest(int Minutes, bool EndOfTrack);
        public event EventHandler<SleepTimerRequest>? SleepTimerRequested;
        /// <summary>Lets the submenu show "Cancel" only while a timer runs.</summary>
        public Func<bool>? IsSleepTimerActive { get; set; }
        private readonly MenuItem _sleepMenuItem = new();
        private readonly MenuItem _overlaysMenuItem = new();

        public TrayManager(
            FlyoutWindow flyout,
            IAudioDeviceService deviceService,
            IOsdNotificationService osdService,
            AppSettings settings,
            IProfileManager? profileManager = null)
        {
            _flyout = flyout ?? throw new ArgumentNullException(nameof(flyout));
            _deviceService = deviceService ?? throw new ArgumentNullException(nameof(deviceService));
            _osdService = osdService ?? throw new ArgumentNullException(nameof(osdService));
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _profileManager = profileManager;

            TaskbarIcon? resourceIcon = null;
            try
            {
                if (Application.Current != null)
                {
                    resourceIcon = Application.Current.FindResource("AppTaskbarIcon") as TaskbarIcon;
                }
            }
            catch (System.Exception swallowedEx1) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx1); }

            _trayIcon = resourceIcon ?? new TaskbarIcon
            {
                ToolTipText = Loc.Get("Tray_Tooltip"),
                Icon = SystemIcons.Application
            };

            _trayIcon.Visibility = Visibility.Visible;

            // Sự kiện chuột trên Tray Icon
            _trayIcon.TrayLeftMouseDown += (s, e) => _flyout.ToggleVisibility();
            _trayIcon.TrayMiddleMouseDown += OnTrayMiddleClick;
            _trayIcon.PreviewMouseWheel += OnTrayPreviewMouseWheel;
            _trayIcon.DoubleClickCommand = new RelayCommand(_ => OnTrayDoubleClick());

            // Menu ngữ cảnh
            var contextMenu = new ContextMenu();
            _hotkeyConflictItem.Click += (_, _) => HotkeyConflictClicked?.Invoke();
            contextMenu.Items.Add(_hotkeyConflictItem);
            contextMenu.Items.Add(_hotkeyConflictSep);

            var openItem = new MenuItem();
            Loc.Bind(openItem, HeaderedItemsControl.HeaderProperty, "Tray_Open");
            openItem.Click += (s, e) => _flyout.ShowFlyout();
            contextMenu.Items.Add(openItem);

            var muteItem = new MenuItem();
            Loc.Bind(muteItem, HeaderedItemsControl.HeaderProperty, "Tray_ToggleMic");
            muteItem.Click += (s, e) =>
            {
                _deviceService.ToggleDefaultMicMute();
                var mic = _deviceService.GetDefaultDevice(EDataFlow.eCapture);
                _osdService.ShowMicMute(mic?.IsMuted ?? true);
            };
            contextMenu.Items.Add(muteItem);

            // Submenu Hồ sơ âm thanh (Profiles)
            _profilesMenuItem = new MenuItem();
            Loc.Bind(_profilesMenuItem, HeaderedItemsControl.HeaderProperty, "Tray_Profiles");
            _profilesMenuItem.SubmenuOpened += (s, e) => PopulateProfilesMenu();
            contextMenu.Items.Add(_profilesMenuItem);

            PopulateProfilesMenu();

            // Sleep timer (Pro): rebuilt every time it opens so labels follow the language and Cancel appears only when useful
            Loc.Bind(_sleepMenuItem, HeaderedItemsControl.HeaderProperty, "Tray_Sleep");
            _sleepMenuItem.SubmenuOpened += (s, e) => PopulateSleepMenu();
            contextMenu.Items.Add(_sleepMenuItem);
            PopulateSleepMenu();

            // Overlays & Dynamic Island submenu: rebuilt on open so checkmarks, click-through unlock, and language stay in sync
            Loc.Bind(_overlaysMenuItem, HeaderedItemsControl.HeaderProperty, "Tray_OverlaysMenu");
            _overlaysMenuItem.SubmenuOpened += (s, e) => PopulateOverlaysMenu();
            contextMenu.Items.Add(_overlaysMenuItem);
            PopulateOverlaysMenu();

            if (_profileManager != null)
            {
                _profileManager.ActiveProfileChanged += OnActiveProfileChanged;
            }

            contextMenu.Items.Add(new Separator());

            var settingsItem = new MenuItem();
            Loc.Bind(settingsItem, HeaderedItemsControl.HeaderProperty, "Tray_Settings");
            settingsItem.Click += (s, e) =>
            {
                OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
                App.ShowSettings();
            };
            contextMenu.Items.Add(settingsItem);

            var exitItem = new MenuItem();
            Loc.Bind(exitItem, HeaderedItemsControl.HeaderProperty, "Tray_Exit");
            exitItem.Click += (s, e) => Application.Current?.Shutdown();
            contextMenu.Items.Add(exitItem);

            _trayIcon.ContextMenu = contextMenu;

            // Đăng ký TaskbarIcon vào Application Resources để WPF quản lý vòng đời và hiển thị trên Windows 11
            try
            {
                if (Application.Current != null)
                {
                    Application.Current.Resources["QAS_TaskbarIcon"] = _trayIcon;
                }
            }
            catch (System.Exception swallowedEx2) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx2); }

            _iconTrailingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(70) };
            _iconTrailingTimer.Tick += (_, _) =>
            {
                _iconTrailingTimer.Stop();
                if (!_disposed) UpdateDynamicTrayIcon(forceRedraw: false);
            };

            // Explorer crash recovery & Windows theme change listener
            RegisterExplorerRecovery();
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

            // Đăng ký theo dõi sự kiện âm lượng & thiết bị để cập nhật Dynamic Tray Icon
            _deviceService.DeviceVolumeChanged += OnDeviceVolumeChanged;
            _deviceService.DefaultDeviceChanged += OnDefaultDeviceChanged;
            _deviceService.DevicesChanged += OnDevicesChanged;

            UpdateDynamicTrayIcon(forceRedraw: true);
        }

        private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
        {
            if (_disposed) return;
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Accessibility or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
            {
                UpdateDynamicTrayIcon(forceRedraw: true);
            }
        }

        private void RegisterExplorerRecovery()
        {
            _taskbarCreatedMsg = Win32Native.RegisterWindowMessage("TaskbarCreated");
            if (_hwndSource == null)
            {
                var parameters = new HwndSourceParameters("QAS_TrayMsgListener")
                {
                    WindowStyle = 0
                };
                _hwndSource = new HwndSource(parameters);
                _hwndSource.AddHook(WndProc);
            }
        }

        private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
        {
            if (msg == (int)_taskbarCreatedMsg)
            {
                // Explorer vừa khởi động lại, tái tạo tray icon
                _trayIcon.Visibility = Visibility.Visible;
                UpdateDynamicTrayIcon(forceRedraw: true);
                handled = true;
            }
            else if (msg == WM_SETTINGCHANGE && lParam != nint.Zero)
            {
                try
                {
                    string? setting = Marshal.PtrToStringUni(lParam);
                    if (string.Equals(setting, "ImmersiveColorSet", StringComparison.OrdinalIgnoreCase))
                    {
                        UpdateDynamicTrayIcon(forceRedraw: true);
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }
            return nint.Zero;
        }

        /// <summary>Updates hotkey conflict badge on the tray icon and tooltip (F-4).</summary>
        public void SetHotkeyConflicts(IReadOnlyList<HotkeyStatus> conflicts)
        {
            if (_disposed) return;
            var activeConflicts = (conflicts ?? Array.Empty<HotkeyStatus>())
                .Where(c => c.Enabled && !c.IsRegistered && c.LastWin32Error != 0)
                .ToList();

            _hotkeyConflicts = activeConflicts;

            _trayIcon.Dispatcher.BeginInvoke(() =>
            {
                if (_disposed) return;
                if (activeConflicts.Count == 0)
                {
                    _hotkeyConflictItem.Visibility = Visibility.Collapsed;
                    _hotkeyConflictSep.Visibility = Visibility.Collapsed;
                }
                else
                {
                    _hotkeyConflictItem.Header = activeConflicts.Count == 1
                        ? "⚠ " + Loc.Format("Hotkey_ConflictTraySingleFormat", activeConflicts[0].KeyCombination)
                        : "⚠ " + Loc.Format("Hotkey_ConflictTrayTooltipFormat", activeConflicts.Count);
                    _hotkeyConflictItem.Visibility = Visibility.Visible;
                    _hotkeyConflictSep.Visibility = Visibility.Visible;
                }
            });

            UpdateDynamicTrayIcon(forceRedraw: true);
        }

        private void OnTrayMiddleClick(object sender, RoutedEventArgs e) => ToggleMicMute();

        private void ToggleMicMute()
        {
            _deviceService.ToggleDefaultMicMute();
            var mic = _deviceService.GetDefaultDevice(EDataFlow.eCapture);
            bool isMuted = mic?.IsMuted ?? false;
            _osdService.ShowMicMute(isMuted);
        }

        /// <summary>What a double-click does is a setting (Settings -> General). The default cycles through ALL output devices.</summary>
        private void OnTrayDoubleClick()
        {
            switch (TrayDoubleClickAction.Normalize(_settings.General.TrayDoubleClickAction))
            {
                case TrayDoubleClickAction.OpenFlyout:
                    _flyout.ShowFlyout();
                    break;
                case TrayDoubleClickAction.NextProfile:
                    _profileManager?.ActivateNextProfile();   // the app announces the profile it switched to
                    break;
                case TrayDoubleClickAction.ToggleMicMute:
                    ToggleMicMute();
                    break;
                case TrayDoubleClickAction.OpenSettings:
                    OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case TrayDoubleClickAction.None:
                    break;
                default:
                    CycleOutputDevice();
                    break;
            }
        }

        public Action<string, EDataFlow>? ManualDeviceSwitch { get; set; }

        private void CycleOutputDevice()
        {
            var hidden = _settings.Devices.HiddenDeviceIds;
            var renders = _deviceService.GetActiveDevices(EDataFlow.eRender)
                .Where(d => !d.IsHidden && !hidden.Contains(d.Id)).ToList();
            var currentDefault = _deviceService.GetDefaultDevice(EDataFlow.eRender);
            var next = DeviceCycler.Next(renders, currentDefault?.Id);
            if (next == null) return;

            if (ManualDeviceSwitch != null) ManualDeviceSwitch(next.Id, EDataFlow.eRender);
            else
            {
                DeviceSwitch.SetOutput(_deviceService, next.Id, _settings.Devices.KeepCommunicationsLinked);
                _osdService.ShowDeviceSwitch(next.DisplayName, true);
            }
        }

        private void PopulateSleepMenu()
        {
            _sleepMenuItem.Items.Clear();
            foreach (int minutes in new[] { 15, 30, 45, 60 })
            {
                int m = minutes;
                var item = new MenuItem { Header = Loc.Format("Sleep_Minutes", m) };
                item.Click += (s, e) => SleepTimerRequested?.Invoke(this, new SleepTimerRequest(m, false));
                _sleepMenuItem.Items.Add(item);
            }

            var endOfTrack = new MenuItem { Header = Loc.Get("Sleep_EndOfTrack") };
            endOfTrack.Click += (s, e) => SleepTimerRequested?.Invoke(this, new SleepTimerRequest(0, true));
            _sleepMenuItem.Items.Add(endOfTrack);

            if (IsSleepTimerActive?.Invoke() == true)
            {
                _sleepMenuItem.Items.Add(new Separator());
                var cancel = new MenuItem { Header = Loc.Get("Sleep_Cancel") };
                cancel.Click += (s, e) => SleepTimerRequested?.Invoke(this, new SleepTimerRequest(0, false));
                _sleepMenuItem.Items.Add(cancel);
            }
        }

        private void PopulateOverlaysMenu()
        {
            _overlaysMenuItem.Items.Clear();
            var island = _settings.DynamicIsland;

            _overlaysMenuItem.Items.Add(CreateOverlayToggleItem("Tray_ToggleDynamicIsland", island.Enabled, v => island.Enabled = v));
            _overlaysMenuItem.Items.Add(CreateOverlayToggleItem("Tray_ToggleSideEdge", island.SideEdgeNotchEnabled, v => island.SideEdgeNotchEnabled = v));
            _overlaysMenuItem.Items.Add(CreateOverlayToggleItem("Tray_ToggleStreamerHud", island.StreamerGlassHudEnabled, v => island.StreamerGlassHudEnabled = v));
            _overlaysMenuItem.Items.Add(CreateOverlayToggleItem("Tray_ToggleTaskbarSpectrum", island.TaskbarSpectrumDockEnabled, v => island.TaskbarSpectrumDockEnabled = v));
            _overlaysMenuItem.Items.Add(CreateOverlayToggleItem("Tray_ToggleRoundedCorners", island.RoundedScreenCornersEnabled, v => island.RoundedScreenCornersEnabled = v));

            if (island.StreamerHudClickThrough)
            {
                _overlaysMenuItem.Items.Add(new Separator());
                var unlockItem = new MenuItem { Header = Loc.Get("Tray_UnlockStreamerHud") };
                unlockItem.Click += (_, _) => UnlockStreamerHudRequested?.Invoke(this, EventArgs.Empty);
                _overlaysMenuItem.Items.Add(unlockItem);
            }

            _overlaysMenuItem.Items.Add(new Separator());
            var replayItem = new MenuItem { Header = Loc.Get("Tray_ReplayOnboarding") };
            replayItem.Click += (_, _) => ReplayOnboardingRequested?.Invoke(this, EventArgs.Empty);
            _overlaysMenuItem.Items.Add(replayItem);
        }

        private MenuItem CreateOverlayToggleItem(string locKey, bool isChecked, Action<bool> setter)
        {
            var item = new MenuItem
            {
                Header = Loc.Get(locKey),
                IsCheckable = true,
                IsChecked = isChecked
            };
            item.Click += (_, _) =>
            {
                setter(item.IsChecked);
                OverlaysSettingsChanged?.Invoke(this, EventArgs.Empty);
            };
            return item;
        }

        public void PopulateProfilesMenu()
        {
            if (!_trayIcon.Dispatcher.CheckAccess())
            {
                _trayIcon.Dispatcher.BeginInvoke(PopulateProfilesMenu);
                return;
            }

            _profilesMenuItem.Items.Clear();
            var profiles = _profileManager?.Profiles ?? [];

            if (profiles.Count == 0)
            {
                _profilesMenuItem.Items.Add(new MenuItem
                {
                    Header = Loc.Get("Tray_NoProfiles"),
                    IsEnabled = false
                });
                return;
            }

            string? activeId = _profileManager?.ActiveProfile?.Id;
            foreach (var profile in profiles)
            {
                if (profile == null) continue;
                string displayName = profile.Name?.Replace("_", "__") ?? "(Unnamed)";
                string pid = profile.Id ?? string.Empty;

                var item = new MenuItem
                {
                    Header = displayName,
                    IsCheckable = true,
                    IsChecked = !string.IsNullOrEmpty(pid) && string.Equals(pid, activeId, StringComparison.OrdinalIgnoreCase),
                    Tag = pid
                };
                item.Click += (s, e) =>
                {
                    if (!string.IsNullOrEmpty(pid))
                    {
                        _profileManager?.ActivateProfile(pid);
                    }
                };
                _profilesMenuItem.Items.Add(item);
            }
        }

        private void OnActiveProfileChanged(object? sender, AudioProfile? activeProfile)
        {
            _trayIcon.Dispatcher.InvokeAsync(() =>
            {
                string? activeId = activeProfile?.Id;
                foreach (var obj in _profilesMenuItem.Items)
                {
                    if (obj is MenuItem item && item.Tag is string pid)
                    {
                        item.IsChecked = string.Equals(pid, activeId, StringComparison.OrdinalIgnoreCase);
                    }
                }
            });
        }

        private void OnDeviceVolumeChanged(object? sender, (string DeviceId, float Volume, bool IsMuted) e)
        {
            UpdateDynamicTrayIcon();
        }

        private void OnDefaultDeviceChanged(object? sender, (string DeviceId, ERole Role) e)
        {
            UpdateDynamicTrayIcon();
        }

        private void OnDevicesChanged(object? sender, EventArgs e)
        {
            UpdateDynamicTrayIcon();
        }

        private void OnTrayPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Delta == 0) return;

            var defaultDev = _deviceService.GetDefaultDevice(EDataFlow.eRender);
            if (defaultDev == null) return;

            int step = _settings.General.VolumeStepPercent > 0 ? _settings.General.VolumeStepPercent : 2;
            int currentVol = (int)Math.Round(defaultDev.MasterVolume * 100f);
            int newVol = e.Delta > 0 ? Math.Min(100, currentVol + step) : Math.Max(0, currentVol - step);

            _deviceService.SetMasterVolume(defaultDev.Id, (float)newVol / 100f);
            _osdService.ShowVolume(defaultDev.DisplayName, newVol, defaultDev.IsMuted);
            UpdateDynamicTrayIcon();
        }

        public void UpdateDynamicTrayIcon(bool forceRedraw = false)
        {
            if (_disposed) return;

            if (!_settings.General.EnableDynamicTrayIcon)
            {
                _trayIcon.Dispatcher.BeginInvoke(() =>
                {
                    if (_disposed) return;
                    if (_trayIcon.IconSource == null)
                    {
                        _trayIcon.Icon = null;
                        _trayIcon.IconSource = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/QuickAudioSwitcher;component/app.ico"));
                    }
                    _trayIcon.ToolTipText = BuildTrayTooltip(null, 0, false, false);
                });
                return;
            }

            long now = Environment.TickCount64;
            if (!forceRedraw && now - Interlocked.Read(ref _lastDynamicIconUpdateTicks) < 66)
            {
                // L-1: schedule a 70ms trailing redraw so the final state is never dropped
                _trayIcon.Dispatcher.BeginInvoke(() =>
                {
                    if (!_disposed && !_iconTrailingTimer.IsEnabled)
                    {
                        _iconTrailingTimer.Start();
                    }
                });
                return;
            }
            Interlocked.Exchange(ref _lastDynamicIconUpdateTicks, now);

            var defaultRender = _deviceService.GetDefaultDevice(EDataFlow.eRender);
            var defaultCapture = _deviceService.GetDefaultDevice(EDataFlow.eCapture);

            int volumePercent = defaultRender != null ? AudioMath.AmplitudeToPercent(defaultRender.MasterVolume) : 0;
            bool isMasterMuted = defaultRender?.IsMuted ?? false;
            bool isMicMuted = defaultCapture?.IsMuted ?? false;
            bool hasConflict = _hotkeyConflicts.Count > 0;
            bool lightTaskbar = DynamicTrayIconRenderer.IsLightTaskbar();
            bool highContrast = SystemParameters.HighContrast;

            lock (_iconLock)
            {
                if (!forceRedraw &&
                    _currentDynamicIcon != null &&
                    volumePercent == _lastRenderedVolume &&
                    isMasterMuted == _lastRenderedMasterMute &&
                    isMicMuted == _lastRenderedMicMute &&
                    hasConflict == _lastRenderedConflict &&
                    lightTaskbar == _lastRenderedLightTheme &&
                    highContrast == _lastRenderedHighContrast)
                {
                    return;
                }

                _lastRenderedVolume = volumePercent;
                _lastRenderedMasterMute = isMasterMuted;
                _lastRenderedMicMute = isMicMuted;
                _lastRenderedConflict = hasConflict;
                _lastRenderedLightTheme = lightTaskbar;
                _lastRenderedHighContrast = highContrast;
            }

            try
            {
                var newIcon = DynamicTrayIconRenderer.Render(
                    volumePercent,
                    isMasterMuted,
                    isMicMuted,
                    _settings.General.ShowMicMuteBadgeOnTray,
                    size: 0,
                    hasHotkeyConflict: hasConflict,
                    isLightTaskbarOverride: lightTaskbar,
                    isHighContrastOverride: highContrast);

                Icon? oldIcon = null;
                lock (_iconLock)
                {
                    oldIcon = _currentDynamicIcon;
                    _currentDynamicIcon = newIcon;
                }

                _trayIcon.Dispatcher.BeginInvoke(() =>
                {
                    if (_disposed)
                    {
                        newIcon.Dispose();
                        return;
                    }
                    _trayIcon.IconSource = null;
                    _trayIcon.Icon = newIcon;
                    _trayIcon.ToolTipText = BuildTrayTooltip(defaultRender, volumePercent, isMasterMuted, isMicMuted);

                    // Safely dispose old icon after new icon is assigned in UI
                    oldIcon?.Dispose();
                });
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private string BuildTrayTooltip(AudioDeviceInfo? defaultRender, int volumePercent, bool isMasterMuted, bool isMicMuted)
        {
            string renderName = defaultRender?.DisplayName ?? Loc.Get("Common_Speakers");
            string micStatus = Loc.Get(isMicMuted ? "Common_Muted" : "Common_On");
            string volText = isMasterMuted ? Loc.Get("Common_Muted") : $"{volumePercent}%";
            string baseTip = Loc.Format("Tray_StatusTooltip", renderName, volText, micStatus);

            var conflicts = _hotkeyConflicts;
            if (conflicts.Count > 0)
            {
                string conflictSuffix = conflicts.Count == 1
                    ? Loc.Format("Hotkey_ConflictTraySingleFormat", conflicts[0].KeyCombination)
                    : Loc.Format("Hotkey_ConflictTrayTooltipFormat", conflicts.Count);
                baseTip = $"{baseTip}\n⚠ {conflictSuffix}";
            }

            return baseTip.Length <= MaxTooltipLength
                ? baseTip
                : baseTip[..(MaxTooltipLength - 1)] + "…";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _iconTrailingTimer.Stop();
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

            _deviceService.DeviceVolumeChanged -= OnDeviceVolumeChanged;
            _deviceService.DefaultDeviceChanged -= OnDefaultDeviceChanged;
            _deviceService.DevicesChanged -= OnDevicesChanged;

            if (_profileManager != null)
            {
                _profileManager.ActiveProfileChanged -= OnActiveProfileChanged;
            }

            lock (_iconLock)
            {
                _currentDynamicIcon?.Dispose();
                _currentDynamicIcon = null;
            }

            _hwndSource?.RemoveHook(WndProc);
            _hwndSource?.Dispose();
            _trayIcon.Dispose();
        }

        private class RelayCommand : ICommand
        {
            private readonly Action<object?> _execute;
            public RelayCommand(Action<object?> execute) => _execute = execute;
            public bool CanExecute(object? parameter) => true;
            public void Execute(object? parameter) => _execute(parameter);
            public event EventHandler? CanExecuteChanged { add { } remove { } }
        }
    }
}
