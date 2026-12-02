using System;
using System.Windows;
using System.Windows.Media;

namespace QuickAudioSwitcher.Views
{
    /// <summary>
    /// Geometry and brush helpers for the edge-docked island shell.
    /// <para>
    /// The "ears" where the shell meets the screen edge are inverse fillets: a quarter ellipse cut out of the
    /// corner, so the shell appears to grow out of the bezel. Each ear is <see cref="FlareWidth"/> wide and
    /// as deep as the shell allows (at most <see cref="FlareWidth"/>).
    /// </para>
    /// </summary>
    public static class IslandEdgeContour
    {
        /// <summary>Width in DIPs of each ear (inverse fillet) beside the shell when <c>flares == true</c>.</summary>
        public const double FlareWidth = 10.0;

        /// <summary>
        /// Builds a frozen <see cref="StreamGeometry"/> for a shell hanging from the top screen edge.
        /// <para>
        /// With <paramref name="flares"/> the geometry is <c>pillWidth + 2 * FlareWidth</c> wide: ears at both ends,
        /// the body between <c>X = FlareWidth</c> and <c>X = FlareWidth + pillWidth</c>, flat along <c>Y = 0</c>.
        /// Without flares it is a plain rounded rectangle of <c>(pillWidth, pillHeight)</c> at the origin.
        /// </para>
        /// </summary>
        public static StreamGeometry BuildGeometry(double pillWidth, double pillHeight, double cornerRadius, bool flares)
        {
            double w = Math.Max(1.0, pillWidth);
            double h = Math.Max(1.0, pillHeight);
            double r = Math.Clamp(cornerRadius, 0.0, Math.Min(w / 2.0, h / 2.0));
            if (!flares) return RoundedRect(w, h, r);

            double f = FlareWidth;
            double depth = Math.Max(0.5, Math.Min(f, h - r));
            double x0 = f;
            double x1 = f + w;
            double total = w + 2.0 * f;
            var ear = new Size(f, depth);
            var corner = new Size(r, r);

            var geometry = new StreamGeometry();
            using (StreamGeometryContext ctx = geometry.Open())
            {
                ctx.BeginFigure(new Point(0, 0), isFilled: true, isClosed: true);
                ctx.ArcTo(new Point(x0, depth), ear, 0, false, SweepDirection.Clockwise, true, false);
                ctx.LineTo(new Point(x0, h - r), true, false);
                ctx.ArcTo(new Point(x0 + r, h), corner, 0, false, SweepDirection.Counterclockwise, true, false);
                ctx.LineTo(new Point(x1 - r, h), true, false);
                ctx.ArcTo(new Point(x1, h - r), corner, 0, false, SweepDirection.Counterclockwise, true, false);
                ctx.LineTo(new Point(x1, depth), true, false);
                ctx.ArcTo(new Point(total, 0), ear, 0, false, SweepDirection.Clockwise, true, false);
            }

            geometry.Freeze();
            return geometry;
        }

        /// <summary>
        /// Builds a frozen <see cref="StreamGeometry"/> for a shell docked to the left or right screen edge.
        /// <para>
        /// With <paramref name="flares"/> the geometry is <c>pillHeight + 2 * FlareWidth</c> tall: ears above and below,
        /// the body between <c>Y = FlareWidth</c> and <c>Y = FlareWidth + pillHeight</c>, flat along the docked edge
        /// (<c>X = 0</c> for <paramref name="leftEdge"/>, otherwise <c>X = pillWidth</c>).
        /// Without flares it is a plain rounded rectangle of <c>(pillWidth, pillHeight)</c> at the origin.
        /// </para>
        /// </summary>
        public static StreamGeometry BuildVerticalEdgeGeometry(double pillWidth, double pillHeight, double cornerRadius, bool leftEdge, bool flares)
        {
            double w = Math.Max(1.0, pillWidth);
            double h = Math.Max(1.0, pillHeight);
            double r = Math.Clamp(cornerRadius, 0.0, Math.Min(w / 2.0, h / 2.0));
            if (!flares) return RoundedRect(w, h, r);

            double f = FlareWidth;
            double depth = Math.Max(0.5, Math.Min(f, w - r));
            double y0 = f;
            double y1 = f + h;
            double total = h + 2.0 * f;
            var ear = new Size(depth, f);
            var corner = new Size(r, r);

            // Built for the left edge; the right edge is the same outline mirrored in X.
            double X(double x) => leftEdge ? x : w - x;
            SweepDirection earSweep = leftEdge ? SweepDirection.Counterclockwise : SweepDirection.Clockwise;
            SweepDirection cornerSweep = leftEdge ? SweepDirection.Clockwise : SweepDirection.Counterclockwise;

            var geometry = new StreamGeometry();
            using (StreamGeometryContext ctx = geometry.Open())
            {
                ctx.BeginFigure(new Point(X(0), 0), isFilled: true, isClosed: true);
                ctx.ArcTo(new Point(X(depth), y0), ear, 0, false, earSweep, true, false);
                ctx.LineTo(new Point(X(w - r), y0), true, false);
                ctx.ArcTo(new Point(X(w), y0 + r), corner, 0, false, cornerSweep, true, false);
                ctx.LineTo(new Point(X(w), y1 - r), true, false);
                ctx.ArcTo(new Point(X(w - r), y1), corner, 0, false, cornerSweep, true, false);
                ctx.LineTo(new Point(X(depth), y1), true, false);
                ctx.ArcTo(new Point(X(0), total), ear, 0, false, earSweep, true, false);
            }

            geometry.Freeze();
            return geometry;
        }

        private static StreamGeometry RoundedRect(double w, double h, double r)
        {
            var geometry = new StreamGeometry();
            using (StreamGeometryContext ctx = geometry.Open())
            {
                var corner = new Size(r, r);
                ctx.BeginFigure(new Point(r, 0), isFilled: true, isClosed: true);
                ctx.LineTo(new Point(w - r, 0), true, false);
                ctx.ArcTo(new Point(w, r), corner, 0, false, SweepDirection.Clockwise, true, false);
                ctx.LineTo(new Point(w, h - r), true, false);
                ctx.ArcTo(new Point(w - r, h), corner, 0, false, SweepDirection.Clockwise, true, false);
                ctx.LineTo(new Point(r, h), true, false);
                ctx.ArcTo(new Point(0, h - r), corner, 0, false, SweepDirection.Clockwise, true, false);
                ctx.LineTo(new Point(0, r), true, false);
                ctx.ArcTo(new Point(r, 0), corner, 0, false, SweepDirection.Clockwise, true, false);
            }
            geometry.Freeze();
            return geometry;
        }

        /// <summary>
        /// Creates a frozen vertical <see cref="LinearGradientBrush"/> for the top-weighted macOS Liquid Glass specular rim
        /// (<c>#58FFFFFF</c> top -&gt; <c>#16FFFFFF</c> mid -&gt; <c>#3AFFFFFF</c> bottom).
        /// </summary>
        public static LinearGradientBrush CreateRimBrush()
        {
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1)
            };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x58, 0xFF, 0xFF, 0xFF), 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF), 0.5));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF), 1.0));
            brush.Freeze();
            return brush;
        }

        /// <summary>
        /// Creates a frozen vertical <see cref="LinearGradientBrush"/> for the smoked frosted glass shell
        /// (~90% opacity with a subtle 8% accent tint at the top transitioning to deep smoked glass at the bottom).
        /// </summary>
        public static LinearGradientBrush CreateSmokedGlassFillBrush(Color accent)
        {
            Color topTint = Color.FromArgb(0xE6,
                (byte)Math.Clamp(0x13 + accent.R * 0.08, 0, 255),
                (byte)Math.Clamp(0x15 + accent.G * 0.08, 0, 255),
                (byte)Math.Clamp(0x1E + accent.B * 0.10, 0, 255));
            Color midGlass = Color.FromArgb(0xEB, 0x0B, 0x0C, 0x12);
            Color bottomGlass = Color.FromArgb(0xF0, 0x07, 0x08, 0x0C);

            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1)
            };
            brush.GradientStops.Add(new GradientStop(topTint, 0.0));
            brush.GradientStops.Add(new GradientStop(midGlass, 0.45));
            brush.GradientStops.Add(new GradientStop(bottomGlass, 1.0));
            brush.Freeze();
            return brush;
        }

        /// <summary>
        /// Creates a frozen vertical <see cref="LinearGradientBrush"/> for an active Liquid Glass pill/lens
        /// (bright translucent top blending ~22% accent to a subtle glass bottom).
        /// </summary>
        public static LinearGradientBrush CreateLiquidLensBrush(Color accent)
        {
            Color topGlass = Color.FromArgb(0x44,
                (byte)Math.Clamp(Math.Round(255.0 * 0.78 + accent.R * 0.22), 0, 255),
                (byte)Math.Clamp(Math.Round(255.0 * 0.78 + accent.G * 0.22), 0, 255),
                (byte)Math.Clamp(Math.Round(255.0 * 0.78 + accent.B * 0.22), 0, 255));
            Color bottomGlass = Color.FromArgb(0x1E,
                (byte)Math.Clamp(Math.Round(255.0 * 0.88 + accent.R * 0.12), 0, 255),
                (byte)Math.Clamp(Math.Round(255.0 * 0.88 + accent.G * 0.12), 0, 255),
                (byte)Math.Clamp(Math.Round(255.0 * 0.88 + accent.B * 0.12), 0, 255));

            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1)
            };
            brush.GradientStops.Add(new GradientStop(topGlass, 0.0));
            brush.GradientStops.Add(new GradientStop(bottomGlass, 1.0));
            brush.Freeze();
            return brush;
        }

        /// <summary>
        /// Creates a frozen vertical <see cref="LinearGradientBrush"/> for a 1px Liquid Glass lens specular border
        /// (<c>#78FFFFFF</c> top -&gt; <c>#2A</c> accent-tinted bottom).
        /// </summary>
        public static LinearGradientBrush CreateLiquidLensBorderBrush(Color accent)
        {
            Color topSpecular = Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF);
            Color bottomAccent = Color.FromArgb(0x2A,
                (byte)Math.Clamp(Math.Round(255.0 * 0.65 + accent.R * 0.35), 0, 255),
                (byte)Math.Clamp(Math.Round(255.0 * 0.65 + accent.G * 0.35), 0, 255),
                (byte)Math.Clamp(Math.Round(255.0 * 0.65 + accent.B * 0.35), 0, 255));

            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1)
            };
            brush.GradientStops.Add(new GradientStop(topSpecular, 0.0));
            brush.GradientStops.Add(new GradientStop(bottomAccent, 1.0));
            brush.Freeze();
            return brush;
        }

        /// <summary>
        /// Creates a frozen horizontal <see cref="LinearGradientBrush"/> for a side-edge reflective rim
        /// (<c>#2EFFFFFF</c> screen edge -&gt; <c>#18FFFFFF</c> mid -&gt; <c>#38FFFFFF</c> outer edge).
        /// </summary>
        public static LinearGradientBrush CreateHorizontalRimBrush(bool leftEdge)
        {
            var brush = new LinearGradientBrush
            {
                StartPoint = leftEdge ? new Point(0, 0) : new Point(1, 0),
                EndPoint = leftEdge ? new Point(1, 0) : new Point(0, 0)
            };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF), 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF), 0.5));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF), 1.0));
            brush.Freeze();
            return brush;
        }
    }
}
