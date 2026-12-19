using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;

namespace QuickAudioSwitcher.Core.Services;

public class ForegroundWatcher : IForegroundWatcher
{
    public const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    private const int OBJID_WINDOW = 0;
    private const int CHILDID_SELF = 0;

    private readonly IProcessTreeProvider _processTreeProvider;
    private readonly object _syncLock = new();
    private Thread? _hookThread;
    private uint _hookThreadId;
    private nint _hookHandle = nint.Zero;
    private nint _locationHookHandle = nint.Zero;
    private uint _locationHookPid;
    private Win32Native.WinEventDelegate? _winEventDelegate;
    private GCHandle _gcHandle;
    private TaskCompletionSource<bool>? _initTcs;
    private TrailingDebouncer? _locationDebouncer;
    private bool _disposed;

    public bool IsRunning => _hookHandle != nint.Zero;
    public string? CurrentForegroundProcess { get; private set; }
    public int CurrentForegroundProcessId { get; private set; }
    public nint CurrentForegroundHwnd { get; private set; }
    public event EventHandler<ForegroundProcessChangedEventArgs>? ForegroundProcessChanged;
    /// <summary>
    /// Raised (debounced) when the current foreground window moves or resizes (e.g. Alt+Enter windowed &lt;-&gt; exclusive fullscreen).
    /// </summary>
    public event EventHandler<ForegroundProcessChangedEventArgs>? ForegroundWindowLocationChanged;

    public ForegroundWatcher(IProcessTreeProvider? processTreeProvider = null, int locationDebounceMs = 200)
    {
        _processTreeProvider = processTreeProvider ?? new WindowsProcessTreeProvider();
        int quietMs = Math.Clamp(locationDebounceMs, 20, 1000);
        _locationDebouncer = new TrailingDebouncer(EmitForegroundLocationChanged, quietPeriodMs: quietMs, maxLatencyMs: Math.Max(quietMs * 2, 400));
    }

    public void Start()
    {
        lock (_syncLock)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ForegroundWatcher));
            if (_hookThread != null && _hookThread.IsAlive) return;

            _initTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _hookThread = new Thread(HookThreadProc)
            {
                Name = "QAS_ForegroundWatcherThread",
                IsBackground = true
            };
            _hookThread.SetApartmentState(ApartmentState.STA);
            _hookThread.Start();

            // Wait briefly for the hook to initialize
            try
            {
                _initTcs.Task.Wait(TimeSpan.FromMilliseconds(500));
            }
            catch (System.Exception swallowedEx3)
            {
                QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx3);
                // Degrade gracefully if initialization timed out
            }

            // Capture initial foreground window if one is active
            CaptureCurrentForeground();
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

    private void CaptureCurrentForeground()
    {
        try
        {
            nint hwnd = Win32Native.GetForegroundWindow();
            if (hwnd != nint.Zero)
            {
                Win32Native.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != 0)
                {
                    int processId = (int)pid;
                    string? imagePath = _processTreeProvider.GetProcessImagePath(processId);
                    string procName = !string.IsNullOrEmpty(imagePath)
                        ? Path.GetFileName(imagePath)
                        : $"process_{processId}.exe";

                    CurrentForegroundHwnd = hwnd;
                    CurrentForegroundProcessId = processId;
                    CurrentForegroundProcess = procName;
                }
            }
        }
        catch (System.Exception swallowedEx4)
        {
            QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx4);
            // Shield against errors querying foreground
        }
    }

    private void HookThreadProc()
    {
        try
        {
            _hookThreadId = Win32Native.GetCurrentThreadId();
            _winEventDelegate = OnWinEventCallback;
            _gcHandle = GCHandle.Alloc(_winEventDelegate);

            _hookHandle = Win32Native.SetWinEventHook(
                Win32Native.EVENT_SYSTEM_FOREGROUND,
                Win32Native.EVENT_SYSTEM_FOREGROUND,
                nint.Zero,
                _winEventDelegate,
                0,
                0,
                Win32Native.WINEVENT_OUTOFCONTEXT | Win32Native.WINEVENT_SKIPOWNPROCESS);

            // Scope EVENT_OBJECT_LOCATIONCHANGE strictly to the active foreground PID
            // instead of installing a global (0, 0) hook across every window in Windows.
            nint initialFgHwnd = Win32Native.GetForegroundWindow();
            if (initialFgHwnd != nint.Zero)
            {
                Win32Native.GetWindowThreadProcessId(initialFgHwnd, out uint initialPid);
                UpdateLocationHookPidOnHookThread(initialPid);
            }

            _initTcs?.TrySetResult(_hookHandle != nint.Zero);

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
            UnhookLocationOnHookThread();
            if (_hookHandle != nint.Zero)
            {
                try
                {
                    Win32Native.UnhookWinEvent(_hookHandle);
                }
                catch (System.Exception swallowedEx1) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx1); }
                _hookHandle = nint.Zero;
            }
            if (_gcHandle.IsAllocated)
            {
                try
                {
                    _gcHandle.Free();
                }
                catch (System.Exception swallowedEx2) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx2); }
            }
        }
    }

    private void OnWinEventCallback(nint hWinEventHook, uint eventType, nint hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (hwnd == nint.Zero)
            return;

        if (eventType == EVENT_OBJECT_LOCATIONCHANGE)
        {
            HandleLocationChangeEvent(hwnd, idObject, idChild);
            return;
        }

        if (eventType != Win32Native.EVENT_SYSTEM_FOREGROUND)
            return;

        try
        {
            Win32Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return;

            int processId = (int)pid;
            string? imagePath = _processTreeProvider.GetProcessImagePath(processId);
            string procName = !string.IsNullOrEmpty(imagePath)
                ? Path.GetFileName(imagePath)
                : $"process_{processId}.exe";

            CurrentForegroundHwnd = hwnd;
            CurrentForegroundProcessId = processId;
            CurrentForegroundProcess = procName;

            UpdateLocationHookPidOnHookThread(pid);

            ForegroundProcessChanged?.Invoke(this, new ForegroundProcessChangedEventArgs(hwnd, processId, procName));
        }
        catch (System.Exception swallowedEx5)
        {
            QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx5);
            // Shield hook callback from unhandled exceptions
        }
    }

    private void UpdateLocationHookPidOnHookThread(uint targetPid)
    {
        if (_disposed || _winEventDelegate == null) return;
        if (targetPid == _locationHookPid) return;

        UnhookLocationOnHookThread();

        if (targetPid == 0 || targetPid == (uint)Environment.ProcessId)
            return;

        try
        {
            nint hook = Win32Native.SetWinEventHook(
                EVENT_OBJECT_LOCATIONCHANGE,
                EVENT_OBJECT_LOCATIONCHANGE,
                nint.Zero,
                _winEventDelegate,
                targetPid,
                0,
                Win32Native.WINEVENT_OUTOFCONTEXT | Win32Native.WINEVENT_SKIPOWNPROCESS);
            if (hook != nint.Zero)
            {
                _locationHookHandle = hook;
                _locationHookPid = targetPid;
            }
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
        }
    }

    private void UnhookLocationOnHookThread()
    {
        if (_locationHookHandle != nint.Zero)
        {
            try
            {
                Win32Native.UnhookWinEvent(_locationHookHandle);
            }
            catch (Exception swallowedExLoc)
            {
                DiagnosticLogger.Instance.LogSwallowed(swallowedExLoc);
            }
            _locationHookHandle = nint.Zero;
        }
        _locationHookPid = 0;
    }

    /// <summary>
    /// Filters <c>EVENT_OBJECT_LOCATIONCHANGE</c> strictly to top-level window geometry changes on the
    /// tracked foreground HWND and schedules a debounced notification. Exposed internally/publicly for deterministic tests.
    /// </summary>
    public bool HandleLocationChangeEvent(nint hwnd, int idObject, int idChild)
    {
        if (_disposed || hwnd == nint.Zero) return false;
        if (idObject != OBJID_WINDOW || idChild != CHILDID_SELF) return false;
        if (hwnd != CurrentForegroundHwnd) return false;

        _locationDebouncer?.Trigger();
        return true;
    }

    /// <summary>Sets tracked foreground state for deterministic unit tests without requiring a live Win32 hook.</summary>
    public void SetTrackedForegroundForTest(nint hwnd, int processId, string? processName)
    {
        CurrentForegroundHwnd = hwnd;
        CurrentForegroundProcessId = processId;
        CurrentForegroundProcess = processName;
    }

    private void EmitForegroundLocationChanged()
    {
        if (_disposed) return;
        nint hwnd = CurrentForegroundHwnd;
        int pid = CurrentForegroundProcessId;
        string? procName = CurrentForegroundProcess;
        if (hwnd == nint.Zero || string.IsNullOrWhiteSpace(procName)) return;

        try
        {
            ForegroundWindowLocationChanged?.Invoke(this, new ForegroundProcessChangedEventArgs(hwnd, pid, procName));
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _locationDebouncer?.Dispose();
        _locationDebouncer = null;
        Stop();
        GC.SuppressFinalize(this);
    }
}
