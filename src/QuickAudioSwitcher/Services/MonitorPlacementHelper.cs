using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Services
{
    public enum TaskbarEdge
    {
        Bottom = 0,
        Top = 1,
        Left = 2,
        Right = 3
    }

    public readonly record struct PhysicalRect(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Math.Max(0, Right - Left);
        public int Height => Math.Max(0, Bottom - Top);
    }

    public readonly record struct MonitorDetails(
        nint Handle,
        PhysicalRect Bounds,
        PhysicalRect WorkArea,
        uint DpiX,
        uint DpiY,
        bool IsPrimary)
    {
        public double ScaleX => DpiX > 0 ? DpiX / 96.0 : 1.0;
        public double ScaleY => DpiY > 0 ? DpiY / 96.0 : 1.0;
    }

    public readonly record struct TaskbarInfo(TaskbarEdge Edge, PhysicalRect Rect, bool IsAutoHide);

    /// <summary>
    /// Physical-pixel Win32 monitor, DPI, and taskbar placement helper for mixed-DPI multi-monitor setups.
    /// Avoids WPF's primary-monitor-only <c>SystemParameters.WorkArea</c> / <c>PrimaryScreenWidth</c>.
    /// </summary>
    public static class MonitorPlacementHelper
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct APPBARDATA
        {
            public int cbSize;
            public nint hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public RECT rc;
            public nint lParam;
        }

        private delegate bool EnumWindowsProc(nint hWnd, nint lParam);

        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
        [DllImport("user32.dll")] private static extern nint MonitorFromPoint(POINT pt, uint dwFlags);
        [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFO lpmi);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint hMonitor, int dpiType, out uint dpiX, out uint dpiY);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string? lpClassName, string? lpWindowName);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hWnd, char[] lpClassName, int nMaxCount);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);
        [DllImport("shell32.dll")] private static extern nuint SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

        private const uint MONITOR_DEFAULTTOPRIMARY = 1;
        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const uint MONITORINFOF_PRIMARY = 1;
        private const int MDT_EFFECTIVE_DPI = 0;

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        private const uint ABM_GETSTATE = 0x00000004;
        private const uint ABS_AUTOHIDE = 0x00000001;

        public static bool TryGetCursorPos(out int x, out int y)
        {
            if (GetCursorPos(out POINT pt))
            {
                x = pt.X;
                y = pt.Y;
                return true;
            }
            x = 0;
            y = 0;
            return false;
        }

        public static nint GetPrimaryMonitor() =>
            MonitorFromPoint(new POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTOPRIMARY);

        public static nint GetMonitorFromCursor()
        {
            try
            {
                if (GetCursorPos(out POINT pt))
                {
                    nint hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
                    if (hMon != 0) return hMon;
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
            return GetPrimaryMonitor();
        }

        public static nint GetMonitorFromWindow(nint hwnd)
        {
            try
            {
                if (hwnd != 0)
                {
                    nint hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                    if (hMon != 0) return hMon;
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
            return GetPrimaryMonitor();
        }

        public static (uint DpiX, uint DpiY) GetDpiForMonitor(nint hMonitor)
        {
            try
            {
                if (hMonitor == 0) hMonitor = GetPrimaryMonitor();
                if (hMonitor != 0 && GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out uint dx, out uint dy) == 0 && dx > 0 && dy > 0)
                {
                    return (dx, dy);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
            return (96u, 96u);
        }

        public static MonitorDetails GetMonitorInfo(nint hMonitor)
        {
            try
            {
                if (hMonitor == 0) hMonitor = GetPrimaryMonitor();
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (hMonitor != 0 && GetMonitorInfo(hMonitor, ref mi))
                {
                    var (dx, dy) = GetDpiForMonitor(hMonitor);
                    return new MonitorDetails(
                        hMonitor,
                        new PhysicalRect(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom),
                        new PhysicalRect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom),
                        dx,
                        dy,
                        (mi.dwFlags & MONITORINFOF_PRIMARY) != 0);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            var fallback = new PhysicalRect(0, 0, 1920, 1080);
            return new MonitorDetails(0, fallback, new PhysicalRect(0, 0, 1920, 1040), 96u, 96u, true);
        }

        /// <summary>
        /// Resolves the taskbar edge, physical rectangle, and auto-hide state for the specified monitor,
        /// supporting both primary (<c>Shell_TrayWnd</c>) and secondary (<c>Shell_SecondaryTrayWnd</c>) taskbars.
        /// </summary>
        public static TaskbarInfo GetTaskbarEdge(nint hMonitor)
        {
            var mon = GetMonitorInfo(hMonitor);
            bool autoHide = false;

            try
            {
                var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
                nuint state = SHAppBarMessage(ABM_GETSTATE, ref abd);
                autoHide = ((uint)state & ABS_AUTOHIDE) != 0;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            // Locate the taskbar HWND belonging to this monitor
            nint trayHwnd = 0;
            try
            {
                if (mon.IsPrimary)
                {
                    trayHwnd = FindWindow("Shell_TrayWnd", null);
                }
                else
                {
                    var secondaryTrays = new List<nint>();
                    char[] buf = new char[64];
                    EnumWindows((hwnd, _) =>
                    {
                        int len = GetClassName(hwnd, buf, buf.Length);
                        if (len > 0 && new string(buf, 0, len) == "Shell_SecondaryTrayWnd")
                        {
                            secondaryTrays.Add(hwnd);
                        }
                        return true;
                    }, 0);

                    foreach (var hwnd in secondaryTrays)
                    {
                        if (MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) == mon.Handle)
                        {
                            trayHwnd = hwnd;
                            break;
                        }
                    }
                }

                if (trayHwnd != 0 && GetWindowRect(trayHwnd, out RECT tr))
                {
                    var rect = new PhysicalRect(tr.Left, tr.Top, tr.Right, tr.Bottom);
                    var edge = InferEdgeFromRect(rect, mon.Bounds);
                    return new TaskbarInfo(edge, rect, autoHide);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            // Fallback: infer from Bounds vs WorkArea difference
            var b = mon.Bounds;
            var w = mon.WorkArea;
            if (w.Top > b.Top) return new TaskbarInfo(TaskbarEdge.Top, new PhysicalRect(b.Left, b.Top, b.Right, w.Top), autoHide);
            if (w.Left > b.Left) return new TaskbarInfo(TaskbarEdge.Left, new PhysicalRect(b.Left, b.Top, w.Left, b.Bottom), autoHide);
            if (w.Right < b.Right) return new TaskbarInfo(TaskbarEdge.Right, new PhysicalRect(w.Right, b.Top, b.Right, b.Bottom), autoHide);
            return new TaskbarInfo(TaskbarEdge.Bottom, new PhysicalRect(b.Left, w.Bottom, b.Right, b.Bottom), autoHide);
        }

        private static TaskbarEdge InferEdgeFromRect(PhysicalRect tray, PhysicalRect bounds)
        {
            if (tray.Width >= tray.Height)
            {
                int distTop = Math.Abs(tray.Top - bounds.Top);
                int distBottom = Math.Abs(bounds.Bottom - tray.Bottom);
                return distTop < distBottom ? TaskbarEdge.Top : TaskbarEdge.Bottom;
            }
            else
            {
                int distLeft = Math.Abs(tray.Left - bounds.Left);
                int distRight = Math.Abs(bounds.Right - tray.Right);
                return distLeft < distRight ? TaskbarEdge.Left : TaskbarEdge.Right;
            }
        }

        public static bool PlaceWindowPhysical(nint hwnd, int x, int y, int width = 0, int height = 0, bool keepSize = true, bool noActivate = true)
        {
            if (hwnd == 0) return false;
            try
            {
                uint flags = SWP_NOZORDER;
                if (keepSize || width <= 0 || height <= 0) flags |= SWP_NOSIZE;
                if (noActivate) flags |= SWP_NOACTIVATE;
                return SetWindowPos(hwnd, 0, x, y, width, height, flags);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return false;
            }
        }

        public static bool PlaceWindowTopCenter(
            nint hwnd,
            nint hMonitor,
            double widthDip,
            double topOffsetDip,
            double horizontalOffsetRatio = 0.0,
            bool keepSize = true,
            bool noActivate = true)
        {
            var mon = GetMonitorInfo(hMonitor);
            int winW = Math.Max(1, (int)Math.Round(widthDip * mon.ScaleX));
            int topOff = (int)Math.Round(topOffsetDip * mon.ScaleY);
            int centerX = mon.WorkArea.Left + (mon.WorkArea.Width - winW) / 2;
            int shiftPx = (int)Math.Round(horizontalOffsetRatio * mon.WorkArea.Width);
            int minX = mon.WorkArea.Left;
            int maxX = Math.Max(minX, mon.WorkArea.Right - winW);
            int x = Math.Clamp(centerX + shiftPx, minX, maxX);
            int y = mon.WorkArea.Top + topOff;
            return PlaceWindowPhysical(hwnd, x, y, winW, 0, keepSize: keepSize, noActivate: noActivate);
        }

        public static bool PlaceWindowBottomRight(
            nint hwnd,
            nint hMonitor,
            double widthDip,
            double heightDip,
            double marginDip = 12.0,
            bool keepSize = true,
            bool noActivate = true)
        {
            var mon = GetMonitorInfo(hMonitor);
            int winW = Math.Max(1, (int)Math.Round(widthDip * mon.ScaleX));
            int winH = Math.Max(1, (int)Math.Round(heightDip * mon.ScaleY));
            int marginX = (int)Math.Round(marginDip * mon.ScaleX);
            int marginY = (int)Math.Round(marginDip * mon.ScaleY);

            var tb = GetTaskbarEdge(mon.Handle);
            int x = tb.Edge == TaskbarEdge.Left
                ? mon.WorkArea.Left + marginX
                : mon.WorkArea.Right - winW - marginX;
            int y = tb.Edge == TaskbarEdge.Top
                ? mon.WorkArea.Top + marginY
                : mon.WorkArea.Bottom - winH - marginY;

            x = Math.Clamp(x, mon.WorkArea.Left, Math.Max(mon.WorkArea.Left, mon.WorkArea.Right - winW));
            y = Math.Clamp(y, mon.WorkArea.Top, Math.Max(mon.WorkArea.Top, mon.WorkArea.Bottom - winH));
            return PlaceWindowPhysical(hwnd, x, y, winW, winH, keepSize: keepSize, noActivate: noActivate);
        }

        public static bool PlaceWindowCenteredOnCursor(
            nint hwnd,
            nint hMonitor,
            int cursorX,
            int cursorY,
            double widthDip,
            double heightDip,
            bool keepSize = true,
            bool noActivate = false)
        {
            var mon = GetMonitorInfo(hMonitor);
            int winW = Math.Max(1, (int)Math.Round(widthDip * mon.ScaleX));
            int winH = Math.Max(1, (int)Math.Round(heightDip * mon.ScaleY));
            int x = Math.Clamp(cursorX - winW / 2, mon.WorkArea.Left, Math.Max(mon.WorkArea.Left, mon.WorkArea.Right - winW));
            int y = Math.Clamp(cursorY - winH / 2, mon.WorkArea.Top, Math.Max(mon.WorkArea.Top, mon.WorkArea.Bottom - winH));
            return PlaceWindowPhysical(hwnd, x, y, winW, winH, keepSize: keepSize, noActivate: noActivate);
        }
    }
}
