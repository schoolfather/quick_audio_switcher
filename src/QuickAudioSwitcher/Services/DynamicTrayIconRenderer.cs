using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace QuickAudioSwitcher.Services
{
    public readonly record struct TrayIconPalette(Color Speaker, Color Text, Color TextMuted, Color Shadow);

    /// <summary>
    /// High-performance GDI+ Dynamic Tray Icon Renderer for Windows 10/11.
    /// Adapts to Light/Dark taskbar themes and High Contrast, sizes via GetSystemMetricsForDpi(SM_CXSMICON),
    /// renders Fluent-style speaker, live volume percentage, microphone mute badge, and hotkey conflict dot.
    /// Implements zero-leak GDI handle cleanup via explicit Win32 DestroyIcon.
    /// </summary>
    public static class DynamicTrayIconRenderer
    {
        private const int SM_CXSMICON = 49;

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

        private static readonly Color DarkTaskbarSpeaker = Color.FromArgb(0xF5, 0xF5, 0xF5);
        private static readonly Color LightTaskbarSpeaker = Color.FromArgb(0x18, 0x18, 0x18);
        private static readonly Color MuteRedColor = Color.FromArgb(239, 68, 68);
        private static readonly Color ConflictAmberColor = Color.FromArgb(245, 158, 11);

        /// <summary>Reads HKCU\...\Personalize\SystemUsesLightTheme (1 = Light taskbar, 0 = Dark taskbar).</summary>
        public static bool IsLightTaskbar()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (key?.GetValue("SystemUsesLightTheme") is int v)
                {
                    return v == 1;
                }
            }
            catch
            {
            }
            return false;
        }

        /// <summary>Resolves the icon color palette for Light, Dark, or High Contrast taskbars.</summary>
        public static TrayIconPalette ResolvePalette(bool isLightTaskbar, bool isHighContrast)
        {
            if (isHighContrast)
            {
                var wpfText = System.Windows.SystemColors.WindowTextColor;
                var hc = Color.FromArgb(wpfText.A, wpfText.R, wpfText.G, wpfText.B);
                var hcMuted = Color.FromArgb(160, wpfText.R, wpfText.G, wpfText.B);
                return new TrayIconPalette(hc, hc, hcMuted, Color.Transparent);
            }

            if (isLightTaskbar)
            {
                return new TrayIconPalette(
                    LightTaskbarSpeaker,
                    LightTaskbarSpeaker,
                    Color.FromArgb(0x76, 0x76, 0x76),
                    Color.FromArgb(70, 255, 255, 255));
            }

            return new TrayIconPalette(
                DarkTaskbarSpeaker,
                Color.White,
                Color.FromArgb(160, 160, 160),
                Color.FromArgb(180, 0, 0, 0));
        }

        /// <summary>Returns the recommended tray icon pixel size using GetSystemMetricsForDpi(SM_CXSMICON, dpi).</summary>
        public static int GetTrayIconSize(uint dpi = 0)
        {
            try
            {
                if (dpi == 0)
                {
                    var (dx, _) = MonitorPlacementHelper.GetDpiForMonitor(MonitorPlacementHelper.GetPrimaryMonitor());
                    dpi = dx > 0 ? dx : 96u;
                }
                int sm = GetSystemMetricsForDpi(SM_CXSMICON, dpi);
                if (sm >= 16 && sm <= 128) return sm;
            }
            catch
            {
            }
            return 32;
        }

        /// <summary>
        /// Renders a dynamic taskbar icon with the specified volume, mute, theme, and hotkey conflict states.
        /// </summary>
        public static Icon Render(
            int volumePercent,
            bool isMasterMuted,
            bool isMicMuted,
            bool showMicBadge = true,
            int size = 0,
            bool hasHotkeyConflict = false,
            bool? isLightTaskbarOverride = null,
            bool? isHighContrastOverride = null)
        {
            volumePercent = Math.Clamp(volumePercent, 0, 100);
            if (size <= 0) size = GetTrayIconSize();
            size = Math.Clamp(size, 16, 128);

            bool highContrast = isHighContrastOverride ?? System.Windows.SystemParameters.HighContrast;
            bool lightTaskbar = isLightTaskbarOverride ?? IsLightTaskbar();
            var palette = ResolvePalette(lightTaskbar, highContrast);

            using var bitmap = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(Color.Transparent);

                float scale = size / 32f;

                // 1. Draw Speaker Cone
                Color activeSpeaker = isMasterMuted ? palette.TextMuted : palette.Speaker;
                using var speakerBrush = new SolidBrush(activeSpeaker);

                var baseRect = new RectangleF(2f * scale, 11f * scale, 4f * scale, 10f * scale);
                g.FillRectangle(speakerBrush, baseRect);

                PointF[] conePoints =
                [
                    new PointF(5f * scale, 11f * scale),
                    new PointF(11f * scale, 6f * scale),
                    new PointF(11f * scale, 26f * scale),
                    new PointF(5f * scale, 21f * scale)
                ];
                g.FillPolygon(speakerBrush, conePoints);

                // 2. Draw Speaker Waves or Master Mute '✕'
                if (isMasterMuted)
                {
                    using var mutePen = new Pen(MuteRedColor, 2f * scale)
                    {
                        StartCap = LineCap.Round,
                        EndCap = LineCap.Round
                    };
                    g.DrawLine(mutePen, 14f * scale, 11f * scale, 20f * scale, 21f * scale);
                    g.DrawLine(mutePen, 20f * scale, 11f * scale, 14f * scale, 21f * scale);
                }
                else
                {
                    using var wavePen = new Pen(palette.Speaker, 1.5f * scale)
                    {
                        StartCap = LineCap.Round,
                        EndCap = LineCap.Round
                    };

                    if (volumePercent > 0)
                    {
                        g.DrawArc(wavePen, 8f * scale, 11f * scale, 8f * scale, 10f * scale, -45, 90);
                    }
                    if (volumePercent >= 33)
                    {
                        g.DrawArc(wavePen, 7f * scale, 8f * scale, 13f * scale, 16f * scale, -45, 90);
                    }
                    if (volumePercent >= 66)
                    {
                        g.DrawArc(wavePen, 6f * scale, 5f * scale, 18f * scale, 22f * scale, -45, 90);
                    }
                }

                // 3. Draw Volume Number (Bottom / Right overlay, shifted if amber conflict dot is present)
                string volText = isMasterMuted ? "✕" : volumePercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
                float fontSize = (volText.Length >= 3 ? 6.5f : 7.5f) * scale;
                using var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Point);
                using var textBrush = new SolidBrush(isMasterMuted ? palette.TextMuted : palette.Text);

                using var stringFormat = new StringFormat
                {
                    Alignment = StringAlignment.Far,
                    LineAlignment = StringAlignment.Far
                };

                float textRightOffset = hasHotkeyConflict ? 9.5f * scale : 1.5f * scale;
                if (palette.Shadow.A > 0)
                {
                    using var shadowBrush = new SolidBrush(palette.Shadow);
                    g.DrawString(volText, font, shadowBrush, new PointF(size - textRightOffset + 1f * scale, size), stringFormat);
                }
                g.DrawString(volText, font, textBrush, new PointF(size - textRightOffset, size - 1f * scale), stringFormat);

                // 4. Draw Mic Mute Badge (Top-right crimson circle)
                if (isMicMuted && showMicBadge)
                {
                    float badgeSize = 9f * scale;
                    float badgeX = size - badgeSize - 1f * scale;
                    float badgeY = 1f * scale;

                    using var haloPen = new Pen(Color.FromArgb(200, 10, 10, 10), 1.5f * scale);
                    g.DrawEllipse(haloPen, badgeX, badgeY, badgeSize, badgeSize);

                    using var badgeBrush = new SolidBrush(MuteRedColor);
                    g.FillEllipse(badgeBrush, badgeX, badgeY, badgeSize, badgeSize);

                    using var badgeDotBrush = new SolidBrush(Color.White);
                    float dotSize = 3f * scale;
                    float dotX = badgeX + (badgeSize - dotSize) / 2f;
                    float dotY = badgeY + (badgeSize - dotSize) / 2f;
                    g.FillEllipse(badgeDotBrush, dotX, dotY, dotSize, dotSize);
                }

                // 5. F-4: Draw Hotkey Conflict Amber Warning Dot (Bottom-right)
                if (hasHotkeyConflict)
                {
                    float dotSize = 8.5f * scale;
                    float dotX = size - dotSize - 1f * scale;
                    float dotY = size - dotSize - 1f * scale;

                    using var haloPen = new Pen(Color.FromArgb(210, 10, 10, 10), 1.4f * scale);
                    g.DrawEllipse(haloPen, dotX, dotY, dotSize, dotSize);

                    using var amberBrush = new SolidBrush(ConflictAmberColor);
                    g.FillEllipse(amberBrush, dotX, dotY, dotSize, dotSize);
                }
            }

            // Clean GDI handle extraction & zero-leak destruction
            IntPtr hIcon = bitmap.GetHicon();
            try
            {
                using var tempIcon = Icon.FromHandle(hIcon);
                return (Icon)tempIcon.Clone();
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }
    }
}
