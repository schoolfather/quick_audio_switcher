using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Localization;
using QuickAudioSwitcher.Services;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace QuickAudioSwitcher.Views
{
    /// <summary>
    /// Standalone PRO Desktop Surface: Compact floating Obsidian Glass Streamer HUD (208x52 expanded, 122x28 collapsed).
    /// Displays live 30 FPS Mic VU peak bar, LIVE/MUTED badge, Chat-Mix balance readout,
    /// default output device icon &amp; volume %, collapse/expand &amp; zoom controls, and click-through lock toggle (WS_EX_TRANSPARENT).
    /// </summary>
    public sealed class StreamerHudWindow : Window
    {
        public const double ExpandedWidth = 178;
        public const double ExpandedHeight = 30;
        public const double CollapsedWidth = 96;
        public const double CollapsedHeight = 26;
        private const double ExpandedVuTrackWidth = 44;
        private const double CollapsedVuTrackWidth = 30;
        public const double MinScale = 0.75;
        public const double MaxScale = 1.40;
        public const double ScaleStep = 0.10;

        private static readonly Brush GlassBg = CreateSmokedGlassBg();
        private static readonly Brush GlassBorder = Frozen("#38FFFFFF");

        private static Brush CreateSmokedGlassBg()
        {
            var b = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops = new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0xF0, 0x15, 0x19, 0x22), 0.0),
                    new GradientStop(Color.FromArgb(0xF6, 0x0B, 0x0D, 0x13), 1.0),
                }
            };
            b.Freeze();
            return b;
        }
        private static readonly Brush TrackBg = Frozen("#24FFFFFF");
        private static readonly Brush TextBrush = Frozen("#F2FFFFFF");
        private static readonly Brush SubtextBrush = Frozen("#A8FFFFFF");
        private static readonly Brush LiveGreen = Frozen("#FF30D158");
        private static readonly Brush LiveGreenBg = Frozen("#2B30D158");
        private static readonly Brush ActiveOrange = Frozen("#FFFF9F43");
        private static readonly Brush ActiveOrangeBg = Frozen("#30FF9F43");
        private static readonly Brush MutedRed = Frozen("#FFFF453A");
        private static readonly Brush MutedRedBg = Frozen("#30FF453A");
        private static readonly Brush HoverBg = Frozen("#28FFFFFF");

        private Brush _accentBrush = IslandThemeEngine.CreateFrozenBrush(Color.FromRgb(0x4C, 0xC2, 0xFF));
        private Brush _accentBorderBrush = GlassBorder;

        private readonly AppSettings _settings;
        private readonly IAudioDeviceService _devices;
        private readonly IChatMixEngine? _chatMix;
        private readonly IMicrophoneWatcher? _micWatcher;

        private readonly Border _rootCard;
        private readonly ScaleTransform _scaleTransform;
        private readonly RowDefinition _topRowDef;
        private readonly RowDefinition _bottomRowDef;
        private readonly Border _micBadge;
        private readonly TextBlock _micBadgeText;
        private readonly Border _vuTrack;
        private readonly Border _vuFill;
        private readonly Button _collapseBtn;
        private readonly SymbolIcon _collapseIcon;
        private readonly Button _lockBtn;
        private readonly SymbolIcon _lockIcon;
        private readonly Grid _bottomRow;
        private readonly TextBlock _chatMixText;
        private readonly SymbolIcon _outputIcon;
        private readonly TextBlock _outputVolText;
        private readonly MenuItem _collapseMenuItem;
        private readonly MenuItem _clickThroughMenuItem;

        private readonly DispatcherTimer _hudTimer = new() { Interval = TimeSpan.FromMilliseconds(33) }; // 30 FPS
        private readonly DispatcherTimer _ctrlPollTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };

        private nint _hwnd;
        private double _smoothedPeak;
        private bool _tempCtrlUnlocked;
        private bool _positioned;

        public bool IsClickThrough { get; private set; }
        public bool IsCollapsed { get; private set; }
        public double Scale { get; private set; }

        private double CurrentBaseWidth => IsCollapsed ? CollapsedWidth : ExpandedWidth;
        private double CurrentBaseHeight => IsCollapsed ? CollapsedHeight : ExpandedHeight;
        private double CurrentVuTrackWidth => IsCollapsed ? CollapsedVuTrackWidth : ExpandedVuTrackWidth;
        private double CurrentVisualWidth => CurrentBaseWidth * Scale;
        private double CurrentVisualHeight => CurrentBaseHeight * Scale;

        public event Action? SettingsChanged;

        public StreamerHudWindow(
            AppSettings settings,
            IAudioDeviceService devices,
            IChatMixEngine? chatMix = null,
            IMicrophoneWatcher? micWatcher = null)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _devices = devices ?? throw new ArgumentNullException(nameof(devices));
            _chatMix = chatMix;
            _micWatcher = micWatcher;

            IsClickThrough = _settings.DynamicIsland.StreamerHudClickThrough;
            IsCollapsed = _settings.DynamicIsland.StreamerHudCollapsed;
            Scale = Math.Clamp(_settings.DynamicIsland.StreamerHudScale, MinScale, MaxScale);

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            UseLayoutRounding = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;

            _scaleTransform = new ScaleTransform(Scale, Scale);

            _rootCard = new Border
            {
                Width = CurrentBaseWidth,
                Height = CurrentBaseHeight,
                CornerRadius = new CornerRadius(15),
                Background = GlassBg,
                BorderBrush = GlassBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 3, 6, 3),
                Cursor = Cursors.SizeAll,
                LayoutTransform = _scaleTransform
            };

            var layout = new Grid();
            _topRowDef = new RowDefinition { Height = new GridLength(1, GridUnitType.Star) };
            _bottomRowDef = new RowDefinition { Height = new GridLength(0) };
            layout.RowDefinitions.Add(_topRowDef);
            layout.RowDefinitions.Add(_bottomRowDef);

            // --- Single Sleek Horizontal Row: LIVE/MUTE badge + Live VU Peak Bar + Output Vol + Collapse + Lock ---
            var topRow = new Grid();
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _micBadgeText = new TextBlock
            {
                Text = "LIVE",
                FontSize = 8.5,
                FontWeight = FontWeights.Bold,
                Foreground = LiveGreen,
                VerticalAlignment = VerticalAlignment.Center
            };
            _micBadge = new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = LiveGreenBg,
                Padding = new Thickness(5, 1.5, 5, 1.5),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
                Child = _micBadgeText
            };
            Grid.SetColumn(_micBadge, 0);
            topRow.Children.Add(_micBadge);

            _vuTrack = new Border
            {
                Height = 5,
                Width = ExpandedVuTrackWidth,
                CornerRadius = new CornerRadius(2.5),
                Background = TrackBg,
                ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            _vuFill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 0,
                CornerRadius = new CornerRadius(2.5),
                Background = LiveGreen
            };
            _vuTrack.Child = _vuFill;
            Grid.SetColumn(_vuTrack, 1);
            topRow.Children.Add(_vuTrack);

            _bottomRow = new Grid { Margin = new Thickness(4, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
            _chatMixText = new TextBlock { Visibility = Visibility.Collapsed };
            var outPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            _outputIcon = new SymbolIcon
            {
                Symbol = SymbolRegular.Speaker224,
                FontSize = 11.5,
                Foreground = _accentBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 3, 0)
            };
            _outputVolText = new TextBlock
            {
                Text = "100%",
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            outPanel.Children.Add(_outputIcon);
            outPanel.Children.Add(_outputVolText);
            _bottomRow.Children.Add(outPanel);
            Grid.SetColumn(_bottomRow, 2);
            topRow.Children.Add(_bottomRow);

            _collapseIcon = new SymbolIcon
            {
                Symbol = IsCollapsed ? SymbolRegular.ArrowMaximize24 : SymbolRegular.ArrowMinimize24,
                FontSize = 10.5,
                Foreground = SubtextBrush
            };
            _collapseBtn = CreateTinyButton(_collapseIcon, 17, 17);
            _collapseBtn.Click += (_, e) =>
            {
                e.Handled = true;
                SetCollapsed(!IsCollapsed);
            };
            Grid.SetColumn(_collapseBtn, 3);
            topRow.Children.Add(_collapseBtn);

            _lockIcon = new SymbolIcon
            {
                Symbol = IsClickThrough ? SymbolRegular.LockClosed24 : SymbolRegular.LockOpen24,
                FontSize = 10.5,
                Foreground = IsClickThrough ? ActiveOrange : SubtextBrush
            };
            _lockBtn = CreateTinyButton(_lockIcon, 17, 17);
            _lockBtn.Margin = new Thickness(1, 0, 0, 0);
            _lockBtn.Click += (_, e) =>
            {
                e.Handled = true;
                SetClickThrough(!IsClickThrough);
            };
            Grid.SetColumn(_lockBtn, 4);
            topRow.Children.Add(_lockBtn);

            Grid.SetRow(topRow, 0);
            layout.Children.Add(topRow);

            // Context menu for collapse/expand, zoom, click-through, and reset position
            _collapseMenuItem = new MenuItem();
            _collapseMenuItem.Click += (_, _) => SetCollapsed(!IsCollapsed);

            var zoomInItem = new MenuItem { Header = Loc.Get("MicPill_ZoomIn") };
            zoomInItem.Click += (_, _) => SetScale(Scale + ScaleStep);

            var zoomOutItem = new MenuItem { Header = Loc.Get("MicPill_ZoomOut") };
            zoomOutItem.Click += (_, _) => SetScale(Scale - ScaleStep);

            var zoomResetItem = new MenuItem { Header = Loc.Get("MicPill_ZoomReset") };
            zoomResetItem.Click += (_, _) => SetScale(1.0);

            _clickThroughMenuItem = new MenuItem();
            _clickThroughMenuItem.Click += (_, _) => SetClickThrough(!IsClickThrough);

            var resetPosItem = new MenuItem { Header = Loc.Get("StreamerHud_ResetPosition") };
            resetPosItem.Click += (_, _) => ResetPosition();

            var menu = new ContextMenu();
            menu.Items.Add(_collapseMenuItem);
            menu.Items.Add(zoomInItem);
            menu.Items.Add(zoomOutItem);
            menu.Items.Add(zoomResetItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(_clickThroughMenuItem);
            menu.Items.Add(resetPosItem);
            _rootCard.ContextMenu = menu;
            _rootCard.ContextMenuOpening += (_, _) =>
            {
                _collapseMenuItem.Header = IsCollapsed ? Loc.Get("StreamerHud_Expand") : Loc.Get("StreamerHud_Collapse");
                zoomInItem.Header = Loc.Get("MicPill_ZoomIn");
                zoomOutItem.Header = Loc.Get("MicPill_ZoomOut");
                zoomResetItem.Header = Loc.Get("MicPill_ZoomReset");
                _clickThroughMenuItem.Header = IsClickThrough
                    ? Loc.Get("StreamerHud_UnlockClickThrough")
                    : Loc.Get("StreamerHud_LockClickThrough");
                resetPosItem.Header = Loc.Get("StreamerHud_ResetPosition");
            };

            _rootCard.Child = layout;
            Content = _rootCard;

            _rootCard.MouseLeftButtonDown += OnCardMouseLeftButtonDown;
            _rootCard.MouseWheel += OnCardMouseWheel;

            _hudTimer.Tick += (_, _) => UpdateTelemetryFrame();
            _ctrlPollTimer.Tick += (_, _) => PollCtrlUnlock();

            IsVisibleChanged += (_, _) => SyncTimersWithVisibility();
            ApplyCompactAndScaleVisuals(preserveAnchor: false);
            UpdateLockVisuals();
            ApplyPositionFromSettings();
            UpdateTelemetryFrame();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            _hwnd = new WindowInteropHelper(this).Handle;
            int ex = Win32Native.GetWindowLong(_hwnd, Win32Native.GWL_EXSTYLE);
            int target = ex | Win32Native.WS_EX_TOPMOST | Win32Native.WS_EX_TOOLWINDOW | Win32Native.WS_EX_NOACTIVATE;
            if (IsClickThrough) target |= Win32Native.WS_EX_TRANSPARENT;
            Win32Native.SetWindowLong(_hwnd, Win32Native.GWL_EXSTYLE, target);
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            _hudTimer.Stop();
            _ctrlPollTimer.Stop();
        }

        /// <summary>Updates the Streamer HUD accent color for the output icon and subtle glass border.</summary>
        public void ApplyAccentColor(Color accent)
        {
            var accentBrush = IslandThemeEngine.CreateFrozenBrush(accent);
            var borderBrush = IslandThemeEngine.CreateFrozenBrush(Color.FromArgb(0x55, accent.R, accent.G, accent.B));

            void Apply()
            {
                _accentBrush = accentBrush;
                _accentBorderBrush = borderBrush;
                _rootCard.BorderBrush = _accentBorderBrush;
                UpdateTelemetryFrame();
            }

            if (Dispatcher.CheckAccess()) Apply();
            else Dispatcher.BeginInvoke(Apply);
        }

        public void SetClickThrough(bool clickThrough)
        {
            IsClickThrough = clickThrough;
            _settings.DynamicIsland.StreamerHudClickThrough = clickThrough;
            _tempCtrlUnlocked = false;
            ApplyWin32ClickThrough(clickThrough);
            UpdateLockVisuals();
            SyncTimersWithVisibility();
            SettingsChanged?.Invoke();
        }

        public void SetCollapsed(bool collapsed)
        {
            if (IsCollapsed == collapsed) return;
            IsCollapsed = collapsed;
            _settings.DynamicIsland.StreamerHudCollapsed = collapsed;
            ApplyCompactAndScaleVisuals(preserveAnchor: true);
            UpdateTelemetryFrame();
            SettingsChanged?.Invoke();
        }

        public void SetScale(double scale)
        {
            double clamped = double.IsNaN(scale) ? 1.0 : Math.Round(Math.Clamp(scale, MinScale, MaxScale), 2);
            if (Math.Abs(Scale - clamped) < 0.001) return;
            Scale = clamped;
            _settings.DynamicIsland.StreamerHudScale = clamped;
            ApplyCompactAndScaleVisuals(preserveAnchor: true);
            SettingsChanged?.Invoke();
        }

        public void ResetPosition()
        {
            _settings.DynamicIsland.StreamerHudPosition = null;
            PlaceDefaultPosition();
            SettingsChanged?.Invoke();
        }

        public void RefreshSettings()
        {
            bool desiredClickThrough = _settings.DynamicIsland.StreamerHudClickThrough;
            if (desiredClickThrough != IsClickThrough)
            {
                IsClickThrough = desiredClickThrough;
                _tempCtrlUnlocked = false;
                ApplyWin32ClickThrough(desiredClickThrough);
                UpdateLockVisuals();
                SyncTimersWithVisibility();
            }

            bool desiredCollapsed = _settings.DynamicIsland.StreamerHudCollapsed;
            double desiredScale = Math.Clamp(_settings.DynamicIsland.StreamerHudScale, MinScale, MaxScale);
            if (desiredCollapsed != IsCollapsed || Math.Abs(desiredScale - Scale) > 0.001)
            {
                IsCollapsed = desiredCollapsed;
                Scale = desiredScale;
                ApplyCompactAndScaleVisuals(preserveAnchor: true);
            }

            if (!_positioned || _settings.DynamicIsland.StreamerHudPosition == null)
            {
                ApplyPositionFromSettings();
            }
            UpdateTelemetryFrame();
        }

        private void ApplyCompactAndScaleVisuals(bool preserveAnchor)
        {
            double oldW = _rootCard.Width * _scaleTransform.ScaleX;
            double oldH = _rootCard.Height * _scaleTransform.ScaleY;

            _rootCard.Width = CurrentBaseWidth;
            _rootCard.Height = CurrentBaseHeight;
            _rootCard.CornerRadius = new CornerRadius(CurrentBaseHeight / 2.0);
            _rootCard.Padding = IsCollapsed ? new Thickness(7, 3, 5, 3) : new Thickness(8, 3, 6, 3);
            _topRowDef.Height = new GridLength(1, GridUnitType.Star);
            _bottomRowDef.Height = new GridLength(0);
            _bottomRow.Visibility = IsCollapsed ? Visibility.Collapsed : Visibility.Visible;
            _lockBtn.Visibility = IsCollapsed ? Visibility.Collapsed : Visibility.Visible;
            _vuTrack.Width = CurrentVuTrackWidth;
            _vuTrack.Height = 5;
            _vuTrack.CornerRadius = new CornerRadius(2.5);
            _vuFill.CornerRadius = new CornerRadius(2.5);
            _collapseIcon.Symbol = IsCollapsed ? SymbolRegular.ArrowMaximize24 : SymbolRegular.ArrowMinimize24;
            _collapseBtn.ToolTip = IsCollapsed ? Loc.Get("StreamerHud_Expand") : Loc.Get("StreamerHud_Collapse");

            _scaleTransform.ScaleX = Scale;
            _scaleTransform.ScaleY = Scale;

            if (!preserveAnchor || !_positioned) return;

            if (_settings.DynamicIsland.StreamerHudPosition == null)
            {
                PlaceDefaultPosition();
                return;
            }

            double newW = CurrentVisualWidth;
            double newH = CurrentVisualHeight;
            var mon = MonitorPlacementHelper.GetMonitorInfo(_hwnd != 0 ? MonitorPlacementHelper.GetMonitorFromWindow(_hwnd) : MonitorPlacementHelper.GetPrimaryMonitor());
            double workLeftDip = mon.WorkArea.Left / mon.ScaleX;
            double workTopDip = mon.WorkArea.Top / mon.ScaleY;
            double workWidthDip = mon.WorkArea.Width / mon.ScaleX;
            double workHeightDip = mon.WorkArea.Height / mon.ScaleY;
            if (Left + oldW / 2.0 > workLeftDip + workWidthDip / 2.0)
            {
                Left -= newW - oldW;
            }
            if (Top + oldH / 2.0 > workTopDip + workHeightDip / 2.0)
            {
                Top -= newH - oldH;
            }
            ClampToVirtualScreen();
            _settings.DynamicIsland.StreamerHudPosition = new Point2D((int)Math.Round(Left), (int)Math.Round(Top));
        }

        public void Reanchor() => ApplyPositionFromSettings();

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            ApplyPositionFromSettings();
        }

        private void ApplyPositionFromSettings()
        {
            var saved = _settings.DynamicIsland.StreamerHudPosition;
            if (saved == null)
            {
                PlaceDefaultPosition();
                return;
            }

            double vLeft = SystemParameters.VirtualScreenLeft;
            double vTop = SystemParameters.VirtualScreenTop;
            double vRight = vLeft + SystemParameters.VirtualScreenWidth;
            double vBottom = vTop + SystemParameters.VirtualScreenHeight;

            if (saved.X < vLeft || saved.X > vRight - 40 || saved.Y < vTop || saved.Y > vBottom - 24)
            {
                PlaceDefaultPosition();
                return;
            }

            Left = saved.X;
            Top = saved.Y;
            ClampToVirtualScreen();
            _positioned = true;
        }

        private void PlaceDefaultPosition()
        {
            var mon = MonitorPlacementHelper.GetMonitorInfo(MonitorPlacementHelper.GetPrimaryMonitor());
            bool dockOn = _settings.DynamicIsland.TaskbarSpectrumDockEnabled;
            int winW = Math.Max(1, (int)Math.Round(CurrentVisualWidth * mon.ScaleX));
            int winH = Math.Max(1, (int)Math.Round(CurrentVisualHeight * mon.ScaleY));
            double rightAnchorPx = dockOn
                ? (mon.WorkArea.Right - (16.0 + 224.0 + 8.0) * mon.ScaleX)
                : (mon.WorkArea.Right - 16.0 * mon.ScaleX);
            int x = Math.Max(mon.WorkArea.Left, (int)Math.Round(rightAnchorPx) - winW);
            int y = dockOn
                ? Math.Max(mon.WorkArea.Top, mon.WorkArea.Bottom - (int)Math.Round(25.0 * mon.ScaleY) - winH / 2)
                : Math.Max(mon.WorkArea.Top, mon.WorkArea.Bottom - winH - (int)Math.Round(10.0 * mon.ScaleY));

            if (_hwnd != 0)
            {
                MonitorPlacementHelper.PlaceWindowPhysical(_hwnd, x, y, winW, winH, keepSize: true, noActivate: true);
            }
            else
            {
                Left = x / mon.ScaleX;
                Top = y / mon.ScaleY;
            }
            _positioned = true;
        }

        private void SyncTimersWithVisibility()
        {
            if (IsVisible)
            {
                if (!_hudTimer.IsEnabled) _hudTimer.Start();
                if (IsClickThrough)
                {
                    if (!_ctrlPollTimer.IsEnabled) _ctrlPollTimer.Start();
                }
                else
                {
                    _ctrlPollTimer.Stop();
                }
                UpdateTelemetryFrame();
            }
            else
            {
                _hudTimer.Stop();
                _ctrlPollTimer.Stop();
            }
        }

        private void PollCtrlUnlock()
        {
            if (_hwnd == nint.Zero || !IsClickThrough) return;
            bool ctrlDown = (Win32Native.GetAsyncKeyState(Win32Native.VK_CONTROL) & 0x8000) != 0;
            if (ctrlDown && !_tempCtrlUnlocked)
            {
                _tempCtrlUnlocked = true;
                ApplyWin32ClickThrough(false);
            }
            else if (!ctrlDown && _tempCtrlUnlocked)
            {
                _tempCtrlUnlocked = false;
                ApplyWin32ClickThrough(true);
            }
        }

        private void ApplyWin32ClickThrough(bool enable)
        {
            if (_hwnd == nint.Zero) return;
            int ex = Win32Native.GetWindowLong(_hwnd, Win32Native.GWL_EXSTYLE);
            if (enable) ex |= Win32Native.WS_EX_TRANSPARENT;
            else ex &= ~Win32Native.WS_EX_TRANSPARENT;
            Win32Native.SetWindowLong(_hwnd, Win32Native.GWL_EXSTYLE, ex);
        }

        private void UpdateLockVisuals()
        {
            _lockIcon.Symbol = IsClickThrough ? SymbolRegular.LockClosed24 : SymbolRegular.LockOpen24;
            _lockIcon.Foreground = IsClickThrough ? ActiveOrange : SubtextBrush;
            _lockBtn.ToolTip = IsClickThrough
                ? Loc.Get("StreamerHud_UnlockClickThrough")
                : Loc.Get("StreamerHud_LockClickThrough");
            _rootCard.Cursor = IsClickThrough ? Cursors.Arrow : Cursors.SizeAll;
        }

        private void OnCardMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (IsClickThrough && !_tempCtrlUnlocked) return;
            if (e.OriginalSource is DependencyObject dep && IsInsideButton(dep)) return;

            if (e.ClickCount == 2)
            {
                SetCollapsed(!IsCollapsed);
                e.Handled = true;
                return;
            }

            try
            {
                DragMove();
                ClampToVirtualScreen();
                _settings.DynamicIsland.StreamerHudPosition = new Point2D((int)Math.Round(Left), (int)Math.Round(Top));
                SettingsChanged?.Invoke();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnCardMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (IsClickThrough && !_tempCtrlUnlocked) return;
            SetScale(Scale + (e.Delta > 0 ? ScaleStep : -ScaleStep));
            e.Handled = true;
        }

        private void ClampToVirtualScreen()
        {
            double vLeft = SystemParameters.VirtualScreenLeft;
            double vTop = SystemParameters.VirtualScreenTop;
            double vRight = vLeft + SystemParameters.VirtualScreenWidth;
            double vBottom = vTop + SystemParameters.VirtualScreenHeight;

            Left = Math.Clamp(Left, vLeft, Math.Max(vLeft, vRight - CurrentVisualWidth));
            Top = Math.Clamp(Top, vTop, Math.Max(vTop, vBottom - CurrentVisualHeight));
        }

        private static bool IsInsideButton(DependencyObject? obj)
        {
            while (obj != null)
            {
                if (obj is Button) return true;
                obj = VisualTreeHelper.GetParent(obj);
            }
            return false;
        }

        private void UpdateTelemetryFrame()
        {
            try
            {
                var input = _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                            ?? _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eMultimedia);
                var output = _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);

                bool micMuted = input == null || input.IsMuted;
                float rawPeak = (input != null && !micMuted)
                    ? Math.Clamp(_devices.GetDevicePeak(input.Id), 0f, 1f)
                    : 0f;

                // Fast attack, smooth release
                double coeff = rawPeak > _smoothedPeak ? 0.55 : 0.22;
                _smoothedPeak += (rawPeak - _smoothedPeak) * coeff;
                if (_smoothedPeak < 0.005) _smoothedPeak = 0;

                bool micActive = !micMuted && (_micWatcher?.IsMicActive == true || _smoothedPeak > 0.04);

                if (micMuted)
                {
                    _micBadgeText.Text = "MUTED";
                    _micBadgeText.Foreground = MutedRed;
                    _micBadge.Background = MutedRedBg;
                    _vuFill.Width = 0;
                    _vuFill.Background = MutedRed;
                }
                else
                {
                    _micBadgeText.Text = "LIVE";
                    _micBadgeText.Foreground = micActive ? ActiveOrange : LiveGreen;
                    _micBadge.Background = micActive ? ActiveOrangeBg : LiveGreenBg;
                    _vuFill.Width = Math.Clamp(_smoothedPeak, 0.0, 1.0) * CurrentVuTrackWidth;
                    _vuFill.Background = _smoothedPeak > 0.85
                        ? MutedRed
                        : _smoothedPeak > 0.55 ? ActiveOrange : LiveGreen;
                }

                // Chat-Mix balance readout
                if (_chatMix != null)
                {
                    var st = _chatMix.CurrentState;
                    int gamePct = (int)Math.Round(st.GameVolumeScale * 100f);
                    int chatPct = (int)Math.Round(st.ChatVolumeScale * 100f);
                    _chatMixText.Text = $"🎮 {gamePct}% · {chatPct}% 🎧";
                }
                else
                {
                    _chatMixText.Text = "🎮 100% · 100% 🎧";
                }

                // Default output device icon & volume %
                if (output == null)
                {
                    _outputIcon.Symbol = SymbolRegular.SpeakerMute24;
                    _outputIcon.Foreground = SubtextBrush;
                    _outputVolText.Text = "--";
                }
                else if (output.IsMuted)
                {
                    _outputIcon.Symbol = SymbolRegular.SpeakerMute24;
                    _outputIcon.Foreground = MutedRed;
                    _outputVolText.Text = "MUTE";
                    _outputVolText.Foreground = MutedRed;
                }
                else
                {
                    _outputIcon.Symbol = DeviceKinds.IsPersonalAudio(output)
                        ? SymbolRegular.Headphones24
                        : SymbolRegular.Speaker224;
                    _outputIcon.Foreground = _accentBrush;
                    _outputVolText.Text = $"{(int)Math.Round(Math.Clamp(output.MasterVolume, 0f, 1f) * 100f)}%";
                    _outputVolText.Foreground = TextBrush;
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private static Button CreateTinyButton(object content, double width, double height)
        {
            var template = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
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
                Content = content,
                Template = template
            };
            btn.MouseEnter += (_, _) => btn.Background = HoverBg;
            btn.MouseLeave += (_, _) => btn.Background = Brushes.Transparent;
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
