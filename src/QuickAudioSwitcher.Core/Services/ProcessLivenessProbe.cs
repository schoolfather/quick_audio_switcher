using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using QuickAudioSwitcher.Core.Interop;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Cached kernel-safe process liveness and metadata resolver used to prune zombie audio sessions
    /// without hanging on protected/elevated processes.
    /// </summary>
    public static class ProcessLivenessProbe
    {
        private static readonly ConcurrentDictionary<int, (string ProcName, string DispName, string? IconPath)> _processInfoCache = new();
        private static readonly ConcurrentDictionary<int, (bool IsAlive, long CheckedAtTickMs)> _processLivenessCache = new();
        private const long ProcessLivenessCacheTtlMs = 2000;
        private const int ERROR_ACCESS_DENIED = 5;
        private const int ERROR_INVALID_PARAMETER = 87;

        /// <summary>
        /// Returns true when a non-system audio session belongs to a process that has already exited (zombie session).
        /// Accepts an optional probe for deterministic unit testing.
        /// </summary>
        public static bool IsZombieSession(int pid, bool isSystemSounds, Func<int, bool>? isAliveProbe = null)
        {
            if (isSystemSounds || pid <= 0) return false;
            return !(isAliveProbe ?? IsProcessAlive)(pid);
        }

        /// <summary>
        /// Clears the short-lived PID liveness cache (used by tests and diagnostics).
        /// </summary>
        public static void ClearProcessLivenessCache() => _processLivenessCache.Clear();

        public static void InvalidateProcessInfo(int pid) => _processInfoCache.TryRemove(pid, out _);

        /// <summary>
        /// Checks whether a process with the given PID is still running, using a short-lived cache
        /// (2 s TTL) and disposing all <see cref="Process"/> / kernel handles cleanly.
        /// Access-denied (elevated/protected) processes are conservatively treated as alive.
        /// </summary>
        public static bool IsProcessAlive(int pid)
        {
            if (pid <= 0) return false;

            long now = Environment.TickCount64;
            if (_processLivenessCache.TryGetValue(pid, out var cached) &&
                now - cached.CheckedAtTickMs < ProcessLivenessCacheTtlMs)
            {
                return cached.IsAlive;
            }

            bool alive = ProbeProcessAlive(pid);

            if (_processLivenessCache.Count > 512)
            {
                _processLivenessCache.Clear();
            }
            _processLivenessCache[pid] = (alive, now);
            return alive;
        }

        private static bool ProbeProcessAlive(int pid)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                try
                {
                    return !proc.HasExited;
                }
                catch (Win32Exception)
                {
                    // Protected/elevated process: Process.HasExited requires higher access; fall back to limited query.
                    return ProbeProcessAliveViaKernel(pid);
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return true;
            }
        }

        private static bool ProbeProcessAliveViaKernel(int pid)
        {
            nint hProcess = Win32Native.OpenProcess(Win32Native.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
            if (hProcess != nint.Zero)
            {
                Win32Native.CloseHandle(hProcess);
                return true;
            }

            int err = Marshal.GetLastWin32Error();
            if (err == ERROR_INVALID_PARAMETER)
            {
                return false;
            }
            // ERROR_ACCESS_DENIED or other transient kernel error: never falsely prune a live protected process.
            return err == ERROR_ACCESS_DENIED || true;
        }

        public static (string ProcName, string DispName, string? IconPath) ResolveProcessInfo(int pid)
        {
            if (pid <= 0) return ($"process_{pid}", $"process_{pid}", null);

            if (_processInfoCache.TryGetValue(pid, out var cached))
            {
                return cached;
            }

            string procName = $"process_{pid}";
            string dispName = procName;
            string? iconPath = null;

            try
            {
                // Query image path using PROCESS_QUERY_LIMITED_INFORMATION: safe on protected/elevated processes.
                nint hProcess = Win32Native.OpenProcess(Win32Native.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
                if (hProcess != nint.Zero)
                {
                    try
                    {
                        var sb = new StringBuilder(1024);
                        uint size = (uint)sb.Capacity;
                        if (Win32Native.QueryFullProcessImageName(hProcess, 0, sb, ref size))
                        {
                            iconPath = sb.ToString();
                        }
                    }
                    finally
                    {
                        Win32Native.CloseHandle(hProcess);
                    }
                }

                if (!string.IsNullOrEmpty(iconPath))
                {
                    procName = Path.GetFileNameWithoutExtension(iconPath).ToLowerInvariant();
                    dispName = Path.GetFileNameWithoutExtension(iconPath);

                    if (File.Exists(iconPath))
                    {
                        try
                        {
                            var fvi = FileVersionInfo.GetVersionInfo(iconPath);
                            if (!string.IsNullOrWhiteSpace(fvi.FileDescription))
                            {
                                dispName = fvi.FileDescription;
                            }
                        }
                        catch (Exception ex)
                        {
                            DiagnosticLogger.Instance.LogSwallowed(ex);
                        }
                    }
                }
                else
                {
                    using var proc = Process.GetProcessById(pid);
                    procName = proc.ProcessName.ToLowerInvariant();
                    dispName = proc.ProcessName;
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            if (_processInfoCache.Count > 256)
            {
                _processInfoCache.Clear();
            }

            var result = (procName, dispName, iconPath);
            _processInfoCache[pid] = result;
            return result;
        }

        public static string? ResolveProcessName(int pid)
        {
            if (pid <= 0) return null;
            return ResolveProcessInfo(pid).ProcName;
        }
    }
}
