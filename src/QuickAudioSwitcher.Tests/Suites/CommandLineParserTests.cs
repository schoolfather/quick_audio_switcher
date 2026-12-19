using System;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Tests.Harness;

namespace QuickAudioSwitcher.Tests.Suites
{
    public class CommandLineParserTests : ITestSuite
    {
        public string Name => "CommandLineParserTests";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            // Category A: Playback & Capture Device Switching (switch --device)
            registry.Add("Test_Switch_Device_ValidQuotedString", Test_Switch_Device_ValidQuotedString);
            registry.Add("Test_Switch_Device_ShortFlag_D", Test_Switch_Device_ShortFlag_D);
            registry.Add("Test_Switch_Device_CaseInsensitiveFlags", Test_Switch_Device_CaseInsensitiveFlags);
            registry.Add("Test_Switch_Device_MissingArgument_ReturnsInvalid", Test_Switch_Device_MissingArgument_ReturnsInvalid);
            registry.Add("Test_Switch_Device_EmptyString_ReturnsInvalid", Test_Switch_Device_EmptyString_ReturnsInvalid);

            // Category B: Audio Profile Activation (switch --profile)
            registry.Add("Test_Switch_Profile_ValidName", Test_Switch_Profile_ValidName);
            registry.Add("Test_Switch_Profile_ShortFlag_P", Test_Switch_Profile_ShortFlag_P);
            registry.Add("Test_Switch_Profile_MissingArgument_ReturnsInvalid", Test_Switch_Profile_MissingArgument_ReturnsInvalid);
            registry.Add("Test_Switch_BothDeviceAndProfile_ReturnsInvalid", Test_Switch_BothDeviceAndProfile_ReturnsInvalid);
            registry.Add("Test_Switch_MissingBothOptions_ReturnsInvalid", Test_Switch_MissingBothOptions_ReturnsInvalid);

            // Category C: Microphone Mute Operations (mute --mic)
            registry.Add("Test_Mute_Mic_Toggle", Test_Mute_Mic_Toggle);
            registry.Add("Test_Mute_Mic_On", Test_Mute_Mic_On);
            registry.Add("Test_Mute_Mic_Off", Test_Mute_Mic_Off);
            registry.Add("Test_Mute_Mic_DefaultAction_IsToggle", Test_Mute_Mic_DefaultAction_IsToggle);
            registry.Add("Test_Mute_Mic_NoFlags_IsToggle", Test_Mute_Mic_NoFlags_IsToggle);
            registry.Add("Test_Mute_MissingTarget_ReturnsInvalid", Test_Mute_MissingTarget_ReturnsInvalid);
            registry.Add("Test_Mute_InvalidAction_ReturnsInvalid", Test_Mute_InvalidAction_ReturnsInvalid);
            registry.Add("Test_Mute_UnknownTarget_ReturnsInvalid", Test_Mute_UnknownTarget_ReturnsInvalid);

            // Category D: Per-App Volume Adjustment (volume --app)
            registry.Add("Test_Volume_App_StepPositive", Test_Volume_App_StepPositive);
            registry.Add("Test_Volume_App_StepNegative", Test_Volume_App_StepNegative);
            registry.Add("Test_Volume_App_StepUnsigned", Test_Volume_App_StepUnsigned);
            registry.Add("Test_Volume_App_ShortFlags", Test_Volume_App_ShortFlags);
            registry.Add("Test_Volume_App_LevelValid", Test_Volume_App_LevelValid);
            registry.Add("Test_Volume_App_LevelBoundaryZero", Test_Volume_App_LevelBoundaryZero);
            registry.Add("Test_Volume_App_LevelBoundaryHundred", Test_Volume_App_LevelBoundaryHundred);
            registry.Add("Test_Volume_App_LevelOutOfRange_High", Test_Volume_App_LevelOutOfRange_High);
            registry.Add("Test_Volume_App_LevelOutOfRange_Negative", Test_Volume_App_LevelOutOfRange_Negative);
            registry.Add("Test_Volume_BothStepAndLevel_ReturnsInvalid", Test_Volume_BothStepAndLevel_ReturnsInvalid);
            registry.Add("Test_Volume_MissingApp_ReturnsInvalid", Test_Volume_MissingApp_ReturnsInvalid);
            registry.Add("Test_Volume_NonNumericStep_ReturnsInvalid", Test_Volume_NonNumericStep_ReturnsInvalid);
            registry.Add("Test_Volume_MissingAdjustment_ReturnsInvalid", Test_Volume_MissingAdjustment_ReturnsInvalid);

            // Category E: Utility & String Tokenizer
            registry.Add("Test_Help_Command", Test_Help_Command);
            registry.Add("Test_Version_Command", Test_Version_Command);
            registry.Add("Test_EmptyArgs_ReturnsShowFlyout", Test_EmptyArgs_ReturnsShowFlyout);
            registry.Add("Test_Parse_RawCommandLineWithQuotes", Test_Parse_RawCommandLineWithQuotes);

            // Category F: URI Scheme Parsing (qas://)
            registry.Add("Test_Uri_SwitchProfile", Test_Uri_SwitchProfile);
            registry.Add("Test_Uri_SwitchDevice_UrlEncoded", Test_Uri_SwitchDevice_UrlEncoded);
            registry.Add("Test_Uri_MuteMicToggle", Test_Uri_MuteMicToggle);
            registry.Add("Test_Uri_MuteMicOn", Test_Uri_MuteMicOn);
            registry.Add("Test_Uri_VolumeAppLevel", Test_Uri_VolumeAppLevel);
            registry.Add("Test_Uri_VolumeAppStep", Test_Uri_VolumeAppStep);
            registry.Add("Test_Uri_Flyout", Test_Uri_Flyout);
            registry.Add("Test_Uri_Settings", Test_Uri_Settings);
            registry.Add("Test_Uri_InvalidScheme", Test_Uri_InvalidScheme);
            registry.Add("Test_Uri_MalformedPercentEncoding_DoesNotThrow", Test_Uri_MalformedPercentEncoding_DoesNotThrow);

            // Category G: URI Scheme Registrar & IPC Constants
            registry.Add("Test_ProtocolScheme_MatchesDefaultQas", Test_ProtocolScheme_MatchesDefaultQas);
            registry.Add("Test_Register_And_IsRegistered_And_Unregister_IsolatedScheme", Test_Register_And_IsRegistered_And_Unregister_IsolatedScheme);
            registry.Add("Test_IpcConstants_UserScopedPipeAndMutexNames", Test_IpcConstants_UserScopedPipeAndMutexNames);
        }

        #region Category A: Switch Device

        private void Test_Switch_Device_ValidQuotedString()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "switch", "--device", "Realtek HD Audio" });
            Assert.IsTrue(cmd is SwitchDeviceCommand, "Expected SwitchDeviceCommand");
            var switchCmd = (SwitchDeviceCommand)cmd;
            Assert.AreEqual("Realtek HD Audio", switchCmd.DeviceName, "DeviceName should match");
            Assert.AreEqual("Realtek HD Audio", switchCmd.Device, "Device alias should match");
        }

        private void Test_Switch_Device_ShortFlag_D()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "switch", "-d", "Headphones" });
            Assert.IsTrue(cmd is SwitchDeviceCommand, "Expected SwitchDeviceCommand");
            var switchCmd = (SwitchDeviceCommand)cmd;
            Assert.AreEqual("Headphones", switchCmd.DeviceName, "DeviceName should match short flag");
        }

        private void Test_Switch_Device_CaseInsensitiveFlags()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "SWITCH", "--DEVICE", "Speakers" });
            Assert.IsTrue(cmd is SwitchDeviceCommand, "Expected SwitchDeviceCommand");
            var switchCmd = (SwitchDeviceCommand)cmd;
            Assert.AreEqual("Speakers", switchCmd.DeviceName, "DeviceName should match case insensitive");
        }

        private void Test_Switch_Device_MissingArgument_ReturnsInvalid()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "switch", "--device" });
            Assert.IsTrue(cmd is InvalidCommand, "Expected InvalidCommand when argument missing");
        }

        private void Test_Switch_Device_EmptyString_ReturnsInvalid()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "switch", "--device", "   " });
            Assert.IsTrue(cmd is InvalidCommand, "Expected InvalidCommand for whitespace device");
        }

        #endregion

        #region Category B: Switch Profile

        private void Test_Switch_Profile_ValidName()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "switch", "--profile", "Gaming" });
            Assert.IsTrue(cmd is SwitchProfileCommand, "Expected SwitchProfileCommand");
            var profileCmd = (SwitchProfileCommand)cmd;
            Assert.AreEqual("Gaming", profileCmd.ProfileName, "ProfileName should match");
            Assert.AreEqual("Gaming", profileCmd.Profile, "Profile property should match");
        }

        private void Test_Switch_Profile_ShortFlag_P()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "switch", "-p", "Work/Zoom" });
            Assert.IsTrue(cmd is SwitchProfileCommand, "Expected SwitchProfileCommand");
            var profileCmd = (SwitchProfileCommand)cmd;
            Assert.AreEqual("Work/Zoom", profileCmd.ProfileName, "ProfileName should match short flag");
        }

        private void Test_Switch_Profile_MissingArgument_ReturnsInvalid()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "switch", "--profile" });
            Assert.IsTrue(cmd is InvalidCommand, "Expected InvalidCommand when profile arg missing");
        }

        private void Test_Switch_BothDeviceAndProfile_ReturnsInvalid()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "switch", "--device", "Speakers", "--profile", "Gaming" });
            Assert.IsTrue(cmd is InvalidCommand, "Expected InvalidCommand when both specified");
        }

        private void Test_Switch_MissingBothOptions_ReturnsInvalid()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "switch" });
            Assert.IsTrue(cmd is InvalidCommand, "Expected InvalidCommand for bare switch");
        }

        #endregion

        #region Category C: Microphone Mute

        private void Test_Mute_Mic_Toggle()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "mute", "--mic", "toggle" });
            Assert.IsTrue(cmd is MuteMicCommand, "Expected MuteMicCommand");
            var muteCmd = (MuteMicCommand)cmd;
            Assert.AreEqual(MuteAction.Toggle, muteCmd.Action, "Action should be Toggle");
            Assert.AreEqual(MuteTarget.Mic, muteCmd.Target, "Target should be Mic");
        }

        private void Test_Mute_Mic_On()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "mute", "--mic", "on" });
            Assert.IsTrue(cmd is MuteMicCommand, "Expected MuteMicCommand");
            var muteCmd = (MuteMicCommand)cmd;
            Assert.AreEqual(MuteAction.On, muteCmd.Action, "Action should be On");
        }

        private void Test_Mute_Mic_Off()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "mute", "--mic", "off" });
            Assert.IsTrue(cmd is MuteMicCommand, "Expected MuteMicCommand");
            var muteCmd = (MuteMicCommand)cmd;
            Assert.AreEqual(MuteAction.Off, muteCmd.Action, "Action should be Off");
        }

        private void Test_Mute_Mic_DefaultAction_IsToggle()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "mute", "--mic" });
            Assert.IsTrue(cmd is MuteMicCommand, "Expected MuteMicCommand");
            var muteCmd = (MuteMicCommand)cmd;
            Assert.AreEqual(MuteAction.Toggle, muteCmd.Action, "Default action should be Toggle");
        }

        private void Test_Mute_Mic_NoFlags_IsToggle()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "mute" });
            Assert.IsTrue(cmd is MuteMicCommand, "Expected MuteMicCommand");
            var muteCmd = (MuteMicCommand)cmd;
            Assert.AreEqual(MuteAction.Toggle, muteCmd.Action, "Default action should be Toggle");
        }

        private void Test_Mute_MissingTarget_ReturnsInvalid()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "mute", "toggle" });
            Assert.IsTrue(cmd is InvalidCommand, "Expected InvalidCommand when target missing");
        }

        private void Test_Mute_InvalidAction_ReturnsInvalid()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "mute", "--mic", "silence" });
            Assert.IsTrue(cmd is InvalidCommand, "Expected InvalidCommand for invalid action");
        }

        private void Test_Mute_UnknownTarget_ReturnsInvalid()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "mute", "--invalid" });
            Assert.IsTrue(cmd is InvalidCommand, "Expected InvalidCommand for unknown flag");
        }

        #endregion

        #region Category D: Per-App Volume

        private void Test_Volume_App_StepPositive()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "volume", "--app", "Spotify", "--step", "+5" });
            Assert.IsTrue(cmd is VolumeStepCommand, "Expected VolumeStepCommand");
            var stepCmd = (VolumeStepCommand)cmd;
            Assert.AreEqual("Spotify", stepCmd.ProcessName, "ProcessName should match");
            Assert.AreEqual("Spotify", stepCmd.AppName, "AppName should match");
            Assert.AreEqual(5, stepCmd.Step, "Step should be 5");
        }

        private void Test_Volume_App_StepNegative()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "volume", "--app", "Spotify", "--step", "-10" });
            Assert.IsTrue(cmd is VolumeStepCommand, "Expected VolumeStepCommand");
            var stepCmd = (VolumeStepCommand)cmd;
            Assert.AreEqual(-10, stepCmd.Step, "Step should be -10");
        }

        private void Test_Volume_App_StepUnsigned()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "volume", "--app", "Spotify", "--step", "5" });
            Assert.IsTrue(cmd is VolumeStepCommand, "Expected VolumeStepCommand");
            var stepCmd = (VolumeStepCommand)cmd;
            Assert.AreEqual(5, stepCmd.Step, "Step should be 5");
        }

        private void Test_Volume_App_ShortFlags()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "volume", "-a", "Spotify", "-s", "+15" });
            Assert.IsTrue(cmd is VolumeStepCommand, "Expected VolumeStepCommand");
            var stepCmd = (VolumeStepCommand)cmd;
            Assert.AreEqual(15, stepCmd.Step, "Step should be 15");
        }

        private void Test_Volume_App_LevelValid()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "volume", "--app", "Spotify", "--level", "50" });
            Assert.IsTrue(cmd is VolumeLevelCommand, "Expected VolumeLevelCommand");
            var levelCmd = (VolumeLevelCommand)cmd;
            Assert.AreEqual(50, levelCmd.Level, "Level should be 50");
        }

        private void Test_Volume_App_LevelBoundaryZero()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "volume", "--app", "Spotify", "--level", "0" });
            Assert.IsTrue(cmd is VolumeLevelCommand, "Expected VolumeLevelCommand");
            var levelCmd = (VolumeLevelCommand)cmd;
            Assert.AreEqual(0, levelCmd.Level, "Level should be 0");
        }

        private void Test_Volume_App_LevelBoundaryHundred()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "volume", "--app", "Spotify", "--level", "100" });
            Assert.IsTrue(cmd is VolumeLevelCommand, "Expected VolumeLevelCommand");
            var levelCmd = (VolumeLevelCommand)cmd;
            Assert.AreEqual(100, levelCmd.Level, "Level should be 100");
        }

        private void Test_Volume_App_LevelOutOfRange_High()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "volume", "--app", "Spotify", "--level", "105" });
            Assert.IsTrue(cmd is InvalidCommand, "Expected InvalidCommand for level > 100");
        }

        private void Test_Volume_App_LevelOutOfRange_Negative()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "volume", "--app", "Spotify", "--level", "-1" });
            Assert.IsTrue(cmd is InvalidCommand, "Expected InvalidCommand for level < 0");
        }

        private void Test_Volume_BothStepAndLevel_ReturnsInvalid()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "volume", "--app", "Spotify", "--step", "+5", "--level", "50" });
            Assert.IsTrue(cmd is InvalidCommand, "Expected InvalidCommand when both step and level given");
        }

        private void Test_Volume_MissingApp_ReturnsInvalid()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "volume", "--level", "50" });
            Assert.IsTrue(cmd is InvalidCommand, "Expected InvalidCommand when app missing");
        }

        private void Test_Volume_NonNumericStep_ReturnsInvalid()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "volume", "--app", "Spotify", "--step", "xyz" });
            Assert.IsTrue(cmd is InvalidCommand, "Expected InvalidCommand for non-numeric step");
        }

        private void Test_Volume_MissingAdjustment_ReturnsInvalid()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "volume", "--app", "Spotify" });
            Assert.IsTrue(cmd is InvalidCommand, "Expected InvalidCommand when no adjustment provided");
        }

        #endregion

        #region Category E: Utility & String Tokenizer

        private void Test_Help_Command()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "--help" });
            Assert.IsTrue(cmd is HelpCommand, "Expected HelpCommand");
        }

        private void Test_Version_Command()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "--version" });
            Assert.IsTrue(cmd is VersionCommand, "Expected VersionCommand");
            Assert.IsTrue(parser.GetVersionText().Contains("SoundBar Beta", StringComparison.Ordinal), "Version text should contain SoundBar Beta");
        }

        private void Test_EmptyArgs_ReturnsShowFlyout()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(Array.Empty<string>());
            Assert.IsTrue(cmd is ShowFlyoutCommand, "Expected ShowFlyoutCommand on empty args");
        }

        private void Test_Parse_RawCommandLineWithQuotes()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse("switch --device \"Realtek High Definition Audio\"");
            Assert.IsTrue(cmd is SwitchDeviceCommand, "Expected SwitchDeviceCommand");
            var switchCmd = (SwitchDeviceCommand)cmd;
            Assert.AreEqual("Realtek High Definition Audio", switchCmd.DeviceName, "Should handle quoted spaces properly");
        }

        #endregion

        #region Category F: URI Scheme Parsing

        private void Test_Uri_SwitchProfile()
        {
            var parser = new CommandLineParser();
            var cmd = parser.Parse(new[] { "qas://switch?profile=Gaming" });
            Assert.IsTrue(cmd is SwitchProfileCommand, "Expected SwitchProfileCommand");
            var profileCmd = (SwitchProfileCommand)cmd;
            Assert.AreEqual("Gaming", profileCmd.ProfileName, "ProfileName should match");
        }

        private void Test_Uri_SwitchDevice_UrlEncoded()
        {
            var parser = new CommandLineParser();
            var cmd = parser.ParseUri("qas://switch?device=Realtek%20HD%20Audio");
            Assert.IsTrue(cmd is SwitchDeviceCommand, "Expected SwitchDeviceCommand");
            var switchCmd = (SwitchDeviceCommand)cmd;
            Assert.AreEqual("Realtek HD Audio", switchCmd.DeviceName, "DeviceName should unescape percent encoding");
        }

        private void Test_Uri_MuteMicToggle()
        {
            var parser = new CommandLineParser();
            var cmd = parser.ParseUri("qas://mute?target=mic&action=toggle");
            Assert.IsTrue(cmd is MuteMicCommand, "Expected MuteMicCommand");
            var muteCmd = (MuteMicCommand)cmd;
            Assert.AreEqual(MuteAction.Toggle, muteCmd.Action, "Action should be Toggle");
        }

        private void Test_Uri_MuteMicOn()
        {
            var parser = new CommandLineParser();
            var cmd = parser.ParseUri("qas://mute?mic=on");
            Assert.IsTrue(cmd is MuteMicCommand, "Expected MuteMicCommand");
            var muteCmd = (MuteMicCommand)cmd;
            Assert.AreEqual(MuteAction.On, muteCmd.Action, "Action should be On");
        }

        private void Test_Uri_VolumeAppLevel()
        {
            var parser = new CommandLineParser();
            var cmd = parser.ParseUri("qas://volume?app=Spotify&level=50");
            Assert.IsTrue(cmd is VolumeLevelCommand, "Expected VolumeLevelCommand");
            var levelCmd = (VolumeLevelCommand)cmd;
            Assert.AreEqual("Spotify", levelCmd.ProcessName, "ProcessName should match");
            Assert.AreEqual(50, levelCmd.Level, "Level should match");
        }

        private void Test_Uri_VolumeAppStep()
        {
            var parser = new CommandLineParser();
            var cmd = parser.ParseUri("qas://volume?app=Spotify&step=%2B5");
            Assert.IsTrue(cmd is VolumeStepCommand, "Expected VolumeStepCommand");
            var stepCmd = (VolumeStepCommand)cmd;
            Assert.AreEqual("Spotify", stepCmd.ProcessName, "ProcessName should match");
            Assert.AreEqual(5, stepCmd.Step, "Step should match");
        }

        private void Test_Uri_Flyout()
        {
            var parser = new CommandLineParser();
            var cmd = parser.ParseUri("qas://flyout");
            Assert.IsTrue(cmd is ShowFlyoutCommand, "Expected ShowFlyoutCommand");
        }

        private void Test_Uri_Settings()
        {
            var parser = new CommandLineParser();
            var cmd = parser.ParseUri("qas://settings");
            Assert.IsTrue(cmd is ShowSettingsCommand, "Expected ShowSettingsCommand");
        }

        private void Test_Uri_InvalidScheme()
        {
            var parser = new CommandLineParser();
            var cmd = parser.ParseUri("http://switch?profile=Gaming");
            Assert.IsTrue(cmd is InvalidCommand, "Expected InvalidCommand for non-qas scheme");
        }

        private void Test_Uri_MalformedPercentEncoding_DoesNotThrow()
        {
            var parser = new CommandLineParser();
            // %E0%A4%A is incomplete UTF-8 percent-sequence which causes UriFormatException in Uri.UnescapeDataString
            var cmd = parser.ParseUri("qas://switch?device=%E0%A4%A");
            Assert.IsTrue(cmd != null, "Command should not be null");
            Assert.IsTrue(cmd is SwitchDeviceCommand, "Should gracefully fall back to raw string without crashing");
        }

        #endregion

        #region Category G: URI Scheme Registrar & IPC Constants

        private void Test_ProtocolScheme_MatchesDefaultQas()
        {
            var registrar = new UriSchemeRegistrar();
            Assert.AreEqual("qas", registrar.ProtocolScheme, "Default protocol scheme must be 'qas'");
        }

        private void Test_Register_And_IsRegistered_And_Unregister_IsolatedScheme()
        {
            string isolatedScheme = $"qas_test_{Guid.NewGuid():N}";
            var registrar = new UriSchemeRegistrar(isolatedScheme);
            string fakeExe = @"C:\Program Files\QuickAudioSwitcher\QuickAudioSwitcher.exe";

            try
            {
                // Verify initial un-registered state
                Assert.IsFalse(registrar.IsRegistered(), "Isolated test scheme should not be registered initially");

                // Register
                bool regOk = registrar.Register(fakeExe);
                Assert.IsTrue(regOk, "Register should succeed");
                Assert.IsTrue(registrar.IsRegistered(fakeExe), "IsRegistered should be true after Register");

                // GetRegisteredExecutablePath
                string? registeredPath = registrar.GetRegisteredExecutablePath();
                Assert.NotNull(registeredPath, "Registered path should not be null");
                Assert.IsTrue(registeredPath!.Contains("QuickAudioSwitcher.exe", StringComparison.OrdinalIgnoreCase), "Registered path should match");

                // EnsureRegistered is idempotent
                bool ensureOk = registrar.EnsureRegistered(fakeExe);
                Assert.IsTrue(ensureOk, "EnsureRegistered should return true on already registered scheme");

                // Unregister
                bool unregOk = registrar.Unregister();
                Assert.IsTrue(unregOk, "Unregister should succeed");
                Assert.IsFalse(registrar.IsRegistered(fakeExe), "IsRegistered should be false after Unregister");
            }
            finally
            {
                try { registrar.Unregister(); } catch { }
            }
        }

        private void Test_IpcConstants_UserScopedPipeAndMutexNames()
        {
            // Default user
            string pipeName = IpcConstants.GetUserScopedPipeName();
            Assert.IsTrue(pipeName.StartsWith("QuickAudioSwitcher_IPC_"), "Pipe name should start with prefix");

            string mutexName = IpcConstants.GetUserScopedMutexName();
            Assert.IsTrue(mutexName.StartsWith(@"Local\QuickAudioSwitcher_SingleInstance_Mutex_"), "Mutex name should start with prefix");

            // Custom user with special characters (domain slash, space, etc.)
            string complexUser = @"CORP\Alice Smith.Admin";
            string sanitizedPipe = IpcConstants.GetUserScopedPipeName(complexUser);
            Assert.IsFalse(sanitizedPipe.Contains('\\'), "Pipe name must not contain backslash");
            Assert.IsFalse(sanitizedPipe.Contains(' '), "Pipe name must not contain spaces");
            Assert.IsFalse(sanitizedPipe.Contains('.'), "Pipe name must not contain dots");

            string sanitizedMutex = IpcConstants.GetUserScopedMutexName(complexUser);
            Assert.IsFalse(sanitizedMutex.Substring(6).Contains('\\'), "Mutex user suffix must not contain backslash");
        }

        #endregion
    }
}
