using System;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using QuickAudioSwitcher.Localization;
using QuickAudioSwitcher.Services;

namespace QuickAudioSwitcher.Views
{
    public partial class StartupSplashWindow : Window
    {
        private readonly DispatcherTimer _closeTimer;
        private bool _closing;

        public StartupSplashWindow()
        {
            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();

            var ver = Assembly.GetExecutingAssembly().GetName().Version;
            TxtVersion.Text = ver != null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "v5.2.0";
            TxtTagline.Text = Loc.Get("Splash_Tagline");

            _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1250) };
            _closeTimer.Tick += (_, _) => FadeOutAndClose();

            Loaded += OnLoaded;
            ThemeManager.ThemeChanged += OnThemeChanged;
            Closed += (_, _) => ThemeManager.ThemeChanged -= OnThemeChanged;
        }

        private void OnThemeChanged(object? sender, bool isDark)
        {
            Dispatcher.BeginInvoke(ApplyBackdrop);
        }

        private void ApplyBackdrop()
        {
            if (!IsLoaded) return;

            bool enableBlur = !WindowBackdropHelper.ShouldReduceTransparency();
            WindowBackdropHelper.ApplyGlassBackdrop(
                this,
                enableBlur,
                cornerRadiusDip: 18.0,
                abgrTintColor: WindowBackdropHelper.GetLiquidGlassAcrylicTint(
                    ThemeManager.IsDarkTheme,
                    ThemeManager.IsTintedLiquidGlass));
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            ApplyBackdrop();

            bool reduceMotion = WindowBackdropHelper.ShouldReduceMotion();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            CardRoot.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(reduceMotion ? 80 : 200)) { EasingFunction = ease });
            if (reduceMotion)
            {
                CardScale.ScaleX = 1.0;
                CardScale.ScaleY = 1.0;
            }
            else
            {
                CardScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
                CardScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            }

            double barWidth = ProgressTrack.ActualWidth > 0 ? ProgressTrack.ActualWidth : Math.Max(200, ActualWidth - 44);
            ProgressFill.BeginAnimation(WidthProperty, new DoubleAnimation(0, barWidth, TimeSpan.FromMilliseconds(1180)) { EasingFunction = ease });

            _closeTimer.Start();
        }

        private void OnDismissClicked(object sender, MouseButtonEventArgs e) => FadeOutAndClose();

        private void FadeOutAndClose()
        {
            if (_closing) return;
            _closing = true;
            _closeTimer.Stop();

            int fadeMs = WindowBackdropHelper.ShouldReduceMotion() ? 80 : 220;
            var fadeOut = new DoubleAnimation(CardRoot.Opacity, 0, TimeSpan.FromMilliseconds(fadeMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            fadeOut.Completed += (_, _) =>
            {
                try { Close(); } catch { }
            };
            CardRoot.BeginAnimation(OpacityProperty, fadeOut);
        }

        public static void ShowBrief()
        {
            try
            {
                var splash = new StartupSplashWindow();
                splash.Show();
            }
            catch (Exception ex)
            {
                QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }
    }
}
