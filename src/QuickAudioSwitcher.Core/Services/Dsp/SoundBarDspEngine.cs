using System;
using System.Collections.Generic;
using System.Linq;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services.Dsp
{
    /// <summary>
    /// Managed wrapper around the zero-GC Rust <c>soundbar_dsp.dll</c> engine (10-band EQ + FxSound macros + RNNoise AI mic).
    /// Provides deterministic built-in presets, live telemetry for the Hub UI, and safe C# fallback if native load fails.
    /// </summary>
    public sealed class SoundBarDspEngine : IDisposable
    {
        public static readonly float[] BandFrequenciesHz =
            [62.5f, 116f, 214f, 397f, 735f, 1360f, 2520f, 4670f, 8640f, 16000f];

        private readonly object _eqLock = new();
        private readonly object _dnLock = new();
        private IntPtr _eqPtr = IntPtr.Zero;
        private IntPtr _dnPtr = IntPtr.Zero;
        private uint _sampleRate;
        private uint _channels;
        private bool _disposed;

        private readonly float[] _currentBands = new float[SoundBarDspNative.EqBandCount];
        private float _footstep;
        private float _clarity;
        private float _bass;
        private float _dynamicBoost;
        private float _preampDb;

        public string ActivePresetId { get; private set; } = "Flat";
        public bool EqEnabled { get; private set; }
        public bool AiMicDenoiseEnabled { get; private set; }
        public float LastMicAttenuationDb { get; private set; }
        public float LastVadProbability { get; private set; }
        public bool IsUsingNativeDll { get; }

        public event EventHandler? SettingsApplied;

        public SoundBarDspEngine(uint sampleRate = 48000, uint channels = 2)
        {
            _sampleRate = Math.Max(8000u, sampleRate);
            _channels = Math.Clamp(channels, 1u, 8u);
            SoundBarDspNative.EnsureResolver();
            IsUsingNativeDll = SoundBarDspNative.IsNativeAvailable;
            if (IsUsingNativeDll)
            {
                _eqPtr = SoundBarDspNative.sb_eq_create(_sampleRate, _channels);
                _dnPtr = SoundBarDspNative.sb_denoise_create();
                PushEqParamsLocked();
            }
        }

        public static IReadOnlyList<DspEqPreset> BuiltInPresets { get; } =
        [
            new()
            {
                Id = "Flat",
                Name = "Flat",
                BandsDb = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0]
            },
            new()
            {
                Id = "FpsFootsteps",
                Name = "FPS Footsteps",
                BandsDb = [-3, -2, 0, 2, 4, 6, 8, 7, 3, 1],
                FootstepBoost = 0.75f,
                Clarity = 0.35f,
                BassBoost = 0.0f,
                DynamicBoost = 0.25f,
                PreampDb = -1.5f
            },
            new()
            {
                Id = "MusicHiFi",
                Name = "Hi-Fi Music",
                BandsDb = [4, 3, 1, 0, -1, 0, 2, 3, 4, 3],
                Clarity = 0.30f,
                BassBoost = 0.35f,
                PreampDb = -1.0f
            },
            new()
            {
                Id = "VoiceClarity",
                Name = "Voice Clarity",
                BandsDb = [-6, -4, -1, 3, 5, 6, 4, 2, -1, -3],
                Clarity = 0.45f,
                DynamicBoost = 0.20f,
                PreampDb = -0.5f
            },
            new()
            {
                Id = "BassPunch",
                Name = "Bass Punch",
                BandsDb = [7, 6, 3, 0, -1, 0, 1, 2, 2, 1],
                BassBoost = 0.70f,
                DynamicBoost = 0.15f,
                PreampDb = -2.0f
            },
            new()
            {
                Id = "NightCinema",
                Name = "Night Cinema",
                BandsDb = [3, 2, 0, 1, 3, 4, 3, 1, 0, -1],
                Clarity = 0.25f,
                DynamicBoost = 0.45f,
                PreampDb = -1.5f
            }
        ];

        public static DspEqPreset ResolvePreset(string? presetId, IReadOnlyList<DspEqPreset>? customPresets = null)
        {
            if (string.IsNullOrWhiteSpace(presetId)) return BuiltInPresets[0];
            var hit = BuiltInPresets.FirstOrDefault(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit;
            if (customPresets != null)
            {
                var custom = customPresets.FirstOrDefault(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase));
                if (custom != null) return custom;
            }
            return BuiltInPresets[0];
        }

        public void ApplySettings(DspSettings settings)
        {
            if (settings == null) return;
            lock (_eqLock)
            {
                EqEnabled = settings.EqEnabled;
                AiMicDenoiseEnabled = settings.AiMicDenoiseEnabled;
                ActivePresetId = string.IsNullOrWhiteSpace(settings.ActivePresetId) ? "Flat" : settings.ActivePresetId;

                var preset = ResolvePreset(ActivePresetId, settings.CustomPresets);
                var bands = string.Equals(ActivePresetId, "Custom", StringComparison.OrdinalIgnoreCase)
                    ? settings.CustomBandsDb
                    : preset.BandsDb;

                for (int i = 0; i < SoundBarDspNative.EqBandCount; i++)
                {
                    _currentBands[i] = i < bands.Length ? Math.Clamp(bands[i], -12f, 12f) : 0f;
                }

                if (string.Equals(ActivePresetId, "Custom", StringComparison.OrdinalIgnoreCase))
                {
                    _footstep = Math.Clamp(settings.FootstepBoost, 0f, 1f);
                    _clarity = Math.Clamp(settings.Clarity, 0f, 1f);
                    _bass = Math.Clamp(settings.BassBoost, 0f, 1f);
                    _dynamicBoost = Math.Clamp(settings.DynamicBoost, 0f, 1f);
                    _preampDb = Math.Clamp(settings.PreampDb, -12f, 12f);
                }
                else
                {
                    _footstep = Math.Clamp(preset.FootstepBoost, 0f, 1f);
                    _clarity = Math.Clamp(preset.Clarity, 0f, 1f);
                    _bass = Math.Clamp(preset.BassBoost, 0f, 1f);
                    _dynamicBoost = Math.Clamp(preset.DynamicBoost, 0f, 1f);
                    _preampDb = Math.Clamp(preset.PreampDb, -12f, 12f);
                }

                PushEqParamsLocked();
            }
            SettingsApplied?.Invoke(this, EventArgs.Empty);
        }

        public bool ApplyPresetById(string presetId, IReadOnlyList<DspEqPreset>? customPresets = null)
        {
            var preset = ResolvePreset(presetId, customPresets);
            lock (_eqLock)
            {
                ActivePresetId = preset.Id;
                EqEnabled = !string.Equals(preset.Id, "Flat", StringComparison.OrdinalIgnoreCase);
                for (int i = 0; i < SoundBarDspNative.EqBandCount; i++)
                {
                    _currentBands[i] = i < preset.BandsDb.Length ? Math.Clamp(preset.BandsDb[i], -12f, 12f) : 0f;
                }
                _footstep = Math.Clamp(preset.FootstepBoost, 0f, 1f);
                _clarity = Math.Clamp(preset.Clarity, 0f, 1f);
                _bass = Math.Clamp(preset.BassBoost, 0f, 1f);
                _dynamicBoost = Math.Clamp(preset.DynamicBoost, 0f, 1f);
                _preampDb = Math.Clamp(preset.PreampDb, -12f, 12f);
                PushEqParamsLocked();
            }
            SettingsApplied?.Invoke(this, EventArgs.Empty);
            return true;
        }

        public void SetAiMicDenoiseEnabled(bool enabled)
        {
            AiMicDenoiseEnabled = enabled;
            if (!enabled)
            {
                LastMicAttenuationDb = 0f;
                LastVadProbability = 0f;
            }
            SettingsApplied?.Invoke(this, EventArgs.Empty);
        }

        public void ProcessOutputInterleaved(float[] buffer, int frames)
        {
            if (buffer == null || frames <= 0 || !EqEnabled) return;
            lock (_eqLock)
            {
                if (_disposed) return;
                if (IsUsingNativeDll && _eqPtr != IntPtr.Zero)
                {
                    SoundBarDspNative.sb_eq_process_interleaved(_eqPtr, buffer, (nuint)frames);
                    return;
                }

                // Safe managed fallback limiter when native DLL is unavailable
                int count = Math.Min(buffer.Length, frames * (int)_channels);
                float gain = MathF.Pow(10f, _preampDb / 20f);
                for (int i = 0; i < count; i++)
                {
                    float s = buffer[i] * gain;
                    buffer[i] = float.IsFinite(s) ? Math.Clamp(s, -0.96605f, 0.96605f) : 0f;
                }
            }
        }

        public float ProcessMicFrame48k(float[] frame480, float gateThreshold)
        {
            if (frame480 == null || frame480.Length != SoundBarDspNative.DenoiseFrameSize || !AiMicDenoiseEnabled)
            {
                LastMicAttenuationDb = 0f;
                LastVadProbability = 0f;
                return 0f;
            }

            lock (_dnLock)
            {
                if (_disposed) return 0f;
                if (IsUsingNativeDll && _dnPtr != IntPtr.Zero)
                {
                    float atten = SoundBarDspNative.sb_denoise_process_frame_48k(_dnPtr, frame480, gateThreshold, out float vad);
                    LastMicAttenuationDb = atten;
                    LastVadProbability = vad;
                    return atten;
                }
            }
            return 0f;
        }

        private void PushEqParamsLocked()
        {
            if (!IsUsingNativeDll || _eqPtr == IntPtr.Zero) return;
            SoundBarDspNative.sb_eq_update_params(_eqPtr, _currentBands, _footstep, _clarity, _bass, _dynamicBoost, _preampDb);
        }

        public void Dispose()
        {
            lock (_eqLock)
            {
                lock (_dnLock)
                {
                    if (_disposed) return;
                    _disposed = true;
                    if (_eqPtr != IntPtr.Zero)
                    {
                        try { SoundBarDspNative.sb_eq_destroy(_eqPtr); } catch { }
                        _eqPtr = IntPtr.Zero;
                    }
                    if (_dnPtr != IntPtr.Zero)
                    {
                        try { SoundBarDspNative.sb_denoise_destroy(_dnPtr); } catch { }
                        _dnPtr = IntPtr.Zero;
                    }
                }
            }
        }
    }
}
