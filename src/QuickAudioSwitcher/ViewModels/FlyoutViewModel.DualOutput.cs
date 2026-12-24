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

    public partial class FlyoutViewModel
    {
        private IDualOutputEngine? _dualOutputEngine;
        private EventHandler<DualOutputStoppedEventArgs>? _dualOutputStoppedHandler;
        private bool _isDualOutputExpanded;
        private bool _isDualOutputActive;
        private string? _dualOutputSecondaryDeviceId;
        private double _dualOutputSyncOffsetMs;
        private int _dualOutputSecondaryVolumePercent = 100;
        private bool _showDualOutputBtSwapHint;
        private string _dualOutputAdvisorText = "";
        private string _dualOutputRecommendedPrimaryId = "";
        private string _dualOutputRecommendedSecondaryId = "";
        private double _dualOutputRecommendedOffsetMs = 180.0;
        private bool _isSyncingDualOutputUi;

        public ObservableCollection<DualOutputOptionItem> DualOutputSecondaryOptions { get; } = [];

        public bool IsDualOutputExpanded
        {
            get => _isDualOutputExpanded;
            set => SetProperty(ref _isDualOutputExpanded, value);
        }

        public bool IsDualOutputActive
        {
            get => _isDualOutputActive;
            set
            {
                if (_isSyncingDualOutputUi)
                {
                    if (SetProperty(ref _isDualOutputActive, value))
                    {
                        OnPropertyChanged(nameof(DualOutputStatusText));
                    }
                    return;
                }

                if (value == _isDualOutputActive) return;

                if (value)
                {
                    TryStartDualOutput();
                }
                else
                {
                    StopDualOutput();
                }
            }
        }

        public string? DualOutputSecondaryDeviceId
        {
            get => _dualOutputSecondaryDeviceId;
            set
            {
                if (SetProperty(ref _dualOutputSecondaryDeviceId, value))
                {
                    if (_settings?.DualOutput != null && !string.IsNullOrWhiteSpace(value))
                    {
                        _settings.DualOutput.SecondaryDeviceId = value;
                        SaveDualOutputSettingsQuietly();
                    }
                    UpdateDualOutputAdvisor();
                    if (_isDualOutputActive && !_isSyncingDualOutputUi && !string.IsNullOrWhiteSpace(value))
                    {
                        TryStartDualOutput();
                    }
                }
            }
        }

        public double DualOutputSyncOffsetMs
        {
            get => _dualOutputSyncOffsetMs;
            set
            {
                double clamped = Math.Clamp(double.IsFinite(value) ? value : 0.0, 0.0, 400.0);
                if (SetProperty(ref _dualOutputSyncOffsetMs, clamped))
                {
                    OnPropertyChanged(nameof(DualOutputSyncOffsetText));
                    if (_dualOutputEngine != null)
                    {
                        _dualOutputEngine.SyncDelayOffsetMs = clamped;
                    }
                    if (_settings?.DualOutput != null && !_isSyncingDualOutputUi)
                    {
                        _settings.DualOutput.SyncDelayOffsetMs = clamped;
                        SaveDualOutputSettingsQuietly();
                    }
                }
            }
        }

        public string DualOutputSyncOffsetText => $"{(int)Math.Round(_dualOutputSyncOffsetMs)} ms";

        public int DualOutputSecondaryVolumePercent
        {
            get => _dualOutputSecondaryVolumePercent;
            set
            {
                int clamped = Math.Clamp(value, 0, 100);
                if (SetProperty(ref _dualOutputSecondaryVolumePercent, clamped))
                {
                    OnPropertyChanged(nameof(DualOutputSecondaryVolumeText));
                    if (_dualOutputEngine != null)
                    {
                        _dualOutputEngine.SecondaryVolume = clamped / 100f;
                    }
                    if (_settings?.DualOutput != null && !_isSyncingDualOutputUi)
                    {
                        _settings.DualOutput.SecondaryVolumePercent = clamped;
                        SaveDualOutputSettingsQuietly();
                    }
                }
            }
        }

        public string DualOutputSecondaryVolumeText => $"{_dualOutputSecondaryVolumePercent}%";

        public bool ShowDualOutputBtSwapHint
        {
            get => _showDualOutputBtSwapHint;
            set => SetProperty(ref _showDualOutputBtSwapHint, value);
        }

        public string DualOutputAdvisorText
        {
            get => _dualOutputAdvisorText;
            set => SetProperty(ref _dualOutputAdvisorText, value);
        }

        public bool HasDualOutputAdvisorText => !string.IsNullOrWhiteSpace(_dualOutputAdvisorText);

        public bool IsDualOutputLocked => _licenseService != null && !ProFeatureGating.HasAccess(_licenseService, ProFeature.DualOutput);

        public bool HasEnoughDevicesForDualOutput => OutputDevices.Count >= 2;

        public string DualOutputStatusText => _isDualOutputActive
            ? Loc.Get("DualOutput_StatusActive")
            : Loc.Get("DualOutput_StatusOff");

        public void AttachDualOutput(IDualOutputEngine? engine)
        {
            if (_dualOutputEngine != null && _dualOutputStoppedHandler != null)
            {
                _dualOutputEngine.Stopped -= _dualOutputStoppedHandler;
            }

            _dualOutputEngine = engine;
            _dualOutputStoppedHandler = null;

            if (_settings?.DualOutput != null)
            {
                _isSyncingDualOutputUi = true;
                try
                {
                    DualOutputSyncOffsetMs = _settings.DualOutput.SyncDelayOffsetMs;
                    DualOutputSecondaryVolumePercent = _settings.DualOutput.SecondaryVolumePercent;
                    _dualOutputSecondaryDeviceId = string.IsNullOrWhiteSpace(_settings.DualOutput.SecondaryDeviceId)
                        ? null
                        : _settings.DualOutput.SecondaryDeviceId;
                    OnPropertyChanged(nameof(DualOutputSecondaryDeviceId));
                }
                finally
                {
                    _isSyncingDualOutputUi = false;
                }
            }

            if (_dualOutputEngine != null)
            {
                _dualOutputStoppedHandler = (_, _) =>
                {
                    Application.Current?.Dispatcher?.BeginInvoke(() =>
                    {
                        _isSyncingDualOutputUi = true;
                        try
                        {
                            IsDualOutputActive = false;
                        }
                        finally
                        {
                            _isSyncingDualOutputUi = false;
                        }
                    });
                };
                _dualOutputEngine.Stopped += _dualOutputStoppedHandler;
                SyncDualOutputStateFromEngine();
            }

            RefreshDualOutputOptions();
        }

        public void SyncDualOutputStateFromEngine()
        {
            if (_dualOutputEngine == null) return;
            _isSyncingDualOutputUi = true;
            try
            {
                IsDualOutputActive = _dualOutputEngine.IsRunning;
                if (_dualOutputEngine.IsRunning)
                {
                    if (!string.IsNullOrWhiteSpace(_dualOutputEngine.SecondaryDeviceId))
                    {
                        _dualOutputSecondaryDeviceId = _dualOutputEngine.SecondaryDeviceId;
                        OnPropertyChanged(nameof(DualOutputSecondaryDeviceId));
                    }
                    DualOutputSyncOffsetMs = _dualOutputEngine.SyncDelayOffsetMs;
                    DualOutputSecondaryVolumePercent = (int)Math.Round(_dualOutputEngine.SecondaryVolume * 100f);
                }
                OnPropertyChanged(nameof(IsDualOutputLocked));
            }
            finally
            {
                _isSyncingDualOutputUi = false;
            }
        }

        public void RefreshDualOutputOptions()
        {
            var primary = OutputDevices.FirstOrDefault(d => d.IsDefaultConsole) ?? OutputDevices.FirstOrDefault();
            var candidates = OutputDevices
                .Where(d => primary == null || !string.Equals(d.Id, primary.Id, StringComparison.OrdinalIgnoreCase))
                .Select(d => new DualOutputOptionItem
                {
                    Id = d.Id,
                    DisplayName = d.DisplayName,
                    IsBluetooth = d.IsBluetooth
                })
                .ToList();

            string? currentSelected = _dualOutputSecondaryDeviceId;
            DualOutputSecondaryOptions.Clear();
            foreach (var c in candidates) DualOutputSecondaryOptions.Add(c);

            _isSyncingDualOutputUi = true;
            try
            {
                if (!string.IsNullOrWhiteSpace(currentSelected) && candidates.Any(c => string.Equals(c.Id, currentSelected, StringComparison.OrdinalIgnoreCase)))
                {
                    _dualOutputSecondaryDeviceId = candidates.First(c => string.Equals(c.Id, currentSelected, StringComparison.OrdinalIgnoreCase)).Id;
                }
                else
                {
                    _dualOutputSecondaryDeviceId = candidates.FirstOrDefault()?.Id;
                }
                OnPropertyChanged(nameof(DualOutputSecondaryDeviceId));
                OnPropertyChanged(nameof(HasEnoughDevicesForDualOutput));
                OnPropertyChanged(nameof(IsDualOutputLocked));
            }
            finally
            {
                _isSyncingDualOutputUi = false;
            }

            UpdateDualOutputAdvisor();
        }

        public void ToggleDualOutputExpanded()
        {
            IsDualOutputExpanded = !IsDualOutputExpanded;
            if (IsDualOutputExpanded)
            {
                RefreshDualOutputOptions();
                SyncDualOutputStateFromEngine();
            }
        }

        public void ApplyDualOutputSwapToBluetoothPrimary()
        {
            if (string.IsNullOrWhiteSpace(_dualOutputRecommendedPrimaryId) ||
                string.IsNullOrWhiteSpace(_dualOutputRecommendedSecondaryId))
            {
                return;
            }

            string newPrimaryId = _dualOutputRecommendedPrimaryId;
            string newSecondaryId = _dualOutputRecommendedSecondaryId;
            double newOffset = _dualOutputRecommendedOffsetMs;

            try
            {
                ManualDeviceSwitch?.Invoke(newPrimaryId, Core.Interop.EDataFlow.eRender);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            _isSyncingDualOutputUi = true;
            try
            {
                _dualOutputSecondaryDeviceId = newSecondaryId;
                OnPropertyChanged(nameof(DualOutputSecondaryDeviceId));
                DualOutputSyncOffsetMs = newOffset;
            }
            finally
            {
                _isSyncingDualOutputUi = false;
            }

            if (_settings?.DualOutput != null)
            {
                _settings.DualOutput.PrimaryDeviceId = newPrimaryId;
                _settings.DualOutput.SecondaryDeviceId = newSecondaryId;
                _settings.DualOutput.SyncDelayOffsetMs = newOffset;
                SaveDualOutputSettingsQuietly();
            }

            if (_dualOutputEngine != null && ProFeatureGating.HasAccess(_licenseService, ProFeature.DualOutput))
            {
                bool started = _dualOutputEngine.Start(newPrimaryId, newSecondaryId, newOffset, _dualOutputSecondaryVolumePercent / 100f);
                _isSyncingDualOutputUi = true;
                try { IsDualOutputActive = started; }
                finally { _isSyncingDualOutputUi = false; }
            }

            UpdateDualOutputAdvisor();
        }

        private void TryStartDualOutput()
        {
            if (!EnsureFlyoutProFeature(ProFeature.DualOutput, "Pro_FeatureDualOutput"))
            {
                _isSyncingDualOutputUi = true;
                try { IsDualOutputActive = false; }
                finally { _isSyncingDualOutputUi = false; }
                OnPropertyChanged(nameof(IsDualOutputLocked));
                return;
            }

            if (_dualOutputEngine == null)
            {
                _isSyncingDualOutputUi = true;
                try { IsDualOutputActive = false; }
                finally { _isSyncingDualOutputUi = false; }
                return;
            }

            var primary = OutputDevices.FirstOrDefault(d => d.IsDefaultConsole) ?? OutputDevices.FirstOrDefault();
            string? secondaryId = _dualOutputSecondaryDeviceId;
            if (primary == null || string.IsNullOrWhiteSpace(secondaryId) ||
                string.Equals(primary.Id, secondaryId, StringComparison.OrdinalIgnoreCase))
            {
                RefreshDualOutputOptions();
                secondaryId = _dualOutputSecondaryDeviceId;
            }

            if (primary == null || string.IsNullOrWhiteSpace(secondaryId) ||
                string.Equals(primary.Id, secondaryId, StringComparison.OrdinalIgnoreCase))
            {
                _isSyncingDualOutputUi = true;
                try { IsDualOutputActive = false; }
                finally { _isSyncingDualOutputUi = false; }
                return;
            }

            bool ok = _dualOutputEngine.Start(primary.Id, secondaryId, _dualOutputSyncOffsetMs, _dualOutputSecondaryVolumePercent / 100f);
            _isSyncingDualOutputUi = true;
            try
            {
                IsDualOutputActive = ok;
                IsDualOutputExpanded = true;
            }
            finally
            {
                _isSyncingDualOutputUi = false;
            }

            if (_settings?.DualOutput != null)
            {
                _settings.DualOutput.PrimaryDeviceId = primary.Id;
                _settings.DualOutput.SecondaryDeviceId = secondaryId;
                _settings.DualOutput.SyncDelayOffsetMs = _dualOutputSyncOffsetMs;
                _settings.DualOutput.SecondaryVolumePercent = _dualOutputSecondaryVolumePercent;
                SaveDualOutputSettingsQuietly();
            }

            UpdateDualOutputAdvisor();
        }

        private void StopDualOutput()
        {
            _dualOutputEngine?.Stop("Stopped from Flyout");
            _isSyncingDualOutputUi = true;
            try { IsDualOutputActive = false; }
            finally { _isSyncingDualOutputUi = false; }
        }

        private void UpdateDualOutputAdvisor()
        {
            var primary = OutputDevices.FirstOrDefault(d => d.IsDefaultConsole) ?? OutputDevices.FirstOrDefault();
            var secondary = OutputDevices.FirstOrDefault(d => !string.IsNullOrWhiteSpace(_dualOutputSecondaryDeviceId) &&
                string.Equals(d.Id, _dualOutputSecondaryDeviceId, StringComparison.OrdinalIgnoreCase));

            if (primary == null || secondary == null || string.Equals(primary.Id, secondary.Id, StringComparison.OrdinalIgnoreCase))
            {
                ShowDualOutputBtSwapHint = false;
                DualOutputAdvisorText = "";
                OnPropertyChanged(nameof(HasDualOutputAdvisorText));
                return;
            }

            var rec = DualOutputPairingAdvisor.RecommendPairing(
                new AudioDeviceInfo(primary.Id, primary.DisplayName, primary.DisplayName, Core.Interop.EDataFlow.eRender, Core.Interop.DeviceState.Active, true, false, 1f, false, false, null, null, primary.IsBluetooth),
                new AudioDeviceInfo(secondary.Id, secondary.DisplayName, secondary.DisplayName, Core.Interop.EDataFlow.eRender, Core.Interop.DeviceState.Active, false, false, 1f, false, false, null, null, secondary.IsBluetooth));

            _dualOutputRecommendedPrimaryId = rec.RecommendedPrimaryId;
            _dualOutputRecommendedSecondaryId = rec.RecommendedSecondaryId;
            _dualOutputRecommendedOffsetMs = rec.RecommendedSyncDelayOffsetMs;

            if (rec.ShouldSwap)
            {
                ShowDualOutputBtSwapHint = true;
                DualOutputAdvisorText = Loc.Get("DualOutput_BtSwapTip");
            }
            else if (primary.IsBluetooth && !secondary.IsBluetooth)
            {
                ShowDualOutputBtSwapHint = false;
                DualOutputAdvisorText = Loc.Format("DualOutput_BtReadyTip", (int)Math.Round(rec.RecommendedSyncDelayOffsetMs));
            }
            else
            {
                ShowDualOutputBtSwapHint = false;
                DualOutputAdvisorText = "";
            }

            OnPropertyChanged(nameof(HasDualOutputAdvisorText));
        }

        private void SaveDualOutputSettingsQuietly()
        {
            try { SaveSettingsCallback?.Invoke(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }
    }
}
