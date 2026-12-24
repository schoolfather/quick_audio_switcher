using System;
using System.Collections.Generic;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>Event payload describing the active Meeting Mode automation state.</summary>
    public sealed class MeetingModeStateChangedEventArgs : EventArgs
    {
        public MeetingModeStateChangedEventArgs(
            bool isActive,
            string? activeCallApp,
            string? activeCallDisplayName,
            bool isListenOnly,
            MeetingMediaAction? appliedMediaAction,
            IReadOnlyList<string> pausedSessionIds)
        {
            IsActive = isActive;
            ActiveCallApp = activeCallApp;
            ActiveCallDisplayName = activeCallDisplayName;
            IsListenOnly = isListenOnly;
            AppliedMediaAction = appliedMediaAction;
            PausedSessionIds = pausedSessionIds;
        }

        public bool IsActive { get; }
        public string? ActiveCallApp { get; }
        public string? ActiveCallDisplayName { get; }
        public bool IsListenOnly { get; }
        public MeetingMediaAction? AppliedMediaAction { get; }
        public IReadOnlyList<string> PausedSessionIds { get; }
    }

    /// <summary>
    /// Unified Pro Meeting Mode orchestrator coordinating Pause/Duck/Mute media actions,
    /// meeting profile switching, temporary mic level lock, and focus soundscape pausing
    /// through <see cref="SessionOwnershipLedger"/>.
    /// </summary>
    public interface IMeetingModeService : IDisposable
    {
        bool IsMeetingActive { get; }
        string? ActiveCallApp { get; }
        string? ActiveCallDisplayName { get; }
        bool IsListenOnly { get; }
        MeetingMediaAction? AppliedMediaAction { get; }
        IReadOnlyList<string> PausedSessionIds { get; }

        event EventHandler<MeetingModeStateChangedEventArgs>? MeetingStateChanged;
        event EventHandler<string>? ResumeBlocked;

        void Start();
        void Stop();
        void IgnoreCurrentCall();
        void NotifyOutputDisconnected();
    }
}
