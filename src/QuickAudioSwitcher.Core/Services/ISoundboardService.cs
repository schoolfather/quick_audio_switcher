using System;

namespace QuickAudioSwitcher.Core.Services;

public interface ISoundboardService : IDisposable
{
    double MasterVolume { get; set; }

    event EventHandler<string>? PadPlayed;
    event EventHandler<string>? SceneApplied;

    bool PlayPad(string padId);
    bool PlayFile(string filePath, double padVolume = 1.0);
    void StopAll();
    bool ApplyScene(string sceneId);
}
