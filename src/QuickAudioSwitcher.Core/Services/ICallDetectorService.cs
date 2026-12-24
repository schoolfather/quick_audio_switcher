using System;
using System.Collections.Generic;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>Snapshot of a visible top-level desktop window used for multi-process browser meeting detection.</summary>
    public sealed record VisibleWindowInfo(int ProcessId, string ProcessName, string Title);

    /// <summary>Payload raised when the detected call state or active call metadata changes.</summary>
    public sealed class CallStateChangedEventArgs : EventArgs
    {
        public CallStateChangedEventArgs(
            bool isCallActive,
            string? activeCallApp,
            string? activeCallDisplayName,
            bool isListenOnly)
        {
            IsCallActive = isCallActive;
            ActiveCallApp = activeCallApp;
            ActiveCallDisplayName = activeCallDisplayName;
            IsListenOnly = isListenOnly;
        }

        public bool IsCallActive { get; }
        public string? ActiveCallApp { get; }
        public string? ActiveCallDisplayName { get; }
        public bool IsListenOnly { get; }
    }

    /// <summary>
    /// Event-driven call detector combining multi-endpoint microphone capture state,
    /// sustained Discord render speech detection, and multi-PID browser window titles.
    /// </summary>
    public interface ICallDetectorService : IDisposable
    {
        bool IsCallActive { get; }
        string? ActiveCallApp { get; }
        string? ActiveCallDisplayName { get; }
        bool IsListenOnly { get; }
        bool IsCurrentCallIgnored { get; }

        event EventHandler<CallStateChangedEventArgs>? CallStateChanged;

        void Start();
        void Stop();
        void IgnoreCurrentCall();
        void EvaluateNow();
    }
}
