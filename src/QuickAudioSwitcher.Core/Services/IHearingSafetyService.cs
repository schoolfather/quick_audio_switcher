using System;

namespace QuickAudioSwitcher.Core.Services;

public interface IHearingSafetyService : IDisposable
{
    bool IsMaxVolumeCapEnabled { get; }
    int MaxVolumeCapPercent { get; }

    event EventHandler<int>? VolumeClamped;
    event EventHandler<string>? PriorityDeviceSwitched;

    void Start();
    void Stop();
    void EnforceCurrentDefaultVolume();
}
