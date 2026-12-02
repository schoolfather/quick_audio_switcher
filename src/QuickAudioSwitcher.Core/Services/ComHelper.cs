using System;
using System.Runtime.InteropServices;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Safe COM RCW release helper that nulls the reference and swallows release races.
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
    }
}
