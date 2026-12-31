using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using System.Windows.Input;

namespace QuickAudioSwitcher.ViewModels
{
    public class ProfileHotkeyItemViewModel : ViewModelBase
    {
        public string ProfileId { get; }
        public string ProfileName { get; }
        public KeyRecorderViewModel KeyRecorder { get; }

        public ProfileHotkeyItemViewModel(AudioProfile profile, Func<IEnumerable<HotkeyBinding>> getAllBindings, Action onProfileHotkeyChanged)
        {
            ProfileId = profile.Id;
            ProfileName = profile.Name;
            KeyRecorder = new KeyRecorderViewModel(profile.Hotkey, getAllBindings, binding =>
            {
                profile.Hotkey = binding;
                onProfileHotkeyChanged();
            });
        }
    }
}
