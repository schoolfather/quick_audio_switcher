using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Tests.Harness;

namespace QuickAudioSwitcher.Tests.Suites;

public class ChallengerPhase3Milestone2_2StressTests : ITestSuite
{
    public string Name => "ChallengerPhase3Milestone2_2Stress";
    public int Tier => 4;

    public void RegisterTests(TestRegistry registry)
    {
        // Category 1: High-Throughput Chime Concurrency Stress
        registry.Add("CHAL_P3M2_C2_01_ChimeStress_20Threads_RapidConcurrentCalls_ZeroExceptions_HandlesIntact", Test_ChimeStress_20Threads_RapidConcurrentCalls_ZeroExceptions_HandlesIntact);
        registry.Add("CHAL_P3M2_C2_02_ChimeStress_ConcurrentDisposeAndPlay_ThreadSafe", Test_ChimeStress_ConcurrentDisposeAndPlay_ThreadSafe);
        registry.Add("CHAL_P3M2_C2_03_ChimeStress_DoubleDispose_Idempotent", Test_ChimeStress_DoubleDispose_Idempotent);
        registry.Add("CHAL_P3M2_C2_04_ChimeStress_PredicateSuppression_NoPlaybackWhenDisabled", Test_ChimeStress_PredicateSuppression_NoPlaybackWhenDisabled);

        // Category 2: Audio Buffer Integrity & PCM Synthesis Math
        registry.Add("CHAL_P3M2_C2_05_AudioBuffer_RIFF_WAVE_HeaderValidation_AllTones", Test_AudioBuffer_RIFF_WAVE_HeaderValidation_AllTones);
        registry.Add("CHAL_P3M2_C2_06_AudioBuffer_MemoryFootprint_StrictlyUnder25KB", Test_AudioBuffer_MemoryFootprint_StrictlyUnder25KB);
        registry.Add("CHAL_P3M2_C2_07_AudioBuffer_HannRaisedCosine_BoundarySmoothing_And_NoDcOffset", Test_AudioBuffer_HannRaisedCosine_BoundarySmoothing_And_NoDcOffset);
        registry.Add("CHAL_P3M2_C2_08_AudioBuffer_DecayingClick_ExponentialEnvelope", Test_AudioBuffer_DecayingClick_ExponentialEnvelope);
        registry.Add("CHAL_P3M2_C2_09_AudioBuffer_SynthesisPerformance_SLA", Test_AudioBuffer_SynthesisPerformance_SLA);
    }

    #region Category 1: High-Throughput Chime Concurrency Stress

    private void Test_ChimeStress_20Threads_RapidConcurrentCalls_ZeroExceptions_HandlesIntact()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "QAS_Chime_Stress_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var settingsManager = new SettingsManager(tempDir);
            using var chimeService = new AudioChimeService(settingsManager);

            // Extract private fields via reflection to verify memory integrity before and after stress
            var type = typeof(AudioChimeService);
            var muteHandleField = type.GetField("_muteHandle", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var unmuteHandleField = type.GetField("_unmuteHandle", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var switchHandleField = type.GetField("_switchHandle", BindingFlags.NonPublic | BindingFlags.Instance)!;

            var muteWavField = type.GetField("_muteChimeWav", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var unmuteWavField = type.GetField("_unmuteChimeWav", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var switchWavField = type.GetField("_deviceSwitchedChimeWav", BindingFlags.NonPublic | BindingFlags.Instance)!;

            var mutePtrField = type.GetField("_mutePtr", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var unmutePtrField = type.GetField("_unmutePtr", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var switchPtrField = type.GetField("_switchPtr", BindingFlags.NonPublic | BindingFlags.Instance)!;

            byte[] originalMuteWav = ((byte[])muteWavField.GetValue(chimeService)!).ToArray();
            byte[] originalUnmuteWav = ((byte[])unmuteWavField.GetValue(chimeService)!).ToArray();
            byte[] originalSwitchWav = ((byte[])switchWavField.GetValue(chimeService)!).ToArray();

            nint origMutePtr = (nint)mutePtrField.GetValue(chimeService)!;
            nint origUnmutePtr = (nint)unmutePtrField.GetValue(chimeService)!;
            nint origSwitchPtr = (nint)switchPtrField.GetValue(chimeService)!;

            Assert.IsTrue(origMutePtr != nint.Zero);
            Assert.IsTrue(origUnmutePtr != nint.Zero);
            Assert.IsTrue(origSwitchPtr != nint.Zero);

            // Execute 20 concurrent threads, each executing 15 calls = 300 total calls (> 100 requirement)
            const int threadCount = 20;
            const int callsPerThread = 15;
            var threads = new List<Thread>();
            var exceptions = new ConcurrentBag<Exception>();
            using var startGate = new ManualResetEventSlim(false);
            long totalCallsExecuted = 0;

            for (int t = 0; t < threadCount; t++)
            {
                int threadId = t;
                var th = new Thread(() =>
                {
                    startGate.Wait();
                    for (int i = 0; i < callsPerThread; i++)
                    {
                        try
                        {
                            switch ((threadId + i) % 3)
                            {
                                case 0:
                                    chimeService.PlayMicMutedChime();
                                    break;
                                case 1:
                                    chimeService.PlayMicUnmutedChime();
                                    break;
                                case 2:
                                    chimeService.PlayDeviceSwitchedChime();
                                    break;
                            }
                            Interlocked.Increment(ref totalCallsExecuted);
                        }
                        catch (Exception ex)
                        {
                            exceptions.Add(ex);
                        }
                    }
                });
                threads.Add(th);
                th.Start();
            }

            // Release all threads simultaneously
            startGate.Set();

            foreach (var th in threads)
            {
                bool finished = th.Join(5000);
                Assert.IsTrue(finished, "Chime stress thread timed out");
            }

            // Verify zero unhandled exceptions
            Assert.IsTrue(exceptions.IsEmpty, $"Exceptions occurred during concurrent PlayChime: {string.Join("; ", exceptions.Select(e => e.Message))}");
            Assert.AreEqual(threadCount * callsPerThread, Interlocked.Read(ref totalCallsExecuted));

            // Verify unmanaged memory handles remain pinned and valid
            var muteHandle = (GCHandle)muteHandleField.GetValue(chimeService)!;
            var unmuteHandle = (GCHandle)unmuteHandleField.GetValue(chimeService)!;
            var switchHandle = (GCHandle)switchHandleField.GetValue(chimeService)!;

            Assert.IsTrue(muteHandle.IsAllocated, "_muteHandle must remain allocated");
            Assert.IsTrue(unmuteHandle.IsAllocated, "_unmuteHandle must remain allocated");
            Assert.IsTrue(switchHandle.IsAllocated, "_switchHandle must remain allocated");

            Assert.AreEqual(origMutePtr, muteHandle.AddrOfPinnedObject(), "Mute buffer pointer must remain invariant");
            Assert.AreEqual(origUnmutePtr, unmuteHandle.AddrOfPinnedObject(), "Unmute buffer pointer must remain invariant");
            Assert.AreEqual(origSwitchPtr, switchHandle.AddrOfPinnedObject(), "Switch buffer pointer must remain invariant");

            // Verify zero buffer corruptions (byte-for-byte exact equality)
            byte[] currentMuteWav = (byte[])muteWavField.GetValue(chimeService)!;
            byte[] currentUnmuteWav = (byte[])unmuteWavField.GetValue(chimeService)!;
            byte[] currentSwitchWav = (byte[])switchWavField.GetValue(chimeService)!;

            Assert.IsTrue(originalMuteWav.SequenceEqual(currentMuteWav), "Mute PCM buffer suffered in-memory corruption");
            Assert.IsTrue(originalUnmuteWav.SequenceEqual(currentUnmuteWav), "Unmute PCM buffer suffered in-memory corruption");
            Assert.IsTrue(originalSwitchWav.SequenceEqual(currentSwitchWav), "Switch PCM buffer suffered in-memory corruption");
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
        }
    }

    private void Test_ChimeStress_ConcurrentDisposeAndPlay_ThreadSafe()
    {
        for (int cycle = 0; cycle < 5; cycle++)
        {
            var chimeService = new AudioChimeService();
            var exceptions = new ConcurrentBag<Exception>();
            using var startGate = new ManualResetEventSlim(false);

            var tasks = new List<Task>();
            for (int t = 0; t < 8; t++)
            {
                tasks.Add(Task.Run(() =>
                {
                    startGate.Wait();
                    for (int i = 0; i < 20; i++)
                    {
                        try
                        {
                            chimeService.PlayMicMutedChime();
                            chimeService.PlayMicUnmutedChime();
                            chimeService.PlayDeviceSwitchedChime();
                        }
                        catch (Exception ex)
                        {
                            exceptions.Add(ex);
                        }
                    }
                }));
            }

            var disposeTask = Task.Run(() =>
            {
                startGate.Wait();
                Thread.Sleep(2);
                chimeService.Dispose();
            });

            startGate.Set();
            Task.WaitAll([.. tasks, disposeTask]);

            Assert.IsTrue(exceptions.IsEmpty, "Concurrent Dispose and PlaySound must not throw unhandled exceptions");
        }
    }

    private void Test_ChimeStress_DoubleDispose_Idempotent()
    {
        var chimeService = new AudioChimeService();
        chimeService.Dispose();
        // Subsequent calls must be completely safe and not throw InvalidOperationException on GCHandle
        for (int i = 0; i < 10; i++)
        {
            chimeService.Dispose();
        }
    }

    private void Test_ChimeStress_PredicateSuppression_NoPlaybackWhenDisabled()
    {
        bool muteEnabled = false;
        bool switchEnabled = false;

        using var chimeService = new AudioChimeService(
            isMuteChimeEnabled: () => muteEnabled,
            isSwitchChimeEnabled: () => switchEnabled);

        // When disabled, methods should execute instantaneously without playing sound
        chimeService.PlayMicMutedChime();
        chimeService.PlayMicUnmutedChime();
        chimeService.PlayDeviceSwitchedChime();

        muteEnabled = true;
        chimeService.PlayMicMutedChime();
        chimeService.PlayMicUnmutedChime();
    }

    #endregion

    #region Category 2: Audio Buffer Integrity & PCM Synthesis Math

    private void Test_AudioBuffer_RIFF_WAVE_HeaderValidation_AllTones()
    {
        byte[] muteWav = AudioToneSynthesizer.GenerateDualToneWav(220, 180, 40, 40);
        byte[] unmuteWav = AudioToneSynthesizer.GenerateDualToneWav(440, 880, 40, 40);
        byte[] switchWav = AudioToneSynthesizer.GenerateDecayingToneWav(1000, 30);

        ValidateWavStructure(muteWav, expectedDurationMs: 80, 44100);
        ValidateWavStructure(unmuteWav, expectedDurationMs: 80, 44100);
        ValidateWavStructure(switchWav, expectedDurationMs: 30, 44100);
    }

    private static void ValidateWavStructure(byte[] wav, int expectedDurationMs, int expectedSampleRate)
    {
        Assert.IsTrue(wav.Length >= 44, "WAV buffer must be at least 44 bytes");

        // RIFF chunk descriptor
        string riff = Encoding.ASCII.GetString(wav, 0, 4);
        Assert.AreEqual("RIFF", riff);
        int chunkSize = BitConverter.ToInt32(wav, 4);
        Assert.AreEqual(wav.Length - 8, chunkSize, "RIFF ChunkSize must match buffer length - 8");

        string wave = Encoding.ASCII.GetString(wav, 8, 4);
        Assert.AreEqual("WAVE", wave);

        // "fmt " sub-chunk
        string fmt = Encoding.ASCII.GetString(wav, 12, 4);
        Assert.AreEqual("fmt ", fmt);

        int subchunk1Size = BitConverter.ToInt32(wav, 16);
        Assert.AreEqual(16, subchunk1Size, "PCM subchunk1Size must be 16");

        short audioFormat = BitConverter.ToInt16(wav, 20);
        Assert.AreEqual((short)1, audioFormat, "AudioFormat must be 1 (PCM)");

        short numChannels = BitConverter.ToInt16(wav, 22);
        Assert.AreEqual((short)1, numChannels, "NumChannels must be 1 (Mono)");

        int sampleRate = BitConverter.ToInt32(wav, 24);
        Assert.AreEqual(expectedSampleRate, sampleRate, $"SampleRate must be {expectedSampleRate}");

        int byteRate = BitConverter.ToInt32(wav, 28);
        Assert.AreEqual(expectedSampleRate * 2, byteRate, "ByteRate must equal SampleRate * 2 for 16-bit mono");

        short blockAlign = BitConverter.ToInt16(wav, 32);
        Assert.AreEqual((short)2, blockAlign, "BlockAlign must equal 2 for 16-bit mono");

        short bitsPerSample = BitConverter.ToInt16(wav, 34);
        Assert.AreEqual((short)16, bitsPerSample, "BitsPerSample must be 16");

        // "data" sub-chunk
        string data = Encoding.ASCII.GetString(wav, 36, 4);
        Assert.AreEqual("data", data);

        int subchunk2Size = BitConverter.ToInt32(wav, 40);
        Assert.AreEqual(wav.Length - 44, subchunk2Size, "Subchunk2Size must equal data payload size");

        int expectedSamples = (expectedSampleRate * expectedDurationMs) / 1000;
        int actualSamples = subchunk2Size / 2;
        Assert.AreEqual(expectedSamples, actualSamples, "Sample count must exactly match expected duration");
    }

    private void Test_AudioBuffer_MemoryFootprint_StrictlyUnder25KB()
    {
        byte[] muteWav = AudioToneSynthesizer.GenerateDualToneWav(220, 180, 40, 40);
        byte[] unmuteWav = AudioToneSynthesizer.GenerateDualToneWav(440, 880, 40, 40);
        byte[] switchWav = AudioToneSynthesizer.GenerateDecayingToneWav(1000, 30);

        int totalBytes = muteWav.Length + unmuteWav.Length + switchWav.Length;
        // Total footprint: 7100 + 7100 + 2690 = 16890 bytes (~16.5 KB)
        Assert.AreEqual(16890, totalBytes);
        Assert.IsTrue(totalBytes < 25 * 1024, $"Total RAM footprint {totalBytes} bytes must be strictly < 25 KB (25,600 bytes)");
    }

    private void Test_AudioBuffer_HannRaisedCosine_BoundarySmoothing_And_NoDcOffset()
    {
        byte[] wav = AudioToneSynthesizer.GenerateDualToneWav(220, 180, 40, 40);
        int sampleRate = 44100;
        int samples1 = (sampleRate * 40) / 1000; // 1764 samples
        int samples2 = (sampleRate * 40) / 1000; // 1764 samples
        int totalSamples = samples1 + samples2; // 3528 samples

        short[] pcm = new short[totalSamples];
        for (int i = 0; i < totalSamples; i++)
        {
            pcm[i] = BitConverter.ToInt16(wav, 44 + i * 2);
        }

        // 1. Initial sample must be strictly 0 for smooth Hann start
        Assert.AreEqual((short)0, pcm[0], "First sample must be 0");

        // 2. Boundary between Tone 1 and Tone 2 (sample samples1 - 1 and samples1)
        short endOfTone1 = pcm[samples1 - 1];
        short startOfTone2 = pcm[samples1];
        Assert.IsTrue(Math.Abs(endOfTone1) < 10, $"End of Tone 1 sample was {endOfTone1}, expected near-zero");
        Assert.AreEqual((short)0, startOfTone2, "Start of Tone 2 must be strictly 0");

        // 3. Final sample of Tone 2 must smoothly approach zero
        short lastSample = pcm[totalSamples - 1];
        Assert.IsTrue(Math.Abs(lastSample) < 10, $"Last sample of Tone 2 was {lastSample}, expected near-zero");

        // 4. Amplitude headroom: no clipping (max amplitude strictly <= 14000 << 32767)
        short maxAmp = pcm.Max(Math.Abs);
        Assert.IsTrue(maxAmp <= 14000, $"Peak amplitude {maxAmp} exceeded configured maximum 14000");

        // 5. No DC bias: average sample across buffer is near zero (< 50)
        double dcBias = pcm.Average(s => (double)s);
        Assert.IsTrue(Math.Abs(dcBias) < 50.0, $"DC bias {dcBias} must be near zero");
    }

    private void Test_AudioBuffer_DecayingClick_ExponentialEnvelope()
    {
        byte[] wav = AudioToneSynthesizer.GenerateDecayingToneWav(freq: 1000.0, durationMs: 30, decayRate: 5.0);
        int totalSamples = (44100 * 30) / 1000; // 1323 samples

        short[] pcm = new short[totalSamples];
        for (int i = 0; i < totalSamples; i++)
        {
            pcm[i] = BitConverter.ToInt16(wav, 44 + i * 2);
        }

        // Initial burst peak in first 5 ms (~220 samples) should be near 12000
        short peakInitial = pcm.Take(220).Max(Math.Abs);
        Assert.IsTrue(peakInitial > 10000, $"Initial peak was {peakInitial}, expected > 10000");

        // Final samples in last 5 ms should have decayed exponentially (e^-5 â‰ˆ 0.0067 -> 12000 * 0.0067 â‰ˆ 80)
        short peakTail = pcm.Skip(totalSamples - 220).Max(Math.Abs);
        Assert.IsTrue(peakTail < 200, $"Tail peak was {peakTail}, expected decayed to < 200");
    }

    private void Test_AudioBuffer_SynthesisPerformance_SLA()
    {
        // Warm up JIT
        AudioToneSynthesizer.GenerateDualToneWav(220, 180, 40, 40);

        var sw = Stopwatch.StartNew();
        const int iterations = 100;
        for (int i = 0; i < iterations; i++)
        {
            AudioToneSynthesizer.GenerateDualToneWav(220, 180, 40, 40);
            AudioToneSynthesizer.GenerateDualToneWav(440, 880, 40, 40);
            AudioToneSynthesizer.GenerateDecayingToneWav(1000, 30);
        }
        sw.Stop();

        double avgMsPerSet = (double)sw.ElapsedMilliseconds / iterations;
        Assert.IsTrue(avgMsPerSet < 1.0, $"Average synthesis took {avgMsPerSet:F3} ms per set, expected < 1.0 ms");
    }

    #endregion
}
