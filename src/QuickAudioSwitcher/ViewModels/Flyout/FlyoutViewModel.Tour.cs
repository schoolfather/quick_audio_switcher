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
        public const int TotalTourSteps = 4;

        private bool _isTourActive;
        private int _tourStep = 1;

        public bool IsTourActive
        {
            get => _isTourActive;
            private set
            {
                if (SetProperty(ref _isTourActive, value))
                {
                    NotifyTourProperties();
                }
            }
        }

        public int TourStep
        {
            get => _tourStep;
            private set
            {
                int clamped = Math.Clamp(value, 1, TotalTourSteps);
                if (SetProperty(ref _tourStep, clamped))
                {
                    SyncTabForTourStep(clamped);
                    NotifyTourProperties();
                }
            }
        }

        public string TourStepBadgeText => Loc.Format("Tour_StepBadge", _tourStep, TotalTourSteps);

        public string TourTitle => _tourStep switch
        {
            1 => Loc.Get("Tour_Step1Title"),
            2 => Loc.Get("Tour_Step2Title"),
            3 => Loc.Get("Tour_Step3Title"),
            _ => Loc.Get("Tour_Step4Title")
        };

        public string TourBody => _tourStep switch
        {
            1 => Loc.Get("Tour_Step1Body"),
            2 => Loc.Get("Tour_Step2Body"),
            3 => Loc.Get("Tour_Step3Body"),
            _ => Loc.Get("Tour_Step4Body")
        };

        public Wpf.Ui.Controls.SymbolRegular TourIcon => _tourStep switch
        {
            1 => Wpf.Ui.Controls.SymbolRegular.Speaker224,
            2 => Wpf.Ui.Controls.SymbolRegular.SoundWaveCircle24,
            3 => Wpf.Ui.Controls.SymbolRegular.Target24,
            _ => Wpf.Ui.Controls.SymbolRegular.Headphones24
        };

        public bool CanTourGoBack => _tourStep > 1;
        public bool IsTourLastStep => _tourStep >= TotalTourSteps;
        public bool ShowTourBluetoothPreview => _isTourActive && _tourStep == 4;
        public string TourNextButtonText => IsTourLastStep ? Loc.Get("Tour_Finish") : Loc.Get("Tour_Next");

        public void StartInteractiveTour()
        {
            if (IsCompactMode)
            {
                IsCompactMode = false;
            }
            _tourStep = 1;
            _isTourActive = true;
            SyncTabForTourStep(1);
            OnPropertyChanged(nameof(IsTourActive));
            OnPropertyChanged(nameof(TourStep));
            NotifyTourProperties();
        }

        public void NextTourStep()
        {
            if (!_isTourActive) return;
            if (_tourStep < TotalTourSteps)
            {
                TourStep = _tourStep + 1;
            }
            else
            {
                StopInteractiveTour(markCompleted: true);
            }
        }

        public void PrevTourStep()
        {
            if (!_isTourActive || _tourStep <= 1) return;
            TourStep = _tourStep - 1;
        }

        public void StopInteractiveTour(bool markCompleted = true)
        {
            if (markCompleted && _settings != null && !_settings.General.HasCompletedFlyoutTour)
            {
                _settings.General.HasCompletedFlyoutTour = true;
                try { SaveSettingsCallback?.Invoke(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }
            IsTourActive = false;
        }

        private void SyncTabForTourStep(int step)
        {
            // Step 3 showcases the Supercharged Per-App Mixer (Apps tab = 1); all other steps use Devices tab = 0.
            ActiveTabIndex = step == 3 ? 1 : 0;
        }

        private void NotifyTourLocalizationChanged()
        {
            if (_isTourActive)
            {
                NotifyTourProperties();
            }
        }

        private void NotifyTourProperties()
        {
            OnPropertyChanged(nameof(TourStepBadgeText));
            OnPropertyChanged(nameof(TourTitle));
            OnPropertyChanged(nameof(TourBody));
            OnPropertyChanged(nameof(TourIcon));
            OnPropertyChanged(nameof(CanTourGoBack));
            OnPropertyChanged(nameof(IsTourLastStep));
            OnPropertyChanged(nameof(ShowTourBluetoothPreview));
            OnPropertyChanged(nameof(TourNextButtonText));
        }
    }
}
