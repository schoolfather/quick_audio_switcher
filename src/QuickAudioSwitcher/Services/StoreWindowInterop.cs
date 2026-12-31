using System;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Views;
using Windows.Services.Store;

namespace QuickAudioSwitcher.Services
{
    /// <summary>
    /// Desktop (Win32/WPF) apps must bind every StoreContext UI call (purchase, rate &amp; review) to an owner
    /// window, otherwise the Store APIs fail with "Invalid window handle" (0x80070578).
    ///
    /// On .NET 5+ the classic <c>(IInitializeWithWindow)(object)context</c> ComImport cast does NOT work with
    /// CsWinRT projections; <see cref="WinRT.Interop.InitializeWithWindow"/> is the supported way.
    /// </summary>
    public static class StoreWindowInterop
    {
        /// <summary>
        /// Returns true only for interactive app windows that can host a native Store modal dialog.
        /// Excludes click-through / WS_EX_NOACTIVATE / transient overlays (OSD, EdgeVisualizer, Lyrics, MiniPlayer, BT Popup, Splash).
        /// </summary>
        public static bool IsEligibleStoreOwnerType(Type? windowType)
        {
            if (windowType == null) return false;
            return windowType == typeof(FlyoutWindow)
                || windowType == typeof(SettingsWindow)
                || windowType == typeof(PaywallWindow)
                || windowType == typeof(OnboardingWindow)
                || windowType == typeof(SupportStudioWindow);
        }

        /// <summary>
        /// Returns a fresh StoreContext bound to <paramref name="owner"/> (or the best available app window).
        /// A fresh context is used per UI operation because a context can only be initialized once.
        /// </summary>
        public static StoreContext CreateContextForUi(IntPtr owner = default)
        {
            var context = StoreContext.GetDefault();
            IntPtr hwnd = owner != IntPtr.Zero ? owner : ResolveOwnerWindow();
            if (hwnd != IntPtr.Zero)
            {
                try
                {
                    WinRT.Interop.InitializeWithWindow.Initialize(context, hwnd);
                }
                catch (Exception ex)
                {
                    // Already initialized (GetDefault may hand back a shared instance) - safe to continue.
                    DiagnosticLogger.Instance.LogError("[StoreWindowInterop] InitializeWithWindow failed", ex);
                }
            }
            else
            {
                DiagnosticLogger.Instance.LogInfo("[StoreWindowInterop] No owner window available for Store UI call.");
            }
            return context;
        }

        /// <summary>Active visible interactive WPF window, else any visible interactive one. Must be called on the UI thread.</summary>
        public static Window? ResolveOwnerWpfWindow()
        {
            var app = Application.Current;
            if (app == null) return null;

            if (!app.Dispatcher.CheckAccess())
            {
                return app.Dispatcher.Invoke(ResolveOwnerWpfWindow);
            }

            var windows = app.Windows.OfType<Window>()
                .Where(w => w.IsVisible && IsEligibleStoreOwnerType(w.GetType()))
                .ToList();
            return windows.FirstOrDefault(w => w.IsActive) ?? windows.FirstOrDefault();
        }

        /// <summary>Active visible interactive WPF window handle, else any visible interactive one. Must be called on the UI thread.</summary>
        public static IntPtr ResolveOwnerWindow()
        {
            var owner = ResolveOwnerWpfWindow();
            return owner == null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle;
        }

        public static IntPtr GetHandle(Window? window) =>
            window == null ? IntPtr.Zero : new WindowInteropHelper(window).EnsureHandle();
    }
}
