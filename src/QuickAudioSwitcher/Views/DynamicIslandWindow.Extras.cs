using QuickAudioSwitcher.Localization;
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;
using Wpf.Ui.Controls;
using MenuItem = System.Windows.Controls.MenuItem;

namespace QuickAudioSwitcher.Views
{
    /// <summary>
    /// Mouse gestures on the pill (wheel, middle click, right-click menu), hiding while an exclusive fullscreen
    /// app is in front (event-driven, no polling), the 5-bar spring audio visualizer &amp; level meter, and icon slide animation.
    /// </summary>
    public partial class DynamicIslandWindow
    {
        private const float WheelStep = 0.02f;                       // 2 % per notch
        private static readonly double[] VizWeights = [0.55, 0.85, 1.0, 0.78, 0.50];
        private readonly double[] _vizHeights = [4, 4, 4, 4, 4];
        private double _vizPhase;
        private bool _hiddenByUser, _tempHidden, _fullscreenSuppressed, _wasActive, _peakMonitoringRequested;
        private bool _altGhostActive;
        private bool _pillDragArmed, _pillDragMoved;
        private double _pillDragStartScreenX, _pillDragStartOffset;
        private string? _monitoredPeakDeviceId;
        private DateTime _meterQuietSinceUtc = DateTime.MinValue;
        private bool _vizBarsAtRest = true;
        private readonly DispatcherTimer _meterTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };   // 30 fps
        private readonly DispatcherTimer _altGhostTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
        private readonly DispatcherTimer _tempHideTimer = new() { Interval = TimeSpan.FromSeconds(5) };
        private nint _foregroundHook;
        private WinEventProc? _hookProc;                              // kept alive for as long as the hook exists
        private SymbolRegular? _restSymbol;

        private delegate void WinEventProc(nint hook, uint evt, nint hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min, uint max, nint mod, WinEventProc proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
        private const uint EVENT_SYSTEM_FOREGROUND = 3, WINEVENT_OUTOFCONTEXT = 0;
        private const int VK_MENU = 0x12; // Alt key

        private void InitializeExtras()
        {
            Pill.MouseWheel += OnPillWheel;
            Pill.MouseDown += OnPillMouseDown;
            Pill.PreviewMouseLeftButtonDown += OnPillHorizDragDown;
            Pill.PreviewMouseMove += OnPillHorizDragMove;
            Pill.PreviewMouseLeftButtonUp += OnPillHorizDragUp;
            Pill.ContextMenu = BuildPillMenu();
            _meterTimer.Tick += (_, _) => TickMeter();
            _altGhostTimer.Tick += (_, _) => PollAltClickThrough();
            // C-1: Do NOT start _altGhostTimer 24/7; only started on Pill.MouseEnter and stopped on MouseLeave.
            _tempHideTimer.Tick += (_, _) =>
            {
                try
                {
                    _tempHideTimer.Stop();
                    _tempHidden = false;
                    OnNowPlayingChanged();
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            };

            // Foreground changes tell us when a fullscreen app comes or goes: no timer needed.
            _hookProc = (_, _, _, _, _, _, _) => Dispatcher.BeginInvoke(UpdateFullscreenState, DispatcherPriority.Background);
            _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, _hookProc, 0, 0, WINEVENT_OUTOFCONTEXT);
            Closed += (_, _) =>
            {
                _meterTimer.Stop();
                _altGhostTimer.Stop();
                _tempHideTimer.Stop();
                SetPeakMonitoring(false);
                SetEndpointPeakMonitoring(null);
                var h = _foregroundHook;
                _foregroundHook = 0;
                if (h != 0) UnhookWinEvent(h);
            };
        }

        private void PollAltClickThrough()
        {
            try
            {
                if (_islandHwnd == nint.Zero) return;
                bool shouldGhost = IsVisible
                    && _mode is Mode.Rest or Mode.Compact or Mode.Peek or Mode.Event
                    && (Win32Native.GetAsyncKeyState(VK_MENU) & 0x8000) != 0;

                if (shouldGhost == _altGhostActive) return;
                _altGhostActive = shouldGhost;

                int ex = Win32Native.GetWindowLong(_islandHwnd, Win32Native.GWL_EXSTYLE);
                if (shouldGhost) ex |= Win32Native.WS_EX_TRANSPARENT;
                else ex &= ~Win32Native.WS_EX_TRANSPARENT;
                Win32Native.SetWindowLong(_islandHwnd, Win32Native.GWL_EXSTYLE, ex);

                Pill.BeginAnimation(OpacityProperty, new DoubleAnimation(shouldGhost ? 0.22 : 1.0, TimeSpan.FromMilliseconds(100)));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void ResetAltGhostState()
        {
            if (!_altGhostActive || _islandHwnd == nint.Zero) return;
            try
            {
                _altGhostActive = false;
                int ex = Win32Native.GetWindowLong(_islandHwnd, Win32Native.GWL_EXSTYLE);
                ex &= ~Win32Native.WS_EX_TRANSPARENT;
                Win32Native.SetWindowLong(_islandHwnd, Win32Native.GWL_EXSTYLE, ex);
                Pill.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(100)));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnPillHorizDragDown(object sender, MouseButtonEventArgs e)
        {
            if (_mode is not (Mode.Rest or Mode.Compact)) return;
            if (_altGhostActive) return;
            _pillDragArmed = true;
            _pillDragMoved = false;
            _pillDragStartScreenX = PointToScreen(e.GetPosition(this)).X;
            double rawOffset = _settings.DynamicIsland.HorizontalOffset;
            if (Math.Abs(rawOffset) > 1.0)
            {
                var mon = MonitorPlacementHelper.GetMonitorInfo(_islandHwnd != 0
                    ? MonitorPlacementHelper.GetMonitorFromWindow(_islandHwnd)
                    : MonitorPlacementHelper.GetPrimaryMonitor());
                _pillDragStartOffset = Math.Clamp(rawOffset / Math.Max(1.0, mon.WorkArea.Width / mon.ScaleX), -0.45, 0.45);
            }
            else
            {
                _pillDragStartOffset = Math.Clamp(rawOffset, -0.45, 0.45);
            }
        }

        private void OnPillHorizDragMove(object sender, MouseEventArgs e)
        {
            if (!_pillDragArmed || e.LeftButton != MouseButtonState.Pressed) return;
            double curScreenX = PointToScreen(e.GetPosition(this)).X;
            double dx = curScreenX - _pillDragStartScreenX;
            if (!_pillDragMoved)
            {
                if (Math.Abs(dx) < 6.0) return;
                _pillDragMoved = true;
                Pill.CaptureMouse();
            }

            var mon = MonitorPlacementHelper.GetMonitorInfo(_islandHwnd != 0
                ? MonitorPlacementHelper.GetMonitorFromWindow(_islandHwnd)
                : MonitorPlacementHelper.GetPrimaryMonitor());
            double ratioDelta = dx / Math.Max(1.0, mon.WorkArea.Width);
            _settings.DynamicIsland.HorizontalOffset = Math.Clamp(_pillDragStartOffset + ratioDelta, -0.45, 0.45);
            PositionTopCenter();
            e.Handled = true;
        }

        private void OnPillHorizDragUp(object sender, MouseButtonEventArgs e)
        {
            if (!_pillDragArmed) return;
            _pillDragArmed = false;
            if (_pillDragMoved)
            {
                _pillDragMoved = false;
                Pill.ReleaseMouseCapture();
                SettingsEdited?.Invoke();
                e.Handled = true; // swallow click so dragging does not open Command Center
            }
        }

        // ------------------------------------------------------------------ mouse gestures

        private void OnPillWheel(object sender, MouseWheelEventArgs e)
        {
            if (_mode == Mode.Panel || _devices == null || e.Delta == 0) return;
            var output = PeekOutput;
            if (output == null) return;
            float level = Math.Clamp(output.MasterVolume + (e.Delta > 0 ? WheelStep : -WheelStep), 0f, 1f);
            QueueIslandMasterVolume(output.Id, level, output.IsMuted && e.Delta > 0);
            e.Handled = true;
        }

        private void OnPillMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Middle || _devices == null || _mode == Mode.Panel) return;
            var output = PeekOutput;
            if (output == null) return;
            string devId = output.Id;
            bool nextMute = !output.IsMuted;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try { _devices?.SetMasterMute(devId, nextMute); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            });
            e.Handled = true;
        }

        private ContextMenu BuildPillMenu()
        {
            var menu = new ContextMenu();
            var devItem = new MenuItem { Header = Loc.Get("Island_TabAudio") };
            devItem.Click += (_, _) => OpenNotchView(NotchTab.Devices);
            var ccItem = new MenuItem { Header = Loc.Get("Island_TabControls") };
            ccItem.Click += (_, _) => OpenNotchView(NotchTab.CommandCenter);
            var calItem = new MenuItem { Header = Loc.Get("Island_TabCalendar") };
            calItem.Click += (_, _) => OpenNotchView(NotchTab.Calendar);
            var musicItem = new MenuItem { Header = Loc.Get("Island_TabMusic") };
            musicItem.Click += (_, _) => OpenNotchView(NotchTab.Media);

            var settings = new MenuItem { Header = Loc.Get("Island_OpenSettings") };
            settings.Click += (_, _) => OpenSettingsRequested?.Invoke();
            var fullSync = new MenuItem { Header = Loc.Get("Island_MenuFullSync") };
            fullSync.Click += (_, _) => PerformFullSync();
            var resetCenter = new MenuItem { Header = Loc.Get("Island_MenuResetCenter") };
            resetCenter.Click += (_, _) =>
            {
                _settings.DynamicIsland.HorizontalOffset = 0.0;
                SettingsEdited?.Invoke();
                PositionTopCenter();
            };
            var hide5s = new MenuItem { Header = Loc.Get("Island_MenuHide5s") };
            hide5s.Click += (_, _) =>
            {
                _tempHidden = true;
                _machine.Reset();
                OnNowPlayingChanged();
                _tempHideTimer.Stop();
                _tempHideTimer.Start();
            };
            var hide = new MenuItem { Header = Loc.Get("Island_MenuHideIsland") };
            hide.Click += (_, _) => { _hiddenByUser = true; _machine.Reset(); OnNowPlayingChanged(); };
            var exit = new MenuItem { Header = Loc.Get("Tray_Exit") };
            exit.Click += (_, _) => Application.Current?.Shutdown();

            menu.Items.Add(devItem);
            menu.Items.Add(ccItem);
            menu.Items.Add(calItem);
            menu.Items.Add(musicItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(fullSync);
            menu.Items.Add(resetCenter);
            menu.Items.Add(hide5s);
            menu.Items.Add(hide);
            menu.Items.Add(settings);
            menu.Items.Add(new Separator());
            menu.Items.Add(exit);
            menu.ContextMenuOpening += (_, _) =>
            {
                devItem.Header = Loc.Get("Island_TabAudio");
                ccItem.Header = Loc.Get("Island_TabControls");
                calItem.Header = Loc.Get("Island_TabCalendar");
                musicItem.Header = Loc.Get("Island_TabMusic");
                settings.Header = Loc.Get("Island_OpenSettings");
                fullSync.Header = Loc.Get("Island_MenuFullSync");
                resetCenter.Header = Loc.Get("Island_MenuResetCenter");
                resetCenter.Visibility = Math.Abs(_settings.DynamicIsland.HorizontalOffset) > 1.0 ? Visibility.Visible : Visibility.Collapsed;
                hide5s.Header = Loc.Get("Island_MenuHide5s");
                hide.Header = Loc.Get("Island_MenuHideIsland");
                exit.Header = Loc.Get("Tray_Exit");
            };
            return menu;
        }

        // ------------------------------------------------------------------ fullscreen

        /// <summary>Hides the resting pill while an exclusive fullscreen app or presentation is in front; shows it again afterwards.</summary>
        private void UpdateFullscreenState()
        {
            try
            {
                bool now = _settings.Osd.SuppressInFullscreenExclusive && FullscreenDetector.IsFullscreenAppRunning();
                if (now == _fullscreenSuppressed) return;
                _fullscreenSuppressed = now;
                if (now) _machine.Reset();
                OnNowPlayingChanged();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        /// <summary>Whether the persistent pill (rest / music) may be on screen right now.</summary>
        private bool BaseAllowed => !_hiddenByUser && !_tempHidden && !_fullscreenSuppressed;

        // ------------------------------------------------------------------ 5-bar spring visualizer & level meter

        private void SetPeakMonitoring(bool active)
        {
            if (active == _peakMonitoringRequested) return;
            _peakMonitoringRequested = active;
            if (active) _sessions?.StartPeakMonitoring();
            else _sessions?.StopPeakMonitoring();
        }

        private void SetEndpointPeakMonitoring(string? deviceId)
        {
            if (string.Equals(_monitoredPeakDeviceId, deviceId, StringComparison.OrdinalIgnoreCase)) return;
            if (_monitoredPeakDeviceId != null)
            {
                try { _devices?.StopEndpointPeakMonitoring(_monitoredPeakDeviceId); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                _monitoredPeakDeviceId = null;
            }
            if (!string.IsNullOrWhiteSpace(deviceId) && _devices != null)
            {
                try
                {
                    _devices.StartEndpointPeakMonitoring(deviceId);
                    _monitoredPeakDeviceId = deviceId;
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
        }

        private bool HasActiveAudio =>
            (_nowPlaying?.Current?.IsPlaying == true) || MicInUse;

        private readonly LoopbackSpectrumService _loopbackSpectrum = new();
        private readonly float[] _spectrumLevels = new float[LoopbackSpectrumService.BandCount];
        private readonly float[] _spectrumPeaks = new float[LoopbackSpectrumService.BandCount];
        private readonly float[] _smoothedDisplay = new float[LoopbackSpectrumService.BandCount];
        private double _wavePhase;
        private Brush? _waveFillBrush;
        private Brush? _waveStrokeBrush;
        private Color _waveBrushColor;

        private void EnsureWaveBrushes()
        {
            if (_waveFillBrush != null && _waveStrokeBrush != null && _waveBrushColor == _accentColor)
                return;

            _waveBrushColor = _accentColor;
            var brightCore = Color.FromArgb(245,
                (byte)Math.Min(255, _accentColor.R + (255 - _accentColor.R) * 0.62),
                (byte)Math.Min(255, _accentColor.G + (255 - _accentColor.G) * 0.62),
                (byte)Math.Min(255, _accentColor.B + (255 - _accentColor.B) * 0.62));
            var midAccent = Color.FromArgb(145, _accentColor.R, _accentColor.G, _accentColor.B);
            var edgeFade = Color.FromArgb(0, _accentColor.R, _accentColor.G, _accentColor.B);

            var fill = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1),
                GradientStops = new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(15, _accentColor.R, _accentColor.G, _accentColor.B), 0.0),
                    new GradientStop(midAccent, 0.5),
                    new GradientStop(Color.FromArgb(15, _accentColor.R, _accentColor.G, _accentColor.B), 1.0)
                }
            };
            fill.Freeze();
            _waveFillBrush = fill;

            var stroke = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.5),
                EndPoint = new Point(1, 0.5),
                GradientStops = new GradientStopCollection
                {
                    new GradientStop(edgeFade, 0.0),
                    new GradientStop(Color.FromArgb(215, _accentColor.R, _accentColor.G, _accentColor.B), 0.16),
                    new GradientStop(brightCore, 0.5),
                    new GradientStop(Color.FromArgb(215, _accentColor.R, _accentColor.G, _accentColor.B), 0.84),
                    new GradientStop(edgeFade, 1.0)
                }
            };
            stroke.Freeze();
            _waveStrokeBrush = stroke;
        }

        private static void AddCatmullRomSegments(PathSegmentCollection target, Point[] pts)
        {
            if (pts.Length < 2) return;
            var seg = new PolyBezierSegment();
            for (int i = 0; i < pts.Length - 1; i++)
            {
                Point p0 = pts[Math.Max(0, i - 1)];
                Point p1 = pts[i];
                Point p2 = pts[i + 1];
                Point p3 = pts[Math.Min(pts.Length - 1, i + 2)];

                // Tension 1/6 produces a velvety, oscillation-free cubic Bezier spline
                Point c1 = new(p1.X + (p2.X - p0.X) / 6.0, p1.Y + (p2.Y - p0.Y) / 6.0);
                Point c2 = new(p2.X - (p3.X - p1.X) / 6.0, p2.Y - (p3.Y - p1.Y) / 6.0);
                seg.Points.Add(c1);
                seg.Points.Add(c2);
                seg.Points.Add(p2);
            }
            target.Add(seg);
        }

        private static PathFigure BuildCatmullRomFigure(Point[] pts, bool closed = false)
        {
            var fig = new PathFigure { StartPoint = pts[0], IsClosed = closed, IsFilled = closed };
            AddCatmullRomSegments(fig.Segments, pts);
            return fig;
        }

        private void RenderSpectrumBars()
        {
            EnsureWaveBrushes();
            _loopbackSpectrum.ReadBands(_spectrumLevels, _spectrumPeaks);

            // Exclusive-mode / loopback fallback: synthesize smooth envelope from endpoint IAudioMeterInformation
            if (!_loopbackSpectrum.HasRecentAudio && _devices != null && PeekOutput is { } outDev)
            {
                float meterPeak = Math.Clamp(_devices.GetDevicePeak(outDev.Id), 0f, 1f);
                if (meterPeak > 0.01f)
                {
                    for (int i = 0; i < _spectrumLevels.Length; i++)
                    {
                        float tNorm = i / (float)(_spectrumLevels.Length - 1);
                        float shape = 0.55f + 0.45f * MathF.Sin((float)_wavePhase * 0.9f + tNorm * 8.2f);
                        _spectrumLevels[i] = Math.Clamp(meterPeak * shape * 1.15f, 0f, 1f);
                    }
                }
            }

            double w = NotchSpectrumPanel.ActualWidth > 10 ? NotchSpectrumPanel.ActualWidth : 376.0;
            double h = NotchSpectrumPanel.ActualHeight > 10 ? NotchSpectrumPanel.ActualHeight : 36.0;
            double midY = h * 0.5;
            double maxAmp = Math.Max(4.0, midY - 2.5);

            int n = LoopbackSpectrumService.BandCount;
            _wavePhase += 0.14;

            // 1. Spatial 5-tap Gaussian-like smoothing + temporal smoothing for silky curves
            var upperPts = new Point[n];
            var lowerPts = new Point[n];
            var secPts = new Point[n];

            for (int i = 0; i < n; i++)
            {
                float b0 = _spectrumLevels[Math.Max(0, i - 2)];
                float b1 = _spectrumLevels[Math.Max(0, i - 1)];
                float b2 = _spectrumLevels[i];
                float b3 = _spectrumLevels[Math.Min(n - 1, i + 1)];
                float b4 = _spectrumLevels[Math.Min(n - 1, i + 2)];
                float spatial = b0 * 0.10f + b1 * 0.22f + b2 * 0.36f + b3 * 0.22f + b4 * 0.10f;

                float t = i / (float)(n - 1);
                // Smooth Hann-like edge taper so wave starts & ends gracefully at zero
                float edgeEnv = MathF.Sin(t * MathF.PI);
                edgeEnv = MathF.Pow(edgeEnv, 0.72f);

                // Subtle organic ripple modulated by real audio energy
                float ripple = 0.88f + 0.12f * MathF.Sin((float)_wavePhase + t * 9.5f);
                float target = Math.Clamp(spatial * edgeEnv * ripple, 0f, 1f);

                _smoothedDisplay[i] = target > _smoothedDisplay[i]
                    ? _smoothedDisplay[i] * 0.28f + target * 0.72f
                    : _smoothedDisplay[i] * 0.76f + target * 0.24f;

                double x = t * w;
                double amp = 1.0 + _smoothedDisplay[i] * (maxAmp - 1.0);
                // Asymmetric organic wave modulation so upper & lower crests breathe naturally
                double sway = Math.Sin(_wavePhase * 0.75 + t * 5.2) * (1.2 + _smoothedDisplay[i] * 2.2);
                upperPts[i] = new Point(x, Math.Clamp(midY - amp + sway * 0.35, 1.5, midY - 0.5));
                lowerPts[i] = new Point(x, Math.Clamp(midY + amp + sway * 0.35, midY + 0.5, h - 1.5));

                double secAmp = (0.55 + 0.45 * Math.Cos(_wavePhase * 1.15 + t * 7.4)) * amp * 0.72;
                secPts[i] = new Point(x, Math.Clamp(midY - secAmp * Math.Sin(_wavePhase * 0.6 + t * 6.2), 2.0, h - 2.0));
            }

            // Build upper + reversed lower closed ribbon directly (never reuse owned PathSegments across figures!)
            var lowerRev = new Point[n];
            for (int i = 0; i < n; i++) lowerRev[i] = lowerPts[n - 1 - i];

            var ribbonFig = new PathFigure { StartPoint = upperPts[0], IsClosed = true, IsFilled = true };
            AddCatmullRomSegments(ribbonFig.Segments, upperPts);
            ribbonFig.Segments.Add(new LineSegment(lowerRev[0], false));
            AddCatmullRomSegments(ribbonFig.Segments, lowerRev);

            var ribbonGeo = new PathGeometry();
            ribbonGeo.Figures.Add(ribbonFig);
            ribbonGeo.Freeze();

            var upperGeo = new PathGeometry();
            upperGeo.Figures.Add(BuildCatmullRomFigure(upperPts));
            upperGeo.Freeze();

            var lowerGeo = new PathGeometry();
            lowerGeo.Figures.Add(BuildCatmullRomFigure(lowerPts));
            lowerGeo.Freeze();

            var secGeo = new PathGeometry();
            secGeo.Figures.Add(BuildCatmullRomFigure(secPts));
            secGeo.Freeze();

            WaveGlowPath.Fill = _accentBrush;
            WaveGlowPath.Data = ribbonGeo;
            WaveFillPath.Fill = _waveFillBrush;
            WaveFillPath.Data = ribbonGeo;
            WaveUpperStrokePath.Stroke = _waveStrokeBrush;
            WaveUpperStrokePath.Data = upperGeo;
            WaveLowerStrokePath.Stroke = _waveStrokeBrush;
            WaveLowerStrokePath.Data = lowerGeo;
            WaveSecondaryPath.Stroke = _waveStrokeBrush;
            WaveSecondaryPath.Data = secGeo;
        }

        private void ResetSpectrumBars()
        {
            Array.Clear(_smoothedDisplay, 0, _smoothedDisplay.Length);
            double w = NotchSpectrumPanel.ActualWidth > 10 ? NotchSpectrumPanel.ActualWidth : 376.0;
            double midY = (NotchSpectrumPanel.ActualHeight > 10 ? NotchSpectrumPanel.ActualHeight : 36.0) * 0.5;
            var flat = new LineGeometry(new Point(0, midY), new Point(w, midY));
            flat.Freeze();

            WaveGlowPath.Data = null;
            WaveFillPath.Data = null;
            WaveSecondaryPath.Data = null;
            WaveUpperStrokePath.Stroke = _waveStrokeBrush ?? _accentBrush;
            WaveUpperStrokePath.Data = flat;
            WaveLowerStrokePath.Data = null;
        }

        private bool IsAudioCompactVisible =>
            IsIslandEnabled && IsVisible && _mode == Mode.Panel && _activeTab == NotchTab.Devices && !_audioTabState.IsExpanded;

        private bool IsAudioDetailVisible =>
            IsIslandEnabled && IsVisible && _mode == Mode.Panel && _activeTab == NotchTab.Devices && _audioTabState.IsExpanded;

        private void UpdateMeterTimer()
        {
            if (_displayPaused || _isClosed)
            {
                _loopbackSpectrum.Stop();
                SetPeakMonitoring(false);
                SetEndpointPeakMonitoring(null);
                StopDetailRowPeakMonitoring();
                if (_meterTimer.IsEnabled) _meterTimer.Stop();
                return;
            }

            bool isPlayingMedia = _nowPlaying?.Current?.IsPlaying == true;
            bool spectrumActive = IsIslandEnabled && IsVisible && _mode == Mode.Panel &&
                                  _activeTab == NotchTab.Media && HasActiveMedia && isPlayingMedia;
            if (spectrumActive) _loopbackSpectrum.Start();
            else _loopbackSpectrum.Stop();

            bool mixerActive = IsIslandEnabled && IsVisible && _mode == Mode.Panel &&
                               _activeTab == NotchTab.CommandCenter && _appMixerOpen && _sessions != null;
            SetPeakMonitoring(mixerActive);

            bool audioCompactActive = IsAudioCompactVisible;
            bool audioDetailActive = IsAudioDetailVisible;
            if (audioDetailActive) StartDetailRowPeakMonitoring();
            else StopDetailRowPeakMonitoring();

            bool mediaAnimating = IsIslandEnabled && IsVisible &&
                                  (_mode == Mode.Media ||
                                   (_mode == Mode.Panel && _activeTab == NotchTab.Media && HasActiveMedia && isPlayingMedia) ||
                                   (_mode == Mode.Compact && HasActiveAudio));
            bool restLevelActive = IsIslandEnabled && IsVisible && _mode == Mode.Rest &&
                                   ((_settings.DynamicIsland.ShowLevelMeter && HasActiveAudio) ||
                                    (HasActiveMedia && isPlayingMedia));

            bool want = mixerActive || mediaAnimating || restLevelActive || audioCompactActive || audioDetailActive;
            if (want)
            {
                _meterQuietSinceUtc = DateTime.MinValue;
                var output = PeekOutput;
                SetEndpointPeakMonitoring((mediaAnimating || restLevelActive || audioCompactActive) ? output?.Id : null);
                if (!_meterTimer.IsEnabled) _meterTimer.Start();
            }
            else
            {
                SetEndpointPeakMonitoring(null);
                if (_meterTimer.IsEnabled)
                {
                    _meterTimer.Stop();
                    RestMeter.Width = 0;
                    AudioCompactMeterFill.Width = 0;
                    ResetVisualizerBars();
                    ResetSpectrumBars();
                    ResetMixerPeakBars();
                    ResetDetailMeterBars();
                }
            }
        }

        private void ResetDetailMeterBars()
        {
            foreach (var entry in _detailMeterBars)
            {
                entry.Bar.Width = 0;
            }
        }

        private void ResetMixerPeakBars()
        {
            foreach (var tile in _mixerTiles.Values)
            {
                tile.PeakLevel = 0;
                tile.PeakBar.Width = 0;
            }
        }

        private void ResetVisualizerBars()
        {
            for (int i = 0; i < 5; i++) _vizHeights[i] = 4;
            _vizBarsAtRest = false; // force one write to reset visual height
            ApplyVisualizerHeights();
            _vizBarsAtRest = true;
        }

        private void ApplyVisualizerHeights()
        {
            bool allAtRest = true;
            for (int i = 0; i < 5; i++)
            {
                if (Math.Abs(_vizHeights[i] - 3.5) > 0.08 && Math.Abs(_vizHeights[i] - 4.0) > 0.08)
                {
                    allAtRest = false;
                    break;
                }
            }
            if (allAtRest && _vizBarsAtRest) return;
            _vizBarsAtRest = allAtRest;

            Border[] restBars = [RestViz0, RestViz1, RestViz2, RestViz3, RestViz4];
            Border[] compactBars = [CompactViz0, CompactViz1, CompactViz2, CompactViz3, CompactViz4];
            for (int i = 0; i < 5; i++)
            {
                double h = _vizHeights[i];
                restBars[i].Height = h;
                compactBars[i].Height = h;
            }
        }

        private void ApplyVisualizerAccentBrush(Brush brush)
        {
            Border[] restBars = [RestViz0, RestViz1, RestViz2, RestViz3, RestViz4];
            Border[] compactBars = [CompactViz0, CompactViz1, CompactViz2, CompactViz3, CompactViz4];
            for (int i = 0; i < 5; i++)
            {
                restBars[i].Background = brush;
                compactBars[i].Background = brush;
            }
        }

        private void TickMeter()
        {
            try
            {
                if (_displayPaused || _isClosed)
                {
                    UpdateMeterTimer();
                    return;
                }

                bool mixerActive = IsIslandEnabled && IsVisible && _mode == Mode.Panel &&
                                   _activeTab == NotchTab.CommandCenter && _appMixerOpen && _sessions != null;
                bool audioCompactActive = IsAudioCompactVisible;
                bool audioDetailActive = IsAudioDetailVisible;
                bool visualActive = IsIslandEnabled && IsVisible &&
                                    (_mode == Mode.Media ||
                                     (_mode == Mode.Panel && _activeTab == NotchTab.Media && HasActiveMedia) ||
                                     (_mode == Mode.Compact && HasActiveAudio) ||
                                     (_mode == Mode.Rest && ((_settings.DynamicIsland.ShowLevelMeter && HasActiveAudio) ||
                                                             (HasActiveMedia && _nowPlaying?.Current?.IsPlaying == true))));

                if (!mixerActive && !visualActive && !audioCompactActive && !audioDetailActive)
                {
                    UpdateMeterTimer();
                    return;
                }

                if (audioDetailActive && _devices != null && _detailMeterBars.Count > 0)
                {
                    foreach (var entry in _detailMeterBars)
                    {
                        double hostW = entry.Host.ActualWidth > 0 ? entry.Host.ActualWidth : 120.0;
                        float devPeak = Math.Clamp(_devices.GetDevicePeak(entry.DeviceId), 0f, 1f);
                        double targetW = devPeak * hostW;
                        double prevW = double.IsFinite(entry.Bar.Width) ? entry.Bar.Width : 0;
                        double smoothW = prevW + (targetW - prevW) * 0.42;
                        entry.Bar.Width = double.IsFinite(smoothW) && smoothW >= 0.4 ? Math.Min(hostW, smoothW) : 0;
                    }
                }

                if (audioCompactActive && _devices != null)
                {
                    var compactOut = PeekOutput;
                    if (compactOut != null && !compactOut.IsMuted && AudioCompactVolTrack.ActualWidth > 0)
                    {
                        SetEndpointPeakMonitoring(compactOut.Id);
                        float cPeak = Math.Clamp(_devices.GetDevicePeak(compactOut.Id), 0f, 1f);
                        double targetW = cPeak * AudioCompactVolTrack.ActualWidth;
                        double prevW = double.IsFinite(AudioCompactMeterFill.Width) ? AudioCompactMeterFill.Width : 0;
                        double smoothW = prevW + (targetW - prevW) * 0.42;
                        AudioCompactMeterFill.Width = double.IsFinite(smoothW) && smoothW >= 0.4 ? Math.Min(AudioCompactVolTrack.ActualWidth, smoothW) : 0;
                    }
                    else
                    {
                        AudioCompactMeterFill.Width = 0;
                    }
                }
                else
                {
                    AudioCompactMeterFill.Width = 0;
                }

                if (mixerActive && _mixerTiles.Count > 0)
                {
                    var sessions = _sessions!.GetActiveSessions();
                    foreach (var s in sessions)
                    {
                        if (_mixerTiles.TryGetValue(s.GroupKey, out var tile))
                        {
                            double maxPeakW = tile.TrackHost.ActualWidth > 0 ? tile.TrackHost.ActualWidth : 300.0;
                            float p = tile.IsMuted ? 0f : Math.Clamp(s.PeakValue, 0f, 1f);
                            double targetW = p * maxPeakW;
                            tile.PeakLevel += (targetW - tile.PeakLevel) * 0.45;
                            tile.PeakBar.Width = double.IsFinite(tile.PeakLevel) && tile.PeakLevel >= 0.5 ? tile.PeakLevel : 0;
                            tile.PeakBar.Background = p > 0.85f ? Orange : Green;
                        }
                    }
                }

                if (!visualActive) return;

                var output = PeekOutput;
                SetEndpointPeakMonitoring(output?.Id);
                float peak = (_devices != null && output != null)
                    ? Math.Clamp(_devices.GetDevicePeak(output.Id), 0f, 1f)
                    : 0f;

                if (_mode == Mode.Rest && _settings.DynamicIsland.ShowLevelMeter && !HasActiveMedia && !_hoverTelemetryActive)
                {
                    double meterW = peak * RestTrack.ActualWidth;
                    RestMeter.Width = double.IsFinite(meterW) && meterW >= 0 ? meterW : 0;
                }
                else
                {
                    RestMeter.Width = 0;
                }

                bool playing = _nowPlaying?.Current?.IsPlaying == true;
                double energy = Math.Max(peak, playing ? 0.22 : 0.0);
                _vizPhase += 0.35;
                for (int i = 0; i < 5; i++)
                {
                    double osc = 0.72 + 0.28 * Math.Sin(_vizPhase + i * 1.25);
                    double target = energy > 0.01
                        ? 3.5 + 11.5 * Math.Clamp(energy * VizWeights[i] * osc, 0.0, 1.0)
                        : 3.5;
                    double nextH = _vizHeights[i] + (target - _vizHeights[i]) * 0.35;
                    _vizHeights[i] = double.IsFinite(nextH) ? Math.Clamp(nextH, 3.0, 16.0) : 4.0;
                }
                ApplyVisualizerHeights();

                if (_mode == Mode.Panel && _activeTab == NotchTab.Media && HasActiveMedia && playing)
                {
                    RenderSpectrumBars();
                }
                else
                {
                    ResetSpectrumBars();
                }

                // C-1: If silent and not playing media or mixing or inspecting Audio tab meters, settle for <= 300ms then stop timer + peak monitoring
                if (!mixerActive && !audioCompactActive && !audioDetailActive && !playing && energy <= 0.01)
                {
                    if (_meterQuietSinceUtc == DateTime.MinValue)
                    {
                        _meterQuietSinceUtc = DateTime.UtcNow;
                    }
                    else if ((DateTime.UtcNow - _meterQuietSinceUtc).TotalMilliseconds >= 300.0)
                    {
                        _meterTimer.Stop();
                        SetEndpointPeakMonitoring(null);
                        RestMeter.Width = 0;
                        ResetVisualizerBars();
                    }
                }
                else
                {
                    _meterQuietSinceUtc = DateTime.MinValue;
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        // ------------------------------------------------------------------ icon slide

        /// <summary>Sets the resting icon; when the device (and so the symbol) changes, the old one slides up and the new one in from below.</summary>
        private void SetRestIcon(SymbolRegular symbol)
        {
            bool animate = SystemParameters.ClientAreaAnimation && _restSymbol.HasValue && _restSymbol != symbol && IsVisible && Pill.Opacity > 0.5;
            _restSymbol = symbol;
            if (!animate) { RestIcon.Symbol = symbol; return; }

            var move = new TranslateTransform();
            RestIcon.RenderTransform = move;
            var up = new DoubleAnimation(0, -9, TimeSpan.FromMilliseconds(90)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(90));
            up.Completed += (_, _) =>
            {
                RestIcon.Symbol = symbol;
                move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(9, 0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                RestIcon.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
            };
            move.BeginAnimation(TranslateTransform.YProperty, up);
            RestIcon.BeginAnimation(OpacityProperty, fade);
        }
    }
}
