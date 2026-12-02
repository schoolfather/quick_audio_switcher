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
    private int _isPttActive; // 0 = Idle (Muted), 1 = Speaking (Unmuted)
    private bool _isRunning;
    private bool _disposed;

    public bool IsPttActive => Volatile.Read(ref _isPttActive) == 1;
    public bool IsEnabled => _settings.Enabled;

    public event EventHandler<bool>? PttStateChanged;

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

        _keyboardHook.KeyDown += OnHookKeyDown;
        _keyboardHook.KeyUp += OnHookKeyUp;
        _deviceService.DefaultDeviceChanged += OnDefaultDeviceChanged;
    }

    public bool Start()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(PushToTalkService));

        if (!_settings.Enabled)
            return false;

        if (_isRunning)
            return true;

        _keyboardHook.TargetVkCode = ResolveVkCode(_settings.TriggerKey);
        _keyboardHook.SuppressTargetKey = _settings.SuppressKey;

        bool hookStarted = _keyboardHook.Start();
        if (!hookStarted)
            return false;

        _isRunning = true;
        _activeCaptureDeviceId = _deviceService.GetDefaultDevice(EDataFlow.eCapture)?.Id;

        // In Push-to-Talk mode, baseline state is MUTED until user presses the key
        EnforceMuteState(true);

        return true;
    }

    public void Stop()
    {
        if (!_isRunning)
            return;

        _isRunning = false;
        _keyboardHook.Stop();
        Interlocked.Exchange(ref _isPttActive, 0);
    }

    public void UpdateSettings(PushToTalkSettings settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _keyboardHook.TargetVkCode = ResolveVkCode(_settings.TriggerKey);
        _keyboardHook.SuppressTargetKey = _settings.SuppressKey;

        if (_settings.Enabled)
        {
            if (!_isRunning)
            {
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
            EnforceMuteState(true);
            PttStateChanged?.Invoke(this, false);
        }
    }

    private void OnHookKeyDown(object? sender, uint vkCode)
    {
        if (!_isRunning) return;

        // Atomic state transition: Idle (0) -> Speaking (1)
        if (Interlocked.CompareExchange(ref _isPttActive, 1, 0) == 0)
        {
            // Unmute hardware capture line
            EnforceMuteState(false);

            if (_settings.PlayChime)
            {
                _chimeService?.PlayMicUnmutedChime();
            }

            PttStateChanged?.Invoke(this, true);
        }
    }

    private void OnHookKeyUp(object? sender, uint vkCode)
    {
        if (!_isRunning) return;

        // Atomic state transition: Speaking (1) -> Idle (0)
        if (Interlocked.CompareExchange(ref _isPttActive, 0, 1) == 1)
        {
            // Mute hardware capture line
            EnforceMuteState(true);

            if (_settings.PlayChime)
            {
                _chimeService?.PlayMicMutedChime();
            }

            PttStateChanged?.Invoke(this, false);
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

    private void EnforceMuteState(bool isMuted)
    {
        string? micId = _activeCaptureDeviceId;
        if (string.IsNullOrEmpty(micId))
        {
            var mic = _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                   ?? _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole);
            micId = mic?.Id;
            _activeCaptureDeviceId = micId;
        }

        if (!string.IsNullOrEmpty(micId))
        {
            _deviceService.SetMasterMute(micId, isMuted);
        }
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
