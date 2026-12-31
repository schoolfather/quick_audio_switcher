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
    public partial class FlyoutViewModel
    {
        private IAudioDoctorService? _audioDoctor;
        private AudioDoctorReport? _lastAudioDoctorReport;
        private bool _isAudioDoctorOpen;
        private bool _isAudioDoctorHealthy;
        private string _audioDoctorSummaryText = "";
        private string? _audioDoctorStatusText;

        public ObservableCollection<AudioDoctorIssueItem> AudioDoctorIssues { get; } = [];

        public bool IsAudioDoctorOpen
        {
            get => _isAudioDoctorOpen;
            private set => SetProperty(ref _isAudioDoctorOpen, value);
        }

        public bool IsAudioDoctorHealthy
        {
            get => _isAudioDoctorHealthy;
            private set => SetProperty(ref _isAudioDoctorHealthy, value);
        }

        public bool HasAudioDoctorIssues => AudioDoctorIssues.Count > 0;
        public bool HasMultipleAudioDoctorIssues => AudioDoctorIssues.Count > 1;

        public string AudioDoctorSummaryText
        {
            get => _audioDoctorSummaryText;
            private set => SetProperty(ref _audioDoctorSummaryText, value);
        }

        public string? AudioDoctorStatusText
        {
            get => _audioDoctorStatusText;
            private set
            {
                if (SetProperty(ref _audioDoctorStatusText, value))
                    OnPropertyChanged(nameof(HasAudioDoctorStatus));
            }
        }

        public bool HasAudioDoctorStatus => !string.IsNullOrWhiteSpace(AudioDoctorStatusText);

        public void AttachAudioDoctor(IAudioDoctorService? audioDoctor)
        {
            _audioDoctor = audioDoctor;
        }

        public void ToggleAudioDoctor()
        {
            if (IsAudioDoctorOpen)
            {
                IsAudioDoctorOpen = false;
                return;
            }

            AudioDoctorStatusText = null;
            RunAudioDoctorScan();
            IsAudioDoctorOpen = true;
        }

        public void CloseAudioDoctor()
        {
            IsAudioDoctorOpen = false;
        }

        public void RunAudioDoctorScan()
        {
            try
            {
                if (_audioDoctor == null)
                {
                    AudioDoctorIssues.Clear();
                    IsAudioDoctorHealthy = true;
                    AudioDoctorSummaryText = Loc.Format("AudioDoctor_AllClear", 0);
                    OnPropertyChanged(nameof(HasAudioDoctorIssues));
                    OnPropertyChanged(nameof(HasMultipleAudioDoctorIssues));
                    OnPropertyChanged(nameof(HasAudioDoctorWarningBadge));
                    return;
                }

                var report = _audioDoctor.Scan();
                _lastAudioDoctorReport = report;
                AudioDoctorIssues.Clear();
                foreach (var issue in report.Issues)
                {
                    AudioDoctorIssues.Add(new AudioDoctorIssueItem(issue));
                }

                IsAudioDoctorHealthy = report.IsHealthy;
                AudioDoctorSummaryText = report.IsHealthy
                    ? Loc.Format("AudioDoctor_AllClear", report.ChecksRun)
                    : Loc.Format("AudioDoctor_IssuesFound", report.Issues.Count);
                OnPropertyChanged(nameof(HasAudioDoctorIssues));
                OnPropertyChanged(nameof(HasMultipleAudioDoctorIssues));
                OnPropertyChanged(nameof(HasAudioDoctorWarningBadge));
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDoctor] Scan failed", ex);
                AudioDoctorStatusText = ex.Message;
            }
        }

        public void FixAudioDoctorIssue(AudioDoctorIssueItem? item)
        {
            if (_audioDoctor == null || item == null) return;
            try
            {
                var result = _audioDoctor.FixIssue(item.Issue);
                AudioDoctorStatusText = result.Summary;
                RefreshDevices();
                RefreshSessions();
                RunAudioDoctorScan();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDoctor] FixIssue failed", ex);
                AudioDoctorStatusText = ex.Message;
            }
        }

        public void FixAllAudioDoctorIssues()
        {
            if (_audioDoctor == null || _lastAudioDoctorReport == null || _lastAudioDoctorReport.Issues.Count == 0)
                return;

            try
            {
                var results = _audioDoctor.FixAll(_lastAudioDoctorReport);
                int fixedCount = results.Count(r => r.Fixed);
                AudioDoctorStatusText = Loc.Format("AudioDoctor_FixedSummary", fixedCount, results.Count);
                RefreshDevices();
                RefreshSessions();
                RunAudioDoctorScan();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[AudioDoctor] FixAll failed", ex);
                AudioDoctorStatusText = ex.Message;
            }
        }
    }
}
