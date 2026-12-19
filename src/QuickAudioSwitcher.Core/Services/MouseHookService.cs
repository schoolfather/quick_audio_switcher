using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services;

public readonly record struct MouseWheelEvent(short RawDelta, uint Timestamp);

public class MouseHookService : IDisposable
{
    private readonly object _syncLock = new();
    private FocusedAppVolumeScrollSettings _settings;
    private readonly Channel<MouseWheelEvent> _channel;
    private readonly CancellationTokenSource _cts = new();

    private Thread? _hookThread;
    private uint _hookThreadId;
    private nint _hookHandle = nint.Zero;
    private Win32Native.HookProc? _hookDelegate;
    private GCHandle _gcHandle;
    private TaskCompletionSource<bool>? _initTcs;
    private Task? _consumerTask;

    private int _altSuppressionArmed; // 0 = unfree, 1 = armed
    private int _accumulator;
    private bool _disposed;

    public event EventHandler<int>? AltMouseWheelTriggered;

    public bool IsHookInstalled => _hookHandle != nint.Zero;
    public bool IsAltSuppressionArmed => Volatile.Read(ref _altSuppressionArmed) == 1;

    public MouseHookService(FocusedAppVolumeScrollSettings? settings = null)
    {
        _settings = settings ?? new FocusedAppVolumeScrollSettings();

        var channelOptions = new BoundedChannelOptions(64)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        };
        _channel = Channel.CreateBounded<MouseWheelEvent>(channelOptions);

        _consumerTask = Task.Run(() => ProcessWheelEventsAsync(_cts.Token));

        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
    }

    private void OnProcessExit(object? sender, EventArgs e) => Dispose();
    private void OnUnhandledException(object? sender, UnhandledExceptionEventArgs e) => Dispose();

    /// <summary>True while the low-level mouse hook is installed.</summary>
    public bool IsHookActive => _hookThread != null && _hookThread.IsAlive;

    /// <summary>
    /// Follows the setting: the hook exists only while Alt+scroll is switched on, so a user who turns it off has no
    /// low-level mouse hook in the system at all (some antivirus and anti-cheat tools treat those with suspicion).
    /// <paramref name="settings"/> replaces the remembered settings object (a settings reset or import swaps it).
    /// </summary>
    public void ApplySettings(FocusedAppVolumeScrollSettings settings)
    {
        lock (_syncLock)
        {
            if (_disposed) return;
            _settings = settings ?? _settings;
            if (_settings.Enabled && _settings.UseMouseWheel) Start();
            else Stop();
        }
    }

    public bool Start()
    {
        lock (_syncLock)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(MouseHookService));

            if (!_settings.Enabled || !_settings.UseMouseWheel)
                return false;

            if (_hookThread != null && _hookThread.IsAlive)
                return true;

            _initTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            _hookThread = new Thread(HookThreadProc)
            {
                Name = "QAS_MouseHookThread",
                IsBackground = true
            };
            _hookThread.SetApartmentState(ApartmentState.STA);
            _hookThread.Start();

            bool ready = _initTcs.Task.Wait(TimeSpan.FromMilliseconds(500));
            return ready && _initTcs.Task.Result;
        }
    }

    public void Stop()
    {
        lock (_syncLock)
        {
            if (_hookThreadId != 0)
            {
                Win32Native.PostThreadMessage(_hookThreadId, Win32Native.WM_QUIT, 0, 0);
                if (_hookThread != null && _hookThread.IsAlive)
                {
                    _hookThread.Join(TimeSpan.FromMilliseconds(200));
                }
                _hookThread = null;
                _hookThreadId = 0;
            }
        }
    }

    private void HookThreadProc()
    {
        try
        {
            _hookDelegate = HookCallback;
            _gcHandle = GCHandle.Alloc(_hookDelegate, GCHandleType.Normal);

            nint hMod = Win32Native.GetModuleHandle(null);
            _hookHandle = Win32Native.SetWindowsHookEx(Win32Native.WH_MOUSE_LL, _hookDelegate, hMod, 0);

            if (_hookHandle == nint.Zero)
            {
                _initTcs?.TrySetResult(false);
                return;
            }

            _hookThreadId = Win32Native.GetCurrentThreadId();
            _initTcs?.TrySetResult(true);

            while (Win32Native.GetMessage(out var msg, nint.Zero, 0, 0) > 0)
            {
                Win32Native.TranslateMessage(ref msg);
                Win32Native.DispatchMessage(ref msg);
            }
        }
        catch (Exception ex)
        {
            _initTcs?.TrySetException(ex);
        }
        finally
        {
            if (_hookHandle != nint.Zero)
            {
                Win32Native.UnhookWindowsHookEx(_hookHandle);
                _hookHandle = nint.Zero;
            }

            if (_gcHandle.IsAllocated)
            {
                _gcHandle.Free();
            }
        }
    }

    private nint HookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode < 0 || wParam != (nint)Win32Native.WM_MOUSEWHEEL)
        {
            return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        bool isAltDown = (Win32Native.GetAsyncKeyState(Win32Native.VK_MENU) & 0x8000) != 0;
        if (!isAltDown)
        {
            Interlocked.Exchange(ref _altSuppressionArmed, 0);
            return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        bool isCtrlDown = (Win32Native.GetAsyncKeyState(Win32Native.VK_CONTROL) & 0x8000) != 0;
        bool isShiftDown = (Win32Native.GetAsyncKeyState(Win32Native.VK_SHIFT) & 0x8000) != 0;
        if (isCtrlDown || isShiftDown)
        {
            return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var hookStruct = Marshal.PtrToStructure<Win32Native.MSLLHOOKSTRUCT>(lParam);
        short rawDelta = unchecked((short)((hookStruct.mouseData >> 16) & 0xFFFF));
        if (rawDelta == 0)
        {
            return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        if (_settings.SuppressAltMenuBar)
        {
            if (Interlocked.CompareExchange(ref _altSuppressionArmed, 1, 0) == 0)
            {
                SuppressAltMenuBar();
            }
        }

        _channel.Writer.TryWrite(new MouseWheelEvent(rawDelta, hookStruct.time));

        // Swallow the mouse wheel event so the active document does not scroll
        return (nint)1;
    }

    public void SuppressAltMenuBar()
    {
        Win32Native.keybd_event(
            (byte)Win32Native.VK_CONTROL,
            0,
            Win32Native.KEYEVENTF_KEYDOWN,
            Win32Native.DUMMY_KEY_EXTRA_INFO);

        Win32Native.keybd_event(
            (byte)Win32Native.VK_CONTROL,
            0,
            Win32Native.KEYEVENTF_KEYUP,
            Win32Native.DUMMY_KEY_EXTRA_INFO);
    }

    public void SimulateWheelEvent(short rawDelta, bool isAltDown)
    {
        if (!isAltDown)
        {
            Interlocked.Exchange(ref _altSuppressionArmed, 0);
            return;
        }

        if (_settings.SuppressAltMenuBar)
        {
            if (Interlocked.CompareExchange(ref _altSuppressionArmed, 1, 0) == 0)
            {
                SuppressAltMenuBar();
            }
        }

        _channel.Writer.TryWrite(new MouseWheelEvent(rawDelta, 0));
    }

    private async Task ProcessWheelEventsAsync(CancellationToken ct)
    {
        var reader = _channel.Reader;

        try
        {
            while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                while (reader.TryRead(out var evt))
                {
                    if (evt.RawDelta == 0) continue;

                    int currentAcc = Interlocked.Add(ref _accumulator, evt.RawDelta);
                    int wheelSteps = currentAcc / Win32Native.WHEEL_DELTA;

                    if (wheelSteps != 0)
                    {
                        int consumed = wheelSteps * Win32Native.WHEEL_DELTA;
                        Interlocked.Add(ref _accumulator, -consumed);

                        _ = Task.Run(() => AltMouseWheelTriggered?.Invoke(this, wheelSteps));
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Clean exit
        }
    }

    public void Dispose()
    {
        lock (_syncLock)
        {
            if (_disposed) return;
            _disposed = true;

            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;

            Stop();

            if (_hookHandle != nint.Zero)
            {
                Win32Native.UnhookWindowsHookEx(_hookHandle);
                _hookHandle = nint.Zero;
            }

            _cts.Cancel();
            _channel.Writer.TryComplete();
            _cts.Dispose();
        }
        GC.SuppressFinalize(this);
    }
}
