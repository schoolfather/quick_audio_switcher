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
        private long _lastRescanTicks;

        private static void SafeDispose<T>(ref T? disposable) where T : class, IDisposable
        {
            var item = disposable;
            disposable = null;
            if (item == null) return;
            try { item.Dispose(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private static void DisposeSafe(IDisposable? disposable)
        {
            if (disposable == null) return;
            try { disposable.Dispose(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        {
            _displayChangedDebouncer?.Trigger();
        }

        private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            DiagnosticLogger.Instance.LogInfo($"[Power] {e.Mode}");
            if (e.Mode == Microsoft.Win32.PowerModes.Suspend)
            {
                // H-16b: Release PTT and flush settings before sleep
                try { _pttService?.Stop(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                try { _settingsManager?.SaveSettings(Settings); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
            else if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            {
                RescanDevicesSoon("resume from sleep");
            }
        }

        private void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
        {
            if (e.Reason is Microsoft.Win32.SessionSwitchReason.SessionUnlock or Microsoft.Win32.SessionSwitchReason.RemoteConnect
                or Microsoft.Win32.SessionSwitchReason.ConsoleConnect or Microsoft.Win32.SessionSwitchReason.SessionLogon)
                RescanDevicesSoon("session " + e.Reason);
        }

        /// <summary>
        /// After sleep or a session change Windows needs a moment to bring its audio devices back; wait 2 s, then rescan
        /// devices, rebind hotkeys, restore PTT if enabled, and refresh Bluetooth battery status (H-16b).
        /// </summary>
        private void RescanDevicesSoon(string why)
        {
            long now = Environment.TickCount64;
            long last = System.Threading.Interlocked.Read(ref _lastRescanTicks);
            if (now - last < 4000) return;
            System.Threading.Interlocked.Exchange(ref _lastRescanTicks, now);
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    await System.Threading.Tasks.Task.Delay(2000);
                    DiagnosticLogger.Instance.LogInfo($"[Audio] Recovering audio/hotkeys/BT after {why}");
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        try { _deviceService?.Rescan(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                        try { _inputHook?.HotkeyService.Rebind(Settings.Hotkeys, Settings.Profiles); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                        if (PushToTalkService.ResolveMode(Settings.Hotkeys.PushToTalk) != PushToTalkMode.Off)
                        {
                            try { _pttService?.Stop(); _pttService?.Start(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                        }
                    });
                    if (_batteryService != null)
                    {
                        try { await _batteryService.RefreshAllAsync(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    }
                }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            });
        }


        private void SyncConfiguredGameProcesses()
        {
            if (_gameModeDetector == null || Settings?.AutoSwitchRules == null) return;
            var configuredGames = Settings.AutoSwitchRules
                .Where(r => r != null && r.IsGameMode && r.Triggers?.ProcessNames != null)
                .SelectMany(r => r.Triggers.ProcessNames);
            _gameModeDetector.SetConfiguredGames(configuredGames);
        }

        private float GetActiveMediaPeakValue()
        {
            try
            {
                if (_sessionService == null) return 0f;
                float maxPeak = 0f;
                foreach (var s in _sessionService.GetActiveSessions())
                {
                    if (s.PeakValue > maxPeak) maxPeak = s.PeakValue;
                }
                return maxPeak;
            }
            catch
            {
                return 0f;
            }
        }

        private static int GetMonitorCount()
        {
            try { return Math.Max(1, Win32Native.GetSystemMetrics(Win32Native.SM_CMONITORS)); }
            catch { return 1; }
        }

        protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
        {
            try
            {
                if (Settings?.General != null)
                {
                    Settings.General.SessionCleanExit = true;
                    _settingsManager?.SaveSettings(Settings);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
            base.OnSessionEnding(e);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            DiagnosticLogger.Instance.LogInfo($"SoundBar shutdown requested (exit code {e.ApplicationExitCode}).");
            try { UiSounds.Shutdown(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            // H-16b Ordered shutdown:
            // 1. Stop hooks & hotkeys first so no new user triggers arrive mid-teardown
            if (_hotkeyRecordingHandler != null)
            {
                Views.Controls.HotKeyRecorderControl.AnyRecordingStateChanged -= _hotkeyRecordingHandler;
                _hotkeyRecordingHandler = null;
            }
            DisposeSafe(_inputHook);
            SafeDispose(ref _pttService);
            SafeDispose(ref _keyboardHookService);
            SafeDispose(ref _settingsRebindDebouncer);
            SafeDispose(ref _displayChangedDebouncer);
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;

            // 2. Close & dispose UI windows cleanly (ForceClose skips unsaved-changes modal)
            try { _settingsWindow?.ForceClose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _settingsWindow = null;
            try { _onboardingWindow?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _onboardingWindow = null;
            try { _paywallWindow?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _paywallWindow = null;
            try { _flyout?.Dispose(); _flyout?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _btConnectPopup?.Dispose(); _btConnectPopup?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _btConnectPopup = null;
            try { _osdOverlay?.Close(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            // 3. Flush settings with clean-exit flag (preserve SessionCleanExit=false on CrashGuard exit)
            try
            {
                if (Settings?.General != null && e.ApplicationExitCode == 0)
                {
                    Settings.General.SessionCleanExit = true;
                    _settingsManager?.SaveSettings(Settings);
                }
            }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

            // 4. Stop background servers, timers & audio feature services
            SafeDispose(ref _ipcServer);
            try { _nightModeTimer?.Stop(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            _nightModeTimer = null;

            UpdateFlyoutEndpointPeakMonitoring(false);
            SafeDispose(ref _ambientSoundscape);
            SafeDispose(ref _dualOutputEngine);
            SafeDispose(ref _hearingSafety);
            SafeDispose(ref _dspEngine);
            _batteryServiceProxy?.Detach();
            _batteryServiceProxy = null;

            SafeDispose(ref _workspaceStateStore);
            SafeDispose(ref _micSidetone);
            SafeDispose(ref _soundEnhancer);
            SafeDispose(ref _btStereoGuard);
            SafeDispose(ref _publicSafeMode);
            _presentationPrivacy = null;
            SafeDispose(ref _meetingMode);
            SafeDispose(ref _callDetector);
            SafeDispose(ref _callAutopilot);
            SafeDispose(ref _btBatteryGuard);
            SafeDispose(ref _appFocusMixer);
            _sessionLedger = null;
            SafeDispose(ref _sessionLockWatcher);
            SafeDispose(ref _chimeService);
            SafeDispose(ref _chatMixEngine);
            SafeDispose(ref _duckingLifecycle);
            SafeDispose(ref _memoryTrimmer);
            SafeDispose(ref _smartDuckingEngine);
            if (_ruleEngine != null)
            {
                _ruleEngine.ActiveRuleChanged -= OnActiveRuleChangedForGamerDsp;
            }
            SafeDispose(ref _ruleEngine);
            DisposeSafe(_profileManager);
            SafeDispose(ref _foregroundWatcher);
            SafeDispose(ref _microphoneWatcher);
            DisposeSafe(_trayManager);
            SafeDispose(ref _batteryService);
            SafeDispose(ref _connectAutoSwitcher);
            SafeDispose(ref _mediaPause);
            SafeDispose(ref _safeVolumeService);
            SafeDispose(ref _volumeMemory);
            SafeDispose(ref _volumeLimiter);
            SafeDispose(ref _devicePin);
            SafeDispose(ref _safeTransition);
            SafeDispose(ref _micPin);
            SafeDispose(ref _nowPlaying);

            // 5. Release Core Audio COM services
            DisposeSafe(_sessionService);
            DisposeSafe(_routingService);
            DisposeSafe(_deviceService);

            // 6. Stop wakeup listener thread & release single-instance mutex
            try { _cts?.Cancel(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _wakeupEvent?.Set(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            try { _wakeupThread?.Join(500); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            SafeDispose(ref _wakeupEvent);

            SingleInstanceBootstrap.ReleaseSingleInstanceMutex();

            base.OnExit(e);
        }

        private static bool IsOnlyCancellationException(Exception? ex)
        {
            if (ex == null) return false;
            if (ex is OperationCanceledException) return true;
            if (ex is AggregateException agg)
            {
                var flattened = agg.Flatten().InnerExceptions;
                return flattened.Count > 0 && flattened.All(e => e is OperationCanceledException);
            }
            return false;
        }

        private void SyncNightModeTimerState()
        {
            if (_nightModeTimer == null) return;
            bool shouldRun = Settings?.General?.NightMode?.Enabled == true;
            if (shouldRun && !_nightModeTimer.IsEnabled)
                _nightModeTimer.Start();
            else if (!shouldRun && _nightModeTimer.IsEnabled)
                _nightModeTimer.Stop();
        }

        private void SyncPublicSafeModeState()
        {
            if (_publicSafeMode == null) return;
            if (Settings?.SoundLab?.PublicSafeModeEnabled == true)
            {
                _ = Task.Run(() =>
                {
                    try { _publicSafeMode?.Start(); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                });
            }
            else
            {
                try { _publicSafeMode.Stop(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
        }

        private void UpdateFlyoutEndpointPeakMonitoring(bool visible)
        {
            if (_deviceService == null) return;
            try
            {
                if (visible)
                {
                    string? newRender = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id;
                    string? newCapture = _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eCommunications)?.Id
                                      ?? _deviceService.GetDefaultDevice(EDataFlow.eCapture, ERole.eConsole)?.Id;

                    if (!string.Equals(_peakMonitoredRenderId, newRender, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrEmpty(_peakMonitoredRenderId))
                            _deviceService.StopEndpointPeakMonitoring(_peakMonitoredRenderId);
                        _peakMonitoredRenderId = newRender;
                        if (!string.IsNullOrEmpty(_peakMonitoredRenderId))
                            _deviceService.StartEndpointPeakMonitoring(_peakMonitoredRenderId);
                    }

                    if (!string.Equals(_peakMonitoredCaptureId, newCapture, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrEmpty(_peakMonitoredCaptureId))
                            _deviceService.StopEndpointPeakMonitoring(_peakMonitoredCaptureId);
                        _peakMonitoredCaptureId = newCapture;
                        if (!string.IsNullOrEmpty(_peakMonitoredCaptureId))
                            _deviceService.StartEndpointPeakMonitoring(_peakMonitoredCaptureId);
                    }
                }
                else
                {
                    if (!string.IsNullOrEmpty(_peakMonitoredRenderId))
                    {
                        _deviceService.StopEndpointPeakMonitoring(_peakMonitoredRenderId);
                        _peakMonitoredRenderId = null;
                    }
                    if (!string.IsNullOrEmpty(_peakMonitoredCaptureId))
                    {
                        _deviceService.StopEndpointPeakMonitoring(_peakMonitoredCaptureId);
                        _peakMonitoredCaptureId = null;
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        private bool IsMeetingModeManagingCalls()
        {
            var mm = _settingsManager?.CurrentSettings.MeetingMode;
            return mm != null && mm.Enabled && ProFeatureGating.HasAccess(_licenseService, ProFeature.CallAutoDucking);
        }

        private void ReconcileCallAutomationServices()
        {
            lock (_callAutomationSync)
            {
                if (_settingsManager == null) return;

                if (IsMeetingModeManagingCalls())
                {
                    // Stop & dispose legacy standalone CallAutopilot and unconditional SmartDucking polling
                    // so MeetingModeService is the single owner (zero fights, 0% idle peak polling).
                    if (_callAutopilot != null)
                    {
                        try { _callAutopilot.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                        _callAutopilot = null;
                    }
                    if (_duckingLifecycle != null)
                    {
                        try { _duckingLifecycle.Dispose(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                        _duckingLifecycle = null;
                    }
                    try { _smartDuckingEngine?.Stop(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

                    _callDetector?.Start();
                    _meetingMode?.Start();
                }
                else
                {
                    try { _meetingMode?.Stop(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    try { _callDetector?.Stop(); } catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

                    if (_callAutopilot == null && _microphoneWatcher != null)
                    {
                        _callAutopilot = new CallAutopilotService(
                            micWatcher: _microphoneWatcher,
                            settingsManager: _settingsManager,
                            isMediaPlaying: () => _nowPlaying?.Current?.IsPlaying == true,
                            pauseMediaAsync: () => _nowPlaying?.PauseAllAsync() ?? Task.CompletedTask,
                            resumeMediaAsync: () => _nowPlaying != null && _nowPlaying.Current?.IsPlaying != true
                                ? _nowPlaying.TogglePlayPauseAsync()
                                : Task.CompletedTask,
                            licenseService: _licenseService,
                            ledger: _sessionLedger);
                        _callAutopilot.PausedForCall += (_, _) => Dispatcher.BeginInvoke(() =>
                            _osdService.ShowInfo(Loc.Get("Island_CallAutopilotPaused"), Wpf.Ui.Controls.SymbolRegular.Pause24));
                    }

                    if (_duckingLifecycle == null && _smartDuckingEngine != null)
                    {
                        _duckingLifecycle = new DuckingLifecycle(_smartDuckingEngine, _settingsManager, _licenseService);
                        _duckingLifecycle.Start();
                    }
                }
            }
        }

    }
}
