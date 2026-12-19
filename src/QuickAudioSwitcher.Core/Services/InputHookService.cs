using System;
using System.Threading.Tasks;

namespace QuickAudioSwitcher.Core.Services;

public class InputHookService : IInputHookService
{
    private readonly IGlobalHotkeyService _hotkeyService;
    private readonly MouseHookService _mouseHookService;
    private readonly IForegroundWindowResolver _windowResolver;
    private readonly IAudioSessionService? _sessionService;
    private bool _disposed;

    public event EventHandler? FlyoutShortcutTriggered;
    public event EventHandler? CyclePlaybackShortcutTriggered;
    public event EventHandler? CycleCaptureShortcutTriggered;
    public event EventHandler? MicMuteShortcutTriggered;
    public event EventHandler? SwapPlaybackShortcutTriggered;
    public event EventHandler<(int ProcessId, int DeltaWheels)>? ActiveWindowScrollTriggered;

    public IGlobalHotkeyService HotkeyService => _hotkeyService;
    public MouseHookService MouseHook => _mouseHookService;
    public IForegroundWindowResolver WindowResolver => _windowResolver;
    public IAudioSessionService? SessionService => _sessionService;

    public InputHookService(
        IGlobalHotkeyService? hotkeyService = null,
        MouseHookService? mouseHookService = null,
        IForegroundWindowResolver? windowResolver = null,
        IAudioSessionService? sessionService = null)
    {
        _hotkeyService = hotkeyService ?? new GlobalHotkeyService();
        _mouseHookService = mouseHookService ?? new MouseHookService();
        _windowResolver = windowResolver ?? new ForegroundWindowResolver();
        _sessionService = sessionService;

        _hotkeyService.FlyoutShortcutTriggered += OnFlyoutShortcut;
        _hotkeyService.CyclePlaybackShortcutTriggered += OnCyclePlaybackShortcut;
        _hotkeyService.CycleCaptureShortcutTriggered += OnCycleCaptureShortcut;
        _hotkeyService.MicMuteShortcutTriggered += OnMicMuteShortcut;
        _hotkeyService.SwapPlaybackShortcutTriggered += OnSwapPlaybackShortcut;

        _mouseHookService.AltMouseWheelTriggered += OnAltMouseWheel;
    }

    private void OnFlyoutShortcut(object? sender, EventArgs e) =>
        FlyoutShortcutTriggered?.Invoke(this, e);

    private void OnCyclePlaybackShortcut(object? sender, EventArgs e) =>
        CyclePlaybackShortcutTriggered?.Invoke(this, e);

    private void OnCycleCaptureShortcut(object? sender, EventArgs e) =>
        CycleCaptureShortcutTriggered?.Invoke(this, e);

    private void OnMicMuteShortcut(object? sender, EventArgs e) =>
        MicMuteShortcutTriggered?.Invoke(this, e);

    private void OnSwapPlaybackShortcut(object? sender, EventArgs e) =>
        SwapPlaybackShortcutTriggered?.Invoke(this, e);

    private void OnAltMouseWheel(object? sender, int deltaWheels)
    {
        int targetPid;
        if (_sessionService != null)
        {
            var sessions = _sessionService.GetActiveSessions();
            targetPid = _windowResolver.ResolveActiveSessionProcessId(sessions);
        }
        else
        {
            var (_, pid, _) = _windowResolver.GetForegroundWindowInfo();
            targetPid = pid;
        }

        if (targetPid > 0)
        {
            ActiveWindowScrollTriggered?.Invoke(this, (targetPid, deltaWheels));
        }
    }

    public bool Initialize(nint windowHandle = 0)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(InputHookService));

        bool hotkeyOk = _hotkeyService.Initialize(windowHandle);
        bool mouseOk = _mouseHookService.Start();

        return hotkeyOk || mouseOk;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _hotkeyService.FlyoutShortcutTriggered -= OnFlyoutShortcut;
        _hotkeyService.CyclePlaybackShortcutTriggered -= OnCyclePlaybackShortcut;
        _hotkeyService.CycleCaptureShortcutTriggered -= OnCycleCaptureShortcut;
        _hotkeyService.MicMuteShortcutTriggered -= OnMicMuteShortcut;
        _hotkeyService.SwapPlaybackShortcutTriggered -= OnSwapPlaybackShortcut;
        _mouseHookService.AltMouseWheelTriggered -= OnAltMouseWheel;

        _hotkeyService.Dispose();
        _mouseHookService.Dispose();

        GC.SuppressFinalize(this);
    }
}
