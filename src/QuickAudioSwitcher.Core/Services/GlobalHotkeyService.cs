using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services;

public class GlobalHotkeyService : IGlobalHotkeyService
{
    public const int HOTKEY_FLYOUT_ID = 1001;
    public const int HOTKEY_CYCLE_PLAYBACK_ID = 1002;
    public const int HOTKEY_CYCLE_CAPTURE_ID = 1003;
    public const int HOTKEY_MIC_MUTE_ID = 1004;
    public const int HOTKEY_SWAP_PLAYBACK_ID = 1005;
    public const int HOTKEY_GAME_CHAT_ID = 1010;
    public const int HOTKEY_MASTER_MUTE_ID = 1012;
    public const int HOTKEY_CYCLE_FAV_PLAYBACK_ID = 1013;
    public const int HOTKEY_SELECTED_MEDIA_ID = 1015;
    public const int HOTKEY_CYCLE_FOREGROUND_OUTPUT_ID = 1016;
    public const int HOTKEY_FOCUS_ACTIVE_APP_ID = 1017;
    public const int HOTKEY_PROFILE_BASE_ID = 0x4000;
    public const int HOTKEY_SCENE_BASE_ID = 0x5000;
    public const int HOTKEY_SOUNDBOARD_BASE_ID = 0x6000;
    private const int HOTKEY_TEST_ID = 0x7FFE;

    private const uint WM_APP_REBIND = 0x8001;
    private const uint WM_APP_WORK = 0x8002;

    public const string HOTKEY_NAME_FLYOUT = "OpenFlyout";
    public const string HOTKEY_NAME_CYCLE_PLAYBACK = "CyclePlayback";
    public const string HOTKEY_NAME_CYCLE_FAV_PLAYBACK = "CycleFavoritePlayback";
    public const string HOTKEY_NAME_CYCLE_CAPTURE = "CycleCapture";
    public const string HOTKEY_NAME_MIC_MUTE = "MicMute";
    public const string HOTKEY_NAME_MASTER_MUTE = "MasterMute";
    public const string HOTKEY_NAME_SWAP_PLAYBACK = "SwapPlayback";
    public const string HOTKEY_NAME_GAME_CHAT = "GameChatPriority";
    public const string HOTKEY_NAME_SELECTED_MEDIA = "ToggleSelectedMedia";
    public const string HOTKEY_NAME_CYCLE_FOREGROUND_OUTPUT = "CycleForegroundAppOutput";
    public const string HOTKEY_NAME_FOCUS_ACTIVE_APP = "FocusActiveApp";

    private readonly object _syncLock = new();
    private readonly ConcurrentDictionary<string, bool> _registeredHotkeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, HotkeyStatus> _hotkeyDetails = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<int, string> _profileHotkeyIds = new();
    private readonly ConcurrentDictionary<int, string> _sceneHotkeyIds = new();
    private readonly ConcurrentDictionary<int, string> _soundboardHotkeyIds = new();
    private readonly ConcurrentQueue<(Action Work, Action? OnCancelled)> _pumpWorkQueue = new();
    private readonly ManualResetEventSlim _initSignal = new(false);

    private HotkeysSettings _settings;
    private IReadOnlyList<AudioProfile> _profiles = Array.Empty<AudioProfile>();
    private IReadOnlyList<AudioSceneItem> _scenes = Array.Empty<AudioSceneItem>();
    private IReadOnlyList<SoundboardPadItem> _soundboardPads = Array.Empty<SoundboardPadItem>();
    private Thread? _messageThread;
    private nint _messageHwnd = nint.Zero;
    private Win32Native.WndProcDelegate? _wndProcDelegate;
    private string? _windowClassName;
    private bool _isExternalHwnd;
    private bool _disposed;
    private volatile bool _isRecordingSuspended;
    private volatile bool _isProEntitled = true;
    private long _lastMicMuteTickMs;

    /// <summary>
    /// While true (user is recording a new shortcut in Settings), all QAS hotkey execution is suspended
    /// so pressing e.g. Alt+M during recording never toggles the microphone.
    /// </summary>
    public bool IsRecordingSuspended
    {
        get => _isRecordingSuspended;
        set => _isRecordingSuspended = value;
    }

    /// <summary>
    /// When false (Free tier), Pro-only commands (GameChatPriority) are NOT
    /// registered with Windows and do not report false conflicts.
    /// </summary>
    public bool IsProEntitled
    {
        get => _isProEntitled;
        set => _isProEntitled = value;
    }

    public event EventHandler? FlyoutShortcutTriggered;
    public event EventHandler? CyclePlaybackShortcutTriggered;
    public event EventHandler? CycleFavoritePlaybackShortcutTriggered;
    public event EventHandler? CycleCaptureShortcutTriggered;
    public event EventHandler? MicMuteShortcutTriggered;
    public event EventHandler? MasterMuteShortcutTriggered;
    public event EventHandler? SwapPlaybackShortcutTriggered;
    public event EventHandler? GameChatPriorityShortcutTriggered;
    public event EventHandler? ToggleSelectedMediaShortcutTriggered;
    public event EventHandler? CycleForegroundAppOutputShortcutTriggered;
    public event EventHandler? FocusActiveAppShortcutTriggered;
    public event EventHandler<IReadOnlyList<HotkeyStatus>>? HotkeysRebound;
    public event EventHandler<string>? ProfileHotkeyTriggered;
    public event EventHandler<string>? SceneHotkeyTriggered;
    public event EventHandler<string>? SoundboardPadHotkeyTriggered;

    public IReadOnlyDictionary<string, bool> RegisteredHotkeys => _registeredHotkeys;
    public IReadOnlyDictionary<string, HotkeyStatus> HotkeyDetails => _hotkeyDetails;

    public GlobalHotkeyService(HotkeysSettings? settings = null)
    {
        _settings = settings ?? new HotkeysSettings();
        PopulateInitialStatuses();
    }

    public bool Initialize(nint windowHandle = 0)
    {
        lock (_syncLock)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(GlobalHotkeyService));

            if (_messageThread != null || _messageHwnd != nint.Zero)
                return true;

            if (windowHandle != nint.Zero)
            {
                _isExternalHwnd = true;
                _messageHwnd = windowHandle;
                bool ok = RegisterAllInternal();
                RaiseHotkeysRebound();
                return ok;
            }

            _initSignal.Reset();
            _messageThread = new Thread(MessageLoopWorker)
            {
                Name = "QAS-Hotkey-Pump",
                IsBackground = true
            };
            _messageThread.SetApartmentState(ApartmentState.STA);
            _messageThread.Start();

            return _initSignal.Wait(TimeSpan.FromSeconds(3));
        }
    }

    private void MessageLoopWorker()
    {
        _windowClassName = $"QuickAudioSwitcher_HotkeyWin_{Guid.NewGuid():N}";
        _wndProcDelegate = WndProc;

        var wc = new Win32Native.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<Win32Native.WNDCLASSEX>(),
            lpfnWndProc = _wndProcDelegate,
            hInstance = Win32Native.GetModuleHandle(null),
            lpszClassName = _windowClassName
        };

        Win32Native.RegisterClassEx(ref wc);

        _messageHwnd = Win32Native.CreateWindowEx(
            0,
            _windowClassName,
            "QAS_Hotkey_Window",
            0,
            0, 0, 0, 0,
            Win32Native.HWND_MESSAGE,
            nint.Zero,
            wc.hInstance,
            nint.Zero);

        RegisterAllInternal();
        _initSignal.Set();
        RaiseHotkeysRebound();

        while (Win32Native.GetMessage(out var msg, nint.Zero, 0, 0) > 0)
        {
            Win32Native.TranslateMessage(ref msg);
            Win32Native.DispatchMessage(ref msg);
        }

        UnregisterAllInternal();
        DrainCancelledPumpWork();

        if (_messageHwnd != nint.Zero)
        {
            Win32Native.DestroyWindow(_messageHwnd);
            _messageHwnd = nint.Zero;
        }

        if (!string.IsNullOrEmpty(_windowClassName))
        {
            Win32Native.UnregisterClass(_windowClassName, wc.hInstance);
        }
    }

    private nint WndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == Win32Native.WM_HOTKEY)
        {
            DispatchHotkey((int)wParam);
            return nint.Zero;
        }

        if (msg == WM_APP_REBIND)
        {
            try
            {
                lock (_syncLock)
                {
                    if (!_disposed && _messageHwnd != nint.Zero)
                    {
                        UnregisterAllInternal();
                        RegisterAllInternal();
                    }
                }
                RaiseHotkeysRebound();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[GlobalHotkeyService] WM_APP_REBIND failed", ex);
            }
            return nint.Zero;
        }

        if (msg == WM_APP_WORK)
        {
            while (_pumpWorkQueue.TryDequeue(out var item))
            {
                try { item.Work(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogError("[GlobalHotkeyService] Pump work failed", ex); }
            }
            return nint.Zero;
        }

        if (msg == Win32Native.WM_CLOSE)
        {
            Win32Native.DestroyWindow(hWnd);
            return nint.Zero;
        }

        if (msg == Win32Native.WM_DESTROY)
        {
            Win32Native.PostQuitMessage(0);
            return nint.Zero;
        }

        return Win32Native.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    public bool ProcessWindowMessage(nint hwnd, int msg, nint wParam, nint lParam)
    {
        if (msg == Win32Native.WM_HOTKEY)
        {
            DispatchHotkey((int)wParam);
            return true;
        }
        return false;
    }

    public void TriggerHotkey(int hotkeyId)
    {
        DispatchHotkey(hotkeyId);
    }

    private void DispatchHotkey(int id)
    {
        if (_isRecordingSuspended || _settings.GlobalHotkeysSuspended)
            return;

        if (id >= HOTKEY_SOUNDBOARD_BASE_ID && _soundboardHotkeyIds.TryGetValue(id, out var padId))
        {
            if (!_isProEntitled) return;
            Task.Run(() => SoundboardPadHotkeyTriggered?.Invoke(this, padId));
            return;
        }

        if (id >= HOTKEY_SCENE_BASE_ID && id < HOTKEY_SOUNDBOARD_BASE_ID && _sceneHotkeyIds.TryGetValue(id, out var sceneId))
        {
            if (!_isProEntitled) return;
            Task.Run(() => SceneHotkeyTriggered?.Invoke(this, sceneId));
            return;
        }

        if (id >= HOTKEY_PROFILE_BASE_ID && id < HOTKEY_SCENE_BASE_ID && _profileHotkeyIds.TryGetValue(id, out var profileId))
        {
            Task.Run(() => ProfileHotkeyTriggered?.Invoke(this, profileId));
            return;
        }

        switch (id)
        {
            case HOTKEY_FLYOUT_ID:
                Task.Run(() => FlyoutShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
            case HOTKEY_CYCLE_PLAYBACK_ID:
                Task.Run(() => CyclePlaybackShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
            case HOTKEY_CYCLE_FAV_PLAYBACK_ID:
                Task.Run(() => CycleFavoritePlaybackShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
            case HOTKEY_CYCLE_CAPTURE_ID:
                Task.Run(() => CycleCaptureShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
            case HOTKEY_MIC_MUTE_ID:
            {
                // Hold-key debounce: holding mute key down toggles only once
                long nowMs = Environment.TickCount64;
                if (nowMs - Interlocked.Read(ref _lastMicMuteTickMs) < 350) return;
                Interlocked.Exchange(ref _lastMicMuteTickMs, nowMs);
                Task.Run(() => MicMuteShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
            }
            case HOTKEY_MASTER_MUTE_ID:
                Task.Run(() => MasterMuteShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
            case HOTKEY_SWAP_PLAYBACK_ID:
                Task.Run(() => SwapPlaybackShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
            case HOTKEY_GAME_CHAT_ID:
                if (!_isProEntitled) return;
                Task.Run(() => GameChatPriorityShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
            case HOTKEY_SELECTED_MEDIA_ID:
                Task.Run(() => ToggleSelectedMediaShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
            case HOTKEY_CYCLE_FOREGROUND_OUTPUT_ID:
                if (!_isProEntitled) return;
                Task.Run(() => CycleForegroundAppOutputShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
            case HOTKEY_FOCUS_ACTIVE_APP_ID:
                Task.Run(() => FocusActiveAppShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
        }
    }

    public bool RegisterAll()
    {
        lock (_syncLock)
        {
            return RegisterAllInternal();
        }
    }

    private bool RegisterAllInternal()
    {
        if (_messageHwnd == nint.Zero)
            return false;

        _hotkeyDetails.Clear();
        _registeredHotkeys.Clear();
        _profileHotkeyIds.Clear();
        _sceneHotkeyIds.Clear();
        _soundboardHotkeyIds.Clear();

        if (_settings.GlobalHotkeysSuspended)
        {
            return true;
        }

        bool allOk = true;

        allOk &= RegisterSingleHotkey(HOTKEY_NAME_FLYOUT, HOTKEY_FLYOUT_ID, _settings.OpenFlyout);
        allOk &= RegisterSingleHotkey(HOTKEY_NAME_CYCLE_PLAYBACK, HOTKEY_CYCLE_PLAYBACK_ID, _settings.CycleOutputDevices);
        RegisterSingleHotkey(HOTKEY_NAME_CYCLE_FAV_PLAYBACK, HOTKEY_CYCLE_FAV_PLAYBACK_ID, _settings.CycleFavoriteOutputDevices);
        RegisterSingleHotkey(HOTKEY_NAME_CYCLE_CAPTURE, HOTKEY_CYCLE_CAPTURE_ID, _settings.CycleInputDevices);
        allOk &= RegisterSingleHotkey(HOTKEY_NAME_MIC_MUTE, HOTKEY_MIC_MUTE_ID, _settings.ToggleGlobalMicMute);
        RegisterSingleHotkey(HOTKEY_NAME_MASTER_MUTE, HOTKEY_MASTER_MUTE_ID, _settings.ToggleMasterMute);
        RegisterSingleHotkey(HOTKEY_NAME_SWAP_PLAYBACK, HOTKEY_SWAP_PLAYBACK_ID, _settings.SwapPreviousPlayback);
        if (_isProEntitled)
        {
            RegisterSingleHotkey(HOTKEY_NAME_GAME_CHAT, HOTKEY_GAME_CHAT_ID, _settings.GameChatPriority);
            RegisterSingleHotkey(HOTKEY_NAME_CYCLE_FOREGROUND_OUTPUT, HOTKEY_CYCLE_FOREGROUND_OUTPUT_ID, _settings.CycleForegroundAppOutput);
        }
        RegisterSingleHotkey(HOTKEY_NAME_SELECTED_MEDIA, HOTKEY_SELECTED_MEDIA_ID, _settings.ToggleSelectedMedia);
        RegisterSingleHotkey(HOTKEY_NAME_FOCUS_ACTIVE_APP, HOTKEY_FOCUS_ACTIVE_APP_ID, _settings.FocusActiveApp);

        // AudioProfile hotkeys (ID range 0x4000+)
        int nextProfileId = HOTKEY_PROFILE_BASE_ID;
        foreach (var profile in _profiles)
        {
            if (profile?.Hotkey == null || string.IsNullOrWhiteSpace(profile.Hotkey.Key)) continue;
            int id = nextProfileId++;
            if (id >= HOTKEY_SCENE_BASE_ID) break;
            string name = $"Profile:{profile.Id}";
            if (RegisterSingleHotkey(name, id, profile.Hotkey))
            {
                _profileHotkeyIds[id] = profile.Id;
            }
        }

        if (_isProEntitled)
        {
            // AudioScene hotkeys (ID range 0x5000+)
            int nextSceneId = HOTKEY_SCENE_BASE_ID;
            foreach (var scene in _scenes)
            {
                if (scene?.Hotkey == null || string.IsNullOrWhiteSpace(scene.Hotkey.Key)) continue;
                int id = nextSceneId++;
                if (id >= HOTKEY_SOUNDBOARD_BASE_ID) break;
                string name = $"Scene:{scene.Id}";
                if (RegisterSingleHotkey(name, id, scene.Hotkey))
                {
                    _sceneHotkeyIds[id] = scene.Id;
                }
            }

            // Soundboard pad hotkeys (ID range 0x6000+)
            int nextPadId = HOTKEY_SOUNDBOARD_BASE_ID;
            foreach (var pad in _soundboardPads)
            {
                if (pad?.Hotkey == null || string.IsNullOrWhiteSpace(pad.Hotkey.Key)) continue;
                int id = nextPadId++;
                if (id >= HOTKEY_TEST_ID) break;
                string name = $"Soundboard:{pad.Id}";
                if (RegisterSingleHotkey(name, id, pad.Hotkey))
                {
                    _soundboardHotkeyIds[id] = pad.Id;
                }
            }
        }

        return allOk;
    }

    private bool RegisterSingleHotkey(string name, int id, HotkeyBinding? binding)
    {
        if (binding == null)
        {
            _registeredHotkeys[name] = false;
            _hotkeyDetails[name] = new HotkeyStatus(name, "", false, 0, "Not set", null, Enabled: false);
            return false;
        }

        string comboStr = FormatBinding(binding);

        if (!binding.Enabled || string.IsNullOrWhiteSpace(binding.Key))
        {
            _registeredHotkeys[name] = false;
            _hotkeyDetails[name] = new HotkeyStatus(name, comboStr, false, 0, "Disabled in settings", binding, Enabled: false);
            return false;
        }

        if (!TryParseBinding(binding, out uint modifiers, out uint vk))
        {
            _registeredHotkeys[name] = false;
            _hotkeyDetails[name] = new HotkeyStatus(name, comboStr, false, 87, "Invalid key combination", binding, Enabled: true);
            return false;
        }

        Win32Native.UnregisterHotKey(_messageHwnd, id);

        bool success = Win32Native.RegisterHotKey(_messageHwnd, id, modifiers, vk);
        if (success)
        {
            _registeredHotkeys[name] = true;
            _hotkeyDetails[name] = new HotkeyStatus(name, comboStr, true, 0, null, binding, Enabled: true);
            return true;
        }

        int lastError = Marshal.GetLastWin32Error();
        _registeredHotkeys[name] = false;
        _hotkeyDetails[name] = new HotkeyStatus(name, comboStr, false, lastError, $"Failed to register hotkey '{comboStr}' (Error {lastError})", binding, Enabled: true);
        return false;
    }

    public void UnregisterAll()
    {
        lock (_syncLock)
        {
            UnregisterAllInternal();
        }
    }

    private void UnregisterAllInternal()
    {
        if (_messageHwnd == nint.Zero)
            return;

        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_FLYOUT_ID);
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_CYCLE_PLAYBACK_ID);
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_CYCLE_FAV_PLAYBACK_ID);
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_CYCLE_CAPTURE_ID);
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_MIC_MUTE_ID);
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_MASTER_MUTE_ID);
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_SWAP_PLAYBACK_ID);
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_GAME_CHAT_ID);
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_SELECTED_MEDIA_ID);
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_CYCLE_FOREGROUND_OUTPUT_ID);
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_FOCUS_ACTIVE_APP_ID);

        foreach (int profileHotkeyId in _profileHotkeyIds.Keys)
        {
            Win32Native.UnregisterHotKey(_messageHwnd, profileHotkeyId);
        }
        _profileHotkeyIds.Clear();

        foreach (int sceneHotkeyId in _sceneHotkeyIds.Keys)
        {
            Win32Native.UnregisterHotKey(_messageHwnd, sceneHotkeyId);
        }
        _sceneHotkeyIds.Clear();

        foreach (int padHotkeyId in _soundboardHotkeyIds.Keys)
        {
            Win32Native.UnregisterHotKey(_messageHwnd, padHotkeyId);
        }
        _soundboardHotkeyIds.Clear();

        foreach (var key in _registeredHotkeys.Keys)
        {
            _registeredHotkeys[key] = false;
        }
    }

    public void Rebind(HotkeysSettings settings) => Rebind(settings, null, null, null);

    public void Rebind(HotkeysSettings settings, IReadOnlyList<AudioProfile>? profiles) => Rebind(settings, profiles, null, null);

    public void Rebind(
        HotkeysSettings settings,
        IReadOnlyList<AudioProfile>? profiles,
        IReadOnlyList<AudioSceneItem>? scenes,
        IReadOnlyList<SoundboardPadItem>? soundboardPads)
    {
        nint hwndToNotify = nint.Zero;
        bool isExternal;

        lock (_syncLock)
        {
            if (_disposed) return;
            _settings = settings ?? new HotkeysSettings();
            if (profiles != null)
            {
                _profiles = profiles.ToList();
            }
            if (scenes != null)
            {
                _scenes = scenes.ToList();
            }
            if (soundboardPads != null)
            {
                _soundboardPads = soundboardPads.ToList();
            }
            PopulateInitialStatuses();
            hwndToNotify = _messageHwnd;
            isExternal = _isExternalHwnd;

            if (hwndToNotify != nint.Zero && isExternal)
            {
                UnregisterAllInternal();
                RegisterAllInternal();
            }
        }

        if (hwndToNotify != nint.Zero)
        {
            if (!isExternal)
            {
                // Marshal onto the QAS-Hotkey-Pump thread that owns _messageHwnd (C-4)
                Win32Native.PostMessage(hwndToNotify, WM_APP_REBIND, 0, 0);
            }
            else
            {
                RaiseHotkeysRebound();
            }
        }
        else
        {
            RaiseHotkeysRebound();
        }
    }

    public async Task<int> TestRegisterHotkeyAsync(HotkeyBinding binding, CancellationToken ct = default)
    {
        if (binding == null || string.IsNullOrWhiteSpace(binding.Key))
            return 87;

        if (!TryParseBinding(binding, out uint modifiers, out uint vk))
            return 87;

        nint hwnd;
        bool isExternal;
        lock (_syncLock)
        {
            if (_disposed) return 0;
            hwnd = _messageHwnd;
            isExternal = _isExternalHwnd;
        }

        if (hwnd != nint.Zero && !isExternal)
        {
            var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            _pumpWorkQueue.Enqueue((() =>
            {
                try
                {
                    if (_disposed)
                    {
                        tcs.TrySetResult(0);
                        return;
                    }
                    if (Win32Native.RegisterHotKey(hwnd, HOTKEY_TEST_ID, modifiers, vk))
                    {
                        Win32Native.UnregisterHotKey(hwnd, HOTKEY_TEST_ID);
                        tcs.TrySetResult(0);
                    }
                    else
                    {
                        tcs.TrySetResult(Marshal.GetLastWin32Error());
                    }
                }
                catch
                {
                    tcs.TrySetResult(1409);
                }
            }, () => tcs.TrySetResult(0)));
            if (_disposed || !Win32Native.PostMessage(hwnd, WM_APP_WORK, 0, 0))
            {
                tcs.TrySetResult(0);
            }
            return await tcs.Task.ConfigureAwait(false);
        }

        return await Task.Run(() =>
        {
            if (Win32Native.RegisterHotKey(nint.Zero, HOTKEY_TEST_ID, modifiers, vk))
            {
                Win32Native.UnregisterHotKey(nint.Zero, HOTKEY_TEST_ID);
                return 0;
            }
            return Marshal.GetLastWin32Error();
        }, ct).ConfigureAwait(false);
    }

    private void RaiseHotkeysRebound()
    {
        try
        {
            var snapshot = _hotkeyDetails.Values.ToList();
            Task.Run(() =>
            {
                try { HotkeysRebound?.Invoke(this, snapshot); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogError("[GlobalHotkeyService] HotkeysRebound subscriber error", ex); }
            });
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
        }
    }

    private void PopulateInitialStatuses()
    {
        SetInitialStatus(HOTKEY_NAME_FLYOUT, _settings.OpenFlyout);
        SetInitialStatus(HOTKEY_NAME_CYCLE_PLAYBACK, _settings.CycleOutputDevices);
        SetInitialStatus(HOTKEY_NAME_CYCLE_FAV_PLAYBACK, _settings.CycleFavoriteOutputDevices);
        SetInitialStatus(HOTKEY_NAME_CYCLE_CAPTURE, _settings.CycleInputDevices);
        SetInitialStatus(HOTKEY_NAME_MIC_MUTE, _settings.ToggleGlobalMicMute);
        SetInitialStatus(HOTKEY_NAME_MASTER_MUTE, _settings.ToggleMasterMute);
        SetInitialStatus(HOTKEY_NAME_SWAP_PLAYBACK, _settings.SwapPreviousPlayback);
        if (_isProEntitled)
        {
            SetInitialStatus(HOTKEY_NAME_GAME_CHAT, _settings.GameChatPriority);
            SetInitialStatus(HOTKEY_NAME_CYCLE_FOREGROUND_OUTPUT, _settings.CycleForegroundAppOutput);
        }
        else
        {
            _registeredHotkeys.TryRemove(HOTKEY_NAME_GAME_CHAT, out _);
            _hotkeyDetails.TryRemove(HOTKEY_NAME_GAME_CHAT, out _);
            _registeredHotkeys.TryRemove(HOTKEY_NAME_CYCLE_FOREGROUND_OUTPUT, out _);
            _hotkeyDetails.TryRemove(HOTKEY_NAME_CYCLE_FOREGROUND_OUTPUT, out _);
        }
        SetInitialStatus(HOTKEY_NAME_SELECTED_MEDIA, _settings.ToggleSelectedMedia);
        SetInitialStatus(HOTKEY_NAME_FOCUS_ACTIVE_APP, _settings.FocusActiveApp);
    }

    private void DrainCancelledPumpWork()
    {
        while (_pumpWorkQueue.TryDequeue(out var item))
        {
            try { item.OnCancelled?.Invoke(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }
    }

    private void SetInitialStatus(string name, HotkeyBinding? binding)
    {
        if (binding == null)
        {
            _registeredHotkeys[name] = false;
            _hotkeyDetails[name] = new HotkeyStatus(name, "", false, 0, "Not set", null, Enabled: false);
            return;
        }

        string comboStr = FormatBinding(binding);
        if (!binding.Enabled || string.IsNullOrWhiteSpace(binding.Key))
        {
            _registeredHotkeys[name] = false;
            _hotkeyDetails[name] = new HotkeyStatus(name, comboStr, false, 0, "Disabled in settings", binding, Enabled: false);
        }
        else
        {
            _registeredHotkeys[name] = false;
            _hotkeyDetails[name] = new HotkeyStatus(name, comboStr, false, 0, "Not registered", binding, Enabled: true);
        }
    }

    public static bool TryParseBinding(HotkeyBinding binding, out uint modifiers, out uint vk)
        => VirtualKeyMap.TryParseBinding(binding, out modifiers, out vk);

    private static string FormatBinding(HotkeyBinding binding)
    {
        var parts = new List<string>();
        if (binding.Modifiers != null)
        {
            parts.AddRange(binding.Modifiers);
        }
        if (!string.IsNullOrEmpty(binding.Key))
        {
            parts.Add(binding.Key);
        }
        return string.Join("+", parts);
    }

    public void Dispose()
    {
        nint hwndToClose = nint.Zero;
        Thread? threadToJoin = null;
        lock (_syncLock)
        {
            if (_disposed) return;
            _disposed = true;

            if (_messageHwnd != nint.Zero)
            {
                if (!_isExternalHwnd)
                {
                    hwndToClose = _messageHwnd;
                    threadToJoin = _messageThread;
                }
                else
                {
                    UnregisterAllInternal();
                    _messageHwnd = nint.Zero;
                }
            }
        }

        // Release _syncLock before posting WM_CLOSE and joining so WndProc (WM_APP_REBIND) cannot deadlock
        if (hwndToClose != nint.Zero)
        {
            Win32Native.PostMessage(hwndToClose, Win32Native.WM_CLOSE, 0, 0);
            if (threadToJoin != null && threadToJoin.IsAlive)
            {
                threadToJoin.Join(TimeSpan.FromSeconds(2));
            }
        }

        DrainCancelledPumpWork();
        _initSignal.Dispose();
        GC.SuppressFinalize(this);
    }
}
