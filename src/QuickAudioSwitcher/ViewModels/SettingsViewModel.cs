using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using QuickAudioSwitcher.Core;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.DualOutput;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace QuickAudioSwitcher.ViewModels
{
    public enum SettingsTab
    {
        General = 0,
        SoundHeadphones = 1,
        AudioRouting = 2,
        Automation = 3,
        Hotkeys = 4
    }

    public partial class SettingsViewModel : ViewModelBase, IDisposable
    {
        private readonly SettingsManager _settingsManager;
        private readonly IAudioDeviceService _deviceService;
        private readonly IProfileManager _profileManager;
        private readonly IAutoSwitchRuleEngine _ruleEngine;
        private readonly IStartupService _startupService;

        private AppSettings _settings;
        private SettingsTab _currentTab = SettingsTab.General;
        private string _statusMessage = "";
        private bool _isSaving;
        private bool _hasChanges;
        private CancellationTokenSource? _debounceCts;

        public bool HasChanges
        {
            get => _hasChanges;
            set => SetProperty(ref _hasChanges, value);
        }

        public SettingsTab CurrentTab
        {
            get => _currentTab;
            set
            {
                if (SetProperty(ref _currentTab, value))
                {
                    OnPropertyChanged(nameof(IsGeneralTabActive));
                    OnPropertyChanged(nameof(IsSoundHeadphonesTabActive));
                    OnPropertyChanged(nameof(IsAudioRoutingTabActive));
                    OnPropertyChanged(nameof(IsAutomationTabActive));
                    OnPropertyChanged(nameof(IsHotkeysTabActive));
                }
            }
        }

        public bool IsGeneralTabActive => CurrentTab == SettingsTab.General;
        public bool IsSoundHeadphonesTabActive => CurrentTab == SettingsTab.SoundHeadphones;
        public bool IsAudioRoutingTabActive => CurrentTab == SettingsTab.AudioRouting;
        public bool IsAutomationTabActive => CurrentTab == SettingsTab.Automation;
        public bool IsHotkeysTabActive => CurrentTab == SettingsTab.Hotkeys;

        public string StatusMessage
        {
            get => _statusMessage;
            set => SetProperty(ref _statusMessage, value);
        }

        public bool IsSaving
        {
            get => _isSaving;
            set => SetProperty(ref _isSaving, value);
        }

        // Sub-ViewModels
        public GeneralTabViewModel GeneralTab { get; }
        public GeneralSettings GeneralSettings => _settings.General;
        internal SettingsManager SettingsManager => _settingsManager;
        internal IAudioDeviceService DeviceService => _deviceService;
        internal IAutoSwitchRuleEngine RuleEngine => _ruleEngine;
        public SoundLabTabViewModel SoundLabTab { get; }
        public HotkeysTabViewModel HotkeysTab { get; }
        public DevicesTabViewModel DevicesTab { get; }
        public ProExtrasViewModel ProExtras { get; }
        public MeetingModeSettingsViewModel MeetingMode { get; }
        public DualOutputSettingsViewModel DualOutput { get; }
        public ProfilesAndRulesTabViewModel ProfilesAndRulesTab { get; }

        // Commands
        public ICommand SwitchTabCommand { get; }
        public ICommand SaveSettingsCommand { get; }
        public ICommand DiscardChangesCommand { get; }
        public ICommand CloseCommand { get; }
        public ICommand OpenPaywallCommand { get; }
        public ICommand RestorePurchasesCommand { get; }
        public ICommand RateOnStoreCommand { get; }
        public ICommand SupportStudioCommand { get; }
        public ICommand CreateDiagnosticBundleCommand { get; }
        public ICommand ResetDefaultsCommand { get; }
        public ICommand ExportSettingsCommand { get; }
        public ICommand ImportSettingsCommand { get; }

        public event EventHandler? RequestClose;
        public event EventHandler? RequestPaywall;

        private readonly ILicenseService? _licenseService;
        private readonly IGlobalHotkeyService? _hotkeyService;
        private readonly EventHandler<IReadOnlyList<HotkeyStatus>>? _hotkeysReboundHandler;
        private readonly EventHandler<QuickAudioSwitcher.Core.Models.LicenseStatus>? _licenseChangedHandler;
        private readonly EventHandler? _languageChangedHandler;

        public bool IsOpenBetaFree => _licenseService != null && _licenseService.IsOpenBetaFree;
        public bool ShowClassicLicenseCard => !IsOpenBetaFree;
        public bool IsPro => _licenseService == null || _licenseService.IsPro;
        public bool ShowProTeaserBanner => !IsPro && !IsOpenBetaFree;
        public bool IsTrialActive => _licenseService != null && _licenseService.IsTrialActive;
        public string TrialBadgeText => IsTrialActive
            ? Loc.Format("Trial_ActiveBadgeFormat", Math.Max(1, _licenseService!.DaysRemainingInTrial))
            : "";
        public string LicenseStatusText
        {
            get
            {
                if (_licenseService != null && _licenseService.IsTrialActive)
                {
                    return Loc.Format("SettingsVm_LicenseTrial", _licenseService.DaysRemainingInTrial);
                }
                return Loc.Get(IsPro ? "SettingsVm_LicensePro" : "SettingsVm_LicenseFree");
            }
        }

        public SettingsViewModel(
            SettingsManager settingsManager,
            IAudioDeviceService deviceService,
            IProfileManager profileManager,
            IAutoSwitchRuleEngine ruleEngine,
            IStartupService? startupService = null,
            ILicenseService? licenseService = null,
            IGlobalHotkeyService? hotkeyService = null)
        {
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _deviceService = deviceService ?? throw new ArgumentNullException(nameof(deviceService));
            _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
            _ruleEngine = ruleEngine ?? throw new ArgumentNullException(nameof(ruleEngine));
            _startupService = startupService ?? new MsixAwareStartupService();
            _licenseService = licenseService;
            _hotkeyService = hotkeyService;

            if (_licenseService != null)
            {
                _licenseChangedHandler = (s, e) =>
                {
                    OnPropertyChanged(nameof(IsOpenBetaFree));
                    OnPropertyChanged(nameof(ShowClassicLicenseCard));
                    OnPropertyChanged(nameof(IsPro));
                    OnPropertyChanged(nameof(ShowProTeaserBanner));
                    OnPropertyChanged(nameof(IsTrialActive));
                    OnPropertyChanged(nameof(TrialBadgeText));
                    OnPropertyChanged(nameof(LicenseStatusText));
                };
                _licenseService.LicenseChanged += _licenseChangedHandler;
            }

            _languageChangedHandler = (s, e) =>
            {
                OnPropertyChanged(nameof(TrialBadgeText));
                OnPropertyChanged(nameof(LicenseStatusText));
            };
            Loc.Instance.LanguageChanged += _languageChangedHandler;

            OpenPaywallCommand = new RelayCommand(() => RequestPaywall?.Invoke(this, EventArgs.Empty));
            RateOnStoreCommand = new RelayCommand(() =>
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(StoreConstants.ReviewUri) { UseShellExecute = true });
                }
                catch (System.Exception swallowedEx2)
                {
                    QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx2);
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(StoreConstants.StoreWebUrl) { UseShellExecute = true });
                    }
                    catch (System.Exception swallowedEx1) { QuickAudioSwitcher.Core.Services.DiagnosticLogger.Instance.LogSwallowed(swallowedEx1); }
                }
            });
            SupportStudioCommand = new RelayCommand(() =>
            {
                try
                {
                    var dialog = new QuickAudioSwitcher.Views.SupportStudioWindow();
                    var owner = Application.Current?.Windows
                        .OfType<QuickAudioSwitcher.Views.SettingsWindow>()
                        .FirstOrDefault(w => w.IsVisible);
                    if (owner != null)
                    {
                        dialog.Owner = owner;
                        dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                    }
                    else
                    {
                        dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                    }
                    dialog.ShowDialog();
                }
                catch (System.Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            });
            CreateDiagnosticBundleCommand = new AsyncRelayCommand(CreateDiagnosticBundleAsync);
            RestorePurchasesCommand = new RelayCommand(async () =>
            {
                if (_licenseService != null)
                {
                    bool ok = await _licenseService.RestorePurchasesAsync();
                    if (ok && _licenseService.IsPro)
                    {
                        ShowStatus(Loc.Get("SettingsVm_RestoreOk"));
                    }
                    else
                    {
                        ShowStatus(Loc.Get("SettingsVm_RestoreNone"));
                    }
                }
            });

            _settings = _settingsManager.CurrentSettings;

            // Instantiate Sub-ViewModels
            GeneralTab = new GeneralTabViewModel(_settings, _startupService, OnSettingsChangedDebounced, ShowStatus);
            SoundLabTab = new SoundLabTabViewModel(_settings, _deviceService, OnSettingsChangedDebounced, ShowStatus);
            Func<HotkeyBinding, Task<int>>? probeFunc = _hotkeyService != null
                ? b => _hotkeyService.TestRegisterHotkeyAsync(b)
                : null;
            HotkeysTab = new HotkeysTabViewModel(_settings, _profileManager, OnSettingsChangedDebounced, probeFunc);
            if (_hotkeyService != null)
            {
                HotkeysTab.UpdateStatuses(_hotkeyService.HotkeyDetails);
                _hotkeysReboundHandler = (_, _) =>
                {
                    Application.Current?.Dispatcher?.BeginInvoke(() => HotkeysTab.UpdateStatuses(_hotkeyService.HotkeyDetails));
                };
                _hotkeyService.HotkeysRebound += _hotkeysReboundHandler;
            }
            DevicesTab = new DevicesTabViewModel(_settings, _deviceService, OnSettingsChangedDebounced);
            ProExtras = new ProExtrasViewModel(_settings, OnSettingsChangedDebounced);
            MeetingMode = new MeetingModeSettingsViewModel(_settings, _profileManager, OnSettingsChangedDebounced);
            DualOutput = new DualOutputSettingsViewModel(_settings, _deviceService, _licenseService, OnSettingsChangedDebounced, () => RequestPaywall?.Invoke(this, EventArgs.Empty));
            ProfilesAndRulesTab = new ProfilesAndRulesTabViewModel(_settings, _profileManager, _ruleEngine, _deviceService, OnSettingsChangedDebounced, ShowStatus);
            ProfilesAndRulesTab.Profiles.CollectionChanged += (_, _) => MeetingMode.RefreshProfiles();

            // Keep consolidated Settings toggles in sync across legacy model fields (zero serialization breakage).
            SoundLabTab.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(SoundLabTabViewModel.BluetoothStereoGuardEnabled))
                {
                    DevicesTab.EnableBluetoothHfpMitigation = SoundLabTab.BluetoothStereoGuardEnabled;
                }
                else if (args.PropertyName == nameof(SoundLabTabViewModel.ConnectSafeVolumeEnabled))
                {
                    GeneralTab.SafeVolumeEnabled = SoundLabTab.ConnectSafeVolumeEnabled;
                }
                else if (args.PropertyName == nameof(SoundLabTabViewModel.ConnectSafeVolumeCapPercent))
                {
                    GeneralTab.SafeVolumeCapPercent = SoundLabTab.ConnectSafeVolumeCapPercent;
                }
            };
            DevicesTab.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(DevicesTabViewModel.EnableBluetoothHfpMitigation))
                {
                    SoundLabTab.BluetoothStereoGuardEnabled = DevicesTab.EnableBluetoothHfpMitigation;
                }
            };
            GeneralTab.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(GeneralTabViewModel.SafeVolumeEnabled))
                {
                    SoundLabTab.ConnectSafeVolumeEnabled = GeneralTab.SafeVolumeEnabled;
                }
                else if (args.PropertyName == nameof(GeneralTabViewModel.SafeVolumeCapPercent))
                {
                    SoundLabTab.ConnectSafeVolumeCapPercent = GeneralTab.SafeVolumeCapPercent;
                }
            };

            SwitchTabCommand = new RelayCommand(param =>
            {
                if (param is SettingsTab tab)
                {
                    CurrentTab = tab;
                }
                else if (param is int tabIdx && tabIdx >= 0 && tabIdx <= 4)
                {
                    CurrentTab = (SettingsTab)tabIdx;
                }
                else if (param is string tabStr && Enum.TryParse<SettingsTab>(tabStr, true, out var parsed))
                {
                    CurrentTab = parsed;
                }
            });

            SaveSettingsCommand = new RelayCommand(SaveAndApplySettings);
            DiscardChangesCommand = new RelayCommand(DiscardChanges);
            CloseCommand = new RelayCommand(() => RequestClose?.Invoke(this, EventArgs.Empty));
            ResetDefaultsCommand = new RelayCommand(ResetDefaults);
            ExportSettingsCommand = new RelayCommand(ExportSettings);
            ImportSettingsCommand = new RelayCommand(ImportSettings);
        }

        public void OnSettingsChangedDebounced()
        {
            HasChanges = true;
            _debounceCts?.Cancel();
            _debounceCts = new CancellationTokenSource();
            var token = _debounceCts.Token;

            Task.Delay(250, token).ContinueWith(t =>
            {
                if (!t.IsCanceled && !token.IsCancellationRequested)
                {
                    // Fix UI-07: Dispatch back to UI thread and lock _settings during debounce save
                    System.Windows.Application.Current?.Dispatcher?.BeginInvoke(() =>
                    {
                        if (token.IsCancellationRequested) return;
                        lock (_settings)
                        {
                            GeneralTab.ApplyToModel(_settings);
                            SoundLabTab.ApplyToModel(_settings);
                            HotkeysTab.ApplyToModel(_settings);
                            DevicesTab.ApplyToModel(_settings);
                            ProfilesAndRulesTab.ApplyToModel(_settings);
                            _settingsManager.SaveSettings(_settings);
                        }
                        HasChanges = false;
                        ShowStatus(Loc.Get("SettingsVm_Saved"));
                    });
                }
            }, TaskScheduler.Default);
        }

        public void FlushPendingChanges()
        {
            _debounceCts?.Cancel();
            if (!HasChanges) return;

            try
            {
                lock (_settings)
                {
                    GeneralTab.ApplyToModel(_settings);
                    SoundLabTab.ApplyToModel(_settings);
                    HotkeysTab.ApplyToModel(_settings);
                    DevicesTab.ApplyToModel(_settings);
                    ProfilesAndRulesTab.ApplyToModel(_settings);
                    _startupService.SetStartWithWindows(GeneralTab.StartWithWindows);
                    _settingsManager.SaveSettings(_settings);
                }
                HasChanges = false;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Settings] FlushPendingChanges failed", ex);
            }
        }

        public void SaveAndApplySettings()
        {
            _debounceCts?.Cancel();
            IsSaving = true;

            try
            {
                GeneralTab.ApplyToModel(_settings);
                SoundLabTab.ApplyToModel(_settings);
                HotkeysTab.ApplyToModel(_settings);
                DevicesTab.ApplyToModel(_settings);
                ProfilesAndRulesTab.ApplyToModel(_settings);

                _startupService.SetStartWithWindows(GeneralTab.StartWithWindows);
                _settingsManager.SaveSettings(_settings);
                HasChanges = false;
                ShowStatus(Loc.Get("SettingsVm_Saved"));
            }
            catch (Exception ex)
            {
                ShowStatus(Loc.Format("SettingsVm_SaveError", ex.Message));
            }
            finally
            {
                IsSaving = false;
            }
        }

        public Task SaveAndApplySettingsAsync()
        {
            SaveAndApplySettings();
            return Task.CompletedTask;
        }

        public void DiscardChanges()
        {
            _debounceCts?.Cancel();
            _settings = _settingsManager.CurrentSettings;
            GeneralTab.Theme = _settings.General.Theme;
            QuickAudioSwitcher.Services.ThemeManager.ApplyTheme(_settings.General.Theme);
            GeneralTab.Language = _settings.General.Language;
            GeneralTab.OsdPosition = _settings.Osd.Position;
            GeneralTab.VolumeStepPercent = _settings.General.VolumeStepPercent;
            GeneralTab.OsdDurationMs = _settings.Osd.DurationMs;
            GeneralTab.OsdEnabled = _settings.Osd.Enabled;
            if (StoreLicenseService.IsRunningPackaged())
            {
                _ = GeneralTab.RefreshStartupStateFromSystemAsync();
            }
            else
            {
                GeneralTab.StartWithWindows = _startupService.IsStartWithWindowsEnabled();
            }
            GeneralTab.IsFlyoutCompactMode = _settings.General.IsFlyoutCompactMode;
            GeneralTab.EnableSpatialAudioToggle = _settings.General.EnableSpatialAudioToggle;
            GeneralTab.PresentationPrivacyEnabled = !string.Equals(_settings.General.PresentationPrivacyMode, "Off", StringComparison.OrdinalIgnoreCase);
            GeneralTab.NightModeEnabled = _settings.General.NightMode.Enabled;
            GeneralTab.NightModeStartHour = _settings.General.NightMode.StartHour;
            GeneralTab.NightModeEndHour = _settings.General.NightMode.EndHour;
            GeneralTab.NightModeMaxVolumePercent = _settings.General.NightMode.NightMaxVolumePercent;
            var sl = _settings.SoundLab ?? new SoundLabSettings();
            GeneralTab.ShowAlbumArtVisualizer = sl.ShowAlbumArtVisualizer;
            GeneralTab.EnableUiSounds = _settings.General.EnableUiSounds;
            SoundLabTab.RefreshFromModel(_settings);
            HotkeysTab.RefreshFromModel(_settings);
            DevicesTab.RefreshDevices();
            ProExtras.Refresh();
            MeetingMode.Refresh();
            HotkeysTab.RefreshProfileHotkeys();
            ProfilesAndRulesTab.RefreshProfiles();
            ProfilesAndRulesTab.RefreshRules();
            HasChanges = false;
            ShowStatus(Loc.Get("SettingsVm_Discarded"));
        }

        private const string BackupFilter = "SoundBar settings (*.qas.json)|*.qas.json|JSON (*.json)|*.json";

        public void ExportSettings()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = BackupFilter,
                FileName = $"SoundBar-{DateTime.Now:yyyy-MM-dd}.qas.json",
                AddExtension = true,
            };
            if (dialog.ShowDialog() != true) return;
            try
            {
                SaveAndApplySettings(); // export what the user sees, including unsaved edits
                _settingsManager.ExportTo(dialog.FileName);
                ShowStatus(Loc.Format("SettingsVm_Exported", System.IO.Path.GetFileName(dialog.FileName)));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Settings] Export failed", ex);
                ShowStatus(Loc.Format("SettingsVm_ExportFailed", ex.Message));
            }
        }

        public void ImportSettings()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = BackupFilter, CheckFileExists = true };
            if (dialog.ShowDialog() != true) return;
            try
            {
                _settingsManager.ImportFrom(dialog.FileName);
                _settings = _settingsManager.CurrentSettings;
                DiscardChanges(); // re-read every tab from the imported settings
                QuickAudioSwitcher.Services.ThemeManager.ApplyTheme(_settings.General.Theme);
                Loc.Instance.SetLanguage(_settings.General.Language);
                ShowStatus(Loc.Get("SettingsVm_Imported"));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Settings] Import failed", ex);
                AppDialog.Show(Loc.Format("SettingsVm_ImportFailed", ex.Message), Loc.Get("Common_Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        public void ResetDefaults()
        {
            var confirm = AppDialog.Show(
                Loc.Get("SettingsVm_ResetConfirm"),
                Loc.Get("SettingsVm_ResetTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            // Reset in place: keeps the shared instance (and the license/trial state) intact.
            _settingsManager.ResetToDefaults();
            _settings = _settingsManager.CurrentSettings;
            DiscardChanges();
            QuickAudioSwitcher.Services.ThemeManager.ApplyTheme(_settings.General.Theme);
            ShowStatus(Loc.Get("SettingsVm_ResetDone"));
        }

        public void ShowStatus(string message)
        {
            StatusMessage = message;
            Task.Delay(3500).ContinueWith(_ =>
            {
                if (StatusMessage == message)
                {
                    StatusMessage = "";
                }
            }, TaskScheduler.Default);
        }

        public void AttachSoundLabServices(
            ISoundEnhancerService? soundEnhancer,
            BluetoothStereoGuardService? btGuard = null,
            MicSidetoneService? micSidetone = null,
            PublicSafeModeService? publicSafe = null)
        {
            SoundLabTab.AttachServices(soundEnhancer, btGuard, micSidetone, publicSafe);
        }

        public void AttachAudioDoctor(IAudioDoctorService? audioDoctor)
        {
            SoundLabTab.AttachAudioDoctor(audioDoctor);
        }

        public void AttachDualOutput(IDualOutputEngine? engine)
        {
            DualOutput.AttachEngine(engine);
        }


        /// <summary>F-2: Preview dialog (include settings/logs) -> SaveFileDialog (default Downloads) -> redacted zip bundle + Open Folder.</summary>
        private async Task CreateDiagnosticBundleAsync()
        {
            try
            {
                bool includeSettings = true;
                bool includeLogs = true;

                // Preview dialog with include-settings & include-logs checkboxes
                var dlg = new Window
                {
                    Title = Loc.Get("Diag_CreateBundle"),
                    Width = 400,
                    SizeToContent = SizeToContent.Height,
                    ResizeMode = ResizeMode.NoResize,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Owner = Application.Current?.Windows.OfType<QuickAudioSwitcher.Views.SettingsWindow>().FirstOrDefault(w => w.IsVisible),
                    Background = Application.Current?.TryFindResource("ThemeWindowBackground") as System.Windows.Media.Brush,
                    Foreground = Application.Current?.TryFindResource("ThemeTextPrimary") as System.Windows.Media.Brush,
                };

                var chkSettings = new System.Windows.Controls.CheckBox
                {
                    Content = Loc.Get("Diag_IncludeSettings"),
                    IsChecked = true,
                    Margin = new Thickness(0, 0, 0, 8)
                };
                var chkLogs = new System.Windows.Controls.CheckBox
                {
                    Content = Loc.Get("Diag_IncludeLogs"),
                    IsChecked = true,
                    Margin = new Thickness(0, 0, 0, 16)
                };
                var btnOk = new Wpf.Ui.Controls.Button
                {
                    Content = Loc.Get("Diag_CreateBundle"),
                    Appearance = Wpf.Ui.Controls.ControlAppearance.Primary,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                var btnCancel = new Wpf.Ui.Controls.Button
                {
                    Content = Loc.Get("Common_Cancel"),
                    Appearance = Wpf.Ui.Controls.ControlAppearance.Secondary
                };
                btnOk.Click += (_, _) => { includeSettings = chkSettings.IsChecked == true; includeLogs = chkLogs.IsChecked == true; dlg.DialogResult = true; };
                btnCancel.Click += (_, _) => { dlg.DialogResult = false; };

                var btnRow = new System.Windows.Controls.StackPanel
                {
                    Orientation = System.Windows.Controls.Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                btnRow.Children.Add(btnCancel);
                btnRow.Children.Add(btnOk);

                var panel = new System.Windows.Controls.StackPanel { Margin = new Thickness(20) };
                panel.Children.Add(chkSettings);
                panel.Children.Add(chkLogs);
                panel.Children.Add(btnRow);
                dlg.Content = panel;

                if (dlg.ShowDialog() != true) return;

                string downloadsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                var saveDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Filter = "ZIP Archive (*.zip)|*.zip",
                    FileName = DiagnosticBundleBuilder.DefaultFileName,
                    InitialDirectory = Directory.Exists(downloadsDir) ? downloadsDir : AppPaths.DiagnosticsDir,
                    AddExtension = true
                };
                if (saveDialog.ShowDialog() != true) return;

                var options = new DiagnosticBundleOptions(includeSettings, includeLogs);
                string zipPath = await DiagnosticBundleBuilder.BuildBundleAsync(
                    saveDialog.FileName,
                    _settingsManager,
                    _deviceService,
                    _hotkeyService,
                    options);

                ShowStatus(Loc.Get("Diag_CreatedSuccess"));
                var openResult = AppDialog.Show(new QuickAudioSwitcher.Views.DialogOptions
                {
                    Title = Loc.Get("Diag_CreateBundle"),
                    Message = $"{Loc.Get("Diag_CreatedSuccess")}\n\n{zipPath}",
                    Buttons = MessageBoxButton.YesNo,
                    Icon = SymbolRegular.CheckmarkCircle24,
                    PrimaryText = Loc.Get("Diag_OpenFolder"),
                    SecondaryText = Loc.Get("Common_Cancel")
                });
                if (openResult == MessageBoxResult.Yes)
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{zipPath}\"") { UseShellExecute = true });
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Settings] Diagnostic bundle creation failed", ex);
                ShowStatus(ex.Message);
            }
        }

        public void Dispose()
        {
            SoundLabTab.Dispose();
            DualOutput.Dispose();
            if (_licenseService != null && _licenseChangedHandler != null)
            {
                _licenseService.LicenseChanged -= _licenseChangedHandler;
            }
            if (_hotkeyService != null && _hotkeysReboundHandler != null)
            {
                _hotkeyService.HotkeysRebound -= _hotkeysReboundHandler;
            }
            if (_languageChangedHandler != null)
            {
                Loc.Instance.LanguageChanged -= _languageChangedHandler;
            }
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
