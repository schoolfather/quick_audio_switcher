using System;
using System.Collections.Generic;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Tests.Mocks;

public sealed class MockMicrophoneWatcher : IMicrophoneWatcher
{
    public bool IsRunning { get; private set; }
    public bool IsMicActive { get; set; }
    public IReadOnlyList<string> ActiveMicProcesses { get; set; } = Array.Empty<string>();
    public event EventHandler<bool>? MicActiveStateChanged;

    public void Start() => IsRunning = true;
    public void Stop() => IsRunning = false;

    public void SimulateActiveProcessesChanged(IReadOnlyList<string> processes)
    {
        ActiveMicProcesses = processes ?? Array.Empty<string>();
        IsMicActive = ActiveMicProcesses.Count > 0;
        MicActiveStateChanged?.Invoke(this, IsMicActive);
    }

    public void Dispose()
    {
        IsRunning = false;
    }
}
