using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.Dsp;
using QuickAudioSwitcher.Localization;

namespace QuickAudioSwitcher.ViewModels
{
    public enum FlyoutSubPage
    {
        Main,
        Devices,
        EqProfile,
        Focus,
        Doctor
    }
}
