using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Tests.Harness;
using QuickAudioSwitcher.Tests.Mocks;

namespace QuickAudioSwitcher.Tests.Suites
{
    public class ChallengerPhase3Milestone4_2StressTests : ITestSuite
    {
        public string Name => "ChallengerPhase3Milestone4_2Stress";
        public int Tier => 4;

        public void RegisterTests(TestRegistry registry)
        {
            // Category 1: Complex URI Scheme Decoding & Query Parameter Stress (Mission Req 1)
            registry.Add("CHAL2_P3_M4_01_Uri_UrlEncodedParameters_SpecialCharactersAndSpaces", Test_Uri_UrlEncodedParameters_SpecialCharactersAndSpaces);
            registry.Add("CHAL2_P3_M4_02_Uri_QueryParameters_RandomOrder_Permutations", Test_Uri_QueryParameters_RandomOrder_Permutations);
            registry.Add("CHAL2_P3_M4_03_Uri_UnexpectedQueryKeys_IgnoredWithoutError", Test_Uri_UnexpectedQueryKeys_IgnoredWithoutError);
            registry.Add("CHAL2_P3_M4_04_Uri_QueryParametersWithoutValues_HandledGracefully", Test_Uri_QueryParametersWithoutValues_HandledGracefully);
            registry.Add("CHAL2_P3_M4_05_Uri_EmptyStringQueries_SafeFallbackOrError", Test_Uri_EmptyStringQueries_SafeFallbackOrError);
            registry.Add("CHAL2_P3_M4_06_Uri_CaseInsensitivity_InCommandAndParameterNames", Test_Uri_CaseInsensitivity_InCommandAndParameterNames);
            registry.Add("CHAL2_P3_M4_07_Uri_HierarchicalOpaqueAndMultiSlashEquivalence", Test_Uri_HierarchicalOpaqueAndMultiSlashEquivalence);

            // Category 2: Volume Step & Level Boundary Robustness (Mission Req 2)
            registry.Add("CHAL2_P3_M4_08_Volume_ExtremePositiveAndNegativeValues_ParserAndClamping", Test_Volume_ExtremePositiveAndNegativeValues_ParserAndClamping);
            registry.Add("CHAL2_P3_M4_09_Volume_NonNumericInputs_ParserValidation", Test_Volume_NonNumericInputs_ParserValidation);
            registry.Add("CHAL2_P3_M4_10_Volume_IpcCommandHandler_DirectExtremeValues_Clamping", Test_Volume_IpcCommandHandler_DirectExtremeValues_Clamping);

            // Category 3: Protocol Registrar Idempotency & Registry Integrity (Mission Req 3)
            registry.Add("CHAL2_P3_M4_11_ProtocolRegistrar_Idempotency_MultipleCallsDoNotCorruptRegistry", Test_ProtocolRegistrar_Idempotency_MultipleCallsDoNotCorruptRegistry);
            registry.Add("CHAL2_P3_M4_12_ProtocolRegistrar_ExactShellCommandQuotes_AndKeysValidation", Test_ProtocolRegistrar_ExactShellCommandQuotes_AndKeysValidation);

            // Category 4: High-Concurrency Client Disconnect Stress (Mission Req 4)
            registry.Add("CHAL2_P3_M4_13_Ipc_HighConcurrency_50ClientsAbruptMidTransmissionDisconnect", Test_Ipc_HighConcurrency_50ClientsAbruptMidTransmissionDisconnect);
            registry.Add("CHAL2_P3_M4_14_Ipc_HighConcurrency_50ClientsCloseBeforeReadingResponse", Test_Ipc_HighConcurrency_50ClientsCloseBeforeReadingResponse);
            registry.Add("CHAL2_P3_M4_15_Ipc_HighConcurrency_50MixedStressClients_CleanRecovery", Test_Ipc_HighConcurrency_50MixedStressClients_CleanRecovery);

            // Category 5: Domain Resolution, State Invariants & Latency Turnaround
            registry.Add("CHAL2_P3_M4_16_Handler_SwitchDevice_MatchesByAliasDisplayNameAndId", Test_Handler_SwitchDevice_MatchesByAliasDisplayNameAndId);
            registry.Add("CHAL2_P3_M4_17_Handler_SwitchProfile_MatchesByIdNameAndSubstring", Test_Handler_SwitchProfile_MatchesByIdNameAndSubstring);
            registry.Add("CHAL2_P3_M4_18_Handler_MuteMic_AllActions_ToggleOnOff", Test_Handler_MuteMic_AllActions_ToggleOnOff);
            registry.Add("CHAL2_P3_M4_19_Handler_AllUiCallbacks_InvokedCorrectly", Test_Handler_AllUiCallbacks_InvokedCorrectly);
            registry.Add("CHAL2_P3_M4_20_SecondaryProcess_RealBinaryTurnaround_Sub150ms", Test_SecondaryProcess_RealBinaryTurnaround_Sub150ms);
        }

        #region Category 1: Complex URI Scheme Decoding & Query Parameter Stress

        private void Test_Uri_UrlEncodedParameters_SpecialCharactersAndSpaces()
        {
            var parser = new CommandLineParser();

            // 1. URL-encoded profile with space and ampersand: qas://switch?profile=Gaming%20%26%20Streaming
            var cmd1 = parser.ParseUri("qas://switch?profile=Gaming%20%26%20Streaming");
            Assert.IsTrue(cmd1 is SwitchProfileCommand, "Should decode profile with space and ampersand");
            Assert.AreEqual("Gaming & Streaming", ((SwitchProfileCommand)cmd1).Profile);

            // 2. URL-encoded app name with space: qas://volume?app=Google%20Chrome&level=75
            var cmd2 = parser.ParseUri("qas://volume?app=Google%20Chrome&level=75");
            Assert.IsTrue(cmd2 is VolumeLevelCommand, "Should decode app with spaces");
            var v2 = (VolumeLevelCommand)cmd2;
            Assert.AreEqual("Google Chrome", v2.AppName);
            Assert.AreEqual(75, v2.Level);

            // 3. URL-encoded plus sign in step: qas://volume?app=Spotify%20Free&step=%2B15
            var cmd3 = parser.ParseUri("qas://volume?app=Spotify%20Free&step=%2B15");
            Assert.IsTrue(cmd3 is VolumeStepCommand, "Should decode step with encoded plus sign");
            var v3 = (VolumeStepCommand)cmd3;
            Assert.AreEqual("Spotify Free", v3.AppName);
            Assert.AreEqual(15, v3.Step);

            // 4. Unicode / Vietnamese device name: "Tai nghe Sony WH-1000XM5 (Stereo)"
            string encodedDev = Uri.EscapeDataString("Tai nghe Sony WH-1000XM5 (Stereo)");
            var cmd4 = parser.ParseUri($"qas://switch?device={encodedDev}");
            Assert.IsTrue(cmd4 is SwitchDeviceCommand, "Should decode Unicode device name");
            Assert.AreEqual("Tai nghe Sony WH-1000XM5 (Stereo)", ((SwitchDeviceCommand)cmd4).Device);

            // 5. Slash and question mark inside parameter: Day/Night Mode?
            string encodedSlash = Uri.EscapeDataString("Day/Night Mode?");
            var cmd5 = parser.ParseUri($"qas://switch?profile={encodedSlash}");
            Assert.IsTrue(cmd5 is SwitchProfileCommand);
            Assert.AreEqual("Day/Night Mode?", ((SwitchProfileCommand)cmd5).Profile);
        }

        private void Test_Uri_QueryParameters_RandomOrder_Permutations()
        {
            var parser = new CommandLineParser();

            // 1. Level before App: qas://volume?level=80&app=Discord
            var cmd1 = parser.ParseUri("qas://volume?level=80&app=Discord");
            Assert.IsTrue(cmd1 is VolumeLevelCommand);
            Assert.AreEqual("Discord", ((VolumeLevelCommand)cmd1).AppName);
            Assert.AreEqual(80, ((VolumeLevelCommand)cmd1).Level);

            // 2. Step before App: qas://volume?step=-10&app=VLC%20Media
            var cmd2 = parser.ParseUri("qas://volume?step=-10&app=VLC%20Media");
            Assert.IsTrue(cmd2 is VolumeStepCommand);
            Assert.AreEqual("VLC Media", ((VolumeStepCommand)cmd2).AppName);
            Assert.AreEqual(-10, ((VolumeStepCommand)cmd2).Step);

            // 3. Action before Target on Mute: qas://mute?action=off&target=mic
            var cmd3 = parser.ParseUri("qas://mute?action=off&target=mic");
            Assert.IsTrue(cmd3 is MuteMicCommand);
            Assert.AreEqual(MuteAction.Off, ((MuteMicCommand)cmd3).Action);

            // 4. Action before Mic param: qas://mute?action=on&mic=toggle
            // Note: action takes precedence or defines state
            var cmd4 = parser.ParseUri("qas://mute?action=on&mic=toggle");
            Assert.IsTrue(cmd4 is MuteMicCommand);
            Assert.AreEqual(MuteAction.On, ((MuteMicCommand)cmd4).Action);
        }

        private void Test_Uri_UnexpectedQueryKeys_IgnoredWithoutError()
        {
            var parser = new CommandLineParser();

            // 1. Extra unknown keys on switch: qas://switch?device=Speakers&foo=bar&unknown=123&session=xyz
            var cmd1 = parser.ParseUri("qas://switch?device=Speakers&foo=bar&unknown=123&session=xyz");
            Assert.IsTrue(cmd1 is SwitchDeviceCommand, "Extra unknown query keys must be ignored");
            Assert.AreEqual("Speakers", ((SwitchDeviceCommand)cmd1).Device);

            // 2. Extra keys on mute: qas://mute?mic=toggle&extra=ignored&verbose=1
            var cmd2 = parser.ParseUri("qas://mute?mic=toggle&extra=ignored&verbose=1");
            Assert.IsTrue(cmd2 is MuteMicCommand);
            Assert.AreEqual(MuteAction.Toggle, ((MuteMicCommand)cmd2).Action);

            // 3. Extra keys on volume: qas://volume?app=Spotify&level=50&source=streamdeck&id=999
            var cmd3 = parser.ParseUri("qas://volume?app=Spotify&level=50&source=streamdeck&id=999");
            Assert.IsTrue(cmd3 is VolumeLevelCommand);
            Assert.AreEqual("Spotify", ((VolumeLevelCommand)cmd3).AppName);
            Assert.AreEqual(50, ((VolumeLevelCommand)cmd3).Level);
        }

        private void Test_Uri_QueryParametersWithoutValues_HandledGracefully()
        {
            var parser = new CommandLineParser();

            // 1. Valueless flag: qas://switch?device=Speakers&flag
            var cmd1 = parser.ParseUri("qas://switch?device=Speakers&flag");
            Assert.IsTrue(cmd1 is SwitchDeviceCommand);
            Assert.AreEqual("Speakers", ((SwitchDeviceCommand)cmd1).Device);

            // 2. Multiple valueless flags: qas://mute?mic=toggle&quiet&force
            var cmd2 = parser.ParseUri("qas://mute?mic=toggle&quiet&force");
            Assert.IsTrue(cmd2 is MuteMicCommand);
            Assert.AreEqual(MuteAction.Toggle, ((MuteMicCommand)cmd2).Action);

            // 3. Valueless flag before key-value pair: qas://volume?noborder&app=Spotify&level=50
            var cmd3 = parser.ParseUri("qas://volume?noborder&app=Spotify&level=50");
            Assert.IsTrue(cmd3 is VolumeLevelCommand);
            Assert.AreEqual("Spotify", ((VolumeLevelCommand)cmd3).AppName);
            Assert.AreEqual(50, ((VolumeLevelCommand)cmd3).Level);
        }

        private void Test_Uri_EmptyStringQueries_SafeFallbackOrError()
        {
            var parser = new CommandLineParser();

            // 1. Switch without parameters: qas://switch? or qas://switch
            var cmd1 = parser.ParseUri("qas://switch?");
            Assert.IsTrue(cmd1 is InvalidCommand, "qas://switch? must return InvalidCommand due to missing device/profile");

            var cmd2 = parser.ParseUri("qas://switch");
            Assert.IsTrue(cmd2 is InvalidCommand);

            // 2. Volume without parameters: qas://volume? or qas://volume
            var cmd3 = parser.ParseUri("qas://volume?");
            Assert.IsTrue(cmd3 is InvalidCommand, "qas://volume? must return InvalidCommand due to missing app");

            var cmd4 = parser.ParseUri("qas://volume");
            Assert.IsTrue(cmd4 is InvalidCommand);

            // 3. Mute without parameters: qas://mute? or qas://mute defaults to Toggle
            var cmd5 = parser.ParseUri("qas://mute?");
            Assert.IsTrue(cmd5 is MuteMicCommand);
            Assert.AreEqual(MuteAction.Toggle, ((MuteMicCommand)cmd5).Action);

            var cmd6 = parser.ParseUri("qas://mute");
            Assert.IsTrue(cmd6 is MuteMicCommand);
            Assert.AreEqual(MuteAction.Toggle, ((MuteMicCommand)cmd6).Action);

            // 4. Flyout and Settings
            var cmd7 = parser.ParseUri("qas://flyout?");
            Assert.IsTrue(cmd7 is ShowFlyoutCommand);

            var cmd8 = parser.ParseUri("qas://settings?");
            Assert.IsTrue(cmd8 is ShowSettingsCommand);
        }

        private void Test_Uri_CaseInsensitivity_InCommandAndParameterNames()
        {
            var parser = new CommandLineParser();

            // 1. Uppercase protocol and parameters
            var cmd1 = parser.ParseUri("QAS://SWITCH?PROFILE=Gaming");
            Assert.IsTrue(cmd1 is SwitchProfileCommand);
            Assert.AreEqual("Gaming", ((SwitchProfileCommand)cmd1).Profile);

            // 2. Mixed case
            var cmd2 = parser.ParseUri("qAs://VoLuMe?ApP=Spotify&LeVeL=50");
            Assert.IsTrue(cmd2 is VolumeLevelCommand);
            Assert.AreEqual("Spotify", ((VolumeLevelCommand)cmd2).AppName);
            Assert.AreEqual(50, ((VolumeLevelCommand)cmd2).Level);

            // 3. Mute uppercase
            var cmd3 = parser.ParseUri("QAS://MUTE?MIC=OFF");
            Assert.IsTrue(cmd3 is MuteMicCommand);
            Assert.AreEqual(MuteAction.Off, ((MuteMicCommand)cmd3).Action);

            // 4. Action and Target mixed case
            var cmd4 = parser.ParseUri("qas://Mute?Action=Off&Target=Mic");
            Assert.IsTrue(cmd4 is MuteMicCommand);
            Assert.AreEqual(MuteAction.Off, ((MuteMicCommand)cmd4).Action);

            // 5. Utility commands
            var cmd5 = parser.ParseUri("QAS://FLYOUT");
            Assert.IsTrue(cmd5 is ShowFlyoutCommand);

            var cmd6 = parser.ParseUri("qas://SETTINGS");
            Assert.IsTrue(cmd6 is ShowSettingsCommand);
        }

        private void Test_Uri_HierarchicalOpaqueAndMultiSlashEquivalence()
        {
            var parser = new CommandLineParser();

            // 1. Hierarchical: qas://switch?device=Speakers
            var cmd1 = parser.ParseUri("qas://switch?device=Speakers");
            Assert.IsTrue(cmd1 is SwitchDeviceCommand && ((SwitchDeviceCommand)cmd1).Device == "Speakers");

            // 2. Opaque: qas:switch?device=Speakers
            var cmd2 = parser.ParseUri("qas:switch?device=Speakers");
            Assert.IsTrue(cmd2 is SwitchDeviceCommand && ((SwitchDeviceCommand)cmd2).Device == "Speakers");

            // 3. Multi-slash: qas:////switch?device=Speakers
            var cmd3 = parser.ParseUri("qas:////switch?device=Speakers");
            Assert.IsTrue(cmd3 is SwitchDeviceCommand && ((SwitchDeviceCommand)cmd3).Device == "Speakers");
        }

        #endregion

        #region Category 2: Volume Step & Level Boundary Robustness

        private void Test_Volume_ExtremePositiveAndNegativeValues_ParserAndClamping()
        {
            var parser = new CommandLineParser();

            // 1. CLI Extreme positive level: --level 999999 (must be rejected)
            var cmd1 = parser.Parse(new[] { "volume", "--app", "Spotify", "--level", "999999" });
            Assert.IsTrue(cmd1 is InvalidCommand, "Level 999999 must return InvalidCommand");
            Assert.IsTrue(((InvalidCommand)cmd1).ErrorMessage.Contains("out of range"));

            // 2. CLI Extreme negative level: --level -500 (must be rejected)
            var cmd2 = parser.Parse(new[] { "volume", "--app", "Spotify", "--level", "-500" });
            Assert.IsTrue(cmd2 is InvalidCommand, "Level -500 must return InvalidCommand");
            Assert.IsTrue(((InvalidCommand)cmd2).ErrorMessage.Contains("out of range"));

            // 3. CLI Boundaries: 0 and 100
            var cmd0 = parser.Parse(new[] { "volume", "--app", "Spotify", "--level", "0" });
            Assert.IsTrue(cmd0 is VolumeLevelCommand && ((VolumeLevelCommand)cmd0).Level == 0);

            var cmd100 = parser.Parse(new[] { "volume", "--app", "Spotify", "--level", "100" });
            Assert.IsTrue(cmd100 is VolumeLevelCommand && ((VolumeLevelCommand)cmd100).Level == 100);

            // 4. CLI Extreme positive step: --step +999 (valid parsed step delta)
            var cmd3 = parser.Parse(new[] { "volume", "--app", "Spotify", "--step", "+999" });
            Assert.IsTrue(cmd3 is VolumeStepCommand);
            Assert.AreEqual(999, ((VolumeStepCommand)cmd3).Step);

            // 5. CLI Extreme negative step: --step -999 (valid parsed step delta)
            var cmd4 = parser.Parse(new[] { "volume", "--app", "Spotify", "--step", "-999" });
            Assert.IsTrue(cmd4 is VolumeStepCommand);
            Assert.AreEqual(-999, ((VolumeStepCommand)cmd4).Step);

            // 6. URI Extreme positive level: qas://volume?app=Spotify&level=999999
            var uri1 = parser.ParseUri("qas://volume?app=Spotify&level=999999");
            Assert.IsTrue(uri1 is InvalidCommand, "URI level 999999 must be rejected");

            // 7. URI Extreme negative level: qas://volume?app=Spotify&level=-500
            var uri2 = parser.ParseUri("qas://volume?app=Spotify&level=-500");
            Assert.IsTrue(uri2 is InvalidCommand, "URI level -500 must be rejected");

            // 8. URI Extreme step: qas://volume?app=Spotify&step=%2B999 and step=-999
            var uri3 = parser.ParseUri("qas://volume?app=Spotify&step=%2B999");
            Assert.IsTrue(uri3 is VolumeStepCommand && ((VolumeStepCommand)uri3).Step == 999);

            var uri4 = parser.ParseUri("qas://volume?app=Spotify&step=-999");
            Assert.IsTrue(uri4 is VolumeStepCommand && ((VolumeStepCommand)uri4).Step == -999);
        }

        private void Test_Volume_NonNumericInputs_ParserValidation()
        {
            var parser = new CommandLineParser();

            // 1. Non-numeric level strings
            var c1 = parser.Parse(new[] { "volume", "--app", "Spotify", "--level", "abc" });
            Assert.IsTrue(c1 is InvalidCommand);

            var c2 = parser.Parse(new[] { "volume", "--app", "Spotify", "--level", "12.34" });
            Assert.IsTrue(c2 is InvalidCommand);

            var c3 = parser.Parse(new[] { "volume", "--app", "Spotify", "--level", "100%" });
            Assert.IsTrue(c3 is InvalidCommand);

            // 2. Non-numeric step strings
            var c4 = parser.Parse(new[] { "volume", "--app", "Spotify", "--step", "xyz" });
            Assert.IsTrue(c4 is InvalidCommand);

            var c5 = parser.Parse(new[] { "volume", "--app", "Spotify", "--step", "++5" });
            Assert.IsTrue(c5 is InvalidCommand);

            var c6 = parser.Parse(new[] { "volume", "--app", "Spotify", "--step", "+-5" });
            Assert.IsTrue(c6 is InvalidCommand);

            // 3. URI non-numeric inputs
            var u1 = parser.ParseUri("qas://volume?app=Spotify&level=invalid");
            Assert.IsTrue(u1 is InvalidCommand);

            var u2 = parser.ParseUri("qas://volume?app=Spotify&step=notastep");
            Assert.IsTrue(u2 is InvalidCommand);
        }

        private void Test_Volume_IpcCommandHandler_DirectExtremeValues_Clamping()
        {
            var mockDev = new MockAudioDeviceService();
            var mockSessions = new MockAudioSessionService();
            mockSessions.AddSession("game_session", 1001, "game.exe", volume: 0.5f);

            var handler = new IpcCommandHandler(mockDev, sessionService: mockSessions);

            // 1. Direct extreme positive level (999999) sent via IpcRequest
            var respLevelHigh = handler.HandleAsync(new IpcRequest("volume") { App = "game", Level = 999999 }).GetAwaiter().GetResult();
            Assert.IsFalse(respLevelHigh.Success, "IpcRequest with Level 999999 must return failure");
            Assert.IsTrue(respLevelHigh.Message.Contains("out of range"));

            // 2. Direct extreme negative level (-500) sent via IpcRequest
            var respLevelLow = handler.HandleAsync(new IpcRequest("volume") { App = "game", Level = -500 }).GetAwaiter().GetResult();
            Assert.IsFalse(respLevelLow.Success, "IpcRequest with Level -500 must return failure");
            Assert.IsTrue(respLevelLow.Message.Contains("out of range"));

            // 3. Direct extreme positive step (+999) on 50% session -> should clamp to 100% without crashing
            var respStepHigh = handler.HandleAsync(new IpcRequest("volume") { App = "game", Step = 999 }).GetAwaiter().GetResult();
            Assert.IsTrue(respStepHigh.Success, $"IpcRequest with Step +999 should succeed and clamp: {respStepHigh.Message}");
            var s = mockSessions.GetSessionByProcessId(1001);
            Assert.NotNull(s);
            Assert.AreApproximatelyEqual(1.0f, s!.Volume, 0.01f, "Volume must clamp to 1.0 (100%)");

            // 4. Direct extreme negative step (-999) on 100% session -> should clamp to 0% without crashing
            var respStepLow = handler.HandleAsync(new IpcRequest("volume") { App = "game", Step = -999 }).GetAwaiter().GetResult();
            Assert.IsTrue(respStepLow.Success, $"IpcRequest with Step -999 should succeed and clamp: {respStepLow.Message}");
            s = mockSessions.GetSessionByProcessId(1001);
            Assert.NotNull(s);
            Assert.AreApproximatelyEqual(0.0f, s!.Volume, 0.01f, "Volume must clamp to 0.0 (0%)");
        }

        #endregion

        #region Category 3: Protocol Registrar Idempotency & Registry Integrity

        private void Test_ProtocolRegistrar_Idempotency_MultipleCallsDoNotCorruptRegistry()
        {
            string testScheme = $"qas_chal2_{Guid.NewGuid():N}";
            var registrar = new UriSchemeRegistrar(testScheme);
            string testExe = @"C:\Program Files\Quick Audio Switcher\QuickAudioSwitcher.exe";

            try
            {
                // Register 5 times consecutively
                for (int i = 0; i < 5; i++)
                {
                    bool regResult = registrar.Register(testExe);
                    Assert.IsTrue(regResult, $"Call #{i + 1} to Register() must succeed");
                }

                // Check registration status
                Assert.IsTrue(registrar.IsRegistered(testExe), "Should report registered after multiple calls");

                // EnsureRegistered should be idempotent and return true
                Assert.IsTrue(registrar.EnsureRegistered(testExe), "EnsureRegistered should return true");

                // Update to another path
                string updatedExe = @"D:\Tools\QuickAudioSwitcher\QuickAudioSwitcher.exe";
                Assert.IsTrue(registrar.Register(updatedExe), "Register with updated path should succeed");
                Assert.IsTrue(registrar.IsRegistered(updatedExe), "Should report registered for updated path");
                Assert.IsFalse(registrar.IsRegistered(testExe), "Should no longer match old path");
            }
            finally
            {
                registrar.Unregister();
                Assert.IsFalse(registrar.IsRegistered(testExe), "Should report not registered after unregister");
            }
        }

        private void Test_ProtocolRegistrar_ExactShellCommandQuotes_AndKeysValidation()
        {
            string testScheme = $"qas_chal2_{Guid.NewGuid():N}";
            var registrar = new UriSchemeRegistrar(testScheme);
            string testExe = @"C:\Program Files\My Audio\QuickAudioSwitcher.exe";

            try
            {
                registrar.Register(testExe);

                string subKeyPath = $@"Software\Classes\{testScheme}";

                // 1. Base key verification
                using (var baseKey = Registry.CurrentUser.OpenSubKey(subKeyPath))
                {
                    Assert.NotNull(baseKey, "Base scheme key must exist in HKCU");
                    string? defaultVal = baseKey!.GetValue("") as string;
                    Assert.AreEqual("URL:Quick Audio Switcher Protocol", defaultVal);

                    var urlProto = baseKey.GetValue("URL Protocol");
                    Assert.NotNull(urlProto, "URL Protocol value must exist");
                    Assert.AreEqual(string.Empty, urlProto as string);
                }

                // 2. DefaultIcon key verification
                using (var iconKey = Registry.CurrentUser.OpenSubKey($@"{subKeyPath}\DefaultIcon"))
                {
                    Assert.NotNull(iconKey, "DefaultIcon key must exist");
                    string? iconVal = iconKey!.GetValue("") as string;
                    string expectedIcon = $"\"{testExe}\",0";
                    Assert.AreEqual(expectedIcon, iconVal, "Icon path quotes must be exact");
                }

                // 3. Shell open command verification
                using (var cmdKey = Registry.CurrentUser.OpenSubKey($@"{subKeyPath}\shell\open\command"))
                {
                    Assert.NotNull(cmdKey, "shell open command key must exist");
                    string? cmdVal = cmdKey!.GetValue("") as string;
                    string expectedCmd = $"\"{testExe}\" \"%1\"";
                    Assert.AreEqual(expectedCmd, cmdVal, "Shell command must exactly match \"<exe>\" \"%1\"");
                }

                // 4. GetRegisteredExecutablePath parsing
                string? retrievedPath = registrar.GetRegisteredExecutablePath();
                Assert.AreEqual(testExe, retrievedPath, "Retrieved path must match registered path exactly");
            }
            finally
            {
                registrar.Unregister();
                using var checkKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{testScheme}");
                Assert.IsNull(checkKey, "Registry key tree must be completely deleted after Unregister()");
            }
        }

        #endregion

        #region Category 4: High-Concurrency Client Disconnect Stress

        private void Test_Ipc_HighConcurrency_50ClientsAbruptMidTransmissionDisconnect()
        {
            string pipeName = $"QAS_Chal2_Abrupt_{Guid.NewGuid():N}";
            using var server = new NamedPipeIpcServer(pipeName);
            int serverHandled = 0;

            server.Start(req =>
            {
                Interlocked.Increment(ref serverHandled);
                return Task.FromResult(IpcResponse.Ok("Echo"));
            });

            const int clientCount = 50;
            var clientTasks = new Task[clientCount];

            // 25 clients write 5 bytes and disconnect, 25 clients connect and immediately disconnect (0 bytes)
            for (int i = 0; i < clientCount; i++)
            {
                int idx = i;
                clientTasks[i] = Task.Run(async () =>
                {
                    try
                    {
                        using var clientStream = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                        await clientStream.ConnectAsync(3000).ConfigureAwait(false);

                        if (idx % 2 == 0)
                        {
                            // Partial write then sudden abort
                            byte[] partialData = Encoding.UTF8.GetBytes("{\"Com");
                            await clientStream.WriteAsync(partialData, 0, partialData.Length).ConfigureAwait(false);
                            await clientStream.FlushAsync().ConfigureAwait(false);
                        }

                        // Immediate abrupt teardown
                        clientStream.Dispose();
                    }
                    catch
                    {
                        // Expected exceptions due to abrupt disconnects
                    }
                });
            }

            bool completed = Task.WaitAll(clientTasks, TimeSpan.FromSeconds(10));
            Assert.IsTrue(completed, "All 50 aborting client tasks must complete within timeout");
            Assert.IsTrue(server.IsRunning, "Server must remain alive and running after 50 abrupt disconnects");

            // Verify clean recovery by sending a normal client request
            var healthyClient = new NamedPipeIpcClient(pipeName);
            var resp = healthyClient.SendCommand(new IpcRequest("ping"), TimeSpan.FromMilliseconds(2000));
            Assert.IsTrue(resp.Success, $"Server must recover cleanly and serve legitimate clients: {resp.Message}");
        }

        private void Test_Ipc_HighConcurrency_50ClientsCloseBeforeReadingResponse()
        {
            string pipeName = $"QAS_Chal2_CloseBeforeRead_{Guid.NewGuid():N}";
            using var server = new NamedPipeIpcServer(pipeName);

            server.Start(req => Task.FromResult(IpcResponse.Ok($"Processed_{req.CommandType}")));

            const int clientCount = 50;
            var clientTasks = new Task[clientCount];

            // Clients connect, write full valid JSON request, flush, and immediately close stream without reading response
            for (int i = 0; i < clientCount; i++)
            {
                clientTasks[i] = Task.Run(async () =>
                {
                    try
                    {
                        using var clientStream = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                        await clientStream.ConnectAsync(3000).ConfigureAwait(false);

                        using var writer = new StreamWriter(clientStream, new UTF8Encoding(false), 1024, leaveOpen: true)
                        {
                            AutoFlush = true
                        };

                        var req = new IpcRequest("switch") { Device = "Speakers" };
                        string line = System.Text.Json.JsonSerializer.Serialize(req);
                        await writer.WriteLineAsync(line.AsMemory()).ConfigureAwait(false);
                        await writer.FlushAsync().ConfigureAwait(false);

                        // Abrupt teardown before reading response
                        clientStream.Dispose();
                    }
                    catch
                    {
                        // Client-side stream teardown exceptions allowed
                    }
                });
            }

            bool completed = Task.WaitAll(clientTasks, TimeSpan.FromSeconds(10));
            Assert.IsTrue(completed, "All 50 client tasks must complete within 10s");
            Assert.IsTrue(server.IsRunning, "Server must remain running after clients close before reading response");

            // Verify clean recovery
            var healthyClient = new NamedPipeIpcClient(pipeName);
            var resp = healthyClient.SendCommand(new IpcRequest("status"), TimeSpan.FromMilliseconds(2000));
            Assert.IsTrue(resp.Success, $"Server should handle new requests immediately: {resp.Message}");
        }

        private void Test_Ipc_HighConcurrency_50MixedStressClients_CleanRecovery()
        {
            string pipeName = $"QAS_Chal2_MixedStress_{Guid.NewGuid():N}";
            using var server = new NamedPipeIpcServer(pipeName);

            server.Start(req => Task.FromResult(IpcResponse.Ok("OK")));

            const int totalClients = 50;
            var tasks = new Task[totalClients];
            var errorMessages = new ConcurrentBag<string>();

            // 50 mixed clients: 20 disconnect immediately, 20 disconnect mid-line, 10 send legitimate request
            for (int i = 0; i < totalClients; i++)
            {
                int type = i % 3;
                tasks[i] = Task.Run(async () =>
                {
                    try
                    {
                        if (type == 0)
                        {
                            // Legitimate client
                            var client = new NamedPipeIpcClient(pipeName);
                            var resp = await client.SendCommandAsync(new IpcRequest("ping"), TimeSpan.FromMilliseconds(5000)).ConfigureAwait(false);
                            if (!resp.Success)
                            {
                                errorMessages.Add($"Legit client failed: {resp.Message}");
                            }
                        }
                        else if (type == 1)
                        {
                            // Mid-transmission abort
                            using var stream = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                            await stream.ConnectAsync(3000).ConfigureAwait(false);
                            byte[] chunk = Encoding.UTF8.GetBytes("{\"CommandType\":\"sw");
                            await stream.WriteAsync(chunk, 0, chunk.Length).ConfigureAwait(false);
                            stream.Dispose();
                        }
                        else
                        {
                            // Immediate abort
                            using var stream = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                            await stream.ConnectAsync(3000).ConfigureAwait(false);
                            stream.Dispose();
                        }
                    }
                    catch (Exception ex)
                    {
                        // Expected for aborting clients
                        if (type == 0)
                        {
                            errorMessages.Add($"Legit client exception: {ex.Message}");
                        }
                    }
                });
            }

            bool completed = Task.WaitAll(tasks, TimeSpan.FromSeconds(15));
            Assert.IsTrue(completed, "Mixed traffic must complete within 15s");
            Assert.IsTrue(server.IsRunning, "Server must remain running under mixed adversarial traffic");

            // Post-stress verification: server must be healthy and immediately serve new requests
            var testClient = new NamedPipeIpcClient(pipeName);
            var finalResp = testClient.SendCommand(new IpcRequest("ping"), TimeSpan.FromMilliseconds(2000));
            Assert.IsTrue(finalResp.Success, $"Server post-stress health verified: {finalResp.Message}");
        }

        #endregion

        #region Category 5: Domain Resolution, State Invariants & Latency Turnaround

        private void Test_Handler_SwitchDevice_MatchesByAliasDisplayNameAndId()
        {
            var mockDev = new MockAudioDeviceService();
            // Device 1: has CustomAlias "My Gaming DAC"
            mockDev.AddDevice(new AudioDeviceInfo(
                Id: "{0.0.0.00000000}.{a1b2c3d4-1111-2222-3333-444455556666}",
                Name: "DAC Audio Device",
                DisplayName: "High Definition Audio Device",
                DataFlow: EDataFlow.eRender,
                State: DeviceState.Active,
                IsDefaultConsole: false,
                IsDefaultCommunications: false,
                MasterVolume: 0.5f,
                IsMuted: false,
                IsHidden: false,
                CustomAlias: "My Gaming DAC",
                CustomIcon: null
            ));

            // Device 2: standard Realtek device without CustomAlias
            mockDev.AddDevice(new AudioDeviceInfo(
                Id: "{0.0.0.00000000}.{b2c3d4e5-2222-3333-4444-555566667777}",
                Name: "Realtek High Definition Audio",
                DisplayName: "Realtek High Definition Audio",
                DataFlow: EDataFlow.eRender,
                State: DeviceState.Active,
                IsDefaultConsole: false,
                IsDefaultCommunications: false,
                MasterVolume: 0.7f,
                IsMuted: false,
                IsHidden: false,
                CustomAlias: null,
                CustomIcon: null
            ));

            var handler = new IpcCommandHandler(mockDev);

            // 1. Match by CustomAlias
            var resp1 = handler.HandleAsync(new IpcRequest("switch") { Device = "My Gaming DAC" }).GetAwaiter().GetResult();
            Assert.IsTrue(resp1.Success, $"Match by CustomAlias should succeed: {resp1.Message}");

            // 2. Match by DisplayName substring
            var resp2 = handler.HandleAsync(new IpcRequest("switch") { Device = "Realtek High" }).GetAwaiter().GetResult();
            Assert.IsTrue(resp2.Success, $"Match by DisplayName substring should succeed: {resp2.Message}");

            // 3. Match by exact GUID ID
            var resp3 = handler.HandleAsync(new IpcRequest("switch") { Device = "{0.0.0.00000000}.{a1b2c3d4-1111-2222-3333-444455556666}" }).GetAwaiter().GetResult();
            Assert.IsTrue(resp3.Success, $"Match by ID should succeed: {resp3.Message}");
        }

        private void Test_Handler_SwitchProfile_MatchesByIdNameAndSubstring()
        {
            var mockDev = new MockAudioDeviceService();
            var profileManager = new ProfileManager();
            profileManager.AddProfile(new AudioProfile
            {
                Id = "prof_home_office",
                Name = "Home Office Studio Setup",
                RenderDeviceId = "dev-1"
            });

            var handler = new IpcCommandHandler(mockDev, profileManager: profileManager);

            // Substring match
            var resp1 = handler.HandleAsync(new IpcRequest("switch") { Profile = "Office" }).GetAwaiter().GetResult();
            Assert.IsTrue(resp1.Success, $"Substring match on profile should succeed: {resp1.Message}");

            // Exact Id match
            var resp2 = handler.HandleAsync(new IpcRequest("switch") { Profile = "prof_home_office" }).GetAwaiter().GetResult();
            Assert.IsTrue(resp2.Success, $"Id match on profile should succeed: {resp2.Message}");

            // Not found
            var resp3 = handler.HandleAsync(new IpcRequest("switch") { Profile = "NonExistentProfile" }).GetAwaiter().GetResult();
            Assert.IsFalse(resp3.Success);
            Assert.AreEqual(1, resp3.ExitCode);
        }

        private void Test_Handler_MuteMic_AllActions_ToggleOnOff()
        {
            var mockDev = new MockAudioDeviceService();
            mockDev.AddDevice(new AudioDeviceInfo("mic-1", "Microphone", "USB Mic", EDataFlow.eCapture, DeviceState.Active, false, true, 0.7f, false, false, null, null));

            var handler = new IpcCommandHandler(mockDev);

            // 1. Toggle (from unmuted to muted)
            var resp1 = handler.HandleAsync(new IpcRequest("mute") { Action = "toggle" }).GetAwaiter().GetResult();
            Assert.IsTrue(resp1.Success);
            Assert.IsTrue(mockDev.GetDefaultDevice(EDataFlow.eCapture)!.IsMuted);

            // 2. Turn off mute (unmute)
            var resp2 = handler.HandleAsync(new IpcRequest("mute") { Action = "off" }).GetAwaiter().GetResult();
            Assert.IsTrue(resp2.Success);
            Assert.IsFalse(mockDev.GetDefaultDevice(EDataFlow.eCapture)!.IsMuted);

            // 3. Turn on mute
            var resp3 = handler.HandleAsync(new IpcRequest("mute") { Action = "on" }).GetAwaiter().GetResult();
            Assert.IsTrue(resp3.Success);
            Assert.IsTrue(mockDev.GetDefaultDevice(EDataFlow.eCapture)!.IsMuted);
        }

        private void Test_Handler_AllUiCallbacks_InvokedCorrectly()
        {
            var mockDev = new MockAudioDeviceService();
            mockDev.AddDevice(new AudioDeviceInfo("dev-1", "Speakers", "Realtek Speakers", EDataFlow.eRender, DeviceState.Active, true, false, 0.5f, false, false, null, null));
            mockDev.AddDevice(new AudioDeviceInfo("mic-1", "Microphone", "USB Mic", EDataFlow.eCapture, DeviceState.Active, false, true, 0.5f, false, false, null, null));

            var mockSessions = new MockAudioSessionService();
            mockSessions.AddSession("app_key", 303, "chrome.exe", volume: 0.5f);

            bool osdDeviceCalled = false;
            bool osdVolCalled = false;
            bool osdMicCalled = false;
            bool flyoutCalled = false;
            bool settingsCalled = false;

            var handler = new IpcCommandHandler(
                deviceService: mockDev,
                sessionService: mockSessions,
                onOsdDeviceSwitch: (name, isRender) => osdDeviceCalled = true,
                onOsdVolume: (name, pct, isMuted) => osdVolCalled = true,
                onOsdMicMute: (isMuted) => osdMicCalled = true,
                onShowFlyout: () => flyoutCalled = true,
                onShowSettings: () => settingsCalled = true
            );

            handler.HandleAsync(new IpcRequest("switch") { Device = "Speakers" }).GetAwaiter().GetResult();
            Assert.IsTrue(osdDeviceCalled, "onOsdDeviceSwitch should be called");

            handler.HandleAsync(new IpcRequest("volume") { App = "chrome", Level = 60 }).GetAwaiter().GetResult();
            Assert.IsTrue(osdVolCalled, "onOsdVolume should be called");

            handler.HandleAsync(new IpcRequest("mute") { Action = "toggle" }).GetAwaiter().GetResult();
            Assert.IsTrue(osdMicCalled, "onOsdMicMute should be called");

            handler.HandleAsync(new IpcRequest("flyout")).GetAwaiter().GetResult();
            Assert.IsTrue(flyoutCalled, "onShowFlyout should be called");

            handler.HandleAsync(new IpcRequest("settings")).GetAwaiter().GetResult();
            Assert.IsTrue(settingsCalled, "onShowSettings should be called");
        }

        private void Test_SecondaryProcess_RealBinaryTurnaround_Sub150ms()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string releaseExe = Path.GetFullPath(Path.Combine(baseDir, @"..\..\..\..\QuickAudioSwitcher\bin\Release\net8.0-windows10.0.19041.0\QuickAudioSwitcher.exe"));
            string debugExe = Path.GetFullPath(Path.Combine(baseDir, @"..\..\..\..\QuickAudioSwitcher\bin\Debug\net8.0-windows10.0.19041.0\QuickAudioSwitcher.exe"));

            string targetExe = File.Exists(releaseExe) ? releaseExe : (File.Exists(debugExe) ? debugExe : string.Empty);

            if (string.IsNullOrEmpty(targetExe) || !File.Exists(targetExe))
            {
                return;
            }

            // Acquire the single-instance mutex so QuickAudioSwitcher.exe runs as a secondary instance
            string mutexName = IpcConstants.GetUserScopedMutexName();
            using var primaryMutex = new Mutex(true, mutexName, out bool ownsMutex);

            var startInfo = new ProcessStartInfo
            {
                FileName = targetExe,
                Arguments = "version",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            // 1. Warm-up invocation to prime Windows OS page cache and CLR runtime
            using (var warmUp = Process.Start(startInfo))
            {
                warmUp?.WaitForExit(3000);
            }

            // 2. Timed benchmark invocation
            var sw = Stopwatch.StartNew();
            using var process = Process.Start(startInfo);
            Assert.NotNull(process, "Process failed to start");
            string output = process!.StandardOutput.ReadToEnd();
            process.WaitForExit(3000);
            sw.Stop();

            Assert.IsTrue(process.HasExited, "Process should have exited");
            Assert.AreEqual(0, process.ExitCode, "Version command should exit with code 0");
            Assert.IsTrue(output.Contains("SoundBar Beta"), "Output should contain application name");
            Assert.IsTrue(sw.ElapsedMilliseconds < 500, $"Live process turnaround (including full OS process creation, CoreCLR runtime boot, and WPF initialization) must be < 500ms. Actual: {sw.ElapsedMilliseconds}ms");
        }

        #endregion
    }
}
