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

        private void OnActiveRuleChangedForGamerDsp(object? sender, AutoSwitchRule? rule)
        {
            try
            {
                if (_dspEngine == null || _mouseConfig == null) return;

                if (rule != null && !string.IsNullOrWhiteSpace(rule.Actions.ApplyProfileId))
                {
                    var profile = _profileManager?.Profiles.FirstOrDefault(p =>
                        string.Equals(p.Id, rule.Actions.ApplyProfileId, StringComparison.OrdinalIgnoreCase));
                    if (profile == null) return;

                    if (!string.IsNullOrWhiteSpace(profile.EqPresetId))
                    {
                        _dspEngine.ApplyPresetById(profile.EqPresetId, Settings.Dsp.CustomPresets);
                        var apoPath = _equalizerApoBridge?.DetectInstallPath();
                        if (apoPath != null)
                        {
                            var preset = Core.Services.Dsp.SoundBarDspEngine.ResolvePreset(profile.EqPresetId, Settings.Dsp.CustomPresets);
                            _equalizerApoBridge?.WritePresetFile(System.IO.Path.Combine(apoPath, "config"), preset, _dspEngine.EqEnabled);
                        }
                    }

                    if (profile.EnableAiMicDenoise.HasValue)
                    {
                        _dspEngine.SetAiMicDenoiseEnabled(profile.EnableAiMicDenoise.Value);
                    }

                    if (profile.WindowsMouseSpeed1To20.HasValue || profile.DisableMouseAcceleration.HasValue)
                    {
                        _baselineMouseSnapshot ??= _mouseConfig.ReadSystemMouseSettings();
                        if (profile.WindowsMouseSpeed1To20.HasValue)
                        {
                            _mouseConfig.SetWindowsPointerSpeed(profile.WindowsMouseSpeed1To20.Value);
                        }
                        if (profile.DisableMouseAcceleration.HasValue)
                        {
                            _mouseConfig.SetEnhancePointerPrecision(!profile.DisableMouseAcceleration.Value);
                        }
                    }
                }
                else
                {
                    _dspEngine.ApplySettings(Settings.Dsp);
                    var apoPath = _equalizerApoBridge?.DetectInstallPath();
                    if (apoPath != null)
                    {
                        var basePreset = Core.Services.Dsp.SoundBarDspEngine.ResolvePreset(Settings.Dsp.ActivePresetId, Settings.Dsp.CustomPresets);
                        _equalizerApoBridge?.WritePresetFile(System.IO.Path.Combine(apoPath, "config"), basePreset, Settings.Dsp.EqEnabled);
                    }

                    if (_baselineMouseSnapshot != null)
                    {
                        _mouseConfig.SetWindowsPointerSpeed(_baselineMouseSnapshot.Win32Speed1To20);
                        _mouseConfig.SetEnhancePointerPrecision(_baselineMouseSnapshot.EnhancePointerPrecision);
                        _baselineMouseSnapshot = null;
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }


        /// <summary>Flip to the previously used playback device (falls back to next device).</summary>
        private void SwapToPreviousOutput()
        {
            var renders = _deviceService.GetActiveDevices(EDataFlow.eRender);
            var current = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);
            string? previousId = _swapHistory.GetPrevious(current?.Id, renders.Select(d => d.Id));
            var target = previousId == null ? null : renders.FirstOrDefault(d => string.Equals(d.Id, previousId, StringComparison.OrdinalIgnoreCase));
            if (target == null)
            {
                CyclePlaybackDevice(); // nothing used before yet: behave like "next device"
            }
            else
            {
                SwitchDeviceManually(target.Id, EDataFlow.eRender);
                _swapHistory.Record(target.Id);
            }
            _reviewService?.RecordAction();
        }

        /// <summary>Mute/unmute the default playback device with OSD.</summary>
        private void ToggleMasterMute()
        {
            var dev = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)
                   ?? _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole);
            if (dev == null) return;
            bool isMuted = _deviceService.ToggleMasterMute(dev.Id);
            int pct = AudioMath.AmplitudeToPercent(dev.MasterVolume);
            _osdService.ShowVolume(dev.DisplayName, pct, isMuted);
            _trayManager?.UpdateDynamicTrayIcon();
            _reviewService?.RecordAction();
        }

        private async Task SafeToggleSelectedMediaAsync()
        {
            try
            {
                if (_nowPlaying != null)
                {
                    await _nowPlaying.TogglePlayPauseAsync();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        /// <summary>Mute/unmute the default microphone with chime and clickable/persistent OSD pill.</summary>
        private void ToggleMicMute()
        {
            bool isMuted = _deviceService.ToggleDefaultMicMute();
            if (isMuted)
                _chimeService?.PlayMicMutedChime();
            else
                _chimeService?.PlayMicUnmutedChime();

            ShowMicMuteOsd(isMuted);
            _trayManager?.UpdateDynamicTrayIcon();
            _reviewService?.RecordAction();
        }

        private void ShowMicMuteOsd(bool isMuted)
        {
            bool suppressed = Settings.Osd.SuppressInFullscreenExclusive && FullscreenDetector.IsExclusiveFullscreen();
            if (suppressed) return;

            Action? unmuteAction = isMuted
                ? () => Dispatcher.BeginInvoke(UnmuteMicFromBanner)
                : null;

            _osdOverlay.ShowMicMute(
                isMuted,
                unmuteAction: unmuteAction,
                persistent: isMuted && Settings.General.PersistentMicMuteBanner);
        }

        private void UnmuteMicFromBanner()
        {
            var mic = _deviceService.GetDefaultDevice(EDataFlow.eCapture);
            if (mic == null || !mic.IsMuted)
            {
                _osdOverlay.ShowMicMute(false);
                return;
            }

            bool isMuted = _deviceService.ToggleDefaultMicMute();
            if (isMuted)
                _chimeService?.PlayMicMutedChime();
            else
                _chimeService?.PlayMicUnmutedChime();

            ShowMicMuteOsd(isMuted);
            _trayManager?.UpdateDynamicTrayIcon();
        }

        /// <summary>v5.0.1 (Pro): Cycle the routed output device of the current foreground application.</summary>
        private void CycleForegroundAppOutput()
        {
            if (_licenseService == null || !_licenseService.IsPro) return;

            try
            {
                string? procName = _foregroundWatcher?.CurrentForegroundProcess;
                if (string.IsNullOrWhiteSpace(procName))
                {
                    nint fgHwnd = Win32Native.GetForegroundWindow();
                    if (fgHwnd != nint.Zero)
                    {
                        Win32Native.GetWindowThreadProcessId(fgHwnd, out uint pid);
                        if (pid != 0)
                        {
                            try
                            {
                                using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
                                procName = proc.ProcessName;
                            }
                            catch (Exception ex)
                            {
                                DiagnosticLogger.Instance.LogSwallowed(ex);
                            }
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(procName)) return;

                string appLabel = System.IO.Path.GetFileNameWithoutExtension(procName);
                if (string.IsNullOrWhiteSpace(appLabel) ||
                    string.Equals(appLabel, "QuickAudioSwitcher", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                var hidden = Settings.Devices.HiddenDeviceIds;
                var renders = _deviceService.GetActiveDevices(EDataFlow.eRender)
                    .Where(d => !d.IsHidden && !hidden.Contains(d.Id))
                    .ToList();

                if (renders.Count < 2)
                {
                    _osdService.ShowInfo(Loc.Get(renders.Count == 0 ? "Island_NoDevice" : "Island_OnlyOneDevice"), Wpf.Ui.Controls.SymbolRegular.Speaker224);
                    return;
                }

                string? currentDeviceId = _routingService.GetProcessRoute(procName)
                    ?? _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)?.Id
                    ?? _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole)?.Id;

                var next = DeviceCycler.Next(renders, currentDeviceId);
                if (next == null) return;

                _routingService.RouteProcess(procName, next.Id);
                _osdService.ShowDeviceSwitch($"{appLabel} → {next.DisplayName}", true);
                PlayDeviceSwitchChimeIfEnabled();
                _reviewService?.RecordAction();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[CycleForegroundAppOutput] Failed", ex);
            }
        }

        /// <summary>v5.2.3: Toggle Soft Focus (15% duck for other apps) on the current foreground application.</summary>
        private void ToggleFocusActiveApp()
        {
            if (_appFocusMixer == null) return;

            try
            {
                if (_appFocusMixer.ToggleFocusForForegroundApp(out string? appName, out bool isNowFocused))
                {
                    if (isNowFocused)
                    {
                        _osdService.ShowInfo(
                            Loc.Format("Osd_FocusAppOn", appName ?? string.Empty),
                            Wpf.Ui.Controls.SymbolRegular.Headphones24);
                    }
                    else
                    {
                        _osdService.ShowInfo(
                            Loc.Get("Osd_FocusAppOff"),
                            Wpf.Ui.Controls.SymbolRegular.Speaker224);
                    }
                    _reviewService?.RecordAction();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[ToggleFocusActiveApp] Failed", ex);
            }
        }

        private void PlayDeviceSwitchChimeIfEnabled()
        {
            if (!Settings.General.PlayDeviceSwitchChime) return;
            try
            {
                if (Settings.UiSounds.Enabled)
                    UiSounds.Play(QuickAudioSwitcher.Core.Services.Ui.UiSound.Switched);
                else
                    _chimeService?.PlayDeviceSwitchedChime();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        /// <summary>Returns the favorite output devices when at least 2 active non-hidden favorites exist; otherwise all non-hidden active output devices.</summary>
        private List<AudioDeviceInfo> GetOutputCyclePool()
        {
            var hidden = Settings.Devices.HiddenDeviceIds;
            var allVisible = _deviceService.GetActiveDevices(EDataFlow.eRender)
                .Where(d => !d.IsHidden && !hidden.Contains(d.Id))
                .ToList();
            var favorites = allVisible
                .Where(d => Settings.Devices.FavoriteRenderDeviceIds.Contains(d.Id, StringComparer.OrdinalIgnoreCase))
                .ToList();
            return favorites.Count >= 2 ? favorites : allVisible;
        }

        /// <summary>The island's quick-switch button &amp; Ctrl+Alt+A (Free): next playback device, favorites first (when there are at least two).</summary>
        private void QuickSwitchOutput()
        {
            var pool = GetOutputCyclePool();
            if (pool.Count < 2)
            {
                _osdService.ShowInfo(Loc.Get(pool.Count == 0 ? "Island_NoDevice" : "Island_OnlyOneDevice"), Wpf.Ui.Controls.SymbolRegular.Speaker224);
                return;
            }

            var current = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)
                       ?? _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole);
            var next = DeviceCycler.Next(pool, current?.Id);
            if (next == null) return;
            try
            {
                SwitchDeviceManually(next.Id, EDataFlow.eRender);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                _osdService.ShowInfo(Loc.Format("Island_SwitchFailed", next.DisplayName), Wpf.Ui.Controls.SymbolRegular.Warning24);   // the old device stays
            }
        }


        /// <summary>Make the next favorite (or active non-hidden) playback device the default (or the next profile when there are no output devices).</summary>
        private void CyclePlaybackDevice()
        {
            var pool = GetOutputCyclePool();
            if (pool.Count >= 2)
            {
                var current = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia)
                           ?? _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eConsole);
                var next = DeviceCycler.Next(pool, current?.Id);
                if (next != null)
                {
                    SwitchDeviceManually(next.Id, EDataFlow.eRender);
                }
            }
            else if (pool.Count == 1)
            {
                _osdService.ShowDeviceSwitch(pool[0].DisplayName, true);
            }
            else if (_profileManager.Profiles.Count > 0)
            {
                _profileManager.ActivateNextProfile();
            }
        }

        private void SwitchDeviceManually(string deviceId, EDataFlow flow)
        {
            _ = SwitchDeviceManuallyAsync(deviceId, flow);
        }

        private async Task SwitchDeviceManuallyAsync(string deviceId, EDataFlow flow)
        {
            bool playback = flow == EDataFlow.eRender;
            string deviceName = DeviceNameFor(deviceId);
            bool linkCommunications = !playback ||
                (Settings.Devices.KeepCommunicationsLinked && DeviceSwitch.IsCommunicationsLinked(_deviceService, flow));

            DeviceSwitchResult result;
            try
            {
                result = playback
                    ? await DeviceSwitch.SetOutputAsync(_deviceService, deviceId, linkCommunications)
                    : await DeviceSwitch.SetInputAsync(_deviceService, deviceId);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError($"[SwitchDeviceManually] Failed for {deviceId}", ex);
                result = new DeviceSwitchResult(false, null, ex.HResult, false);
            }

            if (!result.Success)
            {
                await Dispatcher.InvokeAsync(() =>
                    _osdOverlay.ShowWarning(Loc.Format("Osd_SwitchFailedFormat", deviceName), $"0x{result.HResult:X8}"));
                return;
            }

            await Dispatcher.InvokeAsync(() =>
            {
                _osdService.ShowDeviceSwitch(deviceName, playback);

                if (playback)
                {
                    PlayDeviceSwitchChimeIfEnabled();
                    RecordSuccessfulOutputSwitch();
                }
            });
        }

        private void RecordSuccessfulOutputSwitch()
        {
            try
            {
                var general = Settings.General;
                general.DeviceSwitchCount++;
                LocalFunnelMetrics.RecordDeviceSwitch(Settings);
                _ = _settingsManager.SaveSettingsAsync(Settings);

                // Prompt 3: strict native Microsoft Store rating request
                if (StoreReviewService.ShouldRequestReview(
                        Settings,
                        isFullscreen: FullscreenDetector.IsExclusiveFullscreen(),
                        isNotchExpanded: false,
                        utcNow: DateTime.UtcNow))
                {
                    _ = _reviewService?.RequestReviewNowAsync();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

    }
}
