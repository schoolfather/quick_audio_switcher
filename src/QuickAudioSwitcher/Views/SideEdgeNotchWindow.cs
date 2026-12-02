using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Localization;
using QuickAudioSwitcher.Services;
using Path = System.Windows.Shapes.Path;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace QuickAudioSwitcher.Views
{
    /// <summary>
    /// Standalone PRO Desktop Surface: Vertical Bloom Edge Notch docked to the left or right screen edge.
    /// Rests as a sleek 10px edge handle, expands via 60-120 FPS spring physics to a 58x220 master volume bar,
    /// and opens a +192px side drawer with vertical per-app mixer columns and Chat-Mix balance slider.
    /// </summary>
    public sealed class SideEdgeNotchWindow : Window
    {
        private const double WindowCanvasWidth = 280;
        private const double WindowCanvasHeight = 304;

        private const double RestW = 10;
        private const double RestH = 76;
        private const double RestR = 5;

        private const double ExpandedW = 58;
        private const double ExpandedH = 256;
        private const double ExpandedR = 20;

        private const double MixerDrawerW = 192;
        private const double MixerTotalW = ExpandedW + MixerDrawerW;
        private const double MixerR = 22;

        private const double MasterTrackHeight = 108;
        private const double SessionTrackHeight = 96;

        private static readonly Brush ObsidianFill = IslandEdgeContour.CreateSmokedGlassFillBrush(Color.FromRgb(0x4C, 0xC2, 0xFF));
        private static readonly Brush ShadowStroke = Frozen("#35000000");
        private static readonly Brush TextBrush = Frozen("#F2FFFFFF");
        private static readonly Brush SubtextBrush = Frozen("#8CFFFFFF");
        private static readonly Brush TrackBg = Frozen("#24FFFFFF");
        private static readonly Brush SurfaceBg = Frozen("#16FFFFFF");
        private static readonly Brush SurfaceHoverBg = Frozen("#2AFFFFFF");
        private static readonly Brush AccentRed = Frozen("#FFFF453A");
        private static readonly Brush AccentMuted = Frozen("#FF7A7A82");
        private static readonly Brush HandleDotBrush = Frozen("#66FFFFFF");
        private static readonly Brush DividerBrush = Frozen("#1FFFFFFF");

        private Brush _accentBrush = IslandThemeEngine.CreateFrozenBrush(Color.FromRgb(0x4C, 0xC2, 0xFF));
        private Brush _accentTintBrush = IslandThemeEngine.CreateFrozenBrush(Color.FromArgb(0x33, 0x4C, 0xC2, 0xFF));

        private sealed class SessionColumnRefs
        {
            public required string GroupKey;
            public required Border Track;
            public required Border Fill;
            public required TextBlock PercentText;
            public required SymbolIcon MuteIcon;
            public bool IsMuted;
            public float Volume;
        }

        private readonly AppSettings _settings;
        private readonly IAudioDeviceService _devices;
        private readonly IAudioSessionService? _sessions;
        private readonly IChatMixEngine? _chatMix;

        private readonly Grid _rootGrid;
        private readonly Grid _pillHost;
        private readonly Path _shadowPath;
        private readonly Path _fillPath;
        private readonly Path _rimPath;
        private readonly Border _contentClip;
        private readonly Border _restHandleView;
        private readonly Grid _expandedView;
        private readonly ColumnDefinition _colLeft;
        private readonly ColumnDefinition _colRight;
        private readonly Grid _masterColumn;
        private readonly Border _mixerDrawer;

        private readonly Button _muteBtn;
        private readonly SymbolIcon _muteIcon;
        private readonly Grid _masterTrackHit;
        private readonly Border _masterFill;
        private readonly TextBlock _masterPercentText;
        private readonly SymbolIcon _sideMicIcon;
        private readonly SymbolIcon _sideSwapIcon;
        private readonly Button _mixerToggleBtn;
        private readonly SymbolIcon _mixerToggleIcon;

        private readonly StackPanel _sessionsStack;
        private readonly TextBlock _sessionsEmptyText;
        private readonly Border _chatMixPanel;
        private readonly TextBlock _chatMixLabel;
        private readonly Grid _chatMixTrackHit;
        private readonly Border _chatMixThumb;

        private readonly Dictionary<string, SessionColumnRefs> _sessionRefs = new(StringComparer.OrdinalIgnoreCase);

        private readonly DispatcherTimer _leaveTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
        private readonly DispatcherTimer _popTimer = new() { Interval = TimeSpan.FromSeconds(2) };
        private readonly DispatcherTimer _refreshDebounce = new() { Interval = TimeSpan.FromMilliseconds(80) };

        private bool _isExpanded;
        private bool _mixerOpen;
        private bool _isLeftEdge = true;
        private bool _draggingMaster;
        private bool _draggingChatMix;
        private string? _draggingSessionKey;

        // Spring physics state (CompositionTarget.Rendering)
        private double _springW = RestW;
        private double _springH = RestH;
        private double _springR = RestR;
        private double _velW;
        private double _velH;
        private double _velR;
        private double _targetW = RestW;
        private double _targetH = RestH;
        private double _targetR = RestR;
        private bool _springRunning;
        private long _lastSpringTicks;

        // Coalesced 15ms background COM writes
        private readonly object _masterVolLock = new();
        private (string DeviceId, float Level, bool Unmute)? _pendingMasterVol;
        private bool _masterVolWriterRunning;

        private readonly object _sessionVolLock = new();
        private readonly Dictionary<string, float> _pendingSessionVols = new(StringComparer.OrdinalIgnoreCase);
        private bool _sessionVolWriterRunning;

        private readonly object _chatMixLock = new();
        private float? _pendingChatMix;
        private bool _chatMixWriterRunning;

        public SideEdgeNotchWindow(
            AppSettings settings,
            IAudioDeviceService devices,
            IAudioSessionService? sessions = null,
            IChatMixEngine? chatMix = null)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _devices = devices ?? throw new ArgumentNullException(nameof(devices));
            _sessions = sessions;
            _chatMix = chatMix;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            UseLayoutRounding = true;
            ResizeMode = ResizeMode.NoResize;
            Width = WindowCanvasWidth;
            Height = WindowCanvasHeight;

            _isLeftEdge = IsLeftEdgeSetting();

            _rootGrid = new Grid
            {
                Background = Brushes.Transparent,
                ClipToBounds = false
            };

            _pillHost = new Grid
            {
                Width = RestW,
                Height = RestH,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = _isLeftEdge ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                Background = Brushes.Transparent,
                ClipToBounds = false
            };

            var flareMargin = new Thickness(0, -IslandEdgeContour.FlareWidth, 0, -IslandEdgeContour.FlareWidth);

            _shadowPath = new Path
            {
                Fill = Brushes.Transparent,
                Stroke = ShadowStroke,
                StrokeThickness = 5,
                Margin = flareMargin,
                IsHitTestVisible = false,
                RenderTransform = new TranslateTransform(_isLeftEdge ? 2 : -2, 2)
            };

            _fillPath = new Path
            {
                Fill = ObsidianFill,
                Margin = flareMargin
            };

            _rimPath = new Path
            {
                Fill = Brushes.Transparent,
                Stroke = IslandEdgeContour.CreateHorizontalRimBrush(_isLeftEdge),
                StrokeThickness = 1.0,
                Margin = flareMargin,
                IsHitTestVisible = false
            };

            _pillHost.Children.Add(_shadowPath);
            _pillHost.Children.Add(_fillPath);
            _pillHost.Children.Add(_rimPath);

            // Content container clipped cleanly inside the notch body
            _contentClip = new Border
            {
                CornerRadius = new CornerRadius(RestR),
                ClipToBounds = true,
                Background = Brushes.Transparent
            };

            var innerGrid = new Grid();

            // 1. Sleek 10px resting handle
            _restHandleView = new Border
            {
                Background = Brushes.Transparent,
                Child = new Border
                {
                    Width = 3,
                    Height = 32,
                    CornerRadius = new CornerRadius(1.5),
                    Background = HandleDotBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            // 2. Expanded content (58x220 master strip + optional 192px mixer drawer)
            _expandedView = new Grid
            {
                Visibility = Visibility.Collapsed
            };
            _colLeft = new ColumnDefinition();
            _colRight = new ColumnDefinition();
            _expandedView.ColumnDefinitions.Add(_colLeft);
            _expandedView.ColumnDefinitions.Add(_colRight);

            // --- Master Volume Column (58x256) ---
            _masterColumn = new Grid
            {
                Width = ExpandedW,
                Height = ExpandedH
            };
            _masterColumn.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
            _masterColumn.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _masterColumn.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
            _masterColumn.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) }); // Mic Mute + Quick Output Swap
            _masterColumn.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) }); // Mixer toggle

            _muteIcon = new SymbolIcon
            {
                Symbol = SymbolRegular.Speaker224,
                FontSize = 15,
                Foreground = TextBrush
            };
            _muteBtn = CreateFlatIconButton(_muteIcon, 30, 30, Loc.Get("SideNotch_MuteTooltip"));
            _muteBtn.Click += (_, e) =>
            {
                e.Handled = true;
                var output = DefaultOutput;
                if (output == null) return;
                _devices.SetMasterMute(output.Id, !output.IsMuted);
                UpdateMasterUi();
            };
            Grid.SetRow(_muteBtn, 0);
            _masterColumn.Children.Add(_muteBtn);

            // Vertical Master Volume Bar
            _masterTrackHit = new Grid
            {
                Width = 32,
                Height = MasterTrackHeight,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var masterTrack = new Border
            {
                Width = 22,
                Height = MasterTrackHeight,
                CornerRadius = new CornerRadius(11),
                Background = TrackBg,
                ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            _masterFill = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                Height = MasterTrackHeight * 0.5,
                CornerRadius = new CornerRadius(11),
                Background = _accentBrush
            };
            masterTrack.Child = _masterFill;
            _masterTrackHit.Children.Add(masterTrack);
            _masterTrackHit.MouseLeftButtonDown += OnMasterTrackDown;
            _masterTrackHit.MouseMove += OnMasterTrackMove;
            _masterTrackHit.MouseLeftButtonUp += OnMasterTrackUp;
            _masterTrackHit.MouseWheel += OnMasterWheel;
            Grid.SetRow(_masterTrackHit, 1);
            _masterColumn.Children.Add(_masterTrackHit);

            _masterPercentText = new TextBlock
            {
                Text = "50%",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetRow(_masterPercentText, 2);
            _masterColumn.Children.Add(_masterPercentText);

            // Compact Quick Action Row: 1-Click Mic Mute + Quick Output Swap
            var quickRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _sideMicIcon = new SymbolIcon
            {
                Symbol = SymbolRegular.Mic24,
                FontSize = 12.5,
                Foreground = TextBrush
            };
            var sideMicBtn = CreateFlatIconButton(_sideMicIcon, 24, 24, Loc.Get("SideNotch_MicMuteTooltip"));
            sideMicBtn.Click += (_, e) =>
            {
                e.Handled = true;
                try { _devices.ToggleDefaultMicMute(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                UpdateMasterUi();
            };

            _sideSwapIcon = new SymbolIcon
            {
                Symbol = SymbolRegular.ArrowSwap24,
                FontSize = 12.5,
                Foreground = _accentBrush
            };
            var sideSwapBtn = CreateFlatIconButton(_sideSwapIcon, 24, 24, Loc.Get("SideNotch_QuickSwapTooltip"));
            sideSwapBtn.Margin = new Thickness(2, 0, 0, 0);
            sideSwapBtn.Click += (_, e) =>
            {
                e.Handled = true;
                QuickSwitchSideOutput();
                UpdateMasterUi();
            };
            quickRow.Children.Add(sideMicBtn);
            quickRow.Children.Add(sideSwapBtn);
            Grid.SetRow(quickRow, 3);
            _masterColumn.Children.Add(quickRow);

            _mixerToggleIcon = new SymbolIcon
            {
                Symbol = SymbolRegular.Options24,
                FontSize = 14,
                Foreground = TextBrush
            };
            _mixerToggleBtn = CreateFlatIconButton(_mixerToggleIcon, 34, 26, Loc.Get("SideNotch_MixerToggleTooltip"));
            _mixerToggleBtn.Click += (_, e) =>
            {
                e.Handled = true;
                ToggleMixerDrawer();
            };
            Grid.SetRow(_mixerToggleBtn, 4);
            _masterColumn.Children.Add(_mixerToggleBtn);

            // Scroll anywhere on the edge handle or expanded column to adjust Master Volume smoothly (±2%)
            _pillHost.MouseWheel += OnMasterWheel;

            // --- Side Mixer Drawer (+192px) ---
            _mixerDrawer = new Border
            {
                Width = MixerDrawerW,
                Height = ExpandedH,
                Visibility = Visibility.Collapsed,
                Padding = new Thickness(8, 10, 8, 10),
                BorderBrush = DividerBrush
            };

            var drawerGrid = new Grid();
            drawerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            drawerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            drawerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var drawerHeader = new TextBlock
            {
                Text = Loc.Get("SideNotch_MixerHeader"),
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = SubtextBrush,
                Margin = new Thickness(2, 0, 2, 6)
            };
            Grid.SetRow(drawerHeader, 0);
            drawerGrid.Children.Add(drawerHeader);

            var sessionsContainer = new Grid();
            _sessionsStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            var sessionsScroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _sessionsStack
            };
            sessionsScroll.PreviewMouseWheel += (_, e) =>
            {
                if (e.Delta == 0) return;
                sessionsScroll.ScrollToHorizontalOffset(sessionsScroll.HorizontalOffset - e.Delta * 0.45);
                e.Handled = true;
            };
            _sessionsEmptyText = new TextBlock
            {
                Text = Loc.Get("SideNotch_NoActiveApps"),
                FontSize = 10.5,
                Foreground = SubtextBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            sessionsContainer.Children.Add(sessionsScroll);
            sessionsContainer.Children.Add(_sessionsEmptyText);
            Grid.SetRow(sessionsContainer, 1);
            drawerGrid.Children.Add(sessionsContainer);

            // Chat-Mix Slider
            _chatMixPanel = new Border
            {
                Margin = new Thickness(0, 6, 0, 0),
                Padding = new Thickness(6, 5, 6, 6),
                CornerRadius = new CornerRadius(10),
                Background = SurfaceBg,
                Visibility = _chatMix != null ? Visibility.Visible : Visibility.Collapsed
            };
            var cmStack = new StackPanel();
            _chatMixLabel = new TextBlock
            {
                Text = "🎮 100% · 100% 🎧",
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 4)
            };
            cmStack.Children.Add(_chatMixLabel);

            _chatMixTrackHit = new Grid
            {
                Height = 16,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand
            };
            var cmTrack = new Border
            {
                Height = 5,
                CornerRadius = new CornerRadius(2.5),
                Background = TrackBg,
                VerticalAlignment = VerticalAlignment.Center
            };
            var cmCanvas = new Canvas { Height = 16, IsHitTestVisible = false };
            _chatMixThumb = new Border
            {
                Width = 12,
                Height = 12,
                CornerRadius = new CornerRadius(6),
                Background = _accentBrush,
                BorderBrush = TextBrush,
                BorderThickness = new Thickness(1)
            };
            Canvas.SetTop(_chatMixThumb, 2);
            Canvas.SetLeft(_chatMixThumb, 68);
            cmCanvas.Children.Add(_chatMixThumb);
            _chatMixTrackHit.Children.Add(cmTrack);
            _chatMixTrackHit.Children.Add(cmCanvas);
            _chatMixTrackHit.SizeChanged += (_, _) => UpdateChatMixUi();
            _chatMixTrackHit.MouseLeftButtonDown += OnChatMixDown;
            _chatMixTrackHit.MouseMove += OnChatMixMove;
            _chatMixTrackHit.MouseLeftButtonUp += OnChatMixUp;
            cmStack.Children.Add(_chatMixTrackHit);
            _chatMixPanel.Child = cmStack;
            Grid.SetRow(_chatMixPanel, 2);
            drawerGrid.Children.Add(_chatMixPanel);

            _mixerDrawer.Child = drawerGrid;

            _expandedView.Children.Add(_masterColumn);
            _expandedView.Children.Add(_mixerDrawer);

            innerGrid.Children.Add(_restHandleView);
            innerGrid.Children.Add(_expandedView);
            _contentClip.Child = innerGrid;
            _pillHost.Children.Add(_contentClip);

            _rootGrid.Children.Add(_pillHost);
            Content = _rootGrid;

            ApplyEdgeColumns();
            UpdateContourGeometry();
            PositionOnEdge();

            // Interaction & timers
            _pillHost.MouseEnter += (_, _) =>
            {
                _leaveTimer.Stop();
                _popTimer.Stop();
                if (!_isExpanded) ExpandToMaster();
            };
            _pillHost.MouseLeave += (_, _) =>
            {
                _leaveTimer.Stop();
                _leaveTimer.Start();
            };

            _leaveTimer.Tick += (_, _) =>
            {
                _leaveTimer.Stop();
                if (!_pillHost.IsMouseOver && !_draggingMaster && !_draggingChatMix && _draggingSessionKey == null)
                {
                    CollapseToRest();
                }
            };

            _popTimer.Tick += (_, _) =>
            {
                _popTimer.Stop();
                if (!_pillHost.IsMouseOver && !_draggingMaster && !_draggingChatMix && _draggingSessionKey == null && !_mixerOpen)
                {
                    CollapseToRest();
                }
            };

            _refreshDebounce.Tick += (_, _) =>
            {
                _refreshDebounce.Stop();
                UpdateMasterUi();
                if (_mixerOpen) BuildMixerColumns();
            };

            // Subscriptions
            _devices.DeviceVolumeChanged += OnDeviceVolumeChanged;
            _devices.DefaultDeviceChanged += OnDefaultDeviceChanged;
            _devices.DevicesChanged += OnDevicesChanged;
            if (_sessions != null)
            {
                _sessions.SessionsChanged += OnSessionsChanged;
                _sessions.SessionVolumeChanged += OnSessionVolumeChanged;
            }
            if (_chatMix != null)
            {
                _chatMix.BalanceChanged += OnChatMixBalanceChanged;
            }

            UpdateMasterUi();
            UpdateChatMixUi();
        }

        private AudioDeviceInfo? DefaultOutput =>
            _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);

        private bool IsLeftEdgeSetting() =>
            !string.Equals(_settings.DynamicIsland.SideEdgePosition, "Right", StringComparison.OrdinalIgnoreCase);

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            nint hwnd = new WindowInteropHelper(this).Handle;
            int ex = Win32Native.GetWindowLong(hwnd, Win32Native.GWL_EXSTYLE);
            Win32Native.SetWindowLong(hwnd, Win32Native.GWL_EXSTYLE,
                ex | Win32Native.WS_EX_TOPMOST | Win32Native.WS_EX_TOOLWINDOW | Win32Native.WS_EX_NOACTIVATE);
            PositionOnEdge();
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            StopSpringLoop();
            _leaveTimer.Stop();
            _popTimer.Stop();
            _refreshDebounce.Stop();

            _devices.DeviceVolumeChanged -= OnDeviceVolumeChanged;
            _devices.DefaultDeviceChanged -= OnDefaultDeviceChanged;
            _devices.DevicesChanged -= OnDevicesChanged;
            if (_sessions != null)
            {
                _sessions.SessionsChanged -= OnSessionsChanged;
                _sessions.SessionVolumeChanged -= OnSessionVolumeChanged;
            }
            if (_chatMix != null)
            {
                _chatMix.BalanceChanged -= OnChatMixBalanceChanged;
            }
        }

        /// <summary>Pops the side notch open for 2 seconds to display/adjust Master Volume.</summary>
        public void PopVolumeBriefly()
        {
            Dispatcher.BeginInvoke(() =>
            {
                UpdateMasterUi();
                if (!_isExpanded)
                {
                    ExpandToMaster();
                }
                _popTimer.Stop();
                if (!_pillHost.IsMouseOver && !_mixerOpen)
                {
                    _popTimer.Start();
                }
            });
        }

        /// <summary>Updates the accent color used for volume fills, mixer toggle, and Chat-Mix thumb.</summary>
        public void ApplyAccentColor(Color accent)
        {
            var brush = IslandThemeEngine.CreateFrozenBrush(accent);
            var tint = IslandThemeEngine.CreateFrozenBrush(Color.FromArgb(0x33, accent.R, accent.G, accent.B));
            var smoked = IslandEdgeContour.CreateSmokedGlassFillBrush(accent);

            void Apply()
            {
                _accentBrush = brush;
                _accentTintBrush = tint;
                _fillPath.Fill = smoked;
                _sideSwapIcon.Foreground = _accentBrush;
                _chatMixThumb.Background = _accentBrush;
                if (_mixerOpen)
                {
                    _mixerToggleBtn.Background = _accentTintBrush;
                    _mixerToggleIcon.Foreground = _accentBrush;
                }
                if (_draggingMaster)
                {
                    _masterFill.Background = _accentBrush;
                }
                else
                {
                    UpdateMasterUi();
                }
                foreach (var r in _sessionRefs.Values)
                {
                    UpdateSessionVisuals(r);
                }
            }

            if (Dispatcher.CheckAccess()) Apply();
            else Dispatcher.BeginInvoke(Apply);
        }

        /// <summary>Re-reads Left/Right edge preference and re-docks cleanly.</summary>
        public void RefreshLayout()
        {
            _isLeftEdge = IsLeftEdgeSetting();
            _pillHost.HorizontalAlignment = _isLeftEdge ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            _shadowPath.RenderTransform = new TranslateTransform(_isLeftEdge ? 2 : -2, 2);
            _rimPath.Stroke = IslandEdgeContour.CreateHorizontalRimBrush(_isLeftEdge);
            ApplyEdgeColumns();
            UpdateContourGeometry();
            PositionOnEdge();
            UpdateMasterUi();
            UpdateChatMixUi();
        }

        public void Reanchor() => PositionOnEdge();

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            PositionOnEdge();
        }

        private void PositionOnEdge()
        {
            var mon = MonitorPlacementHelper.GetMonitorInfo(MonitorPlacementHelper.GetPrimaryMonitor());
            int winW = Math.Max(1, (int)Math.Round(Width * mon.ScaleX));
            int winH = Math.Max(1, (int)Math.Round(Height * mon.ScaleY));
            int x = _isLeftEdge ? mon.WorkArea.Left : Math.Max(mon.WorkArea.Left, mon.WorkArea.Right - winW);
            int y = mon.WorkArea.Top + (mon.WorkArea.Height - winH) / 2;

            nint hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != 0)
            {
                MonitorPlacementHelper.PlaceWindowPhysical(hwnd, x, y, winW, winH, keepSize: true, noActivate: true);
            }
            else
            {
                Left = x / mon.ScaleX;
                Top = y / mon.ScaleY;
            }
        }

        private void ApplyEdgeColumns()
        {
            if (_isLeftEdge)
            {
                _colLeft.Width = new GridLength(ExpandedW);
                _colRight.Width = GridLength.Auto;
                Grid.SetColumn(_masterColumn, 0);
                Grid.SetColumn(_mixerDrawer, 1);
                _mixerDrawer.BorderThickness = new Thickness(1, 0, 0, 0);
            }
            else
            {
                _colLeft.Width = GridLength.Auto;
                _colRight.Width = new GridLength(ExpandedW);
                Grid.SetColumn(_mixerDrawer, 0);
                Grid.SetColumn(_masterColumn, 1);
                _mixerDrawer.BorderThickness = new Thickness(0, 0, 1, 0);
            }
        }

        private void ExpandToMaster()
        {
            _isExpanded = true;
            _restHandleView.Visibility = Visibility.Collapsed;
            _expandedView.Visibility = Visibility.Visible;
            _mixerDrawer.Visibility = _mixerOpen ? Visibility.Visible : Visibility.Collapsed;
            UpdateMasterUi();
            if (_mixerOpen)
            {
                BuildMixerColumns();
                UpdateChatMixUi();
                MorphTo(MixerTotalW, ExpandedH, MixerR);
            }
            else
            {
                MorphTo(ExpandedW, ExpandedH, ExpandedR);
            }
        }

        private void ToggleMixerDrawer()
        {
            _mixerOpen = !_mixerOpen;
            _mixerToggleBtn.Background = _mixerOpen ? _accentTintBrush : Brushes.Transparent;
            _mixerToggleIcon.Foreground = _mixerOpen ? _accentBrush : TextBrush;

            if (_mixerOpen)
            {
                _popTimer.Stop();
                _mixerDrawer.Visibility = Visibility.Visible;
                BuildMixerColumns();
                UpdateChatMixUi();
                MorphTo(MixerTotalW, ExpandedH, MixerR);
            }
            else
            {
                _mixerDrawer.Visibility = Visibility.Collapsed;
                MorphTo(ExpandedW, ExpandedH, ExpandedR);
            }
        }

        private void CollapseToRest()
        {
            _isExpanded = false;
            _mixerOpen = false;
            _mixerToggleBtn.Background = Brushes.Transparent;
            _mixerToggleIcon.Foreground = TextBrush;
            _mixerDrawer.Visibility = Visibility.Collapsed;
            _expandedView.Visibility = Visibility.Collapsed;
            _restHandleView.Visibility = Visibility.Visible;
            MorphTo(RestW, RestH, RestR);
        }

        // ------------------------------------------------------------------ Spring Physics (60-120 FPS)

        private void MorphTo(double width, double height, double radius)
        {
            _targetW = width;
            _targetH = height;
            _targetR = radius;

            if (!SystemParameters.ClientAreaAnimation)
            {
                StopSpringLoop();
                _springW = width;
                _springH = height;
                _springR = radius;
                _velW = _velH = _velR = 0;
                ApplySpringDimensions();
                return;
            }

            if (_springRunning) return;
            _springRunning = true;
            _lastSpringTicks = Stopwatch.GetTimestamp();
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
            long now = Stopwatch.GetTimestamp();
            double dt = (now - _lastSpringTicks) / (double)Stopwatch.Frequency;
            _lastSpringTicks = now;
            dt = Math.Clamp(dt, 0.001, 0.033);

            bool growing = (_targetW * _targetH) >= (_springW * _springH);
            double stiffness = growing ? 430.0 : 510.0;
            double damping = growing ? 33.0 : 39.0;

            double fW = (_targetW - _springW) * stiffness - _velW * damping;
            _velW += fW * dt;
            _springW = Math.Max(6.0, _springW + _velW * dt);

            double fH = (_targetH - _springH) * stiffness - _velH * damping;
            _velH += fH * dt;
            _springH = Math.Max(28.0, _springH + _velH * dt);

            double fR = (_targetR - _springR) * stiffness - _velR * damping;
            _velR += fR * dt;
            _springR = Math.Max(3.0, _springR + _velR * dt);

            if (Math.Abs(_targetW - _springW) < 0.3 &&
                Math.Abs(_targetH - _springH) < 0.3 &&
                Math.Abs(_velW) < 1.8 &&
                Math.Abs(_velH) < 1.8)
            {
                _springW = _targetW;
                _springH = _targetH;
                _springR = _targetR;
                _velW = _velH = _velR = 0;
                StopSpringLoop();
            }

            ApplySpringDimensions();
        }

        private void ApplySpringDimensions()
        {
            _pillHost.Width = _springW;
            _pillHost.Height = _springH;
            _contentClip.CornerRadius = _isLeftEdge
                ? new CornerRadius(0, _springR, _springR, 0)
                : new CornerRadius(_springR, 0, 0, _springR);
            UpdateContourGeometry();
        }

        private void UpdateContourGeometry()
        {
            var geom = IslandEdgeContour.BuildVerticalEdgeGeometry(
                _springW, _springH, _springR, _isLeftEdge, flares: true);
            _shadowPath.Data = geom;
            _fillPath.Data = geom;
            _rimPath.Data = geom;
        }

        // ------------------------------------------------------------------ Master Volume UI + Coalesced COM

        private void OnDeviceVolumeChanged(object? sender, (string DeviceId, float Volume, bool IsMuted) e) => QueueDeviceRefresh();
        private void OnDefaultDeviceChanged(object? sender, (string DeviceId, ERole Role) e) => QueueDeviceRefresh();
        private void OnDevicesChanged(object? sender, EventArgs e) => QueueDeviceRefresh();

        private void QueueDeviceRefresh() =>
            Dispatcher.BeginInvoke(() => { if (!_refreshDebounce.IsEnabled) _refreshDebounce.Start(); });

        private void UpdateMasterUi()
        {
            if (_draggingMaster) return;

            var input = _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                        ?? _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eMultimedia);
            bool micMuted = input?.IsMuted == true;
            _sideMicIcon.Symbol = micMuted ? SymbolRegular.MicOff24 : SymbolRegular.Mic24;
            _sideMicIcon.Foreground = micMuted ? AccentRed : TextBrush;

            var output = DefaultOutput;
            if (output == null)
            {
                _muteIcon.Symbol = SymbolRegular.SpeakerMute24;
                _muteIcon.Foreground = SubtextBrush;
                _masterFill.Height = 0;
                _masterPercentText.Text = "--";
                return;
            }

            bool muted = output.IsMuted;
            float vol = Math.Clamp(output.MasterVolume, 0f, 1f);
            ApplyMasterVisuals(vol, muted);
        }

        private void ApplyMasterVisuals(float vol, bool muted)
        {
            _muteIcon.Symbol = muted || vol <= 0.001f
                ? SymbolRegular.SpeakerMute24
                : vol < 0.35f ? SymbolRegular.Speaker024
                : vol < 0.70f ? SymbolRegular.Speaker124
                : SymbolRegular.Speaker224;
            _muteIcon.Foreground = muted ? AccentRed : TextBrush;
            _masterFill.Background = muted ? AccentMuted : _accentBrush;
            _masterFill.Height = muted ? 0 : Math.Clamp(vol, 0f, 1f) * MasterTrackHeight;
            _masterPercentText.Text = muted ? Loc.Get("SideNotch_MutedShort") : $"{(int)Math.Round(vol * 100)}%";
            _masterPercentText.Foreground = muted ? AccentRed : TextBrush;
        }

        private void QueueMasterVolume(string deviceId, float level, bool unmute)
        {
            lock (_masterVolLock)
            {
                _pendingMasterVol = (deviceId, level, unmute);
                if (_masterVolWriterRunning) return;
                _masterVolWriterRunning = true;
            }

            _ = Task.Run(async () =>
            {
                while (true)
                {
                    (string DeviceId, float Level, bool Unmute)? next;
                    lock (_masterVolLock)
                    {
                        next = _pendingMasterVol;
                        _pendingMasterVol = null;
                        if (next == null)
                        {
                            _masterVolWriterRunning = false;
                            return;
                        }
                    }

                    try
                    {
                        if (next.Value.Unmute) _devices.SetMasterMute(next.Value.DeviceId, false);
                        _devices.SetMasterVolume(next.Value.DeviceId, next.Value.Level);
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogSwallowed(ex);
                    }

                    await Task.Delay(15).ConfigureAwait(false);
                }
            });
        }

        private void ApplyMasterPointer(MouseEventArgs e)
        {
            var output = DefaultOutput;
            if (output == null || _masterTrackHit.ActualHeight <= 0) return;
            double y = e.GetPosition(_masterTrackHit).Y;
            float ratio = (float)Math.Clamp(1.0 - (y / _masterTrackHit.ActualHeight), 0.0, 1.0);
            ApplyMasterVisuals(ratio, muted: false);
            QueueMasterVolume(output.Id, ratio, output.IsMuted);
        }

        private void OnMasterTrackDown(object sender, MouseButtonEventArgs e)
        {
            _draggingMaster = true;
            _masterTrackHit.CaptureMouse();
            ApplyMasterPointer(e);
            e.Handled = true;
        }

        private void OnMasterTrackMove(object sender, MouseEventArgs e)
        {
            if (_draggingMaster && e.LeftButton == MouseButtonState.Pressed)
            {
                ApplyMasterPointer(e);
            }
        }

        private void OnMasterTrackUp(object sender, MouseButtonEventArgs e)
        {
            if (!_draggingMaster) return;
            _draggingMaster = false;
            _masterTrackHit.ReleaseMouseCapture();
            if (!_pillHost.IsMouseOver) { _leaveTimer.Stop(); _leaveTimer.Start(); }
            e.Handled = true;
        }

        private void QuickSwitchSideOutput()
        {
            try
            {
                var outputs = _devices.GetActiveDevices(EDataFlow.eRender).Where(d => !d.IsHidden).ToList();
                if (outputs.Count < 2) return;
                var current = DefaultOutput;
                int idx = current == null ? -1 : outputs.FindIndex(d => d.Id == current.Id);
                var next = outputs[(idx + 1) % outputs.Count];
                DeviceSwitch.SetOutput(_devices, next.Id, _settings.Devices.KeepCommunicationsLinked);
            }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private void OnMasterWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || e.Delta == 0) return;
            var output = DefaultOutput;
            if (output == null) return;
            float next = Math.Clamp((output.IsMuted ? 0f : output.MasterVolume) + (e.Delta > 0 ? 0.02f : -0.02f), 0f, 1f);
            ApplyMasterVisuals(next, muted: false);
            if (!_isExpanded) PopVolumeBriefly();
            QueueMasterVolume(output.Id, next, output.IsMuted && e.Delta > 0);
            e.Handled = true;
        }

        // ------------------------------------------------------------------ Per-App Vertical Mixer Columns

        private void OnSessionsChanged(object? sender, EventArgs e) =>
            Dispatcher.BeginInvoke(() => { if (_mixerOpen) BuildMixerColumns(); });

        private void OnSessionVolumeChanged(object? sender, (string GroupKey, float Volume, bool IsMuted) ev)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_draggingSessionKey != null &&
                    string.Equals(_draggingSessionKey, ev.GroupKey, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                if (_sessionRefs.TryGetValue(ev.GroupKey, out var r))
                {
                    r.Volume = ev.Volume;
                    r.IsMuted = ev.IsMuted;
                    UpdateSessionVisuals(r);
                }
            });
        }

        private void BuildMixerColumns()
        {
            _sessionsStack.Children.Clear();
            _sessionRefs.Clear();

            var list = _sessions?.GetActiveSessions()
                .Where(s => !string.IsNullOrWhiteSpace(s.GroupKey))
                .Take(10)
                .ToList() ?? [];

            _sessionsEmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var session in list)
            {
                _sessionsStack.Children.Add(CreateSessionColumn(session));
            }
        }

        private Border CreateSessionColumn(AudioSessionGroupInfo session)
        {
            var colGrid = new Grid { Width = 38 };
            colGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            colGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            colGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var trackHit = new Grid
            {
                Width = 28,
                Height = SessionTrackHeight,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var track = new Border
            {
                Width = 14,
                Height = SessionTrackHeight,
                CornerRadius = new CornerRadius(7),
                Background = TrackBg,
                ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var fill = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new CornerRadius(7),
                Background = _accentBrush
            };
            track.Child = fill;
            trackHit.Children.Add(track);
            Grid.SetRow(trackHit, 0);
            colGrid.Children.Add(trackHit);

            var pctText = new TextBlock
            {
                FontSize = 9,
                Foreground = SubtextBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 2)
            };
            Grid.SetRow(pctText, 1);
            colGrid.Children.Add(pctText);

            var muteIcon = new SymbolIcon
            {
                Symbol = SymbolRegular.Speaker224,
                FontSize = 11,
                Foreground = TextBrush
            };
            string shortLabel = string.IsNullOrWhiteSpace(session.DisplayName) ? session.ProcessName : session.DisplayName;
            if (shortLabel.Length > 6) shortLabel = shortLabel[..5] + "…";

            var appBtnStack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            appBtnStack.Children.Add(muteIcon);
            appBtnStack.Children.Add(new TextBlock
            {
                Text = shortLabel,
                FontSize = 8.5,
                Foreground = TextBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 36
            });

            var muteBtn = CreateFlatIconButton(appBtnStack, 36, 28, Loc.Format("SideNotch_AppMuteTooltipFormat", session.DisplayName));
            Grid.SetRow(muteBtn, 2);
            colGrid.Children.Add(muteBtn);

            var refs = new SessionColumnRefs
            {
                GroupKey = session.GroupKey,
                Track = track,
                Fill = fill,
                PercentText = pctText,
                MuteIcon = muteIcon,
                IsMuted = session.IsMuted,
                Volume = Math.Clamp(session.Volume, 0f, 1f)
            };
            _sessionRefs[session.GroupKey] = refs;
            UpdateSessionVisuals(refs);

            void ApplyPointer(MouseEventArgs ev)
            {
                if (trackHit.ActualHeight <= 0) return;
                float ratio = (float)Math.Clamp(1.0 - (ev.GetPosition(trackHit).Y / trackHit.ActualHeight), 0.0, 1.0);
                refs.Volume = ratio;
                if (refs.IsMuted)
                {
                    refs.IsMuted = false;
                    _sessions?.SetSessionMute(refs.GroupKey, false);
                }
                UpdateSessionVisuals(refs);
                QueueSessionVolume(refs.GroupKey, ratio);
            }

            trackHit.MouseLeftButtonDown += (_, ev) =>
            {
                _draggingSessionKey = refs.GroupKey;
                trackHit.CaptureMouse();
                ApplyPointer(ev);
                ev.Handled = true;
            };
            trackHit.MouseMove += (_, ev) =>
            {
                if (string.Equals(_draggingSessionKey, refs.GroupKey, StringComparison.OrdinalIgnoreCase) &&
                    ev.LeftButton == MouseButtonState.Pressed)
                {
                    ApplyPointer(ev);
                }
            };
            trackHit.MouseLeftButtonUp += (_, ev) =>
            {
                if (!string.Equals(_draggingSessionKey, refs.GroupKey, StringComparison.OrdinalIgnoreCase)) return;
                _draggingSessionKey = null;
                trackHit.ReleaseMouseCapture();
                if (!_pillHost.IsMouseOver) { _leaveTimer.Stop(); _leaveTimer.Start(); }
                ev.Handled = true;
            };

            muteBtn.Click += (_, ev) =>
            {
                ev.Handled = true;
                refs.IsMuted = !refs.IsMuted;
                _sessions?.SetSessionMute(refs.GroupKey, refs.IsMuted);
                UpdateSessionVisuals(refs);
            };

            return new Border
            {
                Margin = new Thickness(2, 0, 2, 0),
                Padding = new Thickness(1, 2, 1, 2),
                CornerRadius = new CornerRadius(8),
                Background = SurfaceBg,
                Child = colGrid
            };
        }

        private void UpdateSessionVisuals(SessionColumnRefs refs)
        {
            float v = Math.Clamp(refs.Volume, 0f, 1f);
            refs.Fill.Height = refs.IsMuted ? 0 : v * SessionTrackHeight;
            refs.Fill.Background = refs.IsMuted ? AccentMuted : _accentBrush;
            refs.PercentText.Text = refs.IsMuted ? "M" : $"{(int)Math.Round(v * 100)}%";
            refs.PercentText.Foreground = refs.IsMuted ? AccentRed : SubtextBrush;
            refs.MuteIcon.Symbol = refs.IsMuted ? SymbolRegular.SpeakerMute24 : SymbolRegular.Speaker224;
            refs.MuteIcon.Foreground = refs.IsMuted ? AccentRed : TextBrush;
        }

        private void QueueSessionVolume(string groupKey, float volume)
        {
            lock (_sessionVolLock)
            {
                _pendingSessionVols[groupKey] = volume;
                if (_sessionVolWriterRunning) return;
                _sessionVolWriterRunning = true;
            }

            _ = Task.Run(async () =>
            {
                while (true)
                {
                    List<KeyValuePair<string, float>> batch;
                    lock (_sessionVolLock)
                    {
                        if (_pendingSessionVols.Count == 0)
                        {
                            _sessionVolWriterRunning = false;
                            return;
                        }
                        batch = _pendingSessionVols.ToList();
                        _pendingSessionVols.Clear();
                    }

                    foreach (var kv in batch)
                    {
                        try
                        {
                            _sessions?.SetSessionVolume(kv.Key, kv.Value, isTransient: false);
                        }
                        catch (Exception ex)
                        {
                            DiagnosticLogger.Instance.LogSwallowed(ex);
                        }
                    }

                    await Task.Delay(15).ConfigureAwait(false);
                }
            });
        }

        // ------------------------------------------------------------------ Chat-Mix Slider

        private void OnChatMixBalanceChanged(object? sender, ChatMixState state) =>
            Dispatcher.BeginInvoke(UpdateChatMixUi);

        private void UpdateChatMixUi()
        {
            if (_chatMix == null)
            {
                _chatMixPanel.Visibility = Visibility.Collapsed;
                return;
            }
            _chatMixPanel.Visibility = Visibility.Visible;
            if (_draggingChatMix) return;

            var st = _chatMix.CurrentState;
            int gamePct = (int)Math.Round(st.GameVolumeScale * 100f);
            int chatPct = (int)Math.Round(st.ChatVolumeScale * 100f);
            _chatMixLabel.Text = $"🎮 {gamePct}% · {chatPct}% 🎧";

            double w = _chatMixTrackHit.ActualWidth;
            if (w > 12)
            {
                double norm = Math.Clamp((st.Balance + 1.0) * 0.5, 0.0, 1.0);
                Canvas.SetLeft(_chatMixThumb, norm * (w - 12));
            }
        }

        private void QueueChatMix(float balance)
        {
            lock (_chatMixLock)
            {
                _pendingChatMix = balance;
                if (_chatMixWriterRunning) return;
                _chatMixWriterRunning = true;
            }

            _ = Task.Run(async () =>
            {
                while (true)
                {
                    float? next;
                    lock (_chatMixLock)
                    {
                        next = _pendingChatMix;
                        _pendingChatMix = null;
                        if (!next.HasValue)
                        {
                            _chatMixWriterRunning = false;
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
            if (_chatMix == null || _chatMixTrackHit.ActualWidth <= 0) return;
            double w = _chatMixTrackHit.ActualWidth;
            double ratio = Math.Clamp(e.GetPosition(_chatMixTrackHit).X / w, 0.0, 1.0);
            float balance = (float)(ratio * 2.0 - 1.0);

            var (gameScale, chatScale) = ChatMixEngine.CalculateScales(balance);
            int gamePct = (int)Math.Round(gameScale * 100f);
            int chatPct = (int)Math.Round(chatScale * 100f);
            _chatMixLabel.Text = $"🎮 {gamePct}% · {chatPct}% 🎧";
            if (w > 12) Canvas.SetLeft(_chatMixThumb, ratio * (w - 12));

            QueueChatMix(balance);
        }

        private void OnChatMixDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                _chatMix?.Reset();
                UpdateChatMixUi();
                e.Handled = true;
                return;
            }
            _draggingChatMix = true;
            _chatMixTrackHit.CaptureMouse();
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
            _chatMixTrackHit.ReleaseMouseCapture();
            if (!_pillHost.IsMouseOver) { _leaveTimer.Stop(); _leaveTimer.Start(); }
            e.Handled = true;
        }

        // ------------------------------------------------------------------ Helpers

        private static Button CreateFlatIconButton(object content, double width, double height, string tooltip)
        {
            var template = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            borderFactory.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var presenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            presenterFactory.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenterFactory.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(presenterFactory);
            template.VisualTree = borderFactory;

            var btn = new Button
            {
                Width = width,
                Height = height,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Focusable = false,
                ToolTip = tooltip,
                Content = content,
                Template = template
            };
            btn.MouseEnter += (_, _) => { if (Equals(btn.Background, Brushes.Transparent)) btn.Background = SurfaceHoverBg; };
            btn.MouseLeave += (_, _) => { if (Equals(btn.Background, SurfaceHoverBg)) btn.Background = Brushes.Transparent; };
            return btn;
        }

        private static SolidColorBrush Frozen(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            b.Freeze();
            return b;
        }
    }
}
