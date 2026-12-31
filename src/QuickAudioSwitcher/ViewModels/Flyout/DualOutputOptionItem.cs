using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.DualOutput;
using QuickAudioSwitcher.Localization;

namespace QuickAudioSwitcher.ViewModels
{
    public sealed class DualOutputOptionItem
    {
        public string Id { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public bool IsBluetooth { get; init; }
        public override string ToString() => DisplayName;
    }
}
