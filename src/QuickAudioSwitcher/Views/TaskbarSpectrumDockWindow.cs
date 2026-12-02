using System;
using System.Linq;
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
    /// Standalone PRO Desktop Surface: Taskbar Spectrum Dock capsule (224x34) docked above the primary taskbar.
    /// Features a 16-bar live multi-band audio spectrum visualizer (30 FPS while visible),
    /// 1-click Quick Output Swap button, and Mic Mute toggle button.
    /// </summary>
    public sealed class TaskbarSpectrumDockWindow : Window
    {
        private const double DockWidth = 316;
        private const double DockHeight = 34;
        private const int BarCount = 16;
        private const double MinBarHeight = 3.0;
        private const double MaxBarHeight = 19.0;

        private static readonly double[] BandWeights =
        [
            0.48, 0.65, 0.82, 0.94,
            1.00, 0.96, 0.88, 0.92,
            0.84, 0.78, 0.86, 0.74,
            0.66, 0.58, 0.50, 0.40
        ];

        private static readonly Brush CapsuleBg = CreateSmokedGlassBg();
        private static readonly Brush CapsuleBorder = Frozen("#3CFFFFFF");
        private static readonly Brush IdleBarBrush = Frozen("#36FFFFFF");
        private static readonly Brush TextBrush = Frozen("#F2FFFFFF");
        private static readonly Brush SubtextBrush = Frozen("#A8FFFFFF");
        private static readonly Brush LiveGreen = Frozen("#FF30D158");
        private static readonly Brush LiveGreenBg = Frozen("#2430D158");
        private static readonly Brush ActiveOrange = Frozen("#FFFF9F43");
        private static readonly Brush ActiveOrangeBg = Frozen("#28FF9F43");
        private static readonly Brush MutedRed = Frozen("#FFFF453A");
        private static readonly Brush MutedRedBg = Frozen("#28FF453A");
        private static readonly Brush HoverBg = Frozen("#24FFFFFF");
        private static readonly Brush DividerBrush = Frozen("#22FFFFFF");

        private static Brush CreateSmokedGlassBg()
        {
            var b = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops = new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0xF0, 0x15, 0x19, 0x22), 0.0),
                    new GradientStop(Color.FromArgb(0xF6, 0x0A, 0x0C, 0x12), 1.0),
                }
            };
            b.Freeze();
            return b;
        }

        private Brush _accentBrush = IslandThemeEngine.CreateFrozenBrush(Color.FromRgb(0x4C, 0xC2, 0xFF));

        private readonly IAudioDeviceService _devices;
        private readonly IMicrophoneWatcher? _micWatcher;
        private readonly Action? _quickSwitchOutput;

        private readonly Border[] _bars = new Border[BarCount];
        private readonly Brush[] _barActiveBrushes = new Brush[BarCount];
        private readonly double[] _barHeights = new double[BarCount];

        private readonly Border _micPillBg;
        private readonly System.Windows.Shapes.Ellipse _micDot;
        private readonly TextBlock _micLabel;
        private readonly SymbolIcon _swapIcon;
        private readonly TextBlock _volPercentText;
        private readonly DispatcherTimer _spectrumTimer = new() { Interval = TimeSpan.FromMilliseconds(33) }; // 30 FPS

        private double _phase;

        public TaskbarSpectrumDockWindow(
            IAudioDeviceService devices,
            IMicrophoneWatcher? micWatcher = null,
            Action? quickSwitchOutput = null)
        {
            _devices = devices ?? throw new ArgumentNullException(nameof(devices));
            _micWatcher = micWatcher;
            _quickSwitchOutput = quickSwitchOutput;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            UseLayoutRounding = true;
            ResizeMode = ResizeMode.NoResize;
            Width = DockWidth;
            Height = DockHeight;

            var capsule = new Border
            {
                Width = DockWidth,
                Height = DockHeight,
                CornerRadius = new CornerRadius(17),
                Background = CapsuleBg,
                BorderBrush = CapsuleBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 0, 7, 0)
            };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // 0: Mic / LIVE chip
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // 1: Divider
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // 2: 16-bar Spectrum
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // 3: Divider
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // 4: Output Icon + Vol %

            // --- Col 0: Unified Mic / LIVE Chip (1-click Mic Mute toggle) ---
            _micDot = new System.Windows.Shapes.Ellipse
            {
                Width = 6.5,
                Height = 6.5,
                Fill = LiveGreen,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0)
            };
            _micLabel = new TextBlock
            {
                Text = Loc.Get("SpectrumDock_Live"),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextBrush,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 74,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var micInner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            micInner.Children.Add(_micDot);
            micInner.Children.Add(_micLabel);

            _micPillBg = new Border
            {
                CornerRadius = new CornerRadius(11),
                Background = LiveGreenBg,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 2.5, 8, 2.5),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = Loc.Get("SpectrumDock_MicMuteTooltip"),
                Child = micInner
            };
            _micPillBg.MouseEnter += (_, _) => _micPillBg.BorderBrush = Frozen("#55FFFFFF");
            _micPillBg.MouseLeave += (_, _) => _micPillBg.BorderBrush = Brushes.Transparent;
            _micPillBg.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                try { _devices.ToggleDefaultMicMute(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                UpdateButtonStates();
            };
            Grid.SetColumn(_micPillBg, 0);
            row.Children.Add(_micPillBg);

            // --- Col 1: Divider ---
            var div1 = new Border
            {
                Width = 1,
                Height = 15,
                Background = DividerBrush,
                Margin = new Thickness(7, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(div1, 1);
            row.Children.Add(div1);

            // --- Col 2: 16-Bar Live Multi-Band Audio Spectrum Visualizer ---
            var barsPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Height = MaxBarHeight
            };

            for (int i = 0; i < BarCount; i++)
            {
                double t = i / (double)(BarCount - 1);
                _barActiveBrushes[i] = CreateGradientBarBrush(t);
                _barHeights[i] = MinBarHeight;

                var bar = new Border
                {
                    Width = 3.5,
                    Height = MinBarHeight,
                    CornerRadius = new CornerRadius(1.75),
                    Background = IdleBarBrush,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(i == 0 ? 0 : 2.2, 0, 0, 0)
                };
                _bars[i] = bar;
                barsPanel.Children.Add(bar);
            }
            var spectrumHit = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(4, 2, 4, 2),
                Cursor = Cursors.Hand,
                ToolTip = Loc.Get("SpectrumDock_OpenFlyoutTooltip"),
                Child = barsPanel
            };
            spectrumHit.MouseEnter += (_, _) => spectrumHit.Background = Frozen("#14FFFFFF");
            spectrumHit.MouseLeave += (_, _) => spectrumHit.Background = Brushes.Transparent;
            spectrumHit.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                Application.Current?.Windows.OfType<FlyoutWindow>().FirstOrDefault()?.ToggleVisibility();
            };
            Grid.SetColumn(spectrumHit, 2);
            row.Children.Add(spectrumHit);

            // --- Col 3: Divider ---
            var div2 = new Border
            {
                Width = 1,
                Height = 15,
                Background = DividerBrush,
                Margin = new Thickness(7, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(div2, 3);
            row.Children.Add(div2);

            // --- Col 4: Output Quick-Swap & Live Volume % (Left-click: Swap Output, Right-click: Mute, Wheel: ±2%) ---
            _swapIcon = new SymbolIcon
            {
                Symbol = SymbolRegular.Headphones24,
                FontSize = 13.5,
                Foreground = _accentBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
            };
            _volPercentText = new TextBlock
            {
                Text = "50%",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextBrush,
                VerticalAlignment = VerticalAlignment.Center,
                MinWidth = 28,
                TextAlignment = TextAlignment.Right
            };
            var outInner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            outInner.Children.Add(_swapIcon);
            outInner.Children.Add(_volPercentText);

            var outBtn = CreateCapsuleButton(outInner, 58, 24, Loc.Get("SpectrumDock_OutputTooltip"));
            outBtn.Click += (_, e) =>
            {
                e.Handled = true;
                InvokeQuickOutputSwap();
                UpdateButtonStates();
            };
            outBtn.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                var output = _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);
                if (output != null)
                {
                    try { _devices.SetMasterMute(output.Id, !output.IsMuted); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    UpdateButtonStates();
                }
            };
            Grid.SetColumn(outBtn, 4);
            row.Children.Add(outBtn);

            capsule.Child = row;
            capsule.MouseWheel += OnDockMouseWheel;
            Content = capsule;

            _spectrumTimer.Tick += (_, _) => TickSpectrum();
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible)
                {
                    Reposition();
                    UpdateButtonStates();
                    if (!_spectrumTimer.IsEnabled) _spectrumTimer.Start();
                }
                else
                {
                    _spectrumTimer.Stop();
                }
            };

            Reposition();
            UpdateButtonStates();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            nint hwnd = new WindowInteropHelper(this).Handle;
            int ex = Win32Native.GetWindowLong(hwnd, Win32Native.GWL_EXSTYLE);
            Win32Native.SetWindowLong(hwnd, Win32Native.GWL_EXSTYLE,
                ex | Win32Native.WS_EX_TOPMOST | Win32Native.WS_EX_TOOLWINDOW | Win32Native.WS_EX_NOACTIVATE);
            Reposition();
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            _spectrumTimer.Stop();
        }

        /// <summary>Updates the 16-bar spectrum gradient and quick-swap icon to match the active theme accent.</summary>
        public void ApplyAccentColor(Color accent)
        {
            var accentBrush = IslandThemeEngine.CreateFrozenBrush(accent);
            var barBrushes = BuildSpectrumBrushes(accent);

            void Apply()
            {
                _accentBrush = accentBrush;
                for (int i = 0; i < BarCount; i++)
                {
                    _barActiveBrushes[i] = barBrushes[i];
                    if (_barHeights[i] > MinBarHeight + 0.5)
                    {
                        _bars[i].Background = _barActiveBrushes[i];
                    }
                }
                UpdateButtonStates();
            }

            if (Dispatcher.CheckAccess()) Apply();
            else Dispatcher.BeginInvoke(Apply);
        }

        public void Reanchor() => Reposition();

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            Reposition();
        }

        /// <summary>Docks the capsule above the Windows Taskbar on the primary monitor using physical pixels.</summary>
        public void Reposition()
        {
            nint hMon = MonitorPlacementHelper.GetPrimaryMonitor();
            var mon = MonitorPlacementHelper.GetMonitorInfo(hMon);
            int winW = Math.Max(1, (int)Math.Round(Width * mon.ScaleX));
            int winH = Math.Max(1, (int)Math.Round(Height * mon.ScaleY));
            int x = Math.Max(mon.WorkArea.Left, mon.WorkArea.Right - winW - (int)Math.Round(16.0 * mon.ScaleX));
            int y = Math.Max(mon.WorkArea.Top, mon.WorkArea.Bottom - winH - (int)Math.Round(8.0 * mon.ScaleY));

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

        private void InvokeQuickOutputSwap()
        {
            if (_quickSwitchOutput != null)
            {
                _quickSwitchOutput.Invoke();
                return;
            }

            try
            {
                var outputs = _devices.GetActiveDevices(EDataFlow.eRender).Where(d => !d.IsHidden).ToList();
                if (outputs.Count < 2) return;
                var current = _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);
                int idx = current == null ? -1 : outputs.FindIndex(d => d.Id == current.Id);
                var next = outputs[(idx + 1) % outputs.Count];
                DeviceSwitch.SetOutput(_devices, next.Id, linkCommunications: true);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void TickSpectrum()
        {
            try
            {
                var output = _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);
                float peak = (output != null && !output.IsMuted)
                    ? Math.Clamp(_devices.GetDevicePeak(output.Id), 0f, 1f)
                    : 0f;

                _phase += 0.34;
                bool hasSignal = peak > 0.008f;

                for (int i = 0; i < BarCount; i++)
                {
                    double target;
                    if (hasSignal)
                    {
                        double harmonic = 0.62
                            + 0.24 * Math.Sin(_phase + i * 0.72)
                            + 0.14 * Math.Cos(_phase * 1.45 - i * 1.15);
                        double energy = Math.Clamp(Math.Pow(peak, 0.78) * BandWeights[i] * harmonic, 0.0, 1.0);
                        target = MinBarHeight + (MaxBarHeight - MinBarHeight) * energy;
                    }
                    else
                    {
                        target = MinBarHeight;
                    }

                    double coeff = target > _barHeights[i] ? 0.48 : 0.24;
                    _barHeights[i] += (target - _barHeights[i]) * coeff;
                    if (_barHeights[i] < MinBarHeight + 0.05) _barHeights[i] = MinBarHeight;

                    _bars[i].Height = _barHeights[i];
                    _bars[i].Background = _barHeights[i] > MinBarHeight + 0.5 ? _barActiveBrushes[i] : IdleBarBrush;
                }

                UpdateButtonStates(output);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnDockMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Delta == 0) return;
            e.Handled = true;
            var output = _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);
            if (output == null) return;
            float next = Math.Clamp((output.IsMuted ? 0f : output.MasterVolume) + (e.Delta > 0 ? 0.02f : -0.02f), 0f, 1f);
            bool unmute = output.IsMuted && next > 0.001f;
            _volPercentText.Text = $"{(int)Math.Round(next * 100)}%";
            _volPercentText.Foreground = TextBrush;
            string devId = output.Id;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    if (unmute) _devices.SetMasterMute(devId, false);
                    _devices.SetMasterVolume(devId, next);
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            });
        }

        private void UpdateButtonStates(QuickAudioSwitcher.Core.Models.AudioDeviceInfo? cachedOutput = null)
        {
            var output = cachedOutput ?? _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);
            var input = _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                        ?? _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eMultimedia);

            if (output == null)
            {
                _swapIcon.Symbol = SymbolRegular.SpeakerMute24;
                _swapIcon.Foreground = IdleBarBrush;
                _volPercentText.Text = "--";
                _volPercentText.Foreground = SubtextBrush;
            }
            else
            {
                _swapIcon.Symbol = output.IsMuted
                    ? SymbolRegular.SpeakerMute24
                    : DeviceKinds.IsPersonalAudio(output) ? SymbolRegular.Headphones24 : SymbolRegular.Speaker224;
                _swapIcon.Foreground = output.IsMuted ? MutedRed : _accentBrush;
                int pct = output.IsMuted ? 0 : (int)Math.Round(Math.Clamp(output.MasterVolume, 0f, 1f) * 100);
                _volPercentText.Text = $"{pct}%";
                _volPercentText.Foreground = output.IsMuted ? MutedRed : TextBrush;
            }

            bool micMuted = input?.IsMuted == true;
            var activeProcs = _micWatcher?.ActiveMicProcesses;
            bool micRecording = !micMuted && activeProcs != null && activeProcs.Count > 0;
            if (micMuted)
            {
                _micPillBg.Background = MutedRedBg;
                _micDot.Fill = MutedRed;
                _micLabel.Text = Loc.Get("SpectrumDock_Muted");
                _micLabel.Foreground = MutedRed;
            }
            else if (micRecording)
            {
                string proc = QuickAudioSwitcher.ViewModels.MicStatusPillViewModel.CleanProcessName(activeProcs![0]);
                _micPillBg.Background = ActiveOrangeBg;
                _micDot.Fill = ActiveOrange;
                _micLabel.Text = string.IsNullOrWhiteSpace(proc) ? Loc.Get("SpectrumDock_Live") : proc;
                _micLabel.Foreground = TextBrush;
            }
            else
            {
                _micPillBg.Background = LiveGreenBg;
                _micDot.Fill = LiveGreen;
                _micLabel.Text = Loc.Get("SpectrumDock_Live");
                _micLabel.Foreground = LiveGreen;
            }
        }

        private static Brush CreateGradientBarBrush(double t)
        {
            // Smooth cyan (#38BDF8) -> sky blue (#60A5FA) -> violet (#A78BFA) across 16 bars
            byte r = (byte)(0x38 + (0xA7 - 0x38) * t);
            byte g = (byte)(0xBD + (0x8B - 0xBD) * t);
            byte b = (byte)(0xF8 + (0xFA - 0xF8) * t);
            return IslandThemeEngine.CreateFrozenBrush(Color.FromRgb(r, g, b));
        }

        private static Brush[] BuildSpectrumBrushes(Color accent)
        {
            IslandThemeEngine.RgbToHsl(accent.R / 255.0, accent.G / 255.0, accent.B / 255.0, out double h, out double s, out double l);
            double startS = Math.Clamp(s, 0.55, 0.98);
            double startL = Math.Clamp(l, 0.52, 0.72);
            double endH = (h + 42.0) % 360.0;
            double endS = Math.Clamp(startS * 0.96, 0.55, 0.95);
            double endL = Math.Clamp(startL + 0.08, 0.58, 0.78);

            Color startColor = IslandThemeEngine.HslToColor(h, startS, startL);
            Color endColor = IslandThemeEngine.HslToColor(endH, endS, endL);

            var brushes = new Brush[BarCount];
            for (int i = 0; i < BarCount; i++)
            {
                double t = i / (double)(BarCount - 1);
                byte r = (byte)Math.Round(startColor.R + (endColor.R - startColor.R) * t);
                byte g = (byte)Math.Round(startColor.G + (endColor.G - startColor.G) * t);
                byte b = (byte)Math.Round(startColor.B + (endColor.B - startColor.B) * t);
                brushes[i] = IslandThemeEngine.CreateFrozenBrush(Color.FromRgb(r, g, b));
            }
            return brushes;
        }

        private static Button CreateCapsuleButton(object content, double width, double height, string tooltip)
        {
            var template = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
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
