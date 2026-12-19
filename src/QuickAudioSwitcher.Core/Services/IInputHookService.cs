using System;

namespace QuickAudioSwitcher.Core.Services;

public interface IInputHookService : IDisposable
{
    event EventHandler? FlyoutShortcutTriggered;
    event EventHandler? CyclePlaybackShortcutTriggered;
    event EventHandler? CycleCaptureShortcutTriggered;
    event EventHandler? MicMuteShortcutTriggered;
    event EventHandler? SwapPlaybackShortcutTriggered;
    event EventHandler<(int ProcessId, int DeltaWheels)>? ActiveWindowScrollTriggered;

    bool Initialize(nint windowHandle = 0);
}
