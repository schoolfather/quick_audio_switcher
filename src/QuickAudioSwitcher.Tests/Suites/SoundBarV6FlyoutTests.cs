using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Tests.Harness;
using QuickAudioSwitcher.Tests.Mocks;
using QuickAudioSwitcher.ViewModels;
using QuickAudioSwitcher.Views;

namespace QuickAudioSwitcher.Tests.Suites
{
    public sealed class SoundBarV6FlyoutTests : ITestSuite
    {
        public string Name => "SoundBarV6Flyout";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("Test_V610_FlyoutViewModel_SubPageNavigation_AndBack", Test_V610_FlyoutViewModel_SubPageNavigation_AndBack);
            registry.Add("Test_V610_FlyoutViewModel_SmartWheel_AdjustsMasterAndSession_WithAutoUnmute", Test_V610_FlyoutViewModel_SmartWheel_AdjustsMasterAndSession_WithAutoUnmute);
            registry.Add("Test_V610_FlyoutWindow_360px_SlideSubPages_AndConditionalNowPlaying_STA", Test_V610_FlyoutWindow_360px_SlideSubPages_AndConditionalNowPlaying_STA);
        }

        private static void Test_V610_FlyoutViewModel_SubPageNavigation_AndBack()
        {
            var devices = new MockAudioDeviceService();
            var sessions = new MockAudioSessionService();
            var vm = new FlyoutViewModel(devices, sessions, new MockAudioRoutingService(), dispatcher: a => a());

            Assert.AreEqual(FlyoutSubPage.Main, vm.ActiveSubPage);
            Assert.IsTrue(vm.IsOnMainSheet);
            Assert.IsFalse(vm.NavigateBack(), "NavigateBack on Main must return false.");

            vm.NavigateToSubPage(FlyoutSubPage.Devices);
            Assert.AreEqual(FlyoutSubPage.Devices, vm.ActiveSubPage);
            Assert.IsTrue(vm.IsOnSubPage);
            Assert.IsTrue(vm.IsDevicesSubPage);

            // Clicking the same sub-page toggles cleanly back to Main
            vm.NavigateToSubPage(FlyoutSubPage.Devices);
            Assert.AreEqual(FlyoutSubPage.Main, vm.ActiveSubPage);

            vm.NavigateToSubPage(FlyoutSubPage.EqProfile);
            Assert.IsTrue(vm.IsEqProfileSubPage);
            Assert.IsTrue(vm.NavigateBack(), "NavigateBack from sub-page must return true.");
            Assert.AreEqual(FlyoutSubPage.Main, vm.ActiveSubPage);

            vm.Dispose();
        }

        private static void Test_V610_FlyoutViewModel_SmartWheel_AdjustsMasterAndSession_WithAutoUnmute()
        {
            var devices = new MockAudioDeviceService();
            devices.AddDevice(new AudioDeviceInfo("{spk}", "HyperX Cloud III", "HyperX Cloud III", EDataFlow.eRender, DeviceState.Active, true, true, 0.50f, true, false, null, "Headset"));
            var sessions = new MockAudioSessionService();
            sessions.AddSession("discord", 2001, "discord.exe", volume: 0.20f, isMuted: true);

            var vm = new FlyoutViewModel(devices, sessions, new MockAudioRoutingService(), dispatcher: a => a());
            vm.Refresh();

            Assert.NotNull(vm.ActiveOutputDevice, "ActiveOutputDevice must point to default render device.");
            Assert.IsTrue(vm.ActiveOutputDevice!.IsMuted);
            Assert.IsTrue(vm.AdjustMasterVolumeDelta(2));
            Assert.IsFalse(vm.ActiveOutputDevice.IsMuted, "Scrolling up must auto-unmute master.");
            Assert.IsTrue(Math.Abs(vm.ActiveOutputDevice.MasterVolumePercent - 52) <= 1.1);

            Assert.IsTrue(vm.AdjustMasterVolumeDelta(200));
            Assert.IsTrue(Math.Abs(vm.ActiveOutputDevice.MasterVolumePercent - 100) <= 0.1, "Master must clamp at 100%.");

            Assert.IsTrue(vm.AdjustSessionVolumeDelta("discord", 2));
            var discord = vm.Sessions[0];
            Assert.IsFalse(discord.IsMuted, "Scrolling up must auto-unmute app session.");

            vm.Dispose();
        }

        private static void Test_V610_FlyoutWindow_360px_SlideSubPages_AndConditionalNowPlaying_STA()
        {
            if (!string.Equals(Environment.GetEnvironmentVariable("QAS_V610_FLYOUT_STA_CHILD"), "1", StringComparison.Ordinal))
            {
                string exePath = Environment.ProcessPath
                    ?? throw new InvalidOperationException("Unable to resolve test runner executable path.");

                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--filter Test_V610_FlyoutWindow_360px_SlideSubPages_AndConditionalNowPlaying_STA",
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.Environment["QAS_V610_FLYOUT_STA_CHILD"] = "1";

                using var proc = Process.Start(psi)
                    ?? throw new InvalidOperationException("Failed to start v6.1 Flyout STA child process.");
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(30000))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    throw new TimeoutException("v6.1 Flyout STA child process timed out.");
                }
                Assert.AreEqual(0, proc.ExitCode, $"v6.1 Flyout STA test failed (exit {proc.ExitCode}):\n{stdout}\n{stderr}");
                Assert.IsTrue(stdout.Contains("[PASS] Test_V610_FlyoutWindow_360px_SlideSubPages_AndConditionalNowPlaying_STA", StringComparison.Ordinal),
                    $"Child did not report pass:\n{stdout}\n{stderr}");
                return;
            }

            Exception? staError = null;
            var t = new Thread(() =>
            {
                try
                {
                    void RunChecks()
                    {
                        var settings = new AppSettings();
                        var devices = new MockAudioDeviceService();
                        devices.AddDevice(new AudioDeviceInfo("{spk}", "HyperX Cloud III", "HyperX Cloud III", EDataFlow.eRender, DeviceState.Active, true, true, 0.70f, false, false, null, "Headset"));
                        devices.AddDevice(new AudioDeviceInfo("{mic}", "USB Mic", "USB Mic", EDataFlow.eCapture, DeviceState.Active, true, true, 0.80f, false, false, null, "Mic"));
                        var sessions = new MockAudioSessionService();
                        sessions.AddSession("valorant", 1001, "valorant.exe", volume: 0.85f);
                        var np = new MockNowPlayingService();

                        var win = new FlyoutWindow(devices, sessions, new MockAudioRoutingService(), new MockLicenseService(LicenseStatus.ProLifetime), settings)
                        {
                            Left = -32000,
                            Top = -32000
                        };
                        win.AttachNowPlaying(np);
                        win.Show();
                        win.UpdateLayout();

                        Assert.AreEqual(360.0, win.Width, "Rebuilt FlyoutWindow must be 360px wide.");
                        var npCard = win.FindName("NowPlayingCard") as FrameworkElement;
                        Assert.NotNull(npCard, "NowPlayingCard must exist.");
                        Assert.AreEqual(Visibility.Collapsed, npCard!.Visibility, "NowPlaying strip must collapse when no media is playing.");

                        np.Set(new NowPlayingInfo("Midnight Run", "Synthwave", "Spotify", true, true, true));
                        win.ViewModel.Refresh();
                        win.UpdateLayout();
                        Assert.AreEqual(Visibility.Visible, npCard.Visibility, "NowPlaying strip must appear when media is playing.");

                        foreach (var page in new[] { FlyoutSubPage.Devices, FlyoutSubPage.EqProfile, FlyoutSubPage.Focus, FlyoutSubPage.Doctor })
                        {
                            win.ViewModel.NavigateToSubPage(page);
                            win.UpdateLayout();
                            Assert.AreEqual(page, win.ViewModel.ActiveSubPage);
                            Assert.IsTrue(win.ViewModel.NavigateBack());
                            win.UpdateLayout();
                            Assert.AreEqual(FlyoutSubPage.Main, win.ViewModel.ActiveSubPage);
                        }

                        Assert.NotNull(win.FindName("ResetAllAppsButton"));
                        Assert.NotNull(win.FindName("AppsFocusBanner"));
                        Assert.NotNull(win.FindName("AppsSearchBoxBorder"));

                        win.Close();
                    }

                    if (Application.Current == null)
                    {
                        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary
                        {
                            Source = new Uri("pack://application:,,,/QuickAudioSwitcher;component/Themes/AppResources.xaml", UriKind.Absolute)
                        });
                        app.Startup += (_, _) =>
                        {
                            try { RunChecks(); }
                            catch (Exception ex) { staError = ex; }
                            finally { app.Shutdown(); }
                        };
                        app.Run();
                    }
                    else
                    {
                        RunChecks();
                    }
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();

            if (staError != null) throw new Exception("v6.1 Flyout STA test failed: " + staError, staError);
        }
    }
}
