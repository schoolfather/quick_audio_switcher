using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Views.Controls
{
    public partial class HotKeyRecorderControl : UserControl
    {
        #region Dependency Properties

        public static readonly DependencyProperty HotkeyProperty =
            DependencyProperty.Register(
                nameof(Hotkey),
                typeof(HotkeyBinding),
                typeof(HotKeyRecorderControl),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnHotkeyChanged));

        public static readonly DependencyProperty ExistingBindingsProperty =
            DependencyProperty.Register(
                nameof(ExistingBindings),
                typeof(IEnumerable<HotkeyBinding>),
                typeof(HotKeyRecorderControl),
                new PropertyMetadata(null, OnExistingBindingsChanged));

        public static readonly DependencyProperty ConflictMessageProperty =
            DependencyProperty.Register(
                nameof(ConflictMessage),
                typeof(string),
                typeof(HotKeyRecorderControl),
                new PropertyMetadata(null, OnConflictMessageChanged));

        public static readonly DependencyProperty HasConflictProperty =
            DependencyProperty.Register(
                nameof(HasConflict),
                typeof(bool),
                typeof(HotKeyRecorderControl),
                new PropertyMetadata(false));

        public static readonly DependencyProperty IsRecordingProperty =
            DependencyProperty.Register(
                nameof(IsRecording),
                typeof(bool),
                typeof(HotKeyRecorderControl),
                new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsRecordingChanged));

        public static readonly DependencyProperty ClearCommandProperty =
            DependencyProperty.Register(
                nameof(ClearCommand),
                typeof(ICommand),
                typeof(HotKeyRecorderControl),
                new PropertyMetadata(null));

        public static readonly DependencyProperty WatermarkProperty =
            DependencyProperty.Register(
                nameof(Watermark),
                typeof(string),
                typeof(HotKeyRecorderControl),
                new PropertyMetadata(null, OnVisualPropertyChanged));

        public static readonly DependencyProperty AllowNoModifierForFunctionKeysProperty =
            DependencyProperty.Register(
                nameof(AllowNoModifierForFunctionKeys),
                typeof(bool),
                typeof(HotKeyRecorderControl),
                new PropertyMetadata(true));

        public static readonly DependencyProperty HotkeyStatusProperty =
            DependencyProperty.Register(
                nameof(HotkeyStatus),
                typeof(HotkeyStatus),
                typeof(HotKeyRecorderControl),
                new PropertyMetadata(null, OnHotkeyStatusChanged));

        public static readonly DependencyProperty ProbeHotkeyFuncProperty =
            DependencyProperty.Register(
                nameof(ProbeHotkeyFunc),
                typeof(Func<HotkeyBinding, Task<int>>),
                typeof(HotKeyRecorderControl),
                new PropertyMetadata(null));

        public HotkeyBinding? Hotkey
        {
            get => (HotkeyBinding?)GetValue(HotkeyProperty);
            set => SetValue(HotkeyProperty, value);
        }

        public IEnumerable<HotkeyBinding>? ExistingBindings
        {
            get => (IEnumerable<HotkeyBinding>?)GetValue(ExistingBindingsProperty);
            set => SetValue(ExistingBindingsProperty, value);
        }

        public string? ConflictMessage
        {
            get => (string?)GetValue(ConflictMessageProperty);
            set => SetValue(ConflictMessageProperty, value);
        }

        public bool HasConflict
        {
            get => (bool)GetValue(HasConflictProperty);
            private set => SetValue(HasConflictProperty, value);
        }

        public bool IsRecording
        {
            get => (bool)GetValue(IsRecordingProperty);
            set => SetValue(IsRecordingProperty, value);
        }

        public ICommand? ClearCommand
        {
            get => (ICommand?)GetValue(ClearCommandProperty);
            set => SetValue(ClearCommandProperty, value);
        }

        public string Watermark
        {
            get => (string)GetValue(WatermarkProperty);
            set => SetValue(WatermarkProperty, value);
        }

        public bool AllowNoModifierForFunctionKeys
        {
            get => (bool)GetValue(AllowNoModifierForFunctionKeysProperty);
            set => SetValue(AllowNoModifierForFunctionKeysProperty, value);
        }

        public HotkeyStatus? HotkeyStatus
        {
            get => (HotkeyStatus?)GetValue(HotkeyStatusProperty);
            set => SetValue(HotkeyStatusProperty, value);
        }

        public Func<HotkeyBinding, Task<int>>? ProbeHotkeyFunc
        {
            get => (Func<HotkeyBinding, Task<int>>?)GetValue(ProbeHotkeyFuncProperty);
            set => SetValue(ProbeHotkeyFuncProperty, value);
        }

        #endregion

        // Theme brushes (WPF-UI) resolved at update time so the control follows Light/Dark.
        private Brush ThemeBrush(string key, Color fallback) => TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
        private Brush BrushIdleBg => ThemeBrush("ControlFillColorDefaultBrush", Color.FromRgb(0x2B, 0x2B, 0x2B));
        private Brush BrushIdleBorder => ThemeBrush("ControlStrokeColorDefaultBrush", Color.FromRgb(0x3D, 0x3D, 0x3D));
        private Brush BrushHoverBorder => ThemeBrush("ControlStrongStrokeColorDefaultBrush", Color.FromRgb(0x77, 0x77, 0x77));
        private Brush BrushRecordingBg => ThemeBrush("SubtleFillColorSecondaryBrush", Color.FromRgb(0x18, 0x2B, 0x3E));
        private Brush BrushRecordingBorder => ThemeBrush("AccentFillColorDefaultBrush", Color.FromRgb(0x00, 0x78, 0xD4));
        private Brush BrushConflictBg => ThemeBrush("SystemFillColorCriticalBackgroundBrush", Color.FromRgb(0x44, 0x27, 0x26));
        private Brush BrushConflictBorder => ThemeBrush("SystemFillColorCriticalBrush", Color.FromRgb(0xFF, 0x99, 0xA4));

        /// <summary>Placeholder when no hotkey is set; resolved at render time so it follows the current language.</summary>
        private string EffectiveWatermark => string.IsNullOrEmpty(Watermark) ? Loc.Get("HotkeyRec_001") : Watermark;

        public HotKeyRecorderControl()
        {
            InitializeComponent();

            Loaded += (s, e) =>
            {
                Loc.Instance.LanguageChanged += OnAppearanceChanged;
                QuickAudioSwitcher.Services.ThemeManager.ThemeChanged += OnThemeChanged;
                UpdateVisualState();
            };
            Unloaded += (s, e) =>
            {
                Loc.Instance.LanguageChanged -= OnAppearanceChanged;
                QuickAudioSwitcher.Services.ThemeManager.ThemeChanged -= OnThemeChanged;
                if (IsRecording)
                {
                    CancelRecording();
                }
                else
                {
                    UpdateGlobalRecordingState(this, false);
                }
            };
            MouseEnter += (s, e) => OnHoverStateChanged(true);
            MouseLeave += (s, e) => OnHoverStateChanged(false);
            LostFocus += (s, e) => OnControlLostFocus();
            PreviewMouseDown += OnControlMouseDown;
            PreviewKeyDown += OnControlPreviewKeyDown;
            PreviewKeyUp += OnControlPreviewKeyUp;
        }

        private void OnAppearanceChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(UpdateVisualState);
        private void OnThemeChanged(object? sender, bool isDark) => Dispatcher.BeginInvoke(UpdateVisualState);

        #region Dependency Property Change Handlers

        private static void OnHotkeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is HotKeyRecorderControl c)
            {
                c.ValidateAndCheckConflict();
                c.UpdateVisualState();
            }
        }

        private static void OnExistingBindingsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is HotKeyRecorderControl c)
            {
                c.ValidateAndCheckConflict();
                c.UpdateVisualState();
            }
        }

        private static void OnConflictMessageChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is HotKeyRecorderControl c)
            {
                c.HasConflict = !string.IsNullOrEmpty(c.ConflictMessage);
                c.UpdateVisualState();
            }
        }

        /// <summary>
        /// Notifies the host (GlobalHotkeyService) whenever the aggregate recording state transitions
        /// between 0 active recorders and &gt;=1 active recorders so global hotkey execution is suspended
        /// throughout recording (including focus handoff between two recorders and Unloaded cleanup).
        /// </summary>
        public static event Action<bool>? AnyRecordingStateChanged;

        private static readonly HashSet<HotKeyRecorderControl> _activeRecorders = new();
        private static readonly object _activeRecordersLock = new();

        public static bool IsAnyRecording
        {
            get
            {
                lock (_activeRecordersLock) return _activeRecorders.Count > 0;
            }
        }

        private static void UpdateGlobalRecordingState(HotKeyRecorderControl control, bool isRecording)
        {
            bool? transitionTo = null;
            lock (_activeRecordersLock)
            {
                bool wasAny = _activeRecorders.Count > 0;
                if (isRecording) _activeRecorders.Add(control);
                else _activeRecorders.Remove(control);
                bool isAny = _activeRecorders.Count > 0;
                if (wasAny != isAny) transitionTo = isAny;
            }

            if (transitionTo.HasValue)
            {
                AnyRecordingStateChanged?.Invoke(transitionTo.Value);
            }
        }

        private static void OnIsRecordingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is HotKeyRecorderControl c)
            {
                UpdateGlobalRecordingState(c, c.IsRecording);
                if (c.IsRecording)
                {
                    c.Focus();
                    Keyboard.Focus(c);
                }
                c.UpdateVisualState();
            }
        }

        private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is HotKeyRecorderControl c)
            {
                c.UpdateVisualState();
            }
        }

        private static void OnHotkeyStatusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is HotKeyRecorderControl c)
            {
                c.ApplyStatusConflict();
                c.UpdateVisualState();
            }
        }

        private void ApplyStatusConflict()
        {
            var st = HotkeyStatus;
            if (st != null && st.Enabled && !st.IsRegistered && st.LastWin32Error != 0)
            {
                ConflictMessage = st.LastWin32Error == 1409
                    ? Loc.Get("Hotkey_ConflictTooltip")
                    : (!string.IsNullOrWhiteSpace(st.ErrorDescription) ? st.ErrorDescription : Loc.Get("Hotkey_ConflictTooltip"));
                HasConflict = true;
            }
            else
            {
                ValidateAndCheckConflict();
            }
        }

        #endregion

        #region Visual State Updates

        private void OnHoverStateChanged(bool isHovered)
        {
            if (IsRecording || HasConflict) return;

            OuterBorder.BorderBrush = isHovered ? BrushHoverBorder : BrushIdleBorder;
        }

        private void UpdateVisualState()
        {
            if (IsRecording)
            {
                // Recording State
                OuterBorder.Background = BrushRecordingBg;
                OuterBorder.BorderBrush = BrushRecordingBorder;
                OuterBorder.BorderThickness = new Thickness(2);
                IconIndicator.Symbol = Wpf.Ui.Controls.SymbolRegular.MicRecord24;
                IconIndicator.Foreground = BrushRecordingBorder;

                TxtEmptyPlaceholder.Visibility = Visibility.Collapsed;
                TxtAssignedHotkey.Visibility = Visibility.Collapsed;
                PanelRecording.Visibility = Visibility.Visible;
                BadgeConflict.Visibility = Visibility.Collapsed;
                BtnClear.Visibility = Visibility.Collapsed;
            }
            else if (HasConflict)
            {
                // Conflict / Error State
                OuterBorder.Background = BrushConflictBg;
                OuterBorder.BorderBrush = BrushConflictBorder;
                OuterBorder.BorderThickness = new Thickness(1.5);
                IconIndicator.Symbol = Wpf.Ui.Controls.SymbolRegular.ShieldError24;
                IconIndicator.Foreground = BrushConflictBorder;

                TxtEmptyPlaceholder.Visibility = Visibility.Collapsed;
                TxtAssignedHotkey.Visibility = Visibility.Visible;
                TxtAssignedHotkey.Text = Hotkey != null ? Hotkey.ToString() : EffectiveWatermark;
                PanelRecording.Visibility = Visibility.Collapsed;

                BadgeConflict.Visibility = Visibility.Visible;
                TipConflict.Content = ConflictMessage;
                BtnClear.Visibility = Hotkey != null ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                // Idle State
                OuterBorder.Background = BrushIdleBg;
                OuterBorder.BorderBrush = BrushIdleBorder;
                OuterBorder.BorderThickness = new Thickness(1);
                IconIndicator.Symbol = Wpf.Ui.Controls.SymbolRegular.Keyboard24;
                IconIndicator.Foreground = ThemeBrush("TextFillColorSecondaryBrush", Colors.Gray);

                PanelRecording.Visibility = Visibility.Collapsed;
                BadgeConflict.Visibility = Visibility.Collapsed;

                if (Hotkey == null || string.IsNullOrWhiteSpace(Hotkey.Key))
                {
                    TxtEmptyPlaceholder.Text = EffectiveWatermark;
                    TxtEmptyPlaceholder.Visibility = Visibility.Visible;
                    TxtAssignedHotkey.Visibility = Visibility.Collapsed;
                    BtnClear.Visibility = Visibility.Collapsed;
                }
                else
                {
                    TxtEmptyPlaceholder.Visibility = Visibility.Collapsed;
                    TxtAssignedHotkey.Text = Hotkey.ToString();
                    TxtAssignedHotkey.Visibility = Visibility.Visible;
                    BtnClear.Visibility = Visibility.Visible;
                }
            }
        }

        #endregion

        #region Input Capture Pipeline

        private void OnControlMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject dep && FindParent<Button>(dep) == BtnClear)
            {
                // Clear button clicked - handled by OnClearClicked
                return;
            }

            if (!IsRecording)
            {
                StartRecording();
                e.Handled = true;
            }
        }

        public void StartRecording()
        {
            IsRecording = true;
            TxtLiveChordPreview.Text = "";
            Focus();
            Keyboard.Focus(this);
            UpdateVisualState();
        }

        public void StopRecording()
        {
            IsRecording = false;
            TxtLiveChordPreview.Text = "";
            UpdateVisualState();
        }

        public void CancelRecording()
        {
            StopRecording();
            ValidateAndCheckConflict();
            UpdateVisualState();
        }

        private void OnControlLostFocus()
        {
            if (IsRecording)
            {
                CancelRecording();
            }
        }

        private void OnControlPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!IsRecording) return;

            // Suppress standard dispatch to Windows/WPF
            e.Handled = true;

            // Resolve Alt key system dispatch trap
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.ImeProcessed) key = e.ImeProcessedKey;

            // 1. Escape: Cancel without changes
            if (key == Key.Escape)
            {
                CancelRecording();
                return;
            }

            // 2. Backspace / Delete: Clear Hotkey
            if (key is Key.Back or Key.Delete)
            {
                ClearHotkey();
                StopRecording();
                return;
            }

            // 3. Modifier Keys: Update live preview without finalizing
            int vk = KeyInterop.VirtualKeyFromKey(key);
            if (HotkeyHelper.IsModifierVirtualKey(vk))
            {
                UpdateLiveChordPreview();
                return;
            }

            // 4. Main Key Pressed: Finalize chord
            string? normalizedKey = HotkeyHelper.NormalizeVirtualKey(vk);
            if (string.IsNullOrEmpty(normalizedKey))
            {
                return;
            }

            var modsNow = Keyboard.Modifiers;
            bool isCtrl = (modsNow & ModifierKeys.Control) != 0;
            bool isAlt = (modsNow & ModifierKeys.Alt) != 0;
            bool isShift = (modsNow & ModifierKeys.Shift) != 0;
            bool isWin = Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin);
            var modifiers = HotkeyHelper.ExtractModifiers(isCtrl, isAlt, isShift, isWin);

            // Validate modifiers
            if (!HotkeyHelper.ValidateModifiers(normalizedKey, modifiers, AllowNoModifierForFunctionKeys, out string? modError))
            {
                ConflictMessage = modError;
                StopRecording();
                return;
            }

            var candidate = new HotkeyBinding(modifiers, normalizedKey, true);

            // Check internal conflict
            if (HotkeyHelper.CheckConflict(candidate, ExistingBindings, out string? conflictWarning))
            {
                ConflictMessage = conflictWarning;
                Hotkey = candidate; // Retain candidate for user visibility alongside warning badge
            }
            else
            {
                ConflictMessage = null;
                Hotkey = candidate;
                _ = ProbeRecordedHotkeyAsync(candidate);
            }

            StopRecording();
        }

        private async Task ProbeRecordedHotkeyAsync(HotkeyBinding candidate)
        {
            var probe = ProbeHotkeyFunc;
            if (probe == null) return;
            try
            {
                int err = await probe(candidate);
                if (err == 1409 && ReferenceEquals(Hotkey, candidate))
                {
                    await Dispatcher.InvokeAsync(() =>
                    {
                        ConflictMessage = Loc.Get("Hotkey_ConflictTooltip");
                        HasConflict = true;
                        UpdateVisualState();
                    });
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private void OnControlPreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (!IsRecording) return;

            e.Handled = true;
            UpdateLiveChordPreview();
        }

        private void UpdateLiveChordPreview()
        {
            var modsNow = Keyboard.Modifiers;
            bool isCtrl = (modsNow & ModifierKeys.Control) != 0;
            bool isAlt = (modsNow & ModifierKeys.Alt) != 0;
            bool isShift = (modsNow & ModifierKeys.Shift) != 0;
            bool isWin = Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin);
            var mods = HotkeyHelper.ExtractModifiers(isCtrl, isAlt, isShift, isWin);

            if (mods.Count > 0)
            {
                TxtLiveChordPreview.Text = $"{string.Join(" + ", mods)} + ...";
            }
            else
            {
                TxtLiveChordPreview.Text = "";
            }
        }

        #endregion

        #region Actions

        private void OnClearClicked(object sender, RoutedEventArgs e)
        {
            ClearHotkey();
            e.Handled = true;
        }

        public void ClearHotkey()
        {
            Hotkey = null;
            ConflictMessage = null;
            HasConflict = false;

            if (ClearCommand != null && ClearCommand.CanExecute(null))
            {
                ClearCommand.Execute(null);
            }

            UpdateVisualState();
        }

        public void ValidateAndCheckConflict()
        {
            if (Hotkey == null || string.IsNullOrWhiteSpace(Hotkey.Key))
            {
                ConflictMessage = null;
                HasConflict = false;
                return;
            }

            if (!HotkeyHelper.ValidateModifiers(Hotkey.Key, Hotkey.Modifiers, AllowNoModifierForFunctionKeys, out string? modErr))
            {
                ConflictMessage = modErr;
                HasConflict = true;
                return;
            }

            // Exclude self if checking against existing list
            var otherBindings = ExistingBindings?.Where(b => !ReferenceEquals(b, Hotkey));
            if (HotkeyHelper.CheckConflict(Hotkey, otherBindings, out string? conflictMsg))
            {
                ConflictMessage = conflictMsg;
                HasConflict = true;
            }
            else
            {
                ConflictMessage = null;
                HasConflict = false;
            }
        }

        private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
        {
            DependencyObject? parent = VisualTreeHelper.GetParent(child);
            while (parent != null && parent is not T)
            {
                parent = VisualTreeHelper.GetParent(parent);
            }
            return parent as T;
        }

        #endregion
    }
}
