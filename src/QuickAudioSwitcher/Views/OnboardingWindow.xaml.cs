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
using QuickAudioSwitcher.Localization;
using QuickAudioSwitcher.ViewModels;
using QuickAudioSwitcher.Views.Controls;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace QuickAudioSwitcher.Views
{
    /// <summary>
    /// Crisp 3-step first-run onboarding:
    /// (1) Choose favorite Output &amp; Input devices,
    /// (2) Set/confirm global favorite-cycle hotkey (default Ctrl+Alt+Q) with conflict detection,
    /// (3) Try expanding the Dynamic Island notch &amp; learn where the bottom-right Flyout lives.
    /// Completing or closing it marks onboarding as done.
    /// </summary>
    public partial class OnboardingWindow : Window
    {
        private const int TotalSteps = 3;

        private readonly SettingsManager _settingsManager;
        private readonly IAudioDeviceService? _deviceService;
        private readonly OnboardingViewModel _vm;
        private int _step = 1;

        public event Action? DemoDynamicIslandRequested;
        public event Action? HotkeyChanged;

        public OnboardingWindow(
            SettingsManager settingsManager,
            IStartupService? startupService = null,
            ILicenseService? licenseService = null,
            IAudioDeviceService? deviceService = null)
        {
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _deviceService = deviceService;

            QuickAudioSwitcher.Themes.ThemeResources.EnsureLoaded(this);
            InitializeComponent();

            _vm = new OnboardingViewModel(_settingsManager, () => HotkeyChanged?.Invoke());
            DataContext = _vm;

            Loaded += OnWindowLoaded;
            ShowStep(1);
        }

        private async void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            await LoadAudioDevicesAsync();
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

        /// <summary>Jump straight to a step (1..3).</summary>
        public void ShowStep(int step)
        {
            _step = Math.Clamp(step, 1, TotalSteps);
            Step1.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
            Step2.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
            Step3.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;

            BtnBack.Visibility = _step == 1 ? Visibility.Hidden : Visibility.Visible;
            Loc.Bind(BtnNext, ContentProperty, _step == TotalSteps ? "Onboarding_Finish" : "Onboarding_Next");
            TxtStepCounter.Text = Loc.Format("Onboarding_StepIndicatorFormat", _step, TotalSteps);

            var on = new SolidColorBrush(Color.FromRgb(56, 189, 248));
            var off = new SolidColorBrush(Color.FromArgb(64, 255, 255, 255));
            foreach (var (dot, index) in new[] { (Dot1, 1), (Dot2, 2), (Dot3, 3) })
            {
                dot.Fill = index == _step ? on : off;
                dot.Width = index == _step ? 18 : 8;
            }

            if (IsLoaded && StepHost != null)
            {
                StepHost.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.2, 1.0, TimeSpan.FromMilliseconds(140))
                {
                    EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
                });
                StepSlideTransform.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(140))
                {
                    EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
                });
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

        private void OnDemoDynamicIslandClick(object sender, RoutedEventArgs e) =>
            DemoDynamicIslandRequested?.Invoke();

        private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();

        private void OnBack(object sender, RoutedEventArgs e) => ShowStep(_step - 1);

        private void OnNext(object sender, RoutedEventArgs e)
        {
            if (_step < TotalSteps)
            {
                ShowStep(_step + 1);
                return;
            }

            Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            var settings = _settingsManager.CurrentSettings;
            settings.General.HasCompletedOnboarding = true;
            _settingsManager.SaveSettings(settings);
            base.OnClosed(e);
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
                    if (h.CycleInputDevices != null) list.Add(h.CycleInputDevices);
                    if (h.ToggleGlobalMicMute != null) list.Add(h.ToggleGlobalMicMute);
                    if (h.SwapPreviousPlayback != null) list.Add(h.SwapPreviousPlayback);
                    if (h.FocusMode != null) list.Add(h.FocusMode);
                    if (h.CommandPalette != null) list.Add(h.CommandPalette);
                    if (h.RadialWheel != null) list.Add(h.RadialWheel);
                    if (h.IslandQuickSwitch != null) list.Add(h.IslandQuickSwitch);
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
            private static readonly Brush FavoriteBrush = new SolidColorBrush(Color.FromRgb(251, 191, 36));
            private static readonly Brush UnfavoriteBrush = new SolidColorBrush(Color.FromRgb(100, 116, 139));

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
