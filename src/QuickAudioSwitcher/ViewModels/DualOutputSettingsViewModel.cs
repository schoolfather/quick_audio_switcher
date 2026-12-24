using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.DualOutput;
using QuickAudioSwitcher.Localization;

namespace QuickAudioSwitcher.ViewModels
{
    public sealed class DualOutputSettingsViewModel : ViewModelBase
    {
        private readonly AppSettings _settings;
        private readonly IAudioDeviceService _deviceService;
        private readonly ILicenseService? _licenseService;
        private readonly Action _onChanged;
        private readonly Action? _onRequestPaywall;
        private IDualOutputEngine? _engine;
        private EventHandler<DualOutputStoppedEventArgs>? _stoppedHandler;
        private bool _isSyncing;
        private bool _isRunning;
        private string? _primaryDeviceId;
        private string? _secondaryDeviceId;
        private string _advisorText = "";
        private bool _showBtSwapHint;
        private string _recommendedPrimaryId = "";
        private string _recommendedSecondaryId = "";
        private double _recommendedOffsetMs = 180.0;

        public ObservableCollection<DualOutputOptionItem> OutputDevices { get; } = [];
        public ObservableCollection<DualOutputOptionItem> SecondaryDevices { get; } = [];

        public DualOutputSettingsViewModel(
            AppSettings settings,
            IAudioDeviceService deviceService,
            ILicenseService? licenseService,
            Action onChanged,
            Action? onRequestPaywall = null)
        {
            _settings = settings;
            _deviceService = deviceService;
            _licenseService = licenseService;
            _onChanged = onChanged;
            _onRequestPaywall = onRequestPaywall;

            _settings.DualOutput ??= new DualOutputSettings();
            _primaryDeviceId = _settings.DualOutput.PrimaryDeviceId;
            _secondaryDeviceId = _settings.DualOutput.SecondaryDeviceId;
            RefreshDevices();
        }

        public bool IsRunning
        {
            get => _isRunning;
            set
            {
                if (_isSyncing)
                {
                    if (SetProperty(ref _isRunning, value))
                    {
                        OnPropertyChanged(nameof(StatusText));
                    }
                    return;
                }

                if (value == _isRunning) return;
                if (value) TryStart();
                else Stop();
            }
        }

        public string StatusText => _isRunning
            ? Loc.Get("DualOutput_StatusActive")
            : Loc.Get("DualOutput_StatusOff");

        public bool IsLocked => _licenseService != null && !ProFeatureGating.HasAccess(_licenseService, ProFeature.DualOutput);

        public string? PrimaryDeviceId
        {
            get => _primaryDeviceId;
            set
            {
                if (SetProperty(ref _primaryDeviceId, value))
                {
                    _settings.DualOutput.PrimaryDeviceId = value ?? "";
                    RefreshSecondaryCandidates();
                    UpdateAdvisor();
                    _onChanged();
                    if (_isRunning && !_isSyncing) TryStart();
                }
            }
        }

        public string? SecondaryDeviceId
        {
            get => _secondaryDeviceId;
            set
            {
                if (SetProperty(ref _secondaryDeviceId, value))
                {
                    _settings.DualOutput.SecondaryDeviceId = value ?? "";
                    UpdateAdvisor();
                    _onChanged();
                    if (_isRunning && !_isSyncing) TryStart();
                }
            }
        }

        public double SyncDelayOffsetMs
        {
            get => _settings.DualOutput.SyncDelayOffsetMs;
            set
            {
                double clamped = Math.Clamp(double.IsFinite(value) ? value : 0.0, 0.0, 400.0);
                if (Math.Abs(_settings.DualOutput.SyncDelayOffsetMs - clamped) < 0.01) return;
                _settings.DualOutput.SyncDelayOffsetMs = clamped;
                if (_engine != null) _engine.SyncDelayOffsetMs = clamped;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SyncDelayOffsetText));
                _onChanged();
            }
        }

        public string SyncDelayOffsetText => $"{(int)Math.Round(SyncDelayOffsetMs)} ms";

        public int SecondaryVolumePercent
        {
            get => _settings.DualOutput.SecondaryVolumePercent;
            set
            {
                int clamped = Math.Clamp(value, 0, 100);
                if (_settings.DualOutput.SecondaryVolumePercent == clamped) return;
                _settings.DualOutput.SecondaryVolumePercent = clamped;
                if (_engine != null) _engine.SecondaryVolume = clamped / 100f;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SecondaryVolumeText));
                _onChanged();
            }
        }

        public string SecondaryVolumeText => $"{SecondaryVolumePercent}%";

        public bool ShowBtSwapHint
        {
            get => _showBtSwapHint;
            set => SetProperty(ref _showBtSwapHint, value);
        }

        public string AdvisorText
        {
            get => _advisorText;
            set => SetProperty(ref _advisorText, value);
        }

        public bool HasAdvisorText => !string.IsNullOrWhiteSpace(_advisorText);

        public void AttachEngine(IDualOutputEngine? engine)
        {
            if (_engine != null && _stoppedHandler != null)
            {
                _engine.Stopped -= _stoppedHandler;
            }

            _engine = engine;
            _stoppedHandler = null;

            if (_engine != null)
            {
                _stoppedHandler = (_, _) =>
                {
                    Application.Current?.Dispatcher?.BeginInvoke(() =>
                    {
                        _isSyncing = true;
                        try { IsRunning = false; }
                        finally { _isSyncing = false; }
                    });
                };
                _engine.Stopped += _stoppedHandler;
                _isSyncing = true;
                try
                {
                    IsRunning = _engine.IsRunning;
                    if (_engine.IsRunning)
                    {
                        if (!string.IsNullOrWhiteSpace(_engine.PrimaryDeviceId))
                            PrimaryDeviceId = _engine.PrimaryDeviceId;
                        if (!string.IsNullOrWhiteSpace(_engine.SecondaryDeviceId))
                            SecondaryDeviceId = _engine.SecondaryDeviceId;
                    }
                }
                finally
                {
                    _isSyncing = false;
                }
            }

            OnPropertyChanged(nameof(IsLocked));
        }

        public void RefreshDevices()
        {
            var active = _deviceService.GetActiveDevices(EDataFlow.eRender)
                .Select(d => new DualOutputOptionItem
                {
                    Id = d.Id,
                    DisplayName = d.DisplayName,
                    IsBluetooth = d.IsBluetooth
                })
                .ToList();

            var defaultPrimary = _deviceService.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);

            _isSyncing = true;
            try
            {
                OutputDevices.Clear();
                foreach (var item in active) OutputDevices.Add(item);

                if (string.IsNullOrWhiteSpace(_primaryDeviceId) ||
                    !active.Any(a => string.Equals(a.Id, _primaryDeviceId, StringComparison.OrdinalIgnoreCase)))
                {
                    _primaryDeviceId = defaultPrimary?.Id ?? active.FirstOrDefault()?.Id ?? "";
                    OnPropertyChanged(nameof(PrimaryDeviceId));
                }
            }
            finally
            {
                _isSyncing = false;
            }

            RefreshSecondaryCandidates();
            UpdateAdvisor();
        }

        public void ApplySwapToBluetoothPrimary()
        {
            if (string.IsNullOrWhiteSpace(_recommendedPrimaryId) ||
                string.IsNullOrWhiteSpace(_recommendedSecondaryId))
            {
                return;
            }

            _isSyncing = true;
            try
            {
                _primaryDeviceId = _recommendedPrimaryId;
                _secondaryDeviceId = _recommendedSecondaryId;
                _settings.DualOutput.PrimaryDeviceId = _recommendedPrimaryId;
                _settings.DualOutput.SecondaryDeviceId = _recommendedSecondaryId;
                OnPropertyChanged(nameof(PrimaryDeviceId));
                OnPropertyChanged(nameof(SecondaryDeviceId));
                RefreshSecondaryCandidates();
            }
            finally
            {
                _isSyncing = false;
            }

            SyncDelayOffsetMs = _recommendedOffsetMs;
            UpdateAdvisor();
            _onChanged();

            if (_isRunning)
            {
                TryStart();
            }
        }

        private void RefreshSecondaryCandidates()
        {
            var candidates = OutputDevices
                .Where(d => string.IsNullOrWhiteSpace(_primaryDeviceId) ||
                            !string.Equals(d.Id, _primaryDeviceId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            _isSyncing = true;
            try
            {
                SecondaryDevices.Clear();
                foreach (var c in candidates) SecondaryDevices.Add(c);

                if (string.IsNullOrWhiteSpace(_secondaryDeviceId) ||
                    !candidates.Any(c => string.Equals(c.Id, _secondaryDeviceId, StringComparison.OrdinalIgnoreCase)))
                {
                    _secondaryDeviceId = candidates.FirstOrDefault()?.Id ?? "";
                    OnPropertyChanged(nameof(SecondaryDeviceId));
                }
            }
            finally
            {
                _isSyncing = false;
            }
        }

        private void TryStart()
        {
            if (_licenseService != null && !ProFeatureGating.HasAccess(_licenseService, ProFeature.DualOutput))
            {
                _isSyncing = true;
                try { IsRunning = false; }
                finally { _isSyncing = false; }
                OnPropertyChanged(nameof(IsLocked));
                _onRequestPaywall?.Invoke();
                return;
            }

            if (_engine == null ||
                string.IsNullOrWhiteSpace(_primaryDeviceId) ||
                string.IsNullOrWhiteSpace(_secondaryDeviceId) ||
                string.Equals(_primaryDeviceId, _secondaryDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                _isSyncing = true;
                try { IsRunning = false; }
                finally { _isSyncing = false; }
                return;
            }

            bool ok = _engine.Start(_primaryDeviceId, _secondaryDeviceId, SyncDelayOffsetMs, SecondaryVolumePercent / 100f);
            _isSyncing = true;
            try { IsRunning = ok; }
            finally { _isSyncing = false; }
        }

        private void Stop()
        {
            _engine?.Stop("Stopped from Settings");
            _isSyncing = true;
            try { IsRunning = false; }
            finally { _isSyncing = false; }
        }

        private void UpdateAdvisor()
        {
            var p = OutputDevices.FirstOrDefault(d => string.Equals(d.Id, _primaryDeviceId, StringComparison.OrdinalIgnoreCase));
            var s = OutputDevices.FirstOrDefault(d => string.Equals(d.Id, _secondaryDeviceId, StringComparison.OrdinalIgnoreCase));
            if (p == null || s == null || string.Equals(p.Id, s.Id, StringComparison.OrdinalIgnoreCase))
            {
                ShowBtSwapHint = false;
                AdvisorText = "";
                OnPropertyChanged(nameof(HasAdvisorText));
                return;
            }

            var rec = DualOutputPairingAdvisor.RecommendPairing(
                new AudioDeviceInfo(p.Id, p.DisplayName, p.DisplayName, EDataFlow.eRender, DeviceState.Active, true, false, 1f, false, false, null, null, p.IsBluetooth),
                new AudioDeviceInfo(s.Id, s.DisplayName, s.DisplayName, EDataFlow.eRender, DeviceState.Active, false, false, 1f, false, false, null, null, s.IsBluetooth));

            _recommendedPrimaryId = rec.RecommendedPrimaryId;
            _recommendedSecondaryId = rec.RecommendedSecondaryId;
            _recommendedOffsetMs = rec.RecommendedSyncDelayOffsetMs;

            if (rec.ShouldSwap)
            {
                ShowBtSwapHint = true;
                AdvisorText = Loc.Get("DualOutput_BtSwapTip");
            }
            else if (p.IsBluetooth && !s.IsBluetooth)
            {
                ShowBtSwapHint = false;
                AdvisorText = Loc.Format("DualOutput_BtReadyTip", (int)Math.Round(rec.RecommendedSyncDelayOffsetMs));
            }
            else
            {
                ShowBtSwapHint = false;
                AdvisorText = "";
            }

            OnPropertyChanged(nameof(HasAdvisorText));
        }

        public void Dispose()
        {
            if (_engine != null && _stoppedHandler != null)
            {
                _engine.Stopped -= _stoppedHandler;
                _stoppedHandler = null;
            }
        }
    }
}
