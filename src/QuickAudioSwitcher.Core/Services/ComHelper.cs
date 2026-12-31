using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Safe COM RCW release and cleanup helpers that swallow expected disposal races
    /// and log unexpected failures via <see cref="DiagnosticLogger"/>.
    /// </summary>
    public static class ComHelper
    {
        public static void SafeRelease<T>(ref T? rcw) where T : class
        {
            var obj = rcw;
            rcw = null;
            if (obj == null) return;
            try
            {
                if (Marshal.IsComObject(obj))
                {
                    Marshal.ReleaseComObject(obj);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        public static void SafeRelease(object? rcw)
        {
            if (rcw == null) return;
            try
            {
                if (Marshal.IsComObject(rcw))
                {
                    Marshal.ReleaseComObject(rcw);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        public static void SafeDispose(IDisposable? disposable)
        {
            if (disposable == null) return;
            try
            {
                disposable.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed during concurrent teardown.
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        public static void SafeCancelAndDispose(CancellationTokenSource? cts)
        {
            if (cts == null) return;
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed during concurrent teardown.
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
            SafeDispose(cts);
        }
    }
}
