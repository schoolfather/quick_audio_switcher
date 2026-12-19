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
using QuickAudioSwitcher.Services;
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
                ["flyout-apps"] = CreateFlyoutApps,
                ["flyout-focus"] = CreateFlyoutFocus,
                ["bt-popup"] = CreateBtPopup,
                ["mini-pill"] = CreateMiniPill,
                ["settings"] = () => CreateSettings(SettingsTab.General),
                ["settings-hotkeys"] = () => CreateSettings(SettingsTab.Hotkeys),
                ["settings-audio"] = () => CreateSettings(SettingsTab.AudioRouting),
                ["settings-automation"] = () => CreateSettings(SettingsTab.Automation),
                ["profile-editor"] = () => CreateSettings(SettingsTab.Automation, w => w.ViewModel.ProfilesAndRulesTab.EditProfileCommand.Execute("p_game")),
                ["rule-editor"] = () => CreateSettings(SettingsTab.Automation, w => w.ViewModel.ProfilesAndRulesTab.EditRuleCommand.Execute("r1")),
                ["rule-editor-time"] = () => CreateSettings(SettingsTab.Automation, w => w.ViewModel.ProfilesAndRulesTab.EditRuleCommand.Execute("r3")),
                ["paywall"] = () => new PaywallWindow(new MockLicenseService(LicenseStatus.Free)),
                ["onboarding-1"] = () => CreateOnboarding(1),
                ["onboarding-2"] = () => CreateOnboarding(2),
                ["onboarding-3"] = () => CreateOnboarding(3),
                ["osd"] = CreateOsd,
                ["osd-info"] = () =>
                {
                    var osd = new OsdOverlayWindow(new AppSettings());
                    osd.ShowInfo(QuickAudioSwitcher.Localization.Loc.Get("Osd_Ready"), Wpf.Ui.Controls.SymbolRegular.Headphones24);
                    return osd;
                },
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
            var license = new MockLicenseService(LicenseStatus.ProLifetime);
            var vm = new FlyoutViewModel(devices, sessions, new MockAudioRoutingService(),
                license, null, settings);
            var np = new MockNowPlayingService();
            np.Set(new NowPlayingInfo("Midnight City", "M83", "Spotify", true, true, true));
            vm.AttachNowPlaying(np);
            vm.Refresh();
            return new FlyoutWindow(vm, license, settings);
        }

        private static Window CreateFlyoutApps()
        {
            var devices = CreateDevices();
            var sessions = new MockAudioSessionService();
            sessions.AddSession("spotify", 4100, "Spotify", 0.72f);
            sessions.AddSession("discord", Environment.ProcessId, "Discord", 0.85f);
            sessions.AddSession("chrome", 4300, "Google Chrome", 0.45f);
            sessions.AddSession("valorant", 4400, "VALORANT", 0.90f);
            sessions.AddSession("obs64", 4500, "OBS Studio", 0.60f);
            sessions.SetSessionPeakValue("spotify", 0.55f);
            sessions.SetSessionPeakValue("discord", 0.30f);
            sessions.SetSessionPeakValue("valorant", 0.75f);
            var settings = new AppSettings();
            settings.General.PinnedMixerApps.Add("discord");
            var license = new MockLicenseService(LicenseStatus.ProLifetime);
            var focusMixer = new AppFocusMixerService(sessions);
            var vm = new FlyoutViewModel(devices, sessions, new MockAudioRoutingService(),
                license, null, settings, appFocusMixer: focusMixer);
            vm.Refresh();
            vm.ActiveTabIndex = 1;
            focusMixer.ToggleFocus("discord", "Discord");
            vm.RefreshSessions();
            var win = new FlyoutWindow(vm, license, settings);
            return win;
        }

        private static Window CreateFlyoutFocus()
        {
            var devices = CreateDevices();
            var sessions = CreateSessions();
            var settingsMgr = new SettingsManager(Path.Combine(Path.GetTempPath(), "qas_snap_focus_" + Guid.NewGuid().ToString("N")));
            var settings = settingsMgr.CurrentSettings;
            settings.Soundscape.Enabled = true;
            settings.Soundscape.RainVolume = 0.55;
            settings.Soundscape.BrownVolume = 0.40;
            settings.Soundscape.Gamma40HzVolume = 0.25;
            settings.Soundscape.EnableOscillation = true;
            settings.Soundscape.TaskHeadline = "Deep Work Sprint";
            settings.HearingSafety.EnableMaxVolumeCap = true;
            settings.HearingSafety.MaxVolumeCapPercent = 85;
            var license = new MockLicenseService(LicenseStatus.ProLifetime);
            var vm = new FlyoutViewModel(devices, sessions, new MockAudioRoutingService(),
                license, null, settings);
            var soundscape = new AmbientSoundscapeService(settingsMgr, enableAudioOutput: false);
            var hearing = new HearingSafetyService(devices, settingsMgr, license);
            var soundboard = new SoundboardService(settingsMgr, devices, soundscapeService: soundscape, licenseService: license, playClipHandler: (_, _) => { }, stopAllHandler: () => { });
            vm.AttachFocusServices(soundscape, hearing);
            vm.AttachSoundboardService(soundboard);
            vm.Refresh();
            vm.ActiveTabIndex = 2;
            return new FlyoutWindow(vm, license, settings);
        }

        private static Window CreateBtPopup()
        {
            var settings = new AppSettings();
            var win = new BluetoothConnectPopupWindow(settings);
            win.ShowPreview();
            return win;
        }

        private static Window CreateMiniPill()
        {
            var settings = new AppSettings();
            settings.DeskVisuals.EnableMiniNowPlayingPill = true;
            var np = new MockNowPlayingService();
            np.Set(new NowPlayingInfo("Midnight City", "M83", "Spotify", true, true, true));
            var win = new MiniNowPlayingPillWindow(settings, np);
            win.SetEnabled(true);
            return win;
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

        private static Window CreateOsd()
        {
            var osd = new OsdOverlayWindow(new AppSettings());
            osd.ShowVolume("Spotify", 55, false);
            return osd;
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
            // Overlays fade in from Opacity 0; snapshot them fully visible.
            foreach (var elemName in new[] { "RootBorder", "RootCard", "RootPillBorder" })
            {
                if (window.FindName(elemName) is UIElement fading)
                {
                    fading.BeginAnimation(UIElement.OpacityProperty, null);
                    fading.Opacity = 1;
                }
            }
            if (window.FindName("TxtPrice") is System.Windows.Controls.TextBlock txtPrice &&
                txtPrice.Text.Contains("Loading", StringComparison.OrdinalIgnoreCase))
            {
                txtPrice.Text = "$4.99";
            }
            window.UpdateLayout();

            var root = (FrameworkElement)(window.Content as UIElement ?? throw new InvalidOperationException("Window has no content"));
            double w = Math.Ceiling(root.ActualWidth > 0 ? root.ActualWidth : window.ActualWidth);
            double h = Math.Ceiling(root.ActualHeight > 0 ? root.ActualHeight : window.ActualHeight);
            if (w <= 0 || h <= 0) throw new InvalidOperationException($"Nothing to render ({w}x{h})");

            // QAS_SNAPSHOT_SCALE=3 gives crisp images for promotional screenshots (default 1.5).
            double scale = double.TryParse(Environment.GetEnvironmentVariable("QAS_SNAPSHOT_SCALE"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var envScale) && envScale is >= 1 and <= 4 ? envScale : 1.5;
            var bmp = new RenderTargetBitmap((int)(w * scale), (int)(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);

            // Paint the window background first (acrylic/mica is not captured by RenderTargetBitmap),
            // except for floating transparent-window shells when QAS_SNAPSHOT_TRANSPARENT=1.
            bool keepTransparent = string.Equals(Environment.GetEnvironmentVariable("QAS_SNAPSHOT_TRANSPARENT"), "1", StringComparison.Ordinal);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                if (!keepTransparent)
                {
                    var bg = window.Background is SolidColorBrush { Color.A: > 0 } b ? b
                           : (Application.Current.TryFindResource("ThemeWindowBackground") as Brush ?? Brushes.Black);
                    dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
                }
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
