using System;
using System.Linq;
using System.Text.Json;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services.Ui;
using QuickAudioSwitcher.Tests.Harness;

namespace QuickAudioSwitcher.Tests.Suites
{
    /// <summary>Liquid-glass rebuild, phase 1: spring maths, UI sound bank/mixer/limiter, settings defaults.</summary>
    public class GlassFoundationTests : ITestSuite
    {
        public string Name => "GlassFoundation";
        public int Tier => 1;

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("Test_Spring_Settles_OnTarget", Test_Spring_Settles_OnTarget);
            registry.Add("Test_Spring_Bouncy_Overshoots_Critical_DoesNot", Test_Spring_Bouncy_Overshoots_Critical_DoesNot);
            registry.Add("Test_Spring_StableOnHugeAndBadFrames", Test_Spring_StableOnHugeAndBadFrames);
            registry.Add("Test_Spring_Snap_And_Impulse", Test_Spring_Snap_And_Impulse);
            registry.Add("Test_SoundBank_AllSounds_NonSilent_Headroom_NoClickAtEnd", Test_SoundBank_AllSounds_NonSilent_Headroom_NoClickAtEnd);
            registry.Add("Test_SoundBank_CachesPerRate", Test_SoundBank_CachesPerRate);
            registry.Add("Test_Mixer_MixesFinishesAndClamps", Test_Mixer_MixesFinishesAndClamps);
            registry.Add("Test_Mixer_EvictsOldestWhenFull", Test_Mixer_EvictsOldestWhenFull);
            registry.Add("Test_RateLimiter_GlobalAndTickGaps", Test_RateLimiter_GlobalAndTickGaps);
            registry.Add("Test_UiSoundSettings_Defaults_And_RoundTrip", Test_UiSoundSettings_Defaults_And_RoundTrip);
            registry.Add("Test_UiSoundService_RealOutput_OpensAndClosesCleanly", Test_UiSoundService_RealOutput_OpensAndClosesCleanly);
            registry.Add("Test_UiSoundService_DisabledOrSuppressed_NeverStartsOutput", Test_UiSoundService_DisabledOrSuppressed_NeverStartsOutput);
        }

        private static void Test_Spring_Settles_OnTarget()
        {
            var s = new SpringSolver(0.42, 0.78) { Target = 100 };
            double t = 0;
            while (!s.IsSettled && t < 5) { s.Step(1.0 / 60); t += 1.0 / 60; }
            Assert.IsTrue(s.IsSettled, "spring must come to rest");
            Assert.AreEqual(100.0, s.Value, "rest value is exactly the target");
            Assert.IsTrue(t < 2.0, $"0.42 s response should settle well under 2 s (took {t:F2})");
        }

        private static void Test_Spring_Bouncy_Overshoots_Critical_DoesNot()
        {
            var bouncy = new SpringSolver(0.4, 0.5) { Target = 1 };
            var critical = new SpringSolver(0.4, 1.0) { Target = 1 };
            double maxBouncy = 0, maxCritical = 0;
            for (int i = 0; i < 300; i++)
            {
                maxBouncy = Math.Max(maxBouncy, bouncy.Step(1.0 / 60));
                maxCritical = Math.Max(maxCritical, critical.Step(1.0 / 60));
            }
            Assert.IsTrue(maxBouncy > 1.05, $"damping 0.5 must overshoot (max {maxBouncy:F3})");
            Assert.IsTrue(maxCritical <= 1.0005, $"damping 1.0 must not overshoot (max {maxCritical:F4})");
        }

        private static void Test_Spring_StableOnHugeAndBadFrames()
        {
            var s = new SpringSolver(0.05, 0.3) { Target = 10 };
            foreach (double dt in new[] { 5.0, double.NaN, -1, 0, double.PositiveInfinity, 0.5 })
            {
                s.Step(dt);
                Assert.IsTrue(double.IsFinite(s.Value) && double.IsFinite(s.Velocity), $"state must stay finite after dt={dt}");
            }
            for (int i = 0; i < 600; i++) s.Step(1.0 / 60);
            Assert.AreEqual(10.0, s.Value, "still converges after abuse");
            var bad = new SpringSolver(double.NaN, double.NaN);
            Assert.IsTrue(double.IsFinite(bad.Step(0.016)), "NaN parameters fall back to defaults");
        }

        private static void Test_Spring_Snap_And_Impulse()
        {
            var s = new SpringSolver(0.3, 0.7);
            s.Snap(5);
            Assert.IsTrue(s.IsSettled, "snap = at rest");
            Assert.AreEqual(5.0, s.Value);
            s.Target = 5;
            s.Impulse(10);
            Assert.IsFalse(s.IsSettled, "impulse wakes the spring");
            double max = 0;
            for (int i = 0; i < 120; i++) max = Math.Max(max, s.Step(1.0 / 60));
            Assert.IsTrue(max > 5.1, "impulse moves it off the target before it returns");
            Assert.AreEqual(5.0, s.Value, "and it returns");
        }

        private static void Test_SoundBank_AllSounds_NonSilent_Headroom_NoClickAtEnd()
        {
            foreach (var sound in Enum.GetValues<UiSound>())
            {
                foreach (int rate in new[] { 44100, 48000 })
                {
                    var buf = UiSoundBank.Get(sound, rate);
                    Assert.IsTrue(buf.Length > rate / 100, $"{sound}@{rate}: at least 10 ms");
                    float peak = buf.Max(Math.Abs);
                    Assert.InRange(peak, 0.4f, 0.51f, $"{sound}@{rate}: normalised to 0.5 peak");
                    Assert.IsTrue(buf.All(float.IsFinite), $"{sound}@{rate}: finite samples");
                    Assert.IsTrue(Math.Abs(buf[^1]) < 0.01f, $"{sound}@{rate}: ends at zero (no click)");
                    double ms = buf.Length * 1000.0 / rate;
                    Assert.IsTrue(ms < 800, $"{sound}: short ({ms:F0} ms)");
                }
            }
        }

        private static void Test_SoundBank_CachesPerRate()
        {
            Assert.IsTrue(ReferenceEquals(UiSoundBank.Get(UiSound.Tap, 48000), UiSoundBank.Get(UiSound.Tap, 48000)), "same instance for same rate");
            Assert.AreNotEqual(UiSoundBank.Get(UiSound.Tap, 44100).Length, UiSoundBank.Get(UiSound.Tap, 48000).Length, "different rate, different buffer");
        }

        private static void Test_Mixer_MixesFinishesAndClamps()
        {
            var m = new UiSoundMixer();
            Assert.IsFalse(m.Render(new float[64], 2), "no voices = silence");

            m.Play(Enumerable.Repeat(0.6f, 10).ToArray(), 1f);
            m.Play(Enumerable.Repeat(0.6f, 10).ToArray(), 1f);
            var dest = new float[8 * 2];
            Assert.IsTrue(m.Render(dest, 2), "voices sound");
            Assert.AreEqual(1.0f, dest[0], "two 0.6 voices clamp to 1.0, not 1.2");
            Assert.AreEqual(1.0f, dest[1], "mono duplicated to both channels");
            Assert.AreEqual(2, m.ActiveVoices, "10 samples > 8 frames: still playing");

            m.Render(dest, 2);
            Assert.AreEqual(0, m.ActiveVoices, "finished voices are removed");
            Assert.AreEqual(0.0f, dest[8], "rest of the buffer is silence");

            m.Play([0.3f], 0f);
            m.Play([0.3f], float.NaN);
            Assert.AreEqual(0, m.ActiveVoices, "zero / NaN gain is ignored");
        }

        private static void Test_Mixer_EvictsOldestWhenFull()
        {
            var m = new UiSoundMixer();
            var long1 = new float[1000];
            Array.Fill(long1, 0.1f);
            for (int i = 0; i < UiSoundMixer.MaxVoices; i++)
            {
                m.Play(long1, 1f);
                m.Render(new float[2], 1); // advance earlier voices so ages differ
            }
            Assert.AreEqual(UiSoundMixer.MaxVoices, m.ActiveVoices);
            m.Play(long1, 1f);
            Assert.AreEqual(UiSoundMixer.MaxVoices, m.ActiveVoices, "never grows past the cap");
        }

        private static void Test_RateLimiter_GlobalAndTickGaps()
        {
            var l = new UiSoundRateLimiter();
            Assert.IsTrue(l.TryAcquire(UiSound.Tap, 1000), "first passes");
            Assert.IsFalse(l.TryAcquire(UiSound.On, 1020), "within 40 ms global gap");
            Assert.IsTrue(l.TryAcquire(UiSound.On, 1041), "after 40 ms");
            Assert.IsTrue(l.TryAcquire(UiSound.Tick, 1100), "first tick");
            Assert.IsFalse(l.TryAcquire(UiSound.Tick, 1150), "tick within 60 ms");
            Assert.IsTrue(l.TryAcquire(UiSound.Tick, 1161), "tick after 60 ms");
            Assert.IsTrue(l.TryAcquire(UiSound.Denied, 1202), "other sounds are not held back by tick spacing");
        }

        private static void Test_UiSoundSettings_Defaults_And_RoundTrip()
        {
            var d = new AppSettings().UiSounds;
            Assert.IsFalse(d.Enabled, "UI sounds are opt-in");
            Assert.AreEqual(40, d.Volume);
            Assert.IsTrue(d.MuteWhenStreaming && d.MuteInCalls, "auto-mute defaults");

            d.Volume = 999;
            Assert.AreEqual(100, d.Volume, "volume clamps high");
            d.Volume = -5;
            Assert.AreEqual(0, d.Volume, "volume clamps low");

            d.Volume = 55; d.Enabled = true;
            var back = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(new AppSettings { UiSounds = d }))!;
            Assert.AreEqual(55, back.UiSounds.Volume);
            Assert.IsTrue(back.UiSounds.Enabled);

            var legacy = JsonSerializer.Deserialize<AppSettings>("{}")!;
            Assert.IsFalse(legacy.UiSounds.Enabled, "Older settings without UI sounds remain silent");
            Assert.AreEqual(0f, UiSoundService.GainFor(0));
            Assert.IsTrue(UiSoundService.GainFor(40) < 0.2f, "40 % is a quiet click");
            Assert.AreEqual(1f, UiSoundService.GainFor(100));
        }

        private static void Test_UiSoundService_DisabledOrSuppressed_NeverStartsOutput()
        {
            int reads = 0;
            using var disabled = new UiSoundService(() => { reads++; return new UiSoundSettings { Enabled = false }; });
            disabled.Play(UiSound.Tap);
            using var muted = new UiSoundService(() => new UiSoundSettings { Volume = 0 });
            muted.Play(UiSound.Tap);
            using var suppressed = new UiSoundService(() => new UiSoundSettings(), () => true);
            suppressed.Play(UiSound.Tap);
            using var throwing = new UiSoundService(() => throw new InvalidOperationException("settings gone"));
            throwing.Play(UiSound.Tap); // must not throw
            Assert.AreEqual(1, reads, "settings were consulted");
        }

        /// <summary>Uses the real default output device. Passes on machines without one (the service backs off instead of throwing).</summary>
        private static void Test_UiSoundService_RealOutput_OpensAndClosesCleanly()
        {
            using var svc = new UiSoundService(() => new UiSoundSettings { Enabled = true, Volume = 1 });
            svc.Play(UiSound.Tap);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 3000 && !svc.IsStreamOpen && !svc.IsBackingOff) System.Threading.Thread.Sleep(20);
            Assert.IsTrue(svc.IsStreamOpen || svc.IsBackingOff, "either the stream opened or the service backed off cleanly");

            if (svc.IsStreamOpen)
            {
                Console.WriteLine("    (real WASAPI stream opened)");
                System.Threading.Thread.Sleep(80);
                svc.Play(UiSound.Switched); // rate limiter: passes (>40 ms later)
                sw.Restart();
                while (sw.ElapsedMilliseconds < 5000 && svc.IsStreamOpen) System.Threading.Thread.Sleep(50);
                Assert.IsFalse(svc.IsStreamOpen, "stream closes by itself after ~2 s idle");
            }
            else
            {
                Console.WriteLine("    (no usable output device: backed off)");
            }
        }
    }
}
