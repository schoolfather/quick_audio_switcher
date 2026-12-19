using System;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Services
{
    public enum OsdType
    {
        Volume,
        DeviceSwitch,
        MicMute,
        ProfileSwitch,
        ChatMix
    }

    public interface IOsdNotificationService
    {
        void ShowVolume(string title, int percent, bool isMuted, string? iconKey = null);
        void ShowDeviceSwitch(string deviceName, bool isPlayback, int? batteryPercent = null);
        void ShowMicMute(bool isMuted);
        void ShowProfileSwitch(AudioProfile profile);
        void ShowChatMix(float balance, int gamePercent, int chatPercent);
        void ShowLowBatteryAlert(AudioDeviceInfo device, AudioDeviceInfo? fallbackSpeaker, Action? switchAction = null) { }

        /// <summary>General notification (no level bar): app ready, updates, errors...</summary>
        void ShowInfo(string message, Wpf.Ui.Controls.SymbolRegular icon = Wpf.Ui.Controls.SymbolRegular.Info24);
    }
}
