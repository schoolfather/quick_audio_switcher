using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.ViewModels;

namespace QuickAudioSwitcher.Views
{
    public partial class MicStatusPillWindow : Window
    {
        private MicStatusPillViewModel? _viewModel;
        private nint _hwnd;
        private System.Windows.Threading.DispatcherTimer? _ctrlCheckTimer;
        private bool _tempCtrlUnlocked;

        public event EventHandler? OpenSettingsRequested;

        public MicStatusPillWindow()
        {
            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();
            SizeChanged += OnPillSizeChanged;
            Loaded += OnLoaded;
            DataContextChanged += OnDataContextChanged;
        }

        public MicStatusPillWindow(MicStatusPillViewModel viewModel) : this()
        {
            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            DataContext = _viewModel;
            AttachViewModel(_viewModel);
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is MicStatusPillViewModel vm && vm != _viewModel)
            {
                DetachViewModel();
                _viewModel = vm;
                AttachViewModel(_viewModel);
            }
        }

        private void AttachViewModel(MicStatusPillViewModel vm)
        {
            vm.PositionChanged += OnViewModelPositionChanged;
            vm.ClickThroughChanged += OnViewModelClickThroughChanged;
            vm.ResetPositionRequested += OnViewModelResetPositionRequested;
            vm.PropertyChanged += OnViewModelPropertyChanged;
            Visibility = vm.IsVisible ? Visibility.Visible : Visibility.Collapsed;
        }

        private void DetachViewModel()
        {
            if (_viewModel != null)
            {
                _viewModel.PositionChanged -= OnViewModelPositionChanged;
                _viewModel.ClickThroughChanged -= OnViewModelClickThroughChanged;
                _viewModel.ResetPositionRequested -= OnViewModelResetPositionRequested;
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            }
        }

        private void OnViewModelResetPositionRequested(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(ApplyDefaultPosition);
        }

        /// <summary>
        /// Refreshes automatic bottom-right placement when Pro bottom-right surfaces are toggled,
        /// as long as the user has not dragged the pill to a custom position.
        /// </summary>
        private bool ShouldShowWindow => _viewModel != null && _viewModel.IsVisible && !_viewModel.IsSpectrumDockEnabled;

        public void RefreshLayoutFromSettings()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(RefreshLayoutFromSettings);
                return;
            }

            Visibility = ShouldShowWindow ? Visibility.Visible : Visibility.Collapsed;
            if (_viewModel == null || !_viewModel.HasCustomPosition)
            {
                ApplyDefaultPosition();
            }
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MicStatusPillViewModel.IsVisible) && _viewModel != null)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    Visibility = ShouldShowWindow ? Visibility.Visible : Visibility.Collapsed;
                });
            }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            _hwnd = new WindowInteropHelper(this).Handle;

            // 1. Configure standard OSD extended styles: WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST
            int exStyle = Win32Native.GetWindowLong(_hwnd, Win32Native.GWL_EXSTYLE);
            int newExStyle = exStyle | 
                             Win32Native.WS_EX_TOOLWINDOW | 
                             Win32Native.WS_EX_NOACTIVATE | 
                             Win32Native.WS_EX_TOPMOST;

            if (_viewModel?.IsClickThrough == true)
            {
                newExStyle |= Win32Native.WS_EX_TRANSPARENT;
                if (_ctrlCheckTimer == null)
                {
                    _ctrlCheckTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                    _ctrlCheckTimer.Tick += OnCtrlCheckTick;
                }
                _ctrlCheckTimer.Start();
            }

            Win32Native.SetWindowLong(_hwnd, Win32Native.GWL_EXSTYLE, newExStyle);

            // Pure WPF layered Smoked Liquid Glass rendering (avoid DWMSBT_TRANSIENTWINDOW hazy frame on Margin="6").
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            ApplySavedCoordinates();
            if (!ShouldShowWindow)
            {
                Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// The pill sizes to its text ("Mic on" vs "Mic đang bật · Discord"), collapse state, and scale.
        /// When using the default bottom-right anchor, it stays tightly aligned beside the taskbar dock/HUD;
        /// when dragged near the right or bottom edge, it grows inward and stays fully on screen.
        /// </summary>
        private void OnPillSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_viewModel == null || !_viewModel.HasCustomPosition)
            {
                ApplyDefaultPosition();
                return;
            }

            double vRight = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth;
            double vBottom = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
            double oldRight = Left + e.PreviousSize.Width;
            double oldBottom = Top + e.PreviousSize.Height;
            if (e.WidthChanged && e.PreviousSize.Width > 0 && oldRight >= vRight - 360)
            {
                Left -= e.NewSize.Width - e.PreviousSize.Width; // keep the right edge where it was
            }
            if (e.HeightChanged && e.PreviousSize.Height > 0 && oldBottom >= vBottom - 160)
            {
                Top -= e.NewSize.Height - e.PreviousSize.Height; // keep the bottom edge where it was
            }
            KeepOnScreen();
        }

        private void KeepOnScreen()
        {
            double vLeft = SystemParameters.VirtualScreenLeft;
            double vTop = SystemParameters.VirtualScreenTop;
            double width = ActualWidth > 0 ? ActualWidth : 120;
            double height = ActualHeight > 0 ? ActualHeight : 38;
            Left = Math.Clamp(Left, vLeft, Math.Max(vLeft, vLeft + SystemParameters.VirtualScreenWidth - width));
            Top = Math.Clamp(Top, vTop, Math.Max(vTop, vTop + SystemParameters.VirtualScreenHeight - height));
        }

        public void Reanchor() => ApplySavedCoordinates();

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            ApplySavedCoordinates();
        }

        private (int X, int Y, MonitorDetails Mon) GetDefaultBottomRightPhysical(double widthDip, double heightDip)
        {
            nint hMon = _hwnd != 0 ? MonitorPlacementHelper.GetMonitorFromWindow(_hwnd) : MonitorPlacementHelper.GetPrimaryMonitor();
            var mon = MonitorPlacementHelper.GetMonitorInfo(hMon);
            const double outerMargin = 6.0;

            bool dockOn = _viewModel?.IsSpectrumDockEnabled == true;
            bool hudOn = _viewModel?.IsStreamerHudEnabled == true;

            double rightAnchorPx = mon.WorkArea.Right - 16.0 * mon.ScaleX;
            if (dockOn)
            {
                rightAnchorPx -= (224.0 + 8.0) * mon.ScaleX;
            }
            if (hudOn)
            {
                double hudBaseWidth = _viewModel!.IsStreamerHudCollapsed
                    ? StreamerHudWindow.CollapsedWidth
                    : StreamerHudWindow.ExpandedWidth;
                double hudWidth = hudBaseWidth * Math.Clamp(_viewModel.StreamerHudScale, StreamerHudWindow.MinScale, StreamerHudWindow.MaxScale);
                rightAnchorPx -= (hudWidth + 8.0) * mon.ScaleX;
            }

            int x = (int)Math.Round(rightAnchorPx - (widthDip - outerMargin) * mon.ScaleX);
            int y = (dockOn || hudOn)
                ? (int)Math.Round(mon.WorkArea.Bottom - (25.0 + heightDip / 2.0) * mon.ScaleY)
                : (int)Math.Round(mon.WorkArea.Bottom - (8.0 + heightDip - outerMargin) * mon.ScaleY);

            int winW = (int)Math.Round(widthDip * mon.ScaleX);
            int winH = (int)Math.Round(heightDip * mon.ScaleY);
            x = Math.Clamp(x, mon.WorkArea.Left, Math.Max(mon.WorkArea.Left, mon.WorkArea.Right - winW));
            y = Math.Clamp(y, mon.WorkArea.Top, Math.Max(mon.WorkArea.Top, mon.WorkArea.Bottom - winH));
            return (x, y, mon);
        }

        private void ApplyDefaultPosition()
        {
            double width = ActualWidth > 0 ? ActualWidth : 112;
            double height = ActualHeight > 0 ? ActualHeight : 38;
            var (x, y, mon) = GetDefaultBottomRightPhysical(width, height);
            if (_hwnd != 0)
            {
                MonitorPlacementHelper.PlaceWindowPhysical(_hwnd, x, y, keepSize: true, noActivate: true);
            }
            else
            {
                Left = x / mon.ScaleX;
                Top = y / mon.ScaleY;
            }
        }

        private void ApplySavedCoordinates()
        {
            if (_viewModel == null || !_viewModel.HasCustomPosition)
            {
                ApplyDefaultPosition();
                return;
            }

            double x = _viewModel.PositionX;
            double y = _viewModel.PositionY;

            // Multi-monitor safety clamping
            double vLeft = SystemParameters.VirtualScreenLeft;
            double vTop = SystemParameters.VirtualScreenTop;
            double vWidth = SystemParameters.VirtualScreenWidth;
            double vHeight = SystemParameters.VirtualScreenHeight;

            // If coordinates are invalid or off-screen, fallback to primary screen bottom-right
            if (x < vLeft || x > vLeft + vWidth - 60 || y < vTop || y > vTop + vHeight - 30)
            {
                ApplyDefaultPosition();
                return;
            }

            Left = x;
            Top = y;
            KeepOnScreen();
        }

        private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (_viewModel?.IsClickThrough == true && !_tempCtrlUnlocked) return;
            if (e.OriginalSource is DependencyObject dep && IsInsideButton(dep)) return;

            if (e.ClickCount == 2)
            {
                _viewModel?.ToggleCollapsed();
                e.Handled = true;
                return;
            }

            try
            {
                DragMove();
            }
            catch (System.Exception swallowedEx1) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx1); }
            ClampAndPersistCoordinates();
        }

        private void OnPillMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_viewModel == null) return;
            if (_viewModel.IsClickThrough && !_tempCtrlUnlocked) return;

            double delta = e.Delta > 0 ? MicStatusPillViewModel.ScaleStep : -MicStatusPillViewModel.ScaleStep;
            _viewModel.AdjustScale(delta);
            e.Handled = true;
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

        private void ClampAndPersistCoordinates()
        {
            double vLeft = SystemParameters.VirtualScreenLeft;
            double vTop = SystemParameters.VirtualScreenTop;
            double vWidth = SystemParameters.VirtualScreenWidth;
            double vHeight = SystemParameters.VirtualScreenHeight;

            double width = ActualWidth > 0 ? ActualWidth : 180;
            double height = ActualHeight > 0 ? ActualHeight : 36;

            double clampedX = Math.Clamp(Left, vLeft, vLeft + vWidth - width);
            double clampedY = Math.Clamp(Top, vTop, vTop + vHeight - height);

            Left = clampedX;
            Top = clampedY;

            _viewModel?.UpdatePosition((int)clampedX, (int)clampedY);
        }

        private void OnViewModelPositionChanged(object? sender, (int X, int Y) pos)
        {
            Dispatcher.BeginInvoke(() =>
            {
                Left = pos.X;
                Top = pos.Y;
            });
        }

        private void OnViewModelClickThroughChanged(object? sender, bool isClickThrough)
        {
            Dispatcher.BeginInvoke(() =>
            {
                ApplyClickThroughState(isClickThrough);
                if (isClickThrough)
                {
                    if (_ctrlCheckTimer == null)
                    {
                        _ctrlCheckTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                        _ctrlCheckTimer.Tick += OnCtrlCheckTick;
                    }
                    _ctrlCheckTimer.Start();
                }
                else
                {
                    _ctrlCheckTimer?.Stop();
                    _tempCtrlUnlocked = false;
                }
            });
        }

        private void OnCtrlCheckTick(object? sender, EventArgs e)
        {
            if (_hwnd == nint.Zero || _viewModel == null || !_viewModel.IsClickThrough) return;

            // Fix UI-06: Holding Ctrl temporarily disables WS_EX_TRANSPARENT to allow user interaction
            bool isCtrlDown = (Win32Native.GetAsyncKeyState(Win32Native.VK_CONTROL) & 0x8000) != 0;
            if (isCtrlDown && !_tempCtrlUnlocked)
            {
                _tempCtrlUnlocked = true;
                ApplyClickThroughState(false);
            }
            else if (!isCtrlDown && _tempCtrlUnlocked)
            {
                _tempCtrlUnlocked = false;
                ApplyClickThroughState(true);
            }
        }

        private void ApplyClickThroughState(bool enable)
        {
            if (_hwnd == nint.Zero) return;
            int exStyle = Win32Native.GetWindowLong(_hwnd, Win32Native.GWL_EXSTYLE);
            if (enable)
            {
                exStyle |= Win32Native.WS_EX_TRANSPARENT;
            }
            else
            {
                exStyle &= ~Win32Native.WS_EX_TRANSPARENT;
            }
            Win32Native.SetWindowLong(_hwnd, Win32Native.GWL_EXSTYLE, exStyle);
        }

        private void OnToggleCollapseClick(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            _viewModel?.ToggleCollapsed();
        }

        private void OnZoomInClick(object sender, RoutedEventArgs e)
        {
            _viewModel?.AdjustScale(MicStatusPillViewModel.ScaleStep);
        }

        private void OnZoomOutClick(object sender, RoutedEventArgs e)
        {
            _viewModel?.AdjustScale(-MicStatusPillViewModel.ScaleStep);
        }

        private void OnZoomResetClick(object sender, RoutedEventArgs e)
        {
            _viewModel?.ResetScale();
        }

        private void OnToggleClickThroughClick(object sender, RoutedEventArgs e)
        {
            _viewModel?.ToggleClickThrough();
        }

        private void OnResetPositionClick(object sender, RoutedEventArgs e)
        {
            if (_viewModel != null)
            {
                _viewModel.ResetPosition();
            }
            else
            {
                ApplyDefaultPosition();
            }
        }

        private void OnHidePillClick(object sender, RoutedEventArgs e)
        {
            if (_viewModel != null)
            {
                _viewModel.IsVisible = false;
            }
            else
            {
                Visibility = Visibility.Collapsed;
            }
        }

        private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
        {
            OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
