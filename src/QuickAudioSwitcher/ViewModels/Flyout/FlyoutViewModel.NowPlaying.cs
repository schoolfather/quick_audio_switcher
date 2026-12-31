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
        // ---------- Module 2: Compact Now Playing & Presentation Privacy ----------

        public bool IsPresentationPrivacyActive => _isPresentationPrivacyActive;

        public bool HasNowPlaying => _currentMedia != null && (!string.IsNullOrWhiteSpace(_currentMedia.Title) || _currentMedia.IsPlaying);

        public bool ShowNowPlaying => HasNowPlaying;

        public string NowPlayingTitle => _isPresentationPrivacyActive
            ? Loc.Get("Flyout_PrivacyHiddenTitle")
            : (_currentMedia?.Title ?? "");

        public string NowPlayingSubtitle
        {
            get
            {
                if (_isPresentationPrivacyActive)
                    return Loc.Get("Flyout_PrivacyHiddenSubtitle");
                if (_currentMedia == null)
                    return "";
                bool hasArtist = !string.IsNullOrWhiteSpace(_currentMedia.Artist);
                bool hasSource = !string.IsNullOrWhiteSpace(_currentMedia.SourceApp);
                if (hasArtist && hasSource)
                    return $"{_currentMedia.Artist} · {_currentMedia.SourceApp}";
                return hasArtist ? _currentMedia.Artist : (_currentMedia.SourceApp ?? "");
            }
        }

        public bool IsMediaPlaying => _currentMedia?.IsPlaying == true;
        public bool CanMediaPrevious => _currentMedia?.CanPrevious == true;
        public bool CanMediaNext => _currentMedia?.CanNext == true;
        public bool CanMediaPlayPause => _currentMedia?.CanPlayPause ?? true;
        public Wpf.Ui.Controls.SymbolRegular PlayPauseSymbol => IsMediaPlaying
            ? Wpf.Ui.Controls.SymbolRegular.Pause24
            : Wpf.Ui.Controls.SymbolRegular.Play24;

        public System.Windows.Media.ImageSource? NowPlayingArtwork => _isPresentationPrivacyActive ? null : _cachedArtImage;
        public bool HasNowPlayingArtwork => NowPlayingArtwork != null;
        public bool ShowNowPlayingPrivacyIcon => _isPresentationPrivacyActive;

        // ---------- v5.1.1: Adaptive Album-Art Glow, Mini Visualizer & Synced Lyrics ----------

        public bool ShowAlbumArtVisualizer => !_isPresentationPrivacyActive && (_settings?.SoundLab?.ShowAlbumArtVisualizer ?? true);
        public bool ShowNowPlayingVisualizer => ShowNowPlaying && ShowAlbumArtVisualizer && IsMediaPlaying;

        public System.Windows.Media.Brush NowPlayingBorderBrush =>
            _nowPlayingBorderBrush ?? CreateFallbackBrush(ThemeManager.IsDarkTheme
                ? System.Windows.Media.Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)
                : System.Windows.Media.Color.FromArgb(0x18, 0x00, 0x00, 0x00));

        public System.Windows.Media.Brush NowPlayingGlowBrush =>
            _nowPlayingGlowBrush ?? System.Windows.Media.Brushes.Transparent;

        public System.Windows.Media.Brush NowPlayingVisualizerBrush =>
            _nowPlayingVisualizerBrush ?? CreateFallbackBrush(ThemeManager.IsDarkTheme
                ? AlbumArtColorExtractor.DefaultDarkAccent
                : AlbumArtColorExtractor.DefaultLightAccent);

        public double VisualizerBar1
        {
            get => _visBar1;
            private set
            {
                if (SetProperty(ref _visBar1, value))
                    OnPropertyChanged(nameof(VisualizerBar1Scale));
            }
        }

        public double VisualizerBar2
        {
            get => _visBar2;
            private set
            {
                if (SetProperty(ref _visBar2, value))
                    OnPropertyChanged(nameof(VisualizerBar2Scale));
            }
        }

        public double VisualizerBar3
        {
            get => _visBar3;
            private set
            {
                if (SetProperty(ref _visBar3, value))
                    OnPropertyChanged(nameof(VisualizerBar3Scale));
            }
        }

        public double VisualizerBar4
        {
            get => _visBar4;
            private set
            {
                if (SetProperty(ref _visBar4, value))
                    OnPropertyChanged(nameof(VisualizerBar4Scale));
            }
        }

        public double VisualizerBar5
        {
            get => _visBar5;
            private set
            {
                if (SetProperty(ref _visBar5, value))
                    OnPropertyChanged(nameof(VisualizerBar5Scale));
            }
        }

        public double VisualizerBar1Scale => Math.Clamp(_visBar1 / 15.0, 0.2, 1.0);
        public double VisualizerBar2Scale => Math.Clamp(_visBar2 / 15.0, 0.2, 1.0);
        public double VisualizerBar3Scale => Math.Clamp(_visBar3 / 15.0, 0.2, 1.0);
        public double VisualizerBar4Scale => Math.Clamp(_visBar4 / 15.0, 0.2, 1.0);
        public double VisualizerBar5Scale => Math.Clamp(_visBar5 / 15.0, 0.2, 1.0);

        // ---------- v5.1.1: 1-Click Sound Modes & SoundLab Status Chips ----------

        public SoundPresetMode ActiveSoundMode => _activeSoundMode;
        public bool IsSoundModeOff => _activeSoundMode == SoundPresetMode.Off;
        public bool IsSoundModeMusic => _activeSoundMode == SoundPresetMode.Music;
        public bool IsSoundModeFps => _activeSoundMode == SoundPresetMode.FpsGaming;
        public bool IsSoundModePodcast => _activeSoundMode == SoundPresetMode.PodcastVoice;
        public bool IsSoundModeNight => _activeSoundMode == SoundPresetMode.NightMode;

        public bool IsBtStereoGuardActive =>
            _btStereoGuard?.IsStereoProtectedActive == true ||
            (_btStereoGuard?.IsEnabled == true && OutputDevices.Any(d => d.IsDefaultConsole && d.IsBluetooth));

        public bool IsPublicSafeModeActive =>
            _publicSafeMode?.IsPublicSafeActive == true ||
            _publicSafeMode?.IsEnabled == true ||
            (_publicSafeMode == null && _settings?.SoundLab?.PublicSafeModeEnabled == true);

        public bool HasActiveSoundLabChips => IsBtStereoGuardActive || IsPublicSafeModeActive;

        public ICommand SetSoundModeCommand { get; }
        public ICommand RateOnStoreCommand { get; }

        public void AttachSoundLabServices(
            ISoundEnhancerService? soundEnhancer,
            BluetoothStereoGuardService? btGuard = null,
            PublicSafeModeService? publicSafe = null)
        {
            if (_soundEnhancer != null && _soundModeChangedHandler != null)
            {
                _soundEnhancer.ModeChanged -= _soundModeChangedHandler;
            }
            if (_btStereoGuard != null && _btStereoProtectedHandler != null)
            {
                _btStereoGuard.StereoProtected -= _btStereoProtectedHandler;
            }
            if (_publicSafeMode != null && _publicSafeTriggeredHandler != null)
            {
                _publicSafeMode.PublicSafeTriggered -= _publicSafeTriggeredHandler;
            }

            _soundEnhancer = soundEnhancer;
            _soundModeChangedHandler = null;
            _btStereoGuard = btGuard;
            _btStereoProtectedHandler = null;
            _publicSafeMode = publicSafe;
            _publicSafeTriggeredHandler = null;

            if (_soundEnhancer != null && !_disposed)
            {
                _activeSoundMode = _soundEnhancer.ActiveMode;
                _soundModeChangedHandler = (_, mode) => _dispatcher(() =>
                {
                    if (_disposed) return;
                    _activeSoundMode = mode;
                    NotifySoundModeProperties();
                });
                _soundEnhancer.ModeChanged += _soundModeChangedHandler;
            }
            else if (Enum.TryParse<SoundPresetMode>(_settings?.SoundLab?.ActiveSoundMode, ignoreCase: true, out var parsed))
            {
                _activeSoundMode = parsed;
            }

            if (_btStereoGuard != null && !_disposed)
            {
                _btStereoProtectedHandler = (_, _) => _dispatcher(NotifySoundLabChips);
                _btStereoGuard.StereoProtected += _btStereoProtectedHandler;
            }

            if (_publicSafeMode != null && !_disposed)
            {
                _publicSafeTriggeredHandler = (_, _) => _dispatcher(NotifySoundLabChips);
                _publicSafeMode.PublicSafeTriggered += _publicSafeTriggeredHandler;
            }

            NotifySoundModeProperties();
            NotifySoundLabChips();
            RefreshFocusAndScenes();
            NotifyQuickSettingsRefreshed();
        }

        public void SetSoundMode(SoundPresetMode mode)
        {
            if (_disposed) return;
            _activeSoundMode = mode;

            try
            {
                _soundEnhancer?.SetMode(mode);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }

            if (_settings?.SoundLab != null)
            {
                _settings.SoundLab.ActiveSoundMode = mode.ToString();
                try { SaveSettingsCallback?.Invoke(); }
                catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            }

            NotifySoundModeProperties();
        }

        public void RequestRateOnStore()
        {
            if (_disposed) return;
            if (RateOnStoreRequested != null)
            {
                RateOnStoreRequested.Invoke(this, EventArgs.Empty);
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo($"ms-windows-store://review/?ProductId={StoreConstants.ProductId}")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
            }
        }

        public void RefreshThemeAdaptiveBrushes()
        {
            if (_disposed) return;
            UpdateAlbumArtAdaptiveBrushes();
            OnPropertyChanged(nameof(NowPlayingBorderBrush));
            OnPropertyChanged(nameof(NowPlayingGlowBrush));
            OnPropertyChanged(nameof(NowPlayingVisualizerBrush));
        }

        private void NotifySoundModeProperties()
        {
            OnPropertyChanged(nameof(ActiveSoundMode));
            OnPropertyChanged(nameof(IsSoundModeOff));
            OnPropertyChanged(nameof(IsSoundModeMusic));
            OnPropertyChanged(nameof(IsSoundModeFps));
            OnPropertyChanged(nameof(IsSoundModePodcast));
            OnPropertyChanged(nameof(IsSoundModeNight));
        }

        private void NotifySoundLabChips()
        {
            OnPropertyChanged(nameof(IsBtStereoGuardActive));
            OnPropertyChanged(nameof(IsPublicSafeModeActive));
            OnPropertyChanged(nameof(HasActiveSoundLabChips));
        }

        private void UpdateAlbumArtAdaptiveBrushes()
        {
            bool isDark = ThemeManager.IsDarkTheme;
            bool allowArtGlow = ShowAlbumArtVisualizer && HasNowPlayingArtwork;

            if (allowArtGlow)
            {
                if (_cachedArtImage is System.Windows.Media.Imaging.BitmapSource bmp)
                {
                    _albumArtAccentColor = AlbumArtColorExtractor.ExtractDominantColor(bmp, isDark);
                }
                else if (_cachedArtBytes != null && _cachedArtBytes.Length > 0)
                {
                    _albumArtAccentColor = AlbumArtColorExtractor.ExtractDominantColor(_cachedArtBytes, isDark);
                }
                else
                {
                    _albumArtAccentColor = isDark ? AlbumArtColorExtractor.DefaultDarkAccent : AlbumArtColorExtractor.DefaultLightAccent;
                }

                var c = _albumArtAccentColor;
                _nowPlayingVisualizerBrush = CreateFallbackBrush(c);
                _nowPlayingBorderBrush = CreateFallbackBrush(System.Windows.Media.Color.FromArgb(isDark ? (byte)0x88 : (byte)0x66, c.R, c.G, c.B));

                var glow = new System.Windows.Media.LinearGradientBrush(
                    System.Windows.Media.Color.FromArgb(isDark ? (byte)0x30 : (byte)0x20, c.R, c.G, c.B),
                    System.Windows.Media.Colors.Transparent,
                    new System.Windows.Point(0, 0),
                    new System.Windows.Point(1, 1));
                glow.Freeze();
                _nowPlayingGlowBrush = glow;
            }
            else
            {
                _albumArtAccentColor = isDark ? AlbumArtColorExtractor.DefaultDarkAccent : AlbumArtColorExtractor.DefaultLightAccent;
                _nowPlayingVisualizerBrush = CreateFallbackBrush(_albumArtAccentColor);
                _nowPlayingBorderBrush = null;
                _nowPlayingGlowBrush = System.Windows.Media.Brushes.Transparent;
            }
        }

        private static System.Windows.Media.SolidColorBrush CreateFallbackBrush(System.Windows.Media.Color color)
        {
            var brush = new System.Windows.Media.SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private void UpdateMiniVisualizerBars(float peak)
        {
            const double minH = 3.0;
            const double maxH = 15.0;

            if (!ShowNowPlayingVisualizer || peak <= 0.005f)
            {
                VisualizerBar1 = LerpBar(_visBar1, minH, 0.35);
                VisualizerBar2 = LerpBar(_visBar2, minH, 0.35);
                VisualizerBar3 = LerpBar(_visBar3, minH, 0.35);
                VisualizerBar4 = LerpBar(_visBar4, minH, 0.35);
                VisualizerBar5 = LerpBar(_visBar5, minH, 0.35);
                return;
            }

            _visPhase++;
            double energy = Math.Clamp(peak * 1.45, 0.16, 1.0);
            double phase = _visPhase * 0.42;

            VisualizerBar1 = LerpBar(_visBar1, minH + (maxH - minH) * energy * (0.50 + 0.30 * Math.Abs(Math.Sin(phase + 0.2))), 0.45);
            VisualizerBar2 = LerpBar(_visBar2, minH + (maxH - minH) * energy * (0.65 + 0.32 * Math.Abs(Math.Sin(phase + 1.1))), 0.45);
            VisualizerBar3 = LerpBar(_visBar3, minH + (maxH - minH) * energy * (0.72 + 0.28 * Math.Abs(Math.Sin(phase + 2.0))), 0.45);
            VisualizerBar4 = LerpBar(_visBar4, minH + (maxH - minH) * energy * (0.62 + 0.32 * Math.Abs(Math.Sin(phase + 2.9))), 0.45);
            VisualizerBar5 = LerpBar(_visBar5, minH + (maxH - minH) * energy * (0.48 + 0.30 * Math.Abs(Math.Sin(phase + 3.8))), 0.45);
        }

        private static double LerpBar(double current, double target, double factor)
        {
            double next = current + (target - current) * factor;
            return Math.Abs(next - target) < 0.05 ? target : next;
        }

        private void ResetMiniVisualizerBars()
        {
            VisualizerBar1 = 3.0;
            VisualizerBar2 = 3.0;
            VisualizerBar3 = 3.0;
            VisualizerBar4 = 3.0;
            VisualizerBar5 = 3.0;
        }

        public void AttachNowPlaying(INowPlayingService? nowPlaying)
        {
            if (_nowPlaying != null && _nowPlayingChangedHandler != null)
            {
                _nowPlaying.Changed -= _nowPlayingChangedHandler;
            }

            _nowPlaying = nowPlaying;
            _nowPlayingChangedHandler = null;

            if (_nowPlaying != null && !_disposed)
            {
                _nowPlayingChangedHandler = (_, _) => _dispatcher(SyncNowPlaying);
                _nowPlaying.Changed += _nowPlayingChangedHandler;
            }

            SyncNowPlaying();
        }

        public void SetPresentationPrivacyActive(bool isActive)
        {
            if (_isPresentationPrivacyActive == isActive) return;
            _isPresentationPrivacyActive = isActive;
            UpdateAlbumArtAdaptiveBrushes();
            NotifyNowPlayingProperties();
        }

        public void SyncNowPlaying()
        {
            if (_disposed) return;
            _currentMedia = _nowPlaying?.Current;

            var art = _currentMedia?.Art;
            if (art == null || art.Length == 0)
            {
                _cachedArtBytes = null;
                _cachedArtImage = null;
            }
            else if (!AreArtBytesEqual(_cachedArtBytes, art))
            {
                _cachedArtBytes = art;
                _cachedArtImage = DecodeArtwork(art);
            }

            UpdateAlbumArtAdaptiveBrushes();
            NotifyNowPlayingProperties();
        }

        public async System.Threading.Tasks.Task TogglePlayPauseAsync()
        {
            if (_disposed || _nowPlaying == null) return;
            try { await _nowPlaying.TogglePlayPauseAsync(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        public async System.Threading.Tasks.Task NextMediaAsync()
        {
            if (_disposed || _nowPlaying == null) return;
            try { await _nowPlaying.NextAsync(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        public async System.Threading.Tasks.Task PreviousMediaAsync()
        {
            if (_disposed || _nowPlaying == null) return;
            try { await _nowPlaying.PreviousAsync(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        private void NotifyNowPlayingProperties()
        {
            OnPropertyChanged(nameof(IsPresentationPrivacyActive));
            OnPropertyChanged(nameof(HasNowPlaying));
            OnPropertyChanged(nameof(ShowNowPlaying));
            OnPropertyChanged(nameof(NowPlayingTitle));
            OnPropertyChanged(nameof(NowPlayingSubtitle));
            OnPropertyChanged(nameof(IsMediaPlaying));
            OnPropertyChanged(nameof(CanMediaPrevious));
            OnPropertyChanged(nameof(CanMediaNext));
            OnPropertyChanged(nameof(CanMediaPlayPause));
            OnPropertyChanged(nameof(PlayPauseSymbol));
            OnPropertyChanged(nameof(NowPlayingArtwork));
            OnPropertyChanged(nameof(HasNowPlayingArtwork));
            OnPropertyChanged(nameof(ShowNowPlayingPrivacyIcon));
            OnPropertyChanged(nameof(ShowAlbumArtVisualizer));
            OnPropertyChanged(nameof(ShowNowPlayingVisualizer));
            OnPropertyChanged(nameof(NowPlayingBorderBrush));
            OnPropertyChanged(nameof(NowPlayingGlowBrush));
            OnPropertyChanged(nameof(NowPlayingVisualizerBrush));
        }

        private static bool AreArtBytesEqual(byte[]? a, byte[]? b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            return a.AsSpan().SequenceEqual(b.AsSpan());
        }

        private static System.Windows.Media.ImageSource? DecodeArtwork(byte[] bytes)
        {
            try
            {
                using var ms = new System.IO.MemoryStream(bytes);
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 84;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return null;
            }
        }
    }
}
