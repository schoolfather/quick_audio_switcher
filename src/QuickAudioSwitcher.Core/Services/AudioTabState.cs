using System;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// State machine for the 2-state Audio tab (Compact vs Detailed) with 300ms rapid-click debounce,
    /// Esc collapse, and optional remember-expanded persistence.
    /// </summary>
    public sealed class AudioTabState
    {
        public static readonly TimeSpan ToggleDebounce = TimeSpan.FromMilliseconds(300);

        private DateTime _lastToggleUtc = DateTime.MinValue;

        public bool IsExpanded { get; private set; }

        /// <summary>Called when switching to the Audio tab from another tab.</summary>
        public void EnterFromOtherTab(bool rememberExpanded, bool lastExpanded)
        {
            IsExpanded = rememberExpanded && lastExpanded;
        }

        /// <summary>
        /// Toggles Compact &lt;-&gt; Detailed when clicking the active Audio tab again.
        /// Ignores clicks closer than 300ms apart.
        /// </summary>
        public bool TryToggle(DateTime utcNow)
        {
            if (_lastToggleUtc != DateTime.MinValue && (utcNow - _lastToggleUtc) < ToggleDebounce)
                return false;

            _lastToggleUtc = utcNow;
            IsExpanded = !IsExpanded;
            return true;
        }

        /// <summary>Collapses Detailed -&gt; Compact on Esc. Returns true if state changed.</summary>
        public bool Collapse()
        {
            if (!IsExpanded) return false;
            IsExpanded = false;
            return true;
        }
    }
}
