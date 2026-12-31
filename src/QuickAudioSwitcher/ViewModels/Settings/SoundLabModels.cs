using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Localization;
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Input;

namespace QuickAudioSwitcher.ViewModels
{
    public sealed record FallbackMicOption(string? DeviceId, string DisplayName);

    public sealed class PreferredOutputDeviceItem : ViewModelBase
    {
        public string DeviceId { get; }
        public string DisplayName { get; }
        public int PriorityNumber { get; private set; }
        public string PriorityBadge => $"#{PriorityNumber}";

        public PreferredOutputDeviceItem(string deviceId, string displayName, int priorityNumber)
        {
            DeviceId = deviceId;
            DisplayName = displayName;
            PriorityNumber = priorityNumber;
        }

        public void SetPriority(int number)
        {
            PriorityNumber = number;
            OnPropertyChanged(nameof(PriorityNumber));
            OnPropertyChanged(nameof(PriorityBadge));
        }
    }

    public sealed record AudioSceneSummaryItem(string Id, string Name, string SoundMode);
}
