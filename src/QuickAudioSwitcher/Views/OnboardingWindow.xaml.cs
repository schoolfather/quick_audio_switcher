using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.Ui;
using QuickAudioSwitcher.Localization;
using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.ViewModels;
using QuickAudioSwitcher.Views.Controls;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace QuickAudioSwitcher.Views
{
    /// <summary>
    /// Crisp 2-step Dark Cyan first-run onboarding for SoundBar v6.1:
    /// (1) Instant Language picker + prominent Start-with-Windows toggle,
    /// (2) Pick favorite Output &amp; Input devices.
    /// Completing or closing it marks onboarding as done.
    /// </summary>
    public partial class OnboardingWindow : Window
    {
        private const int TotalSteps = 2;

        private readonly SettingsManager _settingsManager;
        private readonly IStartupService? _startupService;
        private readonly IAudioDeviceService? _deviceService;
        private readonly OnboardingViewModel _vm;
        private int _step = 1;
        private bool _startTourOnClose;
        private bool _suppressStartupEvents;

        public event Action? DemoFlyoutOsdRequested;
        public event Action? HotkeyChanged;
        public event Action? StartTourRequested;

        public OnboardingWindow(
            SettingsManager settingsManager,
            IStartupService? startupService = null,
            ILicenseService? licenseService = null,
            IAudioDeviceService? deviceService = null)
        {
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _startupService = startupService;
            _deviceService = deviceService;

            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();

            _vm = new OnboardingViewModel(_settingsManager, () => HotkeyChanged?.Invoke());
            DataContext = _vm;

            ThemeManager.ThemeChanged += OnThemeChanged;
            Loaded += OnWindowLoaded;
            SizeChanged += (_, _) => ApplyBackdrop();
            SyncWelcomeChoices();
            ShowStep(1);
        }

        private void SyncWelcomeChoices()
        {
            var general = _settingsManager.CurrentSettings.General;
            string activeCulture = Loc.Instance.Culture.Name;
            string lang = !string.IsNullOrWhiteSpace(activeCulture)
                && !string.Equals(activeCulture, "iv", StringComparison.OrdinalIgnoreCase)
                ? activeCulture
                : (general.Language ?? "en-US");

            if (string.Equals(lang, "auto", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(lang))
            {
                lang = !string.IsNullOrWhiteSpace(general.Language)
                    && !string.Equals(general.Language, "auto", StringComparison.OrdinalIgnoreCase)
                    ? general.Language
                    : "en-US";
            }

            bool isVi = lang.StartsWith("vi", StringComparison.OrdinalIgnoreCase);
            bool isDe = lang.StartsWith("de", StringComparison.OrdinalIgnoreCase);
            bool isPt = lang.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
            bool isEn = !isVi && !isDe && !isPt;

            RadLangEn.IsChecked = isEn;
            RadLangVi.IsChecked = isVi;
            RadLangDe.IsChecked = isDe;
            RadLangPtBr.IsChecked = isPt;

            _suppressStartupEvents = true;
            try
            {
                ChkStartWithWindows.IsChecked = general.StartWithWindows;
            }
            finally
            {
                _suppressStartupEvents = false;
            }
        }

        private void OnLanguageSelected(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement fe || fe.Tag is not string lang) return;
            var settings = _settingsManager.CurrentSettings;
            if (!string.Equals(settings.General.Language, lang, StringComparison.OrdinalIgnoreCase))
            {
                settings.General.Language = lang;
                Loc.Instance.SetLanguage(lang);
                TxtStepCounter.Text = Loc.Format("Onboarding_StepIndicatorFormat", _step, TotalSteps);
                UiMotionHelper.PlayUiSound(UiSound.Tap, settings);
                _ = _settingsManager.SaveSettingsAsync(settings);
            }
        }

        private async void OnStartWithWindowsToggled(object sender, RoutedEventArgs e)
        {
            if (_suppressStartupEvents) return;
            bool enable = ChkStartWithWindows.IsChecked == true;
            var settings = _settingsManager.CurrentSettings;
            settings.General.StartWithWindows = enable;
            _ = _settingsManager.SaveSettingsAsync(settings);

            if (_startupService == null) return;
            try
            {
                if (enable)
                {
                    await _startupService.RequestEnableAsync().ConfigureAwait(false);
                }
                else
                {
                    await _startupService.DisableAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void ApplyBackdrop()
        {
            if (!IsLoaded) return;
            WindowBackdropHelper.ApplyStandardRoundedCorners(this);
        }

        private async void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            ApplyBackdrop();
            try
            {
                if (_startupService != null)
                {
                    bool enabled = StoreLicenseService.IsRunningPackaged()
                        ? (await _startupService.GetStateAsync()) is StartupActivationState.Enabled or StartupActivationState.EnabledByPolicy
                        : _startupService.IsStartWithWindowsEnabled();
                    _suppressStartupEvents = true;
                    try
                    {
                        ChkStartWithWindows.IsChecked = enabled;
                    }
                    finally
                    {
                        _suppressStartupEvents = false;
                    }
                }
                await LoadAudioDevicesAsync();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Onboarding] OnWindowLoaded failed", ex);
            }
        }

        private async Task LoadAudioDevicesAsync()
        {
            if (_deviceService == null)
            {
                EmptyDevicesBanner.Visibility = Visibility.Visible;
                EmptyInputDevicesBanner.Visibility = Visibility.Visible;
                return;
            }

            try
            {
                var (renders, captures) = await Task.Run(() => (
                    _deviceService.GetActiveDevices(EDataFlow.eRender),
                    _deviceService.GetActiveDevices(EDataFlow.eCapture)));

                var settings = _settingsManager.CurrentSettings;
                var hidden = settings.Devices.HiddenDeviceIds;
                var favRenders = new HashSet<string>(settings.Devices.FavoriteRenderDeviceIds, StringComparer.OrdinalIgnoreCase);
                var favCaptures = new HashSet<string>(settings.Devices.FavoriteCaptureDeviceIds, StringComparer.OrdinalIgnoreCase);

                _vm.OutputDevices.Clear();
                foreach (var dev in renders.Where(d => !d.IsHidden && !hidden.Contains(d.Id)))
                {
                    _vm.OutputDevices.Add(new OnboardingDeviceItem(
                        dev.Id,
                        dev.DisplayName,
                        EDataFlow.eRender,
                        dev.IsBluetooth,
                        favRenders.Contains(dev.Id)));
                }
                EmptyDevicesBanner.Visibility = _vm.OutputDevices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                _vm.InputDevices.Clear();
                foreach (var dev in captures.Where(d => !d.IsHidden && !hidden.Contains(d.Id)))
                {
                    _vm.InputDevices.Add(new OnboardingDeviceItem(
                        dev.Id,
                        dev.DisplayName,
                        EDataFlow.eCapture,
                        dev.IsBluetooth,
                        favCaptures.Contains(dev.Id)));
                }
                EmptyInputDevicesBanner.Visibility = _vm.InputDevices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Onboarding] Failed to load audio devices", ex);
                EmptyDevicesBanner.Visibility = Visibility.Visible;
                EmptyInputDevicesBanner.Visibility = Visibility.Visible;
            }
        }

        /// <summary>Jump straight to a step (1..2) with directional horizontal slide.</summary>
        public void ShowStep(int step)
        {
            int previousStep = _step;
            _step = Math.Clamp(step, 1, TotalSteps);
            bool movingForward = _step >= previousStep;

            Step1.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
            Step2.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;

            BtnBack.Visibility = _step == 1 ? Visibility.Hidden : Visibility.Visible;
            BtnSkipTour.Visibility = _step == TotalSteps ? Visibility.Visible : Visibility.Collapsed;
            Loc.Bind(BtnNext, ContentProperty, _step == TotalSteps ? "Onboarding_Finish" : "Onboarding_Next");
            TxtStepCounter.Text = Loc.Format("Onboarding_StepIndicatorFormat", _step, TotalSteps);

            UpdateStepDots();

            if (IsLoaded && StepHost != null)
            {
                UiMotionHelper.PlayUiSound(UiSound.Tap, _settingsManager.CurrentSettings);
                UiMotionHelper.AnimateFade(
                    StepHost,
                    toOpacity: 1.0,
                    durationMs: 185,
                    fromOpacity: 0.18,
                    general: _settingsManager.CurrentSettings.General);
                UiMotionHelper.AnimateSlideX(
                    StepSlideTransform,
                    toX: 0,
                    durationMs: 220,
                    fromX: movingForward ? 28.0 : -28.0,
                    useSpring: true,
                    general: _settingsManager.CurrentSettings.General);
            }
        }

        private void OnThemeChanged(object? sender, bool isDark)
        {
            Dispatcher.BeginInvoke(() =>
            {
                ApplyBackdrop();
                UpdateStepDots();
            });
        }

        private void UpdateStepDots()
        {
            var on = (TryFindResource("SbAccentBrush") as Brush)
                ?? new SolidColorBrush(Color.FromRgb(0x22, 0xD3, 0xEE));
            var off = (TryFindResource("SbCardBorderBrush") as Brush)
                ?? new SolidColorBrush(Color.FromRgb(0x21, 0x29, 0x36));
            foreach (var (dot, index) in new[] { (Dot1, 1), (Dot2, 2) })
            {
                dot.Background = index == _step ? on : off;
                double targetW = index == _step ? 18 : 7;
                if (IsLoaded)
                {
                    UiMotionHelper.AnimateWidth(dot, targetW, durationMs: 200, useSpring: true, general: _settingsManager.CurrentSettings.General);
                }
                else
                {
                    dot.Width = targetW;
                }
            }
        }

        private void ToggleFavorite(OnboardingDeviceItem? item)
        {
            if (item == null) return;
            item.IsFavorite = !item.IsFavorite;

            var list = item.DataFlow == EDataFlow.eCapture
                ? _settingsManager.CurrentSettings.Devices.FavoriteCaptureDeviceIds
                : _settingsManager.CurrentSettings.Devices.FavoriteRenderDeviceIds;

            list.RemoveAll(id => string.Equals(id, item.Id, StringComparison.OrdinalIgnoreCase));
            if (item.IsFavorite)
            {
                list.Add(item.Id);
            }
            _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
        }

        private void OnToggleFavoriteClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is OnboardingDeviceItem item)
            {
                ToggleFavorite(item);
                e.Handled = true;
            }
        }

        private void OnDeviceRowClicked(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is OnboardingDeviceItem item)
            {
                ToggleFavorite(item);
            }
        }

        private void OnDemoFlyoutOsdClick(object sender, RoutedEventArgs e) =>
            DemoFlyoutOsdRequested?.Invoke();

        private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();

        private void OnBack(object sender, RoutedEventArgs e) => ShowStep(_step - 1);

        private void OnSkipTourClick(object sender, RoutedEventArgs e)
        {
            _startTourOnClose = false;
            var settings = _settingsManager.CurrentSettings;
            settings.General.HasCompletedFlyoutTour = true;
            Close();
        }

        private void OnNext(object sender, RoutedEventArgs e)
        {
            if (_step < TotalSteps)
            {
                ShowStep(_step + 1);
                return;
            }

            _startTourOnClose = true;
            Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            ThemeManager.ThemeChanged -= OnThemeChanged;
            var settings = _settingsManager.CurrentSettings;
            settings.General.HasCompletedOnboarding = true;
            _settingsManager.SaveSettings(settings);
            base.OnClosed(e);
            if (_startTourOnClose)
            {
                StartTourRequested?.Invoke();
            }
        }

        private void OnDragWindow(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;

            var dep = e.OriginalSource as DependencyObject;
            while (dep != null)
            {
                if (dep is System.Windows.Controls.Primitives.ButtonBase
                    or ComboBox
                    or HotKeyRecorderControl
                    or ScrollViewer)
                    return;
                dep = dep is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(dep)
                    : LogicalTreeHelper.GetParent(dep);
            }

            try { DragMove(); }
            catch (InvalidOperationException ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private sealed class OnboardingViewModel : INotifyPropertyChanged
        {
            private readonly SettingsManager _settingsManager;
            private readonly Action _onHotkeyChanged;
            private HotkeyBinding? _cycleOutputHotkey;
            private bool _hasHotkeyConflict;
            private string? _hotkeyConflictDetail;

            public ObservableCollection<OnboardingDeviceItem> OutputDevices { get; } = [];
            public ObservableCollection<OnboardingDeviceItem> InputDevices { get; } = [];

            public bool HasHotkeyConflict
            {
                get => _hasHotkeyConflict;
                private set
                {
                    if (_hasHotkeyConflict == value) return;
                    _hasHotkeyConflict = value;
                    OnPropertyChanged();
                }
            }

            public string? HotkeyConflictDetail
            {
                get => _hotkeyConflictDetail;
                private set
                {
                    if (_hotkeyConflictDetail == value) return;
                    _hotkeyConflictDetail = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(HasHotkeyConflictDetail));
                }
            }

            public bool HasHotkeyConflictDetail => !string.IsNullOrWhiteSpace(HotkeyConflictDetail);

            public HotkeyBinding? CycleOutputHotkey
            {
                get => _cycleOutputHotkey;
                set
                {
                    if (Equals(_cycleOutputHotkey, value)) return;
                    _cycleOutputHotkey = value;
                    if (value != null)
                    {
                        _settingsManager.CurrentSettings.Hotkeys.CycleOutputDevices = value;
                    }
                    else
                    {
                        _settingsManager.CurrentSettings.Hotkeys.CycleOutputDevices =
                            _settingsManager.CurrentSettings.Hotkeys.CycleOutputDevices with { Enabled = false };
                    }
                    EvaluateHotkeyConflict(value);
                    OnPropertyChanged();
                    _onHotkeyChanged();
                }
            }

            public IEnumerable<HotkeyBinding> ExistingHotkeys
            {
                get
                {
                    var h = _settingsManager.CurrentSettings.Hotkeys;
                    var list = new List<HotkeyBinding>();
                    if (h.OpenFlyout != null) list.Add(h.OpenFlyout);
                    if (h.CycleFavoriteOutputDevices != null) list.Add(h.CycleFavoriteOutputDevices);
                    if (h.CycleInputDevices != null) list.Add(h.CycleInputDevices);
                    if (h.ToggleGlobalMicMute != null) list.Add(h.ToggleGlobalMicMute);
                    if (h.ToggleMasterMute != null) list.Add(h.ToggleMasterMute);
                    if (h.SwapPreviousPlayback != null) list.Add(h.SwapPreviousPlayback);
                    if (h.GameChatPriority != null) list.Add(h.GameChatPriority);
                    if (h.ToggleSelectedMedia != null) list.Add(h.ToggleSelectedMedia);
                    return list;
                }
            }

            public OnboardingViewModel(SettingsManager settingsManager, Action onHotkeyChanged)
            {
                _settingsManager = settingsManager;
                _onHotkeyChanged = onHotkeyChanged;
                _cycleOutputHotkey = _settingsManager.CurrentSettings.Hotkeys.CycleOutputDevices;
                EvaluateHotkeyConflict(_cycleOutputHotkey);
            }

            private void EvaluateHotkeyConflict(HotkeyBinding? candidate)
            {
                if (candidate == null || !candidate.Enabled || string.IsNullOrWhiteSpace(candidate.Key))
                {
                    HasHotkeyConflict = false;
                    HotkeyConflictDetail = null;
                    return;
                }

                if (!HotkeyHelper.ValidateModifiers(candidate.Key, candidate.Modifiers ?? [], true, out var valError))
                {
                    HasHotkeyConflict = true;
                    HotkeyConflictDetail = valError;
                    return;
                }

                if (HotkeyHelper.CheckConflict(candidate, ExistingHotkeys, out var conflictMsg))
                {
                    HasHotkeyConflict = true;
                    HotkeyConflictDetail = conflictMsg;
                    return;
                }

                HasHotkeyConflict = false;
                HotkeyConflictDetail = null;
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            private void OnPropertyChanged([CallerMemberName] string? name = null) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        public sealed class OnboardingDeviceItem : INotifyPropertyChanged
        {
            private static readonly Brush FavoriteBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
            private static readonly Brush UnfavoriteBrush = new SolidColorBrush(Color.FromRgb(0x8E, 0x8E, 0x93));

            private bool _isFavorite;

            public string Id { get; }
            public string DisplayName { get; }
            public EDataFlow DataFlow { get; }
            public SymbolRegular DeviceIcon { get; }

            public bool IsFavorite
            {
                get => _isFavorite;
                set
                {
                    if (_isFavorite == value) return;
                    _isFavorite = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(StarBrush));
                }
            }

            public Brush StarBrush => _isFavorite ? FavoriteBrush : UnfavoriteBrush;

            public OnboardingDeviceItem(string id, string displayName, EDataFlow dataFlow, bool isBluetooth, bool isFavorite)
            {
                Id = id;
                DisplayName = displayName;
                DataFlow = dataFlow;
                DeviceIcon = dataFlow == EDataFlow.eCapture
                    ? SymbolRegular.Mic24
                    : (isBluetooth ? SymbolRegular.Headphones24 : SymbolRegular.Speaker224);
                _isFavorite = isFavorite;
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            private void OnPropertyChanged([CallerMemberName] string? name = null) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
