using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services.Ui;

namespace QuickAudioSwitcher.Services
{
    /// <summary>
    /// Centralized spring/cubic-ease motion helpers for SoundBar v5.4.0.0.
    /// Respects OS and app Reduced Motion preferences via <see cref="WindowBackdropHelper.ShouldReduceMotion"/>.
    /// </summary>
    public static class UiMotionHelper
    {
        private static readonly CubicEase DefaultEaseOut = CreateFrozenCubicEase(EasingMode.EaseOut);
        private static readonly CubicEase DefaultEaseIn = CreateFrozenCubicEase(EasingMode.EaseIn);
        private static readonly BackEase GentleSpringEase = CreateFrozenBackEase(0.32, EasingMode.EaseOut);

        private static CubicEase CreateFrozenCubicEase(EasingMode mode)
        {
            var ease = new CubicEase { EasingMode = mode };
            ease.Freeze();
            return ease;
        }

        private static BackEase CreateFrozenBackEase(double amplitude, EasingMode mode)
        {
            var ease = new BackEase { Amplitude = amplitude, EasingMode = mode };
            ease.Freeze();
            return ease;
        }

        public static bool ShouldReduceMotion(GeneralSettings? general = null) =>
            WindowBackdropHelper.ShouldReduceMotion(general);

        /// <summary>
        /// Plays a subtle UI sound only when <see cref="GeneralSettings.EnableUiSounds"/> is enabled.
        /// </summary>
        public static void PlayUiSound(UiSound sound, AppSettings? settings = null)
        {
            var general = settings?.General ?? App.Settings?.General;
            if (general != null && !general.EnableUiSounds)
            {
                return;
            }

            UiSounds.Play(sound);
        }

        public static void AnimateFade(
            UIElement element,
            double toOpacity,
            double durationMs = 150,
            double? fromOpacity = null,
            bool easeIn = false,
            GeneralSettings? general = null,
            Action? completed = null)
        {
            if (element == null) return;

            bool reduce = ShouldReduceMotion(general);
            double effectiveMs = reduce ? Math.Min(durationMs, 80) : durationMs;
            var anim = fromOpacity.HasValue
                ? new DoubleAnimation(fromOpacity.Value, toOpacity, TimeSpan.FromMilliseconds(effectiveMs))
                : new DoubleAnimation(toOpacity, TimeSpan.FromMilliseconds(effectiveMs));
            anim.EasingFunction = easeIn ? DefaultEaseIn : DefaultEaseOut;

            if (completed != null)
            {
                anim.Completed += (_, _) => completed();
            }

            element.BeginAnimation(UIElement.OpacityProperty, anim, HandoffBehavior.SnapshotAndReplace);
        }

        public static void AnimateSlideY(
            TranslateTransform transform,
            double toY,
            double durationMs = 180,
            double? fromY = null,
            bool useSpring = true,
            GeneralSettings? general = null,
            Action? completed = null)
        {
            if (transform == null) return;

            if (ShouldReduceMotion(general))
            {
                transform.BeginAnimation(TranslateTransform.YProperty, null);
                transform.Y = toY;
                completed?.Invoke();
                return;
            }

            var anim = fromY.HasValue
                ? new DoubleAnimation(fromY.Value, toY, TimeSpan.FromMilliseconds(durationMs))
                : new DoubleAnimation(toY, TimeSpan.FromMilliseconds(durationMs));
            anim.EasingFunction = useSpring ? GentleSpringEase : DefaultEaseOut;

            if (completed != null)
            {
                anim.Completed += (_, _) => completed();
            }

            transform.BeginAnimation(TranslateTransform.YProperty, anim, HandoffBehavior.SnapshotAndReplace);
        }

        public static void AnimateSlideX(
            TranslateTransform transform,
            double toX,
            double durationMs = 190,
            double? fromX = null,
            bool useSpring = true,
            GeneralSettings? general = null,
            Action? completed = null)
        {
            if (transform == null) return;

            if (ShouldReduceMotion(general))
            {
                transform.BeginAnimation(TranslateTransform.XProperty, null);
                transform.X = toX;
                completed?.Invoke();
                return;
            }

            var anim = fromX.HasValue
                ? new DoubleAnimation(fromX.Value, toX, TimeSpan.FromMilliseconds(durationMs))
                : new DoubleAnimation(toX, TimeSpan.FromMilliseconds(durationMs));
            anim.EasingFunction = useSpring ? GentleSpringEase : DefaultEaseOut;

            if (completed != null)
            {
                anim.Completed += (_, _) => completed();
            }

            transform.BeginAnimation(TranslateTransform.XProperty, anim, HandoffBehavior.SnapshotAndReplace);
        }

        public static void AnimateScaleAndFade(
            UIElement element,
            double fromScale,
            double toScale,
            double fromOpacity,
            double toOpacity,
            double fromY,
            double toY,
            double durationMs = 185,
            bool useSpring = true,
            bool easeIn = false,
            GeneralSettings? general = null,
            Action? completed = null)
        {
            if (element == null) return;

            bool reduce = ShouldReduceMotion(general);
            if (reduce)
            {
                element.RenderTransform = null;
                AnimateFade(element, toOpacity, Math.Min(durationMs, 80), fromOpacity, easeIn, general, completed);
                return;
            }

            var scale = new ScaleTransform(fromScale, fromScale);
            var translate = new TranslateTransform(0, fromY);
            var group = new TransformGroup();
            group.Children.Add(scale);
            group.Children.Add(translate);

            element.RenderTransformOrigin = new Point(0.5, fromY >= 0 ? 1.0 : 0.0);
            element.RenderTransform = group;

            var dur = TimeSpan.FromMilliseconds(durationMs);
            IEasingFunction motionEase = easeIn ? DefaultEaseIn : (useSpring ? GentleSpringEase : DefaultEaseOut);
            IEasingFunction fadeEase = easeIn ? DefaultEaseIn : DefaultEaseOut;

            var scaleAnim = new DoubleAnimation(fromScale, toScale, dur) { EasingFunction = motionEase };
            var yAnim = new DoubleAnimation(fromY, toY, dur) { EasingFunction = motionEase };
            var fadeAnim = new DoubleAnimation(fromOpacity, toOpacity, dur) { EasingFunction = fadeEase };

            if (completed != null)
            {
                fadeAnim.Completed += (_, _) => completed();
            }

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
            translate.BeginAnimation(TranslateTransform.YProperty, yAnim);
            element.BeginAnimation(UIElement.OpacityProperty, fadeAnim, HandoffBehavior.SnapshotAndReplace);
        }

        public static void AnimateWidth(
            FrameworkElement element,
            double toWidth,
            double durationMs = 180,
            bool useSpring = true,
            GeneralSettings? general = null)
        {
            if (element == null) return;

            if (ShouldReduceMotion(general))
            {
                element.BeginAnimation(FrameworkElement.WidthProperty, null);
                element.Width = toWidth;
                return;
            }

            double fromWidth = double.IsNaN(element.Width) ? element.ActualWidth : element.Width;
            var anim = new DoubleAnimation(fromWidth, toWidth, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = useSpring ? GentleSpringEase : DefaultEaseOut
            };
            element.BeginAnimation(FrameworkElement.WidthProperty, anim, HandoffBehavior.SnapshotAndReplace);
        }
    }
}
