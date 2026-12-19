using System;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services;

public enum SoundscapeChannel
{
    Rain = 0,
    Brown = 1,
    Pink = 2,
    WarmWind = 3,
    Cafe = 4,
    Gamma40Hz = 5
}

public interface IAmbientSoundscapeService : IDisposable
{
    bool IsPlaying { get; }
    bool IsPausedForCall { get; }
    bool IsEnabled { get; }
    double MasterVolume { get; }
    bool EnableOscillation { get; }
    bool PauseDuringCalls { get; set; }
    bool IsTimerRunning { get; }
    TimeSpan Remaining { get; }

    event EventHandler? StateChanged;
    event EventHandler? TimerTick;
    event EventHandler? TimerFinished;

    void SetEnabled(bool enabled);
    void SetMasterVolume(double volume);
    double GetChannelVolume(SoundscapeChannel channel);
    void SetChannelVolume(SoundscapeChannel channel, double volume);
    void SetOscillation(bool enabled);
    void ApplySettings(SoundscapeSettings settings);
    void SetCallActive(bool isCallActive);

    void StartTimer(int minutes);
    void CancelTimer();
}
