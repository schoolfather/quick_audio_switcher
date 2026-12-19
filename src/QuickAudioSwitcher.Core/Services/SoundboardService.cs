using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services;

/// <summary>
/// v5.4.0 Mini Streamer Soundboard &amp; 1-Click Audio Scenes (Pro):
/// - Plays local .wav/.mp3 clips asynchronously with independent master &amp; pad volume
///   using lightweight zero-NuGet Windows MCI (or injected playback delegate for tests).
/// - ApplyScene(sceneId) atomically switches Output (via DeviceSwitch.SetOutput), Input
///   (via DeviceSwitch.SetInput), Sound Mode, Soundscape preset, and Mic Lock.
/// </summary>
public sealed class SoundboardService : ISoundboardService
{
    private readonly SettingsManager _settingsManager;
    private readonly IAudioDeviceService _deviceService;
    private readonly ISoundEnhancerService? _soundEnhancer;
    private readonly IAmbientSoundscapeService? _soundscapeService;
    private readonly ILicenseService? _licenseService;
    private readonly Action<string, float>? _playClipHandler;
    private readonly Action? _stopAllHandler;

    private int _aliasCounter;
    private readonly object _mciLock = new();
    private bool _disposed;

    public event EventHandler<string>? PadPlayed;
    public event EventHandler<string>? SceneApplied;

    public SoundboardService(
        SettingsManager settingsManager,
        IAudioDeviceService deviceService,
        ISoundEnhancerService? soundEnhancer = null,
        IAmbientSoundscapeService? soundscapeService = null,
        ILicenseService? licenseService = null,
        Action<string, float>? playClipHandler = null,
        Action? stopAllHandler = null)
    {
        _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        _deviceService = deviceService ?? throw new ArgumentNullException(nameof(deviceService));
        _soundEnhancer = soundEnhancer;
        _soundscapeService = soundscapeService;
        _licenseService = licenseService;
        _playClipHandler = playClipHandler;
        _stopAllHandler = stopAllHandler;
    }

    public double MasterVolume
    {
        get => Math.Clamp(_settingsManager.CurrentSettings.SoundboardMasterVolume, 0.0, 1.0);
        set
        {
            double clamped = double.IsNaN(value) || double.IsInfinity(value) ? 0.8 : Math.Clamp(value, 0.0, 1.0);
            _settingsManager.CurrentSettings.SoundboardMasterVolume = clamped;
            _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
        }
    }

    private bool IsProEntitled => _licenseService == null || _licenseService.IsPro;

    public bool PlayPad(string padId)
    {
        if (_disposed || !IsProEntitled || string.IsNullOrWhiteSpace(padId)) return false;

        var pad = _settingsManager.CurrentSettings.SoundboardPads?
            .FirstOrDefault(p => p != null && string.Equals(p.Id, padId, StringComparison.OrdinalIgnoreCase));
        if (pad == null || string.IsNullOrWhiteSpace(pad.FilePath)) return false;

        bool started = PlayFile(pad.FilePath, pad.Volume);
        if (started)
        {
            try { PadPlayed?.Invoke(this, pad.Id); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }
        return started;
    }

    public bool PlayFile(string filePath, double padVolume = 1.0)
    {
        if (_disposed || string.IsNullOrWhiteSpace(filePath)) return false;

        float effectiveVolume = (float)Math.Clamp(MasterVolume * Math.Clamp(padVolume, 0.0, 1.0), 0.0, 1.0);
        if (_playClipHandler != null)
        {
            try
            {
                _playClipHandler(filePath, effectiveVolume);
                return true;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogError("[Soundboard] Injected playback handler failed", ex);
                return false;
            }
        }

        string ext = Path.GetExtension(filePath);
        if (!string.Equals(ext, ".wav", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ext, ".mp3", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!File.Exists(filePath)) return false;

        string fullPath = Path.GetFullPath(filePath);
        int volume1000 = Math.Clamp((int)Math.Round(effectiveVolume * 1000f), 0, 1000);
        int aliasId = Interlocked.Increment(ref _aliasCounter);
        string alias = $"qas_sb_{aliasId}";

        _ = Task.Run(() => PlayViaMci(fullPath, alias, volume1000));
        return true;
    }

    public void StopAll()
    {
        if (_stopAllHandler != null)
        {
            try { _stopAllHandler(); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
            return;
        }

        try
        {
            lock (_mciLock)
            {
                _ = mciSendString("stop all", null, 0, IntPtr.Zero);
                _ = mciSendString("close all", null, 0, IntPtr.Zero);
            }
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
        }
    }

    public bool ApplyScene(string sceneId)
    {
        if (_disposed || !IsProEntitled || string.IsNullOrWhiteSpace(sceneId)) return false;

        var settings = _settingsManager.CurrentSettings;
        var scene = settings.AudioScenes?
            .FirstOrDefault(s => s != null && string.Equals(s.Id, sceneId, StringComparison.OrdinalIgnoreCase));
        if (scene == null) return false;

        try
        {
            // 1. Switch Output Device via DeviceSwitch.SetOutput (never direct SetDefaultDevice)
            if (!string.IsNullOrWhiteSpace(scene.OutputDeviceId))
            {
                bool linkComms = settings.Devices?.KeepCommunicationsLinked ?? true;
                DeviceSwitch.SetOutput(_deviceService, scene.OutputDeviceId, linkComms);
            }

            // 2. Switch Input Device via DeviceSwitch.SetInput
            if (!string.IsNullOrWhiteSpace(scene.InputDeviceId))
            {
                DeviceSwitch.SetInput(_deviceService, scene.InputDeviceId);
            }

            // 3. Apply Sound Mode preset
            if (!string.IsNullOrWhiteSpace(scene.SoundMode))
            {
                _soundEnhancer?.SetModeByName(scene.SoundMode);
            }

            // 4. Apply Soundscape preset combo if configured
            if (_soundscapeService != null && !string.IsNullOrWhiteSpace(scene.SoundscapeComboId))
            {
                if (string.Equals(scene.SoundscapeComboId, "off", StringComparison.OrdinalIgnoreCase))
                {
                    _soundscapeService.SetEnabled(false);
                }
                else
                {
                    var combo = settings.Soundscape?.FavoriteCombos?
                        .FirstOrDefault(c => c != null && string.Equals(c.Id, scene.SoundscapeComboId, StringComparison.OrdinalIgnoreCase));
                    if (combo != null)
                    {
                        _soundscapeService.ApplySettings(new SoundscapeSettings
                        {
                            Enabled = true,
                            MasterVolume = settings.Soundscape?.MasterVolume ?? 0.65,
                            RainVolume = combo.RainVolume,
                            BrownVolume = combo.BrownVolume,
                            PinkVolume = combo.PinkVolume,
                            WarmWindVolume = combo.WarmWindVolume,
                            CafeVolume = combo.CafeVolume,
                            Gamma40HzVolume = combo.Gamma40HzVolume,
                            EnableOscillation = combo.EnableOscillation,
                            PauseDuringCalls = settings.Soundscape?.PauseDuringCalls ?? true,
                            TaskHeadline = settings.Soundscape?.TaskHeadline ?? "",
                            FavoriteCombos = settings.Soundscape?.FavoriteCombos ?? []
                        });
                    }
                }
            }

            // 5. Apply Mic Lock toggle if specified
            if (scene.MicLockEnabled.HasValue && settings.Devices != null)
            {
                settings.Devices.MicLockEnabled = scene.MicLockEnabled.Value;
            }

            _ = _settingsManager.SaveSettingsAsync(settings);
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogError($"[Soundboard] ApplyScene '{sceneId}' failed", ex);
            return false;
        }

        try { SceneApplied?.Invoke(this, scene.Id); }
        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

        return true;
    }

    private void PlayViaMci(string fullPath, string alias, int volume1000)
    {
        try
        {
            string escapedPath = fullPath.Replace("\"", string.Empty);
            string mediaType = escapedPath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
                ? "waveaudio"
                : "mpegvideo";

            lock (_mciLock)
            {
                if (_disposed) return;
                uint openErr = mciSendString($"open \"{escapedPath}\" type {mediaType} alias {alias}", null, 0, IntPtr.Zero);
                if (openErr != 0)
                {
                    openErr = mciSendString($"open \"{escapedPath}\" alias {alias}", null, 0, IntPtr.Zero);
                    if (openErr != 0) return;
                }
                _ = mciSendString($"setaudio {alias} volume to {volume1000}", null, 0, IntPtr.Zero);
                _ = mciSendString($"play {alias} wait", null, 0, IntPtr.Zero);
                _ = mciSendString($"close {alias}", null, 0, IntPtr.Zero);
            }
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
            try { _ = mciSendString($"close {alias}", null, 0, IntPtr.Zero); } catch { }
        }
    }

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern uint mciSendString(string command, System.Text.StringBuilder? buffer, int bufferSize, IntPtr hwndCallback);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopAll();
        GC.SuppressFinalize(this);
    }
}
