using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public class MockLicenseService : ILicenseService
    {
        private LicenseStatus _currentStatus;
        private readonly object _lock = new();
        private bool _isTrialStarted;
        private DateTime? _trialStartDateUtc;
        private int _trialDurationDays = 7;
        private readonly Dictionary<ProFeature, int> _freeUsesUsed = new();

        public event EventHandler<LicenseStatus>? LicenseChanged;

        public LicenseStatus CurrentStatus
        {
            get
            {
                lock (_lock)
                {
                    return _currentStatus;
                }
            }
        }

        public bool IsPro
        {
            get
            {
                lock (_lock)
                {
                    if (_currentStatus == LicenseStatus.ProLifetime) return true;
                    if (_currentStatus == LicenseStatus.TrialActive)
                    {
                        if (!_isTrialStarted || !_trialStartDateUtc.HasValue) return true;
                        return (DateTime.UtcNow - _trialStartDateUtc.Value).TotalDays < _trialDurationDays;
                    }
                    return false;
                }
            }
        }

        public bool IsTrialStarted
        {
            get
            {
                lock (_lock)
                {
                    return _isTrialStarted;
                }
            }
        }

        public bool IsTrialActive
        {
            get
            {
                lock (_lock)
                {
                    if (!_isTrialStarted || !_trialStartDateUtc.HasValue) return false;
                    return (DateTime.UtcNow - _trialStartDateUtc.Value).TotalDays < _trialDurationDays;
                }
            }
        }

        public bool IsTrialExpired
        {
            get
            {
                lock (_lock)
                {
                    if (!_isTrialStarted || !_trialStartDateUtc.HasValue) return false;
                    return (DateTime.UtcNow - _trialStartDateUtc.Value).TotalDays >= _trialDurationDays;
                }
            }
        }

        public int DaysRemainingInTrial
        {
            get
            {
                lock (_lock)
                {
                    if (!_isTrialStarted || !_trialStartDateUtc.HasValue) return 0;
                    double remaining = _trialDurationDays - (DateTime.UtcNow - _trialStartDateUtc.Value).TotalDays;
                    return remaining > 0 ? (int)Math.Ceiling(remaining) : 0;
                }
            }
        }

        public MockLicenseService(LicenseStatus initialStatus = LicenseStatus.Free)
        {
            _currentStatus = initialStatus;
            if (initialStatus == LicenseStatus.TrialActive)
            {
                _isTrialStarted = true;
                _trialStartDateUtc = DateTime.UtcNow;
            }
        }

        public bool StartTrial()
        {
            lock (_lock)
            {
                if (_isTrialStarted) return false;
                _isTrialStarted = true;
                _trialStartDateUtc = DateTime.UtcNow;
                _currentStatus = LicenseStatus.TrialActive;
            }

            LicenseChanged?.Invoke(this, LicenseStatus.TrialActive);
            return true;
        }

        public void SetTrialState(bool started, DateTime? startDate, int durationDays = 7)
        {
            lock (_lock)
            {
                _isTrialStarted = started;
                _trialStartDateUtc = startDate;
                _trialDurationDays = durationDays;
                if (started && IsTrialActive)
                {
                    _currentStatus = LicenseStatus.TrialActive;
                }
            }
        }

        public void SetLicenseStatus(LicenseStatus status)
        {
            LicenseStatus oldStatus;
            lock (_lock)
            {
                oldStatus = _currentStatus;
                if (oldStatus == status) return;
                _currentStatus = status;
            }

            LicenseChanged?.Invoke(this, status);
        }

        public Task InitializeAsync()
        {
            return Task.CompletedTask;
        }

        public Task<bool> CheckLicenseAsync()
        {
            return Task.FromResult(IsPro);
        }

        public Task<PurchaseResult> PurchaseProAsync()
        {
            SetLicenseStatus(LicenseStatus.ProLifetime);
            return Task.FromResult(PurchaseResult.Success());
        }

        public Task<bool> RestorePurchasesAsync()
        {
            SetLicenseStatus(LicenseStatus.ProLifetime);
            return Task.FromResult(true);
        }

        public int GetRemainingFreeUses(ProFeature feature)
        {
            lock (_lock)
            {
                if (IsPro) return ILicenseService.MaxFreeUsesPerFeature;
                int used = _freeUsesUsed.TryGetValue(feature, out var count) ? count : 0;
                return Math.Max(0, ILicenseService.MaxFreeUsesPerFeature - used);
            }
        }

        public bool TryConsumeFreeUse(ProFeature feature)
        {
            lock (_lock)
            {
                if (IsPro) return true;
                int used = _freeUsesUsed.TryGetValue(feature, out var count) ? count : 0;
                if (used >= ILicenseService.MaxFreeUsesPerFeature) return false;
                _freeUsesUsed[feature] = used + 1;
                return true;
            }
        }

        public bool CanUseFeature(ProFeature feature)
        {
            lock (_lock)
            {
                return IsPro || GetRemainingFreeUses(feature) > 0;
            }
        }
    }
}
