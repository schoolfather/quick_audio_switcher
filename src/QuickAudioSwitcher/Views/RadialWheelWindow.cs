using QuickAudioSwitcher.Localization;
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;

namespace QuickAudioSwitcher.Views
{
    /// <summary>
    /// The wheel: four slices around the pointer. It never takes focus. It stays open while the shortcut key is held
    /// (polled with GetAsyncKeyState, no keyboard hook), highlights the slice under the pointer, and on release reports the
    /// choice. Esc, or releasing in the middle, cancels. It cannot draw over games in exclusive fullscreen (borderless is fine).
    /// </summary>
    public sealed class RadialWheelWindow : Window
    {
        private const double Size = 340, Outer = 160, Inner = 52;
        private static readonly TimeSpan MaxOpen = TimeSpan.FromSeconds(20);
        private const int VK_ESCAPE = 0x1B;

        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);

        private readonly int _triggerVk;
        private readonly Func<RadialAction, string> _label;
        private readonly Path[] _wedges = new Path[4];
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
        private readonly DateTime _openedAt = DateTime.UtcNow;
        private POINT _center;
        private nint _targetMonitor;
        private RadialAction _hover = RadialAction.None;
        private bool _done;

        /// <summary>Raised once when the key is released over a slice (never for cancel).</summary>
        public event Action<RadialAction>? Chosen;

        public RadialWheelWindow(int triggerVirtualKey, Func<RadialAction, string> label)
        {
            _triggerVk = triggerVirtualKey;
            _label = label;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            ResizeMode = ResizeMode.NoResize;
            Width = Size;
            Height = Size;
            Content = BuildVisual();
            _timer.Tick += (_, _) => Tick();
        }

        private UIElement BuildVisual()
        {
            var canvas = new Canvas { Width = Size, Height = Size, Background = Brushes.Transparent };
            double c = Size / 2;
            string[] glyphs = ["\uE7F6", "\uE767", "\uE720", "\uE74B"];   // headphones, volume, microphone, down arrow (Segoe MDL2)
            for (int i = 0; i < 4; i++)
            {
                double start = -45 + i * 90, end = start + 90;
                var wedge = new Path { Data = Wedge(c, start + 1.5, end - 1.5), Fill = Brush("#E61F1F1F"), Stroke = Brush("#40FFFFFF"), StrokeThickness = 1 };
                _wedges[i] = wedge;
                canvas.Children.Add(wedge);

                double mid = (start + end) / 2 * Math.PI / 180, r = (Outer + Inner) / 2;
                var stack = new StackPanel { Width = 92 };
                stack.Children.Add(new TextBlock { Text = glyphs[i], FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 24, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center });
                stack.Children.Add(new TextBlock { Text = _label(RadialWheel.Layout[i]), FontSize = 12, Foreground = Brushes.White, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center });
                stack.IsHitTestVisible = false;
                Canvas.SetLeft(stack, c + r * Math.Sin(mid) - 46);
                Canvas.SetTop(stack, c - r * Math.Cos(mid) - 24);
                canvas.Children.Add(stack);
            }
            var hub = new Ellipse { Width = Inner * 2 - 8, Height = Inner * 2 - 8, Fill = Brush("#CC101010"), Stroke = Brush("#40FFFFFF"), IsHitTestVisible = false };
            Canvas.SetLeft(hub, c - hub.Width / 2);
            Canvas.SetTop(hub, c - hub.Height / 2);
            canvas.Children.Add(hub);
            return canvas;
        }

        private static Geometry Wedge(double c, double startDeg, double endDeg)
        {
            Point P(double r, double deg) { double a = deg * Math.PI / 180; return new Point(c + r * Math.Sin(a), c - r * Math.Cos(a)); }
            var fig = new PathFigure { StartPoint = P(Outer, startDeg), IsClosed = true };
            fig.Segments.Add(new ArcSegment(P(Outer, endDeg), new Size(Outer, Outer), 0, false, SweepDirection.Clockwise, true));
            fig.Segments.Add(new LineSegment(P(Inner, endDeg), true));
            fig.Segments.Add(new ArcSegment(P(Inner, startDeg), new Size(Inner, Inner), 0, false, SweepDirection.Counterclockwise, true));
            var g = new PathGeometry();
            g.Figures.Add(fig);
            g.Freeze();
            return g;
        }

        private static SolidColorBrush Brush(string hex) => (SolidColorBrush)new BrushConverter().ConvertFrom(hex)!;

        /// <summary>Opens centred on the pointer without stealing focus (resolves cursor monitor + DPI before Show).</summary>
        public void ShowAtPointer()
        {
            GetCursorPos(out _center);
            _targetMonitor = MonitorPlacementHelper.GetMonitorFromCursor();
            var mon = MonitorPlacementHelper.GetMonitorInfo(_targetMonitor);
            Left = _center.X / mon.ScaleX - Size / 2.0;
            Top = _center.Y / mon.ScaleY - Size / 2.0;
            Show();
            Reanchor();
            _timer.Start();
        }

        public void Reanchor()
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == 0) return;
            nint hMon = _targetMonitor != 0 ? _targetMonitor : MonitorPlacementHelper.GetMonitorFromCursor();
            MonitorPlacementHelper.PlaceWindowCenteredOnCursor(hwnd, hMon, _center.X, _center.Y, Size, Size, keepSize: true, noActivate: true);
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            Reanchor();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            nint hwnd = new WindowInteropHelper(this).Handle;
            int ex = Win32Native.GetWindowLong(hwnd, Win32Native.GWL_EXSTYLE);
            Win32Native.SetWindowLong(hwnd, Win32Native.GWL_EXSTYLE,
                ex | Win32Native.WS_EX_TOPMOST | Win32Native.WS_EX_TOOLWINDOW | Win32Native.WS_EX_NOACTIVATE);
            Reanchor();
        }

        private void Tick()
        {
            if (_done) return;
            if (IsDown(VK_ESCAPE) || DateTime.UtcNow - _openedAt > MaxOpen) { Finish(RadialAction.None); return; }
            if (!IsDown(_triggerVk)) { Finish(_hover); return; }

            GetCursorPos(out var p);
            var dpi = VisualTreeHelper.GetDpi(this);
            var action = RadialWheel.ActionAt(p.X - _center.X, p.Y - _center.Y, Inner * dpi.DpiScaleX);
            if (action == _hover) return;
            _hover = action;
            for (int i = 0; i < 4; i++)
                _wedges[i].Fill = Brush(RadialWheel.Layout[i] == action ? "#F00067C0" : "#E61F1F1F");
        }

        /// <summary>Highlights a slice without a pointer. Used by the snapshot tool.</summary>
        public void PreviewHover(RadialAction action)
        {
            for (int i = 0; i < 4; i++)
                _wedges[i].Fill = Brush(RadialWheel.Layout[i] == action ? "#F00067C0" : "#E61F1F1F");
        }

        private static bool IsDown(int vk) => (Win32Native.GetAsyncKeyState(vk) & 0x8000) != 0;

        private void Finish(RadialAction action)
        {
            if (_done) return;
            _done = true;
            _timer.Stop();
            Close();
            if (action != RadialAction.None) Chosen?.Invoke(action);
        }
    }
}
