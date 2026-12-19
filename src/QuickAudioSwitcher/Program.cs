using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && IsVersionVerb(args[0]))
        {
            SingleInstanceBootstrap.AttachParentConsoleIfNeeded();

            var v = typeof(Program).Assembly.GetName().Version;
            string version = v == null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
            Console.WriteLine($"SoundBar Beta v{version}");
            return 0;
        }

        return RunCoreOrWpf(args);
    }

    private static bool IsVersionVerb(string? rawArg)
    {
        if (string.IsNullOrWhiteSpace(rawArg)) return false;
        ReadOnlySpan<char> verb = rawArg.AsSpan().Trim();
        if (verb.StartsWith("--"))
        {
            verb = verb.Slice(2);
        }
        else if (verb.StartsWith("-") || verb.StartsWith("/"))
        {
            verb = verb.Slice(1);
        }

        return verb.Equals("version", StringComparison.OrdinalIgnoreCase) ||
               verb.Equals("v", StringComparison.OrdinalIgnoreCase);
    }

    // Isolated so the zero-Core version fast-path never loads QuickAudioSwitcher.Core.dll.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunCoreOrWpf(string[] args)
    {
        if (args.Length > 0)
        {
            var parser = new CommandLineParser();
            var parsed = parser.Parse(args);
            if (parsed is VersionCommand)
            {
                SingleInstanceBootstrap.AttachParentConsoleIfNeeded();
                Console.WriteLine(parser.GetVersionText());
                return 0;
            }
            if (parsed is HelpCommand help)
            {
                SingleInstanceBootstrap.AttachParentConsoleIfNeeded();
                Console.WriteLine(parser.GetHelpText(help.Topic));
                return 0;
            }
        }

        // Bypass single-instance check for standalone diagnostic/preview modes
        bool bypassSingleInstance = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--smoke-test", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--glass-demo", StringComparison.OrdinalIgnoreCase))
            {
                bypassSingleInstance = true;
                break;
            }
        }

        if (!bypassSingleInstance && !SingleInstanceBootstrap.TryAcquireSingleInstanceMutex())
        {
            // Secondary instance fast-path BEFORE WPF App.Main() so PresentationFramework / WPF-UI / TaskbarIcon never load
            return SingleInstanceBootstrap.ExecuteSecondaryInstanceFastPathHeadless(args);
        }

        try
        {
            return WpfEntryPoint.Run();
        }
        finally
        {
            SingleInstanceBootstrap.ReleaseSingleInstanceMutex();
        }
    }

    private static class WpfEntryPoint
    {
        // Isolated in a separate non-inlined method on a separate type so JIT-compiling Program.Main
        // or RunCoreOrWpf never resolves QuickAudioSwitcher.App (System.Windows.Application) or loads
        // WPF assemblies on headless CLI/secondary-instance invocations.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Run()
        {
            App.Main();
            return Environment.ExitCode;
        }
    }
}

/// <summary>
/// Pure non-WPF bootstrap helpers for single-instance locking, parent console attachment,
/// and secondary-instance CLI/IPC forwarding. Must not reference <c>App</c> or any WPF type.
/// </summary>
internal static class SingleInstanceBootstrap
{
    [DllImport("kernel32.dll")]
    internal static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll")]
    private static extern bool SetStdHandle(int nStdHandle, IntPtr hHandle);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(IntPtr hFile);

    internal const int ATTACH_PARENT_PROCESS = -1;
    private const int STD_OUTPUT_HANDLE = -11;
    private const int STD_ERROR_HANDLE = -12;
    private const uint FILE_TYPE_UNKNOWN = 0x0000;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    private static bool HasValidStdHandle(IntPtr handle) =>
        handle != IntPtr.Zero && handle != INVALID_HANDLE_VALUE && GetFileType(handle) != FILE_TYPE_UNKNOWN;

    /// <summary>
    /// Attaches a WinExe process to its parent console only when stdout or stderr is unattached,
    /// without touching <see cref="Console.IsOutputRedirected"/> beforehand (which returns true for null WinExe handles)
    /// and without clobbering any handle already redirected to a file or pipe.
    /// </summary>
    internal static void AttachParentConsoleIfNeeded()
    {
        IntPtr origOut = GetStdHandle(STD_OUTPUT_HANDLE);
        IntPtr origErr = GetStdHandle(STD_ERROR_HANDLE);
        bool hasOut = HasValidStdHandle(origOut);
        bool hasErr = HasValidStdHandle(origErr);

        if (hasOut && hasErr)
        {
            return;
        }

        if (AttachConsole(ATTACH_PARENT_PROCESS))
        {
            if (hasOut) SetStdHandle(STD_OUTPUT_HANDLE, origOut);
            if (hasErr) SetStdHandle(STD_ERROR_HANDLE, origErr);
        }
    }

    private static Mutex? _singleInstanceMutex;
    private static bool _ownsMutex;

    internal static bool OwnsMutex => _ownsMutex && _singleInstanceMutex != null;

    internal static string GetUserScopedWakeupEventName() =>
        $"Local\\QuickAudioSwitcher_ShowFlyout_{Environment.UserName}";

    internal static bool TryAcquireSingleInstanceMutex()
    {
        if (_ownsMutex && _singleInstanceMutex != null) return true;

        string mutexName = IpcConstants.GetUserScopedMutexName();
        bool isOnlyInstance;
        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(false, mutexName);
            try
            {
                isOnlyInstance = mutex.WaitOne(0, false);
            }
            catch (AbandonedMutexException)
            {
                isOnlyInstance = true;
            }

            if (isOnlyInstance)
            {
                _singleInstanceMutex = mutex;
                _ownsMutex = true;
                return true;
            }

            mutex.Dispose();
            _singleInstanceMutex = null;
            _ownsMutex = false;
            return false;
        }
        catch (Exception ex)
        {
            mutex?.Dispose();
            _singleInstanceMutex = null;
            _ownsMutex = false;
            DiagnosticLogger.Instance.LogError("[Startup] Single-instance mutex check failed", ex);
            return true;
        }
    }

    internal static void ReleaseSingleInstanceMutex()
    {
        var mutex = _singleInstanceMutex;
        bool owned = _ownsMutex;
        _singleInstanceMutex = null;
        _ownsMutex = false;

        if (owned && mutex != null)
        {
            try { mutex.ReleaseMutex(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }
        if (mutex != null)
        {
            try { mutex.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }
    }

    internal static int ExecuteSecondaryInstanceFastPathHeadless(string[] args)
    {
        AttachParentConsoleIfNeeded();
        int exitCode = 0;

        if (args == null || args.Length == 0)
        {
            Console.WriteLine("[Quick Audio Switcher] Already running. Opening the control panel...");
            string wakeupName = GetUserScopedWakeupEventName();
            try
            {
                if (EventWaitHandle.TryOpenExisting(wakeupName, out var handle))
                {
                    handle.Set();
                    handle.Dispose();
                }
                else
                {
                    var client = new NamedPipeIpcClient(IpcConstants.GetUserScopedPipeName());
                    client.SendCommand(new IpcRequest("flyout"), TimeSpan.FromMilliseconds(IpcConstants.FastConnectTimeoutMs));
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
            exitCode = 0;
        }
        else
        {
            var parser = new CommandLineParser();
            var command = parser.Parse(args);

            if (command is InvalidCommand inv)
            {
                Console.Error.WriteLine($"\n[Quick Audio Switcher Error] {inv.ErrorMessage}");
                if (!string.IsNullOrWhiteSpace(inv.Usage))
                {
                    Console.Error.WriteLine(inv.Usage);
                }
                exitCode = 1;
            }
            else if (command is HelpCommand help)
            {
                Console.WriteLine(parser.GetHelpText(help.Topic));
                exitCode = 0;
            }
            else if (command is VersionCommand)
            {
                Console.WriteLine(parser.GetVersionText());
                exitCode = 0;
            }
            else
            {
                var request = command.ToIpcRequest();
                var client = new NamedPipeIpcClient(IpcConstants.GetUserScopedPipeName());
                try
                {
                    var response = client.SendCommand(request, TimeSpan.FromMilliseconds(IpcConstants.DefaultClientTimeoutMs));
                    if (response.Success)
                    {
                        Console.WriteLine($"[Quick Audio Switcher] {response.Message}");
                        exitCode = response.ExitCode;
                    }
                    else
                    {
                        Console.Error.WriteLine($"\n[Quick Audio Switcher Error] {response.Message}");
                        exitCode = response.ExitCode != 0 ? response.ExitCode : 1;
                    }
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"\n[Quick Audio Switcher Error] Failed to connect to running instance: {ex.Message}");
                    exitCode = 1;
                }
            }
        }

        Environment.ExitCode = exitCode;
        return exitCode;
    }
}
