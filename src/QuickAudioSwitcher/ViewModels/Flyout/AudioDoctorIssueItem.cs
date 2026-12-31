using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using QuickAudioSwitcher.Core;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.Ui;

namespace QuickAudioSwitcher.ViewModels
{
    public sealed class AudioDoctorIssueItem
    {
        public AudioDoctorIssue Issue { get; }
        public string Title => Issue.Title;
        public string Detail => Issue.Detail;
        public string FixLabel => Issue.FixLabel;
        public AudioDoctorSeverity Severity => Issue.Severity;

        public AudioDoctorIssueItem(AudioDoctorIssue issue)
        {
            Issue = issue ?? throw new ArgumentNullException(nameof(issue));
        }
    }
}
