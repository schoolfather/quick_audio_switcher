using System;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Views;

namespace QuickAudioSwitcher.Services
{
    public class OsdNotificationService : IOsdNotificationService
    {
        private readonly OsdOverlayWindow _overlayWindow;
        private readonly Func<bool> _isSuppressed;

        /// <param name="isSuppressed">When true nothing is shown (a game in exclusive fullscreen, a presentation).</param>
        public OsdNotificationService(
            OsdOverlayWindow overlayWindow,
            Func<bool>? isSuppressed = null)
        {
            _overlayWindow = overlayWindow ?? throw new ArgumentNullException(nameof(overlayWindow));
            _isSuppressed = isSuppressed ?? (() => false);
        }

        public void ShowVolume(string title, int percent, bool isMuted, string? iconKey = null)
        {
            if (_isSuppressed()) return;
            _overlayWindow.ShowVolume(title, percent, isMuted);
        }

        public void ShowDeviceSwitch(string deviceName, bool isPlayback, int? batteryPercent = null)
        {
            if (_isSuppressed()) return;
            _overlayWindow.ShowDeviceSwitch(batteryPercent.HasValue ? $"{deviceName} · {batteryPercent}%" : deviceName, isPlayback);
        }

        public void ShowManualDeviceSwitch(string deviceName, bool isPlayback, Action? undo)
        {
            if (undo == null) ShowDeviceSwitch(deviceName, isPlayback);
            else if (!_isSuppressed()) _overlayWindow.ShowDeviceSwitch(deviceName, isPlayback, undo);
        }

        public void ShowMicMute(bool isMuted)
        {
            if (_isSuppressed()) return;
            _overlayWindow.ShowMicMute(isMuted);
        }

        public void ShowProfileSwitch(AudioProfile profile)
        {
            if (_isSuppressed()) return;
            _overlayWindow.ShowProfileSwitch(profile);
        }

        public void ShowInfo(string message, Wpf.Ui.Controls.SymbolRegular icon = Wpf.Ui.Controls.SymbolRegular.Info24)
        {
            if (_isSuppressed()) return;
            _overlayWindow.ShowInfo(message, icon);
        }

        public void ShowChatMix(float balance, int gamePercent, int chatPercent)
        {
            if (_isSuppressed()) return;
            _overlayWindow.ShowChatMix(balance, gamePercent, chatPercent);
        }

        public void ShowLowBatteryAlert(AudioDeviceInfo device, AudioDeviceInfo? fallbackSpeaker, Action? switchAction = null)
        {
            if (_isSuppressed()) return;
            _overlayWindow.ShowLowBatteryAlert(device, fallbackSpeaker, switchAction);
        }

        public void ShowActionToast(
            string title,
            string message,
            string actionLabel,
            Action onAction,
            TimeSpan duration,
            Wpf.Ui.Controls.SymbolRegular icon = Wpf.Ui.Controls.SymbolRegular.Call24)
        {
            if (_isSuppressed()) return;
            _overlayWindow.ShowActionToast(title, message, actionLabel, onAction, duration, icon);
        }
    }
}
