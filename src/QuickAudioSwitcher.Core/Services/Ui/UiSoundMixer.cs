using System;

namespace QuickAudioSwitcher.Core.Services.Ui
{
    /// <summary>
    /// Mixes several short mono sounds into an interleaved float stream. Not thread-safe: the audio thread owns it.
    /// </summary>
    public sealed class UiSoundMixer
    {
        public const int MaxVoices = 8;

        private sealed class Voice
        {
            public float[] Samples = [];
            public int Position;
            public float Gain;
        }

        private readonly Voice[] _voices = new Voice[MaxVoices];
        private int _active;

        public int ActiveVoices => _active;

        /// <summary>Starts a voice. When all slots are busy the oldest one is replaced.</summary>
        public void Play(float[] samples, float gain)
        {
            if (samples.Length == 0 || !float.IsFinite(gain) || gain <= 0) return;

            int slot;
            if (_active < MaxVoices)
            {
                slot = _active++;
            }
            else
            {
                slot = 0;
                int oldest = -1;
                for (int i = 0; i < MaxVoices; i++)
                {
                    if (_voices[i].Position > oldest) { oldest = _voices[i].Position; slot = i; }
                }
            }

            var v = _voices[slot] ??= new Voice();
            v.Samples = samples;
            v.Position = 0;
            v.Gain = Math.Clamp(gain, 0f, 1f);
        }

        /// <summary>Fills <paramref name="dest"/> (frames × channels, interleaved) with the mix. Returns true if any voice sounded.</summary>
        public bool Render(Span<float> dest, int channels)
        {
            dest.Clear();
            if (_active == 0 || channels <= 0) return false;

            int frames = dest.Length / channels;
            for (int vi = _active - 1; vi >= 0; vi--)
            {
                var v = _voices[vi];
                int n = Math.Min(frames, v.Samples.Length - v.Position);
                for (int f = 0; f < n; f++)
                {
                    float s = v.Samples[v.Position + f] * v.Gain;
                    int o = f * channels;
                    for (int c = 0; c < channels; c++) dest[o + c] += s;
                }
                v.Position += n;

                if (v.Position >= v.Samples.Length)
                {
                    // Swap-remove: keep the array compact.
                    _voices[vi] = _voices[_active - 1];
                    _voices[_active - 1] = v;
                    v.Samples = [];
                    _active--;
                }
            }

            // Hard limiter: several overlapping sounds must never clip.
            for (int i = 0; i < dest.Length; i++)
            {
                float x = dest[i];
                if (x > 1f) dest[i] = 1f;
                else if (x < -1f) dest[i] = -1f;
            }
            return true;
        }
    }

    /// <summary>
    /// Keeps sounds from machine-gunning: one global minimum gap plus a longer one per sound for chatty sources (sliders).
    /// </summary>
    public sealed class UiSoundRateLimiter
    {
        public const int GlobalGapMs = 40;
        public const int TickGapMs = 60;

        private long _lastAnyMs = long.MinValue / 2;
        private readonly long[] _lastBySound = new long[Enum.GetValues<UiSound>().Length];

        public UiSoundRateLimiter()
        {
            Array.Fill(_lastBySound, long.MinValue / 2);
        }

        public bool TryAcquire(UiSound sound, long nowMs)
        {
            int perSound = sound == UiSound.Tick ? TickGapMs : 0;
            if (nowMs - _lastAnyMs < GlobalGapMs) return false;
            if (perSound > 0 && nowMs - _lastBySound[(int)sound] < perSound) return false;

            _lastAnyMs = nowMs;
            _lastBySound[(int)sound] = nowMs;
            return true;
        }
    }
}
