using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace QuickAudioSwitcher.ViewModels
{
    public enum SettingsTab
    {
        General = 0,
        Hotkeys = 1,
        Devices = 2,
        ProfilesAndRules = 3,
        Integrations = 4
    }

    public abstract class ViewModelBase : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(storage, value))
                return false;

            storage = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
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
                    OnPropertyChanged(nameof(IsHotkeysTabActive));
                    OnPropertyChanged(nameof(IsDevicesTabActive));
                    OnPropertyChanged(nameof(IsProfilesAndRulesTabActive));
                    OnPropertyChanged(nameof(IsIntegrationsTabActive));
                }
            }
        }

        public bool IsGeneralTabActive => CurrentTab == SettingsTab.General;
        public bool IsHotkeysTabActive => CurrentTab == SettingsTab.Hotkeys;
        public bool IsDevicesTabActive => CurrentTab == SettingsTab.Devices;
        public bool IsProfilesAndRulesTabActive => CurrentTab == SettingsTab.ProfilesAndRules;
        public bool IsIntegrationsTabActive => CurrentTab == SettingsTab.Integrations;

        private bool _isTokenRevealed;

        public bool IsLocalApiEnabled
        {
            get => _settings.IsLocalApiEnabled;
            set
            {
                if (_settings.IsLocalApiEnabled != value)
                {
                    if (value && _licenseService != null && !_licenseService.IsPro)
                    {
                        OpenPaywallCommand.Execute(null);
                        OnPropertyChanged();
                        return;
                    }

                    _settings.IsLocalApiEnabled = value;
                    if (value && string.IsNullOrWhiteSpace(_settings.LocalApiToken))
                    {
                        _settings.LocalApiToken = AppSettings.GenerateApiToken();
                        OnPropertyChanged(nameof(LocalApiToken));
                        OnPropertyChanged(nameof(TokenDisplayText));
                    }
                    _settingsManager.SaveSettings(_settings);
                    App.SyncLocalApiServerNow();
                    OnPropertyChanged();
                    RefreshLocalApiStatus();
                }
            }
        }

        public int LocalApiPort
        {
            get => _settings.LocalApiPort;
            set
            {
                int clamped = Math.Clamp(value, 1024, 65535);
                if (_settings.LocalApiPort != clamped)
                {
                    _settings.LocalApiPort = clamped;
                    _settingsManager.SaveSettings(_settings);
                    if (_settings.IsLocalApiEnabled)
                    {
                        App.SyncLocalApiServerNow();
                    }
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(LocalApiBaseUrl));
                    OnPropertyChanged(nameof(LocalApiWsUrl));
                    RefreshLocalApiStatus();
                }
            }
        }

        public string LocalApiBaseUrl => $"http://127.0.0.1:{LocalApiPort}";
        public string LocalApiWsUrl => $"ws://127.0.0.1:{LocalApiPort}/ws";

        private void RefreshLocalApiStatus()
        {
            OnPropertyChanged(nameof(LocalApiStatusText));
            OnPropertyChanged(nameof(LocalApiStatusBrush));
        }

        public string LocalApiToken
        {
            get => _settings.LocalApiToken ?? "";
            set
            {
                if (_settings.LocalApiToken != value)
                {
                    _settings.LocalApiToken = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(TokenDisplayText));
                    OnSettingsChangedDebounced();
                }
            }
        }

        public bool IsTokenRevealed
        {
            get => _isTokenRevealed;
            set
            {
                if (SetProperty(ref _isTokenRevealed, value))
                {
                    OnPropertyChanged(nameof(TokenDisplayText));
                    OnPropertyChanged(nameof(TokenRevealToolTip));
                    OnPropertyChanged(nameof(TokenRevealIcon));
                }
            }
        }

        public string TokenDisplayText
        {
            get
            {
                if (string.IsNullOrEmpty(LocalApiToken)) return "";
                return IsTokenRevealed ? LocalApiToken : new string('\u2022', Math.Min(LocalApiToken.Length, 32));
            }
        }

        public string TokenRevealToolTip => Loc.Get(IsTokenRevealed ? "Settings_TokenHide" : "Settings_TokenReveal");

        public SymbolRegular TokenRevealIcon => IsTokenRevealed ? SymbolRegular.EyeOff24 : SymbolRegular.Eye24;

        public string LocalApiStatusText
        {
            get
            {
                var snap = App.GetLocalApiStatusSnapshot();
                if (!string.IsNullOrWhiteSpace(snap.LastError))
                {
                    return Loc.Format("Settings_LocalApiStatusError", snap.LastError);
                }
                if (!IsLocalApiEnabled)
                {
                    return Loc.Get("Settings_LocalApiStatusStopped");
                }
                if (snap.IsRunning)
                {
                    return Loc.Format("Settings_LocalApiStatusRunningLive", snap.Port, snap.ConnectedClients);
                }
                return Loc.Format("Settings_LocalApiStatusRunning", LocalApiPort);
            }
        }

        public System.Windows.Media.Brush LocalApiStatusBrush
        {
            get
            {
                var snap = App.GetLocalApiStatusSnapshot();
                if (!string.IsNullOrWhiteSpace(snap.LastError))
                    return new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68));
                if (IsLocalApiEnabled && snap.IsRunning)
                    return new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(34, 197, 94));
                return new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184));
            }
        }

        public ICommand GenerateNewTokenCommand { get; }
        public ICommand CopyTokenCommand { get; }
        public ICommand ToggleTokenRevealCommand { get; }
        public ICommand InstallStreamDeckPluginCommand { get; }
        public ICommand TestLocalApiCommand { get; }
        public ICommand CopyApiBaseUrlCommand { get; }
        public ICommand CopyCurlExampleCommand { get; }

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
        public HotkeysTabViewModel HotkeysTab { get; }
        public DevicesTabViewModel DevicesTab { get; }
        public ProExtrasViewModel ProExtras { get; }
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
        public bool IsPro => _licenseService == null || _licenseService.IsPro;
        public bool ShowProTeaserBanner => !IsPro;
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
                OnPropertyChanged(nameof(LocalApiStatusText));
                OnPropertyChanged(nameof(TokenRevealToolTip));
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
            ProfilesAndRulesTab = new ProfilesAndRulesTabViewModel(_settings, _profileManager, _ruleEngine, _deviceService, OnSettingsChangedDebounced, ShowStatus);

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

            GenerateNewTokenCommand = new RelayCommand(() =>
            {
                string token = AppSettings.GenerateApiToken();
                LocalApiToken = token;
                _settings.LocalApiToken = token;
                _settingsManager.SaveSettings(_settings);
                ShowStatus(Loc.Get("Settings_TokenGenerated"));
            });

            CopyTokenCommand = new RelayCommand(() =>
            {
                if (!string.IsNullOrEmpty(LocalApiToken))
                {
                    try
                    {
                        Clipboard.SetText(LocalApiToken);
                        ShowStatus(Loc.Get("Settings_TokenCopied"));
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.Instance.LogError("[Settings] Failed to copy token to clipboard", ex);
                    }
                }
            });

            ToggleTokenRevealCommand = new RelayCommand(() =>
            {
                IsTokenRevealed = !IsTokenRevealed;
            });

            CopyApiBaseUrlCommand = new RelayCommand(() =>
            {
                try
                {
                    Clipboard.SetText(LocalApiBaseUrl);
                    ShowStatus(Loc.Get("Settings_LocalApiUrlCopied"));
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            });

            CopyCurlExampleCommand = new RelayCommand(() =>
            {
                try
                {
                    string cmd = $"curl -H \"Authorization: Bearer {LocalApiToken}\" {LocalApiBaseUrl}/api/v1/status";
                    Clipboard.SetText(cmd);
                    ShowStatus(Loc.Get("Settings_LocalApiCurlCopied"));
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            });

            TestLocalApiCommand = new RelayCommand(async () =>
            {
                if (_licenseService != null && !_licenseService.IsPro)
                {
                    OpenPaywallCommand.Execute(null);
                    return;
                }

                if (!IsLocalApiEnabled)
                {
                    ShowStatus(Loc.Get("Settings_LocalApiTestStopped"));
                    return;
                }

                App.SyncLocalApiServerNow();
                RefreshLocalApiStatus();

                try
                {
                    using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(2.5) };
                    using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, $"{LocalApiBaseUrl}/api/v1/status");
                    if (!string.IsNullOrEmpty(LocalApiToken))
                    {
                        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", LocalApiToken);
                    }
                    var sw = Stopwatch.StartNew();
                    using var resp = await http.SendAsync(req);
                    sw.Stop();

                    if (resp.IsSuccessStatusCode)
                    {
                        ShowStatus(Loc.Format("Settings_LocalApiTestOk", (int)sw.ElapsedMilliseconds));
                    }
                    else
                    {
                        ShowStatus(Loc.Format("Settings_LocalApiTestFail", $"HTTP {(int)resp.StatusCode}"));
                    }
                }
                catch (Exception ex)
                {
                    ShowStatus(Loc.Format("Settings_LocalApiTestFail", ex.Message));
                }
                finally
                {
                    RefreshLocalApiStatus();
                }
            });

            InstallStreamDeckPluginCommand = new RelayCommand(() =>
            {
                if (_licenseService != null && !_licenseService.IsPro)
                {
                    OpenPaywallCommand.Execute(null);
                    return;
                }

                // Auto-enable and start Local Control Server so Stream Deck connects out of the box
                if (!IsLocalApiEnabled)
                {
                    IsLocalApiEnabled = true;
                }

                try
                {
                    string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                    string? pluginFile = null;

                    // M-10: Direct candidate path lookup (never SearchOption.AllDirectories on UI thread)
                    string[] candidates =
                    [
                        Path.Combine(baseDir, "com.mtdstudio.quickaudioswitcher.streamDeckPlugin"),
                        Path.Combine(baseDir, "Plugins", "com.mtdstudio.quickaudioswitcher.streamDeckPlugin"),
                        Path.Combine(baseDir, "artifacts", "com.mtdstudio.quickaudioswitcher.streamDeckPlugin"),
                        Path.Combine(baseDir, "..", "..", "..", "artifacts", "com.mtdstudio.quickaudioswitcher.streamDeckPlugin"),
                        Path.Combine(baseDir, "..", "..", "..", "..", "artifacts", "com.mtdstudio.quickaudioswitcher.streamDeckPlugin")
                    ];

                    foreach (var path in candidates)
                    {
                        try
                        {
                            string fullPath = Path.GetFullPath(path);
                            if (File.Exists(fullPath))
                            {
                                pluginFile = fullPath;
                                break;
                            }
                        }
                        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    }

                    if (pluginFile != null && File.Exists(pluginFile))
                    {
                        Process.Start(new ProcessStartInfo(pluginFile) { UseShellExecute = true });
                        ShowStatus(Loc.Get("Settings_StreamDeckInstallLaunched"));
                    }
                    else
                    {
                        ShowStatus(Loc.Get("Settings_StreamDeckPluginNotFound"));
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogError("[Settings] Failed to launch Stream Deck plugin installer", ex);
                    ShowStatus(Loc.Format("Common_Error") + ": " + ex.Message);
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

            Task.Delay(500, token).ContinueWith(t =>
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
                            HotkeysTab.ApplyToModel(_settings);
                            DevicesTab.ApplyToModel(_settings);
                            ProfilesAndRulesTab.ApplyToModel(_settings);
                            _settings.IsLocalApiEnabled = IsLocalApiEnabled;
                            _settings.LocalApiPort = LocalApiPort;
                            _settings.LocalApiToken = LocalApiToken;
                            _settingsManager.SaveSettings(_settings);
                        }
                    });
                }
            }, TaskScheduler.Default);
        }

        public void SaveAndApplySettings()
        {
            _debounceCts?.Cancel();
            IsSaving = true;

            try
            {
                GeneralTab.ApplyToModel(_settings);
                HotkeysTab.ApplyToModel(_settings);
                DevicesTab.ApplyToModel(_settings);
                ProfilesAndRulesTab.ApplyToModel(_settings);
                _settings.IsLocalApiEnabled = IsLocalApiEnabled;
                _settings.LocalApiPort = LocalApiPort;
                _settings.LocalApiToken = LocalApiToken;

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
            GeneralTab.StartWithWindows = _startupService.IsStartWithWindowsEnabled();
            GeneralTab.IsFlyoutCompactMode = _settings.General.IsFlyoutCompactMode;
            GeneralTab.EnableSpatialAudioToggle = _settings.General.EnableSpatialAudioToggle;
            GeneralTab.NightModeEnabled = _settings.General.NightMode.Enabled;
            GeneralTab.NightModeStartHour = _settings.General.NightMode.StartHour;
            GeneralTab.NightModeEndHour = _settings.General.NightMode.EndHour;
            GeneralTab.NightModeMaxVolumePercent = _settings.General.NightMode.NightMaxVolumePercent;
            DevicesTab.RefreshDevices();
            ProExtras.Refresh();
            HotkeysTab.RefreshProfileHotkeys();
            ProfilesAndRulesTab.RefreshProfiles();
            ProfilesAndRulesTab.RefreshRules();
            IsTokenRevealed = false;
            OnPropertyChanged(nameof(IsLocalApiEnabled));
            OnPropertyChanged(nameof(LocalApiPort));
            OnPropertyChanged(nameof(LocalApiToken));
            OnPropertyChanged(nameof(TokenDisplayText));
            OnPropertyChanged(nameof(LocalApiStatusText));
            HasChanges = false;
            ShowStatus(Loc.Get("SettingsVm_Discarded"));
        }

        private const string BackupFilter = "Quick Audio Switcher settings (*.qas.json)|*.qas.json|JSON (*.json)|*.json";

        public void ExportSettings()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = BackupFilter,
                FileName = $"QuickAudioSwitcher-{DateTime.Now:yyyy-MM-dd}.qas.json",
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

        public void Dispose()
        {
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
        }
    }
}
