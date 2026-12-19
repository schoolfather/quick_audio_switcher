using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public class CommandLineParser : ICommandLineParser
    {
        public CliCommand Parse(string[]? args)
        {
            if (args == null || args.Length == 0)
            {
                return new ShowFlyoutCommand();
            }

            // Single argument URI scheme detection
            if (args.Length == 1 && (args[0].StartsWith("qas:", StringComparison.OrdinalIgnoreCase) || args[0].StartsWith("qas://", StringComparison.OrdinalIgnoreCase)))
            {
                return ParseUri(args[0]);
            }

            string rawVerb = args[0].Trim();
            string verb = NormalizeVerb(rawVerb);

            return verb switch
            {
                "switch" => ParseSwitchCommand(args),
                "mute" => ParseMuteCommand(args),
                "volume" => ParseVolumeCommand(args),
                "flyout" or "show" => new ShowFlyoutCommand(),
                "settings" => new ShowSettingsCommand(),
                "status" => new StatusCommand(),
                "version" => new VersionCommand(),
                "help" => ParseHelpCommand(args),
                _ => new InvalidCommand($"Unknown command '{args[0]}'. Run 'QuickAudioSwitcher.exe help' for usage.", GetHelpText())
            };
        }

        public CliCommand Parse(string commandLine)
        {
            if (string.IsNullOrWhiteSpace(commandLine))
            {
                return new ShowFlyoutCommand();
            }

            string[] tokens = TokenizeCommandLine(commandLine);
            return Parse(tokens);
        }

        public CliCommand ParseUri(Uri uri)
        {
            if (uri == null)
            {
                return new InvalidCommand("URI cannot be null.");
            }

            return ParseUri(uri.OriginalString);
        }

        public CliCommand ParseUri(string uriString)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(uriString))
                {
                    return new InvalidCommand("URI string cannot be empty.");
                }

                uriString = uriString.Trim();
                if (!uriString.StartsWith("qas:", StringComparison.OrdinalIgnoreCase))
                {
                    return new InvalidCommand("Invalid URI scheme. Expected 'qas://' protocol.");
                }

                // Extract action and query string
                // Handle both hierarchical "qas://switch?profile=Gaming" and opaque "qas:switch?profile=Gaming"
                string remainder = uriString.Substring(4); // strip "qas:"
                while (remainder.StartsWith('/'))
                {
                    remainder = remainder.Substring(1);
                }

                string action;
                string queryString = string.Empty;

                int queryIdx = remainder.IndexOf('?');
                if (queryIdx >= 0)
                {
                    action = remainder.Substring(0, queryIdx).TrimEnd('/');
                    queryString = remainder.Substring(queryIdx + 1);
                }
                else
                {
                    action = remainder.TrimEnd('/');
                }

                var queryParams = ParseQueryString(queryString);
                string normalizedAction = action.ToLowerInvariant();

                return normalizedAction switch
                {
                    "switch" => ParseUriSwitch(queryParams),
                    "mute" => ParseUriMute(queryParams),
                    "volume" => ParseUriVolume(queryParams),
                    "flyout" or "show" => new ShowFlyoutCommand(),
                    "settings" => new ShowSettingsCommand(),
                    "status" => new StatusCommand(),
                    "version" => new VersionCommand(),
                    "help" => new HelpCommand(queryParams.GetValueOrDefault("topic")),
                    _ => new InvalidCommand($"Unknown URI action '{action}'. Supported actions: switch, mute, volume, flyout, settings, status.")
                };
            }
            catch (Exception ex)
            {
                return new InvalidCommand($"Malformed URI: {ex.Message}");
            }
        }

        private CliCommand ParseUriSwitch(Dictionary<string, string> query)
        {
            query.TryGetValue("device", out string? device);
            query.TryGetValue("profile", out string? profile);

            if (!string.IsNullOrWhiteSpace(device) && !string.IsNullOrWhiteSpace(profile))
            {
                return new InvalidCommand("URI 'switch' cannot specify both 'device' and 'profile'.", GetHelpText("switch"));
            }

            if (!string.IsNullOrWhiteSpace(device))
            {
                return new SwitchDeviceCommand(device);
            }

            if (!string.IsNullOrWhiteSpace(profile))
            {
                return new SwitchProfileCommand(profile);
            }

            return new InvalidCommand("URI 'switch' requires 'device' or 'profile' parameter.", GetHelpText("switch"));
        }

        private CliCommand ParseUriMute(Dictionary<string, string> query)
        {
            // query might have target=mic&action=toggle, mic=toggle, action=toggle, or just qas://mute
            string? target = query.GetValueOrDefault("target");
            string? actionStr = query.GetValueOrDefault("action");
            string? micVal = query.GetValueOrDefault("mic");

            if (!string.IsNullOrWhiteSpace(micVal) && string.IsNullOrWhiteSpace(actionStr))
            {
                actionStr = micVal;
            }

            MuteAction action = MuteAction.Toggle;
            if (!string.IsNullOrWhiteSpace(actionStr))
            {
                if (string.Equals(actionStr, "on", StringComparison.OrdinalIgnoreCase))
                    action = MuteAction.On;
                else if (string.Equals(actionStr, "off", StringComparison.OrdinalIgnoreCase))
                    action = MuteAction.Off;
                else if (string.Equals(actionStr, "toggle", StringComparison.OrdinalIgnoreCase))
                    action = MuteAction.Toggle;
                else
                    return new InvalidCommand($"Invalid mute action '{actionStr}'. Allowed actions: toggle, on, off.", GetHelpText("mute"));
            }

            return new MuteMicCommand(action);
        }

        private CliCommand ParseUriVolume(Dictionary<string, string> query)
        {
            if (!query.TryGetValue("app", out string? app) || string.IsNullOrWhiteSpace(app))
            {
                if (!query.TryGetValue("process", out app) || string.IsNullOrWhiteSpace(app))
                {
                    return new InvalidCommand("URI 'volume' requires 'app' parameter.", GetHelpText("volume"));
                }
            }

            query.TryGetValue("step", out string? stepStr);
            query.TryGetValue("level", out string? levelStr);

            if (!string.IsNullOrWhiteSpace(stepStr) && !string.IsNullOrWhiteSpace(levelStr))
            {
                return new InvalidCommand("URI 'volume' cannot specify both 'step' and 'level'.", GetHelpText("volume"));
            }

            if (!string.IsNullOrWhiteSpace(stepStr))
            {
                stepStr = stepStr.Trim();
                if (stepStr.StartsWith(' '))
                    stepStr = "+" + stepStr.TrimStart();

                if (!int.TryParse(stepStr, NumberStyles.Integer | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int step))
                {
                    return new InvalidCommand($"Invalid volume step '{stepStr}'. Step must be an integer (e.g. +5, -10).", GetHelpText("volume"));
                }
                return new VolumeStepCommand(app, step);
            }

            if (!string.IsNullOrWhiteSpace(levelStr))
            {
                levelStr = levelStr.Trim();
                if (!int.TryParse(levelStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int level))
                {
                    return new InvalidCommand($"Invalid volume level '{levelStr}'. Level must be an integer between 0 and 100.", GetHelpText("volume"));
                }

                if (level < 0 || level > 100)
                {
                    return new InvalidCommand($"Volume level {level} is out of range. Level must be between 0 and 100.", GetHelpText("volume"));
                }

                return new VolumeLevelCommand(app, level);
            }

            return new InvalidCommand("URI 'volume' requires 'step' or 'level' parameter.", GetHelpText("volume"));
        }

        private CliCommand ParseSwitchCommand(string[] args)
        {
            string? device = null;
            string? profile = null;
            bool hasDeviceFlag = false;
            bool hasProfileFlag = false;

            for (int i = 1; i < args.Length; i++)
            {
                string token = args[i];

                if (IsOption(token, "device", "d"))
                {
                    hasDeviceFlag = true;
                    if (i + 1 < args.Length && !args[i + 1].StartsWith('-') && !args[i + 1].StartsWith('/'))
                    {
                        device = args[++i].Trim();
                    }
                    else
                    {
                        return new InvalidCommand("Option '--device' requires a non-empty device name or ID.", GetHelpText("switch"));
                    }
                }
                else if (IsOption(token, "profile", "p"))
                {
                    hasProfileFlag = true;
                    if (i + 1 < args.Length && !args[i + 1].StartsWith('-') && !args[i + 1].StartsWith('/'))
                    {
                        profile = args[++i].Trim();
                    }
                    else
                    {
                        return new InvalidCommand("Option '--profile' requires a non-empty profile name.", GetHelpText("switch"));
                    }
                }
                else
                {
                    return new InvalidCommand($"Unknown option '{token}' for switch command.", GetHelpText("switch"));
                }
            }

            if (hasDeviceFlag && hasProfileFlag)
            {
                return new InvalidCommand("Cannot specify both --device and --profile in a single switch command.", GetHelpText("switch"));
            }

            if (hasDeviceFlag)
            {
                if (string.IsNullOrWhiteSpace(device))
                {
                    return new InvalidCommand("Option '--device' requires a non-empty device name or ID.", GetHelpText("switch"));
                }
                return new SwitchDeviceCommand(device);
            }

            if (hasProfileFlag)
            {
                if (string.IsNullOrWhiteSpace(profile))
                {
                    return new InvalidCommand("Option '--profile' requires a non-empty profile name.", GetHelpText("switch"));
                }
                return new SwitchProfileCommand(profile);
            }

            return new InvalidCommand("Missing required switch option. Specify --device <name> or --profile <name>.", GetHelpText("switch"));
        }

        private CliCommand ParseMuteCommand(string[] args)
        {
            if (args.Length == 1)
            {
                return new MuteMicCommand(MuteAction.Toggle);
            }

            MuteAction action = MuteAction.Toggle;
            bool hasTarget = false;
            string? rawAction = null;

            for (int i = 1; i < args.Length; i++)
            {
                string token = args[i];
                if (IsOption(token, "mic", "m") || string.Equals(token, "mic", StringComparison.OrdinalIgnoreCase))
                {
                    hasTarget = true;
                    if (i + 1 < args.Length && !args[i + 1].StartsWith('-') && !args[i + 1].StartsWith('/'))
                    {
                        rawAction = args[++i];
                    }
                }
                else if (token.StartsWith('-') || token.StartsWith('/'))
                {
                    return new InvalidCommand($"Unknown mute target '{token}'. Supported target: --mic.", GetHelpText("mute"));
                }
                else
                {
                    if (!hasTarget)
                    {
                        return new InvalidCommand($"Missing mute target before '{token}'. Supported target: --mic.", GetHelpText("mute"));
                    }
                    rawAction = token;
                }
            }

            if (!hasTarget)
            {
                return new InvalidCommand("Missing required mute target. Specify --mic.", GetHelpText("mute"));
            }

            if (!string.IsNullOrWhiteSpace(rawAction))
            {
                if (string.Equals(rawAction, "on", StringComparison.OrdinalIgnoreCase))
                    action = MuteAction.On;
                else if (string.Equals(rawAction, "off", StringComparison.OrdinalIgnoreCase))
                    action = MuteAction.Off;
                else if (string.Equals(rawAction, "toggle", StringComparison.OrdinalIgnoreCase))
                    action = MuteAction.Toggle;
                else
                    return new InvalidCommand($"Invalid mute action '{rawAction}'. Allowed actions: toggle, on, off.", GetHelpText("mute"));
            }

            return new MuteMicCommand(action);
        }

        private CliCommand ParseVolumeCommand(string[] args)
        {
            string? app = null;
            string? stepStr = null;
            string? levelStr = null;
            bool hasStep = false;
            bool hasLevel = false;

            for (int i = 1; i < args.Length; i++)
            {
                string token = args[i];

                if (IsOption(token, "app", "a"))
                {
                    if (i + 1 < args.Length && !args[i + 1].StartsWith('-') && !args[i + 1].StartsWith('/'))
                    {
                        app = args[++i].Trim();
                    }
                    else
                    {
                        return new InvalidCommand("Option '--app' requires a non-empty application name.", GetHelpText("volume"));
                    }
                }
                else if (IsOption(token, "step", "s"))
                {
                    hasStep = true;
                    if (i + 1 < args.Length && (!args[i + 1].StartsWith('-') || IsNumericDelta(args[i + 1])) && !args[i + 1].StartsWith('/'))
                    {
                        stepStr = args[++i].Trim();
                    }
                    else
                    {
                        return new InvalidCommand("Option '--step' requires an integer delta (e.g. +5, -10).", GetHelpText("volume"));
                    }
                }
                else if (IsOption(token, "level", "l"))
                {
                    hasLevel = true;
                    if (i + 1 < args.Length && (!args[i + 1].StartsWith('-') || IsNumericDelta(args[i + 1])) && !args[i + 1].StartsWith('/'))
                    {
                        levelStr = args[++i].Trim();
                    }
                    else
                    {
                        return new InvalidCommand("Option '--level' requires an integer level between 0 and 100.", GetHelpText("volume"));
                    }
                }
                else
                {
                    return new InvalidCommand($"Unknown option '{token}' for volume command.", GetHelpText("volume"));
                }
            }

            if (string.IsNullOrWhiteSpace(app))
            {
                return new InvalidCommand("Missing required option '--app <name>'.", GetHelpText("volume"));
            }

            if (hasStep && hasLevel)
            {
                return new InvalidCommand("Cannot specify both --step and --level in a single volume command.", GetHelpText("volume"));
            }

            if (!hasStep && !hasLevel)
            {
                return new InvalidCommand("Missing volume adjustment. Specify --step <+/-N> or --level <0-100>.", GetHelpText("volume"));
            }

            if (hasStep)
            {
                if (string.IsNullOrWhiteSpace(stepStr) ||
                    !int.TryParse(stepStr, NumberStyles.Integer | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int step))
                {
                    return new InvalidCommand($"Invalid volume step '{stepStr}'. Step must be an integer (e.g. +5, -10).", GetHelpText("volume"));
                }
                return new VolumeStepCommand(app, step);
            }

            if (hasLevel)
            {
                if (string.IsNullOrWhiteSpace(levelStr) ||
                    !int.TryParse(levelStr, NumberStyles.Integer | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int level))
                {
                    return new InvalidCommand($"Invalid volume level '{levelStr}'. Level must be an integer between 0 and 100.", GetHelpText("volume"));
                }

                if (level < 0 || level > 100)
                {
                    return new InvalidCommand($"Volume level {level} is out of range. Level must be between 0 and 100.", GetHelpText("volume"));
                }

                return new VolumeLevelCommand(app, level);
            }

            return new InvalidCommand("Missing volume adjustment. Specify --step <+/-N> or --level <0-100>.", GetHelpText("volume"));
        }

        private CliCommand ParseHelpCommand(string[] args)
        {
            string? topic = args.Length > 1 ? args[1] : null;
            return new HelpCommand(topic);
        }

        private static bool IsOption(string token, string longForm, string shortForm)
        {
            if (token.StartsWith("--", StringComparison.Ordinal))
            {
                return string.Equals(token.Substring(2), longForm, StringComparison.OrdinalIgnoreCase);
            }
            if (token.StartsWith("-", StringComparison.Ordinal))
            {
                string sub = token.Substring(1);
                return string.Equals(sub, shortForm, StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(sub, longForm, StringComparison.OrdinalIgnoreCase);
            }
            if (token.StartsWith("/", StringComparison.Ordinal))
            {
                string sub = token.Substring(1);
                return string.Equals(sub, shortForm, StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(sub, longForm, StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }

        private static bool IsNumericDelta(string token)
        {
            if (string.IsNullOrEmpty(token)) return false;
            if (token.Length > 1 && (token[0] == '-' || token[0] == '+') && char.IsDigit(token[1]))
            {
                return true;
            }
            return false;
        }

        private static string NormalizeVerb(string verb)
        {
            if (verb.StartsWith("--", StringComparison.Ordinal))
            {
                verb = verb.Substring(2);
            }
            else if (verb.StartsWith("-", StringComparison.Ordinal) || verb.StartsWith("/", StringComparison.Ordinal))
            {
                verb = verb.Substring(1);
            }

            verb = verb.ToLowerInvariant();
            return verb switch
            {
                "h" or "?" => "help",
                "v" => "version",
                _ => verb
            };
        }

        public string GetHelpText(string? command = null)
        {
            command = command?.ToLowerInvariant();

            return command switch
            {
                "switch" => @"SoundBar Beta - Switch Command Usage:
  QuickAudioSwitcher.exe switch --device <DeviceNameOrId>   (or -d)
  QuickAudioSwitcher.exe switch --profile <ProfileName>     (or -p)

Examples:
  QuickAudioSwitcher.exe switch --device ""Speakers""
  QuickAudioSwitcher.exe switch -d ""Headphones""
  QuickAudioSwitcher.exe switch --profile ""Gaming""
  QuickAudioSwitcher.exe switch -p ""Work""",

                "mute" => @"SoundBar Beta - Mute Command Usage:
  QuickAudioSwitcher.exe mute --mic [toggle|on|off]
  QuickAudioSwitcher.exe mute toggle | on | off

Examples:
  QuickAudioSwitcher.exe mute --mic toggle
  QuickAudioSwitcher.exe mute --mic on
  QuickAudioSwitcher.exe mute --mic off",

                "volume" => @"SoundBar Beta - Volume Command Usage:
  QuickAudioSwitcher.exe volume --app <AppName> --step <+/-N>   (or -a, -s)
  QuickAudioSwitcher.exe volume --app <AppName> --level <0-100> (or -a, -l)

Examples:
  QuickAudioSwitcher.exe volume --app ""Spotify"" --step +5
  QuickAudioSwitcher.exe volume --app ""Spotify"" --step -10
  QuickAudioSwitcher.exe volume --app ""Spotify"" --level 50",

                _ => @"SoundBar Beta (QAS) Command Line & URI Interface:

Usage:
  QuickAudioSwitcher.exe <command> [options]

Commands:
  switch      Switch active default playback/capture device or profile
              Options: --device <name> (-d) | --profile <name> (-p)

  mute        Control microphone mute state
              Options: --mic [toggle|on|off]

  volume      Adjust volume for a running audio application
              Options: --app <name> (-a), --step <+/-N> (-s), --level <0-100> (-l)

  flyout      Show the Fluent Flyout panel (default when run with no arguments)
  settings    Open the Fluent Settings window
  status      Display current audio device and profile status
  version     Display application version information
  help        Show command line help and usage documentation

URI Scheme:
  qas://switch?device=<name>
  qas://switch?profile=<name>
  qas://mute?mic=toggle
  qas://volume?app=<name>&step=<+/-N>
  qas://volume?app=<name>&level=<0-100>
  qas://flyout
  qas://settings"
            };
        }

        public string GetVersionText()
        {
            return $"SoundBar Beta v{AppInfo.Version}";
        }

        private static string[] TokenizeCommandLine(string commandLine)
        {
            var list = new List<string>();
            var current = new StringBuilder();
            bool inQuotes = false;

            for (int i = 0; i < commandLine.Length; i++)
            {
                char c = commandLine[i];
                if (c == '"')
                {
                    inQuotes = !inQuotes;
                }
                else if (char.IsWhiteSpace(c) && !inQuotes)
                {
                    if (current.Length > 0)
                    {
                        list.Add(current.ToString());
                        current.Clear();
                    }
                }
                else
                {
                    current.Append(c);
                }
            }

            if (current.Length > 0)
            {
                list.Add(current.ToString());
            }

            return list.ToArray();
        }

        private static string SafeUnescapeDataString(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            try
            {
                return Uri.UnescapeDataString(value).Trim();
            }
            catch (Exception)
            {
                return value.Trim();
            }
        }

        private static Dictionary<string, string> ParseQueryString(string queryString)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(queryString))
            {
                return dict;
            }

            string[] pairs = queryString.Split('&', StringSplitOptions.RemoveEmptyEntries);
            foreach (string pair in pairs)
            {
                int eq = pair.IndexOf('=');
                if (eq >= 0)
                {
                    string key = SafeUnescapeDataString(pair.Substring(0, eq));
                    string val = SafeUnescapeDataString(pair.Substring(eq + 1));
                    dict[key] = val;
                }
                else
                {
                    string key = SafeUnescapeDataString(pair);
                    dict[key] = string.Empty;
                }
            }

            return dict;
        }
    }
}
