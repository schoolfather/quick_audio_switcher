using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.Dsp;
using QuickAudioSwitcher.Localization;
using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Tests.Harness;
using QuickAudioSwitcher.Tests.Mocks;
using QuickAudioSwitcher.ViewModels;
using QuickAudioSwitcher.Views;

namespace QuickAudioSwitcher.Tests.Suites
{
    public sealed class SoundBarV6GamerHubTests : ITestSuite
    {
        public string Name => "SoundBarV6GamerHub";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("Test_V600_RustDsp_FlatEq_IsTransparent_AndNativeLoaded", Test_V600_RustDsp_FlatEq_IsTransparent_AndNativeLoaded);
            registry.Add("Test_V600_RustDsp_FpsFootsteps_Boosts3kHzOver80Hz", Test_V600_RustDsp_FpsFootsteps_Boosts3kHzOver80Hz);
            registry.Add("Test_V600_RustDsp_BrickwallLimiter_ClampsHotSignal", Test_V600_RustDsp_BrickwallLimiter_ClampsHotSignal);
            registry.Add("Test_V600_RustDsp_Rnnoise48k_AttenuatesStationaryNoise", Test_V600_RustDsp_Rnnoise48k_AttenuatesStationaryNoise);
            registry.Add("Test_V600_EqualizerApoBridge_BuildAndAtomicWrite", Test_V600_EqualizerApoBridge_BuildAndAtomicWrite);
            registry.Add("Test_V600_EndpointBalanceService_ChannelScalars", Test_V600_EndpointBalanceService_ChannelScalars);
            registry.Add("Test_V600_ControllerDiagnostics_StickDriftAnalysis", Test_V600_ControllerDiagnostics_StickDriftAnalysis);
            registry.Add("Test_V600_MouseConfig_NotchMapping_AndPollingRate1000Hz", Test_V600_MouseConfig_NotchMapping_AndPollingRate1000Hz);
            registry.Add("Test_V600_CloudSync_AtomicRoundTrip_ScrubsApiToken", Test_V600_CloudSync_AtomicRoundTrip_ScrubsApiToken);
            registry.Add("Test_V600_MemoryTrimmer_DefaultThreshold32MiB_SkipsWhenBusy", Test_V600_MemoryTrimmer_DefaultThreshold32MiB_SkipsWhenBusy);
            registry.Add("Test_V600_SettingsWindow_GamerHub_960x640_AllSixTabs_STA", Test_V600_SettingsWindow_GamerHub_960x640_AllSixTabs_STA);
            registry.Add("Test_V610_HubViewModel_CustomEqPreset_SaveApplyDelete_AndAttachServicesPreservesPrevious", Test_V610_HubViewModel_CustomEqPreset_SaveApplyDelete_AndAttachServicesPreservesPrevious);
            registry.Add("Test_V610_HubViewModel_FocusSoundscape_ControlsUpdateSettings", Test_V610_HubViewModel_FocusSoundscape_ControlsUpdateSettings);
            registry.Add("Test_V610_Onboarding_2Steps_AndPaywall_RenderCleanly_STA", Test_V610_Onboarding_2Steps_AndPaywall_RenderCleanly_STA);
        }

        private static double MeasureSineRms(SoundBarDspEngine engine, float freqHz, int frames = 4800, int sampleRate = 48000)
        {
            float[] buf = new float[frames * 2];
            for (int i = 0; i < frames; i++)
            {
                float s = 0.25f * MathF.Sin(2f * MathF.PI * freqHz * i / sampleRate);
                buf[i * 2] = s;
                buf[i * 2 + 1] = s;
            }
            engine.ProcessOutputInterleaved(buf, frames);
            double sum = 0.0;
            int start = frames / 2;
            int count = (frames - start) * 2;
            for (int i = start * 2; i < buf.Length; i++)
            {
                sum += buf[i] * buf[i];
            }
            return Math.Sqrt(sum / count);
        }

        private static void Test_V600_RustDsp_FlatEq_IsTransparent_AndNativeLoaded()
        {
            using var engine = new SoundBarDspEngine(48000, 2);
            Assert.IsTrue(engine.IsUsingNativeDll, "soundbar_dsp.dll must load via native P/Invoke resolver.");
            engine.ApplyPresetById("Flat");
            Assert.IsFalse(engine.EqEnabled);

            float[] buf = [0.2f, -0.2f, 0.4f, -0.4f];
            float[] orig = (float[])buf.Clone();
            engine.ProcessOutputInterleaved(buf, 2);
            for (int i = 0; i < buf.Length; i++)
            {
                Assert.IsTrue(Math.Abs(buf[i] - orig[i]) < 1e-6f, "Flat EQ bypass must leave samples bit-accurate.");
            }
        }

        private static void Test_V600_RustDsp_FpsFootsteps_Boosts3kHzOver80Hz()
        {
            using var engineLow = new SoundBarDspEngine(48000, 2);
            using var engineMid = new SoundBarDspEngine(48000, 2);
            engineLow.ApplyPresetById("FpsFootsteps");
            engineMid.ApplyPresetById("FpsFootsteps");

            double rms80 = MeasureSineRms(engineLow, 80f);
            double rms3k = MeasureSineRms(engineMid, 3000f);
            Assert.IsTrue(rms3k > rms80 * 1.5, $"FpsFootsteps must boost 3 kHz ({rms3k:F4}) substantially over 80 Hz ({rms80:F4}).");
        }

        private static void Test_V600_RustDsp_BrickwallLimiter_ClampsHotSignal()
        {
            using var engine = new SoundBarDspEngine(48000, 2);
            engine.ApplySettings(new DspSettings
            {
                EqEnabled = true,
                ActivePresetId = "Custom",
                CustomBandsDb = [12, 12, 12, 12, 12, 12, 12, 12, 12, 12],
                DynamicBoost = 1.0f,
                PreampDb = 6.0f
            });

            float[] hot = new float[1024];
            for (int i = 0; i < hot.Length; i++)
            {
                hot[i] = (i % 2 == 0) ? 2.5f : -2.5f;
            }
            engine.ProcessOutputInterleaved(hot, hot.Length / 2);

            foreach (float s in hot)
            {
                Assert.IsTrue(float.IsFinite(s), "Limiter output must never contain NaN/Infinity.");
                Assert.IsTrue(Math.Abs(s) <= 0.97f, $"Limiter must clamp hot signal <= -0.3 dBFS (got {s:F4}).");
            }
        }

        private static void Test_V600_RustDsp_Rnnoise48k_AttenuatesStationaryNoise()
        {
            using var engine = new SoundBarDspEngine(48000, 2);
            Assert.IsTrue(engine.IsUsingNativeDll, "Native soundbar_dsp.dll required for RNNoise test.");
            engine.SetAiMicDenoiseEnabled(true);

            var rng = new Random(42);
            float[] frame = new float[SoundBarDspNative.DenoiseFrameSize];
            double inEnergy = 0.0;
            double outEnergy = 0.0;

            for (int f = 0; f < 100; f++)
            {
                for (int i = 0; i < frame.Length; i++)
                {
                    frame[i] = (float)(rng.NextDouble() * 0.08 - 0.04);
                }
                if (f >= 60)
                {
                    inEnergy += frame.Sum(x => (double)x * x);
                }
                engine.ProcessMicFrame48k(frame, 0.05f);
                if (f >= 60)
                {
                    outEnergy += frame.Sum(x => (double)x * x);
                }
            }

            Assert.IsTrue(outEnergy < inEnergy * 0.35, $"RNNoise must attenuate stationary noise (in={inEnergy:F4}, out={outEnergy:F4}).");
        }

        private static void Test_V600_EqualizerApoBridge_BuildAndAtomicWrite()
        {
            var preset = SoundBarDspEngine.ResolvePreset("FpsFootsteps");
            string text = EqualizerApoBridge.BuildConfigText(preset, enabled: true);
            Assert.IsTrue(text.Contains("Preamp:", StringComparison.Ordinal), "Equalizer APO config must contain Preamp.");
            Assert.IsTrue(text.Contains("GraphicEQ:", StringComparison.Ordinal), "Equalizer APO config must contain GraphicEQ.");

            string offText = EqualizerApoBridge.BuildConfigText(preset, enabled: false);
            Assert.IsTrue(offText.Contains("Preamp: 0 dB", StringComparison.Ordinal));
            Assert.IsFalse(offText.Contains("GraphicEQ:", StringComparison.Ordinal));

            string tempDir = Path.Combine(Path.GetTempPath(), "qas_eqapo_" + Guid.NewGuid().ToString("N"));
            try
            {
                var bridge = new EqualizerApoBridge();
                bool ok = bridge.WritePresetFile(tempDir, preset, enabled: true);
                Assert.IsTrue(ok, "WritePresetFile must succeed for temp directory.");
                string filePath = Path.Combine(tempDir, "soundbar_eq.txt");
                Assert.IsTrue(File.Exists(filePath));
                Assert.IsTrue(File.ReadAllText(filePath).Contains("GraphicEQ:", StringComparison.Ordinal));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void Test_V600_EndpointBalanceService_ChannelScalars()
        {
            var (l0, r0) = EndpointBalanceService.ComputeChannelScalars(0.8f, 0);
            Assert.IsTrue(Math.Abs(l0 - 0.8f) < 1e-4f && Math.Abs(r0 - 0.8f) < 1e-4f);

            var (lLeft, rLeft) = EndpointBalanceService.ComputeChannelScalars(0.8f, -100);
            Assert.IsTrue(Math.Abs(lLeft - 0.8f) < 1e-4f && Math.Abs(rLeft - 0.0f) < 1e-4f);

            var (lRight, rRight) = EndpointBalanceService.ComputeChannelScalars(0.8f, 100);
            Assert.IsTrue(Math.Abs(lRight - 0.0f) < 1e-4f && Math.Abs(rRight - 0.8f) < 1e-4f);

            var (lHalf, rHalf) = EndpointBalanceService.ComputeChannelScalars(1.0f, -50);
            Assert.IsTrue(Math.Abs(lHalf - 1.0f) < 1e-4f && Math.Abs(rHalf - 0.5f) < 1e-4f);
        }

        private static void Test_V600_ControllerDiagnostics_StickDriftAnalysis()
        {
            var healthySamples = new List<(float LX, float LY, float RX, float RY)>();
            var driftedSamples = new List<(float LX, float LY, float RX, float RY)>();
            for (int i = 0; i < 60; i++)
            {
                healthySamples.Add((0.01f, -0.01f, 0.0f, 0.01f));
                driftedSamples.Add((0.18f, 0.02f, -0.01f, 0.01f));
            }

            var healthy = ControllerDiagnosticsService.AnalyzeStickDriftSamples(healthySamples);
            Assert.IsTrue(healthy.IsHealthy, "Centered stick <= 0.05 must be healthy.");

            var drifted = ControllerDiagnosticsService.AnalyzeStickDriftSamples(driftedSamples);
            Assert.IsFalse(drifted.IsHealthy, "Left stick resting at 0.18 must flag drift.");
            Assert.IsTrue(drifted.LeftOffsetPercent >= 17f, $"Expected left offset >= 17%, got {drifted.LeftOffsetPercent:F2}%.");
        }

        private static void Test_V600_MouseConfig_NotchMapping_AndPollingRate1000Hz()
        {
            Assert.AreEqual(10, MouseConfigService.Notch1To11ToWin32Speed(6), "6/11 must map to Win32 speed 10.");
            Assert.AreEqual(6, MouseConfigService.Win32SpeedToNotch1To11(10), "Win32 speed 10 must map back to 6/11.");
            Assert.AreEqual(1, MouseConfigService.Notch1To11ToWin32Speed(1));
            Assert.AreEqual(20, MouseConfigService.Notch1To11ToWin32Speed(11));

            const long freq = 10_000_000; // 10 MHz QPC
            const long step1Ms = freq / 1000;
            long[] stamps = new long[32];
            for (int i = 0; i < stamps.Length; i++)
            {
                stamps[i] = (i + 1) * step1Ms;
            }
            var stats = MouseConfigService.EstimatePollingRateHz(stamps, freq);
            Assert.IsTrue(stats.CurrentHz is >= 990 and <= 1010, $"Expected ~1000 Hz, got {stats.CurrentHz} Hz.");
            Assert.IsTrue(stats.PeakHz >= 990);
        }

        private static void Test_V600_CloudSync_AtomicRoundTrip_ScrubsApiToken()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_sync_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var sync = new CloudSyncService();
                var src = new AppSettings();
                src.LocalApiToken = "super-secret-token";
                src.Dsp.ActivePresetId = "FpsFootsteps";
                src.Dsp.EqEnabled = true;
                src.CustomTheme.AccentHex = "#22D3EE";

                var push = sync.PushToCloud(src, tempDir);
                Assert.IsTrue(push.Success, $"PushToCloud failed: {push.ErrorMessage}");
                string file = Path.Combine(tempDir, CloudSyncService.SyncFileName);
                Assert.IsTrue(File.Exists(file));

                string rawJson = File.ReadAllText(file);
                Assert.IsFalse(rawJson.Contains("super-secret-token", StringComparison.Ordinal), "Cloud sync JSON must scrub LocalApiToken.");

                var target = new AppSettings();
                var pull = sync.PullFromCloud(target, tempDir);
                Assert.IsTrue(pull.Success, $"PullFromCloud failed: {pull.ErrorMessage}");
                Assert.AreEqual("FpsFootsteps", target.Dsp.ActivePresetId);
                Assert.IsTrue(target.Dsp.EqEnabled);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void Test_V600_MemoryTrimmer_DefaultThreshold32MiB_SkipsWhenBusy()
        {
            Assert.AreEqual(32L * 1024 * 1024, MemoryTrimmer.EmptyWorkingSetThresholdBytes, "MemoryTrimmer threshold must be 32 MiB.");

            int calls = 0;
            using var trimmer = new MemoryTrimmer(
                isBusy: () => true,
                trim: () => { calls++; },
                delay: TimeSpan.FromMilliseconds(50));
            trimmer.TrimSoon();
            Thread.Sleep(150);
            Assert.AreEqual(0, calls, "MemoryTrimmer must skip trimming and EcoQoS while active audio or window is busy.");
        }

        private static void Test_V600_SettingsWindow_GamerHub_960x640_AllSixTabs_STA()
        {
            if (!string.Equals(Environment.GetEnvironmentVariable("QAS_V600_STA_CHILD"), "1", StringComparison.Ordinal))
            {
                string exePath = Environment.ProcessPath
                    ?? throw new InvalidOperationException("Unable to resolve test runner executable path.");

                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--filter Test_V600_SettingsWindow_GamerHub_960x640_AllSixTabs_STA",
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.Environment["QAS_V600_STA_CHILD"] = "1";

                using var proc = Process.Start(psi)
                    ?? throw new InvalidOperationException("Failed to start isolated v6.0.0.0 STA child test process.");
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(30000))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    throw new TimeoutException("Isolated v6.0.0.0 STA child process timed out.");
                }
                Assert.AreEqual(0, proc.ExitCode, $"v6.0 STA test failed (exit {proc.ExitCode}):\n{stdout}\n{stderr}");
                Assert.IsTrue(stdout.Contains("[PASS] Test_V600_SettingsWindow_GamerHub_960x640_AllSixTabs_STA", StringComparison.Ordinal),
                    $"Child did not report pass:\n{stdout}\n{stderr}");
                return;
            }

            Exception? staError = null;
            string originalLang = Loc.Instance.Culture.Name;
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_v6hub_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            var t = new Thread(() =>
            {
                try
                {
                    void RunChecks()
                    {
                        var settingsMgr = new SettingsManager(tempDir);
                        var devices = new MockAudioDeviceService();
                        devices.AddDevice(new AudioDeviceInfo("{spk}", "Gaming Headset", "Gaming Headset", EDataFlow.eRender, DeviceState.Active, true, true, 0.65f, false, false, null, "Headset"));
                        devices.AddDevice(new AudioDeviceInfo("{mic}", "USB Mic", "USB Mic", EDataFlow.eCapture, DeviceState.Active, true, true, 0.8f, false, false, null, "Mic"));
                        var sessions = new MockAudioSessionService();
                        var profiles = new ProfileManager(settingsMgr, devices);
                        var rules = new AutoSwitchRuleEngine(profiles, settingsMgr, new AudioDuckingCoordinator(sessions), new CooldownFilter());
                        var license = new MockLicenseService(LicenseStatus.ProLifetime);

                        foreach (string lang in new[] { "vi-VN", "en-US" })
                        {
                            Loc.Instance.SetLanguage(lang);
                            ThemeManager.ApplyCustomAccent("#22D3EE");
                            ThemeManager.ApplyTheme("Dark");

                            var win = new SettingsWindow(settingsMgr, devices, profiles, rules, license, null)
                            {
                                Left = -32000,
                                Top = -32000
                            };
                            Assert.AreEqual(960.0, win.Width, "Main Hub width must be 960.");
                            Assert.AreEqual(640.0, win.Height, "Main Hub height must be 640.");

                            win.Show();
                            win.UpdateLayout();

                            foreach (HubPage page in Enum.GetValues<HubPage>())
                            {
                                win.Hub.CurrentPage = page;
                                win.UpdateLayout();
                            }

                            Assert.IsFalse(win.Hub.HasActiveGame, "Default empty state must show no game running.");
                            Assert.IsFalse(win.Hub.IsControllerConnected, "Empty state without physical XInput pad must be disconnected.");

                            win.ForceClose();
                        }

                        var accent = Application.Current?.Resources["MacAccentBrush"] as System.Windows.Media.SolidColorBrush;
                        Assert.NotNull(accent, "MacAccentBrush must be defined.");
                        Assert.AreEqual("#FF22D3EE", accent!.Color.ToString(), "Default Gamer Hub accent must be Cyan #22D3EE.");

                        rules.Dispose();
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
                            finally
                            {
                                Loc.Instance.SetLanguage(originalLang);
                                app.Shutdown();
                            }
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
                finally
                {
                    Loc.Instance.SetLanguage(originalLang);
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();

            try { Directory.Delete(tempDir, true); } catch { }
            if (staError != null) throw new Exception("v6.0.0.0 STA Hub test failed: " + staError, staError);
        }

        private static void Test_V610_HubViewModel_CustomEqPreset_SaveApplyDelete_AndAttachServicesPreservesPrevious()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_v610_eq_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var mgr = new SettingsManager(tempDir);
                var dev = new MockAudioDeviceService();
                var profiles = new ProfileManager();
                using var rules = new AutoSwitchRuleEngine(profiles);
                var license = new MockLicenseService(LicenseStatus.ProLifetime);
                using var settingsVm = new SettingsViewModel(mgr, dev, profiles, rules, null, license);
                using var hub = new HubViewModel(settingsVm, mgr, dev, rules, license);

                // Save custom EQ preset
                hub.EqBands[0].GainDb = 4.5f;
                hub.EqBands[6].GainDb = 6.0f;
                hub.NewCustomPresetName = "CS2 Crisp";
                hub.SaveCustomEqPreset();

                Assert.AreEqual(1, hub.CustomEqPresets.Count, "Custom EQ preset should be added.");
                Assert.IsTrue(hub.HasCustomEqPresets);
                string savedId = hub.CustomEqPresets[0].Id;

                // Switch to Flat, then re-apply custom preset
                hub.ApplyEqPreset("Flat");
                Assert.AreEqual(0f, hub.EqBands[0].GainDb, "Flat preset should reset band 0 to 0.");

                hub.ApplyEqPreset(savedId);
                Assert.IsTrue(Math.Abs(hub.EqBands[0].GainDb - 4.5f) < 0.01f, "Re-applying custom preset must restore band 0.");
                Assert.IsTrue(Math.Abs(hub.EqBands[6].GainDb - 6.0f) < 0.01f, "Re-applying custom preset must restore band 6.");

                // Delete active custom preset resets cleanly to Flat
                hub.DeleteCustomEqPreset(savedId);
                Assert.AreEqual(0, hub.CustomEqPresets.Count);
                Assert.AreEqual("Flat", hub.ActivePresetId);

                // AttachServices sequential calls must not overwrite previous non-null services
                using var sidetone = new MicSidetoneService(mgr);
                using var soundscape = new AmbientSoundscapeService();
                var doctor = new AudioDoctorService(dev, mgr, null);
                hub.AttachServices(micSidetone: sidetone);
                hub.AttachServices(audioDoctor: doctor);
                hub.AttachServices(ambientSoundscape: soundscape);
                hub.FocusSoundscapeEnabled = true;
                Assert.IsTrue(mgr.CurrentSettings.Soundscape.Enabled, "FocusSoundscapeEnabled must persist.");
                hub.FocusSoundscapeEnabled = false;
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void Test_V610_HubViewModel_FocusSoundscape_ControlsUpdateSettings()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_v610_focus_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var mgr = new SettingsManager(tempDir);
                var dev = new MockAudioDeviceService();
                var profiles = new ProfileManager();
                using var rules = new AutoSwitchRuleEngine(profiles);
                var license = new MockLicenseService(LicenseStatus.ProLifetime);
                using var settingsVm = new SettingsViewModel(mgr, dev, profiles, rules, null, license);
                using var hub = new HubViewModel(settingsVm, mgr, dev, rules, license);

                hub.FocusSoundscapeEnabled = true;
                hub.FocusMasterVolumePercent = 65;
                hub.FocusRainPercent = 80;
                hub.FocusBrownNoisePercent = 40;
                hub.FocusCafePercent = 25;
                hub.FocusOscillationEnabled = true;

                var sc = mgr.CurrentSettings.Soundscape;
                Assert.IsTrue(sc.Enabled);
                Assert.IsTrue(Math.Abs(sc.MasterVolume - 0.65) < 0.01);
                Assert.IsTrue(Math.Abs(sc.RainVolume - 0.80) < 0.01);
                Assert.IsTrue(Math.Abs(sc.BrownVolume - 0.40) < 0.01);
                Assert.IsTrue(Math.Abs(sc.CafeVolume - 0.25) < 0.01);
                Assert.IsTrue(sc.EnableOscillation);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private sealed class StubStartupService : IStartupService
        {
            private bool _enabled;
            public bool IsStartWithWindowsEnabled() => _enabled;
            public void SetStartWithWindows(bool enable) => _enabled = enable;
        }

        private static void Test_V610_Onboarding_2Steps_AndPaywall_RenderCleanly_STA()
        {
            Assert.AreEqual(3, FreeProProgram.NewInstallTrialDays, "New installs must receive 3-day trial in v6.1.");
            Assert.AreEqual(14, FreeProProgram.ReturningBetaTrialDays, "Returning beta users keep 14-day thank-you trial.");

            if (!string.Equals(Environment.GetEnvironmentVariable("QAS_V610_ONB_CHILD"), "1", StringComparison.Ordinal))
            {
                string exePath = Environment.ProcessPath
                    ?? throw new InvalidOperationException("Unable to resolve test runner executable path.");

                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--filter Test_V610_Onboarding_2Steps_AndPaywall_RenderCleanly_STA",
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.Environment["QAS_V610_ONB_CHILD"] = "1";

                using var proc = Process.Start(psi)
                    ?? throw new InvalidOperationException("Failed to start isolated v6.1.0.0 Onboarding STA child process.");
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(30000))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    throw new TimeoutException("Isolated v6.1.0.0 Onboarding STA child process timed out.");
                }
                Assert.AreEqual(0, proc.ExitCode, $"v6.1 Onboarding/Paywall STA test failed (exit {proc.ExitCode}):\n{stdout}\n{stderr}");
                Assert.IsTrue(stdout.Contains("[PASS] Test_V610_Onboarding_2Steps_AndPaywall_RenderCleanly_STA", StringComparison.Ordinal),
                    $"Child did not report pass:\n{stdout}\n{stderr}");
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "qas_v610_ob_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            Exception? staError = null;
            var t = new Thread(() =>
            {
                string originalLang = Loc.Instance.Culture.Name;
                try
                {
                    void RunChecks()
                    {
                        var mgr = new SettingsManager(tempDir);
                        var dev = new MockAudioDeviceService();
                        var startup = new StubStartupService();
                        var license = new MockLicenseService(LicenseStatus.Free);

                        var onboarding = new OnboardingWindow(mgr, startup, license, dev);
                        onboarding.ShowStep(1);
                        onboarding.ShowStep(2);
                        onboarding.ShowStep(99); // must clamp cleanly to 2
                        onboarding.Close();
                        Assert.IsTrue(mgr.CurrentSettings.General.HasCompletedOnboarding, "Closing onboarding must mark it complete.");

                        var paywall = new PaywallWindow(license);
                        paywall.Close();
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
                            finally
                            {
                                Loc.Instance.SetLanguage(originalLang);
                                app.Shutdown();
                            }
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
                finally
                {
                    Loc.Instance.SetLanguage(originalLang);
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();

            try { Directory.Delete(tempDir, true); } catch { }
            if (staError != null) throw new Exception("v6.1.0.0 Onboarding/Paywall STA test failed: " + staError, staError);
        }
    }
}
