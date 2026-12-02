using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public class IpcCommandHandler : IIpcCommandHandler
    {
        private readonly IAudioDeviceService _deviceService;
        private readonly IProfileManager? _profileManager;
        private readonly IAudioSessionService? _sessionService;
        private readonly Action<string, bool>? _onOsdDeviceSwitch; // (deviceName, isRender)
        private readonly Action<string, int, bool>? _onOsdVolume;    // (appName, percent, isMuted)
        private readonly Action<bool>? _onOsdMicMute;               // (isMuted)
        private readonly Action? _onShowFlyout;
        private readonly Action? _onShowSettings;

        public IpcCommandHandler(
            IAudioDeviceService deviceService,
            IProfileManager? profileManager = null,
            IAudioSessionService? sessionService = null,
            Action<string, bool>? onOsdDeviceSwitch = null,
            Action<string, int, bool>? onOsdVolume = null,
            Action<bool>? onOsdMicMute = null,
            Action? onShowFlyout = null,
            Action? onShowSettings = null)
        {
            _deviceService = deviceService ?? throw new ArgumentNullException(nameof(deviceService));
            _profileManager = profileManager;
            _sessionService = sessionService;
            _onOsdDeviceSwitch = onOsdDeviceSwitch;
            _onOsdVolume = onOsdVolume;
            _onOsdMicMute = onOsdMicMute;
            _onShowFlyout = onShowFlyout;
            _onShowSettings = onShowSettings;
        }

        public Task<IpcResponse> HandleAsync(IpcRequest request)
        {
            if (request == null)
            {
                return Task.FromResult(IpcResponse.Fail("Null request received."));
            }

            var sw = Stopwatch.StartNew();
            try
            {
                string cmd = request.CommandType.Trim().ToLowerInvariant();
                IpcResponse response = cmd switch
                {
                    "switch" => HandleSwitch(request, sw),
                    "mute" => HandleMute(request, sw),
                    "volume" => HandleVolume(request, sw),
                    "flyout" or "show" => HandleShowFlyout(sw),
                    "settings" => HandleShowSettings(sw),
                    "status" => HandleStatus(sw),
                    "version" => HandleVersion(sw),
                    "help" => HandleHelp(request, sw),
                    "ping" => IpcResponse.Ok("pong", sw.ElapsedMilliseconds),
                    _ => IpcResponse.Fail($"Unknown command type '{request.CommandType}'.", exitCode: 1, durationMs: sw.ElapsedMilliseconds)
                };

                return Task.FromResult(response);
            }
            catch (Exception ex)
            {
                return Task.FromResult(IpcResponse.Fail($"Error executing command: {ex.Message}", exitCode: 1, durationMs: sw.ElapsedMilliseconds));
            }
        }

        private IpcResponse HandleSwitch(IpcRequest request, Stopwatch sw)
        {
            if (!string.IsNullOrWhiteSpace(request.Device))
            {
                string target = request.Device.Trim();

                // 1. Search render devices first
                var renders = _deviceService.GetActiveDevices(EDataFlow.eRender);
                var renderMatch = FindMatchingDevice(renders, target);
                if (renderMatch != null)
                {
                    DeviceSwitch.SetOutput(_deviceService, renderMatch.Id, true);
                    _onOsdDeviceSwitch?.Invoke(renderMatch.DisplayName ?? renderMatch.Name, true);
                    return IpcResponse.Ok($"Switched playback device to '{renderMatch.DisplayName ?? renderMatch.Name}'", sw.ElapsedMilliseconds);
                }

                // 2. Search capture devices
                var captures = _deviceService.GetActiveDevices(EDataFlow.eCapture);
                var captureMatch = FindMatchingDevice(captures, target);
                if (captureMatch != null)
                {
                    DeviceSwitch.SetInput(_deviceService, captureMatch.Id);
                    _onOsdDeviceSwitch?.Invoke(captureMatch.DisplayName ?? captureMatch.Name, false);
                    return IpcResponse.Ok($"Switched capture device to '{captureMatch.DisplayName ?? captureMatch.Name}'", sw.ElapsedMilliseconds);
                }

                return IpcResponse.Fail($"Audio device '{request.Device}' not found among active devices.", exitCode: 1, durationMs: sw.ElapsedMilliseconds);
            }

            if (!string.IsNullOrWhiteSpace(request.Profile))
            {
                if (_profileManager == null)
                {
                    return IpcResponse.Fail("Profile manager service is not available.", exitCode: 1, durationMs: sw.ElapsedMilliseconds);
                }

                string profileTarget = request.Profile.Trim();
                var profiles = _profileManager.Profiles;
                var match = profiles.FirstOrDefault(p => string.Equals(p.Id, profileTarget, StringComparison.OrdinalIgnoreCase))
                         ?? profiles.FirstOrDefault(p => string.Equals(p.Name, profileTarget, StringComparison.OrdinalIgnoreCase))
                         ?? profiles.FirstOrDefault(p => p.Name.Contains(profileTarget, StringComparison.OrdinalIgnoreCase));

                if (match != null)
                {
                    bool activated = _profileManager.ActivateProfile(match.Id);
                    if (activated)
                    {
                        return IpcResponse.Ok($"Activated profile '{match.Name}'", sw.ElapsedMilliseconds);
                    }
                    return IpcResponse.Fail($"Failed to activate profile '{match.Name}'.", exitCode: 1, durationMs: sw.ElapsedMilliseconds);
                }

                return IpcResponse.Fail($"Audio profile '{request.Profile}' not found.", exitCode: 1, durationMs: sw.ElapsedMilliseconds);
            }

            return IpcResponse.Fail("Switch command requires 'Device' or 'Profile'.", exitCode: 1, durationMs: sw.ElapsedMilliseconds);
        }

        private static AudioDeviceInfo? FindMatchingDevice(IEnumerable<AudioDeviceInfo> devices, string target)
        {
            var list = devices.ToList();

            // Exact ID match
            var match = list.FirstOrDefault(d => string.Equals(d.Id, target, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;

            // Exact CustomAlias match
            match = list.FirstOrDefault(d => !string.IsNullOrEmpty(d.CustomAlias) && string.Equals(d.CustomAlias, target, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;

            // Exact DisplayName match
            match = list.FirstOrDefault(d => string.Equals(d.DisplayName, target, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;

            // Exact Name match
            match = list.FirstOrDefault(d => string.Equals(d.Name, target, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;

            // Case-insensitive Substring match on CustomAlias
            match = list.FirstOrDefault(d => !string.IsNullOrEmpty(d.CustomAlias) && d.CustomAlias.Contains(target, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;

            // Case-insensitive Substring match on DisplayName
            match = list.FirstOrDefault(d => !string.IsNullOrEmpty(d.DisplayName) && d.DisplayName.Contains(target, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;

            // Case-insensitive Substring match on Name
            match = list.FirstOrDefault(d => !string.IsNullOrEmpty(d.Name) && d.Name.Contains(target, StringComparison.OrdinalIgnoreCase));
            return match;
        }

        private IpcResponse HandleMute(IpcRequest request, Stopwatch sw)
        {
            if (!string.IsNullOrWhiteSpace(request.Target) &&
                !string.Equals(request.Target, "mic", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(request.Target, "microphone", StringComparison.OrdinalIgnoreCase))
            {
                return IpcResponse.Fail($"Unsupported mute target '{request.Target}'. Only '--mic' is supported.", exitCode: 1, durationMs: sw.ElapsedMilliseconds);
            }

            var mic = _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                   ?? _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole);

            string action = (request.Action ?? "toggle").Trim().ToLowerInvariant();
            switch (action)
            {
                case "toggle":
                    _deviceService.ToggleDefaultMicMute();
                    var updated = _deviceService.GetDefaultDevice(EDataFlow.eCapture);
                    bool isMuted = updated?.IsMuted ?? (mic != null && !mic.IsMuted);
                    _onOsdMicMute?.Invoke(isMuted);
                    return IpcResponse.Ok($"Microphone {(isMuted ? "muted" : "unmuted")}", sw.ElapsedMilliseconds);

                case "on":
                    if (mic == null)
                    {
                        return IpcResponse.Fail("No active microphone found to mute.", exitCode: 1, durationMs: sw.ElapsedMilliseconds);
                    }
                    _deviceService.SetMasterMute(mic.Id, true);
                    _onOsdMicMute?.Invoke(true);
                    return IpcResponse.Ok("Microphone muted", sw.ElapsedMilliseconds);

                case "off":
                    if (mic == null)
                    {
                        return IpcResponse.Fail("No active microphone found to unmute.", exitCode: 1, durationMs: sw.ElapsedMilliseconds);
                    }
                    _deviceService.SetMasterMute(mic.Id, false);
                    _onOsdMicMute?.Invoke(false);
                    return IpcResponse.Ok("Microphone unmuted", sw.ElapsedMilliseconds);

                default:
                    return IpcResponse.Fail($"Unknown mute action '{request.Action}'. Supported: toggle, on, off.", exitCode: 1, durationMs: sw.ElapsedMilliseconds);
            }
        }

        private IpcResponse HandleVolume(IpcRequest request, Stopwatch sw)
        {
            if (string.IsNullOrWhiteSpace(request.App))
            {
                return IpcResponse.Fail("Volume command requires an application name.", exitCode: 1, durationMs: sw.ElapsedMilliseconds);
            }

            if (_sessionService == null)
            {
                return IpcResponse.Fail("Audio session service is not available.", exitCode: 1, durationMs: sw.ElapsedMilliseconds);
            }

            if (request.Level.HasValue && request.Step.HasValue)
            {
                return IpcResponse.Fail("Cannot specify both Level and Step in volume command.", exitCode: 1, durationMs: sw.ElapsedMilliseconds);
            }

            if (!request.Level.HasValue && !request.Step.HasValue)
            {
                return IpcResponse.Fail("Volume command requires Level or Step.", exitCode: 1, durationMs: sw.ElapsedMilliseconds);
            }

            string appTarget = request.App.Trim();
            var sessions = _sessionService.GetActiveSessions();

            var sessionMatch = FindMatchingSession(sessions, appTarget);

            if (request.Level.HasValue)
            {
                int level = request.Level.Value;
                if (level < 0 || level > 100)
                {
                    return IpcResponse.Fail($"Volume level {level} is out of range. Level must be between 0 and 100.", exitCode: 1, durationMs: sw.ElapsedMilliseconds);
                }

                float linear = AudioMath.PercentToAmplitude(level);
                if (sessionMatch != null)
                {
                    _sessionService.SetSessionVolume(sessionMatch.GroupKey, linear);
                    _onOsdVolume?.Invoke(sessionMatch.DisplayName, level, sessionMatch.IsMuted);
                    return IpcResponse.Ok($"Set volume for '{sessionMatch.DisplayName}' to {level}%", sw.ElapsedMilliseconds);
                }

                _sessionService.SetSessionVolume(appTarget, linear);
                return IpcResponse.Ok($"Cached volume for '{appTarget}' at {level}% (app is not active)", sw.ElapsedMilliseconds);
            }

            if (request.Step.HasValue)
            {
                int step = request.Step.Value;
                if (sessionMatch != null)
                {
                    float deltaPercent = (float)step / 100.0f;
                    _sessionService.AdjustSessionVolumeByProcessId(sessionMatch.PrimaryProcessId, deltaPercent);

                    var updated = _sessionService.GetSessionByProcessId(sessionMatch.PrimaryProcessId) ?? sessionMatch;
                    int newPercent = AudioMath.AmplitudeToPercent(updated.Volume);
                    _onOsdVolume?.Invoke(updated.DisplayName, newPercent, updated.IsMuted);
                    return IpcResponse.Ok($"Adjusted volume for '{sessionMatch.DisplayName}' to {newPercent}% ({step:+0;-0}%)", sw.ElapsedMilliseconds);
                }

                return IpcResponse.Fail($"Application '{request.App}' is not currently running audio sessions.", exitCode: 1, durationMs: sw.ElapsedMilliseconds);
            }

            return IpcResponse.Fail("Volume command requires Level or Step.", exitCode: 1, durationMs: sw.ElapsedMilliseconds);
        }

        private static AudioSessionGroupInfo? FindMatchingSession(IEnumerable<AudioSessionGroupInfo> sessions, string appTarget)
        {
            var list = sessions.ToList();
            string stripped = appTarget.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? appTarget.Substring(0, appTarget.Length - 4)
                : appTarget;

            // 1. Exact ProcessName
            var match = list.FirstOrDefault(s => string.Equals(s.ProcessName, appTarget, StringComparison.OrdinalIgnoreCase) ||
                                                string.Equals(s.ProcessName, stripped, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;

            // 2. Exact DisplayName
            match = list.FirstOrDefault(s => string.Equals(s.DisplayName, appTarget, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;

            // 3. Substring match on ProcessName
            match = list.FirstOrDefault(s => s.ProcessName.Contains(stripped, StringComparison.OrdinalIgnoreCase) ||
                                             s.ProcessName.Contains(appTarget, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;

            // 4. Substring match on DisplayName
            match = list.FirstOrDefault(s => s.DisplayName.Contains(stripped, StringComparison.OrdinalIgnoreCase) ||
                                             s.DisplayName.Contains(appTarget, StringComparison.OrdinalIgnoreCase));
            return match;
        }

        private IpcResponse HandleShowFlyout(Stopwatch sw)
        {
            _onShowFlyout?.Invoke();
            return IpcResponse.Ok("Flyout opened", sw.ElapsedMilliseconds);
        }

        private IpcResponse HandleShowSettings(Stopwatch sw)
        {
            _onShowSettings?.Invoke();
            return IpcResponse.Ok("Settings opened", sw.ElapsedMilliseconds);
        }

        private IpcResponse HandleStatus(Stopwatch sw)
        {
            var render = _deviceService.GetDefaultDevice(EDataFlow.eRender);
            var capture = _deviceService.GetDefaultDevice(EDataFlow.eCapture);
            string profile = _profileManager?.ActiveProfile?.Name ?? "None";

            string status = $"Playback: {render?.DisplayName ?? "None"} | Capture: {capture?.DisplayName ?? "None"} | Profile: {profile}";
            return IpcResponse.Ok(status, sw.ElapsedMilliseconds);
        }

        private IpcResponse HandleVersion(Stopwatch sw)
        {
            string version = new CommandLineParser().GetVersionText();
            return IpcResponse.Ok(version, sw.ElapsedMilliseconds);
        }

        private IpcResponse HandleHelp(IpcRequest request, Stopwatch sw)
        {
            string help = new CommandLineParser().GetHelpText(request.Target);
            return IpcResponse.Ok(help, sw.ElapsedMilliseconds);
        }
    }
}
