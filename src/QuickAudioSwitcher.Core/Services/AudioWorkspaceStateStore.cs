using System;
using System.Collections.Generic;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Immutable snapshot of the shared workspace audio state consumed by Dynamic Island,
    /// Right-Corner Popup, Settings, Desktop Studio surfaces, Tray, and Local API.
    /// </summary>
    public sealed record AudioWorkspaceSnapshot(
        AudioDeviceInfo? DefaultOutput,
        AudioDeviceInfo? DefaultInput,
        IReadOnlyList<AudioDeviceInfo> OutputDevices,
        IReadOnlyList<AudioDeviceInfo> InputDevices,
        IReadOnlyList<AudioSessionGroupInfo> Sessions,
        AudioProfile? ActiveProfile,
        ChatMixState ChatMix,
        bool MicInUse,
        DateTime CapturedAtUtc);

    /// <summary>
    /// Single reactive state store unifying Core Audio devices, per-app sessions, profiles,
    /// Chat-Mix, and microphone usage across all QAS UI surfaces and Local API.
    /// Updates targeted slices in memory on fine-grained events (volume, profile, Chat-Mix, mic)
    /// to avoid redundant COM device/session enumeration calls, and emits snapshots via a
    /// lightweight event-driven design with zero idle timers.
    /// </summary>
    public sealed class AudioWorkspaceStateStore : IDisposable
    {
        private readonly IAudioDeviceService _devices;
        private readonly IAudioSessionService _sessions;
        private readonly IProfileManager? _profiles;
        private readonly IChatMixEngine? _chatMix;
        private readonly IMicrophoneWatcher? _micWatcher;
        private readonly object _lock = new();
        private AudioWorkspaceSnapshot _current;
        private bool _disposed;

        public event EventHandler<AudioWorkspaceSnapshot>? SnapshotChanged;

        public AudioWorkspaceSnapshot Current
        {
            get { lock (_lock) return _current; }
        }

        public AudioWorkspaceStateStore(
            IAudioDeviceService devices,
            IAudioSessionService sessions,
            IProfileManager? profiles = null,
            IChatMixEngine? chatMix = null,
            IMicrophoneWatcher? micWatcher = null)
        {
            _devices = devices ?? throw new ArgumentNullException(nameof(devices));
            _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
            _profiles = profiles;
            _chatMix = chatMix;
            _micWatcher = micWatcher;

            _current = BuildFullSnapshot();

            _devices.DevicesChanged += OnDevicesChanged;
            _devices.DefaultDeviceChanged += OnDefaultDeviceChanged;
            _devices.DeviceVolumeChanged += OnDeviceVolumeChanged;
            _sessions.SessionsChanged += OnSessionsChanged;
            _sessions.SessionVolumeChanged += OnSessionVolumeChanged;
            if (_profiles != null) _profiles.ActiveProfileChanged += OnProfileChanged;
            if (_chatMix != null) _chatMix.BalanceChanged += OnChatMixChanged;
            if (_micWatcher != null) _micWatcher.MicActiveStateChanged += OnMicStateChanged;
        }

        public void Refresh()
        {
            if (_disposed) return;
            var snap = BuildFullSnapshot();
            PublishSnapshot(snap);
        }

        private void PublishSnapshot(AudioWorkspaceSnapshot snap)
        {
            lock (_lock)
            {
                if (_disposed) return;
                _current = snap;
            }
            SnapshotChanged?.Invoke(this, snap);
        }

        private AudioWorkspaceSnapshot BuildFullSnapshot()
        {
            var outputs = _devices.GetActiveDevices(EDataFlow.eRender);
            var inputs = _devices.GetActiveDevices(EDataFlow.eCapture);
            var defaultOut = _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)
                          ?? _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole);
            var defaultIn = _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                         ?? _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole);
            var sessions = _sessions.GetActiveSessions();
            var chatMix = _chatMix?.CurrentState ?? new ChatMixState(0f, 1f, 1f, false);
            bool micInUse = _micWatcher?.IsMicActive ?? false;

            return new AudioWorkspaceSnapshot(
                defaultOut,
                defaultIn,
                outputs,
                inputs,
                sessions,
                _profiles?.ActiveProfile,
                chatMix,
                micInUse,
                DateTime.UtcNow);
        }

        private void OnDevicesChanged(object? sender, EventArgs e)
        {
            if (_disposed) return;
            var outputs = _devices.GetActiveDevices(EDataFlow.eRender);
            var inputs = _devices.GetActiveDevices(EDataFlow.eCapture);
            var defaultOut = _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)
                          ?? _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole);
            var defaultIn = _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                         ?? _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole);

            AudioWorkspaceSnapshot snap;
            lock (_lock)
            {
                if (_disposed) return;
                snap = _current with
                {
                    DefaultOutput = defaultOut,
                    DefaultInput = defaultIn,
                    OutputDevices = outputs,
                    InputDevices = inputs,
                    CapturedAtUtc = DateTime.UtcNow
                };
                _current = snap;
            }
            SnapshotChanged?.Invoke(this, snap);
        }

        private void OnDefaultDeviceChanged(object? sender, (string DeviceId, ERole Role) e)
        {
            if (_disposed) return;
            var defaultOut = _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)
                          ?? _devices.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole);
            var defaultIn = _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)
                         ?? _devices.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole);

            AudioWorkspaceSnapshot snap;
            lock (_lock)
            {
                if (_disposed) return;
                snap = _current with
                {
                    DefaultOutput = defaultOut,
                    DefaultInput = defaultIn,
                    CapturedAtUtc = DateTime.UtcNow
                };
                _current = snap;
            }
            SnapshotChanged?.Invoke(this, snap);
        }

        private void OnDeviceVolumeChanged(object? sender, (string DeviceId, float Volume, bool IsMuted) e)
        {
            if (_disposed) return;
            AudioWorkspaceSnapshot? snap = null;
            lock (_lock)
            {
                if (_disposed) return;
                bool touched = false;

                var nextOutputs = UpdateDeviceListVolume(_current.OutputDevices, e.DeviceId, e.Volume, e.IsMuted, ref touched);
                var nextInputs = UpdateDeviceListVolume(_current.InputDevices, e.DeviceId, e.Volume, e.IsMuted, ref touched);
                var nextDefaultOut = _current.DefaultOutput != null && string.Equals(_current.DefaultOutput.Id, e.DeviceId, StringComparison.OrdinalIgnoreCase)
                    ? _current.DefaultOutput with { MasterVolume = e.Volume, IsMuted = e.IsMuted }
                    : _current.DefaultOutput;
                var nextDefaultIn = _current.DefaultInput != null && string.Equals(_current.DefaultInput.Id, e.DeviceId, StringComparison.OrdinalIgnoreCase)
                    ? _current.DefaultInput with { MasterVolume = e.Volume, IsMuted = e.IsMuted }
                    : _current.DefaultInput;

                if (touched || !ReferenceEquals(nextDefaultOut, _current.DefaultOutput) || !ReferenceEquals(nextDefaultIn, _current.DefaultInput))
                {
                    snap = _current with
                    {
                        DefaultOutput = nextDefaultOut,
                        DefaultInput = nextDefaultIn,
                        OutputDevices = nextOutputs,
                        InputDevices = nextInputs,
                        CapturedAtUtc = DateTime.UtcNow
                    };
                    _current = snap;
                }
            }
            if (snap != null) SnapshotChanged?.Invoke(this, snap);
        }

        private void OnSessionsChanged(object? sender, EventArgs e)
        {
            if (_disposed) return;
            var sessions = _sessions.GetActiveSessions();
            AudioWorkspaceSnapshot snap;
            lock (_lock)
            {
                if (_disposed) return;
                snap = _current with
                {
                    Sessions = sessions,
                    CapturedAtUtc = DateTime.UtcNow
                };
                _current = snap;
            }
            SnapshotChanged?.Invoke(this, snap);
        }

        private void OnSessionVolumeChanged(object? sender, (string GroupKey, float Volume, bool IsMuted) e)
        {
            if (_disposed) return;
            AudioWorkspaceSnapshot? snap = null;
            lock (_lock)
            {
                if (_disposed) return;
                var currentSessions = _current.Sessions;
                int idx = -1;
                for (int i = 0; i < currentSessions.Count; i++)
                {
                    if (string.Equals(currentSessions[i].GroupKey, e.GroupKey, StringComparison.OrdinalIgnoreCase))
                    {
                        idx = i;
                        break;
                    }
                }
                if (idx >= 0)
                {
                    var updated = new List<AudioSessionGroupInfo>(currentSessions);
                    updated[idx] = updated[idx] with { Volume = e.Volume, IsMuted = e.IsMuted };
                    snap = _current with
                    {
                        Sessions = updated,
                        CapturedAtUtc = DateTime.UtcNow
                    };
                    _current = snap;
                }
            }
            if (snap != null) SnapshotChanged?.Invoke(this, snap);
        }

        private void OnProfileChanged(object? sender, AudioProfile? e)
        {
            if (_disposed) return;
            AudioWorkspaceSnapshot snap;
            lock (_lock)
            {
                if (_disposed) return;
                snap = _current with { ActiveProfile = e, CapturedAtUtc = DateTime.UtcNow };
                _current = snap;
            }
            SnapshotChanged?.Invoke(this, snap);
        }

        private void OnChatMixChanged(object? sender, ChatMixState e)
        {
            if (_disposed) return;
            AudioWorkspaceSnapshot snap;
            lock (_lock)
            {
                if (_disposed) return;
                snap = _current with { ChatMix = e, CapturedAtUtc = DateTime.UtcNow };
                _current = snap;
            }
            SnapshotChanged?.Invoke(this, snap);
        }

        private void OnMicStateChanged(object? sender, bool e)
        {
            if (_disposed) return;
            AudioWorkspaceSnapshot snap;
            lock (_lock)
            {
                if (_disposed) return;
                snap = _current with { MicInUse = e, CapturedAtUtc = DateTime.UtcNow };
                _current = snap;
            }
            SnapshotChanged?.Invoke(this, snap);
        }

        private static IReadOnlyList<AudioDeviceInfo> UpdateDeviceListVolume(
            IReadOnlyList<AudioDeviceInfo> list,
            string deviceId,
            float volume,
            bool isMuted,
            ref bool touched)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Id, deviceId, StringComparison.OrdinalIgnoreCase))
                {
                    var copy = new List<AudioDeviceInfo>(list);
                    copy[i] = copy[i] with { MasterVolume = volume, IsMuted = isMuted };
                    touched = true;
                    return copy;
                }
            }
            return list;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _devices.DevicesChanged -= OnDevicesChanged;
            _devices.DefaultDeviceChanged -= OnDefaultDeviceChanged;
            _devices.DeviceVolumeChanged -= OnDeviceVolumeChanged;
            _sessions.SessionsChanged -= OnSessionsChanged;
            _sessions.SessionVolumeChanged -= OnSessionVolumeChanged;
            if (_profiles != null) _profiles.ActiveProfileChanged -= OnProfileChanged;
            if (_chatMix != null) _chatMix.BalanceChanged -= OnChatMixChanged;
            if (_micWatcher != null) _micWatcher.MicActiveStateChanged -= OnMicStateChanged;
        }
    }
}
