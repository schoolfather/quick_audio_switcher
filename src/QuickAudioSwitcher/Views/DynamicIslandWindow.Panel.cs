using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;
using Button = System.Windows.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;
using Image = System.Windows.Controls.Image;

namespace QuickAudioSwitcher.Views
{
    /// <summary>
    /// 1:1 Bloom Dynamic Island expanded panels:
    ///  1. Command Center (392px): 2x2 Pill Tiles (Wi-Fi, Output, Bluetooth, Notch Mode) + Inline Sub-Panels,
    ///     6 Circular Quick Actions, Master Volume + Inline Per-App Mixer (Peak Meters + App Route Pill) + Chat-Mix Drawer,
    ///     Display Brightness, Audio Studio Bar (Auto-Duck, Spatial 3D, Safe Vol &amp; Mic), and 10s Pro Surfaces Preview CTA.
    ///  2. Calendar &amp; Pomodoro Timer Split View (404px): Interactive Monthly Calendar + Odometer Pomodoro Timer + Focus Mute &amp; Sleep Fade.
    ///  3. Connected Audio Devices (392px): 1-Click Audio Profiles Bar + Playback &amp; Recording devices with battery rings &amp; favorites.
    ///  4. Music Player (Classic 392px &amp; Compact layouts) with blurred ambient glow.
    /// </summary>
    public partial class DynamicIslandWindow
    {
        private enum NotchTab { CommandCenter, Calendar, Devices, Media }

        private static readonly NotchTab[] ToolPanels = [NotchTab.Devices, NotchTab.CommandCenter, NotchTab.Calendar, NotchTab.Media];

        private const double CommandCenterWidth = 416;
        private const double CalendarPanelWidth = 424;
        private const double DevicesPanelWidth = 416;
        private const double ClassicMediaPanelWidth = 416;
        private const double CompactMediaPanelWidth = 348;
        private const double PanelMaxHeight = 620, PanelRadius = 24, WindowRestHeight = 180, WindowPanelHeight = 660;
        private const double MixerTrackHeight = 76;

        private sealed record PanelRow(string Id, EDataFlow Flow, string Name, bool IsHidden);

        private sealed class MixerTileRefs
        {
            public required string GroupKey;
            public required FrameworkElement TrackHost;
            public required Border Fill;
            public required Border PeakBar;
            public required TextBlock PercentFlash;
            public bool IsMuted;
            public float Volume;
            public double PeakLevel;
        }

        private readonly List<Border> _panelRows = [];
        private readonly AudioTabState _audioTabState = new();
        private sealed record DetailMeterEntry(string DeviceId, Border Bar, FrameworkElement Host);
        private readonly List<DetailMeterEntry> _detailMeterBars = [];
        private readonly List<string> _detailMonitoredDeviceIds = [];
        private readonly Dictionary<string, MixerTileRefs> _mixerTiles = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _pendingSessionVolumes = new(StringComparer.OrdinalIgnoreCase);
        private readonly DispatcherTimer _sessionWriteTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
        private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
        private readonly DispatcherTimer _proBannerTimer = new() { Interval = TimeSpan.FromMilliseconds(3200) };

        private NotchTab _activeTab = NotchTab.Devices;
        private NotchTab? _requestedOpenTab;
        private int _panelIndex = -1;
        private bool _showAllDevices, _menuOpen;
        private bool _appMixerOpen, _mixerBalanceTabOpen, _wifiSubOpen, _btSubOpen, _powerSubOpen, _audioStudioSubOpen, _notifSubOpen;
        private sealed record IslandActivityEntry(SymbolRegular Icon, string Title, string Detail, Brush Tone, DateTime TimeLocal);
        private readonly List<IslandActivityEntry> _activityLog = new(24);
        private int _unreadActivityCount;
        private nint _previousForeground;
        private string? _previousForegroundProcessName;
        private System.Windows.Controls.TextBox? _renameBox;
        private bool _isEditingTimer;
        private bool _isEditingNote;
        private bool _suppressNoteChange;
        private DateTime _selectedCalendarDate = DateTime.Today;
        private bool _draggingNotchSeek, _draggingNotchVol, _draggingRowVolume, _draggingChatMix, _draggingStereoBalance, _draggingBrightness;
        private int _previousBrightness = 80;
        private int _lastBrightnessPercent = 80;
        private string? _draggingTileKey;
        private Point _tileDragStart;
        private bool _tileDragged;
        private readonly object _islandChatMixLock = new();
        private float? _pendingIslandChatMix;
        private bool _islandChatMixWriterRunning;
        private readonly object _islandBalanceLock = new();
        private (string DeviceId, float Balance)? _pendingIslandBalance;
        private bool _islandBalanceWriterRunning;
        private Border? _calendarTodayCell;

        // Calendar & Pomodoro state (+ Pro Focus Mute & Sleep Fade)
        private DateTime _calendarMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
        private int _timerDurationSeconds = 25 * 60;
        private int _timerRemainingSeconds;
        private bool _timerRunning;
        private bool _timerFinished;
        private bool _focusMuteSystemSounds;
        private bool _focusMutedApplied;
        private bool _pomodoroSleepFade;

        private enum FeedbackTone { On, Off, Accent, Pro }

        // 1-click Audio Do Not Disturb / Night Mode state
        private bool _audioDndActive;
        private bool _preDndSystemSoundsMuted;
        private float? _preDndMasterVolume;
        private string? _preDndDeviceId;
        private bool _bannerIsProPrompt;
        private bool _proPreviewActive;

        /// <summary>True while the 1-click Audio Do Not Disturb (Moon) mode is active on the Dynamic Island.</summary>
        public bool IsAudioDndActive => _audioDndActive;

        [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hWnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

        /// <summary>The user chose "Settings" in the panel.</summary>
        public event Action? OpenSettingsRequested;
        /// <summary>The user clicked the Flyout quick-action button on the island.</summary>
        public event Action? ToggleFlyoutRequested;
        /// <summary>The panel changed settings (favourites, notch mode, media layout, audio studio): the owner should save them.</summary>
        public event Action? SettingsEdited;

        private void InitializePanel()
        {
            Deactivated += (_, _) =>
            {
                if (_mode == Mode.Panel && !_proPreviewActive && !_menuOpen && _renameBox == null && !_isEditingTimer && !_isEditingNote) CloseDevicePanel();
            };
            PreviewKeyDown += OnPanelKeyDown;
            Pill.MouseLeftButtonUp += (_, e) =>
            {
                if (e.Handled || _mode is not (Mode.Rest or Mode.Compact or Mode.Peek or Mode.Event)) return;
                _machine.Click(DateTime.UtcNow);
                ArmMachineTimer();
            };

            PanelPanel.MouseWheel += (_, e) =>
            {
                if (_mode != Mode.Panel || e.Delta == 0) return;
                if (MixerScroll.IsMouseOver || ProfilesBar.IsMouseOver || PanelScroll.IsMouseOver ||
                    TimerClockBtn.IsMouseOver || TimerEditBox.IsMouseOver)
                {
                    return;
                }
                CycleToolPanel(e.Delta > 0 ? -1 : 1);
                e.Handled = true;
            };

            ProfilesBar.PreviewMouseWheel += (_, e) =>
            {
                if (e.Delta == 0) return;
                ProfilesBar.ScrollToHorizontalOffset(ProfilesBar.HorizontalOffset - e.Delta * 0.5);
                e.Handled = true;
            };
            AudioCompactChipsScroll.PreviewMouseWheel += (_, e) =>
            {
                if (e.Delta == 0) return;
                AudioCompactChipsScroll.ScrollToHorizontalOffset(AudioCompactChipsScroll.HorizontalOffset - e.Delta * 0.5);
                e.Handled = true;
            };
            TabBtnDevices.PreviewKeyDown += (_, e) =>
            {
                if (_activeTab == NotchTab.Devices && (e.Key == Key.Enter || e.Key == Key.Space))
                {
                    e.Handled = true;
                    ToggleAudioTabDetail();
                }
            };

            TitleMarqueeHost.SizeChanged += (_, _) => UpdateTitleMarquee();
            TabBtnCommandCenter.MouseRightButtonUp += (_, e) => { e.Handled = true; PerformFullSync(); };
            NotchVolTrack.SizeChanged += (_, _) => UpdateNotchVolume();
            NotchMediaVolTrack.SizeChanged += (_, _) => UpdateNotchVolume();
            AudioCompactVolTrack.SizeChanged += (_, _) => UpdateNotchVolume();
            CcBrightnessTrack.SizeChanged += (_, _) => UpdateBrightnessUi();
            ChatMixTrackHit.SizeChanged += (_, _) => UpdateChatMixUi();
            StereoBalanceTrackHit.SizeChanged += (_, _) => UpdateStereoBalanceUi();
            PowerBatteryTrack.SizeChanged += (_, _) => { if (_powerSubOpen) UpdatePowerSubPanel(); };
            PowerCpuTrack.SizeChanged += (_, _) => { if (_powerSubOpen) UpdatePowerTelemetry(); };

            _sessionWriteTimer.Tick += (_, _) =>
            {
                try { FlushPendingSessionVolumes(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            };

            _proBannerTimer.Tick += (_, _) =>
            {
                try
                {
                    _proBannerTimer.Stop();
                    ProUpgradeBanner.Visibility = Visibility.Collapsed;
                    ProUnlockActionBtn.Visibility = Visibility.Collapsed;
                    if (_mode == Mode.Panel)
                    {
                        Morph(CurrentPanelWidth(), PanelPixelHeight(), PanelRadius, PanelPanel);
                    }
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            };

            _clockTimer.Tick += (_, _) =>
            {
                try { OnClockAndPomodoroTick(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            };
            _clockTimer.Start();
            UpdateTopClockAndTimerUi();
            BuildCalendarGrid();
            UpdatePomodoroUi();
            RefreshProBadgesUi();

            Closed += (_, _) =>
            {
                StopSpringLoop();
                _hoverEnterTimer.Stop();
                _hoverOpenPanelTimer.Stop();
                _hoverLeaveTimer.Stop();
                _panelLeaveTimer.Stop();
                _clockTimer.Stop();
                _sessionWriteTimer.Stop();
                _proBannerTimer.Stop();
                if (_focusMutedApplied) ApplyFocusMute(false);
            };
        }

        // ------------------------------------------------------------------ Soft Pro Gating & Inline Unlock Prompt

        private static string LocalizedFeatureName(ProFeature feature, string? customLabel)
        {
            if (!string.IsNullOrWhiteSpace(customLabel)) return customLabel;
            return feature switch
            {
                ProFeature.PerAppMixer => Loc.Get("Pro_FeaturePerAppMixer"),
                ProFeature.AutoSwitchProfiles => Loc.Get("Pro_FeatureAutoSwitchProfiles"),
                ProFeature.AudioStudio => Loc.Get("Pro_FeatureAudioStudio"),
                ProFeature.ChatMix => Loc.Get("Pro_FeatureChatMix"),
                _ => Loc.Get("Pro_FeatureAudioStudio")
            };
        }

        private bool EnsureProFeature(ProFeature feature, string? customLabel = null)
        {
            if (IsProUnlocked) return true;
            if (_license != null && _license.TryConsumeFreeUse(feature))
            {
                int remaining = _license.GetRemainingFreeUses(feature);
                ShowBannerFeedback(Loc.Format("Pro_FreeTriesLeftFormat", remaining), FeedbackTone.Accent);
                return true;
            }
            ShowProUpgradeBanner(LocalizedFeatureName(feature, customLabel));
            return false;
        }

        private void ShowProUpgradeBanner(string featureName)
        {
            _bannerIsProPrompt = true;
            PlayUiCue(ToggleCueKind.Off);
            ShowBannerFeedback(Loc.Format("Pro_SoftUnlockMessageFormat", featureName), FeedbackTone.Pro);
        }

        private void OnProUnlockActionClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            _proBannerTimer.Stop();
            ProUpgradeBanner.Visibility = Visibility.Collapsed;
            ProUnlockActionBtn.Visibility = Visibility.Collapsed;
            OpenPaywallRequested?.Invoke();
        }

        private void OnProUpgradeBannerClicked(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_bannerIsProPrompt)
            {
                _proBannerTimer.Stop();
                ProUpgradeBanner.Visibility = Visibility.Collapsed;
                ProUnlockActionBtn.Visibility = Visibility.Collapsed;
                OpenPaywallRequested?.Invoke();
            }
            else
            {
                _proBannerTimer.Stop();
                ProUpgradeBanner.Visibility = Visibility.Collapsed;
                ProUnlockActionBtn.Visibility = Visibility.Collapsed;
                if (_mode == Mode.Panel)
                {
                    Morph(CurrentPanelWidth(), PanelPixelHeight(), PanelRadius, PanelPanel);
                }
            }
        }

        private void PlayUiCue(ToggleCueKind kind)
        {
            if (_settings?.Osd.PlayAudioCueOnSwitch == false) return;
            BloomSystemService.PlayToggleCue(kind);
        }

        private static void PulseControl(UIElement? element)
        {
            if (element == null || !SystemParameters.ClientAreaAnimation) return;

            element.RenderTransformOrigin = new Point(0.5, 0.5);
            ScaleTransform? st = element.RenderTransform as ScaleTransform;
            if (st == null || st.IsFrozen)
            {
                if (element.RenderTransform is TransformGroup tg && !tg.IsFrozen)
                {
                    st = tg.Children.OfType<ScaleTransform>().FirstOrDefault(t => !t.IsFrozen);
                    if (st == null)
                    {
                        st = new ScaleTransform(1, 1);
                        tg.Children.Add(st);
                    }
                }
                else
                {
                    st = new ScaleTransform(1, 1);
                    element.RenderTransform = st;
                }
            }

            var animX = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            animX.KeyFrames.Add(new EasingDoubleKeyFrame(0.92, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(55)))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
            animX.KeyFrames.Add(new EasingDoubleKeyFrame(1.05, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(135)))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
            animX.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(220)))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });

            var animY = animX.Clone();
            st.BeginAnimation(ScaleTransform.ScaleXProperty, animX);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, animY);
            st.ScaleX = 1.0;
            st.ScaleY = 1.0;
        }

        private void NotifyToggleFeedback(UIElement? control, string featureLabel, bool isOn)
        {
            PulseControl(control);
            PlayUiCue(isOn ? ToggleCueKind.On : ToggleCueKind.Off);
            ShowBannerFeedback(
                Loc.Format(isOn ? "Island_ToggleOnFormat" : "Island_ToggleOffFormat", featureLabel),
                isOn ? FeedbackTone.On : FeedbackTone.Off);
        }

        private void RefreshProBadgesUi()
        {
            // Soft Pro Paywall: never show permanent amber "PRO" lock badges on cards.
            CcMixerProBadge.Visibility = Visibility.Collapsed;
            MixerProBadge.Visibility = Visibility.Collapsed;
            CcAudioStudioProBadge.Visibility = Visibility.Collapsed;
            AudioStudioSubProBadge.Visibility = Visibility.Collapsed;
            BtnPreviewProSurfaces.Visibility = Visibility.Collapsed;
            TimerProBadge.Visibility = Visibility.Collapsed;
            DevicesProfilesProBadge.Visibility = Visibility.Collapsed;

            if (IsProUnlocked && _bannerIsProPrompt && ProUpgradeBanner.Visibility == Visibility.Visible)
            {
                _proBannerTimer.Stop();
                ProUpgradeBanner.Visibility = Visibility.Collapsed;
                ProUnlockActionBtn.Visibility = Visibility.Collapsed;
            }

            if (_mode == Mode.Panel)
            {
                if (_activeTab == NotchTab.CommandCenter) UpdateAudioStudioUi();
                else if (_activeTab == NotchTab.Calendar) UpdatePomodoroUi();
                else if (_activeTab == NotchTab.Devices) BuildProfilesBar();
            }
        }

        /// <summary>Opens the expanded notch as a click would. Public for the snapshot tool.</summary>
        public void ExpandPanel()
        {
            _machine.Click(DateTime.UtcNow);
            ArmMachineTimer();
        }

        private void OpenNotchView(NotchTab tab)
        {
            _requestedOpenTab = tab;
            if (_mode == Mode.Panel)
            {
                _requestedOpenTab = null;
                SwitchNotchTab(tab);
            }
            else
            {
                _machine.Click(DateTime.UtcNow);
                ArmMachineTimer();
            }
        }

        /// <summary>Opens the expanded notch on the Controls tab with an unobtrusive countdown chip for the 10s Pro preview.</summary>
        public void StartProPreview(int secondsRemaining)
        {
            if (_isClosed) return;
            try
            {
                _proPreviewActive = true;
                ProPreviewChipText.Text = Loc.Format("Island_ProPreviewChipFormat", Math.Max(1, secondsRemaining));
                ProPreviewChip.Visibility = Visibility.Visible;
                OpenNotchView(NotchTab.CommandCenter);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        /// <summary>Updates the unobtrusive Pro preview countdown chip inside the expanded notch.</summary>
        public void UpdateProPreviewCountdown(int secondsRemaining)
        {
            if (_isClosed || !_proPreviewActive) return;
            try
            {
                ProPreviewChipText.Text = Loc.Format("Island_ProPreviewChipFormat", Math.Max(1, secondsRemaining));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        /// <summary>Ends the 10s Pro preview, smoothly collapses the notch, and optionally shows an inline dismissible Unlock Pro prompt.</summary>
        public void EndProPreview(bool showUnlockPrompt)
        {
            if (_isClosed) return;
            try
            {
                bool wasActive = _proPreviewActive;
                _proPreviewActive = false;
                ProPreviewChip.Visibility = Visibility.Collapsed;

                if (_mode == Mode.Panel)
                {
                    CloseDevicePanel();
                }

                if (wasActive && showUnlockPrompt && !IsProUnlocked)
                {
                    ShowProPreviewUnlockPrompt();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void CloseDevicePanel()
        {
            _proPreviewActive = false;
            ProPreviewChip.Visibility = Visibility.Collapsed;
            _wifiSubOpen = false;
            _btSubOpen = false;
            _powerSubOpen = false;
            _audioStudioSubOpen = false;
            _notifSubOpen = false;
            _machine.ClosePanel();
            ArmMachineTimer();
        }

        private NotchTab ParseDefaultTab()
        {
            if (_requestedOpenTab.HasValue)
            {
                var req = _requestedOpenTab.Value;
                _requestedOpenTab = null;
                return req;
            }

            string raw = _settings.DynamicIsland.DefaultExpandedTab ?? "Devices";
            if (string.Equals(raw, "Devices", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "Audio", StringComparison.OrdinalIgnoreCase))
            {
                return NotchTab.Devices;
            }
            if (string.Equals(raw, "Controls", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "CommandCenter", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "Mixer", StringComparison.OrdinalIgnoreCase))
            {
                return NotchTab.CommandCenter;
            }
            if (string.Equals(raw, "Calendar", StringComparison.OrdinalIgnoreCase)) return NotchTab.Calendar;
            if (string.Equals(raw, "Media", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "Music", StringComparison.OrdinalIgnoreCase))
            {
                return NotchTab.Media;
            }
            return NotchTab.Devices;
        }

        private double CurrentPanelWidth() => _activeTab switch
        {
            NotchTab.CommandCenter => CommandCenterWidth,
            NotchTab.Calendar => CalendarPanelWidth,
            NotchTab.Devices => DevicesPanelWidth,
            NotchTab.Media => IsCompactMediaLayout ? CompactMediaPanelWidth : ClassicMediaPanelWidth,
            _ => CommandCenterWidth
        };

        private bool IsCompactMediaLayout =>
            string.Equals(_settings.DynamicIsland.MediaLayout, "compact", StringComparison.OrdinalIgnoreCase);

        private UIElement ActiveTabElement() => _activeTab switch
        {
            NotchTab.CommandCenter => TabCommandCenterView,
            NotchTab.Calendar => TabCalendarView,
            NotchTab.Devices => TabDevicesView,
            NotchTab.Media => TabMediaView,
            _ => TabCommandCenterView
        };

        private double PanelPixelHeight()
        {
            double availW = Math.Max(200, CurrentPanelWidth() - 24);
            PanelHeader.Measure(new Size(availW, double.PositiveInfinity));
            double headerH = PanelHeader.DesiredSize.Height > 0 ? PanelHeader.DesiredSize.Height : 32;

            double bannerH = 0;
            if (ProUpgradeBanner.Visibility == Visibility.Visible)
            {
                ProUpgradeBanner.Measure(new Size(availW, double.PositiveInfinity));
                bannerH = ProUpgradeBanner.DesiredSize.Height > 0 ? ProUpgradeBanner.DesiredSize.Height : 30;
            }

            var activeEl = ActiveTabElement();
            activeEl.Measure(new Size(availW, double.PositiveInfinity));
            double contentH = activeEl.DesiredSize.Height;

            double fallbackH = _activeTab switch
            {
                NotchTab.CommandCenter => _appMixerOpen
                    ? (_mixerBalanceTabOpen ? 196 : Math.Clamp(98 + Math.Max(1, _mixerTiles.Count) * 62, 182, 304))
                    : _audioStudioSubOpen
                        ? 304
                        : _notifSubOpen
                            ? 248
                            : _powerSubOpen
                                ? 210
                                : (_wifiSubOpen || _btSubOpen)
                                    ? 234
                                    : 266,
                NotchTab.Calendar => 274,
                NotchTab.Media => IsCompactMediaLayout ? 174 : 214,
                _ => _audioTabState.IsExpanded
                    ? Math.Clamp(44 + (DevicesProfilesSection.Visibility == Visibility.Visible ? 52 : 0) + 2 * 26 + _panelRows.Count * 54 + 44, 188, PanelMaxHeight)
                    : 152
            };

            double measured = contentH > 10 ? (headerH + bannerH + contentH + 20) : (fallbackH + bannerH);
            if (_activeTab == NotchTab.Devices && !_audioTabState.IsExpanded && contentH > 10)
            {
                return Math.Clamp(measured, 146, PanelMaxHeight);
            }
            if ((_activeTab == NotchTab.Devices || _activeTab == NotchTab.Media) && contentH > 10)
            {
                return Math.Clamp(measured, 155, PanelMaxHeight);
            }
            if (_activeTab == NotchTab.CommandCenter && (_powerSubOpen || _appMixerOpen || _audioStudioSubOpen || _notifSubOpen) && contentH > 10)
            {
                return Math.Clamp(measured, 176, 360);
            }
            return Math.Clamp(Math.Max(measured, fallbackH + bannerH), 155, PanelMaxHeight);
        }

        /// <summary>Called by the state machine when it enters Panel.</summary>
        private void OpenPanelUi()
        {
            _mode = Mode.Panel;
            _hoverEnterTimer.Stop();
            _hoverOpenPanelTimer.Stop();
            _hoverLeaveTimer.Stop();
            _panelLeaveTimer.Stop();
            _hoverTelemetryActive = false;
            _hoverPreExpandActive = false;
            _previousForeground = GetForegroundWindow();
            _previousForegroundProcessName = TryGetProcessNameFromHwnd(_previousForeground);
            _activeTab = ParseDefaultTab();
            SwitchNotchTab(_activeTab, morph: false);

            nint hwnd = new WindowInteropHelper(this).EnsureHandle();
            int ex = Win32Native.GetWindowLong(hwnd, Win32Native.GWL_EXSTYLE);
            Win32Native.SetWindowLong(hwnd, Win32Native.GWL_EXSTYLE, ex & ~Win32Native.WS_EX_NOACTIVATE);
            Height = WindowPanelHeight;
            Morph(CurrentPanelWidth(), PanelPixelHeight(), PanelRadius, PanelPanel);
            try { Activate(); } catch (InvalidOperationException) { }
            PanelPanel.Focus();
        }

        /// <summary>Called when the state machine leaves Panel: give the focus back and shrink the window.</summary>
        private void ClosePanelUi()
        {
            _panelLeaveTimer.Stop();
            if (_isEditingTimer) FinishTimerEdit(commit: false);
            if (_isEditingNote) CommitCalendarNote();
            _renameBox = null;
            _wifiSubOpen = false;
            _btSubOpen = false;
            _powerSubOpen = false;
            _appMixerOpen = false;
            _audioStudioSubOpen = false;
            _notifSubOpen = false;
            _sessionWriteTimer.Stop();
            FlushPendingSessionVolumes();
            StopDetailRowPeakMonitoring();
            nint hwnd = new WindowInteropHelper(this).EnsureHandle();
            int ex = Win32Native.GetWindowLong(hwnd, Win32Native.GWL_EXSTYLE);
            Win32Native.SetWindowLong(hwnd, Win32Native.GWL_EXSTYLE, ex | Win32Native.WS_EX_NOACTIVATE);
            if (_previousForeground != 0 && GetForegroundWindow() == hwnd) SetForegroundWindow(_previousForeground);
            Height = WindowRestHeight;
        }

        private void SwitchNotchTab(NotchTab tab, bool morph = true)
        {
            ScheduleMinimalRefresh();
            // Direction of travel, so the new tab glides in from the side it sits on (like a macOS segmented control).
            int fromIdx = Array.IndexOf(ToolPanels, _activeTab);
            int toIdx = Array.IndexOf(ToolPanels, tab);
            double enterFromX = fromIdx < 0 || toIdx < 0 || fromIdx == toIdx ? 10 : (toIdx > fromIdx ? 16 : -16);
            _activeTab = tab;
            if (tab != NotchTab.CommandCenter)
            {
                _wifiSubOpen = false;
                _btSubOpen = false;
                _powerSubOpen = false;
                _appMixerOpen = false;
                _audioStudioSubOpen = false;
                _notifSubOpen = false;
            }

            TabCommandCenterView.Visibility = tab == NotchTab.CommandCenter ? Visibility.Visible : Visibility.Collapsed;
            TabCalendarView.Visibility = tab == NotchTab.Calendar ? Visibility.Visible : Visibility.Collapsed;
            TabDevicesView.Visibility = tab == NotchTab.Devices ? Visibility.Visible : Visibility.Collapsed;
            TabMediaView.Visibility = tab == NotchTab.Media ? Visibility.Visible : Visibility.Collapsed;

            StyleMainTabButton(TabBtnCommandCenter, tab == NotchTab.CommandCenter);
            StyleMainTabButton(TabBtnCalendar, tab == NotchTab.Calendar);
            StyleMainTabButton(TabBtnDevices, tab == NotchTab.Devices);
            StyleMainTabButton(TabBtnMedia, tab == NotchTab.Media);
            TabAudioChevron.Visibility = tab == NotchTab.Devices ? Visibility.Visible : Visibility.Collapsed;
            if (tab != NotchTab.Devices)
            {
                StopDetailRowPeakMonitoring();
            }

            RefreshProBadgesUi();

            switch (tab)
            {
                case NotchTab.CommandCenter:
                    UpdateCommandCenterUi();
                    break;
                case NotchTab.Calendar:
                    BuildCalendarGrid();
                    UpdatePomodoroUi();
                    break;
                case NotchTab.Devices:
                    _audioTabState.EnterFromOtherTab(
                        _settings.DynamicIsland.RememberAudioTabExpanded,
                        _settings.DynamicIsland.LastAudioTabExpanded);
                    ApplyAudioTabMode(animate: false);
                    break;
                case NotchTab.Media:
                    _ = _nowPlaying?.RefreshNowAsync();
                    ApplyMediaLayout();
                    UpdateTimeline();
                    UpdateNotchVolume();
                    UpdateTitleMarquee();
                    break;
            }

            _timelineTimer.IsEnabled = _mode == Mode.Media || (_mode == Mode.Panel && _activeTab == NotchTab.Media);
            UpdateMeterTimer();
            UpdateAmbientGlow();
            UpdateActivityBubbles();
            UpdateTabChevrons();
            MoveTabLens(animate: morph && _mode == Mode.Panel);

            if (morph && _mode == Mode.Panel)
            {
                AnimateContentEnter(ActiveTabElement(), fromX: enterFromX);
                Morph(CurrentPanelWidth(), PanelPixelHeight(), PanelRadius, PanelPanel);
            }
        }

        /// <summary>
        /// Glass-style enter: the content slides in a few pixels, scales up from 96.5 % and comes into focus
        /// from a light blur, the way macOS panels settle. The blur is removed when it finishes so it costs nothing at rest.
        /// </summary>
        private static void AnimateContentEnter(UIElement element, double fromX = 12, double fromY = 0)
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            var scale = new ScaleTransform(0.965, 0.965);
            var translate = new TranslateTransform(fromX, fromY);
            var group = new TransformGroup();
            group.Children.Add(scale);
            group.Children.Add(translate);
            element.RenderTransformOrigin = new Point(0.5, 0.0);
            element.RenderTransform = group;

            var move = TimeSpan.FromMilliseconds(300);
            var fade = TimeSpan.FromMilliseconds(190);
            var settle = new ExponentialEase { Exponent = 5, EasingMode = EasingMode.EaseOut };
            var soft = new CubicEase { EasingMode = EasingMode.EaseOut };
            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, 0, move) { EasingFunction = settle, FillBehavior = FillBehavior.Stop });
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, move) { EasingFunction = settle, FillBehavior = FillBehavior.Stop });
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.965, 1, move) { EasingFunction = settle, FillBehavior = FillBehavior.Stop });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.965, 1, move) { EasingFunction = settle, FillBehavior = FillBehavior.Stop });
            element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, fade) { EasingFunction = soft, FillBehavior = FillBehavior.Stop });
            translate.X = 0;
            translate.Y = 0;
            scale.ScaleX = 1;
            scale.ScaleY = 1;
            element.Opacity = 1;

            var blur = new System.Windows.Media.Effects.BlurEffect
            {
                Radius = 0,
                KernelType = System.Windows.Media.Effects.KernelType.Gaussian,
                RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance
            };
            element.Effect = blur;
            var unblur = new DoubleAnimation(9, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = soft, FillBehavior = FillBehavior.Stop };
            unblur.Completed += (_, _) =>
            {
                if (ReferenceEquals(element.Effect, blur)) element.Effect = null;
            };
            blur.BeginAnimation(System.Windows.Media.Effects.BlurEffect.RadiusProperty, unblur);
        }

        // ------------------------------------------------------------------ tab strip: sliding glass lens + "tap again for details"

        private bool _tabLensHooked;
        private bool _tabLensPlaced;

        private Button TabButtonFor(NotchTab tab) => tab switch
        {
            NotchTab.CommandCenter => TabBtnCommandCenter,
            NotchTab.Calendar => TabBtnCalendar,
            NotchTab.Media => TabBtnMedia,
            _ => TabBtnDevices
        };

        /// <summary>Glides the glass lens to the active tab. Re-targets smoothly if called again mid-flight.</summary>
        private void MoveTabLens(bool animate)
        {
            try
            {
                if (!_tabLensHooked)
                {
                    _tabLensHooked = true;
                    // Tab widths change when a chevron appears or the language changes: follow them.
                    TabStrip.SizeChanged += (_, _) => MoveTabLens(animate: _mode == Mode.Panel);
                }

                var btn = TabButtonFor(_activeTab);
                if (btn.ActualWidth <= 0 || !btn.IsVisible)
                {
                    // Not laid out yet (first open): place it once layout has run.
                    Dispatcher.BeginInvoke(() => { if (btn.ActualWidth > 0) MoveTabLens(animate: false); }, DispatcherPriority.Loaded);
                    return;
                }

                double x = btn.TranslatePoint(new Point(0, 0), TabStrip).X - btn.Margin.Left;
                double w = btn.ActualWidth;
                TabLens.Margin = btn.Margin;
                TabLens.Background = IslandEdgeContour.CreateLiquidLensBrush(_accentColor);
                TabLens.BorderBrush = IslandEdgeContour.CreateLiquidLensBorderBrush(_accentColor);

                if (!animate || !_tabLensPlaced || !SystemParameters.ClientAreaAnimation)
                {
                    TabLensShift.BeginAnimation(TranslateTransform.XProperty, null);
                    TabLens.BeginAnimation(WidthProperty, null);
                    TabLensShift.X = x;
                    TabLens.Width = w;
                    if (!_tabLensPlaced)
                    {
                        _tabLensPlaced = true;
                        TabLens.BeginAnimation(OpacityProperty, SystemParameters.ClientAreaAnimation
                            ? new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140))
                            : null);
                    }
                    TabLens.Opacity = 1;
                    return;
                }

                // A touch of overshoot reads as a spring, like the macOS segmented control.
                var dur = TimeSpan.FromMilliseconds(340);
                var spring = new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut };
                TabLensShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, dur) { EasingFunction = spring });
                TabLens.BeginAnimation(WidthProperty, new DoubleAnimation(w, dur) { EasingFunction = spring });
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private bool IsCommandCenterDetailOpen =>
            _wifiSubOpen || _btSubOpen || _powerSubOpen || _appMixerOpen || _audioStudioSubOpen || _notifSubOpen;

        /// <summary>⌄ on the active tab = "tap again for details"; ⌃ = details are showing, tap again to go back.</summary>
        private void UpdateTabChevrons()
        {
            TabAudioChevron.Visibility = _activeTab == NotchTab.Devices ? Visibility.Visible : Visibility.Collapsed;

            TabControlsChevron.Visibility = _activeTab == NotchTab.CommandCenter ? Visibility.Visible : Visibility.Collapsed;
            TabControlsChevron.Text = IsCommandCenterDetailOpen ? "⌃" : "⌄";
            TabBtnCommandCenter.ToolTip = Loc.Get(IsCommandCenterDetailOpen ? "Island_TabHideDetails" : "Island_TabShowDetails");

            bool mediaDetail = !IsCompactMediaLayout;
            TabMediaChevron.Visibility = _activeTab == NotchTab.Media ? Visibility.Visible : Visibility.Collapsed;
            TabMediaChevron.Text = mediaDetail ? "⌃" : "⌄";
            TabBtnMedia.ToolTip = Loc.Get(mediaDetail ? "Island_TabHideDetails" : "Island_TabShowDetails");
        }

        /// <summary>Small press "squish" on a tab so every tap gets tactile feedback.</summary>
        private static void PulseTabButton(Button btn)
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            if (btn.RenderTransform is not ScaleTransform st || st.IsFrozen)
            {
                st = new ScaleTransform(1, 1);
                btn.RenderTransformOrigin = new Point(0.5, 0.5);
                btn.RenderTransform = st;
            }
            var dur = TimeSpan.FromMilliseconds(260);
            var ease = new BackEase { Amplitude = 0.45, EasingMode = EasingMode.EaseOut };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.9, 1.0, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
            st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.9, 1.0, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        }

        /// <summary>Controls tab tapped again: open the per-app mixer (the detailed view), or go back to the main grid.</summary>
        private void ToggleCommandCenterDetail()
        {
            if (IsCommandCenterDetailOpen)
            {
                CloseCommandCenterSubPanels();
            }
            else
            {
                OpenMixerSubPanel();
            }
            UpdateTabChevrons();
        }

        /// <summary>Music tab tapped again: switch between the compact card and the full card (big artwork + volume).</summary>
        private void ToggleMediaDetail()
        {
            _settings.DynamicIsland.MediaLayout = IsCompactMediaLayout ? "classic" : "compact";
            SettingsEdited?.Invoke();
            ApplyMediaLayout();
            UpdateTabChevrons();
            AnimateContentEnter(TabMediaView, fromX: 0, fromY: IsCompactMediaLayout ? -8 : 8);
            if (_mode == Mode.Panel) Morph(CurrentPanelWidth(), PanelPixelHeight(), PanelRadius, PanelPanel);
        }

        private void CycleToolPanel(int direction)
        {
            int idx = Array.IndexOf(ToolPanels, _activeTab);
            if (idx < 0) idx = 0; // default to Audio
            int nextIdx = (idx + direction + ToolPanels.Length) % ToolPanels.Length;
            SwitchNotchTab(ToolPanels[nextIdx]);
        }

        private void StyleTabButton(Button btn, bool active)
        {
            btn.Background = active ? IslandEdgeContour.CreateLiquidLensBrush(_accentColor) : Brushes.Transparent;
            btn.BorderBrush = active ? IslandEdgeContour.CreateLiquidLensBorderBrush(_accentColor) : Brushes.Transparent;
            btn.Foreground = active ? Frozen("#FFFFFFFF") : Frozen("#A6FFFFFF");
        }

        /// <summary>The four main tabs: the active highlight is the sliding TabLens behind the strip, so the buttons stay clear.</summary>
        private void StyleMainTabButton(Button btn, bool active)
        {
            btn.Background = Brushes.Transparent;
            btn.BorderBrush = Brushes.Transparent;
            btn.Foreground = active ? Frozen("#FFFFFFFF") : Frozen("#A6FFFFFF");
            if (active && _tabLensPlaced)
            {
                TabLens.Background = IslandEdgeContour.CreateLiquidLensBrush(_accentColor);
                TabLens.BorderBrush = IslandEdgeContour.CreateLiquidLensBorderBrush(_accentColor);
            }
        }

        // First tap on a tab switches to it; tapping the tab that is already open toggles its detailed view.
        private void OnTabCommandCenterClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            PulseTabButton(TabBtnCommandCenter);
            if (_activeTab != NotchTab.CommandCenter)
            {
                SwitchNotchTab(NotchTab.CommandCenter);
                return;
            }
            ToggleCommandCenterDetail();
        }

        private void OnTabCalendarClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            PulseTabButton(TabBtnCalendar);
            if (_activeTab != NotchTab.Calendar) SwitchNotchTab(NotchTab.Calendar);
        }

        private void OnTabDevicesClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_activeTab != NotchTab.Devices)
            {
                PulseTabButton(TabBtnDevices);
                SwitchNotchTab(NotchTab.Devices);
                return;
            }
            ToggleAudioTabDetail();
        }

        private void OnTabMediaClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            PulseTabButton(TabBtnMedia);
            if (_activeTab != NotchTab.Media)
            {
                SwitchNotchTab(NotchTab.Media);
                return;
            }
            ToggleMediaDetail();
        }

        private void OnTopTimeCenterClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_timerFinished)
            {
                ResetPomodoroTimer();
                return;
            }
            if (_mode == Mode.Panel)
            {
                SwitchNotchTab(_activeTab == NotchTab.Calendar ? NotchTab.Devices : NotchTab.Calendar);
            }
            else
            {
                OpenNotchView(NotchTab.Calendar);
            }
        }

        private void OnRestAlbumArtClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            OpenNotchView(NotchTab.Media);
        }

        private async void OnRestAlbumArtRightClicked(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_nowPlaying != null) await _nowPlaying.PreviousAsync();
        }

        // ------------------------------------------------------------------ Floating Activity Bubble

        private void UpdateActivityBubbles()
        {
            bool pillShown = IsIslandEnabled && BaseAllowed && IsVisible && Visibility == Visibility.Visible &&
                             _mode != Mode.Hidden && Pill.Opacity > 0.05;

            bool timerHoldsTop = _timerRemainingSeconds > 0 || _timerFinished;
            bool showMusic = pillShown && HasActiveMedia &&
                             ((_mode == Mode.Panel && _activeTab != NotchTab.Media) ||
                              (_mode == Mode.Rest && timerHoldsTop));
            MusicBubble.Visibility = showMusic ? Visibility.Visible : Visibility.Collapsed;

            UpdateActivityBubblePositions();
        }

        private void UpdateActivityBubblePositions()
        {
            double pillW = _springRunning ? _springW : (Pill.ActualWidth > 0 ? Pill.ActualWidth : Pill.Width);
            if (double.IsNaN(pillW) || pillW <= 0) pillW = RestWidth;
            double topOffset = _settings.DynamicIsland.UseEdgeNotchStyle ? 2 : 5;

            // HorizontalAlignment="Center" shifts element center by (Margin.Left - Margin.Right) / 2.
            // To place a 34px bubble 8px outside Pill (center at +(pillW/2 + 8 + 17) = +(pillW + 50)/2):
            double shift = pillW + 54;
            MusicBubble.Margin = new Thickness(shift, topOffset, 0, 0);
        }

        private void OnMusicBubbleClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            OpenNotchView(NotchTab.Media);
        }

        // ------------------------------------------------------------------ Panel 1: Command Center (375px)

        private void UpdateCommandCenterUi()
        {
            ScheduleMinimalRefresh();
            CcMainContent.Visibility = (!_wifiSubOpen && !_btSubOpen && !_powerSubOpen && !_appMixerOpen && !_audioStudioSubOpen && !_notifSubOpen) ? Visibility.Visible : Visibility.Collapsed;
            WifiSubPanel.Visibility = _wifiSubOpen ? Visibility.Visible : Visibility.Collapsed;
            BluetoothSubPanel.Visibility = _btSubOpen ? Visibility.Visible : Visibility.Collapsed;
            PowerSubPanel.Visibility = _powerSubOpen ? Visibility.Visible : Visibility.Collapsed;
            TabMixerView.Visibility = _appMixerOpen ? Visibility.Visible : Visibility.Collapsed;
            AudioStudioSubPanel.Visibility = _audioStudioSubOpen ? Visibility.Visible : Visibility.Collapsed;
            NotifSubPanel.Visibility = _notifSubOpen ? Visibility.Visible : Visibility.Collapsed;
            UpdateTabChevrons();
            CcNotifUnreadDot.Visibility = _unreadActivityCount > 0 ? Visibility.Visible : Visibility.Collapsed;

            var snap = BloomSystemService.GetTelemetrySnapshot();

            // 1. Wi-Fi Tile & macOS Toggle Switch
            CcWifiStatusText.Text = !snap.WifiEnabled ? "Off" : snap.WifiConnected ? snap.WifiName : "On";
            CcWifiTile.Background = !snap.WifiEnabled ? Frozen("#1EFFFFFF") : snap.WifiConnected ? _accentBgSoft : FrozenAlpha(_accentColor, 0x22);
            WifiSubToggleBtn.Background = snap.WifiEnabled ? _accentBrush : Frozen("#2CFFFFFF");
            WifiSubToggleKnobX.X = snap.WifiEnabled ? 15.0 : 0.0;

            // 2. Output / Profile Tile (short friendly name + mute indicator)
            var output = PeekOutput;
            bool outputMuted = output?.IsMuted == true;
            CcOutputStatusText.Text = output == null ? Loc.Get("Island_NoDevice") : ShortOutputName(DeviceChangeDetector.NameOf(output));
            CcOutputIcon.Symbol = outputMuted
                ? SymbolRegular.SpeakerMute24
                : (output != null && DeviceKinds.IsPersonalAudio(output)
                    ? SymbolRegular.Headphones24
                    : SymbolRegular.Speaker224);
            CcOutputIcon.Foreground = outputMuted ? Red : _accentBrush;

            // 3. Bluetooth Tile & macOS Toggle Switch
            bool btEnabled = BloomSystemService.IsBluetoothRadioEnabled();
            var btDevices = _devices != null
                ? _devices.GetActiveDevices(EDataFlow.eRender)
                    .Concat(_devices.GetActiveDevices(EDataFlow.eCapture))
                    .Where(d => d.IsBluetooth || d.BatteryLevelPercent.HasValue)
                    .ToList()
                : [];
            CcBtStatusText.Text = !btEnabled
                ? "Off"
                : btDevices.Count == 1
                    ? ShortOutputName(DeviceChangeDetector.NameOf(btDevices[0]))
                    : btDevices.Count > 1
                        ? $"{btDevices.Count} {Loc.Get("Island_WifiConnected")}"
                        : "On";
            CcBtTile.Background = !btEnabled
                ? Frozen("#1EFFFFFF")
                : btDevices.Count > 0
                    ? _accentBgSoft
                    : FrozenAlpha(_accentColor, 0x22);
            BtSubToggleBtn.Background = btEnabled ? _accentBrush : Frozen("#2CFFFFFF");
            BtSubToggleKnobX.X = btEnabled ? 15.0 : 0.0;

            // 4. Notch Mode Tile (per-mode color + localized tooltip)
            string notchMode = (_settings.DynamicIsland.NotchMode ?? "fixed").ToLowerInvariant();
            CcNotchModeStatusText.Text = notchMode == "smart" ? "Smart" : notchMode == "peek" ? "Peek" : "Fixed";
            if (notchMode == "smart")
            {
                CcNotchModeTile.Background = FrozenAlpha(_accentColor, 0x2E);
                CcNotchModeIconBg.Background = FrozenAlpha(_accentColor, 0x32);
                CcNotchModeIcon.Foreground = _accentBrush;
                CcNotchModeTile.ToolTip = Loc.Get("Island_NotchModeSmartTip");
            }
            else if (notchMode == "peek")
            {
                CcNotchModeTile.Background = Frozen("#2EA78BFA");
                CcNotchModeIconBg.Background = Frozen("#32A78BFA");
                CcNotchModeIcon.Foreground = Purple;
                CcNotchModeTile.ToolTip = Loc.Get("Island_NotchModePeekTip");
            }
            else
            {
                CcNotchModeTile.Background = Frozen("#286CCB5F");
                CcNotchModeIconBg.Background = Frozen("#286CCB5F");
                CcNotchModeIcon.Foreground = Green;
                CcNotchModeTile.ToolTip = Loc.Get("Island_NotchModeFixedTip");
            }

            // 5 Bento Quick-Action Tiles (DND, Power, Mic 1-click, Alerts, Settings)
            CcBtnDnd.Background = _audioDndActive ? Frozen("#448B5CF6") : Frozen("#18FFFFFF");
            CcDndIcon.Foreground = _audioDndActive ? Frozen("#FFC4B5FD") : (Brush)FindResource("IslandText");

            var powerDetails = BloomSystemService.GetPowerDetails();
            bool ecoOrSaver = powerDetails.BatterySaverActive || powerDetails.ActivePowerMode == WindowsPowerMode.Efficiency;
            bool perfMode = powerDetails.ActivePowerMode == WindowsPowerMode.Performance;
            CcBtnBatterySaver.Background = ecoOrSaver ? Frozen("#346CCB5F") : perfMode ? Frozen("#34FF9F43") : Frozen("#18FFFFFF");
            CcBatterySaverIcon.Foreground = ecoOrSaver ? Green : perfMode ? Orange : (Brush)FindResource("IslandText");

            var defaultMic = PeekInput;
            bool micMuted = defaultMic?.IsMuted == true;
            bool micLive = !micMuted && _micWatcher?.IsMicActive == true;
            CcMicQuickIcon.Symbol = micMuted ? SymbolRegular.MicOff24 : SymbolRegular.Mic24;
            CcMicQuickIcon.Foreground = micMuted ? Red : micLive ? Green : (Brush)FindResource("IslandText");
            CcBtnMicQuick.Background = micMuted ? Frozen("#34FF453A") : micLive ? Frozen("#3430D158") : Frozen("#18FFFFFF");

            // Master Volume + Per-App Mixer + Display Brightness + Audio Studio
            UpdateNotchVolume();
            UpdateBrightnessUi();
            UpdateAudioStudioUi();

            TabMixerView.Visibility = _appMixerOpen ? Visibility.Visible : Visibility.Collapsed;
            CcBtnMixerToggle.Background = _appMixerOpen ? _accentBgMedium : Frozen("#18FFFFFF");
            CcMixerToggleIcon.Foreground = _appMixerOpen ? _accentBrush : (Brush)FindResource("IslandText");

            if (_appMixerOpen)
            {
                UpdateMixerSubTabUi();
                BuildMixerTab();
                UpdateChatMixUi();
                UpdateStereoBalanceUi();
            }

            if (_wifiSubOpen)
            {
                BuildWifiSubList();
            }

            if (_btSubOpen)
            {
                BuildBluetoothSubList();
            }

            if (_powerSubOpen)
            {
                UpdatePowerSubPanel();
            }

            if (_notifSubOpen)
            {
                BuildNotifSubList();
            }
        }


        private void BuildWifiSubList()
    {
        WifiSubList.Children.Clear();
        SystemTelemetrySnapshot telemetrySnapshot = BloomSystemService.GetTelemetrySnapshot();
        if (!telemetrySnapshot.WifiEnabled)
        {
            WifiSubList.Children.Add(new TextBlock
            {
                Text = Loc.Get("Island_WifiOff"),
                FontSize = 11.5,
                Foreground = (Brush)FindResource("IslandSubtext"),
                Margin = new Thickness(6.0, 10.0, 6.0, 10.0)
            });
            return;
        }
        IReadOnlyList<WifiNetworkInfo> availableWifiNetworks = BloomSystemService.GetAvailableWifiNetworks();
        if (availableWifiNetworks.Count == 0)
        {
            WifiSubList.Children.Add(new TextBlock
            {
                Text = telemetrySnapshot.WifiConnected
                    ? $"{Loc.Get("Island_WifiConnected")}: {telemetrySnapshot.WifiName}"
                    : Loc.Get("Island_WifiNone"),
                FontSize = 11.5,
                Foreground = (Brush)FindResource("IslandSubtext"),
                Margin = new Thickness(6.0, 10.0, 6.0, 10.0)
            });
            return;
        }
        foreach (WifiNetworkInfo item in availableWifiNetworks)
        {
            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock icon = new TextBlock
            {
                Text = "\ue701",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 13.5,
                Foreground = item.IsConnected ? _accentBrush : (Brush)FindResource("IslandText"),
                Margin = new Thickness(0.0, 0.0, 8.0, 0.0),
                VerticalAlignment = VerticalAlignment.Center
            };
            grid.Children.Add(icon);

            TextBlock ssidText = new TextBlock
            {
                Text = item.Ssid,
                FontSize = 11.5,
                FontWeight = item.IsConnected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = (Brush)FindResource("IslandText"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(ssidText, 1);
            grid.Children.Add(ssidText);

            StackPanel rightStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6.0, 0.0, 0.0, 0.0)
            };
            if (item.IsSecured)
            {
                rightStack.Children.Add(new TextBlock
                {
                    Text = "\ue72e",
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 9.5,
                    Foreground = (Brush)FindResource("IslandSubtext"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0.0, 0.0, 5.0, 0.0)
                });
            }
            rightStack.Children.Add(new TextBlock
            {
                Text = item.IsConnected ? $"{Loc.Get("Island_WifiConnected")} · {item.SignalPercent}%" : $"{item.SignalPercent}%",
                FontSize = 10.0,
                FontWeight = item.IsConnected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = item.IsConnected ? Green : (Brush)FindResource("IslandSubtext"),
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetColumn(rightStack, 2);
            grid.Children.Add(rightStack);

            Border border = new Border
            {
                CornerRadius = new CornerRadius(10.0),
                Background = item.IsConnected ? IslandEdgeContour.CreateLiquidLensBrush(_accentColor) : Frozen("#14FFFFFF"),
                BorderBrush = item.IsConnected ? IslandEdgeContour.CreateLiquidLensBorderBrush(_accentColor) : Frozen("#1EFFFFFF"),
                BorderThickness = new Thickness(1.0),
                Padding = new Thickness(10.0, 6.5, 10.0, 6.5),
                Margin = new Thickness(0.0, 2.0, 0.0, 2.0),
                Cursor = Cursors.Hand,
                Child = grid
            };
            string ssid = item.Ssid;
            border.MouseLeftButtonUp += delegate(object _, MouseButtonEventArgs e)
            {
                e.Handled = true;
                BloomSystemService.ConnectWifiNetwork(ssid, delegate
                {
                    ((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)(Action)delegate
                    {
                        UpdateCommandCenterUi();
                        BuildWifiSubList();
                    }, Array.Empty<object>());
                });
            };
            WifiSubList.Children.Add(border);
        }
    }

    private void BuildBluetoothSubList()
    {
        BluetoothSubList.Children.Clear();
        if (!BloomSystemService.IsBluetoothRadioEnabled())
        {
            BluetoothSubList.Children.Add(new TextBlock
            {
                Text = Loc.Get("Island_BtOff"),
                FontSize = 11.5,
                Foreground = (Brush)FindResource("IslandSubtext"),
                Margin = new Thickness(6.0, 10.0, 6.0, 10.0)
            });
            return;
        }
        IEnumerable<(AudioDeviceInfo Device, EDataFlow Flow)> first = from d in _devices?.GetActiveDevices(EDataFlow.eRender) ?? Array.Empty<AudioDeviceInfo>()
            where d.IsBluetooth || d.BatteryLevelPercent.HasValue
            select (Device: d, Flow: EDataFlow.eRender);
        IEnumerable<(AudioDeviceInfo, EDataFlow)> second = from d in _devices?.GetActiveDevices(EDataFlow.eCapture) ?? Array.Empty<AudioDeviceInfo>()
            where d.IsBluetooth || d.BatteryLevelPercent.HasValue
            select (Device: d, Flow: EDataFlow.eCapture);
        List<(AudioDeviceInfo, EDataFlow)> list = first.Concat<(AudioDeviceInfo, EDataFlow)>(second).ToList();
        string text = DefaultIdFor(EDataFlow.eRender);
        string text2 = DefaultIdFor(EDataFlow.eCapture);
        if (list.Count == 0)
        {
            BluetoothSubList.Children.Add(new TextBlock
            {
                Text = Loc.Get("Island_BtNone"),
                FontSize = 11.5,
                Foreground = (Brush)FindResource("IslandSubtext"),
                Margin = new Thickness(6.0, 10.0, 6.0, 10.0)
            });
            return;
        }
        foreach (var item3 in list)
        {
            AudioDeviceInfo item = item3.Item1;
            EDataFlow item2 = item3.Item2;
            string b = (item2 == EDataFlow.eRender) ? text : text2;
            bool isActive = string.Equals(item.Id, b, StringComparison.OrdinalIgnoreCase);
            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            SymbolIcon val = new SymbolIcon
            {
                Symbol = item2 == EDataFlow.eCapture
                    ? SymbolRegular.Mic24
                    : ((item.IsBluetooth || DeviceKinds.IsPersonalAudio(item)) ? SymbolRegular.Headphones24 : SymbolRegular.Speaker224),
                FontSize = 14.5,
                Foreground = isActive ? _accentBrush : (Brush)FindResource("IslandText"),
                Margin = new Thickness(0.0, 0.0, 8.0, 0.0),
                VerticalAlignment = VerticalAlignment.Center
            };
            grid.Children.Add(val);

            TextBlock nameText = new TextBlock
            {
                Text = DeviceChangeDetector.NameOf(item),
                FontSize = 11.5,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = (Brush)FindResource("IslandText"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameText, 1);
            grid.Children.Add(nameText);

            if (item.BatteryLevelPercent.HasValue)
            {
                int value = item.BatteryLevelPercent.Value;
                Border batPill = new Border
                {
                    CornerRadius = new CornerRadius(7.0),
                    Background = value < 20 ? Frozen("#28FF5252") : Frozen("#246CCB5F"),
                    Padding = new Thickness(6.0, 1.5, 6.0, 1.5),
                    Margin = new Thickness(6.0, 0.0, 0.0, 0.0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = $"{value}%",
                        FontSize = 10.0,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = value < 20 ? Red : Green
                    }
                };
                Grid.SetColumn(batPill, 2);
                grid.Children.Add(batPill);
            }

            Border border = new Border
            {
                CornerRadius = new CornerRadius(10.0),
                Background = isActive ? IslandEdgeContour.CreateLiquidLensBrush(_accentColor) : Frozen("#14FFFFFF"),
                BorderBrush = isActive ? IslandEdgeContour.CreateLiquidLensBorderBrush(_accentColor) : Frozen("#1EFFFFFF"),
                BorderThickness = new Thickness(1.0),
                Padding = new Thickness(10.0, 6.5, 10.0, 6.5),
                Margin = new Thickness(0.0, 2.0, 0.0, 2.0),
                Cursor = Cursors.Hand,
                Child = grid
            };
            string devId = item.Id;
            EDataFlow devFlow = item2;
            border.MouseLeftButtonUp += delegate(object _, MouseButtonEventArgs e)
            {
                e.Handled = true;
                this.UseDeviceRequested?.Invoke(devId, devFlow);
                BuildBluetoothSubList();
            };
            BluetoothSubList.Children.Add(border);
        }
    }

    private void OnCcWifiTileClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        bool flag = !BloomSystemService.GetTelemetrySnapshot().WifiEnabled;
        BloomSystemService.ToggleWifiRadio(flag, delegate
        {
            ((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)new Action(UpdateCommandCenterUi), Array.Empty<object>());
        });
        UpdateCommandCenterUi();
        NotifyToggleFeedback(CcWifiTile, "Wi-Fi", flag);
    }

    private void OnCcWifiMoreClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenWifiSubPanel();
    }

    private void OnCcWifiMoreBtnClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenWifiSubPanel();
    }

    private void OpenWifiSubPanel()
    {
        _wifiSubOpen = true;
        _btSubOpen = false;
        _powerSubOpen = false;
        _appMixerOpen = false;
        _audioStudioSubOpen = false;
        _notifSubOpen = false;
        UpdateCommandCenterUi();
        AnimateContentEnter(WifiSubPanel, 14.0);
        Morph(CurrentPanelWidth(), PanelPixelHeight(), 24.0, PanelPanel);
        BloomSystemService.RefreshWifiNetworksAsync(delegate
        {
            ((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)(Action)delegate
            {
                if (_wifiSubOpen)
                {
                    BuildWifiSubList();
                    if (_mode == Mode.Panel)
                    {
                        Morph(CurrentPanelWidth(), PanelPixelHeight(), 24.0, PanelPanel);
                    }
                }
            }, Array.Empty<object>());
        });
    }

    private void OnWifiSubRefreshClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        PulseControl(WifiSubRefreshBtn);
        PlayUiCue(ToggleCueKind.Switch);
        BloomSystemService.RefreshWifiNetworksAsync(delegate
        {
            ((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)(Action)delegate
            {
                if (_wifiSubOpen)
                {
                    UpdateCommandCenterUi();
                    BuildWifiSubList();
                    if (_mode == Mode.Panel)
                    {
                        Morph(CurrentPanelWidth(), PanelPixelHeight(), 24.0, PanelPanel);
                    }
                }
            }, Array.Empty<object>());
        });
    }

    private void OnWifiSubToggleClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        bool flag = !BloomSystemService.GetTelemetrySnapshot().WifiEnabled;
        BloomSystemService.ToggleWifiRadio(flag, delegate
        {
            ((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)new Action(UpdateCommandCenterUi), Array.Empty<object>());
        });
        UpdateCommandCenterUi();
        NotifyToggleFeedback(WifiSubToggleBtn, "Wi-Fi", flag);
    }

    private void OnCcOutputTileClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        int renderCount = _devices?.GetActiveDevices(EDataFlow.eRender).Count ?? 0;
        if (renderCount <= 1)
        {
            PulseControl(CcOutputTile);
            PlayUiCue(ToggleCueKind.Switch);
            SwitchNotchTab(NotchTab.Devices);
            return;
        }
        this.QuickSwitchRequested?.Invoke();
        UpdateCommandCenterUi();
        PulseControl(CcOutputTile);
        PlayUiCue(ToggleCueKind.Switch);
        AudioDeviceInfo peekOutput = PeekOutput;
        if (peekOutput != null)
        {
            ShowBannerFeedback(Loc.Format("Island_OutputSwitchedFormat", ShortOutputName(DeviceChangeDetector.NameOf(peekOutput))));
        }
    }

    private void OnCcOutputMoreBtnClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        SwitchNotchTab(NotchTab.Devices);
    }

    private void OnCcBtTileClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        bool flag = !BloomSystemService.IsBluetoothRadioEnabled();
        BloomSystemService.ToggleBluetoothRadio(flag, delegate
        {
            ((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)new Action(UpdateCommandCenterUi), Array.Empty<object>());
        });
        UpdateCommandCenterUi();
        NotifyToggleFeedback(CcBtTile, "Bluetooth", flag);
    }

    private void OnCcBtMoreClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenBluetoothSubPanel();
    }

    private void OnCcBtMoreBtnClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenBluetoothSubPanel();
    }

    private void OpenBluetoothSubPanel()
    {
        _btSubOpen = true;
        _wifiSubOpen = false;
        _powerSubOpen = false;
        _appMixerOpen = false;
        _audioStudioSubOpen = false;
        _notifSubOpen = false;
        UpdateCommandCenterUi();
        AnimateContentEnter(BluetoothSubPanel, 14.0);
        Morph(CurrentPanelWidth(), PanelPixelHeight(), 24.0, PanelPanel);
    }

    private void OnBtSubToggleClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        bool flag = !BloomSystemService.IsBluetoothRadioEnabled();
        BloomSystemService.ToggleBluetoothRadio(flag, delegate
        {
            ((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)new Action(UpdateCommandCenterUi), Array.Empty<object>());
        });
        UpdateCommandCenterUi();
        NotifyToggleFeedback(BtSubToggleBtn, "Bluetooth", flag);
    }

    private void OnCcNotchModeTileClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        string text = (_settings.DynamicIsland.NotchMode ?? "fixed").ToLowerInvariant();
        string text2 = ((text == "fixed") ? "smart" : ((text == "smart") ? "peek" : "fixed"));
        _settings.DynamicIsland.NotchMode = text2;
        this.SettingsEdited?.Invoke();
        UpdateCommandCenterUi();
        PulseControl(CcNotchModeTile);
        PlayUiCue(ToggleCueKind.Switch);
        string text3 = ((text2 == "smart") ? "Smart" : ((text2 == "peek") ? "Peek" : "Fixed"));
        ShowBannerFeedback(Loc.Format("Island_NotchModeFeedbackFormat", text3));
    }

    private void OnSubPanelBackClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        CloseCommandCenterSubPanels();
    }

    /// <summary>Back from any Controls sub-panel (Wi-Fi, Bluetooth, mixer, …) to the main grid.</summary>
    private void CloseCommandCenterSubPanels()
    {
        _wifiSubOpen = false;
        _btSubOpen = false;
        _powerSubOpen = false;
        _appMixerOpen = false;
        _audioStudioSubOpen = false;
        _notifSubOpen = false;
        UpdateCommandCenterUi();
        UpdateMeterTimer();
        AnimateContentEnter(CcMainContent, -14.0);
        Morph(CurrentPanelWidth(), PanelPixelHeight(), 24.0, PanelPanel);
    }

    private void OnOpenWifiSettingsClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        BloomSystemService.OpenUri("ms-settings:network-wifi");
    }

    private void OnOpenBluetoothSettingsClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        BloomSystemService.OpenUri("ms-settings:bluetooth");
    }

    private void OnCcDndClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ToggleAudioDnd();
    }

    private void OnCcDndRightClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        BloomSystemService.OpenUri("ms-settings:notifications");
    }

    private void ToggleAudioDnd()
    {
        if (!_audioDndActive)
        {
            _audioDndActive = true;
            IAudioSessionService sessions = _sessions;
            if (sessions != null)
            {
                try
                {
                    _preDndSystemSoundsMuted = sessions.GetActiveSessions().FirstOrDefault((AudioSessionGroupInfo s) => string.Equals(s.GroupKey, "#systemsounds", StringComparison.OrdinalIgnoreCase))?.IsMuted ?? false;
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex, "D:\\Go-Live\\MS\\Quick Audio Switcher\\src\\QuickAudioSwitcher\\Views\\DynamicIslandWindow.Panel.cs", "ToggleAudioDnd", 1126);
                    _preDndSystemSoundsMuted = false;
                }
                Task.Run(delegate
                {
                    try
                    {
                        sessions.SetSessionMute("#systemsounds", isMuted: true);
                    }
                    catch (Exception ex2)
                    {
                        DiagnosticLogger.Instance.LogSwallowed(ex2, "D:\\Go-Live\\MS\\Quick Audio Switcher\\src\\QuickAudioSwitcher\\Views\\DynamicIslandWindow.Panel.cs", "ToggleAudioDnd", 1132);
                    }
                });
            }
            AudioDeviceInfo peekOutput = PeekOutput;
            float num = (float)Math.Clamp(_settings.General.NightMode.NightMaxVolumePercent, 10, 100) / 100f;
            if (peekOutput != null && !peekOutput.IsMuted && peekOutput.MasterVolume > num + 0.01f)
            {
                _preDndDeviceId = peekOutput.Id;
                _preDndMasterVolume = peekOutput.MasterVolume;
                QueueIslandMasterVolume(peekOutput.Id, num, unmute: false);
            }
            else
            {
                _preDndDeviceId = null;
                _preDndMasterVolume = null;
            }
            UpdateCommandCenterUi();
            PulseControl(CcBtnDnd);
            PlayUiCue(ToggleCueKind.On);
            ShowBannerFeedback(Loc.Get("Island_AudioDndOn"), FeedbackTone.On);
        }
        else
        {
            RestoreAudioDndIfNeeded();
            UpdateCommandCenterUi();
            PulseControl(CcBtnDnd);
            PlayUiCue(ToggleCueKind.Off);
            ShowBannerFeedback(Loc.Get("Island_AudioDndOff"), FeedbackTone.Off);
        }
    }

    public void RestoreAudioDndIfNeeded()
    {
        if (!_audioDndActive)
        {
            return;
        }
        _audioDndActive = false;
        IAudioSessionService sessions = _sessions;
        bool prevMuted = _preDndSystemSoundsMuted;
        if (sessions != null)
        {
            Task.Run(delegate
            {
                try
                {
                    sessions.SetSessionMute("#systemsounds", prevMuted);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex, "D:\\Go-Live\\MS\\Quick Audio Switcher\\src\\QuickAudioSwitcher\\Views\\DynamicIslandWindow.Panel.cs", "RestoreAudioDndIfNeeded", 1180);
                }
            });
        }
        if (_preDndMasterVolume.HasValue && !string.IsNullOrEmpty(_preDndDeviceId))
        {
            string preDndDeviceId = _preDndDeviceId;
            float value = _preDndMasterVolume.Value;
            _preDndMasterVolume = null;
            _preDndDeviceId = null;
            QueueIslandMasterVolume(preDndDeviceId, value, unmute: false);
        }
    }

    private void ShowBannerFeedback(string message, FeedbackTone tone = FeedbackTone.Accent)
    {
        _bannerIsProPrompt = tone == FeedbackTone.Pro;
        ProUpgradeBannerText.Text = message;
        ProUpgradeBannerText.HorizontalAlignment = _bannerIsProPrompt ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        ProUnlockActionBtn.Visibility = _bannerIsProPrompt ? Visibility.Visible : Visibility.Collapsed;
        switch (tone)
        {
        case FeedbackTone.On:
            ProUpgradeBanner.Background = Frozen("#2E6CCB5F");
            ProUpgradeBanner.BorderBrush = Frozen("#886CCB5F");
            ProUpgradeBannerText.Foreground = Frozen("#FF9FF095");
            break;
        case FeedbackTone.Off:
            ProUpgradeBanner.Background = Frozen("#24FFFFFF");
            ProUpgradeBanner.BorderBrush = Frozen("#48FFFFFF");
            ProUpgradeBannerText.Foreground = Frozen("#FFE2E2E6");
            break;
        case FeedbackTone.Pro:
            ProUpgradeBanner.Background = Frozen("#28FFD166");
            ProUpgradeBanner.BorderBrush = Frozen("#88FFD166");
            ProUpgradeBannerText.Foreground = Frozen("#FFFFE8A3");
            break;
        default:
            ProUpgradeBanner.Background = _accentBgSoft;
            ProUpgradeBanner.BorderBrush = _accentBorder;
            ProUpgradeBannerText.Foreground = _accentBrush;
            break;
        }
        ProUpgradeBanner.Visibility = Visibility.Visible;
        if (SystemParameters.ClientAreaAnimation)
        {
            TranslateTransform translateTransform = new TranslateTransform(0.0, -6.0);
            ProUpgradeBanner.RenderTransform = translateTransform;
            TimeSpan timeSpan = TimeSpan.FromMilliseconds(160.0);
            CubicEase easingFunction = new CubicEase
            {
                EasingMode = EasingMode.EaseOut
            };
            translateTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-6.0, 0.0, timeSpan)
            {
                EasingFunction = easingFunction,
                FillBehavior = FillBehavior.Stop
            });
            ProUpgradeBanner.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, timeSpan)
            {
                EasingFunction = easingFunction,
                FillBehavior = FillBehavior.Stop
            });
            translateTransform.Y = 0.0;
            ProUpgradeBanner.Opacity = 1.0;
        }
        _proBannerTimer.Stop();
        _proBannerTimer.Interval = _bannerIsProPrompt ? TimeSpan.FromSeconds(6.0) : TimeSpan.FromMilliseconds(3200);
        _proBannerTimer.Start();
        if (_mode == Mode.Panel)
        {
            Morph(CurrentPanelWidth(), PanelPixelHeight(), 24.0, PanelPanel);
        }
    }

    private void OnCcBatterySaverClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        PulseControl(CcBtnBatterySaver);
        PlayUiCue(ToggleCueKind.Switch);
        OpenPowerSubPanel();
    }

    private void OnCcBatteryRightClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        BloomSystemService.OpenUri("ms-settings:powersleep");
    }

    private void OnOpenPowerSettingsClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        BloomSystemService.OpenUri("ms-settings:powersleep");
    }

    private void OpenPowerSubPanel()
    {
        _powerSubOpen = true;
        _wifiSubOpen = false;
        _btSubOpen = false;
        _appMixerOpen = false;
        _audioStudioSubOpen = false;
        _notifSubOpen = false;
        UpdateCommandCenterUi();
        AnimateContentEnter(PowerSubPanel, 14.0);
        Morph(CurrentPanelWidth(), PanelPixelHeight(), 24.0, PanelPanel);
    }

    private void UpdatePowerSubPanel()
    {
        //IL_0465: Unknown result type (might be due to invalid IL or missing references)
        //IL_046a: Unknown result type (might be due to invalid IL or missing references)
        //IL_0475: Unknown result type (might be due to invalid IL or missing references)
        //IL_0484: Unknown result type (might be due to invalid IL or missing references)
        //IL_049a: Unknown result type (might be due to invalid IL or missing references)
        //IL_04c9: Expected O, but got Unknown
        //IL_04c9: Unknown result type (might be due to invalid IL or missing references)
        //IL_04d0: Expected O, but got Unknown
        //IL_04d2: Expected O, but got Unknown
        PowerDetailsSnapshot powerDetails = BloomSystemService.GetPowerDetails();
        int batteryPercent = powerDetails.BatteryPercent;
        Brush brush = (powerDetails.IsCharging ? Green : ((batteryPercent <= 20) ? Red : ((batteryPercent <= 45) ? Orange : Green)));
        Color color = ((brush is SolidColorBrush solidColorBrush) ? solidColorBrush.Color : Color.FromRgb(108, 203, 95));
        PowerHeroPercentText.Text = $"{batteryPercent}%";
        PowerHeroIcon.Symbol = (SymbolRegular)(powerDetails.IsCharging ? 58905 : 61894);
        ((IconElement)PowerHeroIcon).Foreground = brush;
        PowerHeroIconChip.Background = FrozenAlpha(color, 38);
        PowerStatusBadge.Background = FrozenAlpha(color, 34);
        PowerStatusBadge.BorderBrush = FrozenAlpha(color, 102);
        PowerHeroSubText.Foreground = brush;
        if (powerDetails.IsCharging)
        {
            PowerHeroSubText.Text = Loc.Get("Island_PowerCharging");
        }
        else if (powerDetails.RemainingSeconds > 60)
        {
            int num = powerDetails.RemainingSeconds / 3600;
            int value = powerDetails.RemainingSeconds % 3600 / 60;
            string text = ((num > 0) ? $"{num}h {value}m" : $"{value}m");
            PowerHeroSubText.Text = Loc.Format("Island_PowerRemainingFormat", text);
        }
        else
        {
            PowerHeroSubText.Text = Loc.Get("Island_PowerOnBattery");
        }
        PowerBatteryFill.Background = brush;
        double num2 = ((PowerBatteryTrack.ActualWidth > 10.0) ? PowerBatteryTrack.ActualWidth : 330.0);
        PowerBatteryFill.Width = (double)Math.Clamp(batteryPercent, 0, 100) / 100.0 * num2;
        PowerEnergySaverNotice.Visibility = ((!powerDetails.BatterySaverActive) ? Visibility.Collapsed : Visibility.Visible);
        StylePowerModeButton(PowerModeEcoBtn, PowerModeEcoIcon, powerDetails.ActivePowerMode == WindowsPowerMode.Efficiency, Green);
        StylePowerModeButton(PowerModeBalancedBtn, PowerModeBalancedIcon, powerDetails.ActivePowerMode == WindowsPowerMode.Balanced, _accentBrush);
        StylePowerModeButton(PowerModePerfBtn, PowerModePerfIcon, powerDetails.ActivePowerMode == WindowsPowerMode.Performance, Orange);
        UpdatePowerTelemetry();
        PowerBtBatteryList.Children.Clear();
        List<AudioDeviceInfo> list = ((_devices != null) ? (from g in (from d in _devices.GetActiveDevices(EDataFlow.eRender).Concat(_devices.GetActiveDevices(EDataFlow.eCapture))
                where d.BatteryLevelPercent.HasValue
                select d).GroupBy<AudioDeviceInfo, string>((AudioDeviceInfo d) => d.Id, StringComparer.OrdinalIgnoreCase)
            select g.First()).ToList() : new List<AudioDeviceInfo>());
        PowerBtBatterySection.Visibility = ((list.Count <= 0) ? Visibility.Collapsed : Visibility.Visible);
        foreach (AudioDeviceInfo item in list)
        {
            int value2 = item.BatteryLevelPercent.Value;
            Brush foreground = ((value2 <= 20) ? Red : Green);
            Grid grid = new Grid
            {
                Margin = new Thickness(0.0, 2.0, 0.0, 2.0)
            };
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = GridLength.Auto
            });
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1.0, GridUnitType.Star)
            });
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = GridLength.Auto
            });
            SymbolIcon val = new SymbolIcon
            {
                Symbol = (SymbolRegular)62578,
                FontSize = 13.0,
                Foreground = (Brush)FindResource("IslandText")
            };
            ((FrameworkElement)val).Margin = new Thickness(0.0, 0.0, 6.0, 0.0);
            ((FrameworkElement)val).VerticalAlignment = VerticalAlignment.Center;
            SymbolIcon element = val;
            grid.Children.Add((UIElement)(object)element);
            TextBlock element2 = new TextBlock
            {
                Text = DeviceChangeDetector.NameOf(item),
                FontSize = 11.0,
                Foreground = (Brush)FindResource("IslandText"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(element2, 1);
            grid.Children.Add(element2);
            TextBlock element3 = new TextBlock
            {
                Text = $"{value2}%",
                FontSize = 11.0,
                FontWeight = FontWeights.Bold,
                Foreground = foreground,
                Margin = new Thickness(8.0, 0.0, 0.0, 0.0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(element3, 2);
            grid.Children.Add(element3);
            PowerBtBatteryList.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(9.0),
                Background = Frozen("#14FFFFFF"),
                BorderBrush = Frozen("#1CFFFFFF"),
                BorderThickness = new Thickness(1.0),
                Padding = new Thickness(9.0, 5.0, 9.0, 5.0),
                Margin = new Thickness(0.0, 0.0, 0.0, 4.0),
                Child = grid
            });
        }
    }

    private readonly List<int> _cpuHistory = new(24);
    private DateTime _lastCpuHistoryPushUtc = DateTime.MinValue;

    private void OnPowerTelemetryCardClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        PlayUiCue(ToggleCueKind.Switch);
        BloomSystemService.OpenUri("taskmgr.exe");
    }

    private void UpdatePowerTelemetry()
    {
        SystemTelemetrySnapshot telemetrySnapshot = BloomSystemService.GetTelemetrySnapshot();
        int cpu = Math.Clamp(telemetrySnapshot.CpuPercent, 0, 100);
        int ram = Math.Clamp(telemetrySnapshot.RamPercent, 0, 100);

        Brush cpuBrush = cpu >= 85 ? Red : (cpu >= 60 ? Orange : _accentBrush);
        PowerCpuPercentText.Text = $"{cpu}%";
        PowerCpuPercentText.Foreground = cpu >= 85 ? Red : (cpu >= 60 ? Orange : (Brush)FindResource("IslandText"));
        double cpuTrackW = PowerCpuTrack.ActualWidth > 10.0 ? PowerCpuTrack.ActualWidth : 156.0;
        PowerCpuFill.Width = (double)cpu / 100.0 * cpuTrackW;
        PowerCpuFill.Background = cpuBrush;

        // Push CPU sample into sparkline ring buffer at most once per 800ms
        DateTime nowUtc = DateTime.UtcNow;
        if (_cpuHistory.Count == 0 || (nowUtc - _lastCpuHistoryPushUtc).TotalMilliseconds >= 800.0)
        {
            _cpuHistory.Add(cpu);
            if (_cpuHistory.Count > 20) _cpuHistory.RemoveAt(0);
            _lastCpuHistoryPushUtc = nowUtc;
        }
        RenderCpuSparkline(cpuBrush);

        PowerRamPercentText.Text = $"{ram}%";
        PowerRamPercentText.Foreground = ram >= 88 ? Red : (ram >= 72 ? Orange : (Brush)FindResource("IslandText"));
        if (telemetrySnapshot.RamTotalGb > 0.1)
        {
            PowerRamDetailText.Text = $"{telemetrySnapshot.RamUsedGb:0.0} / {telemetrySnapshot.RamTotalGb:0.0} GB";
        }
        double ramTrackW = PowerRamTrack.ActualWidth > 10.0 ? PowerRamTrack.ActualWidth : 156.0;
        PowerRamFill.Width = (double)ram / 100.0 * ramTrackW;
        PowerRamFill.Background = ram >= 88 ? Red : (ram >= 72 ? Orange : Purple);
    }

    private void RenderCpuSparkline(Brush strokeBrush)
    {
        double w = PowerCpuSparkCanvas.ActualWidth > 10.0 ? PowerCpuSparkCanvas.ActualWidth : 156.0;
        double h = PowerCpuSparkCanvas.ActualHeight > 6.0 ? PowerCpuSparkCanvas.ActualHeight : 18.0;
        int count = _cpuHistory.Count;
        if (count == 0) return;

        var linePts = new PointCollection(Math.Max(2, count));
        var fillPts = new PointCollection(Math.Max(4, count + 2));

        if (count == 1)
        {
            double y = h - Math.Clamp(_cpuHistory[0], 0, 100) / 100.0 * (h - 2.0) - 1.0;
            linePts.Add(new Point(0, y));
            linePts.Add(new Point(w, y));
            fillPts.Add(new Point(0, h));
            fillPts.Add(new Point(0, y));
            fillPts.Add(new Point(w, y));
            fillPts.Add(new Point(w, h));
        }
        else
        {
            fillPts.Add(new Point(0, h));
            for (int i = 0; i < count; i++)
            {
                double x = (double)i / (count - 1) * w;
                double y = h - Math.Clamp(_cpuHistory[i], 0, 100) / 100.0 * (h - 2.0) - 1.0;
                var pt = new Point(x, y);
                linePts.Add(pt);
                fillPts.Add(pt);
            }
            fillPts.Add(new Point(w, h));
        }

        PowerCpuSparkLine.Stroke = strokeBrush;
        PowerCpuSparkLine.Points = linePts;
        if (strokeBrush is SolidColorBrush scb)
        {
            PowerCpuSparkFill.Fill = FrozenAlpha(scb.Color, 40);
        }
        PowerCpuSparkFill.Points = fillPts;
    }

    private void StylePowerModeButton(Button btn, SymbolIcon icon, bool active, Brush tone)
    {
        if (active && tone is SolidColorBrush solidColorBrush)
        {
            btn.Background = FrozenAlpha(solidColorBrush.Color, 54);
            btn.BorderBrush = FrozenAlpha(solidColorBrush.Color, 153);
            btn.Foreground = Frozen("#FFFFFFFF");
            ((IconElement)icon).Foreground = tone;
        }
        else
        {
            btn.Background = Brushes.Transparent;
            btn.BorderBrush = Brushes.Transparent;
            btn.Foreground = Frozen("#AAFFFFFF");
            ((IconElement)icon).Foreground = Frozen("#99FFFFFF");
        }
    }

    private void ApplyPowerModeSelection(WindowsPowerMode targetMode, Button btn, string modeNameKey, FeedbackTone successTone, ToggleCueKind successCue)
    {
        bool num = BloomSystemService.SetWindowsPowerMode(targetMode);
        UpdateCommandCenterUi();
        PulseControl(btn);
        if (num)
        {
            PlayUiCue(successCue);
            ShowBannerFeedback(Loc.Format("Island_PowerModeFeedbackFormat", Loc.Get(modeNameKey)), successTone);
        }
        else
        {
            PlayUiCue(ToggleCueKind.Off);
            ShowBannerFeedback(Loc.Get("Island_PowerModeApplyFailed"), FeedbackTone.Off);
        }
    }

    private void OnPowerModeEcoClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ApplyPowerModeSelection(WindowsPowerMode.Efficiency, PowerModeEcoBtn, "Island_PowerEco", FeedbackTone.On, ToggleCueKind.On);
    }

    private void OnPowerModeBalancedClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ApplyPowerModeSelection(WindowsPowerMode.Balanced, PowerModeBalancedBtn, "Island_PowerBalanced", FeedbackTone.Accent, ToggleCueKind.Switch);
    }

    private void OnPowerModePerfClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ApplyPowerModeSelection(WindowsPowerMode.Performance, PowerModePerfBtn, "Island_PowerPerformance", FeedbackTone.Accent, ToggleCueKind.On);
    }

    private void OnCcMicQuickClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var mic = PeekInput;
        if (_devices == null || mic == null) return;
        bool nextMute = !mic.IsMuted;
        _devices.SetMasterMute(mic.Id, nextMute);
        PulseControl(CcBtnMicQuick);
        PlayUiCue(nextMute ? ToggleCueKind.Off : ToggleCueKind.On);
        UpdateCommandCenterUi();
        ShowBannerFeedback(nextMute ? Loc.Get("Osd_MicMuted") : Loc.Get("Osd_MicLive"), nextMute ? FeedbackTone.Off : FeedbackTone.On);
    }

    private void OnCcFlyoutClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        PlayUiCue(ToggleCueKind.Switch);
        CloseDevicePanel();
        if (this.ToggleFlyoutRequested != null)
        {
            this.ToggleFlyoutRequested();
        }
        else
        {
            Application.Current?.Windows.OfType<FlyoutWindow>().FirstOrDefault()?.ToggleVisibility();
        }
    }

    private void OnCcSettingsRightClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OnCcFlyoutClicked(sender, e);
    }

    private void RecordActivityEvent(SymbolRegular icon, string title, string detail, double? levelPercent, Brush tone)
    {
        // Smart filter: skip noisy volume-bar scrolls unless it's a protection alert or explicit mute.
        if (levelPercent.HasValue)
        {
            bool isImportantLevel = icon == SymbolRegular.SpeakerMute24
                || title.Contains("Safe", StringComparison.OrdinalIgnoreCase)
                || title.Contains("Limit", StringComparison.OrdinalIgnoreCase)
                || title.Contains("Chat-Mix", StringComparison.OrdinalIgnoreCase);
            if (!isImportantLevel) return;
        }

        string cleanTitle = string.IsNullOrWhiteSpace(title) ? "Quick Audio Switcher" : title.Trim();
        string cleanDetail = (detail ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanDetail)) return;

        // Deduplicate identical consecutive event within 2 seconds
        var now = DateTime.Now;
        if (_activityLog.Count > 0)
        {
            var top = _activityLog[0];
            if (top.Title == cleanTitle && top.Detail == cleanDetail && (now - top.TimeLocal).TotalSeconds < 2.0)
                return;
        }

        _activityLog.Insert(0, new IslandActivityEntry(icon, cleanTitle, cleanDetail, tone, now));
        if (_activityLog.Count > 20) _activityLog.RemoveAt(_activityLog.Count - 1);

        if (_notifSubOpen)
        {
            BuildNotifSubList();
        }
        else
        {
            _unreadActivityCount++;
            CcNotifUnreadDot.Visibility = Visibility.Visible;
        }
    }

    private void OnCcNotificationsClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        PulseControl(CcBtnNotifications);
        PlayUiCue(ToggleCueKind.Switch);
        OpenNotifSubPanel();
    }

    private void OnCcNotificationsRightClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        PulseControl(CcBtnNotifications);
        PlayUiCue(ToggleCueKind.Switch);
        CloseDevicePanel();
        BloomSystemService.OpenNotificationCenter();
    }

    private void OpenNotifSubPanel()
    {
        _wifiSubOpen = false;
        _btSubOpen = false;
        _powerSubOpen = false;
        _appMixerOpen = false;
        _audioStudioSubOpen = false;
        _notifSubOpen = true;
        _unreadActivityCount = 0;
        CcNotifUnreadDot.Visibility = Visibility.Collapsed;
        UpdateCommandCenterUi();
        AnimateContentEnter(NotifSubPanel, 14.0);
        Morph(CurrentPanelWidth(), PanelPixelHeight(), 24.0, PanelPanel);
    }

    private void OnNotifClearClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _activityLog.Clear();
        _unreadActivityCount = 0;
        CcNotifUnreadDot.Visibility = Visibility.Collapsed;
        PlayUiCue(ToggleCueKind.Off);
        BuildNotifSubList();
        if (_mode == Mode.Panel && _notifSubOpen)
        {
            Morph(CurrentPanelWidth(), PanelPixelHeight(), 24.0, PanelPanel);
        }
    }

    private void OnNotifOpenWinClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        PlayUiCue(ToggleCueKind.Switch);
        CloseDevicePanel();
        BloomSystemService.OpenNotificationCenter();
    }

    private void BuildNotifSubList()
    {
        NotifSubList.Children.Clear();
        NotifClearBtn.IsEnabled = _activityLog.Count > 0;
        NotifClearBtn.Opacity = _activityLog.Count > 0 ? 1.0 : 0.4;

        if (_activityLog.Count == 0)
        {
            NotifSubList.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(12.0),
                Background = Frozen("#10FFFFFF"),
                BorderBrush = Frozen("#1CFFFFFF"),
                BorderThickness = new Thickness(1.0),
                Padding = new Thickness(12.0, 18.0, 12.0, 18.0),
                Child = new TextBlock
                {
                    Text = Loc.Get("Island_NotifEmpty"),
                    FontSize = 11.5,
                    Foreground = (Brush)FindResource("IslandSubtext"),
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            });
            return;
        }

        foreach (var entry in _activityLog)
        {
            var toneColor = entry.Tone is SolidColorBrush scb ? scb.Color : _accentColor;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconChip = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(8.0),
                Background = FrozenAlpha(toneColor, 36),
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new SymbolIcon
                {
                    Symbol = entry.Icon,
                    FontSize = 13.5,
                    Foreground = entry.Tone,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            grid.Children.Add(iconChip);

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            textStack.Children.Add(new TextBlock
            {
                Text = entry.Detail,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("IslandText"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            textStack.Children.Add(new TextBlock
            {
                Text = entry.Title,
                FontSize = 9.5,
                Foreground = (Brush)FindResource("IslandSubtext"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(textStack, 1);
            grid.Children.Add(textStack);

            var timeText = new TextBlock
            {
                Text = entry.TimeLocal.ToString("HH:mm"),
                FontSize = 9.5,
                Foreground = (Brush)FindResource("IslandSubtext"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            Grid.SetColumn(timeText, 2);
            grid.Children.Add(timeText);

            NotifSubList.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10.0),
                Background = Frozen("#14FFFFFF"),
                BorderBrush = Frozen("#1EFFFFFF"),
                BorderThickness = new Thickness(1.0),
                Padding = new Thickness(9.0, 6.0, 10.0, 6.0),
                Margin = new Thickness(0, 0, 0, 4),
                Child = grid
            });
        }
    }

    private void OnCcSettingsClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        PulseControl(CcBtnSettings);
        PlayUiCue(ToggleCueKind.Switch);
        CloseDevicePanel();
        this.OpenSettingsRequested?.Invoke();
    }

    private void OnCcReloadClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        PerformFullSync();
    }

    private void PerformFullSync()
    {
        PlayUiCue(ToggleCueKind.Switch);
        ShowBannerFeedback(Loc.Get("Island_ReloadedFeedback"));

        // 1. Re-enumerate WASAPI playback/capture endpoints & per-app audio sessions
        try
        {
            _devices?.GetActiveDevices(EDataFlow.eRender);
            _devices?.GetActiveDevices(EDataFlow.eCapture);
            _sessions?.GetActiveSessions();
        }
        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

        // 2. Refresh hardware radios (Wi-Fi, Bluetooth) and display brightness off UI thread
        BloomSystemService.ForceRefreshAllHardwareAsync(() =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                OnNowPlayingChanged();
                UpdateCommandCenterUi();
                UpdateRest();
                UpdateNotchVolume();
                UpdateBrightnessUi();
                if (_mode == Mode.Panel && _activeTab == NotchTab.Devices) BuildPanel();
                if (_mode == Mode.Panel && _activeTab == NotchTab.CommandCenter && _appMixerOpen) BuildMixerTab();
            });
        });
    }

    private void OnCcMixerToggleClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenMixerSubPanel();
    }

    private void OnCcMixerProBadgeClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenMixerSubPanel();
    }

    private void OpenMixerSubPanel()
    {
        _wifiSubOpen = false;
        _btSubOpen = false;
        _powerSubOpen = false;
        _audioStudioSubOpen = false;
        _notifSubOpen = false;
        _appMixerOpen = true;
        _mixerBalanceTabOpen = false;
        UpdateCommandCenterUi();
        UpdateMeterTimer();
        PlayUiCue(ToggleCueKind.On);
        AnimateContentEnter(TabMixerView, 14.0);
        Morph(CurrentPanelWidth(), PanelPixelHeight(), 24.0, PanelPanel);
    }

    private void OnMixerSubTabAppsClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!_mixerBalanceTabOpen) return;
        _mixerBalanceTabOpen = false;
        UpdateMixerSubTabUi();
        BuildMixerTab();
        AnimateContentEnter(MixerAppsPane, -10.0);
        Morph(CurrentPanelWidth(), PanelPixelHeight(), 24.0, PanelPanel);
    }

    private void OnMixerSubTabBalanceClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_mixerBalanceTabOpen) return;
        _mixerBalanceTabOpen = true;
        UpdateMixerSubTabUi();
        UpdateChatMixUi();
        UpdateStereoBalanceUi();
        AnimateContentEnter(MixerBalancePane, 10.0);
        Morph(CurrentPanelWidth(), PanelPixelHeight(), 24.0, PanelPanel);
    }

    private void UpdateMixerSubTabUi()
    {
        MixerAppsPane.Visibility = _mixerBalanceTabOpen ? Visibility.Collapsed : Visibility.Visible;
        MixerBalancePane.Visibility = _mixerBalanceTabOpen ? Visibility.Visible : Visibility.Collapsed;
        StyleTabButton(MixerSubTabAppsBtn, !_mixerBalanceTabOpen);
        StyleTabButton(MixerSubTabBalanceBtn, _mixerBalanceTabOpen);
    }

    private void OnMixerProBadgeClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        EnsureProFeature(ProFeature.PerAppMixer);
    }

    private static void StyleProToggleButton(Button btn, bool active, Brush accentFg, string activeBgHex, string activeBorderHex)
    {
        btn.Background = (active ? Frozen(activeBgHex) : Frozen("#1AFFFFFF"));
        btn.BorderBrush = (active ? Frozen(activeBorderHex) : Frozen("#26FFFFFF"));
        btn.Foreground = (active ? accentFg : Frozen("#CCFFFFFF"));
    }

    private static void StyleProToggleButton(Button btn, bool active, Brush accentFg, Brush activeBg, Brush activeBorder)
    {
        btn.Background = (active ? activeBg : Frozen("#1AFFFFFF"));
        btn.BorderBrush = (active ? activeBorder : Frozen("#26FFFFFF"));
        btn.Foreground = (active ? accentFg : Frozen("#CCFFFFFF"));
    }

    private static string? TryGetProcessNameFromHwnd(nint hwnd)
    {
        if (hwnd == 0)
        {
            return null;
        }
        try
        {
            GetWindowThreadProcessId(hwnd, out var processId);
            if (processId == 0)
            {
                return null;
            }
            using Process process = Process.GetProcessById((int)processId);
            return process.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    private string? ResolveSoloTargetProcessName()
    {
        string text = _getForegroundProcessName?.Invoke();
        if (!IsOwnProcess(text))
        {
            return text.Trim();
        }
        if (!IsOwnProcess(_previousForegroundProcessName))
        {
            return _previousForegroundProcessName.Trim();
        }
        IReadOnlyList<AudioSessionGroupInfo> readOnlyList = _sessions?.GetActiveSessions();
        if (readOnlyList != null)
        {
            AudioSessionGroupInfo audioSessionGroupInfo = readOnlyList.FirstOrDefault((AudioSessionGroupInfo s) => !s.IsMuted && !string.Equals(s.GroupKey, "#systemsounds", StringComparison.OrdinalIgnoreCase) && !IsOwnProcess(s.ProcessName)) ?? readOnlyList.FirstOrDefault((AudioSessionGroupInfo s) => !string.Equals(s.GroupKey, "#systemsounds", StringComparison.OrdinalIgnoreCase) && !IsOwnProcess(s.ProcessName));
            if (audioSessionGroupInfo != null)
            {
                if (string.IsNullOrWhiteSpace(audioSessionGroupInfo.ProcessName))
                {
                    return audioSessionGroupInfo.GroupKey;
                }
                return audioSessionGroupInfo.ProcessName;
            }
        }
        return text;
        static bool IsOwnProcess(string? name)
        {
            if (!string.IsNullOrWhiteSpace(name) && !string.Equals(name.Trim(), "QuickAudioSwitcher", StringComparison.OrdinalIgnoreCase))
            {
                return string.Equals(name.Trim(), "QuickAudioSwitcher.exe", StringComparison.OrdinalIgnoreCase);
            }
            return true;
        }
    }

        private void OnCcAudioStudioRowClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            OpenAudioStudioSubPanel();
        }

        private void OpenAudioStudioSubPanel()
        {
            _wifiSubOpen = false;
            _btSubOpen = false;
            _powerSubOpen = false;
            _appMixerOpen = false;
            _audioStudioSubOpen = true;
            _notifSubOpen = false;
            UpdateCommandCenterUi();
            PlayUiCue(ToggleCueKind.On);
            AnimateContentEnter(AudioStudioSubPanel, 14.0);
            Morph(CurrentPanelWidth(), PanelPixelHeight(), PanelRadius, PanelPanel);
        }

        private static void StyleStudioRow(Button btn, Border chip, SymbolIcon icon, Border toggleTrack, Border toggleThumb, bool active, Brush tone)
        {
            Color toneColor = tone is SolidColorBrush scb ? scb.Color : Color.FromRgb(0x4C, 0xC2, 0xFF);
            if (active)
            {
                btn.Background = FrozenAlpha(toneColor, 34);
                btn.BorderBrush = FrozenAlpha(toneColor, 128);
                chip.Background = FrozenAlpha(toneColor, 58);
                ((IconElement)icon).Foreground = tone;
                toggleTrack.Background = tone;
                toggleTrack.BorderBrush = tone;
                toggleThumb.HorizontalAlignment = HorizontalAlignment.Right;
            }
            else
            {
                btn.Background = Frozen("#14FFFFFF");
                btn.BorderBrush = Frozen("#24FFFFFF");
                chip.Background = FrozenAlpha(toneColor, 32);
                ((IconElement)icon).Foreground = tone;
                toggleTrack.Background = Frozen("#24FFFFFF");
                toggleTrack.BorderBrush = Frozen("#36FFFFFF");
                toggleThumb.HorizontalAlignment = HorizontalAlignment.Left;
            }
        }

        private void UpdateAudioStudioUi()
        {
            bool autoDuck = _settings.SmartDucking.Enabled;
            bool spatial = _spatial?.IsSpatialAudioEnabled == true;
            bool safeVolMic = _settings.Devices.RememberVolumeOnReconnect && _settings.Devices.MicLockEnabled;
            bool soloActive = _soloFocus?.IsSoloActive == true;
            bool callAutopilot = _settings.Devices.AutoPauseMusicOnCall;

            StyleStudioRow(CcBtnAutoDuck, ChipAutoDuck, IconAutoDuck, ToggleTrackAutoDuck, ToggleThumbAutoDuck, autoDuck, _accentBrush);
            StyleStudioRow(CcBtnSpatial3d, ChipSpatial3d, IconSpatial3d, ToggleTrackSpatial3d, ToggleThumbSpatial3d, spatial, Purple);
            StyleStudioRow(CcBtnSafeVolMic, ChipSafeVolMic, IconSafeVolMic, ToggleTrackSafeVolMic, ToggleThumbSafeVolMic, safeVolMic, Green);

            string soloLabel = Loc.Get("Island_SoloFocus");
            CcBtnSoloFocus.ToolTip = soloActive && !string.IsNullOrWhiteSpace(_soloFocus?.SoloProcessName)
                ? $"{soloLabel}: {_soloFocus.SoloProcessName}"
                : soloLabel;
            StyleStudioRow(CcBtnSoloFocus, ChipSoloFocus, IconSoloFocus, ToggleTrackSoloFocus, ToggleThumbSoloFocus, soloActive, Orange);

            CcBtnCallAutopilot.ToolTip = Loc.Get("Settings_CallAutopilotText");
            StyleStudioRow(CcBtnCallAutopilot, ChipCallAutopilot, IconCallAutopilot, ToggleTrackCallAutopilot, ToggleThumbCallAutopilot, callAutopilot, _accentBrush);

            int activeCount = (autoDuck ? 1 : 0) + (spatial ? 1 : 0) + (safeVolMic ? 1 : 0) + (soloActive ? 1 : 0) + (callAutopilot ? 1 : 0);
            Visibility activeVis = activeCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            CcAudioStudioActiveBadge.Visibility = activeVis;
            AudioStudioSubActiveBadge.Visibility = activeVis;
            if (activeCount > 0)
            {
                string activeLabel = Loc.Format("Island_AudioStudioActiveCountFormat", activeCount);
                CcAudioStudioActiveText.Text = activeLabel;
                AudioStudioSubActiveText.Text = activeLabel;
            }

            BtnPreviewProSurfaces.Visibility = Visibility.Collapsed;
            CcAudioStudioProBadge.Visibility = Visibility.Collapsed;
            AudioStudioSubProBadge.Visibility = Visibility.Collapsed;
        }

        private void OnCcSoloFocusClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (!EnsureProFeature(ProFeature.AudioStudio, Loc.Get("Island_SoloFocus"))) return;
            if (_soloFocus == null) return;

            if (_soloFocus.IsSoloActive)
            {
                _soloFocus.ToggleSoloForProcess(null);
            }
            else
            {
                string? targetProcess = ResolveSoloTargetProcessName();
                _soloFocus.ToggleSoloForProcess(targetProcess);
            }

            UpdateAudioStudioUi();
            NotifyToggleFeedback(CcBtnSoloFocus, Loc.Get("Island_SoloFocus"), _soloFocus.IsSoloActive);
            if (_appMixerOpen && _draggingTileKey == null)
            {
                BuildMixerTab();
            }
        }

        private void OnCcCallAutopilotClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (!EnsureProFeature(ProFeature.AudioStudio, Loc.Get("Island_CallAutopilot"))) return;
            _settings.Devices.AutoPauseMusicOnCall = !_settings.Devices.AutoPauseMusicOnCall;
            SettingsEdited?.Invoke();
            UpdateAudioStudioUi();
            NotifyToggleFeedback(CcBtnCallAutopilot, Loc.Get("Island_CallAutopilot"), _settings.Devices.AutoPauseMusicOnCall);
        }

        private void OnCcAutoDuckClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (!EnsureProFeature(ProFeature.AudioStudio, Loc.Get("Island_StudioDuckTitle"))) return;
            _settings.SmartDucking.Enabled = !_settings.SmartDucking.Enabled;
            SettingsEdited?.Invoke();
            UpdateAudioStudioUi();
            NotifyToggleFeedback(CcBtnAutoDuck, Loc.Get("Island_StudioDuckTitle"), _settings.SmartDucking.Enabled);
        }

        private void OnCcSpatial3dClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (!EnsureProFeature(ProFeature.AudioStudio, Loc.Get("Island_Studio3dTitle"))) return;
            _spatial?.ToggleSpatialAudio(PeekOutput?.Id);
            UpdateAudioStudioUi();
            NotifyToggleFeedback(CcBtnSpatial3d, Loc.Get("Island_Studio3dTitle"), _spatial?.IsSpatialAudioEnabled == true);
        }

        private void OnCcSafeVolMicClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (!EnsureProFeature(ProFeature.AudioStudio, Loc.Get("Island_StudioSafeTitle"))) return;
            bool next = !(_settings.Devices.RememberVolumeOnReconnect && _settings.Devices.MicLockEnabled);
            _settings.Devices.RememberVolumeOnReconnect = next;
            _settings.Devices.MicLockEnabled = next;
            SettingsEdited?.Invoke();
            UpdateAudioStudioUi();
            NotifyToggleFeedback(CcBtnSafeVolMic, Loc.Get("Island_StudioSafeTitle"), next);
        }

        private void OnPreviewProSurfacesClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            PreviewProSurfacesRequested?.Invoke();
        }

        // ------------------------------------------------------------------ Display Brightness Slider

        private void UpdateBrightnessUi()
        {
            if (_draggingBrightness) return;
            int b = BloomSystemService.GetBrightness();
            ApplyBrightnessVisuals(b);
        }

        private void ApplyBrightnessVisuals(int percent)
        {
            int clamped = Math.Clamp(percent, 0, 100);
            _lastBrightnessPercent = clamped;
            CcBrightnessFill.Width = (clamped / 100.0) * CcBrightnessTrack.ActualWidth;
            CcBrightnessPercent.Text = $"{clamped}%";
            CcBrightnessIcon.Opacity = clamped < 35 ? 0.65 : 1.0;
        }

        private void OnCcBrightnessWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Delta == 0) return;
            e.Handled = true;
            int next = Math.Clamp(_lastBrightnessPercent + (e.Delta > 0 ? 5 : -5), 0, 100);
            if (next > 20) _previousBrightness = next;
            ApplyBrightnessVisuals(next);
            BloomSystemService.SetBrightness(next);
        }

        private void ApplyBrightnessPointer(MouseEventArgs e)
        {
            if (CcBrightnessTrackHit.ActualWidth <= 0) return;
            double ratio = Math.Clamp(e.GetPosition(CcBrightnessTrackHit).X / CcBrightnessTrackHit.ActualWidth, 0.0, 1.0);
            int pct = (int)Math.Round(ratio * 100);
            if (pct > 20) _previousBrightness = pct;
            ApplyBrightnessVisuals(pct);
            BloomSystemService.SetBrightness(pct);
        }

        private void OnCcBrightnessToggleClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            int cur = BloomSystemService.GetBrightness();
            int next;
            if (cur > 20)
            {
                _previousBrightness = cur;
                next = 20;
            }
            else
            {
                next = _previousBrightness > 20 ? _previousBrightness : 100;
            }
            ApplyBrightnessVisuals(next);
            BloomSystemService.SetBrightness(next);
            PulseControl(sender as UIElement);
            PlayUiCue(next > 20 ? ToggleCueKind.On : ToggleCueKind.Off);
        }

        private void OnCcBrightnessDown(object sender, MouseButtonEventArgs e)
        {
            _draggingBrightness = true;
            CcBrightnessTrackHit.CaptureMouse();
            ApplyBrightnessPointer(e);
            e.Handled = true;
        }

        private void OnCcBrightnessMove(object sender, MouseEventArgs e)
        {
            if (_draggingBrightness && e.LeftButton == MouseButtonState.Pressed) ApplyBrightnessPointer(e);
        }

        private void OnCcBrightnessUp(object sender, MouseButtonEventArgs e)
        {
            if (!_draggingBrightness) return;
            _draggingBrightness = false;
            CcBrightnessTrackHit.ReleaseMouseCapture();
            e.Handled = true;
        }

        // ------------------------------------------------------------------ Panel 2: Calendar & Pomodoro Timer Split View (404px)

        private void ApplyFocusMute(bool mute)
        {
            _focusMutedApplied = mute;
            _ = Task.Run(() =>
            {
                try
                {
                    _sessions?.SetSessionMute("#systemsounds", mute);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            });
        }

        private void RunPomodoroSleepFadeAsync()
        {
            var output = PeekOutput;
            var devices = _devices;
            var nowPlaying = _nowPlaying;
            _ = Task.Run(async () =>
            {
                try
                {
                    if (devices != null && output != null)
                    {
                        string devId = output.Id;
                        float origVol = Math.Clamp(output.MasterVolume, 0f, 1f);
                        bool wasMuted = output.IsMuted;
                        if (!wasMuted && origVol > 0.01f)
                        {
                            const int steps = 30;
                            for (int i = 1; i <= steps; i++)
                            {
                                float level = origVol * (1f - (float)i / steps);
                                devices.SetMasterVolume(devId, level);
                                await Task.Delay(100).ConfigureAwait(false);
                            }
                        }

                        if (nowPlaying != null)
                        {
                            await nowPlaying.PauseAllAsync().ConfigureAwait(false);
                        }

                        await Task.Delay(250).ConfigureAwait(false);
                        if (!wasMuted)
                        {
                            devices.SetMasterVolume(devId, origVol);
                        }
                    }
                    else if (nowPlaying != null)
                    {
                        await nowPlaying.PauseAllAsync().ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            });
        }

        private void OnClockAndPomodoroTick()
        {
            if (_timerRunning)
            {
                if (_timerRemainingSeconds > 1)
                {
                    _timerRemainingSeconds--;
                }
                else
                {
                    _timerRemainingSeconds = 0;
                    _timerRunning = false;
                    _timerFinished = true;
                    if (_focusMutedApplied) ApplyFocusMute(false);
                    if (_pomodoroSleepFade)
                    {
                        RunPomodoroSleepFadeAsync();
                    }
                    else
                    {
                        BloomSystemService.PlayTimerChime();
                    }
                }
                UpdatePomodoroUi();
                UpdateActivityBubbles();
            }
            UpdateTopClockAndTimerUi();
            if (_mode == Mode.Panel && _activeTab == NotchTab.CommandCenter && _powerSubOpen)
            {
                UpdatePowerTelemetry();
            }
        }

        private void UpdateTopClockAndTimerUi()
        {
            string nowStr = DateTime.Now.ToString("HH:mm");
            TopClockText.Text = nowStr;

            bool showTimer = _timerRemainingSeconds > 0 || _timerFinished;
            TopClockText.Visibility = showTimer ? Visibility.Collapsed : Visibility.Visible;
            TopTimerPanel.Visibility = showTimer ? Visibility.Visible : Visibility.Collapsed;

            if (showTimer)
            {
                string tStr = _timerFinished ? "00:00" : BloomSystemService.FormatTimerClock(_timerRemainingSeconds);
                Brush tone = _timerFinished ? Orange : Green;
                TopTimerText.Text = tStr;
                TopTimerText.Foreground = tone;
                TopTimerBellIcon.Foreground = tone;
                PanelClockText.Text = $"⏱ {tStr}";
                PanelClockText.Foreground = tone;
            }
            else
            {
                PanelClockText.Text = nowStr;
                PanelClockText.Foreground = (Brush)FindResource("IslandText");
            }
        }

        private void BuildCalendarGrid()
        {
            ScheduleMinimalRefresh();
            CalendarMonthLabel.Text = _calendarMonth.ToString("MMMM yyyy");
            CalendarDayHeadersGrid.Children.Clear();
            CalendarDaysGrid.Children.Clear();
            _calendarTodayCell = null;

            var today = DateTime.Today;
            bool isCurrentMonth = _calendarMonth.Year == today.Year && _calendarMonth.Month == today.Month;
            BtnCalendarToday.Visibility = (!isCurrentMonth || _selectedCalendarDate.Date != today)
                ? Visibility.Visible
                : Visibility.Collapsed;
            BtnCalendarToday.Background = _accentBgSoft;
            BtnCalendarToday.Foreground = _accentBrush;

            bool mondayFirst = _settings.DynamicIsland.CalendarMondayFirst;
            string[] headers = mondayFirst
                ? ["M", "T", "W", "T", "F", "S", "S"]
                : ["S", "M", "T", "W", "T", "F", "S"];

            for (int col = 0; col < headers.Length; col++)
            {
                bool isWeekendCol = mondayFirst ? (col >= 5) : (col == 0 || col == 6);
                CalendarDayHeadersGrid.Children.Add(new TextBlock
                {
                    Text = headers[col],
                    FontSize = 9,
                    FontWeight = FontWeights.Bold,
                    Foreground = isWeekendCol ? Frozen("#88FF99A4") : Frozen("#77FFFFFF"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            var notes = _settings.DynamicIsland.CalendarNotes;
            var firstOfMonth = new DateTime(_calendarMonth.Year, _calendarMonth.Month, 1);
            int dow = (int)firstOfMonth.DayOfWeek; // 0 = Sunday .. 6 = Saturday
            int leadDays = mondayFirst ? ((dow + 6) % 7) : dow;
            var gridStart = firstOfMonth.AddDays(-leadDays);

            for (int i = 0; i < 42; i++)
            {
                var date = gridStart.AddDays(i);
                bool inMonth = date.Month == _calendarMonth.Month;
                bool isToday = date == today;
                bool isSelected = date == _selectedCalendarDate.Date;
                bool isWeekend = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
                string key = date.ToString("yyyy-MM-dd");
                bool hasNote = notes != null && notes.TryGetValue(key, out var noteVal) && !string.IsNullOrWhiteSpace(noteVal);

                var dayTxt = new TextBlock
                {
                    Text = date.Day.ToString(),
                    FontSize = 9.5,
                    FontWeight = (isToday || isSelected) ? FontWeights.Bold : FontWeights.Medium,
                    Foreground = isToday
                        ? ContrastForegroundFor(_accentColor)
                        : inMonth
                            ? (isWeekend ? Frozen("#CCF8B4BD") : Frozen("#E6FFFFFF"))
                            : Frozen("#3CFFFFFF"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };

                var cellContent = new Grid();
                cellContent.Children.Add(dayTxt);
                if (hasNote)
                {
                    cellContent.Children.Add(new Ellipse
                    {
                        Width = 3.5,
                        Height = 3.5,
                        Fill = isToday ? ContrastForegroundFor(_accentColor) : _accentBrush,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        Margin = new Thickness(0, 0, 0, 1),
                        IsHitTestVisible = false
                    });
                }

                var cell = new Border
                {
                    Width = 22,
                    Height = 22,
                    CornerRadius = new CornerRadius(11),
                    Background = isToday ? _accentBrush : (isSelected ? _accentBgSoft : Brushes.Transparent),
                    BorderBrush = (!isToday && isSelected) ? _accentBorder : Brushes.Transparent,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Cursor = Cursors.Hand,
                    Child = cellContent
                };

                var capturedDate = date;
                cell.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    if (_isEditingNote) CommitCalendarNote();
                    _selectedCalendarDate = capturedDate;
                    if (capturedDate.Month != _calendarMonth.Month || capturedDate.Year != _calendarMonth.Year)
                    {
                        _calendarMonth = new DateTime(capturedDate.Year, capturedDate.Month, 1);
                    }
                    BuildCalendarGrid();
                };

                if (isToday) _calendarTodayCell = cell;
                CalendarDaysGrid.Children.Add(cell);
            }

            UpdateCalendarNoteUi();
        }

        private void UpdateCalendarNoteUi()
        {
            var date = _selectedCalendarDate.Date;
            string key = date.ToString("yyyy-MM-dd");
            bool isToday = date == DateTime.Today;
            CalendarSelectedDateLabel.Text = isToday
                ? $"{Loc.Get("Island_CalendarToday")} · {date:ddd, MMM d}"
                : date.ToString("ddd, MMM d, yyyy");

            string existing = "";
            if (_settings.DynamicIsland.CalendarNotes != null &&
                _settings.DynamicIsland.CalendarNotes.TryGetValue(key, out var val) &&
                !string.IsNullOrWhiteSpace(val))
            {
                existing = val;
            }

            _suppressNoteChange = true;
            CalendarNoteBox.Text = existing;
            _suppressNoteChange = false;

            CalendarNotePlaceholderText.Visibility = string.IsNullOrEmpty(existing) ? Visibility.Visible : Visibility.Collapsed;
            BtnCalendarNoteClear.Visibility = string.IsNullOrEmpty(existing) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void CommitCalendarNote()
        {
            _isEditingNote = false;
            string key = _selectedCalendarDate.Date.ToString("yyyy-MM-dd");
            string text = (CalendarNoteBox.Text ?? string.Empty).Trim();
            _settings.DynamicIsland.CalendarNotes ??= [];

            bool changed = false;
            if (string.IsNullOrEmpty(text))
            {
                changed = _settings.DynamicIsland.CalendarNotes.Remove(key);
            }
            else
            {
                if (!_settings.DynamicIsland.CalendarNotes.TryGetValue(key, out var old) || old != text)
                {
                    _settings.DynamicIsland.CalendarNotes[key] = text;
                    changed = true;
                }
            }

            if (changed)
            {
                SettingsEdited?.Invoke();
                BuildCalendarGrid();
            }
        }

        private void OnCalendarNoteGotFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            _isEditingNote = true;
            Activate();
        }

        private void OnCalendarNoteLostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            CommitCalendarNote();
        }

        private void OnCalendarNoteTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressNoteChange) return;
            bool empty = string.IsNullOrEmpty(CalendarNoteBox.Text);
            CalendarNotePlaceholderText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            BtnCalendarNoteClear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnCalendarNoteKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                CommitCalendarNote();
                if (_mode == Mode.Panel) PanelPanel.Focus();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                _isEditingNote = false;
                UpdateCalendarNoteUi();
                if (_mode == Mode.Panel) PanelPanel.Focus();
            }
        }

        private void OnCalendarNoteClearClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            CalendarNoteBox.Text = string.Empty;
            CommitCalendarNote();
        }

        private void OnCalendarTodayBtnClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_isEditingNote) CommitCalendarNote();
            _selectedCalendarDate = DateTime.Today;
            _calendarMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            BuildCalendarGrid();
        }

        private void OnPrevMonthClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_isEditingNote) CommitCalendarNote();
            _calendarMonth = _calendarMonth.AddMonths(-1);
            BuildCalendarGrid();
        }

        private void OnNextMonthClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_isEditingNote) CommitCalendarNote();
            _calendarMonth = _calendarMonth.AddMonths(1);
            BuildCalendarGrid();
        }

        private void OnCalendarResetTodayClicked(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_isEditingNote) CommitCalendarNote();
            _selectedCalendarDate = DateTime.Today;
            _calendarMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            BuildCalendarGrid();
        }

        private void OnTimerBreak5Clicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            _timerDurationSeconds = 5 * 60;
            _timerRemainingSeconds = 5 * 60;
            _timerFinished = false;
            _timerRunning = true;
            AnimateOdometerClock();
            UpdatePomodoroUi();
            UpdateTopClockAndTimerUi();
            UpdateActivityBubbles();
            PlayUiCue(ToggleCueKind.On);
        }

        private void UpdateTimerRingProgress()
        {
            double ratio;
            if (_timerFinished)
            {
                ratio = 1.0;
            }
            else if (_timerRunning || _timerRemainingSeconds > 0)
            {
                ratio = _timerDurationSeconds > 0
                    ? Math.Clamp((double)_timerRemainingSeconds / _timerDurationSeconds, 0.0, 1.0)
                    : 0.0;
            }
            else
            {
                ratio = 1.0;
            }

            TimerRingProgress.Stroke = _timerFinished ? Green : (_timerRunning ? _accentBrush : (_timerRemainingSeconds > 0 ? Orange : _accentBrush));

            if (ratio <= 0.002)
            {
                TimerRingProgress.Data = null;
                return;
            }

            const double cx = 48.0;
            const double cy = 48.0;
            const double r = 43.75;
            double sweep = Math.Min(ratio, 0.9999) * 360.0;
            double rad = (sweep - 90.0) * Math.PI / 180.0;
            var start = new Point(cx, cy - r);
            var end = new Point(cx + r * Math.Cos(rad), cy + r * Math.Sin(rad));
            bool largeArc = sweep > 180.0;

            var geom = new StreamGeometry();
            using (var ctx = geom.Open())
            {
                ctx.BeginFigure(start, isFilled: false, isClosed: false);
                ctx.ArcTo(end, new Size(r, r), 0, largeArc, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
            }
            geom.Freeze();
            TimerRingProgress.Data = geom;
        }

        private void UpdatePomodoroUi()
        {
            ScheduleMinimalRefresh();
            int displaySecs = (_timerRunning || _timerRemainingSeconds > 0 || _timerFinished)
                ? _timerRemainingSeconds
                : _timerDurationSeconds;

            TimerClockText.Text = BloomSystemService.FormatTimerClock(displaySecs);
            TimerClockText.Foreground = _timerFinished ? Green : (Brush)FindResource("IslandText");

            if (_timerFinished)
            {
                TimerStatusText.Text = Loc.Get("Island_TimerDone");
                TimerStatusText.Foreground = Green;
            }
            else if (_timerRunning)
            {
                TimerStatusText.Text = Loc.Get("Island_TimerRunning");
                TimerStatusText.Foreground = _accentBrush;
            }
            else if (_timerRemainingSeconds > 0)
            {
                TimerStatusText.Text = Loc.Get("Island_TimerPaused");
                TimerStatusText.Foreground = Orange;
            }
            else
            {
                TimerStatusText.Text = Loc.Get("Island_TimerReady");
                TimerStatusText.Foreground = (Brush)FindResource("IslandSubtext");
            }

            UpdateTimerRingProgress();

            TimerPlayPauseBtn.Visibility = _timerFinished ? Visibility.Collapsed : Visibility.Visible;
            TimerBreak5Btn.Visibility = _timerFinished ? Visibility.Visible : Visibility.Collapsed;
            TimerPlayPauseIcon.Symbol = _timerRunning ? SymbolRegular.Pause24 : SymbolRegular.Play24;
            TimerPlayPauseLabel.Text = _timerRunning ? "Pause" : (_timerRemainingSeconds > 0 ? "Resume" : "Start");

            StyleTabButton(TimerPreset5Btn, _timerDurationSeconds == 5 * 60 && !_timerFinished);
            StyleTabButton(TimerPreset15Btn, _timerDurationSeconds == 15 * 60 && !_timerFinished);
            StyleTabButton(TimerPreset25Btn, _timerDurationSeconds == 25 * 60 && !_timerFinished);
            StyleTabButton(TimerPreset50Btn, _timerDurationSeconds == 50 * 60 && !_timerFinished);

            StyleProToggleButton(TimerBtnFocusMute, _focusMuteSystemSounds, _accentBrush, _accentBgMedium, _accentBorder);
            StyleProToggleButton(TimerBtnSleepFade, _pomodoroSleepFade, Purple, "#33A78BFA", "#88A78BFA");
            TimerProBadge.Visibility = Visibility.Collapsed;
        }

        private void AnimateOdometerClock()
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            TimerClockTransform.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(-8, 0, TimeSpan.FromMilliseconds(160))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
        }

        private void OnTimerClockClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_timerRunning) return;
            _isEditingTimer = true;
            TimerEditBox.Text = BloomSystemService.FormatTimerClock(_timerDurationSeconds);
            TimerClockBtn.Visibility = Visibility.Hidden;
            TimerEditBox.Visibility = Visibility.Visible;
            Activate();
            TimerEditBox.Focus();
            TimerEditBox.SelectAll();
        }

        private void FinishTimerEdit(bool commit)
        {
            if (!_isEditingTimer) return;
            _isEditingTimer = false;
            TimerEditBox.Visibility = Visibility.Collapsed;
            TimerClockBtn.Visibility = Visibility.Visible;

            if (commit && TryParseTimerInput(TimerEditBox.Text, out int parsedSeconds))
            {
                _timerDurationSeconds = parsedSeconds;
                _timerRemainingSeconds = 0;
                _timerFinished = false;
                AnimateOdometerClock();
                UpdatePomodoroUi();
                UpdateTopClockAndTimerUi();
            }
            if (_mode == Mode.Panel) PanelPanel.Focus();
        }

        private static bool TryParseTimerInput(string? raw, out int totalSeconds)
        {
            totalSeconds = 0;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim();

            if (s.Contains(':'))
            {
                string[] parts = s.Split(':');
                if (parts.Length == 2 &&
                    int.TryParse(parts[0].Trim(), out int mins) &&
                    int.TryParse(parts[1].Trim(), out int secs) &&
                    mins >= 0 && secs >= 0)
                {
                    totalSeconds = Math.Clamp(mins * 60 + secs, 10, 180 * 60);
                    return true;
                }
                return false;
            }

            if (s.Length >= 3 && int.TryParse(s, out int mmss) && mmss >= 100)
            {
                int mins = mmss / 100;
                int secs = mmss % 100;
                totalSeconds = Math.Clamp(mins * 60 + secs, 10, 180 * 60);
                return true;
            }

            if (int.TryParse(s, out int minsOnly) && minsOnly > 0)
            {
                totalSeconds = Math.Clamp(minsOnly * 60, 10, 180 * 60);
                return true;
            }

            return false;
        }

        private void OnTimerEditBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                FinishTimerEdit(commit: true);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                FinishTimerEdit(commit: false);
                e.Handled = true;
            }
        }

        private void OnTimerEditBoxLostFocus(object sender, RoutedEventArgs e)
        {
            if (_isEditingTimer) FinishTimerEdit(commit: true);
        }

        private void OnTimerClockWheel(object sender, MouseWheelEventArgs e)
        {
            if (_timerRunning || e.Delta == 0) return;
            e.Handled = true;
            int deltaSec = e.Delta > 0 ? 60 : -60;
            _timerDurationSeconds = Math.Clamp(_timerDurationSeconds + deltaSec, 60, 180 * 60);
            _timerRemainingSeconds = 0;
            _timerFinished = false;
            AnimateOdometerClock();
            UpdatePomodoroUi();
            UpdateTopClockAndTimerUi();
        }

        private void OnTimerPlayPauseClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_timerFinished)
            {
                _timerFinished = false;
                _timerRemainingSeconds = _timerDurationSeconds;
                _timerRunning = true;
            }
            else if (_timerRunning)
            {
                _timerRunning = false;
            }
            else
            {
                if (_timerRemainingSeconds <= 0) _timerRemainingSeconds = _timerDurationSeconds;
                _timerRunning = true;
            }

            if (_timerRunning && _focusMuteSystemSounds) ApplyFocusMute(true);
            else if (!_timerRunning && _focusMutedApplied) ApplyFocusMute(false);

            UpdatePomodoroUi();
            UpdateTopClockAndTimerUi();
            UpdateActivityBubbles();
            PulseControl(sender as UIElement);
            PlayUiCue(_timerRunning ? ToggleCueKind.On : ToggleCueKind.Off);
        }

        private void ResetPomodoroTimer()
        {
            _timerRunning = false;
            _timerFinished = false;
            _timerRemainingSeconds = 0;
            if (_focusMutedApplied) ApplyFocusMute(false);
            AnimateOdometerClock();
            UpdatePomodoroUi();
            UpdateTopClockAndTimerUi();
            UpdateActivityBubbles();
        }

        private void OnTimerResetClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            PulseControl(sender as UIElement);
            PlayUiCue(ToggleCueKind.Off);
            ResetPomodoroTimer();
        }

        private void StartPresetTimer(int minutes)
        {
            _timerDurationSeconds = minutes * 60;
            _timerRemainingSeconds = minutes * 60;
            _timerFinished = false;
            _timerRunning = true;
            if (_focusMuteSystemSounds) ApplyFocusMute(true);
            AnimateOdometerClock();
            UpdatePomodoroUi();
            UpdateTopClockAndTimerUi();
            UpdateActivityBubbles();
            PlayUiCue(ToggleCueKind.On);
        }

        private void OnTimerPreset5Clicked(object sender, RoutedEventArgs e) { e.Handled = true; StartPresetTimer(5); }
        private void OnTimerPreset15Clicked(object sender, RoutedEventArgs e) { e.Handled = true; StartPresetTimer(15); }
        private void OnTimerPreset25Clicked(object sender, RoutedEventArgs e) { e.Handled = true; StartPresetTimer(25); }
        private void OnTimerPreset50Clicked(object sender, RoutedEventArgs e) { e.Handled = true; StartPresetTimer(50); }

        private void OnTimerFocusMuteClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (!EnsureProFeature(ProFeature.AudioStudio, Loc.Get("Island_TimerFocusMute"))) return;
            _focusMuteSystemSounds = !_focusMuteSystemSounds;
            if (_timerRunning)
            {
                ApplyFocusMute(_focusMuteSystemSounds);
            }
            else if (!_focusMuteSystemSounds && _focusMutedApplied)
            {
                ApplyFocusMute(false);
            }
            UpdatePomodoroUi();
            NotifyToggleFeedback(TimerBtnFocusMute, Loc.Get("Island_TimerFocusMute"), _focusMuteSystemSounds);
        }

        private void OnTimerSleepFadeClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (!EnsureProFeature(ProFeature.AudioStudio, Loc.Get("Island_TimerSleepFade"))) return;
            _pomodoroSleepFade = !_pomodoroSleepFade;
            UpdatePomodoroUi();
            NotifyToggleFeedback(TimerBtnSleepFade, Loc.Get("Island_TimerSleepFade"), _pomodoroSleepFade);
        }

        // ------------------------------------------------------------------ View 4: Music Player (Apple Music / Alcove Liquid Glass)

        private static readonly Brush TitleMarqueeFadeMask = CreateTitleMarqueeFadeMask();

        private static Brush CreateTitleMarqueeFadeMask()
        {
            var b = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.5),
                EndPoint = new Point(1, 0.5),
                GradientStops = new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0x00, 0x00, 0x00, 0x00), 0.00),
                    new GradientStop(Color.FromArgb(0xFF, 0x00, 0x00, 0x00), 0.05),
                    new GradientStop(Color.FromArgb(0xFF, 0x00, 0x00, 0x00), 0.93),
                    new GradientStop(Color.FromArgb(0x00, 0x00, 0x00, 0x00), 1.00),
                }
            };
            b.Freeze();
            return b;
        }

        private void ApplyMediaLayout()
        {
            ScheduleMinimalRefresh();
            bool compact = IsCompactMediaLayout;
            bool isWidescreen = !compact && _artImage != null && _artImage.PixelWidth > _artImage.PixelHeight * 1.35;
            double artH = compact ? 50 : (isWidescreen ? 61 : 68);
            double artW = compact ? 50 : (isWidescreen ? 108 : 68);
            double rad = compact ? 12 : (isWidescreen ? 10 : 15);

            NotchMediaArtHost.Width = artW;
            NotchMediaArtHost.Height = artH;
            NotchMediaArtBtn.Width = artW;
            NotchMediaArtBtn.Height = artH;
            NotchMediaArtBorder.Width = artW;
            NotchMediaArtBorder.Height = artH;
            NotchMediaArtBorder.CornerRadius = new CornerRadius(rad);
            NotchMediaArtGlow.Width = artW;
            NotchMediaArtGlow.Height = artH;
            NotchMediaVolRow.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            UpdateTabChevrons();
        }

        private void OnMediaCardArtClicked(object sender, MouseButtonEventArgs e) => OnNotchMediaArtClicked(sender, e);

        private void OnNotchMediaArtClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            _settings.DynamicIsland.MediaLayout = IsCompactMediaLayout ? "classic" : "compact";
            SettingsEdited?.Invoke();
            ApplyMediaLayout();
            if (_mode == Mode.Panel && _activeTab == NotchTab.Media)
            {
                Morph(CurrentPanelWidth(), PanelPixelHeight(), PanelRadius, PanelPanel);
            }
            else if (_mode == Mode.Media)
            {
                OpenNotchView(NotchTab.Media);
            }
        }

        private void OnNotchMediaSourceClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_nowPlaying?.Sessions.Count >= 2)
            {
                _nowPlaying.CycleSession();
            }
        }

        private void OnQuickLaunchYouTubeClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            BloomSystemService.OpenUri("https://www.youtube.com");
        }

        private void OnQuickLaunchYtMusicClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            BloomSystemService.OpenUri("https://music.youtube.com");
        }

        private void OnQuickLaunchSpotifyClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "spotify:",
                    UseShellExecute = true
                });
            }
            catch
            {
                BloomSystemService.OpenUri("https://open.spotify.com");
            }
        }

        private async void OnShuffleClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_nowPlaying != null) await _nowPlaying.ToggleShuffleAsync();
        }

        private async void OnRepeatClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_nowPlaying != null) await _nowPlaying.CycleRepeatAsync();
        }

        private void OnTitleMarqueeEnter(object sender, MouseEventArgs e) => StartTitleMarquee();

        private void OnTitleMarqueeLeave(object sender, MouseEventArgs e) => StopTitleMarquee();

        private void StartTitleMarquee()
        {
            TitleMarqueeTransform.BeginAnimation(TranslateTransform.XProperty, null);
            TitleMarqueeTransform.X = 0;

            double hostW = TitleMarqueeHost.ActualWidth;
            if (hostW <= 0)
            {
                TitleMarqueeHost.OpacityMask = null;
                return;
            }

            NotchMediaTitle.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double textW = NotchMediaTitle.DesiredSize.Width;
            double overflow = textW - hostW;
            if (overflow <= 4)
            {
                TitleMarqueeHost.OpacityMask = null;
                return;
            }

            TitleMarqueeHost.OpacityMask = TitleMarqueeFadeMask;
            var anim = new DoubleAnimation(0, -(overflow + 10), TimeSpan.FromSeconds(Math.Max(2.6, (overflow + 10) / 24.0)))
            {
                BeginTime = TimeSpan.FromMilliseconds(220),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            TitleMarqueeTransform.BeginAnimation(TranslateTransform.XProperty, anim);
        }

        private void StopTitleMarquee()
        {
            TitleMarqueeTransform.BeginAnimation(TranslateTransform.XProperty, null);
            TitleMarqueeTransform.X = 0;
            double hostW = TitleMarqueeHost.ActualWidth;
            if (hostW > 0)
            {
                NotchMediaTitle.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                TitleMarqueeHost.OpacityMask = NotchMediaTitle.DesiredSize.Width - hostW > 4 ? TitleMarqueeFadeMask : null;
            }
            else
            {
                TitleMarqueeHost.OpacityMask = null;
            }
        }

        private void UpdateTitleMarquee() => StopTitleMarquee();

        private async void ApplyNotchSeek(MouseEventArgs e, bool commit)
        {
            var np = _nowPlaying?.Current;
            if (_nowPlaying == null || np is not { CanSeek: true } || NotchSeekHit.ActualWidth <= 0) return;
            double ratio = Math.Clamp(e.GetPosition(NotchSeekHit).X / NotchSeekHit.ActualWidth, 0, 1);
            var target = TimeSpan.FromTicks((long)(np.Duration.Ticks * ratio));
            double fillW = NotchSeekHit.ActualWidth * ratio;
            NotchSeekFill.Width = fillW;
            NotchSeekThumbX.X = Math.Clamp(fillW - 5, 0, Math.Max(0, NotchSeekHit.ActualWidth - 10));
            NotchElapsedText.Text = FormatTime(target);
            var rem = np.Duration > target ? np.Duration - target : TimeSpan.Zero;
            NotchRemainingText.Text = $"-{FormatTime(rem)}";
            if (commit) await _nowPlaying.SeekAsync(target);
        }

        private void OnNotchSeekDown(object sender, MouseButtonEventArgs e)
        {
            if (_nowPlaying?.Current is not { CanSeek: true }) return;
            _draggingNotchSeek = true;
            NotchSeekHit.CaptureMouse();
            ApplyNotchSeek(e, commit: false);
            e.Handled = true;
        }

        private void OnNotchSeekMove(object sender, MouseEventArgs e)
        {
            if (_draggingNotchSeek && e.LeftButton == MouseButtonState.Pressed) ApplyNotchSeek(e, commit: false);
        }

        private void OnNotchSeekUp(object sender, MouseButtonEventArgs e)
        {
            if (!_draggingNotchSeek) return;
            _draggingNotchSeek = false;
            NotchSeekHit.ReleaseMouseCapture();
            ApplyNotchSeek(e, commit: true);
            e.Handled = true;
        }

        private static string ShortOutputName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Output";
            int paren = name.IndexOf('(');
            string trimmed = paren > 1 ? name[..paren].Trim() : name.Trim();
            return string.IsNullOrWhiteSpace(trimmed) ? name.Trim() : trimmed;
        }

        private DateTime _lastVolEditUtc = DateTime.MinValue;
        private double _targetVolRatio = -1.0;

        private static void SetBarWidthSmooth(Border fill, double targetW, int animateMs)
        {
            double clampedW = Math.Max(0.0, targetW);
            if (animateMs <= 0)
            {
                fill.BeginAnimation(WidthProperty, null);
                fill.Width = clampedW;
                return;
            }
            double fromW = double.IsNaN(fill.Width) ? fill.ActualWidth : fill.Width;
            if (Math.Abs(fromW - clampedW) < 0.5)
            {
                fill.BeginAnimation(WidthProperty, null);
                fill.Width = clampedW;
                return;
            }
            var anim = new DoubleAnimation(fromW, clampedW, TimeSpan.FromMilliseconds(animateMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.HoldEnd
            };
            fill.BeginAnimation(WidthProperty, anim);
        }

        private void ApplyNotchVolumeVisual(double ratio, bool muted, int animateMs)
        {
            double clamped = Math.Clamp(ratio, 0.0, 1.0);
            int pctInt = muted ? 0 : (int)Math.Round(clamped * 100);
            string pctStr = $"{pctInt}%";
            // Use app accent color for normal levels; shift to warning amber/red only above 80%
            Brush fillBrush = muted
                ? Frozen("#FF8A8A8A")
                : pctInt > 90
                    ? Red
                    : pctInt > 80
                        ? Orange
                        : InBarSliderFill;
            var volSym = muted || clamped <= 0.001 ? SymbolRegular.SpeakerMute24 : SymbolRegular.Speaker224;
            var volFg = muted ? Red : (Brush)FindResource("IslandText");

            NotchVolMuteIcon.Symbol = volSym;
            NotchVolMuteIcon.Foreground = volFg;
            NotchVolFill.Background = fillBrush;
            if (NotchVolTrack.ActualWidth > 0)
            {
                SetBarWidthSmooth(NotchVolFill, clamped * NotchVolTrack.ActualWidth, animateMs);
            }
            NotchVolPercent.Text = pctStr;

            NotchMediaVolMuteIcon.Symbol = volSym;
            NotchMediaVolMuteIcon.Foreground = volFg;
            NotchMediaVolFill.Background = fillBrush;
            if (NotchMediaVolTrack.ActualWidth > 0)
            {
                SetBarWidthSmooth(NotchMediaVolFill, clamped * NotchMediaVolTrack.ActualWidth, animateMs);
            }
            NotchMediaVolPercent.Text = pctStr;

            AudioCompactVolMuteIcon.Symbol = volSym;
            AudioCompactVolMuteIcon.Foreground = volFg;
            AudioCompactVolFill.Background = fillBrush;
            if (AudioCompactVolTrack.ActualWidth > 0)
            {
                SetBarWidthSmooth(AudioCompactVolFill, clamped * AudioCompactVolTrack.ActualWidth, animateMs);
            }
            AudioCompactVolPercent.Text = pctStr;
        }

        private string? _mediaAppSessionKey;
        private bool _draggingNotchAppVol;

        private void UpdateMediaAppVolumeRow()
        {
            var np = _nowPlaying?.Current;
            if (np == null || _sessions == null)
            {
                _mediaAppSessionKey = null;
                NotchMediaAppVolRow.Visibility = Visibility.Collapsed;
                return;
            }

            var activeSessions = _sessions.GetActiveSessions();
            AudioSessionGroupInfo? match = null;
            string srcLower = (np.SourceApp ?? "").ToLowerInvariant();
            string idLower = (np.SourceAppId ?? "").ToLowerInvariant();
            foreach (var s in activeSessions)
            {
                string pLower = (s.ProcessName ?? "").ToLowerInvariant();
                string dLower = (s.DisplayName ?? "").ToLowerInvariant();
                if ((!string.IsNullOrEmpty(srcLower) && (pLower.Contains(srcLower) || dLower.Contains(srcLower))) ||
                    (!string.IsNullOrEmpty(idLower) && idLower.Contains(pLower)))
                {
                    match = s;
                    break;
                }
            }

            if (match == null)
            {
                _mediaAppSessionKey = null;
                NotchMediaAppVolRow.Visibility = Visibility.Collapsed;
                return;
            }

            _mediaAppSessionKey = match.GroupKey;
            NotchMediaAppVolRow.Visibility = Visibility.Visible;
            NotchMediaAppVolName.Text = string.IsNullOrWhiteSpace(np.SourceApp) ? match.DisplayName : np.SourceApp;
            if (_draggingNotchAppVol) return;

            double ratio = match.IsMuted ? 0 : Math.Clamp(match.Volume, 0f, 1f);
            NotchMediaAppVolPercent.Text = match.IsMuted ? "0%" : $"{(int)Math.Round(ratio * 100)}%";
            NotchMediaAppVolFill.Background = match.IsMuted ? Frozen("#FF8A8A8A") : InBarSliderFill;
            if (NotchMediaAppVolTrack.ActualWidth > 0)
            {
                NotchMediaAppVolFill.Width = ratio * NotchMediaAppVolTrack.ActualWidth;
            }
        }

        private void ApplyNotchAppVolPointer(MouseEventArgs e)
        {
            if (_sessions == null || string.IsNullOrEmpty(_mediaAppSessionKey) || NotchMediaAppVolHit.ActualWidth <= 0) return;
            double ratio = Math.Clamp(e.GetPosition(NotchMediaAppVolHit).X / NotchMediaAppVolHit.ActualWidth, 0, 1);
            NotchMediaAppVolPercent.Text = $"{(int)Math.Round(ratio * 100)}%";
            NotchMediaAppVolFill.Background = InBarSliderFill;
            NotchMediaAppVolFill.Width = ratio * NotchMediaAppVolHit.ActualWidth;
            _sessions.SetSessionVolume(_mediaAppSessionKey, (float)ratio);
        }

        private void OnNotchAppVolDown(object sender, MouseButtonEventArgs e)
        {
            if (string.IsNullOrEmpty(_mediaAppSessionKey)) return;
            _draggingNotchAppVol = true;
            NotchMediaAppVolHit.CaptureMouse();
            ApplyNotchAppVolPointer(e);
            e.Handled = true;
        }

        private void OnNotchAppVolMove(object sender, MouseEventArgs e)
        {
            if (_draggingNotchAppVol && e.LeftButton == MouseButtonState.Pressed) ApplyNotchAppVolPointer(e);
        }

        private void OnNotchAppVolUp(object sender, MouseButtonEventArgs e)
        {
            if (!_draggingNotchAppVol) return;
            _draggingNotchAppVol = false;
            NotchMediaAppVolHit.ReleaseMouseCapture();
            ApplyNotchAppVolPointer(e);
            e.Handled = true;
        }

        private void UpdateNotchVolume()
        {
            var output = PeekOutput;
            string devName = ShortOutputName(output?.Name);
            NotchMediaOutputText.Text = devName;
            NotchMediaOutputBtn.ToolTip = output?.DisplayName ?? output?.Name ?? devName;
            if (_draggingNotchVol) return;

            bool muted = output?.IsMuted == true;
            float vol = muted ? 0f : (output?.MasterVolume ?? 0f);
            double clamped = Math.Clamp(vol, 0f, 1f);
            _targetVolRatio = clamped;
            ApplyNotchVolumeVisual(clamped, muted, animateMs: 60);
            UpdateMediaAppVolumeRow();
        }

        private void ApplyNotchVolumePointer(object sender, MouseEventArgs e)
        {
            var output = PeekOutput;
            var hit = sender as FrameworkElement ?? NotchVolTrackHit;
            if (_devices == null || output == null || hit.ActualWidth <= 0) return;
            double ratio = Math.Clamp(e.GetPosition(hit).X / hit.ActualWidth, 0, 1);

            _targetVolRatio = ratio;
            _lastVolEditUtc = DateTime.UtcNow;
            ApplyNotchVolumeVisual(ratio, muted: false, animateMs: 0);

            QueueIslandMasterVolume(output.Id, (float)ratio, output.IsMuted);
        }

        private void OnNotchVolDown(object sender, MouseButtonEventArgs e)
        {
            _draggingNotchVol = true;
            if (sender is UIElement el) el.CaptureMouse();
            ApplyNotchVolumePointer(sender, e);
            e.Handled = true;
        }

        private void OnNotchVolMove(object sender, MouseEventArgs e)
        {
            if (_draggingNotchVol && e.LeftButton == MouseButtonState.Pressed) ApplyNotchVolumePointer(sender, e);
        }

        private void OnNotchVolUp(object sender, MouseButtonEventArgs e)
        {
            if (!_draggingNotchVol) return;
            _draggingNotchVol = false;
            _lastVolEditUtc = DateTime.UtcNow;
            if (sender is UIElement el) el.ReleaseMouseCapture();
            e.Handled = true;
        }

        private void OnNotchVolWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Delta == 0) return;
            e.Handled = true;
            var output = PeekOutput;
            if (_devices == null || output == null) return;

            bool recentEdit = (DateTime.UtcNow - _lastVolEditUtc).TotalMilliseconds < 350.0 && _targetVolRatio >= 0.0;
            double cur = recentEdit
                ? _targetVolRatio
                : (output.IsMuted ? 0.0 : Math.Clamp(output.MasterVolume, 0f, 1f));
            double next = Math.Clamp(cur + (e.Delta > 0 ? 0.02 : -0.02), 0.0, 1.0);

            _targetVolRatio = next;
            _lastVolEditUtc = DateTime.UtcNow;
            ApplyNotchVolumeVisual(next, muted: false, animateMs: 85);

            QueueIslandMasterVolume(output.Id, (float)next, output.IsMuted && next > 0.001);
        }

        // ------------------------------------------------------------------ Inline Vertical Per-App Mixer + Chat-Mix

        private void OnSessionsUpdated()
        {
            if (_mode == Mode.Panel && _activeTab == NotchTab.CommandCenter && _appMixerOpen && _draggingTileKey == null)
                BuildMixerTab();
        }

        private void OnSessionVolumeUpdated(string groupKey, float volume, bool isMuted)
        {
            if (_mode != Mode.Panel || _activeTab != NotchTab.CommandCenter || !_appMixerOpen) return;
            if (string.Equals(_draggingTileKey, groupKey, StringComparison.OrdinalIgnoreCase)) return;
            if (_mixerTiles.TryGetValue(groupKey, out var tile))
            {
                tile.Volume = volume;
                tile.IsMuted = isMuted;
                tile.Fill.Background = isMuted ? Frozen("#FF8A8A8A") : _accentBrush;
                double trackW = tile.TrackHost.ActualWidth > 0 ? tile.TrackHost.ActualWidth : 300.0;
                double targetW = (isMuted ? 0 : Math.Clamp(volume, 0f, 1f)) * trackW;
                tile.Fill.BeginAnimation(WidthProperty, new DoubleAnimation(targetW, TimeSpan.FromMilliseconds(90)));
                tile.PercentFlash.Text = isMuted ? "MUTE" : $"{(int)Math.Round(Math.Clamp(volume, 0f, 1f) * 100)}%";
                tile.PercentFlash.Foreground = isMuted ? Red : (Brush)FindResource("IslandSubtext");
            }
        }

        private void BuildMixerTab()
        {
            ScheduleMinimalRefresh();
            MixerTilesPanel.Children.Clear();
            _mixerTiles.Clear();

            var sessions = _sessions?.GetActiveSessions() ?? Array.Empty<AudioSessionGroupInfo>();
            MixerEmptyText.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            MixerScroll.Visibility = sessions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

            foreach (var s in sessions)
            {
                MixerTilesPanel.Children.Add(CreateMixerTile(s));
            }
        }

        private Border CreateMixerTile(AudioSessionGroupInfo session)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(13),
                Background = Frozen("#16FFFFFF"),
                BorderBrush = Frozen("#24FFFFFF"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 6)
            };

            var stack = new StackPanel();

            // Row 0: App Icon (click to mute) + Full App Name + Full Output Route Pill
            var headerRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconSource = AppIconProvider.GetIcon(session.IconPath, session.PrimaryProcessId);
            UIElement iconChild = iconSource != null
                ? new Image { Source = iconSource, Width = 15, Height = 15, Stretch = Stretch.Uniform }
                : new SymbolIcon { Symbol = SymbolRegular.Speaker224, FontSize = 13, Foreground = (Brush)FindResource("IslandText") };

            var iconBtn = new Button
            {
                Style = (Style)FindResource("IslandButton"),
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 0, 8, 0),
                Padding = new Thickness(0),
                Background = session.IsMuted ? Frozen("#38FF453A") : Frozen("#22FFFFFF"),
                ToolTip = "Mute / Unmute App",
                Content = iconChild
            };
            Grid.SetColumn(iconBtn, 0);
            headerRow.Children.Add(iconBtn);

            var nameText = new TextBlock
            {
                Text = session.DisplayName,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("IslandText"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(nameText, 1);
            headerRow.Children.Add(nameText);

            string routeKey = !string.IsNullOrWhiteSpace(session.ProcessName) ? session.ProcessName : session.GroupKey;
            var renderDevices = _devices?.GetActiveDevices(EDataFlow.eRender) ?? Array.Empty<AudioDeviceInfo>();
            string? currentRouteId = _routing?.GetProcessRoute(routeKey) ?? _routing?.GetProcessRoute(session.GroupKey);
            var routedDev = currentRouteId != null
                ? renderDevices.FirstOrDefault(d => string.Equals(d.Id, currentRouteId, StringComparison.OrdinalIgnoreCase))
                : null;

            string routeText = routedDev == null
                ? "Default"
                : $"{(DeviceKinds.IsPersonalAudio(routedDev) ? "🎧" : "🔊")} {DeviceChangeDetector.NameOf(routedDev)}";
            string routeTooltip = routedDev == null
                ? "Output: System Default (click to route app)"
                : $"Routed to: {DeviceChangeDetector.NameOf(routedDev)} (click to cycle)";

            var routePill = new Button
            {
                Style = (Style)FindResource("NotchTabButton"),
                Content = new TextBlock
                {
                    Text = routeText,
                    FontSize = 9.5,
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 118
                },
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(0),
                Height = 20,
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = routedDev != null ? _accentBgMedium : Frozen("#1AFFFFFF"),
                BorderBrush = routedDev != null ? _accentBorder : Frozen("#24FFFFFF"),
                BorderThickness = new Thickness(1),
                Foreground = routedDev != null ? _accentBrush : (Brush)FindResource("IslandSubtext"),
                ToolTip = routeTooltip
            };
            routePill.Click += (_, e) =>
            {
                e.Handled = true;
                if (!EnsureProFeature(ProFeature.PerAppMixer)) return;
                CycleAppRoute(routeKey, session.GroupKey);
            };
            Grid.SetColumn(routePill, 2);
            headerRow.Children.Add(routePill);
            stack.Children.Add(headerRow);

            // Row 1: Horizontal Frosted Capsule Volume Slider + Live Peak Shimmer + Percentage
            var sliderRow = new Grid();
            sliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });

            var trackGrid = new Grid
            {
                Height = 16,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand
            };

            var trackBg = new Border
            {
                Height = 7,
                CornerRadius = new CornerRadius(3.5),
                Background = Frozen("#24FFFFFF"),
                VerticalAlignment = VerticalAlignment.Center,
                ClipToBounds = true
            };

            var fill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 0,
                CornerRadius = new CornerRadius(3.5),
                Background = session.IsMuted ? Frozen("#FF8A8A8A") : _accentBrush
            };

            var peakBar = new Border
            {
                Height = 2,
                Width = 0,
                CornerRadius = new CornerRadius(1),
                Background = Green,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                IsHitTestVisible = false
            };

            var trackInner = new Grid();
            trackInner.Children.Add(fill);
            trackInner.Children.Add(peakBar);
            trackBg.Child = trackInner;
            trackGrid.Children.Add(trackBg);
            Grid.SetColumn(trackGrid, 0);
            sliderRow.Children.Add(trackGrid);

            var pctText = new TextBlock
            {
                Text = session.IsMuted ? "MUTE" : $"{(int)Math.Round(Math.Clamp(session.Volume, 0f, 1f) * 100)}%",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = session.IsMuted ? Red : (Brush)FindResource("IslandSubtext"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };
            Grid.SetColumn(pctText, 1);
            sliderRow.Children.Add(pctText);
            stack.Children.Add(sliderRow);

            card.Child = stack;

            var refs = new MixerTileRefs
            {
                GroupKey = session.GroupKey,
                TrackHost = trackGrid,
                Fill = fill,
                PeakBar = peakBar,
                PercentFlash = pctText,
                IsMuted = session.IsMuted,
                Volume = session.Volume,
                PeakLevel = 0
            };
            _mixerTiles[session.GroupKey] = refs;

            trackGrid.SizeChanged += (_, _) =>
            {
                if (!string.Equals(_draggingTileKey, session.GroupKey, StringComparison.OrdinalIgnoreCase))
                {
                    fill.Width = (refs.IsMuted ? 0 : Math.Clamp(refs.Volume, 0f, 1f)) * trackGrid.ActualWidth;
                }
            };

            void ToggleAppMute()
            {
                if (!EnsureProFeature(ProFeature.PerAppMixer)) return;
                bool nextMute = !refs.IsMuted;
                refs.IsMuted = nextMute;
                fill.BeginAnimation(WidthProperty, null);
                fill.Background = nextMute ? Frozen("#FF8A8A8A") : _accentBrush;
                fill.Width = (nextMute ? 0 : Math.Clamp(refs.Volume, 0f, 1f)) * trackGrid.ActualWidth;
                iconBtn.Background = nextMute ? Frozen("#38FF453A") : Frozen("#22FFFFFF");
                pctText.Text = nextMute ? "MUTE" : $"{(int)Math.Round(Math.Clamp(refs.Volume, 0f, 1f) * 100)}%";
                pctText.Foreground = nextMute ? Red : (Brush)FindResource("IslandSubtext");
                _ = Task.Run(() => _sessions?.SetSessionMute(session.GroupKey, nextMute));
            }

            iconBtn.Click += (_, e) =>
            {
                e.Handled = true;
                ToggleAppMute();
            };

            void ApplyTileDrag(Point p)
            {
                double trackW = trackGrid.ActualWidth > 0 ? trackGrid.ActualWidth : 300.0;
                float vol = (float)Math.Clamp(p.X / trackW, 0.0, 1.0);
                refs.Volume = vol;
                refs.IsMuted = false;
                fill.BeginAnimation(WidthProperty, null);
                fill.Width = vol * trackW;
                fill.Background = _accentBrush;
                iconBtn.Background = Frozen("#22FFFFFF");
                pctText.Text = $"{(int)Math.Round(vol * 100)}%";
                pctText.Foreground = (Brush)FindResource("IslandText");

                _pendingSessionVolumes[session.GroupKey] = vol;
                if (!_sessionWriteTimer.IsEnabled) _sessionWriteTimer.Start();
            }

            trackGrid.MouseLeftButtonDown += (_, e) =>
            {
                if (!EnsureProFeature(ProFeature.PerAppMixer))
                {
                    e.Handled = true;
                    return;
                }
                _draggingTileKey = session.GroupKey;
                _tileDragStart = e.GetPosition(trackGrid);
                _tileDragged = true;
                trackGrid.CaptureMouse();
                ApplyTileDrag(_tileDragStart);
                e.Handled = true;
            };
            trackGrid.MouseMove += (_, e) =>
            {
                if (!string.Equals(_draggingTileKey, session.GroupKey, StringComparison.OrdinalIgnoreCase)) return;
                if (e.LeftButton != MouseButtonState.Pressed) return;
                ApplyTileDrag(e.GetPosition(trackGrid));
            };
            trackGrid.MouseLeftButtonUp += (_, e) =>
            {
                if (!string.Equals(_draggingTileKey, session.GroupKey, StringComparison.OrdinalIgnoreCase)) return;
                _draggingTileKey = null;
                trackGrid.ReleaseMouseCapture();
                _pendingSessionVolumes.Remove(session.GroupKey);
                pctText.Foreground = (Brush)FindResource("IslandSubtext");
                float finalVol = refs.Volume;
                _ = Task.Run(() => _sessions?.SetSessionVolume(session.GroupKey, finalVol, isTransient: false));
                e.Handled = true;
            };

            return card;
        }

        private void CycleAppRoute(string routeKey, string groupKey)
        {
            if (_routing == null || _devices == null) return;
            var outputs = _devices.GetActiveDevices(EDataFlow.eRender).ToList();
            if (outputs.Count == 0) return;

            string? curId = _routing.GetProcessRoute(routeKey) ?? _routing.GetProcessRoute(groupKey);
            int curIdx = curId == null
                ? -1
                : outputs.FindIndex(d => string.Equals(d.Id, curId, StringComparison.OrdinalIgnoreCase));

            int nextIdx = curIdx + 1;
            var routing = _routing;
            _ = Task.Run(() =>
            {
                try
                {
                    if (nextIdx < outputs.Count)
                    {
                        routing.RouteProcess(routeKey, outputs[nextIdx].Id);
                    }
                    else
                    {
                        routing.UnrouteProcess(routeKey);
                        if (!string.Equals(routeKey, groupKey, StringComparison.OrdinalIgnoreCase))
                        {
                            routing.UnrouteProcess(groupKey);
                        }
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
                Dispatcher.BeginInvoke(() =>
                {
                    if (_mode == Mode.Panel && _activeTab == NotchTab.CommandCenter && _appMixerOpen && _draggingTileKey == null)
                        BuildMixerTab();
                });
            });
        }

        private void FlushPendingSessionVolumes()
        {
            if (_pendingSessionVolumes.Count == 0)
            {
                _sessionWriteTimer.Stop();
                return;
            }
            var snapshot = _pendingSessionVolumes.ToList();
            _pendingSessionVolumes.Clear();
            _ = Task.Run(() =>
            {
                foreach (var (key, vol) in snapshot)
                {
                    _sessions?.SetSessionVolume(key, vol, isTransient: true);
                }
            });
        }

        private void UpdateChatMixUi()
        {
            if (_chatMix == null)
            {
                MixerChatMixPanel.Visibility = Visibility.Collapsed;
                return;
            }
            MixerChatMixPanel.Visibility = Visibility.Visible;
            if (_draggingChatMix) return;
            var st = _chatMix.CurrentState;
            int gamePct = (int)Math.Round(st.GameVolumeScale * 100f);
            int chatPct = (int)Math.Round(st.ChatVolumeScale * 100f);
            ChatMixLabel.Text = $"🎮 {gamePct}% · {chatPct}% 🎧";

            double w = ChatMixTrackHit.ActualWidth;
            if (w > 12)
            {
                double norm = Math.Clamp((st.Balance + 1.0) * 0.5, 0.0, 1.0);
                Canvas.SetLeft(ChatMixThumb, norm * (w - 12));
            }
        }

        private void QueueIslandChatMix(float balance)
        {
            lock (_islandChatMixLock)
            {
                _pendingIslandChatMix = balance;
                if (_islandChatMixWriterRunning) return;
                _islandChatMixWriterRunning = true;
            }
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    float? next;
                    lock (_islandChatMixLock)
                    {
                        next = _pendingIslandChatMix;
                        _pendingIslandChatMix = null;
                        if (!next.HasValue)
                        {
                            _islandChatMixWriterRunning = false;
                            return;
                        }
                    }
                    try
                    {
                        _chatMix?.SetBalance(next.Value);
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogSwallowed(ex);
                    }
                    await Task.Delay(15).ConfigureAwait(false);
                }
            });
        }

        private void ApplyChatMixPointer(MouseEventArgs e)
        {
            if (_chatMix == null || ChatMixTrackHit.ActualWidth <= 0) return;
            double w = ChatMixTrackHit.ActualWidth;
            double ratio = Math.Clamp(e.GetPosition(ChatMixTrackHit).X / w, 0.0, 1.0);
            float balance = (float)(ratio * 2.0 - 1.0);

            var (gameScale, chatScale) = ChatMixEngine.CalculateScales(balance);
            int gamePct = (int)Math.Round(gameScale * 100f);
            int chatPct = (int)Math.Round(chatScale * 100f);
            ChatMixLabel.Text = $"🎮 {gamePct}% · {chatPct}% 🎧";
            if (w > 12)
            {
                Canvas.SetLeft(ChatMixThumb, ratio * (w - 12));
            }

            QueueIslandChatMix(balance);
        }

        private void OnChatMixDown(object sender, MouseButtonEventArgs e)
        {
            if (!EnsureProFeature(ProFeature.ChatMix, Loc.Get("Pro_FeatureChatMix")))
            {
                e.Handled = true;
                return;
            }
            if (e.ClickCount == 2)
            {
                _chatMix?.Reset();
                e.Handled = true;
                return;
            }
            _draggingChatMix = true;
            ChatMixTrackHit.CaptureMouse();
            ApplyChatMixPointer(e);
            e.Handled = true;
        }

        private void OnChatMixMove(object sender, MouseEventArgs e)
        {
            if (_draggingChatMix && e.LeftButton == MouseButtonState.Pressed) ApplyChatMixPointer(e);
        }

        private void OnChatMixUp(object sender, MouseButtonEventArgs e)
        {
            if (!_draggingChatMix) return;
            _draggingChatMix = false;
            ChatMixTrackHit.ReleaseMouseCapture();
            e.Handled = true;
        }

        // ------------------------------------------------------------------ L/R Stereo Balance (Pro, 15ms coalesced)

        private void UpdateStereoBalanceUi()
        {
            if (_devices == null)
            {
                MixerStereoBalancePanel.Visibility = Visibility.Collapsed;
                return;
            }
            MixerStereoBalancePanel.Visibility = Visibility.Visible;
            StereoBalanceTitleText.Text = Loc.Get("Island_StereoBalance");
            if (_draggingStereoBalance) return;
            var output = PeekOutput;
            float balance = output != null ? _devices.GetStereoBalance(output.Id) : 0f;
            ApplyStereoBalanceVisuals(balance);
        }

        private void ApplyStereoBalanceVisuals(float balance)
        {
            float clamped = Math.Clamp(balance, -1f, 1f);
            if (Math.Abs(clamped) < 0.02f)
            {
                StereoBalanceLabel.Text = "C";
            }
            else if (clamped < 0f)
            {
                StereoBalanceLabel.Text = $"L {(int)Math.Round(-clamped * 100f)}%";
            }
            else
            {
                StereoBalanceLabel.Text = $"R {(int)Math.Round(clamped * 100f)}%";
            }

            double w = StereoBalanceTrackHit.ActualWidth;
            if (w > 12)
            {
                double norm = (clamped + 1.0) * 0.5;
                Canvas.SetLeft(StereoBalanceThumb, norm * (w - 12));

                double centerX = w * 0.5;
                double targetX = norm * w;
                Canvas.SetLeft(StereoBalanceFill, Math.Min(centerX, targetX));
                StereoBalanceFill.Width = Math.Abs(targetX - centerX);
                StereoBalanceFill.Background = _accentBrush;
            }
        }

        private void QueueIslandStereoBalance(string deviceId, float balance)
        {
            lock (_islandBalanceLock)
            {
                _pendingIslandBalance = (deviceId, balance);
                if (_islandBalanceWriterRunning) return;
                _islandBalanceWriterRunning = true;
            }
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    (string DeviceId, float Balance)? next;
                    lock (_islandBalanceLock)
                    {
                        next = _pendingIslandBalance;
                        _pendingIslandBalance = null;
                        if (!next.HasValue)
                        {
                            _islandBalanceWriterRunning = false;
                            return;
                        }
                    }
                    try
                    {
                        _devices?.SetStereoBalance(next.Value.DeviceId, next.Value.Balance);
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogSwallowed(ex);
                    }
                    await Task.Delay(15).ConfigureAwait(false);
                }
            });
        }

        private void ApplyStereoBalancePointer(MouseEventArgs e)
        {
            var output = PeekOutput;
            if (_devices == null || output == null || StereoBalanceTrackHit.ActualWidth <= 0) return;
            double ratio = Math.Clamp(e.GetPosition(StereoBalanceTrackHit).X / StereoBalanceTrackHit.ActualWidth, 0.0, 1.0);
            float balance = (float)(ratio * 2.0 - 1.0);
            if (Math.Abs(balance) < 0.04f) balance = 0f;
            ApplyStereoBalanceVisuals(balance);
            QueueIslandStereoBalance(output.Id, balance);
        }

        private void OnStereoBalanceDown(object sender, MouseButtonEventArgs e)
        {
            if (!EnsureProFeature(ProFeature.PerAppMixer, Loc.Get("Island_StereoBalance")))
            {
                e.Handled = true;
                return;
            }
            var output = PeekOutput;
            if (e.ClickCount == 2)
            {
                ApplyStereoBalanceVisuals(0f);
                if (output != null) QueueIslandStereoBalance(output.Id, 0f);
                e.Handled = true;
                return;
            }
            _draggingStereoBalance = true;
            StereoBalanceTrackHit.CaptureMouse();
            ApplyStereoBalancePointer(e);
            e.Handled = true;
        }

        private void OnStereoBalanceMove(object sender, MouseEventArgs e)
        {
            if (_draggingStereoBalance && e.LeftButton == MouseButtonState.Pressed) ApplyStereoBalancePointer(e);
        }

        private void OnStereoBalanceUp(object sender, MouseButtonEventArgs e)
        {
            if (!_draggingStereoBalance) return;
            _draggingStereoBalance = false;
            StereoBalanceTrackHit.ReleaseMouseCapture();
            e.Handled = true;
        }

        // ------------------------------------------------------------------ Panel 3: Connected Audio Devices (392px) + 1-Click Profiles

        private void BuildProfilesBar()
        {
            ProfilesChipsPanel.Children.Clear();
            DevicesProfilesProBadge.Visibility = Visibility.Collapsed;

            IReadOnlyList<AudioProfile> profiles = (_profiles?.Profiles is { Count: > 0 } managed)
                ? managed
                : (IReadOnlyList<AudioProfile>)(_settings.Profiles ?? []);

            if (profiles.Count == 0)
            {
                DevicesProfilesSection.Visibility = Visibility.Collapsed;
                return;
            }

            DevicesProfilesSection.Visibility = Visibility.Visible;
            string? activeId = _profiles?.ActiveProfile?.Id;

            foreach (var profile in profiles)
            {
                bool active = !string.IsNullOrWhiteSpace(activeId) &&
                              string.Equals(activeId, profile.Id, StringComparison.OrdinalIgnoreCase);

                SymbolRegular sym = profile.Icon switch
                {
                    "Headset" or "Headphones" => SymbolRegular.Headphones24,
                    "Speaker" or "Speakers" => SymbolRegular.Speaker224,
                    "Mic" or "Microphone" => SymbolRegular.Mic24,
                    "GameController" => SymbolRegular.Games24,
                    _ => SymbolRegular.Options24
                };

                var chipContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                if (active)
                {
                    chipContent.Children.Add(new Ellipse
                    {
                        Width = 5,
                        Height = 5,
                        Fill = _accentBrush,
                        Margin = new Thickness(0, 0, 5, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
                chipContent.Children.Add(new SymbolIcon
                {
                    Symbol = sym,
                    FontSize = 12,
                    Foreground = active ? Frozen("#FFFFFFFF") : (Brush)FindResource("IslandText"),
                    Margin = new Thickness(0, 0, 5, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                chipContent.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(profile.Name) ? "Profile" : profile.Name,
                    FontSize = 10.5,
                    FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold,
                    Foreground = active ? Frozen("#FFFFFFFF") : (Brush)FindResource("IslandText"),
                    VerticalAlignment = VerticalAlignment.Center
                });

                var chipBtn = new Button
                {
                    Style = (Style)FindResource("ProPillToggleButton"),
                    Content = chipContent,
                    Padding = new Thickness(9, 4, 9, 4),
                    Margin = new Thickness(0, 0, 5, 0),
                    Background = active ? IslandEdgeContour.CreateLiquidLensBrush(_accentColor) : Frozen("#1EFFFFFF"),
                    BorderBrush = active ? IslandEdgeContour.CreateLiquidLensBorderBrush(_accentColor) : Frozen("#34FFFFFF"),
                    ToolTip = $"Apply Audio Profile: {profile.Name}"
                };

                var capturedProfile = profile;
                chipBtn.Click += (_, e) =>
                {
                    e.Handled = true;
                    if (!EnsureProFeature(ProFeature.AutoSwitchProfiles)) return;
                    _ = ActivateProfileFromIslandAsync(capturedProfile);
                };

                ProfilesChipsPanel.Children.Add(chipBtn);
            }
        }

        private async Task ActivateProfileFromIslandAsync(AudioProfile profile)
        {
            if (_profiles == null) return;
            try
            {
                await _profiles.ActivateProfileAsync(profile.Id);
                await Dispatcher.InvokeAsync(() =>
                {
                    BuildProfilesBar();
                    BuildPanel();
                });
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void PersistAudioTabExpandedIfRemembered()
        {
            if (!_settings.DynamicIsland.RememberAudioTabExpanded) return;
            _settings.DynamicIsland.LastAudioTabExpanded = _audioTabState.IsExpanded;
            SettingsEdited?.Invoke();
        }

        private void ToggleAudioTabDetail()
        {
            if (!_audioTabState.TryToggle(DateTime.UtcNow)) return;
            if (!_settings.DynamicIsland.AudioTabDetailHintShown)
            {
                _settings.DynamicIsland.AudioTabDetailHintShown = true;
                SettingsEdited?.Invoke();
            }
            PersistAudioTabExpandedIfRemembered();

            if (SystemParameters.ClientAreaAnimation)
            {
                var dur = TimeSpan.FromMilliseconds(130);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                TabBtnDevicesScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, 1.0, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
                TabBtnDevicesScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, 1.0, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
                TabBtnDevicesScale.ScaleX = 1.0;
                TabBtnDevicesScale.ScaleY = 1.0;
            }

            ApplyAudioTabMode(animate: true);
            if (_mode == Mode.Panel)
            {
                Morph(CurrentPanelWidth(), PanelPixelHeight(), PanelRadius, PanelPanel);
            }
        }

        private void ApplyAudioTabMode(bool animate)
        {
            bool expanded = _audioTabState.IsExpanded;
            AudioCompactView.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
            AudioDetailView.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;

            TabAudioChevron.Text = expanded ? "⌃" : "⌄";
            TabAudioChevron.Visibility = _activeTab == NotchTab.Devices ? Visibility.Visible : Visibility.Collapsed;
            string detailLabel = Loc.Get(expanded ? "Island_AudioHideDetails" : "Island_AudioShowDetails");
            TabBtnDevices.ToolTip = detailLabel;
            System.Windows.Automation.AutomationProperties.SetName(TabBtnDevices, $"{Loc.Get("Island_TabAudio")} ({detailLabel})");

            if (!expanded)
            {
                StopDetailRowPeakMonitoring();
                BuildAudioCompactUi();
                if (animate)
                {
                    AnimateContentEnter(AudioCompactView, fromX: -6);
                }
            }
            else
            {
                BuildPanel();
                StartDetailRowPeakMonitoring();
                if (animate && SystemParameters.ClientAreaAnimation)
                {
                    int limit = Math.Min(8, _panelRows.Count);
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    for (int i = 0; i < limit; i++)
                    {
                        var row = _panelRows[i];
                        var tr = new TranslateTransform(0, 8);
                        row.RenderTransform = tr;
                        row.Opacity = 0;
                        var delay = TimeSpan.FromMilliseconds(i * 35);
                        var dur = TimeSpan.FromMilliseconds(160);
                        tr.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, dur) { BeginTime = delay, EasingFunction = ease, FillBehavior = FillBehavior.Stop });
                        row.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { BeginTime = delay, EasingFunction = ease, FillBehavior = FillBehavior.Stop });
                        tr.Y = 0;
                        row.Opacity = 1;
                    }
                }
            }

            UpdateMeterTimer();
        }

        private void StartDetailRowPeakMonitoring()
        {
            StopDetailRowPeakMonitoring();
            if (_devices == null || _isClosed || _displayPaused) return;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in _detailMeterBars)
            {
                if (!seen.Add(entry.DeviceId)) continue;
                try
                {
                    _devices.StartEndpointPeakMonitoring(entry.DeviceId);
                    _detailMonitoredDeviceIds.Add(entry.DeviceId);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }
        }

        private void StopDetailRowPeakMonitoring()
        {
            if (_detailMonitoredDeviceIds.Count == 0) return;
            foreach (var id in _detailMonitoredDeviceIds)
            {
                try { _devices?.StopEndpointPeakMonitoring(id); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
            _detailMonitoredDeviceIds.Clear();
            ResetDetailMeterBars();
        }

        private void BuildAudioCompactUi()
        {
            ScheduleMinimalRefresh();
            var output = PeekOutput;
            AudioCompactDeviceName.Text = ShortOutputName(output?.Name);
            AudioCompactDeviceName.ToolTip = output?.DisplayName ?? output?.Name ?? AudioCompactDeviceName.Text;
            AudioCompactMeterFill.Background = _accentBgSoft;
            UpdateNotchVolume();

            var mic = PeekInput;
            bool micMuted = mic?.IsMuted == true;
            AudioCompactMicIcon.Symbol = micMuted ? SymbolRegular.MicOff24 : SymbolRegular.Mic24;
            AudioCompactMicIcon.Foreground = micMuted ? Red : (Brush)FindResource("IslandText");
            AudioCompactMicText.Text = micMuted ? Loc.Get("Island_Muted") : (mic != null ? ShortOutputName(mic.Name) : "Mic");
            AudioCompactMicText.Foreground = micMuted ? Red : (Brush)FindResource("IslandText");
            AudioCompactMicBtn.Background = micMuted ? Frozen("#36FF453A") : Frozen("#1AFFFFFF");
            AudioCompactMicBtn.IsEnabled = mic != null;

            AudioCompactHintBorder.Visibility = !_settings.DynamicIsland.AudioTabDetailHintShown
                ? Visibility.Visible
                : Visibility.Collapsed;

            AudioCompactChipsPanel.Children.Clear();
            if (_devices == null) return;

            var d = _settings.Devices;
            string? inUseId = DefaultIdFor(EDataFlow.eRender);
            var outputs = _devices.GetActiveDevices(EDataFlow.eRender)
                .Where(x => !(x.IsHidden || d.HiddenDeviceIds.Contains(x.Id)))
                .OrderByDescending(x => string.Equals(x.Id, inUseId, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(x => d.FavoriteRenderDeviceIds.Contains(x.Id))
                .ThenBy(x => DeviceChangeDetector.NameOf(x), StringComparer.CurrentCultureIgnoreCase)
                .Take(4)
                .ToList();

            var disambig = DeviceNames.Disambiguate(outputs);
            var textBrush = (Brush)FindResource("IslandText");

            foreach (var dev in outputs)
            {
                bool active = string.Equals(dev.Id, inUseId, StringComparison.OrdinalIgnoreCase);
                SymbolRegular iconSym = DeviceKinds.IsPersonalAudio(dev) ? SymbolRegular.Headphones24 : SymbolRegular.Speaker224;
                string shortName = ShortOutputName(disambig.TryGetValue(dev.Id, out var dn) ? dn : DeviceChangeDetector.NameOf(dev));

                var chipStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                chipStack.Children.Add(new SymbolIcon
                {
                    Symbol = iconSym,
                    FontSize = 11.5,
                    Foreground = active ? Frozen("#FFFFFFFF") : textBrush,
                    Margin = new Thickness(0, 0, 5, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                chipStack.Children.Add(new TextBlock
                {
                    Text = shortName,
                    FontSize = 10.5,
                    FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = active ? Frozen("#FFFFFFFF") : textBrush,
                    MaxWidth = 108,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                });

                var chipBtn = new Button
                {
                    Style = (Style)FindResource("ProPillToggleButton"),
                    Height = 26,
                    Padding = new Thickness(9, 0, 9, 0),
                    Margin = new Thickness(0, 0, 5, 0),
                    Background = active ? IslandEdgeContour.CreateLiquidLensBrush(_accentColor) : Frozen("#14FFFFFF"),
                    BorderBrush = active ? IslandEdgeContour.CreateLiquidLensBorderBrush(_accentColor) : Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Content = chipStack,
                    ToolTip = dev.DisplayName ?? shortName
                };
                string targetId = dev.Id;
                chipBtn.Click += (_, ev) =>
                {
                    ev.Handled = true;
                    if (!string.Equals(targetId, DefaultIdFor(EDataFlow.eRender), StringComparison.OrdinalIgnoreCase))
                    {
                        UseDeviceRequested?.Invoke(targetId, EDataFlow.eRender);
                    }
                };
                AudioCompactChipsPanel.Children.Add(chipBtn);
            }
        }

        private void OnAudioCompactMicMuteClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            var mic = PeekInput;
            if (_devices == null || mic == null) return;
            bool nextMuted = !mic.IsMuted;
            string targetId = mic.Id;
            PulseControl(AudioCompactMicBtn);
            PlayUiCue(nextMuted ? ToggleCueKind.Off : ToggleCueKind.On);
            _ = Task.Run(() =>
            {
                try { _devices.SetMasterMute(targetId, nextMuted); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            });
            BuildAudioCompactUi();
        }

        private void OnAudioCollapseClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_audioTabState.Collapse())
            {
                PersistAudioTabExpandedIfRemembered();
                ApplyAudioTabMode(animate: true);
                if (_mode == Mode.Panel) Morph(CurrentPanelWidth(), PanelPixelHeight(), PanelRadius, PanelPanel);
            }
        }

        private void OnAudioHintClicked(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (!_settings.DynamicIsland.AudioTabDetailHintShown)
            {
                _settings.DynamicIsland.AudioTabDetailHintShown = true;
                SettingsEdited?.Invoke();
            }
            AudioCompactHintBorder.Visibility = Visibility.Collapsed;
            if (_mode == Mode.Panel) Morph(CurrentPanelWidth(), PanelPixelHeight(), PanelRadius, PanelPanel);
        }

        private void OnAudioOverflowMenuClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            var menu = new ContextMenu { PlacementTarget = sender as UIElement, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };

            var toggleExpandItem = new MenuItem
            {
                Header = Loc.Get(_audioTabState.IsExpanded ? "Island_AudioHideDetails" : "Island_AudioShowDetails")
            };
            toggleExpandItem.Click += (_, _) => ToggleAudioTabDetail();
            menu.Items.Add(toggleExpandItem);

            var showHiddenItem = new MenuItem
            {
                Header = Loc.Get(_showAllDevices ? "Island_HideHidden" : "Island_ShowAll"),
                IsCheckable = true,
                IsChecked = _showAllDevices
            };
            showHiddenItem.Click += (_, _) =>
            {
                _showAllDevices = !_showAllDevices;
                BuildPanel();
                if (!_audioTabState.IsExpanded && _audioTabState.TryToggle(DateTime.UtcNow))
                {
                    ApplyAudioTabMode(animate: true);
                }
                if (_mode == Mode.Panel) Morph(CurrentPanelWidth(), PanelPixelHeight(), PanelRadius, PanelPanel);
            };
            menu.Items.Add(showHiddenItem);

            menu.Items.Add(new Separator());

            var settingsItem = new MenuItem { Header = Loc.Get("Island_OpenSettings") };
            settingsItem.Click += (_, ev) => OnPanelSettingsClicked(sender, ev);
            menu.Items.Add(settingsItem);

            var winSoundItem = new MenuItem { Header = Loc.Get("Island_WindowsSound") };
            winSoundItem.Click += (_, ev) => OnPanelSoundClicked(sender, ev);
            menu.Items.Add(winSoundItem);

            menu.Closed += (_, _) => _menuOpen = false;
            _menuOpen = true;
            menu.IsOpen = true;
        }

        private void BuildPanel()
        {
            ScheduleMinimalRefresh();
            BuildProfilesBar();
            if (_devices == null) return;
            string? keepId = _panelIndex >= 0 && _panelIndex < _panelRows.Count ? (_panelRows[_panelIndex].Tag as PanelRow)?.Id : null;

            PanelList.Children.Clear();
            _panelRows.Clear();
            _detailMeterBars.Clear();
            AddGroup(Loc.Get("Island_Output"), EDataFlow.eRender);
            AddGroup(Loc.Get("Island_Input"), EDataFlow.eCapture);

            if (_panelRows.Count == 0)
                PanelList.Children.Add(new TextBlock { Text = Loc.Get("Island_NoDevice"), Foreground = (Brush)FindResource("IslandSubtext"), Margin = new Thickness(10, 12, 10, 12) });

            TxtPanelAll.Text = Loc.Get(_showAllDevices ? "Island_HideHidden" : "Island_ShowAll");
            _panelIndex = keepId == null ? -1 : _panelRows.FindIndex(r => (r.Tag as PanelRow)?.Id == keepId);
            if (_panelIndex < 0) _panelIndex = Math.Max(0, _panelRows.FindIndex(r => r.Tag is PanelRow { Flow: EDataFlow.eRender } && IsInUse((PanelRow)r.Tag)));
            Highlight();
            BuildAudioCompactUi();
            if (IsAudioDetailVisible) StartDetailRowPeakMonitoring();
        }

        private bool IsInUse(PanelRow row) => row.Id == DefaultIdFor(row.Flow);

        private string? DefaultIdFor(EDataFlow flow) => flow == EDataFlow.eRender
            ? _devices?.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id
            : (_devices?.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications) ?? _devices?.GetDefaultDevice(EDataFlow.eCapture, ERole.eMultimedia))?.Id;

        private void AddGroup(string title, EDataFlow flow)
        {
            var d = _settings.Devices;
            var favourites = flow == EDataFlow.eRender ? d.FavoriteRenderDeviceIds : d.FavoriteCaptureDeviceIds;
            var list = _devices!.GetActiveDevices(flow)
                .Where(x => _showAllDevices || !(x.IsHidden || d.HiddenDeviceIds.Contains(x.Id)))
                .OrderByDescending(x => favourites.Contains(x.Id))
                .ThenBy(x => DeviceChangeDetector.NameOf(x), StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            if (list.Count == 0) return;

            PanelList.Children.Add(new TextBlock
            {
                Text = title.ToUpperInvariant(), FontSize = 10, FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("IslandSubtext"), Margin = new Thickness(10, 8, 0, 4)
            });
            string? inUse = DefaultIdFor(flow);
            var names = DeviceNames.Disambiguate(list);
            foreach (var dev in list) PanelList.Children.Add(MakeRow(dev, flow, favourites.Contains(dev.Id), dev.Id == inUse, d.HiddenDeviceIds.Contains(dev.Id) || dev.IsHidden, names[dev.Id]));
        }

        private Border MakeRow(AudioDeviceInfo dev, EDataFlow flow, bool favourite, bool inUse, bool hidden, string name)
        {
            var info = new PanelRow(dev.Id, flow, name, hidden);
            var text = (Brush)FindResource("IslandText");
            var sub = (Brush)FindResource("IslandSubtext");

            bool isMuted = dev.IsMuted;
            float currentVol = Math.Clamp(dev.MasterVolume, 0f, 1f);
            bool isCapture = flow == EDataFlow.eCapture;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            SymbolRegular ResolveIcon(bool muted) => isCapture
                ? (muted ? SymbolRegular.MicOff24 : SymbolRegular.Mic24)
                : (muted ? SymbolRegular.SpeakerMute24 : (DeviceKinds.IsPersonalAudio(dev) ? SymbolRegular.Headphones24 : SymbolRegular.Speaker224));

            var icon = new SymbolIcon
            {
                Symbol = ResolveIcon(isMuted),
                FontSize = 14.5,
                Foreground = isMuted ? Red : (inUse ? _accentBrush : text),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var muteBtn = new Button
            {
                Style = (Style)FindResource("IslandButton"),
                Width = 28,
                Height = 28,
                Margin = new Thickness(0),
                Padding = new Thickness(0),
                Background = isMuted ? Frozen("#36FF453A") : (inUse ? _accentBgSoft : Frozen("#1CFFFFFF")),
                ToolTip = "Click to Mute / Unmute",
                Content = icon
            };
            var leadStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            leadStack.Children.Add(new Border
            {
                Width = 3,
                Height = 22,
                CornerRadius = new CornerRadius(1.5),
                Background = _accentBrush,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = inUse ? Visibility.Visible : Visibility.Collapsed
            });
            leadStack.Children.Add(muteBtn);
            grid.Children.Add(leadStack);

            // Col 1: Device Name + Interactive Clickable/Draggable Per-Device Volume Slider
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            names.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 12,
                FontWeight = inUse ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = text,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Opacity = hidden ? 0.55 : 1.0
            });

            var miniSliderHit = new Grid
            {
                Height = 16,
                Margin = new Thickness(0, 2, 0, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = "Drag or scroll to adjust volume"
            };
            var miniTrack = new Border
            {
                Height = 5,
                CornerRadius = new CornerRadius(2.5),
                Background = Frozen("#26FFFFFF"),
                VerticalAlignment = VerticalAlignment.Center,
                ClipToBounds = true,
                IsHitTestVisible = false
            };
            var rowMeterFill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 0,
                CornerRadius = new CornerRadius(2.5),
                Background = _accentBgSoft,
                IsHitTestVisible = false
            };
            var miniFill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 0,
                CornerRadius = new CornerRadius(2.5),
                Background = isMuted ? Frozen("#FF8A8A8A") : (inUse ? _accentBrush : Frozen("#99FFFFFF"))
            };
            var miniTrackLayers = new Grid();
            miniTrackLayers.Children.Add(rowMeterFill);
            miniTrackLayers.Children.Add(miniFill);
            miniTrack.Child = miniTrackLayers;
            _detailMeterBars.Add(new DetailMeterEntry(dev.Id, rowMeterFill, miniSliderHit));

            var miniThumb = new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(5),
                Background = Frozen("#FFFFFFFF"),
                BorderBrush = Frozen("#55000000"),
                BorderThickness = new Thickness(0.6),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Opacity = inUse ? 0.95 : 0.72
            };
            var miniThumbX = new TranslateTransform(0, 0);
            miniThumb.RenderTransform = miniThumbX;

            miniSliderHit.Children.Add(miniTrack);
            miniSliderHit.Children.Add(miniThumb);

            void UpdateMiniSliderGeometry()
            {
                double trackW = miniSliderHit.ActualWidth;
                if (trackW <= 0) return;
                double ratio = isMuted ? 0.0 : Math.Clamp(currentVol, 0f, 1f);
                double fillW = ratio * trackW;
                miniFill.Width = fillW;
                miniThumbX.X = Math.Clamp(fillW - 5.0, 0.0, Math.Max(0.0, trackW - 10.0));
            }
            miniSliderHit.SizeChanged += (_, _) => UpdateMiniSliderGeometry();

            names.Children.Add(miniSliderHit);
            Grid.SetColumn(names, 1);
            grid.Children.Add(names);

            // Col 2: Volume % Pill + Optional Battery Badge
            var badgesPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 2, 0)
            };

            var volText = new TextBlock
            {
                Text = isMuted ? "MUTE" : $"{(int)Math.Round(currentVol * 100f)}%",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = isMuted ? Red : (inUse ? text : sub),
                VerticalAlignment = VerticalAlignment.Center
            };
            var volBadge = new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = isMuted ? Frozen("#28FF453A") : Frozen("#1AFFFFFF"),
                Padding = new Thickness(6, 2, 6, 2),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Scroll mouse wheel to adjust volume (±2%)",
                Child = volText
            };
            badgesPanel.Children.Add(volBadge);

            if (dev.BatteryLevelPercent.HasValue)
            {
                int pct = dev.BatteryLevelPercent.Value;
                var batBrush = pct < 20 ? Red : Green;
                var batBadge = new Border
                {
                    CornerRadius = new CornerRadius(7),
                    Background = Frozen("#20FFFFFF"),
                    Padding = new Thickness(5, 2, 5, 2),
                    Margin = new Thickness(4, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children =
                        {
                            new SymbolIcon { Symbol = SymbolRegular.Battery524, FontSize = 11, Foreground = batBrush, Margin = new Thickness(0, 0, 2, 0) },
                            new TextBlock { Text = $"{pct}%", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = batBrush }
                        }
                    }
                };
                badgesPanel.Children.Add(batBadge);
            }
            Grid.SetColumn(badgesPanel, 2);
            grid.Children.Add(badgesPanel);

            void RefreshRowVolVisuals()
            {
                icon.Symbol = ResolveIcon(isMuted);
                icon.Foreground = isMuted ? Red : (inUse ? _accentBrush : text);
                muteBtn.Background = isMuted ? Frozen("#36FF453A") : (inUse ? _accentBgSoft : Frozen("#1CFFFFFF"));
                miniFill.Background = isMuted ? Frozen("#FF8A8A8A") : (inUse ? _accentBrush : Frozen("#99FFFFFF"));
                UpdateMiniSliderGeometry();
                volText.Text = isMuted ? "MUTE" : $"{(int)Math.Round(currentVol * 100f)}%";
                volText.Foreground = isMuted ? Red : (inUse ? text : sub);
                volBadge.Background = isMuted ? Frozen("#28FF453A") : Frozen("#1AFFFFFF");
            }

            bool draggingThisRow = false;
            void ApplyRowSliderPointer(MouseEventArgs e)
            {
                if (_devices == null || miniSliderHit.ActualWidth <= 0) return;
                double ratio = Math.Clamp(e.GetPosition(miniSliderHit).X / miniSliderHit.ActualWidth, 0.0, 1.0);
                currentVol = (float)ratio;
                bool unmute = isMuted && currentVol > 0.001f;
                if (unmute) isMuted = false;
                RefreshRowVolVisuals();
                QueueIslandMasterVolume(dev.Id, currentVol, unmute);
            }

            miniSliderHit.MouseLeftButtonDown += (_, e) =>
            {
                draggingThisRow = true;
                _draggingRowVolume = true;
                miniThumb.Opacity = 1.0;
                miniSliderHit.CaptureMouse();
                ApplyRowSliderPointer(e);
                e.Handled = true;
            };
            miniSliderHit.MouseMove += (_, e) =>
            {
                if (draggingThisRow && e.LeftButton == MouseButtonState.Pressed)
                {
                    ApplyRowSliderPointer(e);
                    e.Handled = true;
                }
            };
            miniSliderHit.MouseLeftButtonUp += (_, e) =>
            {
                if (!draggingThisRow) return;
                draggingThisRow = false;
                _draggingRowVolume = false;
                miniThumb.Opacity = inUse ? 0.95 : 0.72;
                miniSliderHit.ReleaseMouseCapture();
                e.Handled = true;
            };

            muteBtn.Click += (_, e) =>
            {
                e.Handled = true;
                if (_devices == null) return;
                isMuted = !isMuted;
                RefreshRowVolVisuals();
                PulseControl(muteBtn);
                PlayUiCue(isMuted ? ToggleCueKind.Off : ToggleCueKind.On);
                string targetId = dev.Id;
                bool targetMute = isMuted;
                _ = Task.Run(() =>
                {
                    try { _devices.SetMasterMute(targetId, targetMute); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                });
            };

            var star = new Button
            {
                Style = (Style)FindResource("IslandButton"), Width = 26, Height = 26, Margin = new Thickness(2, 0, 1, 0), ToolTip = Loc.Get("Island_FavoriteTooltip"),
                Content = new TextBlock { Text = favourite ? "" : "", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 13.5,
                    Foreground = favourite ? Orange : text, Opacity = favourite ? 1 : 0.55 }
            };
            star.Click += (_, e) => { e.Handled = true; ToggleFavourite(dev.Id, flow); };
            Grid.SetColumn(star, 3);
            grid.Children.Add(star);

            var tick = new SymbolIcon
            {
                Symbol = SymbolRegular.Checkmark24, FontSize = 15, Foreground = _accentBrush, Width = 20,
                VerticalAlignment = VerticalAlignment.Center, Visibility = inUse ? Visibility.Visible : Visibility.Hidden
            };
            Grid.SetColumn(tick, 4);
            grid.Children.Add(tick);

            string baseTooltip = string.IsNullOrWhiteSpace(dev.InterfaceName)
                ? name
                : $"{name}\n{dev.InterfaceName}";

            var row = new Border
            {
                Child = grid, Tag = info, CornerRadius = new CornerRadius(11), Padding = new Thickness(6, 5, 6, 5), Margin = new Thickness(0, 1.5, 0, 1.5),
                Background = inUse ? IslandEdgeContour.CreateLiquidLensBrush(_accentColor) : Frozen("#09FFFFFF"),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = baseTooltip
            };
            bool formatFetched = false;
            row.MouseEnter += (_, _) =>
            {
                _panelIndex = _panelRows.IndexOf(row);
                Highlight();
                if (!formatFetched && _devices != null)
                {
                    formatFetched = true;
                    string devId = dev.Id;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var fmt = await _devices.GetDeviceFormatAsync(devId).ConfigureAwait(false);
                            if (fmt != null && !_isClosed)
                            {
                                Dispatcher.BeginInvoke(() =>
                                {
                                    if (!_isClosed)
                                    {
                                        row.ToolTip = $"{baseTooltip}\n{fmt.DisplayLabel}";
                                    }
                                });
                            }
                        }
                        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    });
                }
            };
            row.PreviewMouseWheel += (_, e) =>
            {
                if (_devices == null || e.Delta == 0) return;
                float step = e.Delta > 0 ? 0.02f : -0.02f;
                currentVol = Math.Clamp(currentVol + step, 0f, 1f);
                bool unmute = isMuted && e.Delta > 0;
                if (unmute) isMuted = false;
                RefreshRowVolVisuals();
                string targetId = dev.Id;
                float targetVol = currentVol;
                _ = Task.Run(() =>
                {
                    try
                    {
                        if (unmute) _devices.SetMasterMute(targetId, false);
                        _devices.SetMasterVolume(targetId, targetVol);
                    }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                });
                e.Handled = true;
            };
            row.MouseLeftButtonUp += (_, e) => { if (!e.Handled && _renameBox == null) ChooseRow(info); };
            row.ContextMenu = MakeMenu(info);
            _panelRows.Add(row);
            return row;
        }

        private void Highlight()
        {
            for (int i = 0; i < _panelRows.Count; i++)
            {
                var info = (PanelRow)_panelRows[i].Tag;
                bool selected = i == _panelIndex;
                bool inUse = IsInUse(info);
                if (inUse)
                {
                    _panelRows[i].Background = IslandEdgeContour.CreateLiquidLensBrush(_accentColor);
                }
                else if (selected)
                {
                    _panelRows[i].Background = Frozen("#1EFFFFFF");
                }
                else
                {
                    _panelRows[i].Background = Frozen("#09FFFFFF");
                }
                if (selected) _panelRows[i].BringIntoView();
            }
        }

        private void ChooseRow(PanelRow row)
        {
            if (!IsInUse(row)) UseDeviceRequested?.Invoke(row.Id, row.Flow);
            CloseDevicePanel();
        }

        private void ToggleFavourite(string id, EDataFlow flow)
        {
            var d = _settings.Devices;
            var list = flow == EDataFlow.eRender ? d.FavoriteRenderDeviceIds : d.FavoriteCaptureDeviceIds;
            if (!list.Remove(id)) list.Add(id);
            SettingsEdited?.Invoke();
            BuildPanel();
        }

        private ContextMenu MakeMenu(PanelRow row)
        {
            var menu = new ContextMenu();
            menu.Opened += (_, _) => _menuOpen = true;
            menu.Closed += (_, _) => { _menuOpen = false; };

            var comms = new MenuItem { Header = Loc.Get("Island_MenuComms") };
            comms.Click += (_, _) =>
            {
                if (_devices == null) return;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (row.Flow == EDataFlow.eRender)
                            await DeviceSwitch.SetOutputAsync(_devices, row.Id, linkCommunications: true).ConfigureAwait(false);
                        else
                            await DeviceSwitch.SetInputAsync(_devices, row.Id).ConfigureAwait(false);
                    }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                });
            };
            menu.Items.Add(comms);

            var rename = new MenuItem { Header = Loc.Get("Island_MenuRename") };
            rename.Click += (_, _) => BeginRename(row);
            menu.Items.Add(rename);

            var hide = new MenuItem { Header = Loc.Get(row.IsHidden ? "Island_MenuShow" : "Island_MenuHide") };
            hide.Click += (_, _) => { _devices?.SetDeviceHidden(row.Id, !row.IsHidden); BuildPanel(); Morph(CurrentPanelWidth(), PanelPixelHeight(), PanelRadius, PanelPanel); };
            menu.Items.Add(hide);
            return menu;
        }

        private void BeginRename(PanelRow row)
        {
            var border = _panelRows.FirstOrDefault(b => (b.Tag as PanelRow)?.Id == row.Id);
            if (border?.Child is not Grid grid || grid.Children.OfType<StackPanel>().FirstOrDefault() is not StackPanel names) return;

            var box = new System.Windows.Controls.TextBox { Text = row.Name, FontSize = 13, MinWidth = 120, Padding = new Thickness(4, 2, 4, 2), VerticalAlignment = VerticalAlignment.Center };
            _renameBox = box;
            Grid.SetColumn(box, 1);
            names.Visibility = Visibility.Collapsed;
            grid.Children.Add(box);

            void Finish(bool commit)
            {
                if (_renameBox != box) return;
                _renameBox = null;
                if (commit) _devices?.SetDeviceAlias(row.Id, string.IsNullOrWhiteSpace(box.Text) || box.Text.Trim() == row.Name ? null : box.Text.Trim());
                BuildPanel();
                PanelPanel.Focus();
            }
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { Finish(true); e.Handled = true; }
                else if (e.Key == Key.Escape) { Finish(false); e.Handled = true; }
            };
            box.LostKeyboardFocus += (_, _) => Finish(true);
            Activate();
            box.Focus();
            box.SelectAll();
        }

        private void OnPanelKeyDown(object sender, KeyEventArgs e)
        {
            if (_mode != Mode.Panel || _renameBox != null || _isEditingTimer) return;
            switch (e.Key)
            {
                case Key.Escape:
                    if (_activeTab == NotchTab.Devices && _audioTabState.Collapse())
                    {
                        PersistAudioTabExpandedIfRemembered();
                        ApplyAudioTabMode(animate: true);
                        Morph(CurrentPanelWidth(), PanelPixelHeight(), PanelRadius, PanelPanel);
                        e.Handled = true;
                        break;
                    }
                    CloseDevicePanel();
                    e.Handled = true;
                    break;
                case Key.Left: CycleToolPanel(-1); e.Handled = true; break;
                case Key.Right: CycleToolPanel(1); e.Handled = true; break;
                case Key.Down when _activeTab == NotchTab.Devices && _panelRows.Count > 0:
                    _panelIndex = (_panelIndex + 1) % _panelRows.Count; Highlight(); e.Handled = true; break;
                case Key.Up when _activeTab == NotchTab.Devices && _panelRows.Count > 0:
                    _panelIndex = (_panelIndex - 1 + _panelRows.Count) % _panelRows.Count; Highlight(); e.Handled = true; break;
                case Key.Enter when _activeTab == NotchTab.Devices && _panelIndex >= 0 && _panelIndex < _panelRows.Count:
                    ChooseRow((PanelRow)_panelRows[_panelIndex].Tag); e.Handled = true; break;
            }
        }

        private void OnPanelAllClicked(object sender, RoutedEventArgs e)
        {
            _showAllDevices = !_showAllDevices;
            BuildPanel();
            Morph(CurrentPanelWidth(), PanelPixelHeight(), PanelRadius, PanelPanel);
        }

        private void OnPanelSettingsClicked(object sender, RoutedEventArgs e)
        {
            CloseDevicePanel();
            OpenSettingsRequested?.Invoke();
        }

        private void OnPanelSoundClicked(object sender, RoutedEventArgs e)
        {
            CloseDevicePanel();
            BloomSystemService.OpenUri("ms-settings:sound");
        }
    }
}
