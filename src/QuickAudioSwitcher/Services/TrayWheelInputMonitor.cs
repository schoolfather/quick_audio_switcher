using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Services
{
    /// <summary>
    /// EarTrumpet-inspired tray icon scroll-wheel monitor using Win32 Raw Input (<c>RIDEV_INPUTSINK</c>)
    /// on a dedicated background Win32 message-only window thread — zero global mouse hooks (<c>WH_MOUSE_LL</c>)
    /// and zero 1000 Hz mouse-move flood on the WPF UI thread.
    /// Hit-tests the cursor against the SoundBar tray icon bounding box via <c>Shell_NotifyIconGetRect</c>.
    /// </summary>
    public sealed class TrayWheelInputMonitor : IDisposable
    {
        private const int WM_INPUT = 0x00FF;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIM_TYPEMOUSE = 0;
        private const ushort RI_MOUSE_WHEEL = 0x0400;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const uint RIDEV_REMOVE = 0x00000001;
        private const ushort HID_USAGE_PAGE_GENERIC = 0x01;
        private const ushort HID_USAGE_GENERIC_MOUSE = 0x02;
        private const int StackBufferSize = 64;

        private static readonly uint HeaderSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
        private static readonly int RawMouseSize = Marshal.SizeOf<RAWMOUSE>();

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NOTIFYICONIDENTIFIER
        {
            public uint cbSize;
            public nint hWnd;
            public uint uID;
            public Guid guidItem;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public nint hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public nint hDevice;
            public nint wParam;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct RAWMOUSE
        {
            [FieldOffset(0)] public ushort usFlags;
            [FieldOffset(4)] public uint ulButtons;
            [FieldOffset(4)] public ushort usButtonFlags;
            [FieldOffset(6)] public ushort usButtonData;
            [FieldOffset(8)] public uint ulRawButtons;
            [FieldOffset(12)] public int lLastX;
            [FieldOffset(16)] public int lLastY;
            [FieldOffset(20)] public uint ulExtraInformation;
        }

        private readonly Func<bool> _isEnabled;
        private readonly Func<(bool Ok, RECT Rect)> _tryGetTrayRect;
        private readonly object _syncLock = new();
        private Dispatcher? _uiDispatcher;
        private Thread? _inputThread;
        private uint _inputThreadId;
        private nint _hwnd;
        private string? _windowClassName;
        private Win32Native.WndProcDelegate? _wndProcDelegate;
        private GCHandle _wndProcHandle;
        private volatile bool _registered;
        private volatile bool _disposed;

        /// <summary>True when Raw Input mouse wheel monitoring is active.</summary>
        public bool IsActive => _registered && !_disposed;

        /// <summary>
        /// Raised on the UI thread when the mouse wheel scrolls while the cursor is directly over the tray icon.
        /// Event argument is the signed Win32 wheel delta (positive = scroll up, negative = scroll down).
        /// </summary>
        public event EventHandler<int>? WheelScrolledOverTray;

        public TrayWheelInputMonitor(Func<bool> isEnabled, Func<(bool Ok, RECT Rect)> tryGetTrayRect)
        {
            _isEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
            _tryGetTrayRect = tryGetTrayRect ?? throw new ArgumentNullException(nameof(tryGetTrayRect));
        }

        /// <summary>
        /// Pure hit-test helper matching Win32 <c>PtInRect</c> half-open semantics:
        /// <c>[Left, Right)</c> and <c>[Top, Bottom)</c>. Returns false for empty or inverted rectangles.
        /// </summary>
        public static bool IsPointInTrayRect(int px, int py, RECT rect)
        {
            if (rect.Right <= rect.Left || rect.Bottom <= rect.Top)
                return false;

            return px >= rect.Left && px < rect.Right && py >= rect.Top && py < rect.Bottom;
        }

        /// <summary>
        /// Queries Windows Shell for the screen bounding rectangle of the specified notification icon.
        /// </summary>
        public static bool TryGetTrayIconRect(nint hwnd, uint uid, Guid guidItem, out RECT rect)
        {
            rect = default;
            if (hwnd == nint.Zero && guidItem == Guid.Empty)
                return false;

            try
            {
                var id = new NOTIFYICONIDENTIFIER
                {
                    cbSize = (uint)Marshal.SizeOf<NOTIFYICONIDENTIFIER>(),
                    hWnd = hwnd,
                    uID = uid,
                    guidItem = guidItem
                };
                int hr = Shell_NotifyIconGetRect(ref id, out rect);
                return hr == 0 && rect.Right > rect.Left && rect.Bottom > rect.Top;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return false;
            }
        }

        /// <summary>
        /// Starts Raw Input monitoring on a dedicated background Win32 message-only window thread.
        /// Captures the calling (UI) <see cref="Dispatcher"/> so wheel hits are marshaled back cleanly.
        /// </summary>
        public bool Start()
        {
            lock (_syncLock)
            {
                if (_disposed) return false;
                if (_registered) return true;

                _uiDispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
                var initTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                _inputThread = new Thread(() => InputThreadProc(initTcs))
                {
                    Name = "QAS_TrayWheelRawInputThread",
                    IsBackground = true
                };
                _inputThread.Start();

                try
                {
                    initTcs.Task.Wait(TimeSpan.FromMilliseconds(500));
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }

                return _registered;
            }
        }

        private void InputThreadProc(TaskCompletionSource<bool> initTcs)
        {
            nint hInstance = Win32Native.GetModuleHandle(null);
            string className = $"QAS_TrayWheelRawInput_{Guid.NewGuid():N}";
            _windowClassName = className;

            try
            {
                _inputThreadId = Win32Native.GetCurrentThreadId();
                _wndProcDelegate = WndProc;
                _wndProcHandle = GCHandle.Alloc(_wndProcDelegate);

                var wc = new Win32Native.WNDCLASSEX
                {
                    cbSize = (uint)Marshal.SizeOf<Win32Native.WNDCLASSEX>(),
                    lpfnWndProc = _wndProcDelegate,
                    hInstance = hInstance,
                    lpszMenuName = null!,
                    lpszClassName = className
                };

                if (Win32Native.RegisterClassEx(ref wc) == 0)
                {
                    int err = Marshal.GetLastWin32Error();
                    DiagnosticLogger.Instance.LogWarning($"[TrayWheelInputMonitor] RegisterClassEx failed (err={err}).");
                    initTcs.TrySetResult(false);
                    return;
                }

                _hwnd = Win32Native.CreateWindowEx(
                    0,
                    className,
                    className,
                    0,
                    0, 0, 0, 0,
                    Win32Native.HWND_MESSAGE,
                    nint.Zero,
                    hInstance,
                    nint.Zero);

                if (_hwnd == nint.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    DiagnosticLogger.Instance.LogWarning($"[TrayWheelInputMonitor] CreateWindowEx failed (err={err}).");
                    initTcs.TrySetResult(false);
                    return;
                }

                var rid = new RAWINPUTDEVICE
                {
                    usUsagePage = HID_USAGE_PAGE_GENERIC,
                    usUsage = HID_USAGE_GENERIC_MOUSE,
                    dwFlags = RIDEV_INPUTSINK,
                    hwndTarget = _hwnd
                };

                _registered = RegisterRawInputDevices([rid], 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
                if (!_registered)
                {
                    int err = Marshal.GetLastWin32Error();
                    DiagnosticLogger.Instance.LogWarning($"[TrayWheelInputMonitor] RegisterRawInputDevices failed (err={err}).");
                    initTcs.TrySetResult(false);
                    return;
                }

                initTcs.TrySetResult(true);

                while (Win32Native.GetMessage(out var msg, nint.Zero, 0, 0) > 0)
                {
                    Win32Native.TranslateMessage(ref msg);
                    Win32Native.DispatchMessage(ref msg);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[TrayWheelInputMonitor] Background Raw Input thread failed", ex);
                initTcs.TrySetResult(false);
            }
            finally
            {
                if (_registered)
                {
                    _registered = false;
                    try
                    {
                        var ridRemove = new RAWINPUTDEVICE
                        {
                            usUsagePage = HID_USAGE_PAGE_GENERIC,
                            usUsage = HID_USAGE_GENERIC_MOUSE,
                            dwFlags = RIDEV_REMOVE,
                            hwndTarget = nint.Zero
                        };
                        RegisterRawInputDevices([ridRemove], 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogSwallowed(ex);
                    }
                }

                if (_hwnd != nint.Zero)
                {
                    try { Win32Native.DestroyWindow(_hwnd); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    _hwnd = nint.Zero;
                }

                if (!string.IsNullOrEmpty(_windowClassName))
                {
                    try { Win32Native.UnregisterClass(_windowClassName, hInstance); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    _windowClassName = null;
                }

                if (_wndProcHandle.IsAllocated)
                {
                    try { _wndProcHandle.Free(); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                }

                _wndProcDelegate = null;
                _inputThreadId = 0;
            }
        }

        private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
        {
            if (msg == WM_INPUT && !_disposed)
            {
                ProcessRawInput(lParam);
                return nint.Zero;
            }

            return Win32Native.DefWindowProc(hwnd, msg, wParam, lParam);
        }

        private void ProcessRawInput(nint hRawInput)
        {
            try
            {
                Span<byte> buffer = stackalloc byte[StackBufferSize];
                uint size = StackBufferSize;
                uint copied = GetRawInputData(
                    hRawInput,
                    RID_INPUT,
                    ref MemoryMarshal.GetReference(buffer),
                    ref size,
                    HeaderSize);

                if (copied == unchecked((uint)-1) || copied < HeaderSize + (uint)RawMouseSize)
                {
                    return;
                }

                var header = MemoryMarshal.Read<RAWINPUTHEADER>(buffer);
                if (header.dwType != RIM_TYPEMOUSE)
                {
                    return;
                }

                var mouse = MemoryMarshal.Read<RAWMOUSE>(buffer.Slice((int)HeaderSize));
                if ((mouse.usButtonFlags & RI_MOUSE_WHEEL) == 0)
                {
                    return;
                }

                short wheelDelta = unchecked((short)mouse.usButtonData);
                if (wheelDelta == 0 || !_isEnabled())
                {
                    return;
                }

                if (!GetCursorPos(out var pt))
                {
                    return;
                }

                var (ok, rect) = _tryGetTrayRect();
                if (!ok || !IsPointInTrayRect(pt.X, pt.Y, rect))
                {
                    return;
                }

                DispatchWheelScrolled(wheelDelta);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void DispatchWheelScrolled(int wheelDelta)
        {
            var handler = WheelScrolledOverTray;
            if (handler == null || _disposed) return;

            var dispatcher = _uiDispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
            {
                handler(this, wheelDelta);
                return;
            }

            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return;

            dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (!_disposed)
                {
                    WheelScrolledOverTray?.Invoke(this, wheelDelta);
                }
            });
        }

        public void Dispose()
        {
            Thread? threadToJoin;
            uint threadId;
            lock (_syncLock)
            {
                if (_disposed) return;
                _disposed = true;
                threadToJoin = _inputThread;
                threadId = _inputThreadId;
                _inputThread = null;
            }

            if (threadId != 0)
            {
                try { Win32Native.PostThreadMessage(threadId, Win32Native.WM_QUIT, 0, 0); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }

            if (threadToJoin != null && threadToJoin.IsAlive && threadToJoin != Thread.CurrentThread)
            {
                try { threadToJoin.Join(TimeSpan.FromMilliseconds(500)); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterRawInputDevices(
            [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] RAWINPUTDEVICE[] pRawInputDevices,
            uint uiNumDevices,
            uint cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(
            nint hRawInput,
            uint uiCommand,
            ref byte pData,
            ref uint pcbSize,
            uint cbSizeHeader);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("shell32.dll")]
        private static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier, out RECT iconLocation);
    }
}
