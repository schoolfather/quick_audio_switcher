using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Views
{
    /// <summary>
    /// Minimal (monochrome) look for the expanded panel.
    /// <para>
    /// The panel XAML and its update code are written for the glass style: frosted gradient cards, the default blue
    /// (#4CC2FF) and status colours (green, purple, …) assigned on every refresh. Rather than keep a second copy of
    /// every view, the minimal style walks the panel and swaps those brushes: frosted gradients become a flat 5 % white
    /// card with a hairline, other colours become white at the same transparency. Red and orange stay, because they
    /// carry meaning (muted, microphone in use). The walk runs again after the panel refreshes itself.
    /// </para>
    /// <para>
    /// Every swap remembers the value it replaced, so switching back to glass restores it — unless code has since put
    /// its own value there, which is then left alone.
    /// </para>
    /// </summary>
    public partial class DynamicIslandWindow
    {
        /// <summary>Accent used by the minimal style: near-white, so "active" reads as inverted (white fill, dark text).</summary>
        private static readonly Color MinimalAccentColor = Color.FromRgb(0xF5, 0xF5, 0xF7);

        private static readonly Brush MinimalCardFill = FrozenSolid(0x0D, 0xFF, 0xFF, 0xFF);
        private static readonly Brush MinimalCardEdge = FrozenSolid(0x14, 0xFF, 0xFF, 0xFF);
        // Big sliders carry their icon and percentage inside the bar, so their fill stays see-through.
        private static readonly Brush MinimalSliderFill = FrozenSolid(0x52, 0xFF, 0xFF, 0xFF);

        /// <summary>Fill of sliders whose icon and percentage sit inside the bar (volume, app volume).</summary>
        private Brush InBarSliderFill => IsMinimalStyle ? MinimalSliderFill : _accentBrush;

        private readonly Dictionary<(DependencyObject Target, DependencyProperty Property), (object Original, Brush Applied)> _minimalSwaps = [];
        private readonly Dictionary<Color, Brush> _monoCache = [];
        private bool _minimalSurfacesApplied;

        private static Brush FrozenSolid(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        /// <summary>Switches the panel surfaces between glass and minimal.</summary>
        private void ApplyMinimalSurfaces(bool minimal)
        {
            if (minimal == _minimalSurfacesApplied)
            {
                if (minimal) RefreshMinimalSurfaces();
                return;
            }
            _minimalSurfacesApplied = minimal;
            try
            {
                if (minimal)
                {
                    RefreshMinimalSurfaces();
                }
                else
                {
                    foreach (var ((target, property), (original, applied)) in _minimalSwaps)
                    {
                        if (ReferenceEquals(target.ReadLocalValue(property), applied)) target.SetValue(property, original);
                    }
                    _minimalSwaps.Clear();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private bool _minimalRefreshPending;

        /// <summary>
        /// Called after the panel refreshes its own colours. Several refreshes in one frame collapse into one pass,
        /// which runs before the next render so the glass colours never flash on screen.
        /// </summary>
        private void ScheduleMinimalRefresh()
        {
            if (!IsMinimalStyle || _minimalRefreshPending || _mode != Mode.Panel) return;
            _minimalRefreshPending = true;
            Dispatcher.BeginInvoke(() =>
            {
                _minimalRefreshPending = false;
                RefreshMinimalSurfaces();
            }, System.Windows.Threading.DispatcherPriority.DataBind);
        }

        /// <summary>Re-applies the minimal look after the panel has refreshed its own colours. No-op in the glass style.</summary>
        private void RefreshMinimalSurfaces()
        {
            if (!IsMinimalStyle) return;
            try
            {
                Restyle(PanelPanel, new HashSet<DependencyObject>());
                SetMinimal(CcBrightnessFill, Border.BackgroundProperty, MinimalSliderFill, onlyIfOpaqueLight: false);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void Restyle(DependencyObject node, HashSet<DependencyObject> seen)
        {
            if (!seen.Add(node)) return;

            switch (node)
            {
                case Border border:
                    Swap(border, Border.BackgroundProperty, isFill: true);
                    Swap(border, Border.BorderBrushProperty, isFill: false);
                    break;
                case Panel panel:
                    Swap(panel, Panel.BackgroundProperty, isFill: true);
                    break;
                case TextBlock text:
                    Swap(text, TextBlock.ForegroundProperty, isFill: false);
                    break;
                case Shape shape:
                    Swap(shape, Shape.FillProperty, isFill: true);
                    Swap(shape, Shape.StrokeProperty, isFill: false);
                    break;
                case Control control:
                    Swap(control, Control.ForegroundProperty, isFill: false);
                    Swap(control, Control.BackgroundProperty, isFill: true);
                    Swap(control, Control.BorderBrushProperty, isFill: false);
                    break;
                case Wpf.Ui.Controls.IconElement icon:
                    Swap(icon, Wpf.Ui.Controls.IconElement.ForegroundProperty, isFill: false);
                    break;
            }

            foreach (object child in LogicalTreeHelper.GetChildren(node))
            {
                if (child is DependencyObject d) Restyle(d, seen);
            }
        }

        /// <summary>Replaces a locally-set brush if it is a frosted-glass gradient or a colour the minimal style drops.</summary>
        private void Swap(DependencyObject target, DependencyProperty property, bool isFill)
        {
            object local = target.ReadLocalValue(property);
            if (local is not Brush brush) return; // unset, inherited, bound or resource reference: not ours to touch

            Brush? replacement = brush switch
            {
                _ when IsFrostedGradient(brush) => isFill ? MinimalCardFill : MinimalCardEdge,
                LinearGradientBrush g when HasColouredStop(g) => MonoBrush(MaxAlpha(g)),
                SolidColorBrush s when IsDroppedColour(s.Color) => MonoBrush(s.Color.A),
                _ => null
            };
            if (replacement != null) Record(target, property, local, replacement);
        }

        private void SetMinimal(DependencyObject target, DependencyProperty property, Brush replacement, bool onlyIfOpaqueLight)
        {
            object local = target.ReadLocalValue(property);
            if (local is not Brush brush || ReferenceEquals(brush, replacement)) return;
            // The volume fill turns grey when muted: only replace the normal (white accent) fill.
            if (onlyIfOpaqueLight && !(brush is SolidColorBrush s && s.Color.A == 0xFF && s.Color.R > 0xE0 && s.Color.G > 0xE0 && s.Color.B > 0xE0))
            {
                return;
            }
            Record(target, property, local, replacement);
        }

        private void Record(DependencyObject target, DependencyProperty property, object current, Brush replacement)
        {
            var key = (target, property);
            // Keep the first original unless code has assigned a newer value since our last swap.
            if (!_minimalSwaps.TryGetValue(key, out var entry) || !ReferenceEquals(current, entry.Applied))
            {
                _minimalSwaps[key] = (current, replacement);
            }
            target.SetValue(property, replacement);
        }

        private Brush MonoBrush(byte alpha)
        {
            var c = Color.FromArgb(alpha, MinimalAccentColor.R, MinimalAccentColor.G, MinimalAccentColor.B);
            if (!_monoCache.TryGetValue(c, out var brush))
            {
                brush = FrozenSolid(c.A, c.R, c.G, c.B);
                _monoCache[c] = brush;
            }
            return brush;
        }

        /// <summary>A linear gradient made only of translucent white stops: the frosted cards of the glass style.</summary>
        private static bool IsFrostedGradient(Brush brush)
        {
            if (brush is not LinearGradientBrush gradient || gradient.GradientStops.Count == 0) return false;
            foreach (var stop in gradient.GradientStops)
            {
                var c = stop.Color;
                if (c.R < 0xF0 || c.G < 0xF0 || c.B < 0xF0 || c.A > 0x48) return false;
            }
            return true;
        }

        private static bool HasColouredStop(LinearGradientBrush gradient)
        {
            foreach (var stop in gradient.GradientStops)
            {
                if (Saturation(stop.Color) > 0.25 && stop.Color.A > 0x10) return true;
            }
            return false;
        }

        private static byte MaxAlpha(LinearGradientBrush gradient)
        {
            byte a = 0;
            foreach (var stop in gradient.GradientStops) a = Math.Max(a, stop.Color.A);
            return a;
        }

        /// <summary>Saturated colours are dropped, except reds and oranges (muted / microphone-in-use warnings).</summary>
        private static bool IsDroppedColour(Color c)
        {
            if (c.A <= 0x08 || Saturation(c) <= 0.25) return false;
            double hue = Hue(c);
            bool warm = hue < 50 || hue > 330; // also keeps the gold Pro badges
            return !warm;
        }

        private static double Saturation(Color c)
        {
            double max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0;
            double min = Math.Min(c.R, Math.Min(c.G, c.B)) / 255.0;
            return max <= 0 ? 0 : (max - min) / max;
        }

        private static double Hue(Color c)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            double d = max - min;
            if (d <= 0) return 0;
            double h = max == r ? (g - b) / d % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            h *= 60;
            return h < 0 ? h + 360 : h;
        }
    }
}
