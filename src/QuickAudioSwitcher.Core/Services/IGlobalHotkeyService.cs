using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services;

public record HotkeyStatus(
    string Name,
    string KeyCombination,
    bool IsRegistered,
    int LastWin32Error = 0,
    string? ErrorDescription = null,
    HotkeyBinding? Binding = null,
    bool Enabled = true
)
{
    public string Action => Name;
}

public interface IGlobalHotkeyService : IDisposable
{
    event EventHandler? FlyoutShortcutTriggered;
    event EventHandler? CyclePlaybackShortcutTriggered;
    event EventHandler? CycleFavoritePlaybackShortcutTriggered { add { } remove { } }
    event EventHandler? CycleCaptureShortcutTriggered;
    event EventHandler? MicMuteShortcutTriggered;
    event EventHandler? MasterMuteShortcutTriggered { add { } remove { } }
    event EventHandler? SwapPlaybackShortcutTriggered;
    event EventHandler? GameChatPriorityShortcutTriggered { add { } remove { } }
    event EventHandler? ToggleSelectedMediaShortcutTriggered { add { } remove { } }
    event EventHandler? CycleForegroundAppOutputShortcutTriggered { add { } remove { } }
    event EventHandler? FocusActiveAppShortcutTriggered { add { } remove { } }
    event EventHandler<IReadOnlyList<HotkeyStatus>>? HotkeysRebound { add { } remove { } }
    event EventHandler<string>? ProfileHotkeyTriggered { add { } remove { } }
    event EventHandler<string>? SceneHotkeyTriggered { add { } remove { } }
    event EventHandler<string>? SoundboardPadHotkeyTriggered { add { } remove { } }

    bool IsRecordingSuspended { get => false; set { } }
    bool IsProEntitled { get => true; set { } }

    IReadOnlyDictionary<string, bool> RegisteredHotkeys { get; }
    IReadOnlyDictionary<string, HotkeyStatus> HotkeyDetails { get; }

    bool Initialize(nint windowHandle = 0);
    bool RegisterAll();
    void UnregisterAll();
    void Rebind(HotkeysSettings settings);
    void Rebind(HotkeysSettings settings, IReadOnlyList<AudioProfile>? profiles) => Rebind(settings);
    void Rebind(HotkeysSettings settings, IReadOnlyList<AudioProfile>? profiles, IReadOnlyList<AudioSceneItem>? scenes, IReadOnlyList<SoundboardPadItem>? soundboardPads) => Rebind(settings, profiles);
    Task<int> TestRegisterHotkeyAsync(HotkeyBinding binding, CancellationToken ct = default) => Task.FromResult(0);
    void TriggerHotkey(int hotkeyId);
    bool ProcessWindowMessage(nint hwnd, int msg, nint wParam, nint lParam);
}
