using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using QuickAudioSwitcher.Core;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.DualOutput;
using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.ViewModels;
using QuickAudioSwitcher.Views;
using System.Threading.Tasks;
using System.Windows.Interop;

namespace QuickAudioSwitcher
{
    public partial class App
    {

        private void RunSmokeTestAndExit()
        {
            try
            {
                QuickAudioSwitcher.Core.CoreText.Resolver = key => Loc.Get(key);
                Loc.Instance.SetLanguage(Loc.English);
                var settingsManager = new SettingsManager(Environment.GetEnvironmentVariable("QAS_TEST_CONFIG_DIRECTORY"));
                var settings = settingsManager.CurrentSettings;
                QuickAudioSwitcher.Services.ThemeManager.ApplyTheme(settings.General.Theme);

                using var deviceService = new AudioDeviceService(settingsManager);
                using var sessionService = new AudioSessionService(deviceService, settingsManager);
                var license = new MockLicenseService(LicenseStatus.Free);
                using var routing = new AudioRoutingService(
                    sessionService: sessionService,
                    deviceService: deviceService,
                    settingsManager: settingsManager,
                    licenseService: license);
                _ = new ProfileManager(
                    settingsManager,
                    deviceService,
                    sessionService,
                    routing,
                    licenseService: license);
                var osd = new OsdOverlayWindow(settings);
                using var flyout = new FlyoutWindow(deviceService, sessionService, routing, license, settings);
                var paywall = new PaywallWindow(license);
                var support = new SupportStudioWindow();
                osd.Close();
                flyout.Close();
                paywall.Close();
                support.Close();

                DiagnosticLogger.Instance.LogInfo("[SmokeTest] Passed cleanly.");
                Shutdown(0);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[SmokeTest] Failed", ex);
                Environment.ExitCode = 1;
                Shutdown(1);
            }
        }

        /// <summary>Pro focus mode toggle with OSD feedback.</summary>
        /// <summary>
        /// One-time offer: "try all Pro features free for 30 days". Shown once per install, only to people who are
        /// not Pro and have never started a trial. Accepting starts the trial; declining never asks again
        /// (the trial can still be started from the Pro window).
        /// </summary>
        private void ShowTrialOfferIfNeeded()
        {
            try
            {
                var license = _settingsManager.CurrentSettings.License;
                if (license.TrialOfferShown || _licenseService == null) return;
                if (_licenseService.IsPro || _licenseService.IsTrialStarted) return;
                if (FreeProProgram.IsOver(_licenseService.FreeProEndsUtc, DateTime.UtcNow)) return;   // programme over: nothing to offer

                license.TrialOfferShown = true;
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);

                var answer = AppDialog.Show(new DialogOptions
                {
                    Title = Loc.Get("Trial_OfferTitle"),
                    Message = Loc.Format("Trial_OfferMessage", Math.Max(1, (int)Math.Ceiling(((_licenseService.FreeProEndsUtc ?? DateTime.UtcNow.AddDays(FreeProProgram.OfferDays)) - DateTime.UtcNow).TotalDays))),
                    Buttons = MessageBoxButton.YesNo,
                    Icon = Wpf.Ui.Controls.SymbolRegular.Premium24,
                    PrimaryText = Loc.Get("Trial_OfferStart"),
                    SecondaryText = Loc.Get("Common_NotNow"),
                });
                if (answer == MessageBoxResult.Yes)
                {
                    _licenseService.StartTrial();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Trial] Offer failed", ex);
            }
        }

        /// <summary>True while one of the interactive windows (not the overlays) is open: memory trimming then waits.</summary>

        /// <summary>One-time dialogs on the first visible launch: the Pro trial offer, then the volume memory notice.</summary>
        private void ShowFirstRunNotices()
        {
            ShowTrialOfferIfNeeded();
            ShowVolumeMemoryNoticeIfNeeded();
        }

        /// <summary>
        /// Volume memory is on by default, but it never changes a volume before the user has been told about it:
        /// the feature waits for <c>VolumeMemoryNoticeShown</c>, which is set only after this dialog was answered.
        /// Pro users only (the feature is Pro), shown once.
        /// </summary>
        private void ShowVolumeMemoryNoticeIfNeeded()
        {
            try
            {
                var devices = _settingsManager.CurrentSettings.Devices;
                if (_volumeNoticeOpen || (devices.VolumeMemoryNoticeShown && devices.SafeTransitionNoticeShown)) return;
                if (_licenseService == null || !_licenseService.IsPro) return;

                _volumeNoticeOpen = true;
                var answer = AppDialog.Show(new DialogOptions
                {
                    Title = Loc.Get("VolMem_NoticeTitle"),
                    Message = Loc.Get("VolMem_NoticeText"),
                    Buttons = MessageBoxButton.YesNo,
                    Icon = Wpf.Ui.Controls.SymbolRegular.ShieldCheckmark24,
                    PrimaryText = Loc.Get("VolMem_KeepOn"),
                    SecondaryText = Loc.Get("VolMem_TurnOff"),
                });
                // One answer for both volume-safety features; they stay inactive until it was given.
                bool keep = answer != MessageBoxResult.No;
                devices.RememberVolumeOnReconnect = keep;
                devices.SafeTransitionEnabled = keep;
                devices.VolumeMemoryNoticeShown = true;
                devices.SafeTransitionNoticeShown = true;
                _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[VolumeMemory] Notice failed", ex);
            }
            finally
            {
                _volumeNoticeOpen = false;
            }
        }

        private void MarkSessionCrashedSafe(bool allowDiskWrite = true)
        {
            try
            {
                if (Settings?.General != null)
                {
                    Settings.General.LastSessionCrashed = true;
                    Settings.General.SessionCleanExit = false;
                    if (allowDiskWrite && Dispatcher.CheckAccess())
                    {
                        _ = _settingsManager?.SaveSettingsAsync(Settings);
                    }
                }
            }
            catch
            {
                // Never throw from an unhandled exception handler.
            }
        }

        private void ShowPaywall()
        {
            try
            {
                if (_paywallWindow != null && _paywallWindow.IsLoaded)
                {
                    if (_paywallWindow.WindowState == WindowState.Minimized)
                    {
                        _paywallWindow.WindowState = WindowState.Normal;
                    }
                    _paywallWindow.Activate();
                    return;
                }

                _paywallWindow = new PaywallWindow(_licenseService);
                _paywallWindow.Closed += (_, _) => { _paywallWindow = null; UpdateInteractiveWindowOpenFlag(); _memoryTrimmer?.TrimSoon(); };
                _paywallWindow.Show();
                UpdateInteractiveWindowOpenFlag();
                _paywallWindow.Activate();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("Could not open Paywall", ex);
            }
        }

        public static void PreviewBluetoothConnectPopup()
        {
            if (Current is App app)
            {
                app.PreviewBluetoothConnectPopupInternal();
            }
        }

        private void PreviewBluetoothConnectPopupInternal()
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    _btConnectPopup?.ShowPreview(onSwitchMic: () =>
                    {
                        if (_deviceService == null || _btStereoGuard == null) return null;
                        var btRender = _deviceService.GetActiveDevices(EDataFlow.eRender)
                            .FirstOrDefault(BluetoothStereoGuardService.IsBluetoothRenderDevice);
                        if (btRender == null) return null;
                        var nextMic = _btStereoGuard.CycleFallbackMicForHeadphone(btRender.Id);
                        if (nextMic == null) return null;
                        return _btStereoGuard.BuildConnectionSnapshot(btRender.Id);
                    });
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            });
        }

        public static void ShowSettings(SettingsTab tab = SettingsTab.General)
        {
            if (Current is App app)
            {
                app.ShowSettingsInternal(tab);
            }
        }

        public void ShowSettingsInternal(SettingsTab tab = SettingsTab.General)
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    if (_settingsWindow == null || !_settingsWindow.IsLoaded)
                    {
                        DiagnosticLogger.Instance.LogInfo($"[ShowSettingsInternal] Creating new SettingsWindow for tab={tab}");
                        _settingsWindow = new SettingsWindow(_settingsManager, _deviceService, _profileManager, _ruleEngine!, _licenseService, _inputHook?.HotkeyService);
                        _settingsWindow.AttachSoundLabServices(_soundEnhancer, _btStereoGuard, _micSidetone, _publicSafeMode);
                        _settingsWindow.AttachAudioDoctor(_audioDoctor);
                        _settingsWindow.AttachDualOutput(_dualOutputEngine);
                        _settingsWindow.AttachFocusServices(_ambientSoundscape);
                        _settingsWindow.HideInsteadOfClose = true;
                        _settingsWindow.IsVisibleChanged += (_, _) => UpdateInteractiveWindowOpenFlag();
                        _settingsWindow.ReplayOnboardingRequested += () => ShowOnboarding();
                        _settingsWindow.ReplayTourRequested += StartFlyoutTour;
                        _settingsWindow.Closed += (s, ev) => { _settingsWindow = null; UpdateInteractiveWindowOpenFlag(); _memoryTrimmer?.TrimSoon(); };
                        _settingsWindow.SelectTab(tab);
                        _settingsWindow.Show();
                        UpdateInteractiveWindowOpenFlag();
                        _settingsWindow.BringToFront();
                    }
                    else
                    {
                        DiagnosticLogger.Instance.LogInfo($"[ShowSettingsInternal] Bringing existing SettingsWindow to front for tab={tab}");
                        bool wasHidden = !_settingsWindow.IsVisible;
                        _settingsWindow.SelectTab(tab);
                        if (wasHidden)
                        {
                            _settingsWindow.Opacity = 0;
                            _settingsWindow.Show();
                            UpdateInteractiveWindowOpenFlag();
                            _settingsWindow.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120))
                            {
                                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
                            });
                        }
                        _settingsWindow.BringToFront();
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogError("Could not open Settings", ex);
                    AppDialog.Show(Loc.Format("App_OpenSettingsError", ex.Message), Loc.Get("Common_Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            });
        }

        private void ShowOnboarding(bool isFirstRun = false)
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    if (_onboardingWindow != null && _onboardingWindow.IsLoaded)
                    {
                        if (_onboardingWindow.WindowState == WindowState.Minimized)
                        {
                            _onboardingWindow.WindowState = WindowState.Normal;
                        }
                        _onboardingWindow.Activate();
                        return;
                    }

                    var onboarding = new OnboardingWindow(
                        _settingsManager,
                        startupService: _startupService,
                        licenseService: _licenseService,
                        deviceService: _deviceService);
                    onboarding.DemoFlyoutOsdRequested += () => Dispatcher.BeginInvoke(() =>
                    {
                        _flyout.ShowFlyout();
                        var defOut = _deviceService.GetDefaultDevice(EDataFlow.eRender);
                        _osdService.ShowDeviceSwitch(defOut?.DisplayName ?? "SoundBar", true, defOut?.BatteryLevelPercent);
                    });
                    onboarding.HotkeyChanged += () => Dispatcher.BeginInvoke(() =>
                    {
                        _settingsManager.SaveSettings(Settings);
                        _inputHook?.HotkeyService.Rebind(Settings.Hotkeys);
                    });
                    bool startTourRequested = false;
                    onboarding.StartTourRequested += () => startTourRequested = true;
                    onboarding.Closed += (_, _) =>
                    {
                        _onboardingWindow = null;
                        UpdateInteractiveWindowOpenFlag();
                        if (startTourRequested)
                        {
                            StartFlyoutTour();
                            if (isFirstRun)
                            {
                                ShowFirstRunNotices();
                            }
                        }
                        else if (isFirstRun)
                        {
                            _flyout.ShowFlyout();
                            ShowFirstRunNotices();
                        }
                        _memoryTrimmer?.TrimSoon();
                    };
                    _onboardingWindow = onboarding;
                    onboarding.Show();
                    UpdateInteractiveWindowOpenFlag();
                    onboarding.Activate();
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogError("Could not open OnboardingWindow", ex);
                }
            });
        }

        private void StartFlyoutTour()
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    _flyout.ShowFlyout();
                    _flyout.StartInteractiveTour();
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogError("Could not start Flyout Tour", ex);
                }
            });
        }

    }
}
