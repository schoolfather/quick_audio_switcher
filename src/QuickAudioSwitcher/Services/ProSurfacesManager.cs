using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Views;

namespace QuickAudioSwitcher.Services
{
    /// <summary>
    /// Coordinates the 4 standalone PRO Desktop Surfaces (Side Edge Notch, Streamer Glass HUD,
    /// Taskbar Spectrum Dock, Rounded Screen Corners) plus the 10-second in-notch Live Preview experience.
    /// </summary>
    public sealed class ProSurfacesManager : IDisposable
    {
        private readonly AppSettings _settings;
        private readonly ILicenseService? _license;
        private readonly IAudioDeviceService _devices;
        private readonly IAudioSessionService _sessions;
        private readonly IChatMixEngine? _chatMix;
        private readonly IMicrophoneWatcher? _micWatcher;
        private readonly Action? _quickSwitchOutput;
        private readonly Action? _saveSettings;

        private SideEdgeNotchWindow? _sideEdgeNotch;
        private StreamerHudWindow? _streamerHud;
        private TaskbarSpectrumDockWindow? _spectrumDock;
        private ScreenCornersWindow? _screenCorners;

        private DispatcherTimer? _previewTimer;
        private DispatcherTimer? _safetyTimer;
        private int _previewSecondsRemaining;
        private Color _currentAccentColor = IslandThemeEngine.ResolveAccentColor(null, null);
        private bool _disposed;

        public bool IsPreviewActive { get; private set; }

        public bool CanShowProSurfaces => _license == null || _license.IsPro;

        public bool IsSideEdgeNotchActive => CanShowProSurfaces && _settings.DynamicIsland.SideEdgeNotchEnabled;

        public event Action? OpenPaywallRequested;
        public event Action<int>? PreviewSecondsRemainingChanged;

        public ProSurfacesManager(
            AppSettings settings,
            ILicenseService? license,
            IAudioDeviceService devices,
            IAudioSessionService sessions,
            IChatMixEngine? chatMix,
            IMicrophoneWatcher? micWatcher,
            Action? quickSwitchOutput = null,
            Action? saveSettings = null)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _license = license;
            _devices = devices;
            _sessions = sessions;
            _chatMix = chatMix;
            _micWatcher = micWatcher;
            _quickSwitchOutput = quickSwitchOutput;
            _saveSettings = saveSettings;

            if (_devices != null)
            {
                _devices.DeviceVolumeChanged += OnDeviceVolumeChanged;
            }
        }

        private static DynamicIslandWindow? FindDynamicIsland() =>
            Application.Current?.Windows.OfType<DynamicIslandWindow>().FirstOrDefault();

        /// <summary>
        /// Opens the real expanded Dynamic Island notch on the Controls tab for <paramref name="duration"/>
        /// with an unobtrusive in-notch countdown chip, then smoothly collapses and shows an inline dismissible
        /// "Unlock Pro" prompt (never spawning standalone preview windows or popping PaywallWindow directly).
        /// </summary>
        public void StartLivePreview(TimeSpan duration)
        {
            if (_disposed) return;

            int totalSeconds = Math.Max(1, (int)Math.Ceiling(duration.TotalSeconds));
            IsPreviewActive = true;
            _previewSecondsRemaining = totalSeconds;
            PreviewSecondsRemainingChanged?.Invoke(_previewSecondsRemaining);

            RunOnUi(() =>
            {
                if (_disposed || !IsPreviewActive) return;

                try
                {
                    _previewTimer?.Stop();
                    _safetyTimer?.Stop();

                    FindDynamicIsland()?.StartProPreview(_previewSecondsRemaining);

                    _previewTimer ??= CreatePreviewTimer();
                    _previewTimer.Start();

                    _safetyTimer ??= CreateSafetyTimer();
                    _safetyTimer.Interval = TimeSpan.FromSeconds(totalSeconds + 2);
                    _safetyTimer.Start();
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                    StopLivePreview();
                }
            });
        }

        /// <summary>Stops an active live preview immediately without showing the unlock prompt.</summary>
        public void StopLivePreview()
        {
            if (_disposed && !IsPreviewActive) return;

            bool wasActive = IsPreviewActive;
            IsPreviewActive = false;
            _previewSecondsRemaining = 0;
            if (wasActive)
            {
                PreviewSecondsRemainingChanged?.Invoke(0);
            }

            RunOnUi(() =>
            {
                try
                {
                    _previewTimer?.Stop();
                    _safetyTimer?.Stop();
                    FindDynamicIsland()?.EndProPreview(showUnlockPrompt: false);

                    if (!_disposed)
                    {
                        RefreshCore();
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
            });
        }

        /// <summary>Creates/shows or hides each of the 4 windows cleanly on the UI dispatcher.</summary>
        public void Refresh()
        {
            if (_disposed) return;
            RunOnUi(RefreshCore);
        }

        /// <summary>Triggers a subtle ambient pulse on the rounded screen corners when audio devices switch.</summary>
        public void NotifyDeviceSwitched()
        {
            if (_disposed) return;
            RunOnUi(() =>
            {
                if (_screenCorners is { IsVisible: true })
                {
                    _screenCorners.PulseAccent();
                }
            });
        }

        /// <summary>Applies the active theme accent color to all standalone Pro desktop surfaces.</summary>
        public void ApplyAccentColor(Color accent)
        {
            if (_disposed) return;
            _currentAccentColor = accent;
            RunOnUi(() =>
            {
                if (_disposed) return;
                _sideEdgeNotch?.ApplyAccentColor(accent);
                _streamerHud?.ApplyAccentColor(accent);
                _spectrumDock?.ApplyAccentColor(accent);
                _screenCorners?.ApplyAccentColor(accent);
            });
        }

        /// <summary>Pops the Side-Edge Notch open briefly to display Master Volume.</summary>
        public void PopSideEdgeVolume()
        {
            if (_disposed) return;
            RunOnUi(() =>
            {
                if (_disposed) return;
                _sideEdgeNotch?.PopVolumeBriefly();
            });
        }

        /// <summary>Unlocks click-through mode on the Streamer Glass HUD so the user can reposition it.</summary>
        public void UnlockStreamerHudClickThrough()
        {
            if (_disposed) return;
            _settings.DynamicIsland.StreamerHudClickThrough = false;
            RunOnUi(() =>
            {
                if (_disposed) return;
                _streamerHud?.SetClickThrough(false);
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_devices != null)
            {
                _devices.DeviceVolumeChanged -= OnDeviceVolumeChanged;
            }

            RunOnUi(() =>
            {
                _previewTimer?.Stop();
                _previewTimer = null;
                _safetyTimer?.Stop();
                _safetyTimer = null;
                IsPreviewActive = false;

                try { FindDynamicIsland()?.EndProPreview(showUnlockPrompt: false); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

                CloseWindow(ref _sideEdgeNotch);
                CloseWindow(ref _streamerHud);
                CloseWindow(ref _spectrumDock);
                CloseWindow(ref _screenCorners);
            });
        }

        private void OnDeviceVolumeChanged(object? sender, (string DeviceId, float Volume, bool IsMuted) ev)
        {
            if (_disposed) return;
            RunOnUi(() =>
            {
                if (_disposed || _sideEdgeNotch is not { IsVisible: true }) return;
                var defaultOut = _devices?.GetDefaultDevice(EDataFlow.eRender, ERole.eMultimedia);
                if (defaultOut != null && string.Equals(defaultOut.Id, ev.DeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    _sideEdgeNotch.PopVolumeBriefly();
                }
            });
        }

        private void RefreshCore()
        {
            if (_disposed) return;

            var d = _settings.DynamicIsland;
            bool allow = CanShowProSurfaces;

            bool showSideEdge = allow && d.SideEdgeNotchEnabled;
            bool showSpectrumDock = allow && d.TaskbarSpectrumDockEnabled;
            // Unified 3-in-1 Dock absorbs Streamer HUD when Spectrum Dock is active (eliminates redundant bottom-right bars).
            bool showStreamerHud = !showSpectrumDock && allow && d.StreamerGlassHudEnabled;
            bool showScreenCorners = allow && d.RoundedScreenCornersEnabled;

            if (showSideEdge && _devices != null)
            {
                if (_sideEdgeNotch == null)
                {
                    _sideEdgeNotch = new SideEdgeNotchWindow(_settings, _devices, _sessions, _chatMix);
                    _sideEdgeNotch.ApplyAccentColor(_currentAccentColor);
                }
                _sideEdgeNotch.RefreshLayout();
                if (!_sideEdgeNotch.IsVisible) _sideEdgeNotch.Show();
            }
            else if (_sideEdgeNotch is { IsVisible: true })
            {
                _sideEdgeNotch.Hide();
            }

            if (showStreamerHud && _devices != null)
            {
                if (_streamerHud == null)
                {
                    _streamerHud = new StreamerHudWindow(_settings, _devices, _chatMix, _micWatcher);
                    _streamerHud.SettingsChanged += () => _saveSettings?.Invoke();
                    _streamerHud.ApplyAccentColor(_currentAccentColor);
                }
                _streamerHud.RefreshSettings();
                if (!_streamerHud.IsVisible) _streamerHud.Show();
            }
            else if (_streamerHud is { IsVisible: true })
            {
                _streamerHud.Hide();
            }

            if (showSpectrumDock && _devices != null)
            {
                if (_spectrumDock == null)
                {
                    _spectrumDock = new TaskbarSpectrumDockWindow(_devices, _micWatcher, _quickSwitchOutput);
                    _spectrumDock.ApplyAccentColor(_currentAccentColor);
                }
                _spectrumDock.Reposition();
                if (!_spectrumDock.IsVisible) _spectrumDock.Show();
            }
            else if (_spectrumDock is { IsVisible: true })
            {
                _spectrumDock.Hide();
            }

            if (showScreenCorners)
            {
                if (_screenCorners == null)
                {
                    _screenCorners = new ScreenCornersWindow(_devices, _micWatcher);
                    _screenCorners.ApplyAccentColor(_currentAccentColor);
                }
                _screenCorners.RefreshBounds();
                if (!_screenCorners.IsVisible) _screenCorners.Show();
            }
            else if (_screenCorners is { IsVisible: true })
            {
                _screenCorners.Hide();
            }
        }

        private DispatcherTimer CreatePreviewTimer()
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) =>
            {
                try
                {
                    if (_disposed || !IsPreviewActive)
                    {
                        timer.Stop();
                        _safetyTimer?.Stop();
                        return;
                    }

                    _previewSecondsRemaining--;
                    if (_previewSecondsRemaining > 0)
                    {
                        FindDynamicIsland()?.UpdateProPreviewCountdown(_previewSecondsRemaining);
                        PreviewSecondsRemainingChanged?.Invoke(_previewSecondsRemaining);
                    }
                    else
                    {
                        timer.Stop();
                        _safetyTimer?.Stop();
                        IsPreviewActive = false;
                        _previewSecondsRemaining = 0;
                        PreviewSecondsRemainingChanged?.Invoke(0);
                        FindDynamicIsland()?.EndProPreview(showUnlockPrompt: true);
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                    StopLivePreview();
                }
            };
            return timer;
        }

        private DispatcherTimer CreateSafetyTimer()
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (IsPreviewActive)
                {
                    StopLivePreview();
                }
            };
            return timer;
        }

        private static void CloseWindow<T>(ref T? window) where T : Window
        {
            if (window == null) return;
            try { window.Close(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            window = null;
        }

        private static void RunOnUi(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            if (dispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                dispatcher.BeginInvoke(action);
            }
        }
    }
}
