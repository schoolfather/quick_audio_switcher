using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using QuickAudioSwitcher.Core.Interop;

namespace QuickAudioSwitcher.Services
{
    /// <summary>
    /// SoundBar v6.0 Dark Compact Tool theme coordinator.
    /// Solid near-black background (#0B0E12), narrow sidebar (#0E1217), crisp cards (#131820),
    /// 1px borders (#212936), single Cyan accent (#22D3EE) or optional Pro custom hex accent.
    /// Maps both new Sb* tokens and legacy Liquid*/Mac*/Theme* keys so all windows share one clean aesthetic.
    /// </summary>
    public static class ThemeManager
    {
        public const string DefaultAccentHex = "#22D3EE";

        public static string CurrentTheme { get; private set; } = "Dark";
        public static bool IsDarkTheme { get; private set; } = true;
        public static string CurrentAccentHex { get; private set; } = DefaultAccentHex;
        public static string CurrentLiquidGlassStyle { get; private set; } = "Clear";
        public static bool IsTintedLiquidGlass => string.Equals(CurrentLiquidGlassStyle, "Tinted", StringComparison.OrdinalIgnoreCase);

        public static event EventHandler<bool>? ThemeChanged;

        public static void ApplyCustomAccent(string? accentHex)
        {
            if (TryParseHexColor(accentHex, out _))
            {
                CurrentAccentHex = accentHex!;
            }
            else
            {
                CurrentAccentHex = DefaultAccentHex;
            }
            ApplyTheme(CurrentTheme);
        }

        public static void ApplyLiquidGlassStyle(string? style, Window? targetWindow = null)
        {
            CurrentLiquidGlassStyle = string.Equals(style, "Tinted", StringComparison.OrdinalIgnoreCase)
                ? "Tinted"
                : "Clear";

            var resources = Application.Current?.Resources;
            if (resources != null)
            {
                ApplyBrushes(resources, IsDarkTheme, reduceTransparency: true, isTinted: IsTintedLiquidGlass);
            }
            else if (targetWindow != null)
            {
                ApplyBrushes(targetWindow.Resources, IsDarkTheme, reduceTransparency: true, isTinted: IsTintedLiquidGlass);
            }

            ApplyWindowDwmAllOrSingle(targetWindow, IsDarkTheme);
            ThemeChanged?.Invoke(null, IsDarkTheme);
        }

        public static void ApplyTheme(string theme, Window? targetWindow = null)
        {
            CurrentTheme = string.IsNullOrWhiteSpace(theme) ? "Dark" : theme;
            bool isDark = ResolveIsDark(CurrentTheme);
            IsDarkTheme = isDark;

            var resources = Application.Current?.Resources;
            if (resources != null)
            {
                try
                {
                    var wpfUiTheme = isDark ? Wpf.Ui.Appearance.ApplicationTheme.Dark : Wpf.Ui.Appearance.ApplicationTheme.Light;
                    foreach (var dict in FindThemesDictionaries(resources))
                    {
                        dict.Theme = wpfUiTheme;
                    }
                    Wpf.Ui.Appearance.ApplicationThemeManager.Apply(
                        wpfUiTheme,
                        Wpf.Ui.Controls.WindowBackdropType.None,
                        updateAccent: false);
                }
                catch (Exception ex)
                {
                    QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogError("[ThemeManager] WPF-UI theme apply failed", ex);
                }
                ApplyBrushes(resources, isDark);
            }

            ApplyWindowDwmAllOrSingle(targetWindow, isDark);
            ThemeChanged?.Invoke(null, isDark);
        }

        private static void ApplyWindowDwmAllOrSingle(Window? targetWindow, bool isDark)
        {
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

            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                var value = key?.GetValue("AppsUseLightTheme");
                if (value is int intVal)
                {
                    return intVal == 0;
                }
            }
            catch (Exception ex)
            {
                QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            return true;
        }

        public static void ApplyWindowDwm(Window window, bool isDark)
        {
            try
            {
                nint hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;

                int darkMode = isDark ? 1 : 0;
                Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));
            }
            catch (Exception ex)
            {
                QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        public static void ApplyBrushes(ResourceDictionary res, bool isDark)
        {
            ApplyBrushes(res, isDark, reduceTransparency: true, isTinted: IsTintedLiquidGlass);
        }

        public static void ApplyBrushes(ResourceDictionary res, bool isDark, bool reduceTransparency)
        {
            ApplyBrushes(res, isDark, reduceTransparency, isTinted: IsTintedLiquidGlass);
        }

        public static void ApplyBrushes(ResourceDictionary res, bool isDark, bool reduceTransparency, bool isTinted)
        {
            if (!TryParseHexColor(CurrentAccentHex, out Color accent))
            {
                accent = Color.FromRgb(0x22, 0xD3, 0xEE); // Cyan #22D3EE
            }

            Color accentHover = Lighten(accent, isDark ? 0.14 : -0.10);
            Color accentPressed = Lighten(accent, isDark ? -0.12 : -0.20);
            Color accentSubtle = Color.FromArgb(isDark ? (byte)0x1F : (byte)0x24, accent.R, accent.G, accent.B);
            Color accentBorder = Color.FromArgb(isDark ? (byte)0x78 : (byte)0x90, accent.R, accent.G, accent.B);
            Color onAccent = GetContrastInk(accent);

            // Solid compact tool palette (zero RGB rainbow, zero blur/macOS imitation)
            Color winBg = isDark ? Color.FromRgb(0x0B, 0x0E, 0x12) : Color.FromRgb(0xF3, 0xF5, 0xF8);
            Color sidebarBg = isDark ? Color.FromRgb(0x0E, 0x12, 0x17) : Color.FromRgb(0xE8, 0xEC, 0xF1);
            Color cardBg = isDark ? Color.FromRgb(0x13, 0x18, 0x20) : Color.FromRgb(0xFF, 0xFF, 0xFF);
            Color cardHover = isDark ? Color.FromRgb(0x18, 0x20, 0x2B) : Color.FromRgb(0xF0, 0xF4, 0xF8);
            Color insetBg = isDark ? Color.FromRgb(0x0B, 0x0E, 0x12) : Color.FromRgb(0xF5, 0xF7, 0xFA);
            Color border = isDark ? Color.FromRgb(0x21, 0x29, 0x36) : Color.FromRgb(0xD3, 0xDA, 0xE3);
            Color divider = isDark ? Color.FromRgb(0x1E, 0x25, 0x30) : Color.FromRgb(0xDC, 0xE2, 0xEA);
            Color trackBg = isDark ? Color.FromRgb(0x1B, 0x22, 0x2D) : Color.FromRgb(0xD8, 0xDF, 0xE8);

            Color textPrimary = isDark ? Color.FromRgb(0xF3, 0xF4, 0xF6) : Color.FromRgb(0x11, 0x18, 0x27);
            Color textSecondary = isDark ? Color.FromRgb(0x9C, 0xA3, 0xAF) : Color.FromRgb(0x4B, 0x55, 0x63);
            Color textMuted = isDark ? Color.FromRgb(0x6B, 0x72, 0x80) : Color.FromRgb(0x6B, 0x72, 0x80);

            Color warning = isDark ? Color.FromRgb(0xF5, 0x9E, 0x0B) : Color.FromRgb(0xD9, 0x77, 0x06);
            Color warningBg = isDark ? Color.FromRgb(0x1B, 0x17, 0x10) : Color.FromRgb(0xFF, 0xF7, 0xED);
            Color warningBorder = Color.FromArgb(0x88, warning.R, warning.G, warning.B);
            Color danger = isDark ? Color.FromRgb(0xEF, 0x44, 0x44) : Color.FromRgb(0xDC, 0x26, 0x26);
            Color success = accent;

            // Primary SoundBar v6.0 semantic tokens
            res["SbWindowBgBrush"] = CreateFrozenBrush(winBg);
            res["SbSidebarBgBrush"] = CreateFrozenBrush(sidebarBg);
            res["SbCardBgBrush"] = CreateFrozenBrush(cardBg);
            res["SbCardHoverBrush"] = CreateFrozenBrush(cardHover);
            res["SbCardBorderBrush"] = CreateFrozenBrush(border);
            res["SbInsetBgBrush"] = CreateFrozenBrush(insetBg);
            res["SbDividerBrush"] = CreateFrozenBrush(divider);
            res["SbTrackBrush"] = CreateFrozenBrush(trackBg);
            res["SbAccentBrush"] = CreateFrozenBrush(accent);
            res["SbAccentHoverBrush"] = CreateFrozenBrush(accentHover);
            res["SbAccentPressedBrush"] = CreateFrozenBrush(accentPressed);
            res["SbAccentSubtleBrush"] = CreateFrozenBrush(accentSubtle);
            res["SbAccentBorderBrush"] = CreateFrozenBrush(accentBorder);
            res["SbTextOnAccentBrush"] = CreateFrozenBrush(onAccent);
            res["SbTextPrimaryBrush"] = CreateFrozenBrush(textPrimary);
            res["SbTextSecondaryBrush"] = CreateFrozenBrush(textSecondary);
            res["SbTextMutedBrush"] = CreateFrozenBrush(textMuted);
            res["SbWarningBrush"] = CreateFrozenBrush(warning);
            res["SbWarningBgBrush"] = CreateFrozenBrush(warningBg);
            res["SbWarningBorderBrush"] = CreateFrozenBrush(warningBorder);
            res["SbDangerBrush"] = CreateFrozenBrush(danger);

            // Remap legacy Liquid*/Mac*/Theme* keys to the exact same solid flat palette
            // so all dialogs, Flyout, and OSD stay visually unified with zero blur artifacts.
            res["LiquidShellBrush"] = CreateFrozenBrush(winBg);
            res["LiquidFloatingSidebarBrush"] = CreateFrozenBrush(sidebarBg);
            res["LiquidCardBrush"] = CreateFrozenBrush(cardBg);
            res["LiquidCardHoverBrush"] = CreateFrozenBrush(cardHover);
            res["LiquidPillBrush"] = CreateFrozenBrush(trackBg);
            res["LiquidPillActiveBrush"] = CreateFrozenBrush(accentSubtle);
            res["LiquidRimBrush"] = CreateFrozenBrush(border);
            res["LiquidCardRimBrush"] = CreateFrozenBrush(border);
            res["LiquidSheenBrush"] = CreateFrozenBrush(Colors.Transparent);
            res["LiquidAccentGradientBrush"] = CreateFrozenBrush(accent);
            res["LiquidThumbBorderBrush"] = CreateFrozenBrush(winBg);
            res["LiquidThumbInnerRimBrush"] = CreateFrozenBrush(Colors.Transparent);

            res["TextOnAccentFillColorPrimary"] = onAccent;
            res["TextOnAccentFillColorPrimaryBrush"] = CreateFrozenBrush(onAccent);
            res["TextOnAccentFillColorSecondary"] = onAccent;
            res["TextOnAccentFillColorSecondaryBrush"] = CreateFrozenBrush(onAccent);
            res["TextOnAccentFillColorDisabled"] = textMuted;
            res["TextOnAccentFillColorDisabledBrush"] = CreateFrozenBrush(textMuted);
            res["TextOnAccentFillColorSelectedText"] = onAccent;
            res["TextOnAccentFillColorSelectedTextBrush"] = CreateFrozenBrush(onAccent);

            res["AccentTextFillColorPrimaryBrush"] = CreateFrozenBrush(accent);
            res["AccentFillColorDefaultBrush"] = CreateFrozenBrush(accent);
            res["AccentFillColorSecondaryBrush"] = CreateFrozenBrush(accentHover);
            res["AccentFillColorTertiaryBrush"] = CreateFrozenBrush(accentPressed);

            res["AccentButtonBackground"] = CreateFrozenBrush(accent);
            res["AccentButtonBackgroundPointerOver"] = CreateFrozenBrush(accentHover);
            res["AccentButtonBackgroundPressed"] = CreateFrozenBrush(accentPressed);
            res["AccentButtonForeground"] = CreateFrozenBrush(onAccent);
            res["AccentButtonForegroundPointerOver"] = CreateFrozenBrush(onAccent);
            res["AccentButtonForegroundPressed"] = CreateFrozenBrush(onAccent);
            res["SystemAccentColorPrimaryBrush"] = CreateFrozenBrush(accent);
            res["SystemAccentColorSecondaryBrush"] = CreateFrozenBrush(accentHover);
            res["SystemAccentColorTertiaryBrush"] = CreateFrozenBrush(accentPressed);

            res["MacSurfaceBrush"] = CreateFrozenBrush(winBg);
            res["MacSurfaceBorderBrush"] = CreateFrozenBrush(border);
            res["MacCardBrush"] = CreateFrozenBrush(cardBg);
            res["MacCardHoverBrush"] = CreateFrozenBrush(cardHover);
            res["MacCardBorderBrush"] = CreateFrozenBrush(border);
            res["MacPillBackgroundBrush"] = CreateFrozenBrush(sidebarBg);
            res["MacPillTrackBrush"] = CreateFrozenBrush(trackBg);
            res["MacPillFillBrush"] = CreateFrozenBrush(accent);
            res["MacAccentBrush"] = CreateFrozenBrush(accent);
            res["MacAccentHoverBrush"] = CreateFrozenBrush(accentHover);
            res["MacSuccessBrush"] = CreateFrozenBrush(success);
            res["MacWarningBrush"] = CreateFrozenBrush(warning);
            res["MacDangerBrush"] = CreateFrozenBrush(danger);
            res["MacTextPrimaryBrush"] = CreateFrozenBrush(textPrimary);
            res["MacTextSecondaryBrush"] = CreateFrozenBrush(textSecondary);
            res["MacTextTertiaryBrush"] = CreateFrozenBrush(textMuted);
            res["MacDividerBrush"] = CreateFrozenBrush(divider);

            res["MacGlassSidebarBrush"] = CreateFrozenBrush(sidebarBg);
            res["MacGlassContentBrush"] = CreateFrozenBrush(winBg);
            res["MacGlassOuterBorderBrush"] = CreateFrozenBrush(border);
            res["MacGlassSidebarDividerBrush"] = CreateFrozenBrush(divider);
            res["MacGlassGroupBrush"] = CreateFrozenBrush(cardBg);
            res["MacGlassGroupBorderBrush"] = CreateFrozenBrush(border);
            res["MacGlassRowDividerBrush"] = CreateFrozenBrush(divider);
            res["MacGlassNavSelectedBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x15, 0x1C, 0x25) : Color.FromRgb(0xE2, 0xE8, 0xF0));
            res["MacGlassNavHoverBrush"] = CreateFrozenBrush(cardHover);
            res["MacGlassProCardBrush"] = CreateFrozenBrush(cardBg);
            res["MacGlassAccentBrush"] = CreateFrozenBrush(accent);

            res["ThemeWindowBackground"] = CreateFrozenBrush(winBg);
            res["ThemeSidebarBackground"] = CreateFrozenBrush(sidebarBg);
            res["ThemeSidebarBorder"] = CreateFrozenBrush(divider);
            res["ThemeCardBackground"] = CreateFrozenBrush(cardBg);
            res["ThemeCardBorder"] = CreateFrozenBrush(border);
            res["ThemeCardHoverBackground"] = CreateFrozenBrush(cardHover);
            res["ThemeTextPrimary"] = CreateFrozenBrush(textPrimary);
            res["ThemeTextSecondary"] = CreateFrozenBrush(textSecondary);
            res["ThemeTextMuted"] = CreateFrozenBrush(textMuted);
            res["ThemeInputBackground"] = CreateFrozenBrush(insetBg);
            res["ThemeInputBorder"] = CreateFrozenBrush(border);
            res["ThemeInputForeground"] = CreateFrozenBrush(textPrimary);
            res["ThemeSeparatorBrush"] = CreateFrozenBrush(divider);
            res["ThemeBottomBarBackground"] = CreateFrozenBrush(sidebarBg);
            res["ThemeBottomBarBorder"] = CreateFrozenBrush(divider);
            res["ThemeScrollBarThumb"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x2E, 0x38, 0x47) : Color.FromRgb(0xB5, 0xBD, 0xC9));
            res["ThemeScrollBarThumbHover"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x41, 0x4F, 0x63) : Color.FromRgb(0x91, 0x9C, 0xAB));
            res["ThemeSecondaryBtnBackground"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x1B, 0x22, 0x2D) : Color.FromRgb(0xE5, 0xE9, 0xF0));
            res["ThemeSecondaryBtnBorder"] = CreateFrozenBrush(border);
            res["ThemeSecondaryBtnForeground"] = CreateFrozenBrush(textPrimary);
        }

        private static bool TryParseHexColor(string? hex, out Color color)
        {
            color = default;
            if (string.IsNullOrWhiteSpace(hex)) return false;
            try
            {
                string clean = hex.Trim();
                if (!clean.StartsWith('#')) clean = "#" + clean;
                if (ColorConverter.ConvertFromString(clean) is Color c)
                {
                    color = c;
                    return true;
                }
            }
            catch
            {
                // Invalid hex.
            }
            return false;
        }

        private static Color Lighten(Color c, double factor)
        {
            byte Adjust(byte ch)
            {
                double val = factor >= 0
                    ? ch + (255 - ch) * factor
                    : ch * (1.0 + factor);
                return (byte)Math.Clamp(Math.Round(val), 0, 255);
            }
            return Color.FromRgb(Adjust(c.R), Adjust(c.G), Adjust(c.B));
        }

        private static Color GetContrastInk(Color bg)
        {
            double lum = (0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B) / 255.0;
            return lum > 0.55 ? Color.FromRgb(0x06, 0x13, 0x18) : Colors.White;
        }

        private static SolidColorBrush CreateFrozenBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
