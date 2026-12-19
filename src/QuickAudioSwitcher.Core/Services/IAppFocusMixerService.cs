using System;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Per-app Soft Focus (15% background ducking) and Quick Reset All to 100% for the Per-App Volume Mixer.
    /// Integrates with <see cref="SessionOwnershipLedger"/> so manual user volume edits and overlapping
    /// automated sessions are respected when restoring.
    /// </summary>
    public interface IAppFocusMixerService : IDisposable
    {
        bool IsFocusActive { get; }
        string? FocusedProcessKey { get; }
        string? FocusedDisplayName { get; }

        event EventHandler? FocusStateChanged;

        /// <summary>
        /// Toggles Soft Focus (15% duck for all other active non-muted sessions) for the given app.
        /// Returns <c>true</c> if Soft Focus is now active on this app, or <c>false</c> if focus was exited.
        /// </summary>
        bool ToggleFocus(string processKey, string displayName);

        /// <summary>
        /// Exits Soft Focus, selectively restoring all ducked sessions that were not manually modified by the user.
        /// </summary>
        void ExitFocus();

        /// <summary>
        /// Exits Soft Focus if active, then sets all active sessions to 100% (1.0f) while keeping user mute states intact.
        /// </summary>
        void ResetAllToFullVolume();

        /// <summary>
        /// Detects the current foreground window's audio session and toggles Soft Focus on it.
        /// Returns <c>true</c> if focus state changed, <c>false</c> if no matching audio session was found while inactive.
        /// </summary>
        bool ToggleFocusForForegroundApp(out string? appName, out bool isNowFocused);
    }
}
