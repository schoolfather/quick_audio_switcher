using System;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Core.Interop;

/// <summary>
/// Manages a dedicated STA background thread hosting a Win32 message loop for low-level hooks and WinEvent hooks.
/// </summary>
internal sealed class Win32MessageLoopThread
{
    private readonly object _syncLock = new();
    private Thread? _thread;
    private uint _threadId;

    public bool IsRunning
    {
        get
        {
            lock (_syncLock)
            {
                return _thread != null && _thread.IsAlive;
            }
        }
    }

    public uint ThreadId => Volatile.Read(ref _threadId);

    public bool Start(string threadName, Func<bool> onInstall, Action onCleanup, int initTimeoutMs = 500)
    {
        ArgumentNullException.ThrowIfNull(onInstall);
        ArgumentNullException.ThrowIfNull(onCleanup);

        lock (_syncLock)
        {
            if (_thread != null && _thread.IsAlive)
                return true;

            var initTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            _thread = new Thread(() =>
            {
                try
                {
                    Volatile.Write(ref _threadId, Win32Native.GetCurrentThreadId());

                    bool installed = onInstall();
                    initTcs.TrySetResult(installed);
                    if (!installed)
                        return;

                    while (Win32Native.GetMessage(out var msg, nint.Zero, 0, 0) > 0)
                    {
                        Win32Native.TranslateMessage(ref msg);
                        Win32Native.DispatchMessage(ref msg);
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                    initTcs.TrySetResult(false);
                }
                finally
                {
                    try
                    {
                        onCleanup();
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogSwallowed(ex);
                    }

                    Volatile.Write(ref _threadId, 0u);
                }
            })
            {
                Name = threadName,
                IsBackground = true
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();

            try
            {
                bool ready = initTcs.Task.Wait(TimeSpan.FromMilliseconds(initTimeoutMs));
                return ready && initTcs.Task.Result;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return false;
            }
        }
    }

    public void Stop(int joinTimeoutMs = 200)
    {
        Thread? thread;
        uint threadId;
        lock (_syncLock)
        {
            thread = _thread;
            threadId = Volatile.Read(ref _threadId);
            _thread = null;
            Volatile.Write(ref _threadId, 0u);
        }

        if (threadId != 0)
        {
            Win32Native.PostThreadMessage(threadId, Win32Native.WM_QUIT, 0, 0);
        }

        if (thread != null && thread.IsAlive)
        {
            thread.Join(TimeSpan.FromMilliseconds(joinTimeoutMs));
        }
    }
}
