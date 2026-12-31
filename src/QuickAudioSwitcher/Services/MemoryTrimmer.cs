using System;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Services
{
    /// <summary>
    /// Aggressive idle-footprint trimmer for a lightweight tray utility:
    /// - Engages Windows EcoQoS Efficiency Mode (ProcessPowerThrottling) when hidden with no active DSP loops.
    /// - Releases unused physical pages above 32 MiB after 20s quiet so Task Manager stays in the ~20-35 MB range.
    /// </summary>
    public sealed class MemoryTrimmer : IDisposable
    {
        private const int ProcessPowerThrottling = 4;
        private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
        private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_POWER_THROTTLING_STATE
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [DllImport("psapi.dll")]
        private static extern bool EmptyWorkingSet(nint process);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessInformation(
            nint hProcess,
            int processInformationClass,
            ref PROCESS_POWER_THROTTLING_STATE processInformation,
            int processInformationSize);

        private readonly Func<bool> _isBusy;
        private readonly Action _trim;
        private readonly TimeSpan _delay;
        private readonly Timer _timer;
        private bool _disposed;

        /// <summary>How many times memory was actually trimmed (for tests and diagnostics).</summary>
        public int TrimCount { get; private set; }

        /// <summary>Skip EmptyWorkingSet unless the process working set exceeds 32 MiB.</summary>
        public const long EmptyWorkingSetThresholdBytes = 32L * 1024 * 1024;

        public static bool IsEfficiencyModeEnabled { get; private set; }

        public MemoryTrimmer(Func<bool> isBusy, Action? trim = null, TimeSpan? delay = null)
        {
            _isBusy = isBusy ?? throw new ArgumentNullException(nameof(isBusy));
            _trim = trim ?? TrimProcess;
            _delay = delay ?? TimeSpan.FromSeconds(20);
            _timer = new Timer(_ => OnTimer(), null, Timeout.Infinite, Timeout.Infinite);
        }

        /// <summary>(Re)starts the countdown. Call after start-up and whenever a window closes.</summary>
        public void TrimSoon()
        {
            if (_disposed) return;
            try { _timer.Change(_delay, Timeout.InfiniteTimeSpan); }
            catch (ObjectDisposedException) { }
        }

        public static bool SetProcessEfficiencyMode(bool enable)
        {
            try
            {
                using var self = Process.GetCurrentProcess();
                var state = new PROCESS_POWER_THROTTLING_STATE
                {
                    Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                    ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                    StateMask = enable ? PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0
                };
                bool ok = SetProcessInformation(
                    self.Handle,
                    ProcessPowerThrottling,
                    ref state,
                    Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
                if (ok) IsEfficiencyModeEnabled = enable;
                return ok;
            }
            catch
            {
                return false;
            }
        }

        private void OnTimer()
        {
            if (_disposed) return;
            try
            {
                if (_isBusy())
                {
                    SetProcessEfficiencyMode(false);
                    TrimSoon();
                    return;
                }
                SetProcessEfficiencyMode(true);
                _trim();
                TrimCount++;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        public static bool ShouldTrimWorkingSet(long workingSetBytes) =>
            workingSetBytes > EmptyWorkingSetThresholdBytes;

        public static void TrimProcess()
        {
            using var self = Process.GetCurrentProcess();
            if (!ShouldTrimWorkingSet(self.WorkingSet64))
                return;

            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            self.Refresh();
            if (ShouldTrimWorkingSet(self.WorkingSet64))
            {
                EmptyWorkingSet(self.Handle);
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _timer.Dispose();
        }
    }
}
