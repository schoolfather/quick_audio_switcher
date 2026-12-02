using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using QuickAudioSwitcher.Core;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Tests.Harness;
using QuickAudioSwitcher.Tests.Mocks;

namespace QuickAudioSwitcher.Tests.Suites
{
    /// <summary>
    /// Comprehensive v3.5.0.0 regression &amp; architecture tests covering L-2, C-2, C-3, C-4,
    /// H-3, H-4, H-14, H-16a, F-1, F-2, F-3, and F-4.
    /// </summary>
    public class V35RegressionTests : ITestSuite
    {
        public string Name => "V35Regression";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("L2_CoreProject_HasNoWpfDependency", L2_CoreProject_HasNoWpfDependency);
            registry.Add("C2_ZeroDeviceCacheTransition_AndComErrorPreservation", C2_ZeroDeviceCacheTransition_AndComErrorPreservation);
            registry.Add("C3_SettingsMigrationFixtures_LegacyNullCorrupt", C3_SettingsMigrationFixtures_LegacyNullCorrupt);
            registry.Add("C4_VirtualKeyMap_RoundTrip_AllKeys_AndNullClear", C4_VirtualKeyMap_RoundTrip_AllKeys_AndNullClear);
            registry.Add("H3_H14_Architecture_NoNonPublicReflection_NoDirectSetDefaultDevice", H3_H14_Architecture_NoNonPublicReflection_NoDirectSetDefaultDevice);
            registry.Add("H4_TrailingDebouncer_CapsBurstRateAndGuaranteesFinal", H4_TrailingDebouncer_CapsBurstRateAndGuaranteesFinal);
            registry.Add("H16a_TrayIconRenderer_LightDarkHighContrastPalettes", H16a_TrayIconRenderer_LightDarkHighContrastPalettes);
            registry.Add("F1_SafeVolumeService_CapsUndoManualRaiseAndExempt", F1_SafeVolumeService_CapsUndoManualRaiseAndExempt);
            registry.Add("F2_DiagnosticRedactor_RedactsSensitiveDataKeepsLoopback", F2_DiagnosticRedactor_RedactsSensitiveDataKeepsLoopback);
            registry.Add("F3_AudioFormatParser_WaveFormatExAndExtensible", F3_AudioFormatParser_WaveFormatExAndExtensible);
            registry.Add("F4_HotkeyConflictSummary_TracksError1409", F4_HotkeyConflictSummary_TracksError1409);
            registry.Add("V352_CoreText_TruncateGraphemes_PreservesVietnamese", V352_CoreText_TruncateGraphemes_PreservesVietnamese);
            registry.Add("V352_AudioTabState_CompactDefaultDebounceEscAndRemember", V352_AudioTabState_CompactDefaultDebounceEscAndRemember);
        }

        private static string? FindRepoRoot()
        {
            string? dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "QuickAudioSwitcher.sln")))
            {
                dir = Path.GetDirectoryName(dir);
            }
            return dir;
        }

        private static void L2_CoreProject_HasNoWpfDependency()
        {
            var refs = typeof(AppSettings).Assembly.GetReferencedAssemblies();
            Assert.IsFalse(refs.Any(r => string.Equals(r.Name, "PresentationCore", StringComparison.OrdinalIgnoreCase)),
                "QuickAudioSwitcher.Core must not reference PresentationCore");
            Assert.IsFalse(refs.Any(r => string.Equals(r.Name, "PresentationFramework", StringComparison.OrdinalIgnoreCase)),
                "QuickAudioSwitcher.Core must not reference PresentationFramework");

            string? root = FindRepoRoot();
            if (root != null)
            {
                string csproj = File.ReadAllText(Path.Combine(root, "src", "QuickAudioSwitcher.Core", "QuickAudioSwitcher.Core.csproj"));
                Assert.IsFalse(csproj.Contains("<UseWPF>true</UseWPF>", StringComparison.OrdinalIgnoreCase),
                    "QuickAudioSwitcher.Core.csproj must not enable UseWPF");
            }
        }

        private static void C2_ZeroDeviceCacheTransition_AndComErrorPreservation()
        {
            Exception? staError = null;
            var t = new Thread(() =>
            {
                string tempDir = Path.Combine(Path.GetTempPath(), "qas_c2_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                try
                {
                    var mgr = new SettingsManager(tempDir);
                    using var svc = new AudioDeviceService(mgr);

                    var dev1 = new AudioDeviceInfo("{spk1}", "Speakers", "Speakers", EDataFlow.eRender, DeviceState.Active, true, false, 0.5f, false, false, null, null);

                    // Seed cache with 1 device (STA GetActiveDevices reads cache without blocking COM)
                    Assert.IsTrue(svc.ApplyEnumerationResult(EDataFlow.eRender, new DeviceEnumResult([dev1], true, AudioHResults.S_OK)));
                    Assert.AreEqual(1, svc.GetActiveDevices(EDataFlow.eRender).Count);

                    // COM error must preserve existing cache
                    Assert.IsFalse(svc.ApplyEnumerationResult(EDataFlow.eRender, new DeviceEnumResult([], false, AudioHResults.E_FAIL)));
                    Assert.AreEqual(1, svc.GetActiveDevices(EDataFlow.eRender).Count, "COM error must preserve cached device list");

                    // Succeeded + 0 devices must clear cache and return true (state changed)
                    Assert.IsTrue(svc.ApplyEnumerationResult(EDataFlow.eRender, new DeviceEnumResult([], true, AudioHResults.S_OK)));
                    Assert.AreEqual(0, svc.GetActiveDevices(EDataFlow.eRender).Count, "Succeeded empty enum must clear cache");

                    // Second identical empty enum must return false (no duplicate event)
                    Assert.IsFalse(svc.ApplyEnumerationResult(EDataFlow.eRender, new DeviceEnumResult([], true, AudioHResults.S_OK)));
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
                finally
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            if (staError != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staError).Throw();
        }

        private static void C3_SettingsMigrationFixtures_LegacyNullCorrupt()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_c3_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                // Fixture 1: Legacy v2.x with null sections & legacy keys
                string settingsPath = Path.Combine(tempDir, "settings.json");
                File.WriteAllText(settingsPath, """
                {
                  "SchemaVersion": "1.0.0",
                  "General": { "Language": "vi-VN", "VolumeStepPercent": 5 },
                  "Hotkeys": null,
                  "Devices": null,
                  "Profiles": null
                }
                """);
                var mgr1 = new SettingsManager(tempDir);
                Assert.NotNull(mgr1.CurrentSettings.Hotkeys, "Null Hotkeys must be normalized");
                Assert.NotNull(mgr1.CurrentSettings.Devices, "Null Devices must be normalized");
                Assert.NotNull(mgr1.CurrentSettings.Profiles, "Null Profiles must be normalized");
                Assert.AreEqual(SettingsMigrator.CurrentSchema, mgr1.CurrentSettings.SchemaVersion);
                Assert.AreEqual(5, mgr1.CurrentSettings.General.VolumeStepPercent, "Valid user value must be preserved");

                // Fixture 2: Truncated/corrupt JSON -> quarantined & fresh defaults without NRE
                File.WriteAllText(settingsPath, "{ \"SchemaVersion\": 4, \"General\": { \"VolumeStepPercent\": \"BAD\" ");
                var mgr2 = new SettingsManager(tempDir);
                Assert.NotNull(mgr2.CurrentSettings.General);
                Assert.AreEqual(SettingsMigrator.CurrentSchema, mgr2.CurrentSettings.SchemaVersion);
                bool hasCorruptBackup = Directory.GetFiles(tempDir, "settings.corrupt-*.json").Length > 0;
                Assert.IsTrue(hasCorruptBackup, "Corrupt settings.json must be quarantined to settings.corrupt-*.json");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void C4_VirtualKeyMap_RoundTrip_AllKeys_AndNullClear()
        {
            // Round-trip every canonical key in VirtualKeyMap (A-Z, 0-9, F1-F24, NumPad, Media, Volume, etc.)
            Assert.IsTrue(VirtualKeyMap.CanonicalKeys.Count >= 60, "VirtualKeyMap must cover standard + F1-F24 + NumPad + Media/Volume keys");
            foreach (var kvp in VirtualKeyMap.CanonicalKeys)
            {
                string? name = VirtualKeyMap.NormalizeVirtualKey(kvp.Key);
                Assert.AreEqual(kvp.Value, name, $"NormalizeVirtualKey(0x{kvp.Key:X})");
                Assert.IsTrue(VirtualKeyMap.TryParseKeyName(name, out uint parsedVk), $"TryParseKeyName({name}) must succeed");
                Assert.AreEqual(kvp.Key, parsedVk, $"Round-trip mismatch for {name}");

                var binding = new HotkeyBinding(["Ctrl", "Alt"], name!, true);
                Assert.IsTrue(VirtualKeyMap.TryParseBinding(binding, out uint mods, out uint vk), $"TryParseBinding({name})");
                Assert.AreEqual(kvp.Key, vk);
                Assert.IsTrue(mods != 0, "Modifiers must parse non-zero");
            }

            // Explicit spot checks for NumPad / Media / Volume keys
            Assert.IsTrue(VirtualKeyMap.TryParseKeyName("NumPad0", out _));
            Assert.IsTrue(VirtualKeyMap.TryParseKeyName("NumPad9", out _));
            Assert.IsTrue(VirtualKeyMap.TryParseKeyName("MediaPlayPause", out _));
            Assert.IsTrue(VirtualKeyMap.TryParseKeyName("VolumeMute", out _));

            // Null / disabled binding must fail TryParseBinding cleanly
            Assert.IsFalse(VirtualKeyMap.TryParseBinding(null, out _, out _));
            Assert.IsFalse(VirtualKeyMap.TryParseBinding(new HotkeyBinding([], "", false), out _, out _));
        }

        private static void H3_H14_Architecture_NoNonPublicReflection_NoDirectSetDefaultDevice()
        {
            string? root = FindRepoRoot();
            if (root == null) return;

            var nonPublicHits = new List<string>();
            var directSetDefaultHits = new List<string>();

            foreach (var proj in new[] { "QuickAudioSwitcher.Core", "QuickAudioSwitcher" })
            {
                string projDir = Path.Combine(root, "src", proj);
                foreach (var file in Directory.EnumerateFiles(projDir, "*.cs", SearchOption.AllDirectories)
                             .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                                         !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
                {
                    string fileName = Path.GetFileName(file);
                    string content = File.ReadAllText(file);

                    if (content.Contains("BindingFlags.NonPublic", StringComparison.Ordinal))
                    {
                        nonPublicHits.Add(fileName);
                    }

                    // H-3: Only DeviceSwitch.cs, AudioDeviceService.cs, and IAudioDeviceService.cs may reference .SetDefaultDevice(
                    if (fileName is not ("DeviceSwitch.cs" or "AudioDeviceService.cs" or "IAudioDeviceService.cs")
                        && Regex.IsMatch(content, @"\.SetDefaultDevice\s*\("))
                    {
                        directSetDefaultHits.Add(fileName);
                    }
                }
            }

            Assert.AreEqual(0, nonPublicHits.Count, "Production code must not use BindingFlags.NonPublic: " + string.Join(", ", nonPublicHits));
            Assert.AreEqual(0, directSetDefaultHits.Count, "Production code must route switches through DeviceSwitch: " + string.Join(", ", directSetDefaultHits));
        }

        private static void H4_TrailingDebouncer_CapsBurstRateAndGuaranteesFinal()
        {
            int count = 0;
            using var done = new ManualResetEventSlim(false);
            using var debouncer = new TrailingDebouncer(() =>
            {
                Interlocked.Increment(ref count);
                done.Set();
            }, quietPeriodMs: 150, maxLatencyMs: 400);

            // Fire 12 rapid events 50ms apart (~600ms total)
            for (int i = 0; i < 12; i++)
            {
                debouncer.Trigger();
                Thread.Sleep(50);
            }

            // Wait for final trailing fire
            Thread.Sleep(350);

            Assert.IsTrue(count >= 1, "TrailingDebouncer must guarantee at least 1 final fire");
            Assert.IsTrue(count <= 4, $"TrailingDebouncer must coalesce 12 rapid events into <=4 fires, got {count}");
        }

        private static void H16a_TrayIconRenderer_LightDarkHighContrastPalettes()
        {
            var light = DynamicTrayIconRenderer.ResolvePalette(isLightTaskbar: true, isHighContrast: false);
            var dark = DynamicTrayIconRenderer.ResolvePalette(isLightTaskbar: false, isHighContrast: false);
            var hc = DynamicTrayIconRenderer.ResolvePalette(isLightTaskbar: false, isHighContrast: true);

            // Light taskbar needs dark foreground; dark taskbar needs light foreground
            Assert.IsTrue(light.Speaker.R < 60 && light.Speaker.G < 60 && light.Speaker.B < 60, "Light taskbar icon must be dark");
            Assert.IsTrue(dark.Speaker.R > 200 && dark.Speaker.G > 200 && dark.Speaker.B > 200, "Dark taskbar icon must be light");
            Assert.AreEqual(0, hc.Shadow.A, "High-contrast palette must disable drop shadow");
        }

        private static void F1_SafeVolumeService_CapsUndoManualRaiseAndExempt()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "qas_f1_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var mgr = new SettingsManager(tempDir);
                mgr.CurrentSettings.SafeVolume.Enabled = true;
                mgr.CurrentSettings.SafeVolume.CapPercent = 35;
                mgr.CurrentSettings.SafeVolume.ExemptDeviceIds.Add("{exempt-hp}");

                var devSvc = new MockAudioDeviceService();
                var hp = new AudioDeviceInfo("{hp1}", "HyperX Headphones", "HyperX Headphones", EDataFlow.eRender, DeviceState.Active, true, false, 0.80f, false, false, null, null);
                var exempt = new AudioDeviceInfo("{exempt-hp}", "Sony WH-1000XM5 Headphones", "Sony WH-1000XM5 Headphones", EDataFlow.eRender, DeviceState.Active, false, false, 0.85f, false, false, null, null);
                devSvc.AddDevice(hp);
                devSvc.AddDevice(exempt);

                var license = new MockLicenseService(LicenseStatus.ProLifetime);
                using var svc = new SafeVolumeService(devSvc, mgr, license);

                SafeVolumeCappedEventArgs? capped = null;
                svc.VolumeCapped += (_, e) => capped = e;

                float VolumeOf(string id) => devSvc.GetActiveDevices(EDataFlow.eRender).Single(d => d.Id == id).MasterVolume;

                // Personal audio above 35% must be capped
                svc.EvaluateDevice("{hp1}");
                Assert.NotNull(capped, "Headphones at 80% must be capped to 35%");
                Assert.IsTrue(Math.Abs(capped!.CappedVolume - 0.35f) < 0.02f);
                Assert.IsTrue(Math.Abs(capped.PreviousVolume - 0.80f) < 0.02f);
                Assert.IsTrue(Math.Abs(VolumeOf("{hp1}") - 0.35f) < 0.02f);

                // UndoCap must restore 80% and prevent re-cap in same session
                svc.UndoCap("{hp1}", 0.80f);
                Assert.IsTrue(Math.Abs(VolumeOf("{hp1}") - 0.80f) < 0.02f);

                capped = null;
                svc.EvaluateDevice("{hp1}");
                Assert.IsNull(capped, "Must not re-cap device in same session after UndoCap");

                // Exempt device must never be capped
                svc.EvaluateDevice("{exempt-hp}");
                Assert.IsNull(capped, "Exempt device must remain untouched");
                Assert.IsTrue(Math.Abs(VolumeOf("{exempt-hp}") - 0.85f) < 0.02f);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void F2_DiagnosticRedactor_RedactsSensitiveDataKeepsLoopback()
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string sample = $"Path={profile}\\AppData\\file.txt Email=alice.smith@example.com Auth=Bearer superSecretToken12345 Remote=192.168.1.42 Local=127.0.0.1 Local6=::1";
            string redacted = DiagnosticRedactor.Redact(sample);

            Assert.IsFalse(redacted.Contains(profile, StringComparison.OrdinalIgnoreCase), "User profile path must be redacted");
            Assert.IsFalse(redacted.Contains("alice.smith@example.com", StringComparison.OrdinalIgnoreCase), "Email must be redacted");
            Assert.IsTrue(redacted.Contains("[REDACTED_EMAIL]", StringComparison.Ordinal));
            Assert.IsFalse(redacted.Contains("superSecretToken12345", StringComparison.Ordinal), "Bearer token must be redacted");
            Assert.IsTrue(redacted.Contains("Bearer [REDACTED]", StringComparison.Ordinal));
            Assert.IsFalse(redacted.Contains("192.168.1.42", StringComparison.Ordinal), "Non-loopback IPv4 must be redacted");
            Assert.IsTrue(redacted.Contains("[REDACTED_IP]", StringComparison.Ordinal));
            Assert.IsTrue(redacted.Contains("127.0.0.1", StringComparison.Ordinal), "Loopback IPv4 127.0.0.1 must be preserved");
            Assert.IsTrue(redacted.Contains("::1", StringComparison.Ordinal), "Loopback IPv6 ::1 must be preserved");

            string hash = DiagnosticRedactor.HashDeviceId("{0.0.0.00000000}.{abc-123}");
            Assert.AreEqual(12, hash.Length, "HashDeviceId must return 12-char hex string");
        }

        private static void F3_AudioFormatParser_WaveFormatExAndExtensible()
        {
            // 18-byte PCM: 16-bit, 48000 Hz, 2ch
            byte[] pcm = new byte[18];
            BitConverter.TryWriteBytes(pcm.AsSpan(0, 2), (ushort)1);      // WAVE_FORMAT_PCM
            BitConverter.TryWriteBytes(pcm.AsSpan(2, 2), (ushort)2);      // nChannels = 2
            BitConverter.TryWriteBytes(pcm.AsSpan(4, 4), (uint)48000);    // nSamplesPerSec = 48000
            BitConverter.TryWriteBytes(pcm.AsSpan(14, 2), (ushort)16);    // wBitsPerSample = 16

            var parsedPcm = AudioFormatParser.ParseWaveFormatEx(pcm);
            Assert.NotNull(parsedPcm);
            Assert.AreEqual(16, parsedPcm!.BitsPerSample);
            Assert.AreEqual(48000, parsedPcm.SampleRateHz);
            Assert.AreEqual(2, parsedPcm.Channels);
            Assert.AreEqual("16-bit · 48 kHz · 2ch", parsedPcm.DisplayLabel);

            // 40-byte WAVEFORMATEXTENSIBLE: 24-bit valid in 32-bit container, 96000 Hz, 2ch
            byte[] ext = new byte[40];
            BitConverter.TryWriteBytes(ext.AsSpan(0, 2), (ushort)0xFFFE); // WAVE_FORMAT_EXTENSIBLE
            BitConverter.TryWriteBytes(ext.AsSpan(2, 2), (ushort)2);      // nChannels = 2
            BitConverter.TryWriteBytes(ext.AsSpan(4, 4), (uint)96000);    // nSamplesPerSec = 96000
            BitConverter.TryWriteBytes(ext.AsSpan(14, 2), (ushort)32);    // wBitsPerSample = 32
            BitConverter.TryWriteBytes(ext.AsSpan(16, 2), (ushort)22);    // cbSize = 22
            BitConverter.TryWriteBytes(ext.AsSpan(18, 2), (ushort)24);    // wValidBitsPerSample = 24

            var parsedExt = AudioFormatParser.ParseWaveFormatEx(ext);
            Assert.NotNull(parsedExt);
            Assert.AreEqual(24, parsedExt!.BitsPerSample);
            Assert.AreEqual(96000, parsedExt.SampleRateHz);
            Assert.AreEqual(2, parsedExt.Channels);
            Assert.AreEqual("24-bit · 96 kHz · 2ch", parsedExt.DisplayLabel);
        }

        private static void F4_HotkeyConflictSummary_TracksError1409()
        {
            var conflict = new HotkeyStatus(
                Name: "CycleOutputDevices",
                KeyCombination: "Ctrl + Alt + Q",
                IsRegistered: false,
                LastWin32Error: 1409);
            var ok = new HotkeyStatus(
                Name: "ToggleGlobalMicMute",
                KeyCombination: "Alt + M",
                IsRegistered: true,
                LastWin32Error: 0);

            var all = new[] { conflict, ok };
            var conflicts = all.Where(s => s.Enabled && !s.IsRegistered && s.LastWin32Error == 1409).ToList();
            Assert.AreEqual(1, conflicts.Count);
            Assert.AreEqual(1409, conflicts[0].LastWin32Error);
            Assert.AreEqual("CycleOutputDevices", conflicts[0].Action);
        }

        private static void V352_CoreText_TruncateGraphemes_PreservesVietnamese()
        {
            // Decomposed (NFD) Vietnamese string where each vowel + combining marks is 1 grapheme cluster
            string nfd = "Cha\u0306\u0301c Gi\u0300 Anh Ye\u0302u"; // "Chắc Gì Anh Yêu" in decomposed form
            string truncated = CoreText.TruncateGraphemes(nfd, 8);
            Assert.AreEqual("Cha\u0306\u0301c Gi\u0300…", truncated, "TruncateGraphemes must not split combining diacritics");

            // Short strings stay intact without ellipsis
            Assert.AreEqual(nfd, CoreText.TruncateGraphemes(nfd, 30));
            Assert.AreEqual("", CoreText.TruncateGraphemes(null, 10));
        }

        private static void V352_AudioTabState_CompactDefaultDebounceEscAndRemember()
        {
            var state = new AudioTabState();
            Assert.IsFalse(state.IsExpanded, "Audio tab must default to Compact view");

            var t0 = new DateTime(2026, 12, 3, 1, 0, 0, DateTimeKind.Utc);
            Assert.IsTrue(state.TryToggle(t0), "First toggle should expand");
            Assert.IsTrue(state.IsExpanded);

            // Rapid double-click within 300ms must be ignored
            Assert.IsFalse(state.TryToggle(t0.AddMilliseconds(180)), "Click within 300ms debounce must be ignored");
            Assert.IsTrue(state.IsExpanded);

            // Click after 300ms collapses cleanly
            Assert.IsTrue(state.TryToggle(t0.AddMilliseconds(350)));
            Assert.IsFalse(state.IsExpanded);

            // Esc collapses Detailed -> Compact and returns false when already Compact
            Assert.IsTrue(state.TryToggle(t0.AddMilliseconds(700)));
            Assert.IsTrue(state.Collapse(), "Collapse should return true when expanded");
            Assert.IsFalse(state.IsExpanded);
            Assert.IsFalse(state.Collapse(), "Collapse should return false when already compact");

            // EnterFromOtherTab respects rememberExpanded + lastExpanded
            state.EnterFromOtherTab(rememberExpanded: false, lastExpanded: true);
            Assert.IsFalse(state.IsExpanded);
            state.EnterFromOtherTab(rememberExpanded: true, lastExpanded: true);
            Assert.IsTrue(state.IsExpanded);
        }
    }
}
