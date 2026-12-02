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
    public const int HOTKEY_FOCUS_MODE_ID = 1006;
    public const int HOTKEY_COMMAND_PALETTE_ID = 1007;
    public const int HOTKEY_RADIAL_WHEEL_ID = 1008;
    public const int HOTKEY_ISLAND_SWITCH_ID = 1009;
    public const int HOTKEY_GAME_CHAT_ID = 1010;
    public const int HOTKEY_PROFILE_BASE_ID = 0x4000;
    private const int HOTKEY_TEST_ID = 0x7FFE;

    private const uint WM_APP_REBIND = 0x8001;
    private const uint WM_APP_WORK = 0x8002;

    public const string HOTKEY_NAME_FLYOUT = "OpenFlyout";
    public const string HOTKEY_NAME_CYCLE_PLAYBACK = "CyclePlayback";
    public const string HOTKEY_NAME_CYCLE_CAPTURE = "CycleCapture";
    public const string HOTKEY_NAME_MIC_MUTE = "MicMute";
    public const string HOTKEY_NAME_SWAP_PLAYBACK = "SwapPlayback";
    public const string HOTKEY_NAME_FOCUS_MODE = "FocusMode";
    public const string HOTKEY_NAME_COMMAND_PALETTE = "CommandPalette";
    public const string HOTKEY_NAME_RADIAL_WHEEL = "RadialWheel";
    public const string HOTKEY_NAME_ISLAND_SWITCH = "IslandQuickSwitch";
    public const string HOTKEY_NAME_GAME_CHAT = "GameChatPriority";

    private readonly object _syncLock = new();
    private readonly ConcurrentDictionary<string, bool> _registeredHotkeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, HotkeyStatus> _hotkeyDetails = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<int, string> _profileHotkeyIds = new();
    private readonly ConcurrentQueue<Action> _pumpWorkQueue = new();
    private readonly ManualResetEventSlim _initSignal = new(false);

    private HotkeysSettings _settings;
    private IReadOnlyList<AudioProfile> _profiles = Array.Empty<AudioProfile>();
    private Thread? _messageThread;
    private nint _messageHwnd = nint.Zero;
    private Win32Native.WndProcDelegate? _wndProcDelegate;
    private string? _windowClassName;
    private bool _isExternalHwnd;
    private bool _disposed;

    public event EventHandler? FlyoutShortcutTriggered;
    public event EventHandler? CyclePlaybackShortcutTriggered;
    public event EventHandler? CycleCaptureShortcutTriggered;
    public event EventHandler? MicMuteShortcutTriggered;
    public event EventHandler? SwapPlaybackShortcutTriggered;
    public event EventHandler? FocusModeShortcutTriggered;
    public event EventHandler? CommandPaletteShortcutTriggered;
    public event EventHandler? RadialWheelShortcutTriggered;
    public event EventHandler? IslandSwitchShortcutTriggered;
    public event EventHandler? GameChatPriorityShortcutTriggered;
    public event EventHandler<IReadOnlyList<HotkeyStatus>>? HotkeysRebound;
    public event EventHandler<string>? ProfileHotkeyTriggered;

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

        while (Win32Native.GetMessage(out var msg, nint.Zero, 0, 0))
        {
            Win32Native.TranslateMessage(ref msg);
            Win32Native.DispatchMessage(ref msg);
        }

        UnregisterAllInternal();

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
            while (_pumpWorkQueue.TryDequeue(out var action))
            {
                try { action(); }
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
        if (id >= HOTKEY_PROFILE_BASE_ID && _profileHotkeyIds.TryGetValue(id, out var profileId))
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
            case HOTKEY_CYCLE_CAPTURE_ID:
                Task.Run(() => CycleCaptureShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
            case HOTKEY_MIC_MUTE_ID:
                Task.Run(() => MicMuteShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
            case HOTKEY_SWAP_PLAYBACK_ID:
                Task.Run(() => SwapPlaybackShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
            case HOTKEY_FOCUS_MODE_ID:
                Task.Run(() => FocusModeShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
            case HOTKEY_COMMAND_PALETTE_ID:
                Task.Run(() => CommandPaletteShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
            case HOTKEY_RADIAL_WHEEL_ID:
                Task.Run(() => RadialWheelShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
            case HOTKEY_GAME_CHAT_ID:
                Task.Run(() => GameChatPriorityShortcutTriggered?.Invoke(this, EventArgs.Empty));
                break;
            case HOTKEY_ISLAND_SWITCH_ID:
                Task.Run(() => IslandSwitchShortcutTriggered?.Invoke(this, EventArgs.Empty));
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

        bool allOk = true;

        allOk &= RegisterSingleHotkey(HOTKEY_NAME_FLYOUT, HOTKEY_FLYOUT_ID, _settings.OpenFlyout);
        allOk &= RegisterSingleHotkey(HOTKEY_NAME_CYCLE_PLAYBACK, HOTKEY_CYCLE_PLAYBACK_ID, _settings.CycleOutputDevices);
        allOk &= RegisterSingleHotkey(HOTKEY_NAME_CYCLE_CAPTURE, HOTKEY_CYCLE_CAPTURE_ID, _settings.CycleInputDevices);
        allOk &= RegisterSingleHotkey(HOTKEY_NAME_MIC_MUTE, HOTKEY_MIC_MUTE_ID, _settings.ToggleGlobalMicMute);

        // Secondary hotkeys: always record HotkeyStatus even if null/disabled/conflicted
        RegisterSingleHotkey(HOTKEY_NAME_SWAP_PLAYBACK, HOTKEY_SWAP_PLAYBACK_ID, _settings.SwapPreviousPlayback);
        RegisterSingleHotkey(HOTKEY_NAME_FOCUS_MODE, HOTKEY_FOCUS_MODE_ID, _settings.FocusMode);
        RegisterSingleHotkey(HOTKEY_NAME_COMMAND_PALETTE, HOTKEY_COMMAND_PALETTE_ID, _settings.CommandPalette);
        RegisterSingleHotkey(HOTKEY_NAME_RADIAL_WHEEL, HOTKEY_RADIAL_WHEEL_ID, _settings.RadialWheel);
        RegisterSingleHotkey(HOTKEY_NAME_ISLAND_SWITCH, HOTKEY_ISLAND_SWITCH_ID, _settings.IslandQuickSwitch);
        RegisterSingleHotkey(HOTKEY_NAME_GAME_CHAT, HOTKEY_GAME_CHAT_ID, _settings.GameChatPriority);

        // AudioProfile hotkeys (ID range 0x4000+)
        int nextProfileId = HOTKEY_PROFILE_BASE_ID;
        foreach (var profile in _profiles)
        {
            if (profile?.Hotkey == null || string.IsNullOrWhiteSpace(profile.Hotkey.Key)) continue;
            int id = nextProfileId++;
            string name = $"Profile:{profile.Id}";
            if (RegisterSingleHotkey(name, id, profile.Hotkey))
            {
                _profileHotkeyIds[id] = profile.Id;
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
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_CYCLE_CAPTURE_ID);
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_MIC_MUTE_ID);
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_SWAP_PLAYBACK_ID);
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_FOCUS_MODE_ID);
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_COMMAND_PALETTE_ID);
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_RADIAL_WHEEL_ID);
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_ISLAND_SWITCH_ID);
        Win32Native.UnregisterHotKey(_messageHwnd, HOTKEY_GAME_CHAT_ID);

        foreach (int profileHotkeyId in _profileHotkeyIds.Keys)
        {
            Win32Native.UnregisterHotKey(_messageHwnd, profileHotkeyId);
        }
        _profileHotkeyIds.Clear();

        foreach (var key in _registeredHotkeys.Keys)
        {
            _registeredHotkeys[key] = false;
        }
    }

    public void Rebind(HotkeysSettings settings) => Rebind(settings, null);

    public void Rebind(HotkeysSettings settings, IReadOnlyList<AudioProfile>? profiles)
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

    public Task<int> TestRegisterHotkeyAsync(HotkeyBinding binding, CancellationToken ct = default)
    {
        if (binding == null || string.IsNullOrWhiteSpace(binding.Key))
            return Task.FromResult(87);

        if (!TryParseBinding(binding, out uint modifiers, out uint vk))
            return Task.FromResult(87);

        nint hwnd;
        bool isExternal;
        lock (_syncLock)
        {
            if (_disposed) return Task.FromResult(0);
            hwnd = _messageHwnd;
            isExternal = _isExternalHwnd;
        }

        if (hwnd != nint.Zero && !isExternal)
        {
            var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            _pumpWorkQueue.Enqueue(() =>
            {
                try
                {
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
            });
            Win32Native.PostMessage(hwnd, WM_APP_WORK, 0, 0);
            return tcs.Task;
        }

        return Task.Run(() =>
        {
            if (Win32Native.RegisterHotKey(nint.Zero, HOTKEY_TEST_ID, modifiers, vk))
            {
                Win32Native.UnregisterHotKey(nint.Zero, HOTKEY_TEST_ID);
                return 0;
            }
            return Marshal.GetLastWin32Error();
        }, ct);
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
        SetInitialStatus(HOTKEY_NAME_CYCLE_CAPTURE, _settings.CycleInputDevices);
        SetInitialStatus(HOTKEY_NAME_MIC_MUTE, _settings.ToggleGlobalMicMute);
        SetInitialStatus(HOTKEY_NAME_SWAP_PLAYBACK, _settings.SwapPreviousPlayback);
        SetInitialStatus(HOTKEY_NAME_FOCUS_MODE, _settings.FocusMode);
        SetInitialStatus(HOTKEY_NAME_COMMAND_PALETTE, _settings.CommandPalette);
        SetInitialStatus(HOTKEY_NAME_RADIAL_WHEEL, _settings.RadialWheel);
        SetInitialStatus(HOTKEY_NAME_GAME_CHAT, _settings.GameChatPriority);
        SetInitialStatus(HOTKEY_NAME_ISLAND_SWITCH, _settings.IslandQuickSwitch);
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
        lock (_syncLock)
        {
            if (_disposed) return;
            _disposed = true;

            if (_messageHwnd != nint.Zero)
            {
                if (!_isExternalHwnd)
                {
                    Win32Native.PostMessage(_messageHwnd, Win32Native.WM_CLOSE, 0, 0);
                    if (_messageThread != null && _messageThread.IsAlive)
                    {
                        _messageThread.Join(TimeSpan.FromSeconds(2));
                    }
                }
                else
                {
                    UnregisterAllInternal();
                    _messageHwnd = nint.Zero;
                }
            }

            _initSignal.Dispose();
        }
        GC.SuppressFinalize(this);
    }
}
