using System;
using System.Collections.Generic;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Tests.Mocks;

public class MockInputHookService : IInputHookService, IGlobalHotkeyService
{
    public bool IsInitialized { get; private set; }
    public nint WindowHandle { get; private set; }
    public bool IsDisposed { get; private set; }

    public event EventHandler? FlyoutShortcutTriggered;
    public event EventHandler? CyclePlaybackShortcutTriggered;
    public event EventHandler? CycleCaptureShortcutTriggered;
    public event EventHandler? MicMuteShortcutTriggered;
    public event EventHandler? SwapPlaybackShortcutTriggered;
    public void RaiseSwapPlayback() => SwapPlaybackShortcutTriggered?.Invoke(this, EventArgs.Empty);
    public event EventHandler? CycleForegroundAppOutputShortcutTriggered;
    public void RaiseCycleForegroundAppOutputShortcut() => CycleForegroundAppOutputShortcutTriggered?.Invoke(this, EventArgs.Empty);
    public event EventHandler<(int ProcessId, int DeltaWheels)>? ActiveWindowScrollTriggered;

    public Dictionary<string, bool> MockRegisteredHotkeys { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["OpenFlyout"] = true,
        ["CyclePlayback"] = true,
        ["CycleCapture"] = true,
        ["MicMute"] = true
    };

    public Dictionary<string, HotkeyStatus> MockHotkeyDetails { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["OpenFlyout"] = new HotkeyStatus("OpenFlyout", "Win+Alt+V", true),
        ["CyclePlayback"] = new HotkeyStatus("CyclePlayback", "Ctrl+Alt+Q", true),
        ["CycleCapture"] = new HotkeyStatus("CycleCapture", "Ctrl+Alt+W", true),
        ["MicMute"] = new HotkeyStatus("MicMute", "Alt+M", true)
    };

    public IReadOnlyDictionary<string, bool> RegisteredHotkeys => MockRegisteredHotkeys;
    public IReadOnlyDictionary<string, HotkeyStatus> HotkeyDetails => MockHotkeyDetails;

    public bool Initialize(nint windowHandle = 0)
    {
        WindowHandle = windowHandle;
        IsInitialized = true;
        return true;
    }

    public void RaiseFlyoutShortcut() => FlyoutShortcutTriggered?.Invoke(this, EventArgs.Empty);
    public void RaiseCyclePlaybackShortcut() => CyclePlaybackShortcutTriggered?.Invoke(this, EventArgs.Empty);
    public void RaiseCycleCaptureShortcut() => CycleCaptureShortcutTriggered?.Invoke(this, EventArgs.Empty);
    public void RaiseMicMuteShortcut() => MicMuteShortcutTriggered?.Invoke(this, EventArgs.Empty);
    public void RaiseActiveWindowScroll(int processId, int deltaWheels) =>
        ActiveWindowScrollTriggered?.Invoke(this, (processId, deltaWheels));

    public bool RegisterAll() => true;

    public void UnregisterAll()
    {
        foreach (var key in MockRegisteredHotkeys.Keys)
        {
            MockRegisteredHotkeys[key] = false;
        }
    }

    public void Rebind(HotkeysSettings settings) { }

    public void TriggerHotkey(int hotkeyId)
    {
        switch (hotkeyId)
        {
            case GlobalHotkeyService.HOTKEY_FLYOUT_ID:
                RaiseFlyoutShortcut();
                break;
            case GlobalHotkeyService.HOTKEY_CYCLE_PLAYBACK_ID:
                RaiseCyclePlaybackShortcut();
                break;
            case GlobalHotkeyService.HOTKEY_CYCLE_CAPTURE_ID:
                RaiseCycleCaptureShortcut();
                break;
            case GlobalHotkeyService.HOTKEY_MIC_MUTE_ID:
                RaiseMicMuteShortcut();
                break;
            case GlobalHotkeyService.HOTKEY_CYCLE_FOREGROUND_OUTPUT_ID:
                RaiseCycleForegroundAppOutputShortcut();
                break;
        }
    }

    public bool ProcessWindowMessage(nint hwnd, int msg, nint wParam, nint lParam) => true;

    public void Dispose()
    {
        IsDisposed = true;
    }
}
