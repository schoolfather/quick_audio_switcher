using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Localization;
using QuickAudioSwitcher.Tests.Mocks;
using QuickAudioSwitcher.ViewModels;
using QuickAudioSwitcher.Views;

namespace QuickAudioSwitcher.Tests.Snapshots
{
    /// <summary>
    /// Renders the real app windows with mock audio data to PNG files, so UI changes can be reviewed
    /// without a running app or real audio devices.
    ///
    ///   QuickAudioSwitcher.Tests.exe --snapshots &lt;outDir&gt; [--only flyout,settings,...]
    ///
    /// Produces &lt;name&gt;_&lt;theme&gt;_&lt;lang&gt;.png for Dark/Light x en/vi.
    /// </summary>
    public static class UiSnapshotRunner
    {
        private static string _theme = "Dark";

        public static int Run(string outDir, string? only)
        {
            Directory.CreateDirectory(outDir);
            int exit = 0;
            var thread = new Thread(() =>
            {
                try
                {
                    exit = RunOnSta(outDir, only);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(ex);
                    exit = 1;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            return exit;
        }

        private static int RunOnSta(string outDir, string? only)
        {
            // Never instantiate QuickAudioSwitcher.App here: its constructor queues OnStartup, which would
            // start the real app (and talk to an already running instance). Load only its resources.
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/QuickAudioSwitcher;component/Themes/AppResources.xaml", UriKind.Absolute)
            });

            var targets = new Dictionary<string, Func<Window>>(StringComparer.OrdinalIgnoreCase)
            {
                ["flyout"] = CreateFlyout,
                ["settings"] = () => CreateSettings(SettingsTab.General),
                ["settings-hotkeys"] = () => CreateSettings(SettingsTab.Hotkeys),
                ["settings-devices"] = () => CreateSettings(SettingsTab.Devices),
                ["settings-profiles"] = () => CreateSettings(SettingsTab.ProfilesAndRules),
                ["profile-editor"] = () => CreateSettings(SettingsTab.ProfilesAndRules, w => w.ViewModel.ProfilesAndRulesTab.EditProfileCommand.Execute("p_game")),
                ["rule-editor"] = () => CreateSettings(SettingsTab.ProfilesAndRules, w => w.ViewModel.ProfilesAndRulesTab.EditRuleCommand.Execute("r1")),
                ["rule-editor-time"] = () => CreateSettings(SettingsTab.ProfilesAndRules, w => w.ViewModel.ProfilesAndRulesTab.EditRuleCommand.Execute("r3")),
                ["paywall"] = () => new PaywallWindow(new MockLicenseService(LicenseStatus.Free)),
                ["onboarding-1"] = () => CreateOnboarding(1),
                ["onboarding-2"] = () => CreateOnboarding(2),
                ["onboarding-3"] = () => CreateOnboarding(3),
                ["palette"] = () =>
                {
                    var L = QuickAudioSwitcher.Localization.Loc.Instance;
                    var vm = new CommandPaletteViewModel(
                    [
                        new CommandPaletteItem(QuickAudioSwitcher.Localization.Loc.Format("Palette_OutputTo", "Speakers (Realtek(R) Audio)"), QuickAudioSwitcher.Localization.Loc.Get("Palette_KindOutput") + " · " + QuickAudioSwitcher.Localization.Loc.Get("Palette_Current"), Wpf.Ui.Controls.SymbolRegular.Speaker224, () => { }),
                        new CommandPaletteItem(QuickAudioSwitcher.Localization.Loc.Format("Palette_OutputTo", "WH-1000XM5"), QuickAudioSwitcher.Localization.Loc.Get("Palette_KindOutput"), Wpf.Ui.Controls.SymbolRegular.Headphones24, () => { }),
                        new CommandPaletteItem(QuickAudioSwitcher.Localization.Loc.Format("Palette_Profile", "Gaming"), QuickAudioSwitcher.Localization.Loc.Get("Palette_KindProfile"), Wpf.Ui.Controls.SymbolRegular.Flash24, () => { }),
                        new CommandPaletteItem(QuickAudioSwitcher.Localization.Loc.Get("Settings_FocusTitle"), QuickAudioSwitcher.Localization.Loc.Get("Palette_KindAction"), Wpf.Ui.Controls.SymbolRegular.SpeakerMute24, () => { }),
                    ]);
                    return new CommandPaletteWindow(vm);
                },
                ["osd"] = CreateOsd,
                ["osd-info"] = () =>
                {
                    var osd = new OsdOverlayWindow(new AppSettings());
                    osd.ShowInfo(QuickAudioSwitcher.Localization.Loc.Get("Osd_Ready"), Wpf.Ui.Controls.SymbolRegular.Headphones24);
                    return osd;
                },
                ["micpill"] = CreateMicPill,
                ["dialog-volume"] = () => new NoticeDialog(new DialogOptions
                {
                    Title = Loc.Get("VolMem_NoticeTitle"), Message = Loc.Get("VolMem_NoticeText"),
                    Buttons = System.Windows.MessageBoxButton.YesNo, Icon = Wpf.Ui.Controls.SymbolRegular.ShieldCheckmark24,
                    PrimaryText = Loc.Get("VolMem_KeepOn"), SecondaryText = Loc.Get("VolMem_TurnOff"),
                }),
                ["dialog-trial"] = () => new NoticeDialog(new DialogOptions
                {
                    Title = Loc.Get("Trial_OfferTitle"), Message = Loc.Format("Trial_OfferMessage", 30),
                    Buttons = System.Windows.MessageBoxButton.YesNo, Icon = Wpf.Ui.Controls.SymbolRegular.Premium24,
                    PrimaryText = Loc.Get("Trial_OfferStart"), SecondaryText = Loc.Get("Common_NotNow"),
                }),
                ["dialog-error"] = () => new NoticeDialog(new DialogOptions
                {
                    Title = Loc.Get("Common_Error"), Message = Loc.Format("SettingsVm_ImportFailed", "Unexpected end of file"),
                    Buttons = System.Windows.MessageBoxButton.OK, Image = System.Windows.MessageBoxImage.Error,
                }),
                ["dialog-confirm"] = () => new NoticeDialog(new DialogOptions
                {
                    Title = Loc.Get("SettingsWin_UnsavedTitle"), Message = Loc.Get("SettingsWin_UnsavedPrompt"),
                    Buttons = System.Windows.MessageBoxButton.YesNoCancel, Image = System.Windows.MessageBoxImage.Question,
                }),
                ["island-volume"] = () => CreateIsland(i => i.ShowVolume("Speakers", 62, false)),
                ["island-device"] = () => CreateIsland(i => i.ShowDeviceSwitch("WH-1000XM5", true)),
                ["island-mic"] = () => CreateIsland(i => i.ShowMicMute(true)),
                ["island-compact"] = () => CreateIsland(null, playing: true),
                ["island-media"] = () => CreateIsland(i => i.ExpandMedia(), playing: true),
                ["island-mic"] = () => CreateIsland(null, micApp: "zoom.exe"),
                ["island-compact-mic"] = () => CreateIsland(null, playing: true, micApp: "zoom.exe"),
                ["island-battery"] = () => CreateIsland(i => i.ShowDeviceSwitch("WH-1000XM5", true, 80)),
                ["island-rest-minimal"] = () => CreateIsland(i => { i.AttachDeviceService(CreateDevices()); i.Refresh(); }, style: "minimal"),
                ["island-compact-minimal"] = () => CreateIsland(null, playing: true, style: "minimal"),
                ["island-panel-minimal"] = () => CreateIsland(i => { i.AttachDeviceService(CreateDevices()); i.Refresh(); i.ExpandPanel(); }, style: "minimal"),
                ["island-controls-minimal"] = () => CreateIsland(i => { i.AttachDeviceService(CreateDevices()); i.Refresh(); i.ExpandPanel(); }, playing: true, style: "minimal", tab: "Controls"),
                ["island-controls"] = () => CreateIsland(i => { i.AttachDeviceService(CreateDevices()); i.Refresh(); i.ExpandPanel(); }, playing: true, style: "glass", tab: "Controls"),
                ["island-calendar-minimal"] = () => CreateIsland(i => { i.AttachDeviceService(CreateDevices()); i.Refresh(); i.ExpandPanel(); }, playing: true, style: "minimal", tab: "Calendar"),
                ["island-calendar"] = () => CreateIsland(i => { i.AttachDeviceService(CreateDevices()); i.Refresh(); i.ExpandPanel(); }, playing: true, style: "glass", tab: "Calendar"),
                ["island-music-minimal"] = () => CreateIsland(i => { i.AttachDeviceService(CreateDevices()); i.Refresh(); i.ExpandPanel(); }, playing: true, style: "minimal", tab: "Media"),
                ["island-music"] = () => CreateIsland(i => { i.AttachDeviceService(CreateDevices()); i.Refresh(); i.ExpandPanel(); }, playing: true, style: "glass", tab: "Media"),
                ["island-rest"] = () => CreateIsland(i => { i.AttachDeviceService(CreateDevices()); i.Refresh(); }),
                ["island-peek"] = () => CreateIsland(i => { i.AttachDeviceService(CreateDevices()); i.Refresh(); i.ExpandPeek(); }),
                ["island-panel"] = () => CreateIsland(i => { i.AttachDeviceService(CreateDevices()); i.Refresh(); i.ExpandPanel(); }),
                ["radial"] = () => { var w = new RadialWheelWindow(0x52, a => Loc.Get(a switch { RadialAction.Headphones => "Radial_Headphones", RadialAction.Speakers => "Radial_Speakers", RadialAction.MicMute => "Radial_MicMute", _ => "Radial_AppDown" })); w.PreviewHover(RadialAction.Headphones); return w; },
                ["island-plug"] = () => CreateIsland(i => { i.AttachDeviceService(CreateDevices()); i.ShowPlugged("AirPods Pro", "{ap}", EDataFlow.eRender); }),
            };
            var selected = only?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            int failures = 0;
            foreach (var (name, factory) in targets)
            {
                if (selected != null && Array.IndexOf(selected, name) < 0) continue;
                foreach (var theme in new[] { "Dark", "Light" })
                {
                    foreach (var lang in new[] { "en-US", "vi-VN" })
                    {
                        string file = Path.Combine(outDir, $"{name}_{theme.ToLowerInvariant()}_{lang[..2]}.png");
                        try
                        {
                            Loc.Instance.SetLanguage(lang);
                            _theme = theme;
                            QuickAudioSwitcher.Services.ThemeManager.ApplyTheme(theme);
                            var window = factory();
                            string afterCreate = Loc.Instance.Culture.Name;
                            RenderToPng(window, file);
                            if (afterCreate != lang || Loc.Instance.Culture.Name != lang)
                                Console.WriteLine($"  [diag] {name} {lang}: after create={afterCreate}, after render={Loc.Instance.Culture.Name}");
                            Console.WriteLine($"  wrote {file}");
                        }
                        catch (Exception ex)
                        {
                            failures++;
                            Console.Error.WriteLine($"  FAILED {name} {theme} {lang}: {ex}");
                        }
                    }
                }
            }
            return failures == 0 ? 0 : 1;
        }

        // ---------- sample data ----------

        private static MockAudioDeviceService CreateDevices()
        {
            var devices = new MockAudioDeviceService();
            devices.AddDevice(new AudioDeviceInfo("{spk}", "Speakers (Realtek(R) Audio)", "Speakers (Realtek(R) Audio)",
                EDataFlow.eRender, DeviceState.Active, true, true, 0.62f, false, false, null, "Speaker"));
            devices.AddDevice(new AudioDeviceInfo("{bt}", "WH-1000XM5", "WH-1000XM5",
                EDataFlow.eRender, DeviceState.Active, false, false, 0.40f, false, false, null, "Headphones",
                IsBluetooth: true, BatteryLevelPercent: 80));
            devices.AddDevice(new AudioDeviceInfo("{tv}", "LG TV (NVIDIA High Definition Audio)", "LG TV (NVIDIA High Definition Audio)",
                EDataFlow.eRender, DeviceState.Active, false, false, 1.0f, false, false, null, "Speaker"));
            devices.AddDevice(new AudioDeviceInfo("{mic}", "Microphone (Shure MV7)", "Microphone (Shure MV7)",
                EDataFlow.eCapture, DeviceState.Active, true, true, 0.85f, false, false, null, "Microphone"));
            devices.AddDevice(new AudioDeviceInfo("{cam}", "Webcam Microphone (Logitech C920)", "Webcam Microphone (Logitech C920)",
                EDataFlow.eCapture, DeviceState.Active, false, false, 0.7f, false, false, null, "Microphone"));
            return devices;
        }

        private static MockAudioSessionService CreateSessions()
        {
            var sessions = new MockAudioSessionService();
            sessions.AddSession("spotify", 4100, "Spotify", 0.55f);
            sessions.AddSession("discord", Environment.ProcessId, "Discord", 0.80f); // a real pid, so the row shows a real icon
            sessions.AddSession("chrome", 4300, "Google Chrome", 0.35f, isMuted: true);
            sessions.SetSessionPeakValue("spotify", 0.6f);
            sessions.SetSessionPeakValue("discord", 0.2f);
            return sessions;
        }

        private static Window CreateFlyout()
        {
            var devices = CreateDevices();
            var sessions = CreateSessions();
            var settings = new AppSettings();
            var vm = new FlyoutViewModel(devices, sessions, new MockAudioRoutingService(),
                new MockLicenseService(LicenseStatus.Free), null, settings);
            vm.Refresh();
            return new FlyoutWindow(vm, new MockLicenseService(LicenseStatus.Free), settings);
        }

        private static Window CreateSettings(SettingsTab tab, Action<SettingsWindow>? afterOpen = null)
        {
            string dir = Path.Combine(Path.GetTempPath(), "qas_snapshot_" + Guid.NewGuid().ToString("N"));
            var settingsMgr = new SettingsManager(dir);
            var s = settingsMgr.CurrentSettings;
            s.General.Theme = _theme; // the window re-applies the saved theme when it loads
            s.Profiles =
            [
                new AudioProfile { Id = "p_game", Name = "Gaming", Icon = "Headset", IsDefault = true, Description = "Headset + Shure MV7" },
                new AudioProfile { Id = "p_work", Name = "Meetings", Icon = "Speaker", Description = "Speakers + webcam mic" },
            ];
            s.AutoSwitchRules =
            [
                new AutoSwitchRule { Id = "r1", Name = "Valorant", Priority = 1,
                    Triggers = new RuleTriggers { ProcessNames = ["valorant.exe"] }, Actions = new RuleActions { ApplyProfileId = "p_game" } },
                new AutoSwitchRule { Id = "r2", Name = "Zoom calls", Priority = 2,
                    Triggers = new RuleTriggers { TriggerOnMicActive = true }, Actions = new RuleActions { ApplyProfileId = "p_work" } },
                new AutoSwitchRule { Id = "r3", Name = "Quiet nights", Priority = 3,
                    Triggers = new RuleTriggers { UseTimeWindow = true, TimeStartHour = 22, TimeEndHour = 7 }, Actions = new RuleActions { ApplyProfileId = "p_work" } },
            ];
            settingsMgr.SaveSettings(s);

            var devices = CreateDevices();
            var profiles = new ProfileManager(settingsMgr, devices);
            var rules = new AutoSwitchRuleEngine(profiles, settingsMgr);
            var license = new MockLicenseService(afterOpen == null ? LicenseStatus.Free : LicenseStatus.ProLifetime);
            var window = new SettingsWindow(settingsMgr, devices, profiles, rules, license);
            window.SelectTab(tab);
            afterOpen?.Invoke(window);
            return window;
        }

        private sealed class NoopStartupService : IStartupService
        {
            public bool IsStartWithWindowsEnabled() => true;
            public void SetStartWithWindows(bool enable) { }
        }

        private static Window CreateOnboarding(int step)
        {
            string dir = Path.Combine(Path.GetTempPath(), "qas_snapshot_" + Guid.NewGuid().ToString("N"));
            var settingsMgr = new SettingsManager(dir);
            settingsMgr.CurrentSettings.General.Theme = _theme;
            var window = new OnboardingWindow(settingsMgr, new NoopStartupService());
            window.ShowStep(step);
            return window;
        }

        private sealed class FakeMicWatcher : QuickAudioSwitcher.Core.Services.IMicrophoneWatcher
        {
            public bool IsRunning => true;
            public bool IsMicActive { get; set; }
            public IReadOnlyList<string> ActiveMicProcesses { get; set; } = [];
            public event EventHandler<bool>? MicActiveStateChanged { add { } remove { } }
            public void Start() { }
            public void Stop() { }
            public void Dispose() { }
        }

        /// <summary>A small gradient "album cover" as PNG bytes.</summary>
        private static byte[] MakeCoverArt()
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var bg = new LinearGradientBrush(Color.FromRgb(0xFF, 0x5E, 0x62), Color.FromRgb(0x6A, 0x11, 0xCB), 45);
                dc.DrawRectangle(bg, null, new Rect(0, 0, 128, 128));
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), null, new Point(64, 64), 34, 34);
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x2B, 0x10, 0x55)), null, new Point(64, 64), 12, 12);
            }
            var bmp = new RenderTargetBitmap(128, 128, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }

        private static Window CreateIsland(Action<DynamicIslandWindow>? show, bool playing = false, string? micApp = null, string style = "glass", string tab = "Devices")
        {
            var settings = new AppSettings();
            settings.DynamicIsland.Enabled = true;
            settings.DynamicIsland.VisualStyle = style;
            settings.DynamicIsland.DefaultExpandedTab = tab;
            var nowPlaying = new Mocks.MockNowPlayingService();
            // Set before the window exists so no queued change notification can override the state we pose below.
            if (playing)
                nowPlaying.Set(new QuickAudioSwitcher.Services.NowPlayingInfo(
                    "Blinding Lights", "The Weeknd", "Spotify", true, true, true,
                    MakeCoverArt(), TimeSpan.FromSeconds(225), TimeSpan.FromSeconds(72), DateTime.UtcNow, true));
            var mic = micApp == null ? null : new FakeMicWatcher { IsMicActive = true, ActiveMicProcesses = [micApp] };
            var island = new DynamicIslandWindow(settings, new MockLicenseService(LicenseStatus.ProLifetime), nowPlaying, mic);
            if (playing || micApp != null) island.Refresh();
            show?.Invoke(island);
            return island;
        }

        private static Window CreateOsd()
        {
            var osd = new OsdOverlayWindow(new AppSettings());
            osd.ShowVolume("Spotify", 55, false);
            return osd;
        }

        private static Window CreateMicPill()
        {
            string dir = Path.Combine(Path.GetTempPath(), "qas_snapshot_" + Guid.NewGuid().ToString("N"));
            var settingsMgr = new SettingsManager(dir);
            var devices = CreateDevices();
            var vm = new MicStatusPillViewModel(devices, new MicrophoneWatcher(devices), settingsMgr);
            return new MicStatusPillWindow(vm);
        }

        // ---------- rendering ----------

        private static void RenderToPng(Window window, string file)
        {
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -32000;
            window.Top = -32000;
            window.Show();
            DoEvents();
            if (window is DynamicIslandWindow island)
            {
                island.SkipAnimations();
                // A VisualBrush stretches to the bounds of what is drawn; give the transparent canvas a faint fill so the
                // snapshot keeps the island's real size and position instead of zooming in on the pill.
                if (island.Content is System.Windows.Controls.Panel canvas)
                    canvas.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            }
            // Overlays fade in from Opacity 0; snapshot them fully visible.
            if (window.FindName("RootBorder") is UIElement fading)
            {
                fading.BeginAnimation(UIElement.OpacityProperty, null);
                fading.Opacity = 1;
            }
            window.UpdateLayout();

            var root = (FrameworkElement)(window.Content as UIElement ?? throw new InvalidOperationException("Window has no content"));
            double w = Math.Ceiling(root.ActualWidth > 0 ? root.ActualWidth : window.ActualWidth);
            double h = Math.Ceiling(root.ActualHeight > 0 ? root.ActualHeight : window.ActualHeight);
            if (w <= 0 || h <= 0) throw new InvalidOperationException($"Nothing to render ({w}x{h})");

            // QAS_SNAPSHOT_SCALE=3 gives crisp images for promotional screenshots (default 1.5).
            double scale = double.TryParse(Environment.GetEnvironmentVariable("QAS_SNAPSHOT_SCALE"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var envScale) && envScale is >= 1 and <= 4 ? envScale : 1.5;
            var bmp = new RenderTargetBitmap((int)(w * scale), (int)(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);

            // Paint the window background first (acrylic/mica is not captured by RenderTargetBitmap).
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var bg = window.Background is SolidColorBrush { Color.A: > 0 } b ? b
                       : (Application.Current.TryFindResource("ThemeWindowBackground") as Brush ?? Brushes.Black);
                dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
                dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, w, h));
            }
            bmp.Render(dv);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = File.Create(file))
            {
                encoder.Save(fs);
            }

            window.Close();
        }

        private static void DoEvents()
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
    }
}
