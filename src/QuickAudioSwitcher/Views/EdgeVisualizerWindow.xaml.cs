using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;

namespace QuickAudioSwitcher.Views
{
    /// <summary>
    /// Full-width click-through (<c>WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE</c>)
    /// ultra-slim Liquid Glass edge visualizer anchored to the Top or Bottom monitor edge.
    /// Uses GPU-composited <see cref="ScaleTransform.ScaleY"/> bars (zero <c>Height</c> animation)
    /// and a 20fps <see cref="DispatcherTimer"/> that automatically stops when silent, hidden,
    /// Game Mode suspended, Presentation Privacy active, or Battery Saver active.
    /// </summary>
    public partial class EdgeVisualizerWindow : Window, IDisposable
    {
        private const int BarCount = 48;
        private const int TimerIntervalMs = 50; // 20fps
        private const double BarBaseHeightDip = 26.0;
        private const double MinScaleY = 0.05;
        private const double MaxScaleY = 1.0;
        private const float SilenceThreshold = 0.002f;
        private const int SilentTicksBeforeStop = 30; // ~1.5s at 20fps
        private const int BatteryCheckIntervalTicks = 40; // ~2s at 20fps

        private readonly AppSettings? _settings;
        private readonly DispatcherTimer _timer;
        private readonly Border[] _bars = new Border[BarCount];
        private readonly ScaleTransform[] _barScales = new ScaleTransform[BarCount];
        private readonly double[] _barValues = new double[BarCount];
        private readonly double[] _barWeights = new double[BarCount];

        private Func<float>? _peakValueProvider;
        private Color _accentColor;
        private float _pushedPeak;
        private long _lastPushedPeakTicks;
        private double _phase;
        private int _silentTicks;
        private int _batteryCheckCountdown;
        private string _edgePosition = "Bottom";

        private bool _isEnabled;
        private bool _isGameModeSuspended;
        private bool _isPrivacyActive;
        private bool _isBatterySaverSuspended;
        private bool _isBandVisible;
        private bool _isClosed;
        private bool _disposed;

        /// <summary>True when the Edge Visualizer is enabled.</summary>
        public bool IsVisualizerEnabled => _isEnabled;

        /// <summary>True while the 20fps animation <see cref="DispatcherTimer"/> is actively ticking.</summary>
        public bool IsTimerRunning => _timer.IsEnabled;

        /// <summary>True while suspended due to Fullscreen Game Mode.</summary>
        public bool IsGameModeSuspended => _isGameModeSuspended;

        /// <summary>True while suspended due to Presentation Privacy.</summary>
        public bool IsPresentationPrivacyActive => _isPrivacyActive;

        /// <summary>True while paused due to Windows Battery Saver.</summary>
        public bool IsBatterySaverSuspended => _isBatterySaverSuspended;

        /// <summary>Current screen edge anchor (<c>"Bottom"</c> or <c>"Top"</c>).</summary>
        public string EdgePosition => _edgePosition;

        /// <summary>Current bar tint color.</summary>
        public Color CurrentAccentColor => _accentColor;

        public EdgeVisualizerWindow(AppSettings? settings = null, Func<float>? peakValueProvider = null)
        {
            _settings = settings;
            _peakValueProvider = peakValueProvider;
            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();

            _accentColor = AlbumArtColorExtractor.GetFallbackAccent(ThemeManager.IsDarkTheme);
            BuildBars();
            ApplyAccentColorCore(_accentColor);

            string initialPos = _settings?.DeskVisuals?.EdgeVisualizerPosition ?? "Bottom";
            ApplyPositionCore(initialPos);

            _timer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(TimerIntervalMs)
            };
            _timer.Tick += OnVisualizerTick;

            Loaded += OnWindowLoaded;
            Closed += OnWindowClosed;
            ThemeManager.ThemeChanged += OnThemeChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }

        /// <summary>Enables or disables the Edge Visualizer. Stops the timer immediately when disabled.</summary>
        public void SetEnabled(bool enabled)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                _isEnabled = enabled;
                RefreshActiveState();
            });
        }

        /// <summary>Anchors the Edge Visualizer to <c>"Top"</c> or <c>"Bottom"</c>.</summary>
        public void SetPosition(string position)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                ApplyPositionCore(position);
                if (IsVisible)
                {
                    PositionOnMonitorEdge();
                }
            });
        }

        /// <summary>Sets the visualizer accent tint color (e.g. extracted from album art).</summary>
        public void SetAccentColor(Color color)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                _accentColor = color;
                ApplyAccentColorCore(color);
            });
        }

        /// <summary>Sets or replaces the optional pull-based peak level provider.</summary>
        public void SetPeakValueProvider(Func<float>? peakValueProvider)
        {
            _peakValueProvider = peakValueProvider;
        }

        /// <summary>
        /// Pushes the latest audio peak level (0..1). Wakes the 20fps timer automatically when sound
        /// resumes and the visualizer is enabled and not suspended.
        /// </summary>
        public void UpdatePeakLevel(float peak)
        {
            float clamped = float.IsNaN(peak) || float.IsInfinity(peak) ? 0f : Math.Clamp(peak, 0f, 1f);
            _pushedPeak = clamped;
            _lastPushedPeakTicks = Environment.TickCount64;

            if (clamped > SilenceThreshold && _isEnabled && !_isGameModeSuspended && !_isPrivacyActive && !_isClosed && !_disposed)
            {
                RunOnUiThread(() =>
                {
                    if (_isClosed || _disposed) return;
                    if (!_isEnabled || _isGameModeSuspended || _isPrivacyActive) return;
                    if (CheckBatterySaver()) return;
                    _silentTicks = 0;
                    EnsureShownAndTicking();
                });
            }
        }

        /// <summary>Suspends or resumes the visualizer for Fullscreen Game Mode.</summary>
        public void SetGameModeSuspended(bool inGameMode)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                _isGameModeSuspended = inGameMode;
                RefreshActiveState();
            });
        }

        /// <summary>Suspends or resumes the visualizer for Presentation Privacy.</summary>
        public void SetPresentationPrivacyActive(bool isPrivate)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                _isPrivacyActive = isPrivate;
                RefreshActiveState();
            });
        }

        /// <summary>Re-anchors the visualizer across the primary monitor's active work-area edge.</summary>
        public void Reanchor()
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed || !IsVisible) return;
                PositionOnMonitorEdge();
            });
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            ApplyExtendedWindowStyles();
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            if (_isClosed || _disposed || !IsVisible) return;
            PositionOnMonitorEdge();
        }

        private void BuildBars()
        {
            BarsHost.Columns = BarCount;
            BarsHost.Children.Clear();

            double mid = (BarCount - 1) * 0.5;
            for (int i = 0; i < BarCount; i++)
            {
                double distFromCenter = Math.Abs(i - mid) / mid;
                _barWeights[i] = Math.Max(0.28, 1.0 - (distFromCenter * distFromCenter * 0.65));

                var scale = new ScaleTransform(1.0, MinScaleY);
                var bar = new Border
                {
                    Height = BarBaseHeightDip,
                    Margin = new Thickness(1.5, 0, 1.5, 0),
                    CornerRadius = new CornerRadius(2),
                    VerticalAlignment = VerticalAlignment.Bottom,
                    RenderTransformOrigin = new Point(0.5, 1.0),
                    RenderTransform = scale,
                    IsHitTestVisible = false
                };

                _bars[i] = bar;
                _barScales[i] = scale;
                _barValues[i] = MinScaleY;
                BarsHost.Children.Add(bar);
            }
        }

        private void ApplyPositionCore(string position)
        {
            bool isTop = string.Equals(position, "Top", StringComparison.OrdinalIgnoreCase);
            _edgePosition = isTop ? "Top" : "Bottom";

            GlowBandBrush.StartPoint = new Point(0, isTop ? 0 : 1);
            GlowBandBrush.EndPoint = new Point(0, isTop ? 1 : 0);
            AccentHairline.VerticalAlignment = isTop ? VerticalAlignment.Top : VerticalAlignment.Bottom;

            var barAlign = isTop ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            var origin = new Point(0.5, isTop ? 0.0 : 1.0);
            for (int i = 0; i < BarCount; i++)
            {
                _bars[i].VerticalAlignment = barAlign;
                _bars[i].RenderTransformOrigin = origin;
            }
        }

        private void ApplyAccentColorCore(Color color)
        {
            var barBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1)
            };
            barBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0xE8, color.R, color.G, color.B), 0.0));
            barBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x88, color.R, color.G, color.B), 1.0));
            barBrush.Freeze();

            for (int i = 0; i < BarCount; i++)
            {
                _bars[i].Background = barBrush;
            }

            var lineBrush = new SolidColorBrush(color);
            lineBrush.Freeze();
            AccentHairline.Background = lineBrush;
            GlowEdgeStop.Color = Color.FromArgb(0x36, color.R, color.G, color.B);
        }

        private void ApplyExtendedWindowStyles()
        {
            try
            {
                nint hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == nint.Zero) return;

                int exStyle = Win32Native.GetWindowLong(hwnd, Win32Native.GWL_EXSTYLE);
                exStyle |= Win32Native.WS_EX_TRANSPARENT |
                           Win32Native.WS_EX_TOOLWINDOW |
                           Win32Native.WS_EX_NOACTIVATE |
                           Win32Native.WS_EX_TOPMOST;
                Win32Native.SetWindowLong(hwnd, Win32Native.GWL_EXSTYLE, exStyle);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            ApplyExtendedWindowStyles();
            PositionOnMonitorEdge();
        }

        private void PositionOnMonitorEdge()
        {
            try
            {
                nint hMon = MonitorPlacementHelper.GetPrimaryMonitor();
                var mon = MonitorPlacementHelper.GetMonitorInfo(hMon);

                double workLeftDip = mon.WorkArea.Left / mon.ScaleX;
                double workTopDip = mon.WorkArea.Top / mon.ScaleY;
                double workWidthDip = mon.WorkArea.Width / mon.ScaleX;
                double workBottomDip = mon.WorkArea.Bottom / mon.ScaleY;
                double hDip = Height > 0 ? Height : 34.0;

                Left = workLeftDip;
                Width = Math.Max(100.0, workWidthDip);
                Top = string.Equals(_edgePosition, "Top", StringComparison.OrdinalIgnoreCase)
                    ? workTopDip
                    : Math.Max(workTopDip, workBottomDip - hDip);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnThemeChanged(object? sender, bool isDark)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                ApplyAccentColorCore(_accentColor);
            });
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            RunOnUiThread(() =>
            {
                if (_isClosed || _disposed) return;
                CheckBatterySaver();
                RefreshActiveState();
            });
        }

        private bool CheckBatterySaver()
        {
            bool active = false;
            try { active = Win32Native.IsBatterySaverActive(); }
            catch { active = false; }

            _isBatterySaverSuspended = active;
            return active;
        }

        private void RefreshActiveState()
        {
            if (_isClosed || _disposed)
            {
                StopAndHideImmediately();
                return;
            }

            bool batterySaver = CheckBatterySaver();
            if (!_isEnabled || _isGameModeSuspended || _isPrivacyActive || batterySaver)
            {
                StopAndHideImmediately();
                return;
            }

            float currentPeak = SamplePeak();
            if (currentPeak > SilenceThreshold)
            {
                _silentTicks = 0;
                EnsureShownAndTicking();
            }
            else if (!_timer.IsEnabled)
            {
                FadeBand(visible: false);
            }
        }

        private void EnsureShownAndTicking()
        {
            if (_isClosed || _disposed) return;

            if (!IsLoaded)
            {
                PositionOnMonitorEdge();
                Show();
                ApplyExtendedWindowStyles();
            }
            else if (Visibility != Visibility.Visible)
            {
                PositionOnMonitorEdge();
                Visibility = Visibility.Visible;
            }

            FadeBand(visible: true);

            if (!_timer.IsEnabled)
            {
                _batteryCheckCountdown = BatteryCheckIntervalTicks;
                _timer.Start();
            }
        }

        private float SamplePeak()
        {
            float pulled = 0f;
            if (_peakValueProvider != null)
            {
                try { pulled = Math.Clamp(_peakValueProvider(), 0f, 1f); }
                catch { pulled = 0f; }
            }

            long ageMs = Environment.TickCount64 - _lastPushedPeakTicks;
            float pushed = ageMs <= 250 ? _pushedPeak : 0f;
            return Math.Max(pulled, pushed);
        }

        private void OnVisualizerTick(object? sender, EventArgs e)
        {
            if (_isClosed || _disposed || !_isEnabled || _isGameModeSuspended || _isPrivacyActive || !IsVisible)
            {
                StopAndHideImmediately();
                return;
            }

            if (--_batteryCheckCountdown <= 0)
            {
                _batteryCheckCountdown = BatteryCheckIntervalTicks;
                if (CheckBatterySaver())
                {
                    StopAndHideImmediately();
                    return;
                }
            }

            float peak = SamplePeak();
            if (peak <= SilenceThreshold)
            {
                _silentTicks++;
                if (_silentTicks >= SilentTicksBeforeStop)
                {
                    StopTimerAndResetBars();
                    FadeBand(visible: false);
                    return;
                }
            }
            else
            {
                _silentTicks = 0;
            }

            double energy = peak > SilenceThreshold ? Math.Sqrt(peak) : 0.0;
            _phase += 0.34;

            for (int i = 0; i < BarCount; i++)
            {
                double wave = 0.45 + 0.55 * Math.Abs(Math.Sin(_phase + (i * 0.42)));
                double ripple = 0.72 + 0.28 * Math.Sin((_phase * 1.4) - (i * 0.23));
                double target = peak > SilenceThreshold
                    ? MinScaleY + ((MaxScaleY - MinScaleY) * energy * wave * ripple * _barWeights[i])
                    : MinScaleY;

                double current = _barValues[i];
                double smoothed = target > current
                    ? current + ((target - current) * 0.52)
                    : current + ((target - current) * 0.24);

                double clamped = Math.Clamp(smoothed, MinScaleY, MaxScaleY);
                _barValues[i] = clamped;
                _barScales[i].ScaleY = clamped;
            }
        }

        private void FadeBand(bool visible)
        {
            if (_isBandVisible == visible) return;
            _isBandVisible = visible;

            bool reduceMotion = WindowBackdropHelper.ShouldReduceMotion(_settings?.General);
            double targetOpacity = visible ? 1.0 : 0.0;
            var duration = TimeSpan.FromMilliseconds(reduceMotion ? 80 : (visible ? 180 : 260));

            var anim = new DoubleAnimation(RootGrid.Opacity, targetOpacity, duration)
            {
                EasingFunction = new CubicEase { EasingMode = visible ? EasingMode.EaseOut : EasingMode.EaseIn }
            };
            if (!visible)
            {
                anim.Completed += (_, _) =>
                {
                    if (_isClosed || _disposed || _isBandVisible) return;
                    try
                    {
                        if (IsLoaded && Visibility == Visibility.Visible)
                        {
                            Visibility = Visibility.Hidden;
                        }
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogSwallowed(ex);
                    }
                };
            }
            RootGrid.BeginAnimation(OpacityProperty, anim);
        }

        private void StopTimerAndResetBars()
        {
            if (_timer.IsEnabled)
            {
                _timer.Stop();
            }

            for (int i = 0; i < BarCount; i++)
            {
                _barValues[i] = MinScaleY;
                _barScales[i].ScaleY = MinScaleY;
            }
        }

        private void StopAndHideImmediately()
        {
            StopTimerAndResetBars();
            _isBandVisible = false;
            try
            {
                RootGrid.BeginAnimation(OpacityProperty, null);
                RootGrid.Opacity = 0.0;
                if (IsLoaded && Visibility == Visibility.Visible)
                {
                    Visibility = Visibility.Hidden;
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void RunOnUiThread(Action action)
        {
            if (_disposed) return;
            if (Dispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                try { Dispatcher.BeginInvoke(action); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
        }

        private void CleanupResources()
        {
            _isClosed = true;
            _disposed = true;
            _timer.Stop();
            _timer.Tick -= OnVisualizerTick;

            Loaded -= OnWindowLoaded;
            Closed -= OnWindowClosed;
            ThemeManager.ThemeChanged -= OnThemeChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _peakValueProvider = null;

            try { RootGrid.BeginAnimation(OpacityProperty, null); }
            catch { }
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            CleanupResources();
        }

        public void Dispose()
        {
            if (_disposed) return;
            if (Dispatcher.CheckAccess())
            {
                CleanupResources();
                try { Close(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
            else
            {
                try
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        CleanupResources();
                        try { Close(); }
                        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    });
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            }
        }
    }
}
