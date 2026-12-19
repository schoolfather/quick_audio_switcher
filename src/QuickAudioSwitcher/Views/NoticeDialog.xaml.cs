using QuickAudioSwitcher.Localization;
using QuickAudioSwitcher.Services;
using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Wpf.Ui.Controls;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace QuickAudioSwitcher.Views
{
    /// <summary>What a <see cref="NoticeDialog"/> shows. The button set follows <see cref="MessageBoxButton"/>.</summary>
    public sealed class DialogOptions
    {
        public string Title { get; init; } = "";
        public string Message { get; init; } = "";
        public MessageBoxButton Buttons { get; init; } = MessageBoxButton.OK;
        public MessageBoxImage Image { get; init; } = MessageBoxImage.Information;
        /// <summary>Overrides the icon that <see cref="Image"/> would pick (for example a crown for the trial offer).</summary>
        public SymbolRegular? Icon { get; init; }
        /// <summary>Custom captions ("Keep it on" / "Turn off"); the defaults are OK / Yes / No / Cancel.</summary>
        public string? PrimaryText { get; init; }
        public string? SecondaryText { get; init; }
        public string? CancelText { get; init; }
    }

    /// <summary>
    /// A macOS Sequoia Glassmorphism dialog used instead of the plain Windows MessageBox so notices look
    /// like part of the app in both themes and both languages. Enter = primary button, Esc = the "no / cancel" answer.
    /// </summary>
    public partial class NoticeDialog : Window
    {
        private readonly DialogOptions _options;
        private readonly MessageBoxResult _primary;
        private readonly MessageBoxResult _secondary;
        private readonly MessageBoxResult _cancel;

        /// <summary>The answer, in <see cref="MessageBox"/> terms. Closing the window any other way counts as Esc.</summary>
        public MessageBoxResult Result { get; private set; }

        public NoticeDialog(DialogOptions options)
        {
            _options = options;
            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();

            Title = string.IsNullOrWhiteSpace(options.Title) ? "SoundBar Beta" : options.Title;
            TitleText.Text = Title;
            MessageText.Text = options.Message;
            TitleText.Visibility = string.IsNullOrWhiteSpace(options.Title) ? Visibility.Collapsed : Visibility.Visible;

            ApplyIcon(options);

            switch (options.Buttons)
            {
                case MessageBoxButton.OKCancel:
                    (_primary, _secondary, _cancel) = (MessageBoxResult.OK, MessageBoxResult.Cancel, MessageBoxResult.Cancel);
                    BtnPrimary.Content = options.PrimaryText ?? Loc.Get("Common_OK");
                    BtnSecondary.Content = options.SecondaryText ?? Loc.Get("Common_Cancel");
                    BtnCancel.Visibility = Visibility.Collapsed;
                    break;
                case MessageBoxButton.YesNo:
                    (_primary, _secondary, _cancel) = (MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.No);
                    BtnPrimary.Content = options.PrimaryText ?? Loc.Get("Common_Yes");
                    BtnSecondary.Content = options.SecondaryText ?? Loc.Get("Common_No");
                    BtnCancel.Visibility = Visibility.Collapsed;
                    break;
                case MessageBoxButton.YesNoCancel:
                    (_primary, _secondary, _cancel) = (MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel);
                    BtnPrimary.Content = options.PrimaryText ?? Loc.Get("Common_Yes");
                    BtnSecondary.Content = options.SecondaryText ?? Loc.Get("Common_No");
                    BtnCancel.Content = options.CancelText ?? Loc.Get("Common_Cancel");
                    break;
                default:
                    (_primary, _secondary, _cancel) = (MessageBoxResult.OK, MessageBoxResult.OK, MessageBoxResult.OK);
                    BtnPrimary.Content = options.PrimaryText ?? Loc.Get("Common_OK");
                    BtnSecondary.Visibility = Visibility.Collapsed;
                    BtnCancel.Visibility = Visibility.Collapsed;
                    break;
            }
            Result = _cancel;

            Loaded += (_, _) => ApplyBackdrop();
            SizeChanged += (_, _) => ApplyBackdrop();
            ThemeManager.ThemeChanged += OnThemeChanged;
            Closed += (_, _) => ThemeManager.ThemeChanged -= OnThemeChanged;

            // Drag by the card, close with Esc.
            MouseDown += (_, e) =>
            {
                if (e.ChangedButton == MouseButton.Left && e.OriginalSource is not System.Windows.Controls.Primitives.ButtonBase)
                {
                    try { DragMove(); } catch { }
                }
            };
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { Result = _cancel; Close(); e.Handled = true; }
            };
        }

        private void OnThemeChanged(object? sender, bool isDark)
        {
            Dispatcher.BeginInvoke(() =>
            {
                ApplyBackdrop();
                ApplyIcon(_options);
            });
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

        private void ApplyIcon(DialogOptions o)
        {
            (SymbolRegular symbol, string toneKey) = o.Image switch
            {
                MessageBoxImage.Error => (SymbolRegular.ErrorCircle24, "SystemFillColorCriticalBrush"),
                MessageBoxImage.Warning => (SymbolRegular.Warning24, "SystemFillColorCautionBrush"),
                MessageBoxImage.Question => (SymbolRegular.QuestionCircle24, "MacGlassAccentBrush"),
                _ => (SymbolRegular.Info24, "MacGlassAccentBrush"),
            };
            IconSymbol.Symbol = o.Icon ?? symbol;

            var tone = TryFindResource(toneKey) as SolidColorBrush ?? new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF));
            IconSymbol.Foreground = tone;
            // A soft tint of the same colour behind the icon.
            var tint = new SolidColorBrush(tone.Color) { Opacity = 0.16 };
            tint.Freeze();
            IconBadge.Background = tint;
        }

        private void OnPrimaryClicked(object sender, RoutedEventArgs e) { Result = _primary; Close(); }
        private void OnSecondaryClicked(object sender, RoutedEventArgs e) { Result = _secondary; Close(); }
        private void OnCancelClicked(object sender, RoutedEventArgs e) { Result = _cancel; Close(); }
    }
}
