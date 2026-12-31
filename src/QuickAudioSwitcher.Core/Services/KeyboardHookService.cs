using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;

namespace QuickAudioSwitcher.Core.Services;

public sealed class KeyboardHookService : IKeyboardHookService
{
    private readonly object _syncLock = new();
    private readonly Win32MessageLoopThread _messageLoop = new();
    private nint _hookHandle = nint.Zero;
    private Win32Native.HookProc? _hookDelegate;
    private GCHandle _gcHandle;
    private int _isTargetKeyDown; // 0 = Released, 1 = Pressed
    private bool _disposed;

    public event EventHandler<uint>? KeyDown;
    public event EventHandler<uint>? KeyUp;
    public event EventHandler<(uint VkCode, bool IsDown)>? AnyKeyStateChanged;

    public bool IsHookInstalled => _hookHandle != nint.Zero;
    public uint TargetVkCode { get; set; } = Win32Native.VK_CAPITAL;
    public bool SuppressTargetKey { get; set; } = true;

    public bool Start()
    {
        lock (_syncLock)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(KeyboardHookService));

            if (_messageLoop.IsRunning)
                return true;

            return _messageLoop.Start("QAS_KeyboardHookThread", InstallHookOnLoopThread, CleanupHookOnLoopThread, initTimeoutMs: 500);
        }
    }

    public void Stop()
    {
        lock (_syncLock)
        {
            _messageLoop.Stop(joinTimeoutMs: 200);
            Interlocked.Exchange(ref _isTargetKeyDown, 0);
        }
    }

    private bool InstallHookOnLoopThread()
    {
        _hookDelegate = HookCallback;
        _gcHandle = GCHandle.Alloc(_hookDelegate, GCHandleType.Normal);

        nint hMod = Win32Native.GetModuleHandle(null);
        _hookHandle = Win32Native.SetWindowsHookEx(Win32Native.WH_KEYBOARD_LL, _hookDelegate, hMod, 0);
        return _hookHandle != nint.Zero;
    }

    private void CleanupHookOnLoopThread()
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

    public nint HookCallback(int nCode, nint wParam, nint lParam)
    {
        try
        {
            if (nCode >= 0 && lParam != nint.Zero)
            {
                int msg = (int)wParam;
                var kbd = Marshal.PtrToStructure<Win32Native.KBDLLHOOKSTRUCT>(lParam);

                bool isDownMsg = msg == Win32Native.WM_KEYDOWN || msg == Win32Native.WM_SYSKEYDOWN;
                bool isUpMsg = msg == Win32Native.WM_KEYUP || msg == Win32Native.WM_SYSKEYUP;

                if ((isDownMsg || isUpMsg) && AnyKeyStateChanged != null)
                {
                    uint anyVk = kbd.vkCode;
                    bool down = isDownMsg;
                    if (_hookHandle != nint.Zero)
                    {
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            try { AnyKeyStateChanged?.Invoke(this, (anyVk, down)); }
                            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                        });
                    }
                    else
                    {
                        AnyKeyStateChanged?.Invoke(this, (anyVk, down));
                    }
                }

                if (kbd.vkCode == TargetVkCode)
                {
                    if (isDownMsg)
                    {
                        // Typematic repeat suppression; dispatch off-hook when live OS hook is active so WASAPI/audio calls never hit LowLevelHooksTimeout
                        if (Interlocked.CompareExchange(ref _isTargetKeyDown, 1, 0) == 0)
                        {
                            uint vk = kbd.vkCode;
                            if (_hookHandle != nint.Zero)
                            {
                                ThreadPool.QueueUserWorkItem(_ =>
                                {
                                    try { KeyDown?.Invoke(this, vk); }
                                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                                });
                            }
                            else
                            {
                                KeyDown?.Invoke(this, vk);
                            }
                        }

                        if (SuppressTargetKey)
                        {
                            return (nint)1;
                        }
                    }
                    else if (isUpMsg)
                    {
                        if (Interlocked.CompareExchange(ref _isTargetKeyDown, 0, 1) == 1)
                        {
                            uint vk = kbd.vkCode;
                            if (_hookHandle != nint.Zero)
                            {
                                ThreadPool.QueueUserWorkItem(_ =>
                                {
                                    try { KeyUp?.Invoke(this, vk); }
                                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                                });
                            }
                            else
                            {
                                KeyUp?.Invoke(this, vk);
                            }
                        }

                        if (SuppressTargetKey)
                        {
                            return (nint)1;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
        }

        return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    public void SimulateKeyEvent(uint vkCode, bool isDown)
    {
        AnyKeyStateChanged?.Invoke(this, (vkCode, isDown));
        if (vkCode == TargetVkCode)
        {
            if (isDown)
            {
                if (Interlocked.CompareExchange(ref _isTargetKeyDown, 1, 0) == 0)
                {
                    KeyDown?.Invoke(this, vkCode);
                }
            }
            else
            {
                if (Interlocked.CompareExchange(ref _isTargetKeyDown, 0, 1) == 1)
                {
                    KeyUp?.Invoke(this, vkCode);
                }
            }
        }
    }

    public void Dispose()
    {
        lock (_syncLock)
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
        }
        GC.SuppressFinalize(this);
    }
}
