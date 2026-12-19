using System;
using System.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services;

public sealed class PushToTalkService : IPushToTalkService
{
    private readonly IAudioDeviceService _deviceService;
    private readonly IKeyboardHookService _keyboardHook;
    private readonly IAudioChimeService? _chimeService;
    private PushToTalkSettings _settings;
    private string? _activeCaptureDeviceId;
    private int _isPttActive; // 0 = Released/Idle, 1 = Held
    private bool _wasMutedBeforeCoughHold;
    private PushToTalkMode _activeMode = PushToTalkMode.Off;
    private bool _isRunning;
    private bool _disposed;

    public bool IsPttActive => Volatile.Read(ref _isPttActive) == 1;
    public bool IsEnabled => ResolveMode(_settings) != PushToTalkMode.Off;
    public PushToTalkMode ActiveMode => _activeMode;

    public event EventHandler<bool>? PttStateChanged;
    public event EventHandler<PushToTalkStateChangedEventArgs>? StateChanged;

    public PushToTalkService(
        IAudioDeviceService deviceService,
        IKeyboardHookService keyboardHook,
        PushToTalkSettings settings,
        IAudioChimeService? chimeService = null)
    {
        _deviceService = deviceService ?? throw new ArgumentNullException(nameof(deviceService));
        _keyboardHook = keyboardHook ?? throw new ArgumentNullException(nameof(keyboardHook));
        _settings = settings ?? new PushToTalkSettings();
        _chimeService = chimeService;
        _activeMode = ResolveMode(_settings);

        _keyboardHook.KeyDown += OnHookKeyDown;
        _keyboardHook.KeyUp += OnHookKeyUp;
        _deviceService.DefaultDeviceChanged += OnDefaultDeviceChanged;
    }

    public static PushToTalkMode ResolveMode(PushToTalkSettings? settings)
    {
        if (settings == null) return PushToTalkMode.Off;

        if (string.Equals(settings.Mode, "CoughMute", StringComparison.OrdinalIgnoreCase))
            return PushToTalkMode.CoughMute;

        if (string.Equals(settings.Mode, "PushToTalk", StringComparison.OrdinalIgnoreCase))
            return PushToTalkMode.PushToTalk;

        // Legacy compatibility: Enabled=true with "RawInput" or "Off" defaults to PushToTalk
        if (settings.Enabled)
            return PushToTalkMode.PushToTalk;

        return PushToTalkMode.Off;
    }

    public bool Start()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(PushToTalkService));

        var mode = ResolveMode(_settings);
        _activeMode = mode;
        if (mode == PushToTalkMode.Off)
            return false;

        if (_isRunning)
            return true;

        _keyboardHook.TargetVkCode = ResolveConfiguredVkCode(_settings);
        _keyboardHook.SuppressTargetKey = _settings.SuppressKey;

        bool hookStarted = _keyboardHook.Start();
        if (!hookStarted)
            return false;

        _isRunning = true;
        var defaultMic = _deviceService.GetDefaultDevice(EDataFlow.eCapture);
        _activeCaptureDeviceId = defaultMic?.Id;

        if (mode == PushToTalkMode.PushToTalk)
        {
            // In Push-to-Talk mode, baseline state is MUTED until user presses the key
            EnforceMuteState(true);
        }
        else if (mode == PushToTalkMode.CoughMute)
        {
            _wasMutedBeforeCoughHold = defaultMic?.IsMuted ?? false;
        }

        return true;
    }

    public void Stop()
    {
        if (!_isRunning)
            return;

        bool wasHeld = Interlocked.Exchange(ref _isPttActive, 0) == 1;
        var prevMode = _activeMode;
        _isRunning = false;
        _keyboardHook.Stop();

        if (wasHeld && prevMode == PushToTalkMode.CoughMute)
        {
            EnforceMuteState(_wasMutedBeforeCoughHold);
            RaiseStateChanged(prevMode, isKeyHeld: false, isMicMuted: _wasMutedBeforeCoughHold);
        }
    }

    public void UpdateSettings(PushToTalkSettings settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        var newMode = ResolveMode(_settings);
        bool modeChanged = newMode != _activeMode;
        _activeMode = newMode;

        _keyboardHook.TargetVkCode = ResolveConfiguredVkCode(_settings);
        _keyboardHook.SuppressTargetKey = _settings.SuppressKey;

        if (newMode != PushToTalkMode.Off)
        {
            if (!_isRunning)
            {
                Start();
            }
            else if (modeChanged)
            {
                Stop();
                Start();
            }
        }
        else
        {
            if (_isRunning)
            {
                Stop();
            }
        }
    }

    public void ResetState()
    {
        if (Interlocked.Exchange(ref _isPttActive, 0) == 1)
        {
            if (_activeMode == PushToTalkMode.CoughMute)
            {
                EnforceMuteState(_wasMutedBeforeCoughHold);
                PttStateChanged?.Invoke(this, !_wasMutedBeforeCoughHold);
                RaiseStateChanged(PushToTalkMode.CoughMute, isKeyHeld: false, isMicMuted: _wasMutedBeforeCoughHold);
            }
            else
            {
                EnforceMuteState(true);
                PttStateChanged?.Invoke(this, false);
                RaiseStateChanged(PushToTalkMode.PushToTalk, isKeyHeld: false, isMicMuted: true);
            }
        }
    }

    private void OnHookKeyDown(object? sender, uint vkCode)
    {
        if (!_isRunning) return;

        // Atomic state transition: Released (0) -> Held (1)
        if (Interlocked.CompareExchange(ref _isPttActive, 1, 0) == 0)
        {
            if (_activeMode == PushToTalkMode.CoughMute)
            {
                var mic = GetActiveCaptureDevice();
                _wasMutedBeforeCoughHold = mic?.IsMuted ?? false;
                EnforceMuteState(true);
                if (_settings.PlayChime)
                {
                    _chimeService?.PlayMicMutedChime();
                }
                PttStateChanged?.Invoke(this, false);
                RaiseStateChanged(PushToTalkMode.CoughMute, isKeyHeld: true, isMicMuted: true);
            }
            else
            {
                // Push-to-Talk: unmute hardware capture line
                EnforceMuteState(false);

                if (_settings.PlayChime)
                {
                    _chimeService?.PlayMicUnmutedChime();
                }

                PttStateChanged?.Invoke(this, true);
                RaiseStateChanged(PushToTalkMode.PushToTalk, isKeyHeld: true, isMicMuted: false);
            }
        }
    }

    private void OnHookKeyUp(object? sender, uint vkCode)
    {
        if (!_isRunning) return;

        // Atomic state transition: Held (1) -> Released (0)
        if (Interlocked.CompareExchange(ref _isPttActive, 0, 1) == 1)
        {
            if (_activeMode == PushToTalkMode.CoughMute)
            {
                bool restoreMuted = _wasMutedBeforeCoughHold;
                EnforceMuteState(restoreMuted);
                if (_settings.PlayChime && !restoreMuted)
                {
                    _chimeService?.PlayMicUnmutedChime();
                }
                PttStateChanged?.Invoke(this, !restoreMuted);
                RaiseStateChanged(PushToTalkMode.CoughMute, isKeyHeld: false, isMicMuted: restoreMuted);
            }
            else
            {
                // Push-to-Talk: mute hardware capture line
                EnforceMuteState(true);

                if (_settings.PlayChime)
                {
                    _chimeService?.PlayMicMutedChime();
                }

                PttStateChanged?.Invoke(this, false);
                RaiseStateChanged(PushToTalkMode.PushToTalk, isKeyHeld: false, isMicMuted: true);
            }
        }
    }

    private void OnDefaultDeviceChanged(object? sender, (string DeviceId, ERole Role) e)
    {
        // Ignore playback (eRender) switches: only update capture tracker when matching default capture device.
        var mic = _deviceService.GetDefaultDevice(EDataFlow.eCapture);
        if (mic == null || !string.Equals(mic.Id, e.DeviceId, StringComparison.OrdinalIgnoreCase))
            return;

        string? previousMicId = _activeCaptureDeviceId;
        _activeCaptureDeviceId = e.DeviceId;

        if (!_isRunning) return;

        if (_activeMode == PushToTalkMode.CoughMute)
        {
            if (IsPttActive)
            {
                _deviceService.SetMasterMute(e.DeviceId, true);
            }
            return;
        }

        // If user was holding PTT during a mic switch, restore mute on the previous mic so it isn't left hot.
        if (IsPttActive &&
            !string.IsNullOrEmpty(previousMicId) &&
            !string.Equals(previousMicId, e.DeviceId, StringComparison.OrdinalIgnoreCase))
        {
            _deviceService.SetMasterMute(previousMicId, true);
        }

        // Enforce current PTT state on the newly active capture device.
        bool shouldMute = !IsPttActive;
        _deviceService.SetMasterMute(e.DeviceId, shouldMute);
    }

    private AudioDeviceInfo? GetActiveCaptureDevice()
    {
        return _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
            ?? _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole);
    }

    private void EnforceMuteState(bool isMuted)
    {
        string? micId = _activeCaptureDeviceId;
        if (string.IsNullOrEmpty(micId))
        {
            var mic = GetActiveCaptureDevice();
            micId = mic?.Id;
            _activeCaptureDeviceId = micId;
        }

        if (!string.IsNullOrEmpty(micId))
        {
            _deviceService.SetMasterMute(micId, isMuted);
        }
    }

    private void RaiseStateChanged(PushToTalkMode mode, bool isKeyHeld, bool isMicMuted)
    {
        try
        {
            StateChanged?.Invoke(this, new PushToTalkStateChangedEventArgs(mode, isKeyHeld, isMicMuted));
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
        }
    }

    public static uint ResolveConfiguredVkCode(PushToTalkSettings settings)
    {
        if (settings?.HoldKey is { Enabled: true } hold &&
            !string.IsNullOrWhiteSpace(hold.Key) &&
            VirtualKeyMap.TryParseBinding(hold, out _, out uint holdVk) &&
            holdVk != 0)
        {
            return holdVk;
        }
        return ResolveVkCode(settings?.TriggerKey ?? "Capital");
    }

    public static uint ResolveVkCode(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return Win32Native.VK_CAPITAL;

        return key.Trim().ToUpperInvariant() switch
        {
            "CAPITAL" or "CAPSLOCK" or "CAPS_LOCK" => Win32Native.VK_CAPITAL,
            "SPACE" or "SPACEBAR" => Win32Native.VK_SPACE,
            "TILDE" or "OEM_3" or "`" or "~" => Win32Native.VK_OEM_3,
            "XBUTTON1" or "MOUSE4" => 0x05,
            "XBUTTON2" or "MOUSE5" => 0x06,
            "F13" => 0x7C,
            "F14" => 0x7D,
            "F15" => 0x7E,
            "F16" => 0x7F,
            "F17" => 0x80,
            "F18" => 0x81,
            "F19" => 0x82,
            "F20" => 0x83,
            "F21" => 0x84,
            "F22" => 0x85,
            "F23" => 0x86,
            "F24" => 0x87,
            _ when uint.TryParse(key, out uint customVk) => customVk,
            _ => Win32Native.VK_CAPITAL
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Stop();

        _keyboardHook.KeyDown -= OnHookKeyDown;
        _keyboardHook.KeyUp -= OnHookKeyUp;
        _deviceService.DefaultDeviceChanged -= OnDefaultDeviceChanged;

        _keyboardHook.Dispose();
    }
}
