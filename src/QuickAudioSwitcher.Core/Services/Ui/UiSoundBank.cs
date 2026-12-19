using System;
using System.Collections.Generic;

namespace QuickAudioSwitcher.Core.Services.Ui
{
    public enum UiSound
    {
        Tap,
        On,
        Off,
        Tick,
        Expand,
        Collapse,
        Switched,
        Notice,
        Denied,
        TimerDone
    }

    /// <summary>
    /// Synthesises the UI sounds once per sample rate and keeps them in memory (no files, nothing to ship).
    /// Every sound is short, quiet and dry, in the spirit of macOS interface sounds.
    /// </summary>
    public static class UiSoundBank
    {
        private readonly record struct Tone(double Freq, double FreqEnd, double StartMs, double DurMs, double Decay, double Gain);
        private readonly record struct Noise(double StartMs, double DurMs, double CutoffStart, double CutoffEnd, double Decay, double Gain);

        private static readonly object Gate = new();
        private static readonly Dictionary<(UiSound, int), float[]> Cache = [];

        /// <summary>Returns the (shared, read-only) mono samples of a sound at the given sample rate.</summary>
        public static float[] Get(UiSound sound, int sampleRate)
        {
            sampleRate = Math.Clamp(sampleRate, 8000, 192000);
            lock (Gate)
            {
                if (!Cache.TryGetValue((sound, sampleRate), out var samples))
                {
                    samples = Synthesize(sound, sampleRate);
                    Cache[(sound, sampleRate)] = samples;
                }
                return samples;
            }
        }

        public static double DurationMs(UiSound sound) => sound switch
        {
            UiSound.Tap => 30,
            UiSound.On => 60,
            UiSound.Off => 60,
            UiSound.Tick => 16,
            UiSound.Expand => 150,
            UiSound.Collapse => 130,
            UiSound.Switched => 260,
            UiSound.Notice => 240,
            UiSound.Denied => 160,
            UiSound.TimerDone => 700,
            _ => 50
        };

        private static float[] Synthesize(UiSound sound, int sr)
        {
            Tone[] tones = [];
            Noise[] noises = [];

            switch (sound)
            {
                case UiSound.Tap:
                    tones = [new(1900, 1100, 0, 28, 150, 0.55), new(260, 150, 0, 30, 110, 0.35)];
                    break;
                case UiSound.On:
                    tones = [new(2150, 1700, 0, 48, 95, 0.5), new(340, 165, 0, 52, 92, 0.4)];
                    noises = [new(0, 8, 6000, 2500, 420, 0.25)];
                    break;
                case UiSound.Off:
                    tones = [new(1180, 800, 0, 48, 105, 0.5), new(215, 105, 0, 55, 100, 0.45)];
                    noises = [new(0, 8, 4000, 1800, 380, 0.2)];
                    break;
                case UiSound.Tick:
                    tones = [new(2600, 2200, 0, 14, 400, 0.45)];
                    break;
                case UiSound.Expand:
                    noises = [new(0, 150, 500, 4200, 22, 0.40)];
                    tones = [new(200, 340, 0, 120, 28, 0.20)];
                    break;
                case UiSound.Collapse:
                    noises = [new(0, 130, 4000, 450, 26, 0.34)];
                    tones = [new(320, 190, 0, 110, 30, 0.18)];
                    break;
                case UiSound.Switched:
                    tones = [new(988, 988, 0, 120, 26, 0.38), new(1319, 1319, 70, 190, 20, 0.38)];
                    break;
                case UiSound.Notice:
                    tones = [new(880, 880, 0, 230, 18, 0.40), new(1760, 1760, 0, 120, 38, 0.10)];
                    break;
                case UiSound.Denied:
                    tones = [new(165, 120, 0, 150, 30, 0.55), new(330, 240, 0, 80, 55, 0.15)];
                    break;
                case UiSound.TimerDone:
                    tones =
                    [
                        new(1047, 1047, 0, 260, 11, 0.40),
                        new(1319, 1319, 150, 280, 10, 0.40),
                        new(1568, 1568, 300, 380, 8, 0.40)
                    ];
                    break;
            }

            double totalMs = 0;
            foreach (var t in tones) totalMs = Math.Max(totalMs, t.StartMs + t.DurMs);
            foreach (var n in noises) totalMs = Math.Max(totalMs, n.StartMs + n.DurMs);

            int count = Math.Max(1, (int)(sr * totalMs / 1000.0));
            var buf = new float[count];
            var rng = new Random(0x51A + (int)sound);

            foreach (var t in tones)
            {
                int start = (int)(sr * t.StartMs / 1000.0);
                int len = Math.Min((int)(sr * t.DurMs / 1000.0), count - start);
                double phase = 0;
                for (int i = 0; i < len; i++)
                {
                    double p = len <= 1 ? 1 : (double)i / (len - 1);
                    double f = t.Freq + (t.FreqEnd - t.Freq) * p;
                    phase += 2.0 * Math.PI * f / sr;
                    double env = Math.Exp(-t.Decay * i / sr);
                    buf[start + i] += (float)(Math.Sin(phase) * env * t.Gain);
                }
            }

            foreach (var n in noises)
            {
                int start = (int)(sr * n.StartMs / 1000.0);
                int len = Math.Min((int)(sr * n.DurMs / 1000.0), count - start);
                double lp = 0;
                for (int i = 0; i < len; i++)
                {
                    double p = len <= 1 ? 1 : (double)i / (len - 1);
                    double cutoff = n.CutoffStart + (n.CutoffEnd - n.CutoffStart) * p;
                    double a = 1.0 - Math.Exp(-2.0 * Math.PI * cutoff / sr);
                    lp += a * ((rng.NextDouble() * 2 - 1) - lp);
                    // Attack ramp (8 ms) keeps the whoosh from starting with a click.
                    double attack = Math.Min(1.0, i / (sr * 0.008));
                    double env = Math.Exp(-n.Decay * i / sr) * attack;
                    buf[start + i] += (float)(lp * env * n.Gain * 2.2);
                }
            }

            Finish(buf, sr);
            return buf;
        }

        /// <summary>Peak-normalises to 0.5 (headroom for mixing) and fades the last 2 ms to zero.</summary>
        private static void Finish(float[] buf, int sr)
        {
            float peak = 0;
            foreach (float s in buf) peak = Math.Max(peak, Math.Abs(s));
            if (peak > 1e-6f)
            {
                float k = 0.5f / peak;
                for (int i = 0; i < buf.Length; i++) buf[i] *= k;
            }

            int fade = Math.Min(buf.Length, Math.Max(1, sr / 500));
            for (int i = 0; i < fade; i++)
            {
                buf[buf.Length - 1 - i] *= (float)i / fade;
            }
        }
    }
}
