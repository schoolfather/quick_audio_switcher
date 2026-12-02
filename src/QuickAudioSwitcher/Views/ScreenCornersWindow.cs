using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;
using Path = System.Windows.Shapes.Path;

namespace QuickAudioSwitcher.Views
{
    /// <summary>
    /// Standalone PRO Desktop Surface: Full-screen transparent click-through overlay drawing 4 crisp 16px
    /// concave MacBook-style rounded screen corners with subtle mic-reactive and device-switch ambient glows.
    /// </summary>
    public sealed class ScreenCornersWindow : Window
    {
        private const double CornerSize = 16.0;
        private const double GlowSize = 96.0;

        private static readonly StreamGeometry TopLeftCornerGeometry = BuildTopLeftCorner();
        private static readonly StreamGeometry TopRightCornerGeometry = BuildTopRightCorner();
        private static readonly StreamGeometry BottomRightCornerGeometry = BuildBottomRightCorner();
        private static readonly StreamGeometry BottomLeftCornerGeometry = BuildBottomLeftCorner();

        private static readonly Brush OrangeGlowLeft = BuildCornerGlow(Color.FromArgb(0x52, 0xFF, 0x9F, 0x43), topLeft: true);
        private static readonly Brush OrangeGlowRight = BuildCornerGlow(Color.FromArgb(0x52, 0xFF, 0x9F, 0x43), topLeft: false);
        private static readonly Brush RedGlowLeft = BuildCornerGlow(Color.FromArgb(0x56, 0xFF, 0x45, 0x3A), topLeft: true);
        private static readonly Brush RedGlowRight = BuildCornerGlow(Color.FromArgb(0x56, 0xFF, 0x45, 0x3A), topLeft: false);
        private static readonly Brush CyanGlowLeft = BuildCornerGlow(Color.FromArgb(0x6E, 0x4C, 0xC2, 0xFF), topLeft: true);
        private static readonly Brush CyanGlowRight = BuildCornerGlow(Color.FromArgb(0x6E, 0x4C, 0xC2, 0xFF), topLeft: false);

        private readonly IAudioDeviceService? _devices;
        private readonly IMicrophoneWatcher? _micWatcher;

        private readonly Border _topLeftGlow;
        private readonly Border _topRightGlow;
        private readonly DispatcherTimer _pulseTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };

        private Brush _accentGlowLeft = CyanGlowLeft;
        private Brush _accentGlowRight = CyanGlowRight;
        private bool _pulseActive;

        public ScreenCornersWindow(IAudioDeviceService? devices = null, IMicrophoneWatcher? micWatcher = null)
        {
            _devices = devices;
            _micWatcher = micWatcher;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            UseLayoutRounding = true;
            ResizeMode = ResizeMode.NoResize;
            IsHitTestVisible = false;

            var root = new Grid
            {
                Background = Brushes.Transparent,
                IsHitTestVisible = false
            };

            // Subtle top-corner ambient glow accents (lightweight RadialGradientBrush, zero DropShadowEffect)
            _topLeftGlow = new Border
            {
                Width = GlowSize,
                Height = GlowSize,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Background = Brushes.Transparent,
                Opacity = 0,
                IsHitTestVisible = false
            };
            _topRightGlow = new Border
            {
                Width = GlowSize,
                Height = GlowSize,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Background = Brushes.Transparent,
                Opacity = 0,
                IsHitTestVisible = false
            };
            root.Children.Add(_topLeftGlow);
            root.Children.Add(_topRightGlow);

            // 4 crisp 16px concave black rounded screen corners
            root.Children.Add(CreateCornerPath(TopLeftCornerGeometry, HorizontalAlignment.Left, VerticalAlignment.Top));
            root.Children.Add(CreateCornerPath(TopRightCornerGeometry, HorizontalAlignment.Right, VerticalAlignment.Top));
            root.Children.Add(CreateCornerPath(BottomRightCornerGeometry, HorizontalAlignment.Right, VerticalAlignment.Bottom));
            root.Children.Add(CreateCornerPath(BottomLeftCornerGeometry, HorizontalAlignment.Left, VerticalAlignment.Bottom));

            Content = root;
            RefreshBounds();

            _pulseTimer.Tick += (_, _) =>
            {
                _pulseTimer.Stop();
                _pulseActive = false;
                UpdateMicGlowState();
            };

            if (_devices != null)
            {
                _devices.DeviceVolumeChanged += OnDeviceVolumeChanged;
                _devices.DefaultDeviceChanged += OnDefaultDeviceChanged;
            }
            if (_micWatcher != null)
            {
                _micWatcher.MicActiveStateChanged += OnMicStateChanged;
            }

            UpdateMicGlowState();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            nint hwnd = new WindowInteropHelper(this).Handle;
            int ex = Win32Native.GetWindowLong(hwnd, Win32Native.GWL_EXSTYLE);
            Win32Native.SetWindowLong(hwnd, Win32Native.GWL_EXSTYLE,
                ex | Win32Native.WS_EX_TOPMOST | Win32Native.WS_EX_TOOLWINDOW |
                Win32Native.WS_EX_NOACTIVATE | Win32Native.WS_EX_TRANSPARENT);
            RefreshBounds();
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            _pulseTimer.Stop();
            if (_devices != null)
            {
                _devices.DeviceVolumeChanged -= OnDeviceVolumeChanged;
                _devices.DefaultDeviceChanged -= OnDefaultDeviceChanged;
            }
            if (_micWatcher != null)
            {
                _micWatcher.MicActiveStateChanged -= OnMicStateChanged;
            }
        }

        public void Reanchor() => RefreshBounds();

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            RefreshBounds();
        }

        /// <summary>Covers the full primary screen bounds in physical pixels.</summary>
        public void RefreshBounds()
        {
            var mon = MonitorPlacementHelper.GetMonitorInfo(MonitorPlacementHelper.GetPrimaryMonitor());
            Width = mon.Bounds.Width / mon.ScaleX;
            Height = mon.Bounds.Height / mon.ScaleY;
            nint hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != 0)
            {
                MonitorPlacementHelper.PlaceWindowPhysical(hwnd, mon.Bounds.Left, mon.Bounds.Top, mon.Bounds.Width, mon.Bounds.Height, keepSize: false, noActivate: true);
            }
            else
            {
                Left = mon.Bounds.Left / mon.ScaleX;
                Top = mon.Bounds.Top / mon.ScaleY;
            }
        }

        /// <summary>Updates the ambient corner pulse glow color to match the active theme accent.</summary>
        public void ApplyAccentColor(Color accent)
        {
            var glowColor = Color.FromArgb(0x6E, accent.R, accent.G, accent.B);
            var leftBrush = BuildCornerGlow(glowColor, topLeft: true);
            var rightBrush = BuildCornerGlow(glowColor, topLeft: false);

            void Apply()
            {
                _accentGlowLeft = leftBrush;
                _accentGlowRight = rightBrush;
                if (_pulseActive)
                {
                    _topLeftGlow.Background = _accentGlowLeft;
                    _topRightGlow.Background = _accentGlowRight;
                }
            }

            if (Dispatcher.CheckAccess()) Apply();
            else Dispatcher.BeginInvoke(Apply);
        }

        /// <summary>Triggers a subtle 1.2s top-corner ambient pulse when switching audio devices or profiles.</summary>
        public void PulseAccent()
        {
            Dispatcher.BeginInvoke(() =>
            {
                _pulseActive = true;
                _pulseTimer.Stop();

                _topLeftGlow.Background = _accentGlowLeft;
                _topRightGlow.Background = _accentGlowRight;

                if (SystemParameters.ClientAreaAnimation)
                {
                    var pulse = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
                    pulse.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                    pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(220))));
                    pulse.KeyFrames.Add(new EasingDoubleKeyFrame(0.85, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(650))));
                    pulse.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1200))));
                    _topLeftGlow.Opacity = 0;
                    _topRightGlow.Opacity = 0;
                    _topLeftGlow.BeginAnimation(OpacityProperty, pulse);
                    _topRightGlow.BeginAnimation(OpacityProperty, pulse);
                }
                else
                {
                    _topLeftGlow.Opacity = 0.85;
                    _topRightGlow.Opacity = 0.85;
                }

                _pulseTimer.Start();
            });
        }

        private void OnDeviceVolumeChanged(object? sender, (string DeviceId, float Volume, bool IsMuted) e) =>
            Dispatcher.BeginInvoke(UpdateMicGlowState);

        private void OnDefaultDeviceChanged(object? sender, (string DeviceId, ERole Role) e) =>
            Dispatcher.BeginInvoke(UpdateMicGlowState);

        private void OnMicStateChanged(object? sender, bool active) =>
            Dispatcher.BeginInvoke(UpdateMicGlowState);

        private void UpdateMicGlowState()
        {
            if (_pulseActive) return;

            var input = _devices?.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                        ?? _devices?.GetDefaultDevice(EDataFlow.eCapture, ERole.eMultimedia);
            bool micMuted = input?.IsMuted == true;
            bool micActive = !micMuted && _micWatcher?.IsMicActive == true;

            if (micMuted)
            {
                _topLeftGlow.Background = RedGlowLeft;
                _topRightGlow.Background = RedGlowRight;
                AnimateGlowOpacity(0.85);
            }
            else if (micActive)
            {
                _topLeftGlow.Background = OrangeGlowLeft;
                _topRightGlow.Background = OrangeGlowRight;
                AnimateGlowOpacity(0.85);
            }
            else
            {
                AnimateGlowOpacity(0.0);
            }
        }

        private void AnimateGlowOpacity(double target)
        {
            if (!SystemParameters.ClientAreaAnimation)
            {
                _topLeftGlow.BeginAnimation(OpacityProperty, null);
                _topRightGlow.BeginAnimation(OpacityProperty, null);
                _topLeftGlow.Opacity = target;
                _topRightGlow.Opacity = target;
                return;
            }

            var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(240));
            _topLeftGlow.BeginAnimation(OpacityProperty, anim);
            _topRightGlow.BeginAnimation(OpacityProperty, anim);
        }

        private static Path CreateCornerPath(StreamGeometry geometry, HorizontalAlignment hAlign, VerticalAlignment vAlign) =>
            new()
            {
                Width = CornerSize,
                Height = CornerSize,
                Data = geometry,
                Fill = Brushes.Black,
                HorizontalAlignment = hAlign,
                VerticalAlignment = vAlign,
                SnapsToDevicePixels = true,
                IsHitTestVisible = false
            };

        private static StreamGeometry BuildTopLeftCorner()
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(0, 0), isFilled: true, isClosed: true);
                ctx.LineTo(new Point(CornerSize, 0), isStroked: false, isSmoothJoin: false);
                ctx.ArcTo(new Point(0, CornerSize), new Size(CornerSize, CornerSize), 0, false, SweepDirection.Counterclockwise, false, false);
            }
            g.Freeze();
            return g;
        }

        private static StreamGeometry BuildTopRightCorner()
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(CornerSize, 0), isFilled: true, isClosed: true);
                ctx.LineTo(new Point(CornerSize, CornerSize), isStroked: false, isSmoothJoin: false);
                ctx.ArcTo(new Point(0, 0), new Size(CornerSize, CornerSize), 0, false, SweepDirection.Counterclockwise, false, false);
            }
            g.Freeze();
            return g;
        }

        private static StreamGeometry BuildBottomRightCorner()
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(CornerSize, CornerSize), isFilled: true, isClosed: true);
                ctx.LineTo(new Point(0, CornerSize), isStroked: false, isSmoothJoin: false);
                ctx.ArcTo(new Point(CornerSize, 0), new Size(CornerSize, CornerSize), 0, false, SweepDirection.Counterclockwise, false, false);
            }
            g.Freeze();
            return g;
        }

        private static StreamGeometry BuildBottomLeftCorner()
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(0, CornerSize), isFilled: true, isClosed: true);
                ctx.LineTo(new Point(0, 0), isStroked: false, isSmoothJoin: false);
                ctx.ArcTo(new Point(CornerSize, CornerSize), new Size(CornerSize, CornerSize), 0, false, SweepDirection.Counterclockwise, false, false);
            }
            g.Freeze();
            return g;
        }

        private static RadialGradientBrush BuildCornerGlow(Color color, bool topLeft)
        {
            var origin = topLeft ? new Point(0, 0) : new Point(1, 0);
            var brush = new RadialGradientBrush
            {
                GradientOrigin = origin,
                Center = origin,
                RadiusX = 1.0,
                RadiusY = 1.0
            };
            brush.GradientStops.Add(new GradientStop(color, 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, color.R, color.G, color.B), 1.0));
            brush.Freeze();
            return brush;
        }
    }
}
