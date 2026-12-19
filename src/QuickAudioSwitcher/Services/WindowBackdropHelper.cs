using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Services
{
    /// <summary>
    /// Applies Hybrid DWM Acrylic backdrop with Win32 rounded region clipping (22px logical corner radius)
    /// for WPF glass overlays, with clean fallback to solid #202A31 when morphing, in Game Mode,
    /// or when Reduce Transparency is active.
    /// </summary>
    public static class WindowBackdropHelper
    {
        private enum AccentState
        {
            ACCENT_DISABLED = 0,
            ACCENT_ENABLE_GRADIENT = 1,
            ACCENT_ENABLE_TRANSPARENTGRADIENT = 2,
            ACCENT_ENABLE_BLURBEHIND = 3,
            ACCENT_ENABLE_ACRYLICBLURBEHIND = 4,
            ACCENT_INVALID_STATE = 5
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy
        {
            public AccentState AccentState;
            public uint AccentFlags;
            public uint GradientColor; // ABGR
            public uint AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowCompositionAttributeData
        {
            public int Attribute;
            public nint Data;
            public int SizeOfData;
        }

        private const int WCA_ACCENT_POLICY = 19;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        [DllImport("user32.dll")]
        private static extern int SetWindowCompositionAttribute(nint hwnd, ref WindowCompositionAttributeData data);

        [DllImport("gdi32.dll")]
        private static extern nint CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(nint hWnd, nint hRgn, bool bRedraw);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(nint hObject);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);

        private sealed class BackdropState
        {
            public nint Hwnd;
            public bool EnableBlur;
            public int X1;
            public int Y1;
            public int X2;
            public int Y2;
            public int Rx;
            public int Ry;
            public uint AbgrTintColor;
        }

        private static readonly ConditionalWeakTable<Window, BackdropState> _lastBackdropState = new();
        private static int _cachedOsReduceTransparency = -1; // -1 unknown, 0 false, 1 true
        private static int _cacheSubscribed;

        private static void EnsureTransparencyCacheSubscribed()
        {
            if (Interlocked.Exchange(ref _cacheSubscribed, 1) != 0)
                return;

            try
            {
                SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
                SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private static void OnSystemPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category is UserPreferenceCategory.General
                or UserPreferenceCategory.Accessibility
                or UserPreferenceCategory.Color
                or UserPreferenceCategory.VisualStyle)
            {
                InvalidateTransparencyCache();
            }
        }

        private static void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName)
                || e.PropertyName is nameof(SystemParameters.HighContrast)
                    or nameof(SystemParameters.ClientAreaAnimation))
            {
                InvalidateTransparencyCache();
            }
        }

        /// <summary>Invalidates the cached OS EnableTransparency setting.</summary>
        public static void InvalidateTransparencyCache()
        {
            Volatile.Write(ref _cachedOsReduceTransparency, -1);
        }

        /// <summary>Returns true when Windows transparency effects are disabled or the user forced Reduce Transparency.</summary>
        public static bool ShouldReduceTransparency(GeneralSettings? general = null)
        {
            if (general != null)
            {
                if (string.Equals(general.ReduceTransparencyOverride, "On", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (string.Equals(general.ReduceTransparencyOverride, "Off", StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            EnsureTransparencyCacheSubscribed();
            int cached = Volatile.Read(ref _cachedOsReduceTransparency);
            if (cached >= 0)
                return cached == 1;

            bool reduce = false;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (key?.GetValue("EnableTransparency") is int val)
                    reduce = val == 0;
            }
            catch { }

            Volatile.Write(ref _cachedOsReduceTransparency, reduce ? 1 : 0);
            return reduce;
        }

        /// <summary>Returns true when Reduce Motion is enabled by OS or user override (80ms fade only).</summary>
        public static bool ShouldReduceMotion(GeneralSettings? general = null)
        {
            if (general != null)
            {
                if (string.Equals(general.ReduceMotionOverride, "On", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (string.Equals(general.ReduceMotionOverride, "Off", StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return !SystemParameters.ClientAreaAnimation;
        }

        /// <summary>
        /// Applies Hybrid DWM Acrylic + rounded clip region when settled, or disables DWM blur cleanly
        /// during fast morphing / Game Mode / Reduce Transparency so WPF renders crisp #202A31 fallback.
        /// Deduplicates redundant calls when HWND, blur state, tint, and pixel rect/radius are unchanged.
        /// </summary>
        public static bool ApplyGlassBackdrop(
            Window window,
            bool enableBlur,
            double cornerRadiusDip = 22.0,
            uint abgrTintColor = 0xCC241D14)
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == nint.Zero) return false;

                bool canBlur = enableBlur && window.ActualWidth > 4 && window.ActualHeight > 4;
                var rectDip = canBlur ? new Rect(0, 0, window.ActualWidth, window.ActualHeight) : Rect.Empty;
                return ApplyGlassBackdropInternal(window, hwnd, canBlur, rectDip, cornerRadiusDip, abgrTintColor);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return false;
            }
        }

        /// <summary>
        /// Applies Hybrid DWM Acrylic clipped to a specific sub-rectangle inside a larger transparent host window
        /// (used by DynamicIslandWindow where the 392px Glass Card sits centered inside a 620px transparent host).
        /// Deduplicates redundant calls when HWND, blur state, tint, and pixel rect/radius are unchanged.
        /// </summary>
        public static bool ApplyGlassBackdropForRect(
            Window window,
            Rect rectDip,
            bool enableBlur,
            double cornerRadiusDip = 22.0,
            uint abgrTintColor = 0xAA241D14)
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == nint.Zero) return false;

                bool canBlur = enableBlur && rectDip.Width > 8 && rectDip.Height > 8;
                return ApplyGlassBackdropInternal(window, hwnd, canBlur, rectDip, cornerRadiusDip, abgrTintColor);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return false;
            }
        }

        private static bool ApplyGlassBackdropInternal(
            Window window,
            nint hwnd,
            bool canBlur,
            Rect rectDip,
            double cornerRadiusDip,
            uint abgrTintColor)
        {
            int x1 = 0, y1 = 0, x2 = 0, y2 = 0, rx = 0, ry = 0;
            if (canBlur)
            {
                var dpi = VisualTreeHelper.GetDpi(window);
                x1 = Math.Max(0, (int)Math.Round(rectDip.X * dpi.DpiScaleX));
                y1 = Math.Max(0, (int)Math.Round(rectDip.Y * dpi.DpiScaleY));
                x2 = Math.Max(x1 + 2, (int)Math.Round((rectDip.X + rectDip.Width) * dpi.DpiScaleX));
                y2 = Math.Max(y1 + 2, (int)Math.Round((rectDip.Y + rectDip.Height) * dpi.DpiScaleY));
                rx = Math.Max(2, (int)Math.Round(cornerRadiusDip * 2.0 * dpi.DpiScaleX));
                ry = Math.Max(2, (int)Math.Round(cornerRadiusDip * 2.0 * dpi.DpiScaleY));
            }

            uint effectiveTint = canBlur ? abgrTintColor : 0u;
            bool hasPrev = _lastBackdropState.TryGetValue(window, out var prev);
            bool accentChanged = !hasPrev
                || prev!.Hwnd != hwnd
                || prev.EnableBlur != canBlur
                || prev.AbgrTintColor != effectiveTint;
            bool regionChanged = !hasPrev
                || prev!.Hwnd != hwnd
                || prev.EnableBlur != canBlur
                || prev.X1 != x1
                || prev.Y1 != y1
                || prev.X2 != x2
                || prev.Y2 != y2
                || prev.Rx != rx
                || prev.Ry != ry;

            if (!accentChanged && !regionChanged)
                return canBlur;

            if (accentChanged)
            {
                var accent = new AccentPolicy
                {
                    AccentState = canBlur ? AccentState.ACCENT_ENABLE_ACRYLICBLURBEHIND : AccentState.ACCENT_DISABLED,
                    AccentFlags = canBlur ? 2u : 0u,
                    GradientColor = effectiveTint
                };

                int size = Marshal.SizeOf<AccentPolicy>();
                nint ptr = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(accent, ptr, false);
                    var data = new WindowCompositionAttributeData
                    {
                        Attribute = WCA_ACCENT_POLICY,
                        Data = ptr,
                        SizeOfData = size
                    };
                    SetWindowCompositionAttribute(hwnd, ref data);
                }
                finally
                {
                    Marshal.FreeHGlobal(ptr);
                }
            }

            if (regionChanged)
            {
                if (canBlur)
                {
                    nint rgn = CreateRoundRectRgn(x1, y1, x2 + 1, y2 + 1, rx, ry);
                    if (rgn != nint.Zero && SetWindowRgn(hwnd, rgn, true) == 0)
                    {
                        DeleteObject(rgn);
                    }
                }
                else
                {
                    // Clear region so WPF AllowsTransparency handles morphing frames cleanly
                    SetWindowRgn(hwnd, nint.Zero, true);
                }
            }

            if (prev == null)
            {
                prev = new BackdropState();
                _lastBackdropState.Add(window, prev);
            }
            prev.Hwnd = hwnd;
            prev.EnableBlur = canBlur;
            prev.X1 = x1;
            prev.Y1 = y1;
            prev.X2 = x2;
            prev.Y2 = y2;
            prev.Rx = rx;
            prev.Ry = ry;
            prev.AbgrTintColor = effectiveTint;

            return canBlur;
        }

        /// <summary>
        /// Returns the macOS 26 Tahoe Liquid Glass ABGR Acrylic tint matching Light/Dark and Clear/Tinted material.
        /// Lower-alpha Clear tints prevent double-darkening when layered beneath WPF translucent glass surfaces.
        /// </summary>
        public static uint GetLiquidGlassAcrylicTint(bool isDark, bool isTinted = false)
        {
            // ABGR format: 0xAABBGGRR
            if (isDark)
            {
                return isTinted ? 0x961A1612u : 0x52181410u;
            }

            return isTinted ? 0x9CFAF8F5u : 0x58FAF8F5u;
        }

        /// <summary>Returns the macOS ABGR Acrylic tint matching the current Light/Dark theme (Clear Liquid Glass).</summary>
        public static uint GetMacAcrylicTint(bool isDark)
        {
            return GetLiquidGlassAcrylicTint(isDark, isTinted: false);
        }

        /// <summary>Applies native Win11 rounded corners to standard non-layered windows such as SettingsWindow.</summary>
        public static void ApplyStandardRoundedCorners(Window window)
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == nint.Zero) return;
                int pref = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
            }
            catch { }
        }
    }
}
