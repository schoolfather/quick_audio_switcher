using System;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Services
{
    public enum PresentationPrivacyState
    {
        Off = 0,
        NeutralPill = 1,
        HideAllOverlays = 2
    }

    /// <summary>
    /// Free Presentation Privacy Mode ("Hide sensitive content on Island", PDF 2 p.6):
    /// replaces track title, calendar tasks/names, and QAS notices with a neutral pill
    /// or hides floating QAS overlays while keeping audio hotkeys and tray exit active.
    /// </summary>
    public sealed class PresentationPrivacyController
    {
        private readonly AppSettings _settings;
        private PresentationPrivacyState _state;

        public event EventHandler<PresentationPrivacyState>? StateChanged;

        public PresentationPrivacyState CurrentState => _state;
        public bool IsActive => _state != PresentationPrivacyState.Off;
        public bool ShouldHideAllOverlays => _state == PresentationPrivacyState.HideAllOverlays;
        public bool ShouldMaskIslandContent => _state == PresentationPrivacyState.NeutralPill;

        public PresentationPrivacyController(AppSettings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _state = Parse(_settings.General.PresentationPrivacyMode);
        }

        public void ToggleNeutralPrivacy()
        {
            SetState(IsActive ? PresentationPrivacyState.Off : PresentationPrivacyState.NeutralPill);
        }

        public void SetState(PresentationPrivacyState next)
        {
            if (_state == next) return;
            _state = next;
            _settings.General.PresentationPrivacyMode = next.ToString();
            StateChanged?.Invoke(this, next);
        }

        /// <summary>
        /// Synchronizes controller state from <see cref="AppSettings.General"/> (e.g. when changed in Settings).
        /// </summary>
        public void SyncFromSettings()
        {
            var next = Parse(_settings.General.PresentationPrivacyMode);
            if (_state == next) return;
            _state = next;
            StateChanged?.Invoke(this, next);
        }

        public static PresentationPrivacyState Parse(string? raw)
        {
            if (string.Equals(raw, "NeutralPill", StringComparison.OrdinalIgnoreCase))
                return PresentationPrivacyState.NeutralPill;
            if (string.Equals(raw, "HideAllOverlays", StringComparison.OrdinalIgnoreCase))
                return PresentationPrivacyState.HideAllOverlays;
            return PresentationPrivacyState.Off;
        }
    }
}
