using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using QuickAudioSwitcher.Core.Interop;

namespace QuickAudioSwitcher.Services
{
    /// <summary>
    /// Coordinates dynamic application theme switching (Dark, Light, System) in real-time,
    /// updating dynamic brush resources and Win32 DWM window attributes (Immersive Dark Mode).
    /// </summary>
    public static class ThemeManager
    {
        public static string CurrentTheme { get; private set; } = "System";
        public static bool IsDarkTheme { get; private set; } = true;
        public static string CurrentLiquidGlassStyle { get; private set; } = "Clear";
        public static bool IsTintedLiquidGlass => string.Equals(CurrentLiquidGlassStyle, "Tinted", StringComparison.OrdinalIgnoreCase);

        public static event EventHandler<bool>? ThemeChanged;

        public static void ApplyLiquidGlassStyle(string? style, Window? targetWindow = null)
        {
            CurrentLiquidGlassStyle = string.Equals(style, "Tinted", StringComparison.OrdinalIgnoreCase)
                ? "Tinted"
                : "Clear";

            bool isDark = IsDarkTheme;
            bool reduceTransparency = WindowBackdropHelper.ShouldReduceTransparency();
            bool isTinted = IsTintedLiquidGlass;

            var resources = Application.Current?.Resources;
            if (resources != null)
            {
                ApplyBrushes(resources, isDark, reduceTransparency, isTinted);
            }
            else if (targetWindow != null)
            {
                ApplyBrushes(targetWindow.Resources, isDark, reduceTransparency, isTinted);
            }

            if (targetWindow != null)
            {
                ApplyWindowDwm(targetWindow, isDark);
            }
            else if (Application.Current != null)
            {
                foreach (Window window in Application.Current.Windows)
                {
                    ApplyWindowDwm(window, isDark);
                }
            }

            ThemeChanged?.Invoke(null, isDark);
        }

        public static void ApplyTheme(string theme, Window? targetWindow = null)
        {
            CurrentTheme = string.IsNullOrWhiteSpace(theme) ? "System" : theme;
            bool isDark = ResolveIsDark(CurrentTheme);
            IsDarkTheme = isDark;

            // 1. Update WPF Application Resources: WPF-UI Fluent brushes + legacy Theme* brushes
            var resources = Application.Current?.Resources;
            if (resources != null)
            {
                try
                {
                    // ApplicationThemeManager only inspects top-level merged dictionaries; ours is nested
                    // (App.xaml -> Themes/AppResources.xaml -> ThemesDictionary), so switch it directly too.
                    var wpfUiTheme = isDark ? Wpf.Ui.Appearance.ApplicationTheme.Dark : Wpf.Ui.Appearance.ApplicationTheme.Light;
                    foreach (var dict in FindThemesDictionaries(resources))
                    {
                        dict.Theme = wpfUiTheme;
                    }
                    Wpf.Ui.Appearance.ApplicationThemeManager.Apply(
                        isDark ? Wpf.Ui.Appearance.ApplicationTheme.Dark : Wpf.Ui.Appearance.ApplicationTheme.Light,
                        Wpf.Ui.Controls.WindowBackdropType.None,
                        updateAccent: true);
                }
                catch (Exception ex)
                {
                    QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogError("[ThemeManager] WPF-UI theme apply failed", ex);
                }
                ApplyBrushes(resources, isDark);
            }

            // 2. Update DWM Window frame / titlebar
            if (targetWindow != null)
            {
                ApplyWindowDwm(targetWindow, isDark);
            }
            else if (Application.Current != null)
            {
                foreach (Window window in Application.Current.Windows)
                {
                    ApplyWindowDwm(window, isDark);
                }
            }

            ThemeChanged?.Invoke(null, isDark);
        }

        private static System.Collections.Generic.IEnumerable<Wpf.Ui.Markup.ThemesDictionary> FindThemesDictionaries(ResourceDictionary root)
        {
            foreach (var child in root.MergedDictionaries)
            {
                if (child is Wpf.Ui.Markup.ThemesDictionary themes)
                {
                    yield return themes;
                }
                foreach (var nested in FindThemesDictionaries(child))
                {
                    yield return nested;
                }
            }
        }

        public static bool ResolveIsDark(string theme)
        {
            if (string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(theme, "Light", StringComparison.OrdinalIgnoreCase))
                return false;

            // Query Windows Personalize registry for AppsUseLightTheme
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                var value = key?.GetValue("AppsUseLightTheme");
                if (value is int intVal)
                {
                    return intVal == 0; // 0 = Dark, 1 = Light
                }
            }
            catch (System.Exception swallowedEx1) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx1); }

            return true; // Default dark
        }

        public static void ApplyWindowDwm(Window window, bool isDark)
        {
            try
            {
                nint hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;

                int darkMode = isDark ? 1 : 0;
                Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

                if (Environment.OSVersion.Version.Build < 22000)
                {
                    window.Background = new SolidColorBrush(isDark ? Color.FromRgb(0x16, 0x16, 0x16) : Color.FromRgb(0xF3, 0xF3, 0xF3));
                }
            }
            catch (System.Exception swallowedEx2) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx2); }
        }

        public static void ApplyBrushes(ResourceDictionary res, bool isDark)
        {
            ApplyBrushes(res, isDark, WindowBackdropHelper.ShouldReduceTransparency(), IsTintedLiquidGlass);
        }

        public static void ApplyBrushes(ResourceDictionary res, bool isDark, bool reduceTransparency)
        {
            ApplyBrushes(res, isDark, reduceTransparency, IsTintedLiquidGlass);
        }

        public static void ApplyBrushes(ResourceDictionary res, bool isDark, bool reduceTransparency, bool isTinted)
        {
            // macOS 26 Tahoe Liquid Glass Brushes (all frozen; Clear vs Tinted + Reduce Transparency fallback)
            if (reduceTransparency)
            {
                res["LiquidShellBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x16, 0x1A, 0x24) : Color.FromRgb(0xF5, 0xF7, 0xFC));
                res["LiquidFloatingSidebarBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x1E, 0x22, 0x2E) : Color.FromRgb(0xEB, 0xEE, 0xF5));
                res["LiquidCardBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x22, 0x26, 0x33) : Color.FromRgb(0xFF, 0xFF, 0xFF));
                res["LiquidCardHoverBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x2B, 0x30, 0x40) : Color.FromRgb(0xF2, 0xF5, 0xFA));
                res["LiquidPillBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x26, 0x2B, 0x38) : Color.FromRgb(0xE6, 0xEA, 0xF2));
                res["LiquidPillActiveBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x36, 0x3D, 0x4F) : Color.FromRgb(0xFF, 0xFF, 0xFF));
            }
            else
            {
                res["LiquidShellBrush"] = CreateFrozenBrush(isDark
                    ? (isTinted ? Color.FromArgb(0xAD, 0x12, 0x16, 0x20) : Color.FromArgb(0x6B, 0x12, 0x16, 0x20))
                    : (isTinted ? Color.FromArgb(0xC2, 0xF8, 0xFA, 0xFF) : Color.FromArgb(0x75, 0xFF, 0xFF, 0xFF)));
                res["LiquidFloatingSidebarBrush"] = CreateFrozenBrush(isDark
                    ? (isTinted ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF))
                    : (isTinted ? Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x7A, 0xFF, 0xFF, 0xFF)));
                res["LiquidCardBrush"] = CreateFrozenBrush(isDark
                    ? (isTinted ? Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF))
                    : (isTinted ? Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x85, 0xFF, 0xFF, 0xFF)));
                res["LiquidCardHoverBrush"] = CreateFrozenBrush(isDark
                    ? (isTinted ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF))
                    : (isTinted ? Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF)));
                res["LiquidPillBrush"] = CreateFrozenBrush(isDark
                    ? (isTinted ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF))
                    : (isTinted ? Color.FromArgb(0xA6, 0xE6, 0xEB, 0xF4) : Color.FromArgb(0x8A, 0xDF, 0xE6, 0xF0)));
                res["LiquidPillActiveBrush"] = CreateFrozenBrush(isDark
                    ? (isTinted ? Color.FromArgb(0x3D, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF))
                    : (isTinted ? Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xD6, 0xFF, 0xFF, 0xFF)));
            }

            // Directional Specular Fresnel Rims, Top-Edge Sheen & Accent Gradient (always frozen LinearGradientBrushes)
            res["LiquidRimBrush"] = isDark
                ? CreateFrozenGradient(
                    new Point(0, 0), new Point(1, 1),
                    (Color.FromArgb(0x85, 0xFF, 0xFF, 0xFF), 0.0),
                    (Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF), 0.35),
                    (Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF), 0.68),
                    (Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF), 1.0))
                : CreateFrozenGradient(
                    new Point(0, 0), new Point(1, 1),
                    (Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF), 0.0),
                    (Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF), 0.35),
                    (Color.FromArgb(0x1F, 0x00, 0x00, 0x00), 0.68),
                    (Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF), 1.0));

            res["LiquidCardRimBrush"] = isDark
                ? CreateFrozenGradient(
                    new Point(0, 0), new Point(1, 1),
                    (Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF), 0.0),
                    (Color.FromArgb(0x17, 0xFF, 0xFF, 0xFF), 0.4),
                    (Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF), 0.72),
                    (Color.FromArgb(0x2B, 0xFF, 0xFF, 0xFF), 1.0))
                : CreateFrozenGradient(
                    new Point(0, 0), new Point(1, 1),
                    (Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF), 0.0),
                    (Color.FromArgb(0x26, 0x0F, 0x17, 0x2A), 0.4),
                    (Color.FromArgb(0x2E, 0x0F, 0x17, 0x2A), 0.72),
                    (Color.FromArgb(0x24, 0x0F, 0x17, 0x2A), 1.0));

            res["LiquidSheenBrush"] = CreateFrozenGradient(
                new Point(0, 0), new Point(0, 1),
                (reduceTransparency
                    ? (isDark ? Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF))
                    : (isDark ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)), 0.0),
                (Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.38));

            res["LiquidAccentGradientBrush"] = isDark
                ? CreateFrozenGradient(
                    new Point(0, 0), new Point(1, 1),
                    (Color.FromRgb(0x0A, 0x84, 0xFF), 0.0),
                    (Color.FromRgb(0x38, 0xBD, 0xF8), 1.0))
                : CreateFrozenGradient(
                    new Point(0, 0), new Point(1, 1),
                    (Color.FromRgb(0x00, 0x7A, 0xFF), 0.0),
                    (Color.FromRgb(0x32, 0xAD, 0xE6), 1.0));

            // Single crisp slider lens thumb border (no thick double concentric ring in Light Mode)
            res["LiquidThumbBorderBrush"] = CreateFrozenBrush(isDark
                ? Color.FromArgb(0x38, 0x00, 0x00, 0x00)
                : Color.FromArgb(0x24, 0x0F, 0x17, 0x2A));
            res["LiquidThumbInnerRimBrush"] = CreateFrozenBrush(isDark
                ? Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF));

            // Enforce crisp white text/icons on Primary/Accent buttons in BOTH Dark and Light modes
            // (overrides WPF-UI 4.0.3 Dark Theme which otherwise renders black #000000 text on accent buttons).
            Color accentDefault = isDark ? Color.FromRgb(0x0A, 0x84, 0xFF) : Color.FromRgb(0x00, 0x7A, 0xFF);
            Color accentHover = isDark ? Color.FromRgb(0x25, 0x93, 0xFF) : Color.FromRgb(0x00, 0x6C, 0xE6);
            Color accentPressed = isDark ? Color.FromRgb(0x00, 0x6F, 0xE0) : Color.FromRgb(0x00, 0x5E, 0xC7);
            Color white = Color.FromRgb(0xFF, 0xFF, 0xFF);
            Color whiteSecondary = Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF);
            Color whiteDisabled = Color.FromArgb(0xA3, 0xFF, 0xFF, 0xFF);

            res["TextOnAccentFillColorPrimary"] = white;
            res["TextOnAccentFillColorPrimaryBrush"] = CreateFrozenBrush(white);
            res["TextOnAccentFillColorSecondary"] = whiteSecondary;
            res["TextOnAccentFillColorSecondaryBrush"] = CreateFrozenBrush(whiteSecondary);
            res["TextOnAccentFillColorDisabled"] = whiteDisabled;
            res["TextOnAccentFillColorDisabledBrush"] = CreateFrozenBrush(whiteDisabled);
            res["TextOnAccentFillColorSelectedText"] = white;
            res["TextOnAccentFillColorSelectedTextBrush"] = CreateFrozenBrush(white);

            res["AccentTextFillColorPrimaryBrush"] = CreateFrozenBrush(isDark
                ? Color.FromRgb(0x38, 0xBD, 0xF8)
                : Color.FromRgb(0x00, 0x62, 0xCC));
            res["AccentFillColorDefaultBrush"] = CreateFrozenBrush(accentDefault);
            res["AccentFillColorSecondaryBrush"] = CreateFrozenBrush(accentHover);
            res["AccentFillColorTertiaryBrush"] = CreateFrozenBrush(accentPressed);

            res["AccentButtonBackground"] = CreateFrozenBrush(accentDefault);
            res["AccentButtonBackgroundPointerOver"] = CreateFrozenBrush(accentHover);
            res["AccentButtonBackgroundPressed"] = CreateFrozenBrush(accentPressed);
            res["AccentButtonForeground"] = CreateFrozenBrush(white);
            res["AccentButtonForegroundPointerOver"] = CreateFrozenBrush(white);
            res["AccentButtonForegroundPressed"] = CreateFrozenBrush(whiteSecondary);
            res["SystemAccentColorPrimaryBrush"] = CreateFrozenBrush(accentDefault);
            res["SystemAccentColorSecondaryBrush"] = CreateFrozenBrush(accentHover);
            res["SystemAccentColorTertiaryBrush"] = CreateFrozenBrush(accentPressed);

            // macOS Sequoia Control Center Brushes
            res["MacSurfaceBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0xE6, 0x1E, 0x1E, 0x22) : Color.FromArgb(0xEB, 0xF5, 0xF5, 0xF7));
            res["MacSurfaceBorderBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x22, 0x00, 0x00, 0x00));
            res["MacCardBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
            res["MacCardHoverBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF));
            res["MacCardBorderBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x18, 0x00, 0x00, 0x00));
            res["MacPillBackgroundBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0xEB, 0x1C, 0x1C, 0x20) : Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF));
            res["MacPillTrackBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1F, 0x00, 0x00, 0x00));
            res["MacPillFillBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xFF, 0x00, 0x7A, 0xFF));
            res["MacAccentBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x0A, 0x84, 0xFF) : Color.FromRgb(0x00, 0x7A, 0xFF));
            res["MacAccentHoverBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x40, 0x9C, 0xFF) : Color.FromRgb(0x00, 0x62, 0xCC));
            res["MacSuccessBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x30, 0xD1, 0x58) : Color.FromRgb(0x34, 0xC7, 0x59));
            res["MacWarningBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0xFF, 0x9F, 0x0A) : Color.FromRgb(0xFF, 0x95, 0x00));
            res["MacDangerBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0xFF, 0x45, 0x3A) : Color.FromRgb(0xFF, 0x3B, 0x30));
            res["MacTextPrimaryBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x1D, 0x1D, 0x1F));
            res["MacTextSecondaryBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF) : Color.FromRgb(0x6E, 0x6E, 0x73));
            res["MacTextTertiaryBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF) : Color.FromRgb(0x86, 0x86, 0x8B));
            res["MacDividerBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0x00, 0x00, 0x00));

            // macOS Sequoia/Sonoma Glassmorphism Brushes (recalibrated for Liquid Glass Clear/Tinted + opaque fallback)
            if (reduceTransparency)
            {
                res["MacGlassSidebarBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x1C, 0x1C, 0x20) : Color.FromRgb(0xF2, 0xF2, 0xF7));
                res["MacGlassContentBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x16, 0x16, 0x1A) : Color.FromRgb(0xFA, 0xFA, 0xFC));
                res["MacGlassOuterBorderBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x38, 0x38, 0x3C) : Color.FromRgb(0xD8, 0xD8, 0xDD));
                res["MacGlassSidebarDividerBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x2C, 0x2C, 0x30) : Color.FromRgb(0xE0, 0xE0, 0xE5));
                res["MacGlassGroupBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x22, 0x22, 0x26) : Color.FromRgb(0xFF, 0xFF, 0xFF));
                res["MacGlassGroupBorderBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x30, 0x30, 0x36) : Color.FromRgb(0xDF, 0xDF, 0xE4));
                res["MacGlassRowDividerBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x2B, 0x2B, 0x30) : Color.FromRgb(0xE6, 0xE6, 0xEA));
                res["MacGlassNavSelectedBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x32, 0x32, 0x38) : Color.FromRgb(0xE2, 0xE2, 0xE8));
                res["MacGlassNavHoverBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x28, 0x28, 0x2E) : Color.FromRgb(0xEB, 0xEB, 0xF0));
                res["MacGlassProCardBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x26, 0x26, 0x2B) : Color.FromRgb(0xFF, 0xFF, 0xFF));
                res["MacGlassAccentBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x0A, 0x84, 0xFF) : Color.FromRgb(0x00, 0x7A, 0xFF));
            }
            else
            {
                res["MacGlassSidebarBrush"] = CreateFrozenBrush(isDark
                    ? (isTinted ? Color.FromArgb(0x8C, 0x16, 0x1A, 0x24) : Color.FromArgb(0x52, 0x16, 0x1A, 0x24))
                    : (isTinted ? Color.FromArgb(0xA6, 0xF4, 0xF7, 0xFC) : Color.FromArgb(0x66, 0xF4, 0xF7, 0xFC)));
                res["MacGlassContentBrush"] = CreateFrozenBrush(isDark
                    ? (isTinted ? Color.FromArgb(0xB0, 0x12, 0x16, 0x20) : Color.FromArgb(0x6E, 0x12, 0x16, 0x20))
                    : (isTinted ? Color.FromArgb(0xC2, 0xFA, 0xFC, 0xFF) : Color.FromArgb(0x7A, 0xFA, 0xFC, 0xFF)));
                res["MacGlassOuterBorderBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
                res["MacGlassSidebarDividerBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x12, 0x00, 0x00, 0x00));
                res["MacGlassGroupBrush"] = CreateFrozenBrush(isDark
                    ? (isTinted ? Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF))
                    : (isTinted ? Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x85, 0xFF, 0xFF, 0xFF)));
                res["MacGlassGroupBorderBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x16, 0x00, 0x00, 0x00));
                res["MacGlassRowDividerBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x10, 0x00, 0x00, 0x00));
                res["MacGlassNavSelectedBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x18, 0x00, 0x00, 0x00));
                res["MacGlassNavHoverBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0D, 0x00, 0x00, 0x00));
                res["MacGlassProCardBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF));
                res["MacGlassAccentBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x0A, 0x84, 0xFF) : Color.FromRgb(0x00, 0x7A, 0xFF));
            }

            // Windows & Content Backgrounds
            res["ThemeWindowBackground"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x16, 0x16, 0x16) : Color.FromRgb(0xF3, 0xF3, 0xF3));
            res["ThemeSidebarBackground"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x12, 0x12, 0x12) : Color.FromRgb(0xEA, 0xEA, 0xEA));
            res["ThemeSidebarBorder"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x25, 0x25, 0x25) : Color.FromRgb(0xD8, 0xD8, 0xD8));
            res["ThemeCardBackground"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x1F, 0x1F, 0x1F) : Color.FromRgb(0xFF, 0xFF, 0xFF));
            res["ThemeCardBorder"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x2D, 0x2D, 0x2D) : Color.FromRgb(0xE2, 0xE2, 0xE2));
            res["ThemeCardHoverBackground"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x25, 0x25, 0x25) : Color.FromRgb(0xF8, 0xF8, 0xF8));

            // Typography
            res["ThemeTextPrimary"] = CreateFrozenBrush(isDark ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x11, 0x11, 0x11));
            res["ThemeTextSecondary"] = CreateFrozenBrush(isDark ? Color.FromRgb(0xCC, 0xCC, 0xCC) : Color.FromRgb(0x44, 0x44, 0x44));
            res["ThemeTextMuted"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x88, 0x88, 0x88) : Color.FromRgb(0x66, 0x66, 0x66));

            // Inputs, ComboBox, Sliders
            res["ThemeInputBackground"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x24, 0x24, 0x24) : Color.FromRgb(0xF7, 0xF7, 0xF7));
            res["ThemeInputBorder"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x3D, 0x3D, 0x3D) : Color.FromRgb(0xCC, 0xCC, 0xCC));
            res["ThemeInputForeground"] = CreateFrozenBrush(isDark ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x11, 0x11, 0x11));

            // Structure & Dividers
            res["ThemeSeparatorBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x28, 0x28, 0x28) : Color.FromRgb(0xE2, 0xE2, 0xE2));
            res["ThemeBottomBarBackground"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x16, 0x16, 0x16) : Color.FromRgb(0xEB, 0xEB, 0xEB));
            res["ThemeBottomBarBorder"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x26, 0x26, 0x26) : Color.FromRgb(0xD8, 0xD8, 0xD8));

            // Modern ScrollBar
            res["ThemeScrollBarThumb"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x45, 0x45, 0x4D) : Color.FromRgb(0xB5, 0xB5, 0xBA));
            res["ThemeScrollBarThumbHover"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x5A, 0x5A, 0x64) : Color.FromRgb(0x95, 0x95, 0x9E));

            // Buttons
            res["ThemeSecondaryBtnBackground"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x2B, 0x2B, 0x2B) : Color.FromRgb(0xE5, 0xE5, 0xE5));
            res["ThemeSecondaryBtnBorder"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x3A, 0x3A, 0x3A) : Color.FromRgb(0xCE, 0xCE, 0xCE));
            res["ThemeSecondaryBtnForeground"] = CreateFrozenBrush(isDark ? Color.FromRgb(0xE0, 0xE0, 0xE0) : Color.FromRgb(0x22, 0x22, 0x22));
        }

        private static SolidColorBrush CreateFrozenBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private static LinearGradientBrush CreateFrozenGradient(Point startPoint, Point endPoint, params (Color Color, double Offset)[] stops)
        {
            var gradientStops = new GradientStopCollection(stops.Length);
            foreach (var (color, offset) in stops)
            {
                gradientStops.Add(new GradientStop(color, offset));
            }

            var brush = new LinearGradientBrush(gradientStops, startPoint, endPoint);
            brush.Freeze();
            return brush;
        }
    }
}
