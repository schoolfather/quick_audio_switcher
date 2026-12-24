using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services.DualOutput;
using QuickAudioSwitcher.Tests.Harness;

namespace QuickAudioSwitcher.Tests.Suites
{
    public sealed class DualOutputPrototypeTests : ITestSuite
    {
        public string Name => "DualOutputPrototype";
        public int Tier => 4;

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("DriftSoak_2Hours_Plus150Ppm_WithJitter", () => RunDriftSoakScenario(+150.0, maxAllowedAppliedPpm: 200.0, seed: 1001));
            registry.Add("DriftSoak_2Hours_Minus150Ppm_WithJitter", () => RunDriftSoakScenario(-150.0, maxAllowedAppliedPpm: 200.0, seed: 1002));
            registry.Add("DriftSoak_2Hours_Plus300Ppm_WithJitter", () => RunDriftSoakScenario(+300.0, maxAllowedAppliedPpm: 360.0, seed: 1003));
            registry.Add("SampleRateMismatch_44100To48000_And_48000To44100_Continuous", Test_SampleRateMismatch_Continuous);
            registry.Add("ChannelConversion_MonoAnd51_ToStereo_NoNaNOrInf", Test_ChannelConversion_MonoAnd51_ToStereo);
            registry.Add("SyncDelayOffset_0_180_400_And_SecondaryGain", Test_SyncDelayOffset_And_SecondaryGain);
            registry.Add("SilenceGap_5Minutes_InstantResumption_ZeroGlitch", Test_SilenceGap_5Minutes_InstantResumption);
            registry.Add("PairingAdvisor_BluetoothAndWired_And_SameDeviceRejection", Test_PairingAdvisor_And_Validation);
            registry.Add("HotUnplug_DeviceInvalidated_CleanStopUnder500ms", Test_HotUnplug_CleanStopUnder500ms);
            registry.Add("HotPath_ZeroAlloc_ZeroGen2Gc_And_CpuBudget", Test_HotPath_ZeroAlloc_And_CpuBudget);
            registry.Add("ProGating_And_DefaultSettings", Test_ProGating_And_DefaultSettings);
        }

        private static void RunDriftSoakScenario(double driftPpm, double maxAllowedAppliedPpm, int seed)
        {
            const int sampleRate = 48_000;
            const int channels = 2;
            const int nominalBlockFrames = 480; // 10 ms
            const double durationSeconds = 7200.0; // 2 hours accelerated
            const double warmupSeconds = 120.0; // allow low-BW PI controller to settle before steady-state bounds check

            int totalBlocks = (int)(durationSeconds * sampleRate / nominalBlockFrames);
            int warmupBlocks = (int)(warmupSeconds * sampleRate / nominalBlockFrames);

            var resampler = new AdaptiveDriftResampler(
                inputSampleRate: sampleRate,
                inputChannels: channels,
                outputSampleRate: sampleRate,
                outputChannels: channels,
                syncDelayOffsetMs: 0.0,
                secondaryVolume: 1.0f);
            resampler.PrimeWithSilence();

            double producerRate = sampleRate * (1.0 + driftPpm * 1e-6);
            double inputFrameDebt = 0.0;
            var rng = new Random(seed);

            // Simulate at 1 ms resolution with non-accumulating ±4 ms WASAPI scheduling jitter around a 10 ms cadence.
            const int subStepsPerBlock = 10;
            double dtSubSec = (double)nominalBlockFrames / sampleRate / subStepsPerBlock;
            double nominalDeliverySec = 0.010;
            double nextDeliverySec = nominalDeliverySec;
            double simTimeSec = 0.0;

            float[] outBuf = new float[nominalBlockFrames * channels];

            double maxAbsSmoothedFillErrorMs = 0.0;
            double maxAbsRawFillErrorMs = 0.0;
            double minRawFillMs = double.MaxValue;
            double maxAbsAppliedPpm = 0.0;
            double lastAppliedPpm = 0.0;

            for (int b = 0; b < totalBlocks; b++)
            {
                for (int s = 0; s < subStepsPerBlock; s++)
                {
                    simTimeSec += dtSubSec;
                    inputFrameDebt += producerRate * dtSubSec;

                    if (simTimeSec >= nextDeliverySec)
                    {
                        int framesToPush = (int)Math.Floor(inputFrameDebt);
                        if (framesToPush > 0)
                        {
                            resampler.PushSilence(framesToPush);
                            inputFrameDebt -= framesToPush;
                        }

                        // Next packet is scheduled on the true 10 ms hardware cadence plus ±4 ms OS delivery jitter.
                        nominalDeliverySec += 0.010;
                        double jitterSec = (rng.NextDouble() - 0.5) * 0.008;
                        nextDeliverySec = nominalDeliverySec + jitterSec;
                    }
                }

                resampler.PullOutput(outBuf, nominalBlockFrames);

                if (b >= warmupBlocks && (b % 100 == 0))
                {
                    var snap = resampler.GetTelemetry();
                    double smoothedErr = Math.Abs(resampler.SmoothedFillMs - snap.TargetFillMs);
                    if (smoothedErr > maxAbsSmoothedFillErrorMs) maxAbsSmoothedFillErrorMs = smoothedErr;
                    double rawErr = Math.Abs(snap.FillMs - snap.TargetFillMs);
                    if (rawErr > maxAbsRawFillErrorMs) maxAbsRawFillErrorMs = rawErr;
                    if (snap.FillMs < minRawFillMs) minRawFillMs = snap.FillMs;
                    double absPpm = Math.Abs(snap.AppliedRatioOffsetPpm);
                    if (absPpm > maxAbsAppliedPpm) maxAbsAppliedPpm = absPpm;
                    lastAppliedPpm = snap.AppliedRatioOffsetPpm;
                }
            }

            var finalSnap = resampler.GetTelemetry();
            Console.WriteLine(
                $"    [Soak {driftPpm:+0;-0} ppm / 2h] Fill={finalSnap.FillMs:F2}/{finalSnap.TargetFillMs:F2} ms, " +
                $"SmoothedErr={maxAbsSmoothedFillErrorMs:F2} ms, RawErr={maxAbsRawFillErrorMs:F2} ms (min={minRawFillMs:F2} ms), " +
                $"DriftEst={finalSnap.EstimatedDriftPpm:+0.0;-0.0} ppm, MaxApplied={maxAbsAppliedPpm:F1} ppm, " +
                $"FinalApplied={lastAppliedPpm:+0.0;-0.0} ppm, Underruns={finalSnap.UnderrunCount}, Overruns={finalSnap.OverrunCount}");

            Assert.AreEqual(0L, finalSnap.UnderrunCount, $"Drift {driftPpm:+0;-0} ppm had underruns: {finalSnap.UnderrunCount}");
            Assert.AreEqual(0L, finalSnap.OverrunCount, $"Drift {driftPpm:+0;-0} ppm had overruns: {finalSnap.OverrunCount}");
            Assert.IsTrue(maxAbsSmoothedFillErrorMs <= 5.0, $"Steady-state smoothed fill error {maxAbsSmoothedFillErrorMs:F2} ms exceeded ±5 ms at {driftPpm:+0;-0} ppm.");
            Assert.IsTrue(minRawFillMs >= 5.0, $"Raw fill dropped too close to underrun ({minRawFillMs:F2} ms) at {driftPpm:+0;-0} ppm.");
            Assert.IsTrue(maxAbsAppliedPpm < maxAllowedAppliedPpm, $"Applied pitch offset {maxAbsAppliedPpm:F1} ppm exceeded {maxAllowedAppliedPpm:F1} ppm limit.");
            Assert.AreApproximatelyEqual(driftPpm, finalSnap.EstimatedDriftPpm, 15.0,
                $"Estimated drift {finalSnap.EstimatedDriftPpm:F1} ppm did not track true drift {driftPpm:F1} ppm.");
        }

        private static void Test_SampleRateMismatch_Continuous()
        {
            VerifyRateConversion(44_100, 48_000, 1000.0);
            VerifyRateConversion(48_000, 44_100, 1000.0);
            VerifyRateConversion(96_000, 48_000, 1000.0);
        }

        private static void VerifyRateConversion(int inRate, int outRate, double freqHz)
        {
            const int channels = 2;
            var resampler = new AdaptiveDriftResampler(inRate, channels, outRate, channels);
            resampler.PrimeWithSilence();

            int inBlock = inRate / 100; // 10 ms
            int outBlock = outRate / 100; // 10 ms
            float[] inBuf = new float[inBlock * channels];
            float[] outBuf = new float[outBlock * channels];

            double phase = 0.0;
            double phaseInc = 2.0 * Math.PI * freqHz / inRate;
            float maxDeltaAfterWarmup = 0f;
            float prevSample = 0f;
            bool hasPrev = false;
            double maxAbs = 0.0;

            for (int block = 0; block < 100; block++) // 1 second
            {
                for (int f = 0; f < inBlock; f++)
                {
                    float s = 0.5f * (float)Math.Sin(phase);
                    inBuf[f * 2] = s;
                    inBuf[f * 2 + 1] = s;
                    phase += phaseInc;
                }

                resampler.PushInput(inBuf, inBlock);
                resampler.PullOutput(outBuf, outBlock);

                for (int f = 0; f < outBlock; f++)
                {
                    float l = outBuf[f * 2];
                    float r = outBuf[f * 2 + 1];
                    Assert.IsTrue(float.IsFinite(l) && float.IsFinite(r), $"Non-finite sample detected for {inRate}->{outRate}.");
                    maxAbs = Math.Max(maxAbs, Math.Abs(l));

                    if (block >= 15) // skip initial silence priming tail
                    {
                        if (hasPrev)
                        {
                            float delta = Math.Abs(l - prevSample);
                            if (delta > maxDeltaAfterWarmup) maxDeltaAfterWarmup = delta;
                        }
                        prevSample = l;
                        hasPrev = true;
                    }
                }
            }

            // Expected max sample-to-sample delta for 1 kHz sine at amplitude 0.5 is 0.5 * 2*pi*1000/outRate (~0.071 at 44.1k, ~0.065 at 48k).
            double expectedMaxDelta = 0.5 * (2.0 * Math.PI * freqHz / outRate);
            Assert.IsTrue(maxAbs > 0.45 && maxAbs <= 0.55, $"Unexpected output peak {maxAbs:F3} for {inRate}->{outRate}.");
            Assert.IsTrue(maxDeltaAfterWarmup <= expectedMaxDelta * 1.35,
                $"Waveform discontinuity detected for {inRate}->{outRate}: maxDelta={maxDeltaAfterWarmup:F4}, expected<={expectedMaxDelta * 1.35:F4}");

            Console.WriteLine($"    [SRC {inRate}->{outRate}] Peak={maxAbs:F3}, MaxDelta={maxDeltaAfterWarmup:F4} (expected ~{expectedMaxDelta:F4})");
        }

        private static void Test_ChannelConversion_MonoAnd51_ToStereo()
        {
            const int sr = 48_000;
            const int block = 480;

            // Mono -> Stereo + inject NaN/Inf to verify sanitization.
            var monoResampler = new AdaptiveDriftResampler(sr, 1, sr, 2);
            monoResampler.PrimeWithSilence();
            float[] monoIn = new float[block];
            float[] stereoOut = new float[block * 2];
            for (int f = 0; f < block; f++) monoIn[f] = 0.4f;
            monoIn[10] = float.NaN;
            monoIn[20] = float.PositiveInfinity;
            monoIn[30] = float.NegativeInfinity;

            for (int b = 0; b < 10; b++)
            {
                monoResampler.PushInput(monoIn, block);
                monoResampler.PullOutput(stereoOut, block);
            }

            float monoEnergy = 0f;
            for (int f = 0; f < block; f++)
            {
                float l = stereoOut[f * 2];
                float r = stereoOut[f * 2 + 1];
                Assert.IsTrue(float.IsFinite(l) && float.IsFinite(r), "Mono->Stereo produced NaN/Inf.");
                Assert.AreApproximatelyEqual(l, r, 1e-5f, "Mono->Stereo L/R mismatch.");
                monoEnergy += Math.Abs(l);
            }
            Assert.IsTrue(monoEnergy > 10f, "Mono->Stereo output should carry signal energy.");

            // 5.1 -> Stereo ITU downmix.
            var surroundResampler = new AdaptiveDriftResampler(sr, 6, sr, 2);
            surroundResampler.PrimeWithSilence();
            float[] surIn = new float[block * 6];
            for (int f = 0; f < block; f++)
            {
                int i = f * 6;
                surIn[i + 0] = 0.25f; // FL
                surIn[i + 1] = 0.15f; // FR
                surIn[i + 2] = 0.20f; // C
                surIn[i + 3] = 0.50f; // LFE
                surIn[i + 4] = 0.10f; // RL
                surIn[i + 5] = 0.10f; // RR
            }

            for (int b = 0; b < 10; b++)
            {
                surroundResampler.PushInput(surIn, block);
                surroundResampler.PullOutput(stereoOut, block);
            }

            for (int f = 0; f < block; f++)
            {
                Assert.IsTrue(float.IsFinite(stereoOut[f * 2]) && float.IsFinite(stereoOut[f * 2 + 1]), "5.1->Stereo produced NaN/Inf.");
            }
            float expectedL = 0.25f + 0.70710678f * (0.20f + 0.10f);
            float expectedR = 0.15f + 0.70710678f * (0.20f + 0.10f);
            Assert.AreApproximatelyEqual(expectedL, stereoOut[(block - 1) * 2], 0.02f, "5.1->Stereo L downmix mismatch.");
            Assert.AreApproximatelyEqual(expectedR, stereoOut[(block - 1) * 2 + 1], 0.02f, "5.1->Stereo R downmix mismatch.");
        }

        private static void Test_SyncDelayOffset_And_SecondaryGain()
        {
            const int sr = 48_000;
            const int block = 480; // 10 ms
            var resampler = new AdaptiveDriftResampler(sr, 2, sr, 2, syncDelayOffsetMs: 0.0, secondaryVolume: 1.0f);
            resampler.PrimeWithSilence();

            float[] inBuf = new float[block * 2];
            float[] outBuf = new float[block * 2];
            for (int i = 0; i < inBuf.Length; i++) inBuf[i] = 0.5f;

            void PumpBlocks(int count)
            {
                for (int b = 0; b < count; b++)
                {
                    resampler.PushInput(inBuf, block);
                    resampler.PullOutput(outBuf, block);
                }
            }

            // 0 ms offset -> target 20 ms
            PumpBlocks(20);
            Assert.AreApproximatelyEqual(20.0, resampler.GetTelemetry().FillMs, 3.0, "0 ms offset should sit near 20 ms target fill.");

            // 180 ms offset -> target 200 ms
            resampler.SetSyncDelayOffsetMs(180.0);
            PumpBlocks(35);
            var snap180 = resampler.GetTelemetry();
            Assert.AreApproximatelyEqual(200.0, snap180.TargetFillMs, 0.1);
            Assert.AreApproximatelyEqual(200.0, snap180.FillMs, 3.0, "180 ms offset should sit near 200 ms fill.");

            // 400 ms offset -> target 420 ms
            resampler.SetSyncDelayOffsetMs(400.0);
            PumpBlocks(40);
            var snap400 = resampler.GetTelemetry();
            Assert.AreApproximatelyEqual(420.0, snap400.TargetFillMs, 0.1);
            Assert.AreApproximatelyEqual(420.0, snap400.FillMs, 3.0, "400 ms offset should sit near 420 ms fill.");

            // Down-step back to 0 ms offset -> crossfade-skip cleanly
            resampler.SetSyncDelayOffsetMs(0.0);
            PumpBlocks(20);
            var snap0 = resampler.GetTelemetry();
            Assert.AreApproximatelyEqual(20.0, snap0.TargetFillMs, 0.1);
            Assert.AreApproximatelyEqual(20.0, snap0.FillMs, 3.0, "Down-step to 0 ms should return near 20 ms fill.");
            Assert.AreEqual(0L, snap0.UnderrunCount);
            Assert.AreEqual(0L, snap0.OverrunCount);

            // Independent Secondary gain ramp: 1.0 -> 0.25 -> 0.0
            resampler.SetSecondaryVolume(0.25f);
            PumpBlocks(10);
            Assert.AreApproximatelyEqual(0.125f, outBuf[(block - 1) * 2], 0.02f, "Gain 0.25 on 0.5 input should yield ~0.125.");

            resampler.SetSecondaryVolume(0.0f);
            PumpBlocks(10);
            Assert.AreApproximatelyEqual(0.0f, outBuf[(block - 1) * 2], 1e-4f, "Gain 0.0 should yield silence.");
        }

        private static void Test_SilenceGap_5Minutes_InstantResumption()
        {
            const int sr = 48_000;
            const int block = 480; // 10 ms
            var resampler = new AdaptiveDriftResampler(sr, 2, sr, 2);
            resampler.PrimeWithSilence();

            float[] outBuf = new float[block * 2];
            float[] toneBuf = new float[block * 2];
            for (int f = 0; f < block; f++)
            {
                float s = 0.6f * (float)Math.Sin(2.0 * Math.PI * 440.0 * f / sr);
                toneBuf[f * 2] = s;
                toneBuf[f * 2 + 1] = s;
            }

            // 5 minutes = 300 s = 30,000 blocks of 10 ms silence (kept alive by Silent Render Client).
            for (int b = 0; b < 30_000; b++)
            {
                resampler.PushSilence(block);
                resampler.PullOutput(outBuf, block);
            }

            var midSnap = resampler.GetTelemetry();
            Assert.AreEqual(0L, midSnap.UnderrunCount, "5-minute silence gap caused underrun.");
            Assert.AreEqual(0L, midSnap.OverrunCount, "5-minute silence gap caused overrun.");
            Assert.AreApproximatelyEqual(midSnap.TargetFillMs, midSnap.FillMs, 2.0, "Fill drifted during 5-minute silence gap.");

            // Immediate signal resumption after 5 minutes of silence.
            float peak = 0f;
            for (int b = 0; b < 10; b++)
            {
                resampler.PushInput(toneBuf, block);
                resampler.PullOutput(outBuf, block);
                for (int i = 0; i < outBuf.Length; i++)
                {
                    Assert.IsTrue(float.IsFinite(outBuf[i]), "Non-finite output after silence gap.");
                    float a = Math.Abs(outBuf[i]);
                    if (a > peak) peak = a;
                }
            }

            Assert.IsTrue(peak > 0.5f, $"Signal failed to resume cleanly after 5-minute silence gap (peak={peak:F3}).");
        }

        private static void Test_PairingAdvisor_And_Validation()
        {
            var bt = new AudioDeviceInfo(
                Id: "bt-1",
                Name: "Sony WH-1000XM5",
                DisplayName: "Sony WH-1000XM5",
                DataFlow: EDataFlow.eRender,
                State: DeviceState.Active,
                IsDefaultConsole: true,
                IsDefaultCommunications: false,
                MasterVolume: 1.0f,
                IsMuted: false,
                IsHidden: false,
                CustomAlias: null,
                CustomIcon: null,
                IsBluetooth: true);

            var wired = new AudioDeviceInfo(
                Id: "wired-1",
                Name: "Realtek USB Audio",
                DisplayName: "Realtek USB Audio",
                DataFlow: EDataFlow.eRender,
                State: DeviceState.Active,
                IsDefaultConsole: false,
                IsDefaultCommunications: false,
                MasterVolume: 1.0f,
                IsMuted: false,
                IsHidden: false,
                CustomAlias: null,
                CustomIcon: null,
                IsBluetooth: false);

            var wired2 = wired with { Id = "wired-2", Name = "Speakers (USB DAC)", DisplayName = "Speakers (USB DAC)" };

            // Wired primary + BT secondary -> swap to BT primary + 180 ms offset.
            var recSwap = DualOutputPairingAdvisor.RecommendPairing(wired, bt);
            Assert.IsTrue(recSwap.ShouldSwap, "Should recommend swapping BT to Primary.");
            Assert.AreEqual("bt-1", recSwap.RecommendedPrimaryId);
            Assert.AreEqual("wired-1", recSwap.RecommendedSecondaryId);
            Assert.AreApproximatelyEqual(180.0, recSwap.RecommendedSyncDelayOffsetMs, 0.01);

            // BT primary + Wired secondary -> keep order + 180 ms offset.
            var recKeep = DualOutputPairingAdvisor.RecommendPairing(bt, wired);
            Assert.IsFalse(recKeep.ShouldSwap);
            Assert.AreEqual("bt-1", recKeep.RecommendedPrimaryId);
            Assert.AreEqual("wired-1", recKeep.RecommendedSecondaryId);
            Assert.AreApproximatelyEqual(180.0, recKeep.RecommendedSyncDelayOffsetMs, 0.01);

            // Wired + Wired -> keep order + 0 ms offset.
            var recWired = DualOutputPairingAdvisor.RecommendPairing(wired, wired2);
            Assert.IsFalse(recWired.ShouldSwap);
            Assert.AreApproximatelyEqual(0.0, recWired.RecommendedSyncDelayOffsetMs, 0.01);

            // Reject Primary == Secondary (including case differences / whitespace).
            using var engine = new DualOutputEngine();
            Assert.Throws<ArgumentException>(() => engine.Start("DEV-1", "dev-1"));
            Assert.Throws<ArgumentException>(() => engine.Start("  DEV-1 ", "DEV-1"));
            Assert.Throws<ArgumentException>(() => engine.Start("", "dev-2"));
        }

        private static void Test_HotUnplug_CleanStopUnder500ms()
        {
            var stoppedSignal = new ManualResetEventSlim(false);
            DualOutputStoppedEventArgs? receivedArgs = null;
            var sw = new Stopwatch();

            using var engine = new DualOutputEngine((primaryId, secondaryId, token, reportTelemetry) =>
            {
                reportTelemetry(new DualOutputTelemetrySnapshot(20.1, 20.0, 12.5, 13.0, 0, 0, 4800, 4800, 0));
                // Simulate running briefly, then hardware unplug (AUDCLNT_E_DEVICE_INVALIDATED).
                token.WaitHandle.WaitOne(50);
                sw.Restart();
                return new DualOutputStoppedEventArgs(
                    "Simulated device unplug",
                    deviceInvalidated: true,
                    hResult: AudioHResults.AUDCLNT_E_DEVICE_INVALIDATED,
                    failedEndpointId: secondaryId);
            });

            engine.Stopped += (_, args) =>
            {
                receivedArgs = args;
                sw.Stop();
                stoppedSignal.Set();
            };

            bool started = engine.Start("primary-dev", "secondary-dev");
            Assert.IsTrue(started, "Simulated engine failed to start.");
            Assert.IsTrue(stoppedSignal.Wait(1000), "Stopped event did not fire after simulated AUDCLNT_E_DEVICE_INVALIDATED.");
            Assert.NotNull(receivedArgs);
            Assert.IsTrue(receivedArgs!.DeviceInvalidated, "Expected DeviceInvalidated=true.");
            Assert.AreEqual(AudioHResults.AUDCLNT_E_DEVICE_INVALIDATED, receivedArgs.HResult);
            Assert.AreEqual("secondary-dev", receivedArgs.FailedEndpointId);
            Assert.AreEqual(DualOutputState.Faulted, engine.State);
            Assert.IsFalse(engine.IsRunning);
            Assert.IsTrue(sw.Elapsed.TotalMilliseconds < 500.0, $"Teardown took {sw.Elapsed.TotalMilliseconds:F1} ms (limit < 500 ms).");

            Console.WriteLine($"    [Hot-Unplug Sim] Clean teardown in {sw.Elapsed.TotalMilliseconds:F2} ms (HR=0x{receivedArgs.HResult:X8})");
        }

        private static void Test_HotPath_ZeroAlloc_And_CpuBudget()
        {
            const int sr = 48_000;
            const int block = 480; // 10 ms
            const int blocks = 10_000; // 100 seconds of audio

            var resampler = new AdaptiveDriftResampler(sr, 2, sr, 2);
            resampler.PrimeWithSilence();

            float[] inBuf = new float[block * 2];
            float[] outBuf = new float[block * 2];
            for (int f = 0; f < block; f++)
            {
                float s = 0.25f * (float)Math.Sin(2.0 * Math.PI * 1000.0 * f / sr);
                inBuf[f * 2] = s;
                inBuf[f * 2 + 1] = s;
            }

            // Warm up JIT completely before measuring allocations and CPU.
            for (int i = 0; i < 50; i++)
            {
                resampler.PushInput(inBuf, block);
                resampler.PullOutput(outBuf, block);
            }

            int gen2Before = GC.CollectionCount(2);
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            long startTicks = Stopwatch.GetTimestamp();

            for (int i = 0; i < blocks; i++)
            {
                resampler.PushInput(inBuf, block);
                resampler.PullOutput(outBuf, block);
            }

            TimeSpan elapsed = Stopwatch.GetElapsedTime(startTicks);
            long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            int gen2Delta = GC.CollectionCount(2) - gen2Before;

            double audioDurationSec = blocks * (double)block / sr;
            double cpuSingleCorePercent = (elapsed.TotalSeconds / audioDurationSec) * 100.0;

            Console.WriteLine(
                $"    [DSP Perf] {audioDurationSec:F0}s audio processed in {elapsed.TotalMilliseconds:F2} ms " +
                $"({cpuSingleCorePercent:F3}% of 1 core), Alloc={allocDelta} B, Gen2={gen2Delta}");

            Assert.AreEqual(0L, allocDelta, $"Hot DSP path allocated {allocDelta} bytes (expected 0).");
            Assert.AreEqual(0, gen2Delta, $"Hot DSP path triggered {gen2Delta} Gen2 collections (expected 0).");
            Assert.IsTrue(cpuSingleCorePercent < 1.5, $"Single-core CPU usage {cpuSingleCorePercent:F3}% exceeded 1.5% budget.");
        }

        private static void Test_ProGating_And_DefaultSettings()
        {
            var free = new QuickAudioSwitcher.Core.Services.MockLicenseService(LicenseStatus.Free);
            var pro = new QuickAudioSwitcher.Core.Services.MockLicenseService(LicenseStatus.ProLifetime);

            Assert.IsFalse(
                QuickAudioSwitcher.Core.Services.ProFeatureGating.HasAccess(free, QuickAudioSwitcher.Core.Services.ProFeature.DualOutput),
                "DualOutput must be gated behind Pro for Free users.");
            Assert.IsTrue(
                QuickAudioSwitcher.Core.Services.ProFeatureGating.HasAccess(pro, QuickAudioSwitcher.Core.Services.ProFeature.DualOutput),
                "DualOutput must be accessible for Pro users.");

            var settings = new AppSettings();
            Assert.IsFalse(settings.DualOutput.AutoStartOnLaunch, "DualOutput AutoStartOnLaunch must default to false.");
            Assert.AreEqual(100, settings.DualOutput.SecondaryVolumePercent);
            Assert.AreApproximatelyEqual(0.0, settings.DualOutput.SyncDelayOffsetMs, 0.001);

            settings.DualOutput.SyncDelayOffsetMs = 999.0;
            Assert.AreApproximatelyEqual(400.0, settings.DualOutput.SyncDelayOffsetMs, 0.001);
            settings.DualOutput.SyncDelayOffsetMs = -50.0;
            Assert.AreApproximatelyEqual(0.0, settings.DualOutput.SyncDelayOffsetMs, 0.001);
            settings.DualOutput.SecondaryVolumePercent = 150;
            Assert.AreEqual(100, settings.DualOutput.SecondaryVolumePercent);
            settings.DualOutput.SecondaryVolumePercent = -10;
            Assert.AreEqual(0, settings.DualOutput.SecondaryVolumePercent);
        }

        // -------------------------------------------------------------------------
        // CLI subcommand: --dual-output-soak
        // -------------------------------------------------------------------------
        public static int RunSoakCli(string[] args)
        {
            bool listOnly = false;
            string? primaryArg = null;
            string? secondaryArg = null;
            int seconds = 15;
            double offsetMs = 0.0;
            int secondaryVolPercent = 100;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, "--list", StringComparison.OrdinalIgnoreCase))
                {
                    listOnly = true;
                }
                else if (string.Equals(a, "--primary", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    primaryArg = args[++i];
                }
                else if (string.Equals(a, "--secondary", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    secondaryArg = args[++i];
                }
                else if (string.Equals(a, "--seconds", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length && int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int s))
                {
                    seconds = Math.Clamp(s, 1, 86_400);
                }
                else if (string.Equals(a, "--offset-ms", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length && double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out double o))
                {
                    offsetMs = Math.Clamp(o, 0.0, 400.0);
                }
                else if (string.Equals(a, "--secondary-vol", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length && int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
                {
                    secondaryVolPercent = Math.Clamp(v, 0, 100);
                }
            }

            var endpoints = DualOutputEngine.ListActiveRenderEndpoints();
            Console.WriteLine("================================================================================");
            Console.WriteLine(" Dual Output WASAPI Prototype — Live Hardware Soak CLI");
            Console.WriteLine("================================================================================");
            Console.WriteLine($"Active eRender endpoints: {endpoints.Length}");
            for (int i = 0; i < endpoints.Length; i++)
            {
                var ep = endpoints[i];
                Console.WriteLine($"  [{i}] {ep.FriendlyName} | {(ep.IsBluetooth ? "Bluetooth" : "Wired/USB")} | {ep.SampleRate} Hz {ep.Channels}ch | {ep.Id}");
            }

            if (listOnly)
            {
                return 0;
            }

            if (endpoints.Length < 2)
            {
                Console.WriteLine();
                Console.WriteLine("VERDICT: INCONCLUSIVE (fewer than 2 active render endpoints available on this host).");
                return 2;
            }

            var primary = ResolveEndpoint(endpoints, primaryArg) ?? endpoints[0];
            var secondary = ResolveEndpoint(endpoints, secondaryArg) ?? (endpoints[0].Id != primary.Id ? endpoints[0] : endpoints[1]);

            if (string.Equals(primary.Id, secondary.Id, StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("ERROR: Primary and Secondary resolved to the same endpoint. Pass distinct --primary and --secondary.");
                return 1;
            }

            var rec = DualOutputPairingAdvisor.RecommendPairing(primary, secondary);
            Console.WriteLine();
            Console.WriteLine($"Primary  : {primary.FriendlyName} ({(primary.IsBluetooth ? "BT" : "Wired/USB")})");
            Console.WriteLine($"Secondary: {secondary.FriendlyName} ({(secondary.IsBluetooth ? "BT" : "Wired/USB")})");
            Console.WriteLine($"Advisor  : {(rec.ShouldSwap ? "SWAP RECOMMENDED -> " : "OK -> ")}{rec.Reason}");
            Console.WriteLine($"Config   : Duration={seconds}s, Offset={offsetMs:F1}ms, SecondaryVol={secondaryVolPercent}%");
            Console.WriteLine();

            using var proc = Process.GetCurrentProcess();
            proc.Refresh();
            long ramBaselineBytes = proc.WorkingSet64;
            var stopEvent = new ManualResetEventSlim(false);
            DualOutputStoppedEventArgs? unexpectedStop = null;

            using var engine = new DualOutputEngine();
            engine.Stopped += (_, e) =>
            {
                unexpectedStop = e;
                stopEvent.Set();
            };

            if (!engine.Start(primary.Id, secondary.Id, offsetMs, secondaryVolPercent / 100f))
            {
                Console.WriteLine($"ERROR: Failed to start dual output engine. Reason: {unexpectedStop?.Reason ?? "Unknown"}");
                return 1;
            }

            const double warmupSec = 2.0;
            int gen2Start = GC.CollectionCount(2);
            TimeSpan cpuStart = proc.TotalProcessorTime;
            var wallSw = Stopwatch.StartNew();
            int nextPrintSec = 5;
            double maxFillErrMs = 0.0;
            double maxAppliedPpm = 0.0;
            double avgCpuOneCore = 0.0;
            int cpuSamples = 0;

            while (wallSw.Elapsed.TotalSeconds < seconds && !stopEvent.IsSet)
            {
                stopEvent.Wait(500);
                double wallNowSec = wallSw.Elapsed.TotalSeconds;
                int elapsedSec = (int)wallNowSec;
                var snap = engine.GetTelemetry();
                if (wallNowSec >= warmupSec)
                {
                    double fillErr = Math.Abs(snap.FillMs - snap.TargetFillMs);
                    if (fillErr > maxFillErrMs) maxFillErrMs = fillErr;
                    double absPpm = Math.Abs(snap.AppliedRatioOffsetPpm);
                    if (absPpm > maxAppliedPpm) maxAppliedPpm = absPpm;
                }

                if (elapsedSec >= nextPrintSec || stopEvent.IsSet || elapsedSec >= seconds)
                {
                    proc.Refresh();
                    double cpuElapsedSec = (proc.TotalProcessorTime - cpuStart).TotalSeconds;
                    double wallSec = Math.Max(0.1, wallSw.Elapsed.TotalSeconds);
                    double cpuOneCorePct = (cpuElapsedSec / wallSec) * 100.0;
                    double cpuTotalPct = cpuOneCorePct / Math.Max(1, Environment.ProcessorCount);
                    int gen2Delta = GC.CollectionCount(2) - gen2Start;
                    avgCpuOneCore += cpuOneCorePct;
                    cpuSamples++;

                    Console.WriteLine(
                        $"[t={elapsedSec,4}s] Fill={snap.FillMs,6:F2}/{snap.TargetFillMs,5:F1}ms | " +
                        $"Drift={snap.EstimatedDriftPpm,+6:F1}ppm | Applied={snap.AppliedRatioOffsetPpm,+6:F1}ppm | " +
                        $"UR={snap.UnderrunCount} OR={snap.OverrunCount} | " +
                        $"CPU={cpuOneCorePct,4:F2}% (1c) / {cpuTotalPct,4:F2}% (all) | Gen2={gen2Delta}");
                    nextPrintSec += 5;
                }
            }

            proc.Refresh();
            double peakRamDeltaMb = (proc.WorkingSet64 - ramBaselineBytes) / (1024.0 * 1024.0);
            engine.Stop("Soak test complete");
            wallSw.Stop();
            proc.Refresh();

            var finalSnap = engine.GetTelemetry();
            double totalCpuSec = (proc.TotalProcessorTime - cpuStart).TotalSeconds;
            double finalCpu1Core = (totalCpuSec / Math.Max(0.1, wallSw.Elapsed.TotalSeconds)) * 100.0;
            double finalCpuTotal = finalCpu1Core / Math.Max(1, Environment.ProcessorCount);
            int finalGen2 = GC.CollectionCount(2) - gen2Start;
            double ramMb = proc.WorkingSet64 / (1024.0 * 1024.0);

            bool passGlitch = finalSnap.UnderrunCount == 0 && finalSnap.OverrunCount == 0;
            bool passFill = maxFillErrMs <= 5.0;
            bool passCpu = finalCpu1Core < 1.5;
            bool passGc = finalGen2 == 0;
            bool passNoFault = unexpectedStop == null || !unexpectedStop.DeviceInvalidated;
            bool go = passGlitch && passFill && passCpu && passGc && passNoFault;

            Console.WriteLine();
            Console.WriteLine("--------------------------------------------------------------------------------");
            Console.WriteLine($"Captured={finalSnap.FramesCaptured}, Rendered={finalSnap.FramesRendered}, SilenceInjected={finalSnap.SilenceFramesInjected}");
            Console.WriteLine($"MaxFillErr={maxFillErrMs:F2} ms (post-warmup {warmupSec:F0}s, limit <= 5.0 ms) | MaxAppliedPpm={maxAppliedPpm:F1} ppm");
            Console.WriteLine($"CPU={finalCpu1Core:F2}% 1-core / {finalCpuTotal:F2}% total (limit < 1.5% 1-core) | RAM={ramMb:F1} MB (Delta={peakRamDeltaMb:+0.0;-0.0;0.0} MB) | Gen2={finalGen2}");
            Console.WriteLine($"Underruns={finalSnap.UnderrunCount}, Overruns={finalSnap.OverrunCount}, DeviceFault={unexpectedStop?.DeviceInvalidated ?? false}");
            Console.WriteLine($"VERDICT: {(go ? "GO" : "NO-GO / REVIEW")}");
            Console.WriteLine("================================================================================");

            _ = avgCpuOneCore;
            _ = cpuSamples;
            return go ? 0 : 1;
        }

        private static DualOutputDeviceEndpoint? ResolveEndpoint(DualOutputDeviceEndpoint[] endpoints, string? arg)
        {
            if (string.IsNullOrWhiteSpace(arg)) return null;
            if (int.TryParse(arg.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx) &&
                idx >= 0 && idx < endpoints.Length)
            {
                return endpoints[idx];
            }

            foreach (var ep in endpoints)
            {
                if (string.Equals(ep.Id, arg.Trim(), StringComparison.OrdinalIgnoreCase))
                    return ep;
            }
            foreach (var ep in endpoints)
            {
                if (ep.FriendlyName.Contains(arg.Trim(), StringComparison.OrdinalIgnoreCase))
                    return ep;
            }
            return null;
        }
    }
}
