using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Tests.Harness;
using QuickAudioSwitcher.Tests.Mocks;
using QuickAudioSwitcher.Views;

namespace QuickAudioSwitcher.Tests.Suites
{
    public class FlyoutRoutingTests : ITestSuite
    {
        public string Name => "FlyoutRouting";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("Test_Flyout_RefreshSessions_ExposesProcessNameAndRoutedDevice", () => RunInSta(Test_Flyout_RefreshSessions_ExposesProcessNameAndRoutedDevice));
            registry.Add("Test_Flyout_RouteSessionToDevice_CallsAudioRoutingService", () => RunInSta(Test_Flyout_RouteSessionToDevice_CallsAudioRoutingService));
            registry.Add("Test_Flyout_UnrouteSession_RestoresDefault", () => RunInSta(Test_Flyout_UnrouteSession_RestoresDefault));
            registry.Add("Test_Flyout_SessionViewModel_PropertyChangeNotifications", Test_Flyout_SessionViewModel_PropertyChangeNotifications);
            registry.Add("Test_Flyout_ProcessRouteChanged_RefreshesSessions", () => RunInSta(Test_Flyout_ProcessRouteChanged_RefreshesSessions));
            registry.Add("Test_Flyout_OutputDeviceList_PopulatesContextMenuTargets", () => RunInSta(Test_Flyout_OutputDeviceList_PopulatesContextMenuTargets));
            registry.Add("Test_Flyout_MultiProcessAggregation_RoutesAllInstances", () => RunInSta(Test_Flyout_MultiProcessAggregation_RoutesAllInstances));
        }

        private static void RunInSta(Action action)
        {
            Exception? ex = null;
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    ex = e;
                }
                finally
                {
                    try { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); } catch { }
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            if (ex != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw();
            }
        }

        private (MockAudioDeviceService devSvc, MockAudioSessionService sessSvc, AudioRoutingService routingSvc, SettingsManager mgr) CreateTestRig()
        {
            string testDir = Path.Combine(Path.GetTempPath(), "QAS_FlyoutTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(testDir);
            var mgr = new SettingsManager(testDir);

            var devSvc = new MockAudioDeviceService();
            devSvc.AddDevice(new AudioDeviceInfo("speakers_1", "Realtek High Definition Audio", "Realtek High Definition Audio", EDataFlow.eRender, DeviceState.Active, true, false, 0.8f, false, false, null, null));
            devSvc.AddDevice(new AudioDeviceInfo("headphones_2", "Sony WH-1000XM5 Stereo", "Sony WH-1000XM5 Stereo", EDataFlow.eRender, DeviceState.Active, false, false, 0.7f, false, false, null, null));
            devSvc.AddDevice(new AudioDeviceInfo("hdmi_3", "DELL U2723QE Display Audio", "DELL U2723QE Display Audio", EDataFlow.eRender, DeviceState.Active, false, false, 0.5f, false, false, null, null));
            devSvc.AddDevice(new AudioDeviceInfo("mic_1", "Realtek Microphone", "Realtek Microphone", EDataFlow.eCapture, DeviceState.Active, true, true, 0.8f, false, false, null, null));

            var sessSvc = new MockAudioSessionService();
            sessSvc.AddSession("chrome_session_1", 5001, "chrome", volume: 0.8f);
            sessSvc.AddSession("spotify_session_1", 6001, "spotify", volume: 1.0f);

            var mockPolicy = new MockAudioPolicyConfigWrapper();
            var mockTree = new MockProcessTreeProvider();
            var routingSvc = new AudioRoutingService(mockPolicy, sessSvc, devSvc, mockTree, mgr);

            return (devSvc, sessSvc, routingSvc, mgr);
        }

        private void Test_Flyout_RefreshSessions_ExposesProcessNameAndRoutedDevice()
        {
            var (devSvc, sessSvc, routingSvc, mgr) = CreateTestRig();
            try
            {
                routingSvc.RouteProcess("spotify", "headphones_2");

                var flyout = new FlyoutWindow(devSvc, sessSvc, routingSvc);
                flyout.ShowFlyout();

                Assert.AreEqual(2, flyout.Sessions.Count, "Flyout should contain 2 active sessions");

                var spotify = flyout.Sessions.First(s => s.ProcessName == "spotify");
                Assert.AreEqual("headphones_2", spotify.RoutedDeviceId, "Spotify should be routed to headphones_2");
                Assert.IsTrue(spotify.RoutedEndpointText.Contains("Sony WH-1000XM5"), "Routed text should contain device name");

                var chrome = flyout.Sessions.First(s => s.ProcessName == "chrome");
                Assert.IsNull(chrome.RoutedDeviceId, "Chrome should not have a custom route");
                Assert.AreEqual(QuickAudioSwitcher.Localization.Loc.Get("Routing_DefaultShort"), chrome.RoutedEndpointText, "Chrome should display system default");

                flyout.HideFlyout();
            }
            finally
            {
                routingSvc.Dispose();
            }
        }

        private void Test_Flyout_RouteSessionToDevice_CallsAudioRoutingService()
        {
            var (devSvc, sessSvc, routingSvc, mgr) = CreateTestRig();
            try
            {
                var flyout = new FlyoutWindow(devSvc, sessSvc, routingSvc);
                flyout.ShowFlyout();

                var chrome = flyout.Sessions.First(s => s.ProcessName == "chrome");
                Assert.IsNull(chrome.RoutedDeviceId);

                // User routes Chrome to HDMI display
                flyout.RouteSessionToDevice(chrome.GroupKey, "hdmi_3");

                Assert.AreEqual("hdmi_3", routingSvc.GetProcessRoute("chrome"), "RoutingService should record route");
                Assert.AreEqual("hdmi_3", chrome.RoutedDeviceId);
                Assert.IsTrue(chrome.RoutedEndpointText.Contains("DELL U2723QE"));

                flyout.HideFlyout();
            }
            finally
            {
                routingSvc.Dispose();
            }
        }

        private void Test_Flyout_UnrouteSession_RestoresDefault()
        {
            var (devSvc, sessSvc, routingSvc, mgr) = CreateTestRig();
            try
            {
                routingSvc.RouteProcess("spotify", "headphones_2");

                var flyout = new FlyoutWindow(devSvc, sessSvc, routingSvc);
                flyout.ShowFlyout();

                var spotify = flyout.Sessions.First(s => s.ProcessName == "spotify");
                Assert.AreEqual("headphones_2", spotify.RoutedDeviceId);

                // User clicks (Mặc định)
                flyout.RouteSessionToDevice(spotify.GroupKey, null);

                Assert.IsNull(routingSvc.GetProcessRoute("spotify"), "Route should be cleared in RoutingService");
                Assert.IsNull(spotify.RoutedDeviceId);
                Assert.AreEqual(QuickAudioSwitcher.Localization.Loc.Get("Routing_DefaultShort"), spotify.RoutedEndpointText);

                flyout.HideFlyout();
            }
            finally
            {
                routingSvc.Dispose();
            }
        }

        private void Test_Flyout_SessionViewModel_PropertyChangeNotifications()
        {
            var vm = new SessionViewModel
            {
                GroupKey = "test_key",
                DisplayName = "Test App",
                ProcessName = "testapp",
                Volume = 0.5f,
                IsMuted = false
            };

            var changedProps = new List<string>();
            vm.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName != null) changedProps.Add(e.PropertyName);
            };

            vm.Volume = 0.8f;
            Assert.IsTrue(changedProps.Contains("Volume"));
            Assert.IsTrue(changedProps.Contains("VolumePercent"));
            Assert.IsTrue(changedProps.Contains("VolumePercentText"));

            changedProps.Clear();
            vm.IsMuted = true;
            Assert.IsTrue(changedProps.Contains("IsMuted"));
            Assert.IsTrue(changedProps.Contains("MuteIcon"));

            changedProps.Clear();
            vm.RoutedDeviceId = "dev_123";
            Assert.IsTrue(changedProps.Contains("RoutedDeviceId"));

            changedProps.Clear();
            vm.RoutedEndpointText = "Headphones";
            Assert.IsTrue(changedProps.Contains("RoutedEndpointText"));
        }

        private void Test_Flyout_ProcessRouteChanged_RefreshesSessions()
        {
            var (devSvc, sessSvc, routingSvc, mgr) = CreateTestRig();
            try
            {
                var flyout = new FlyoutWindow(devSvc, sessSvc, routingSvc);
                flyout.ShowFlyout();

                var chrome = flyout.Sessions.First(s => s.ProcessName == "chrome");
                Assert.IsNull(chrome.RoutedDeviceId);

                // Route externally
                routingSvc.RouteProcess("chrome", "headphones_2");

                var refreshedChrome = flyout.Sessions.FirstOrDefault(s => s.ProcessName == "chrome");
                Assert.NotNull(refreshedChrome);
                Assert.AreEqual("headphones_2", refreshedChrome?.RoutedDeviceId);

                flyout.HideFlyout();
            }
            finally
            {
                routingSvc.Dispose();
            }
        }

        private void Test_Flyout_OutputDeviceList_PopulatesContextMenuTargets()
        {
            var (devSvc, sessSvc, routingSvc, mgr) = CreateTestRig();
            try
            {
                var flyout = new FlyoutWindow(devSvc, sessSvc, routingSvc);
                flyout.ShowFlyout();

                Assert.AreEqual(3, flyout.OutputDevices.Count, "Should list 3 output devices");
                Assert.IsTrue(flyout.OutputDevices.Any(d => d.Id == "speakers_1"));
                Assert.IsTrue(flyout.OutputDevices.Any(d => d.Id == "headphones_2"));
                Assert.IsTrue(flyout.OutputDevices.Any(d => d.Id == "hdmi_3"));

                flyout.HideFlyout();
            }
            finally
            {
                routingSvc.Dispose();
            }
        }

        private void Test_Flyout_MultiProcessAggregation_RoutesAllInstances()
        {
            var (devSvc, sessSvc, routingSvc, mgr) = CreateTestRig();
            try
            {
                sessSvc.AddSession("chrome_worker_1", 5002, "chrome", volume: 0.8f);
                sessSvc.AddSession("chrome_worker_2", 5003, "chrome", volume: 0.8f);

                var flyout = new FlyoutWindow(devSvc, sessSvc, routingSvc);
                flyout.ShowFlyout();

                var chrome = flyout.Sessions.First(s => s.ProcessName == "chrome");
                flyout.RouteSessionToDevice(chrome.GroupKey, "speakers_1");

                Assert.AreEqual("speakers_1", routingSvc.GetProcessRoute("chrome"));

                flyout.HideFlyout();
            }
            finally
            {
                routingSvc.Dispose();
            }
        }
    }
}
