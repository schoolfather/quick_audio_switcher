using System;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Services
{
    /// <summary>
    /// A tray utility spends nearly all of its life hidden, so once the user has been away from its windows for a
    /// while it hands back the physical memory it is not using: one blocking garbage collection (compacting, so the
    /// free space is really released) and then the working set is emptied. The pages are not lost — they move to
    /// Windows' standby list and come back within microseconds if the app touches them again — so the next time
    /// the flyout opens it is as fast as before, while Task Manager shows tens of MB instead of ~200.
    /// </summary>
    public sealed class MemoryTrimmer : IDisposable
    {
        [DllImport("psapi.dll")]
        private static extern bool EmptyWorkingSet(nint process);

        private readonly Func<bool> _isBusy;
        private readonly Action _trim;
        private readonly TimeSpan _delay;
        private readonly Timer _timer;
        private bool _disposed;

        /// <summary>How many times memory was actually trimmed (for tests and diagnostics).</summary>
        public int TrimCount { get; private set; }

        /// <param name="isBusy">True while the user is using one of the app's windows; trimming then waits.</param>
        /// <param name="trim">The work itself; defaults to <see cref="TrimProcess"/>.</param>
        /// <param name="delay">How long the app must stay quiet before it trims.</param>
        public MemoryTrimmer(Func<bool> isBusy, Action? trim = null, TimeSpan? delay = null)
        {
            _isBusy = isBusy ?? throw new ArgumentNullException(nameof(isBusy));
            _trim = trim ?? TrimProcess;
            _delay = delay ?? TimeSpan.FromSeconds(60);
            _timer = new Timer(_ => OnTimer(), null, Timeout.Infinite, Timeout.Infinite);
        }

        /// <summary>(Re)starts the countdown. Call after start-up and whenever a window closes.</summary>
        public void TrimSoon()
        {
            if (_disposed) return;
            try { _timer.Change(_delay, Timeout.InfiniteTimeSpan); }
            catch (ObjectDisposedException) { }
        }

        private void OnTimer()
        {
            if (_disposed) return;
            try
            {
                if (_isBusy())
                {
                    TrimSoon(); // in use right now: try again later
                    return;
                }
                _trim();
                TrimCount++;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        /// <summary>Skip EmptyWorkingSet unless the process working set exceeds 120 MiB.</summary>
        public const long EmptyWorkingSetThresholdBytes = 120L * 1024 * 1024;

        /// <summary>Pure threshold check for whether trimming physical pages is worthwhile.</summary>
        public static bool ShouldTrimWorkingSet(long workingSetBytes) =>
            workingSetBytes > EmptyWorkingSetThresholdBytes;

        /// <summary>Compacting collection, then hand the unused physical pages back to Windows when above 120 MiB.</summary>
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
