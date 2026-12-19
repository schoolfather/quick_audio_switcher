using System;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services;

public enum PushToTalkMode
{
    Off = 0,
    CoughMute = 1,
    PushToTalk = 2
}

public sealed class PushToTalkStateChangedEventArgs : EventArgs
{
    public PushToTalkMode Mode { get; }
    public bool IsKeyHeld { get; }
    public bool IsMicMuted { get; }

    public PushToTalkStateChangedEventArgs(PushToTalkMode mode, bool isKeyHeld, bool isMicMuted)
    {
        Mode = mode;
        IsKeyHeld = isKeyHeld;
        IsMicMuted = isMicMuted;
    }
}

public interface IPushToTalkService : IDisposable
{
    bool IsPttActive { get; }
    bool IsEnabled { get; }
    PushToTalkMode ActiveMode => PushToTalkMode.Off;
    bool Start();
    void Stop();
    void UpdateSettings(PushToTalkSettings settings);
    void ResetState();
    event EventHandler<bool>? PttStateChanged;
    event EventHandler<PushToTalkStateChangedEventArgs>? StateChanged { add { } remove { } }
}
