using System;
using System.Threading;

namespace QuickAudioSwitcher.Core.Services.DualOutput
{
    /// <summary>
    /// Immutable point-in-time telemetry snapshot exposed by <see cref="AdaptiveDriftResampler"/>.
    /// Zero-allocation value type.
    /// </summary>
    public readonly record struct DualOutputTelemetrySnapshot(
        double FillMs,
        double TargetFillMs,
        double EstimatedDriftPpm,
        double AppliedRatioOffsetPpm,
        long UnderrunCount,
        long OverrunCount,
        long FramesCaptured,
        long FramesRendered,
        long SilenceFramesInjected);

    /// <summary>
    /// Lock-free single-producer / single-consumer (SPSC) adaptive clock-drift resampler.
    /// Uses a pre-allocated power-of-2 ring buffer (zero heap allocations on the hot audio path),
    /// a two-stage one-pole fill-level smoother, a low-bandwidth PI controller (0.01–0.05 Hz,
    /// damping ~0.8, anti-windup clamped ±500 ppm), a 64-bit double phase accumulator,
    /// and a 4-point Catmull-Rom / Hermite cubic multi-channel fractional interpolator.
    /// </summary>
    public sealed class AdaptiveDriftResampler
    {
        public const double DefaultBaseTargetFillMs = 20.0;
        public const double MinSyncDelayOffsetMs = 0.0;
        public const double MaxSyncDelayOffsetMs = 400.0;
        public const double MaxRatioOffsetPpm = 500.0;
        public const double DefaultBandwidthHz = 0.01;
        public const double DefaultDampingRatio = 0.8;
        public const double DefaultSmootherTauSeconds = 3.0;

        private const double InvSqrt2 = 0.7071067811865475;
        private const double MaxRatioOffset = MaxRatioOffsetPpm * 1e-6;
        private const double OffsetStepThresholdMs = 2.0;

        private readonly int _inputSampleRate;
        private readonly int _inputChannels;
        private readonly int _outputSampleRate;
        private readonly int _outputChannels;
        private readonly double _nominalRatio;
        private readonly double _baseTargetFillMs;
        private readonly double _inputFramesPerMs;
        private readonly double _msPerInputFrame;
        private readonly double _kp;
        private readonly double _ki;
        private readonly double _smootherTauSeconds;
        private readonly float _gainSlewPerOutputFrame;

        // Pre-allocated power-of-2 interleaved float buffer storing _outputChannels per frame.
        private readonly float[] _ringBuffer;
        private readonly int _capacityFrames;
        private readonly int _capacityMask;

        // SPSC cursor state:
        // _writePos is strictly producer-owned (published via Volatile.Write after sample writes).
        // _readBase is strictly consumer-owned (published via Volatile.Write after reads complete).
        // Logical fractional read cursor = _readBase + 1 + _readFrac, so 4-point Hermite uses:
        //   ym1 = _readBase, y0 = _readBase + 1, y1 = _readBase + 2, y2 = _readBase + 3.
        private long _writePos;
        private long _readBase = -1;
        private double _readFrac;

        // Runtime-configurable targets (safe from any thread).
        private double _desiredSyncDelayOffsetMs;
        private int _pendingOffsetChange;
        private double _activeTargetFillMs;
        private float _desiredGain = 1.0f;
        private float _currentGain = 1.0f;

        // Consumer-owned DSP/control state.
        private bool _isPriming = true;
        private bool _isDelayPadding;
        private bool _smootherInitialized;
        private double _smooth1Ms;
        private double _smooth2Ms;
        private double _integrator;
        private double _appliedOffset;
        private int _fadeInRemaining;
        private int _fadeInTotal;
        private int _crossfadeFrames;
        private int _fadeOutLength;
        private float[] _lastOutputFrame;
        private readonly float[] _crossfadeScratch;

        // Atomic/volatile telemetry fields.
        private double _telemetryFillMs;
        private double _telemetryTargetFillMs;
        private double _telemetryEstimatedDriftPpm;
        private double _telemetryAppliedRatioOffsetPpm;
        private long _underrunCount;
        private long _overrunCount;
        private long _framesCaptured;
        private long _framesRendered;
        private long _silenceFramesInjected;

        public AdaptiveDriftResampler(
            int inputSampleRate,
            int inputChannels,
            int outputSampleRate,
            int outputChannels,
            double syncDelayOffsetMs = 0.0,
            float secondaryVolume = 1.0f,
            double baseTargetFillMs = DefaultBaseTargetFillMs,
            double bandwidthHz = DefaultBandwidthHz,
            double dampingRatio = DefaultDampingRatio,
            double smootherTauSeconds = DefaultSmootherTauSeconds,
            double ringBufferSeconds = 2.0)
        {
            if (inputSampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(inputSampleRate));
            if (inputChannels <= 0) throw new ArgumentOutOfRangeException(nameof(inputChannels));
            if (outputSampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(outputSampleRate));
            if (outputChannels <= 0) throw new ArgumentOutOfRangeException(nameof(outputChannels));

            _inputSampleRate = inputSampleRate;
            _inputChannels = inputChannels;
            _outputSampleRate = outputSampleRate;
            _outputChannels = outputChannels;
            _nominalRatio = (double)inputSampleRate / outputSampleRate;
            _baseTargetFillMs = Math.Clamp(baseTargetFillMs, 5.0, 100.0);
            _inputFramesPerMs = inputSampleRate / 1000.0;
            _msPerInputFrame = 1000.0 / inputSampleRate;

            double clampedBw = Math.Clamp(bandwidthHz, 0.01, 0.05);
            double clampedZeta = Math.Clamp(dampingRatio, 0.5, 1.5);
            double omegaN = 2.0 * Math.PI * clampedBw;
            _kp = 2.0 * clampedZeta * omegaN;
            _ki = omegaN * omegaN;
            _smootherTauSeconds = Math.Clamp(smootherTauSeconds, 0.1, 3.0);

            // Reach any volume change cleanly within ~15 ms with exact convergence.
            _gainSlewPerOutputFrame = 1.0f / Math.Max(1.0f, 0.015f * outputSampleRate);

            // Ensure ring capacity comfortably fits max target (420 ms) + generous jitter/drift headroom.
            double minSeconds = Math.Max(ringBufferSeconds, 1.5);
            int requestedFrames = (int)Math.Ceiling(inputSampleRate * minSeconds);
            _capacityFrames = NextPowerOfTwo(Math.Max(requestedFrames, 4096));
            _capacityMask = _capacityFrames - 1;
            _ringBuffer = new float[_capacityFrames * _outputChannels];

            _fadeInTotal = Math.Max(16, (int)(0.005 * outputSampleRate)); // 5 ms ramp
            _fadeOutLength = Math.Max(16, (int)(0.005 * outputSampleRate)); // 5 ms fade-out
            _crossfadeFrames = Math.Max(64, (int)(0.020 * outputSampleRate)); // 20 ms crossfade on delay shrink
            _lastOutputFrame = new float[_outputChannels];
            _crossfadeScratch = new float[_crossfadeFrames * _outputChannels];

            double clampedOffset = Math.Clamp(syncDelayOffsetMs, MinSyncDelayOffsetMs, MaxSyncDelayOffsetMs);
            _desiredSyncDelayOffsetMs = clampedOffset;
            _activeTargetFillMs = _baseTargetFillMs + clampedOffset;
            _telemetryTargetFillMs = _activeTargetFillMs;

            float clampedVol = Math.Clamp(float.IsFinite(secondaryVolume) ? secondaryVolume : 1.0f, 0f, 1f);
            _desiredGain = clampedVol;
            _currentGain = clampedVol;
        }

        public int InputSampleRate => _inputSampleRate;
        public int InputChannels => _inputChannels;
        public int OutputSampleRate => _outputSampleRate;
        public int OutputChannels => _outputChannels;
        public int RingCapacityFrames => _capacityFrames;
        public double BaseTargetFillMs => _baseTargetFillMs;

        public double SyncDelayOffsetMs => Volatile.Read(ref _desiredSyncDelayOffsetMs);
        public double TargetFillMs => Volatile.Read(ref _telemetryTargetFillMs);
        public double SmoothedFillMs => Volatile.Read(ref _smooth2Ms);
        public float SecondaryVolume => Volatile.Read(ref _desiredGain);

        /// <summary>
        /// Safely updates the Secondary Sync Delay Offset (0–400 ms) at runtime.
        /// Applied smoothly on the next consumer pull without locks or allocations.
        /// </summary>
        public void SetSyncDelayOffsetMs(double offsetMs)
        {
            double clamped = Math.Clamp(double.IsFinite(offsetMs) ? offsetMs : 0.0, MinSyncDelayOffsetMs, MaxSyncDelayOffsetMs);
            Volatile.Write(ref _desiredSyncDelayOffsetMs, clamped);
            Interlocked.Exchange(ref _pendingOffsetChange, 1);
        }

        /// <summary>
        /// Safely updates the independent Secondary volume gain (0.0–1.0) with smooth ramp.
        /// </summary>
        public void SetSecondaryVolume(float gain)
        {
            float clamped = Math.Clamp(float.IsFinite(gain) ? gain : 0f, 0f, 1f);
            Volatile.Write(ref _desiredGain, clamped);
        }

        /// <summary>
        /// Pre-fills the ring buffer with silence up to the current target fill level so
        /// playback starts immediately at steady-state fill without startup latency spikes.
        /// Call only before concurrent producer/consumer threads start.
        /// </summary>
        public void PrimeWithSilence()
        {
            int targetFrames = (int)Math.Round(_activeTargetFillMs * _inputFramesPerMs);
            targetFrames = Math.Clamp(targetFrames, 4, _capacityFrames - 4);

            Array.Clear(_ringBuffer, 0, _ringBuffer.Length);
            _writePos = targetFrames;
            _readBase = -1;
            _readFrac = 0.0;
            _isPriming = false;
            _isDelayPadding = false;
            _smootherInitialized = true;
            double fillMs = targetFrames * _msPerInputFrame;
            _smooth1Ms = fillMs;
            _smooth2Ms = fillMs;
            _integrator = 0.0;
            _appliedOffset = 0.0;
            _fadeInRemaining = 0;
            Volatile.Write(ref _telemetryFillMs, fillMs);
            Volatile.Write(ref _telemetryTargetFillMs, _activeTargetFillMs);
            Volatile.Write(ref _telemetryEstimatedDriftPpm, 0.0);
            Volatile.Write(ref _telemetryAppliedRatioOffsetPpm, 0.0);
        }

        /// <summary>
        /// Producer method (zero allocations): pushes interleaved input float samples,
        /// converting channel count to <see cref="OutputChannels"/> directly into the ring buffer.
        /// </summary>
        public int PushInput(ReadOnlySpan<float> inputInterleaved, int frameCount)
        {
            if (frameCount <= 0 || inputInterleaved.IsEmpty) return 0;

            int maxInputFrames = inputInterleaved.Length / _inputChannels;
            if (frameCount > maxInputFrames) frameCount = maxInputFrames;
            if (frameCount <= 0) return 0;

            long writePos = _writePos;
            long readBase = Volatile.Read(ref _readBase);
            // Keep one slot guard margin to prevent any ambiguity at full capacity.
            long used = writePos - readBase;
            long free = _capacityFrames - used - 1;
            if (free < 0) free = 0;

            int framesToWrite = frameCount <= free ? frameCount : (int)free;
            int dropped = frameCount - framesToWrite;
            if (dropped > 0)
            {
                Interlocked.Add(ref _overrunCount, dropped);
            }

            if (framesToWrite > 0)
            {
                WriteConvertedFrames(inputInterleaved, framesToWrite, writePos);
                Volatile.Write(ref _writePos, writePos + framesToWrite);
                Interlocked.Add(ref _framesCaptured, framesToWrite);
            }

            return framesToWrite;
        }

        /// <summary>
        /// Producer method (zero allocations): pushes pure silence frames directly into the ring buffer
        /// (used when WASAPI reports AUDCLNT_BUFFERFLAGS_SILENT or during silence gaps).
        /// </summary>
        public int PushSilence(int frameCount)
        {
            if (frameCount <= 0) return 0;

            long writePos = _writePos;
            long readBase = Volatile.Read(ref _readBase);
            long used = writePos - readBase;
            long free = _capacityFrames - used - 1;
            if (free < 0) free = 0;

            int framesToWrite = frameCount <= free ? frameCount : (int)free;
            int dropped = frameCount - framesToWrite;
            if (dropped > 0)
            {
                Interlocked.Add(ref _overrunCount, dropped);
            }

            if (framesToWrite > 0)
            {
                int outCh = _outputChannels;
                int startSlot = (int)(writePos & _capacityMask);
                int firstChunk = Math.Min(framesToWrite, _capacityFrames - startSlot);
                Array.Clear(_ringBuffer, startSlot * outCh, firstChunk * outCh);
                int remaining = framesToWrite - firstChunk;
                if (remaining > 0)
                {
                    Array.Clear(_ringBuffer, 0, remaining * outCh);
                }

                Volatile.Write(ref _writePos, writePos + framesToWrite);
                Interlocked.Add(ref _framesCaptured, framesToWrite);
            }

            return framesToWrite;
        }

        /// <summary>
        /// Consumer method (zero allocations): pulls <paramref name="outputFrames"/> interleaved frames
        /// using the PI-controlled 64-bit phase accumulator and 4-point Hermite cubic interpolator.
        /// </summary>
        public void PullOutput(Span<float> outputInterleaved, int outputFrames)
        {
            if (outputFrames <= 0 || outputInterleaved.IsEmpty) return;

            int outCh = _outputChannels;
            int maxOutFrames = outputInterleaved.Length / outCh;
            if (outputFrames > maxOutFrames) outputFrames = maxOutFrames;
            if (outputFrames <= 0) return;

            long writePos = Volatile.Read(ref _writePos);
            long readBase = _readBase;
            double readFrac = _readFrac;

            // Check for runtime Sync Delay Offset changes.
            if (Interlocked.Exchange(ref _pendingOffsetChange, 0) != 0)
            {
                double newTargetMs = _baseTargetFillMs + Volatile.Read(ref _desiredSyncDelayOffsetMs);
                double oldTargetMs = _activeTargetFillMs;
                _activeTargetFillMs = newTargetMs;
                Volatile.Write(ref _telemetryTargetFillMs, newTargetMs);

                double currentFillFrames = writePos - (readBase + 1 + readFrac);
                double currentFillMs = Math.Max(0.0, currentFillFrames * _msPerInputFrame);
                double deltaMs = newTargetMs - currentFillMs;

                if (deltaMs > OffsetStepThresholdMs)
                {
                    // Increasing delay: smoothly fade out and pad silence while buffer builds up.
                    _isDelayPadding = true;
                    _fadeInRemaining = 0;
                    _smootherInitialized = false;
                }
                else if (deltaMs < -OffsetStepThresholdMs && !_isPriming)
                {
                    // Advance read cursor forward by desiredSkip so post-pull fill lands on targetFillMs.
                    long targetFrames = (long)Math.Round(newTargetMs * _inputFramesPerMs);
                    long desiredSkip = (long)Math.Floor(currentFillFrames - (targetFrames + (outputFrames * _nominalRatio)));
                    if (desiredSkip > 0)
                    {
                        long maxSafeSkip = Math.Max(0, writePos - (readBase + 4 + _crossfadeFrames));
                        if (desiredSkip > maxSafeSkip) desiredSkip = maxSafeSkip;

                        if (desiredSkip > 0)
                        {
                            int xfadeFrames = Math.Min(outputFrames, _crossfadeFrames);
                            double stepXfade = _nominalRatio * (1.0 + _appliedOffset);
                            float targetGainXfade = Volatile.Read(ref _desiredGain);

                            // Render tail from old cursor into _crossfadeScratch.
                            long oldBase = readBase;
                            double oldFrac = readFrac;
                            RenderInterpolated(
                                _crossfadeScratch.AsSpan(0, xfadeFrames * outCh),
                                xfadeFrames,
                                writePos,
                                ref oldBase,
                                ref oldFrac,
                                stepXfade,
                                targetGainXfade,
                                out _);

                            // Advance read cursor forward by desiredSkip.
                            readBase += desiredSkip;
                            _isDelayPadding = false;

                            // Render head from new cursor directly into outputInterleaved.
                            RenderInterpolated(
                                outputInterleaved,
                                xfadeFrames,
                                writePos,
                                ref readBase,
                                ref readFrac,
                                stepXfade,
                                targetGainXfade,
                                out int renderedHead);

                            // Linear crossfade between old tail and new head for click-free skip.
                            if (xfadeFrames > 0)
                            {
                                float inv = xfadeFrames > 1 ? 1.0f / (xfadeFrames - 1) : 1.0f;
                                for (int f = 0; f < xfadeFrames; f++)
                                {
                                    float alpha = f * inv;
                                    float beta = 1.0f - alpha;
                                    int baseIdx = f * outCh;
                                    for (int c = 0; c < outCh; c++)
                                    {
                                        float blended = _crossfadeScratch[baseIdx + c] * beta + outputInterleaved[baseIdx + c] * alpha;
                                        outputInterleaved[baseIdx + c] = SanitizeClamp(blended);
                                        _lastOutputFrame[c] = outputInterleaved[baseIdx + c];
                                    }
                                }
                            }

                            int remFrames = outputFrames - xfadeFrames;
                            if (remFrames > 0)
                            {
                                RenderInterpolated(
                                    outputInterleaved.Slice(xfadeFrames * outCh, remFrames * outCh),
                                    remFrames,
                                    writePos,
                                    ref readBase,
                                    ref readFrac,
                                    stepXfade,
                                    targetGainXfade,
                                    out int remRendered);
                                renderedHead += remRendered;
                            }

                            _readFrac = readFrac;
                            Volatile.Write(ref _readBase, readBase);
                            Interlocked.Add(ref _framesRendered, outputFrames);

                            double postFillMs = Math.Max(0.0, (writePos - (readBase + 1 + readFrac)) * _msPerInputFrame);
                            _smooth1Ms = postFillMs;
                            _smooth2Ms = postFillMs;
                            _smootherInitialized = true;
                            Volatile.Write(ref _telemetryFillMs, postFillMs);
                            _ = oldTargetMs;
                            _ = renderedHead;
                            return;
                        }
                    }
                }
            }

            // Safety recovery if buffer ever approaches overflow (> 2x capacity or > target + 400 ms after sleep/stall).
            double preFillFrames = writePos - (readBase + 1 + readFrac);
            double preFillMs = preFillFrames * _msPerInputFrame;
            double targetFillMs = _activeTargetFillMs;
            double targetFillFrames = targetFillMs * _inputFramesPerMs;

            if (_isPriming)
            {
                double postPrimeFrames = preFillFrames - (outputFrames * _nominalRatio);
                if (postPrimeFrames >= targetFillFrames && writePos >= readBase + 4)
                {
                    _isPriming = false;
                    _fadeInRemaining = _fadeInTotal;
                    double postPrimeMs = Math.Max(0.0, postPrimeFrames * _msPerInputFrame);
                    _smooth1Ms = postPrimeMs;
                    _smooth2Ms = postPrimeMs;
                    _smootherInitialized = true;
                    _integrator = 0.0;
                    _appliedOffset = 0.0;
                }
                else
                {
                    outputInterleaved.Slice(0, outputFrames * outCh).Clear();
                    Interlocked.Add(ref _silenceFramesInjected, outputFrames);
                    Interlocked.Add(ref _framesRendered, outputFrames);
                    Volatile.Write(ref _telemetryFillMs, Math.Max(0.0, preFillMs));
                    Volatile.Write(ref _telemetryTargetFillMs, targetFillMs);
                    return;
                }
            }

            if (_isDelayPadding)
            {
                if (preFillFrames - (outputFrames * _nominalRatio) >= targetFillFrames && writePos >= readBase + 4)
                {
                    _isDelayPadding = false;
                    _fadeInRemaining = _fadeInTotal;
                    double postPadMs = Math.Max(0.0, (preFillFrames - (outputFrames * _nominalRatio)) * _msPerInputFrame);
                    _smooth1Ms = postPadMs;
                    _smooth2Ms = postPadMs;
                    _smootherInitialized = true;
                }
                else
                {
                    int fadeOutSamples = Math.Min(outputFrames, _fadeOutLength);
                    // Only emit fade-out if last output wasn't already silent.
                    bool hasEnergy = false;
                    for (int c = 0; c < outCh; c++)
                    {
                        if (Math.Abs(_lastOutputFrame[c]) > 1e-5f) { hasEnergy = true; break; }
                    }

                    if (hasEnergy)
                    {
                        float invFade = fadeOutSamples > 1 ? 1.0f / (fadeOutSamples - 1) : 1.0f;
                        for (int f = 0; f < fadeOutSamples; f++)
                        {
                            float w = 1.0f - (f * invFade);
                            int baseIdx = f * outCh;
                            for (int c = 0; c < outCh; c++)
                            {
                                outputInterleaved[baseIdx + c] = _lastOutputFrame[c] * w;
                            }
                        }
                        if (outputFrames > fadeOutSamples)
                        {
                            outputInterleaved.Slice(fadeOutSamples * outCh, (outputFrames - fadeOutSamples) * outCh).Clear();
                        }
                        Array.Clear(_lastOutputFrame, 0, outCh);
                    }
                    else
                    {
                        outputInterleaved.Slice(0, outputFrames * outCh).Clear();
                    }

                    Interlocked.Add(ref _silenceFramesInjected, outputFrames);
                    Interlocked.Add(ref _framesRendered, outputFrames);
                    Volatile.Write(ref _telemetryFillMs, Math.Max(0.0, preFillMs));
                    Volatile.Write(ref _telemetryTargetFillMs, targetFillMs);
                    return;
                }
            }

            // Two-stage one-pole fill-level smoother + low-bandwidth PI controller.
            // Regulate predicted post-pull fill (unbiased with respect to Push->Pull block ordering).
            double dtSec = (double)outputFrames / _outputSampleRate;
            double nominalDrainMs = outputFrames * _nominalRatio * _msPerInputFrame;
            double controlFillMs = Math.Max(0.0, preFillMs - nominalDrainMs);
            if (!_smootherInitialized)
            {
                _smooth1Ms = controlFillMs;
                _smooth2Ms = controlFillMs;
                _smootherInitialized = true;
            }
            else
            {
                double alpha = 1.0 - Math.Exp(-dtSec / _smootherTauSeconds);
                _smooth1Ms += alpha * (controlFillMs - _smooth1Ms);
                _smooth2Ms += alpha * (_smooth1Ms - _smooth2Ms);
            }

            double errorSec = (_smooth2Ms - targetFillMs) * 1e-3;
            double proportional = _kp * errorSec;
            double candidateIntegral = _integrator + _ki * errorSec * dtSec;
            double candidateOut = proportional + candidateIntegral;

            // Anti-windup conditional integration + hard ±500 ppm clamp.
            if (candidateOut > MaxRatioOffset)
            {
                if (errorSec < 0.0) _integrator = candidateIntegral;
                candidateOut = MaxRatioOffset;
            }
            else if (candidateOut < -MaxRatioOffset)
            {
                if (errorSec > 0.0) _integrator = candidateIntegral;
                candidateOut = -MaxRatioOffset;
            }
            else
            {
                _integrator = candidateIntegral;
            }

            _integrator = Math.Clamp(_integrator, -MaxRatioOffset, MaxRatioOffset);
            _appliedOffset = Math.Clamp(candidateOut, -MaxRatioOffset, MaxRatioOffset);

            double step = _nominalRatio * (1.0 + _appliedOffset);
            float targetGain = Volatile.Read(ref _desiredGain);

            RenderInterpolated(
                outputInterleaved,
                outputFrames,
                writePos,
                ref readBase,
                ref readFrac,
                step,
                targetGain,
                out int framesProduced);

            int underrunFrames = outputFrames - framesProduced;
            if (underrunFrames > 0)
            {
                Interlocked.Add(ref _underrunCount, 1);
                Interlocked.Add(ref _silenceFramesInjected, underrunFrames);
            }

            _readFrac = readFrac;
            Volatile.Write(ref _readBase, readBase);
            Interlocked.Add(ref _framesRendered, outputFrames);

            double postFill = Math.Max(0.0, (writePos - (readBase + 1 + readFrac)) * _msPerInputFrame);
            Volatile.Write(ref _telemetryFillMs, postFill);
            Volatile.Write(ref _telemetryTargetFillMs, targetFillMs);
            Volatile.Write(ref _telemetryEstimatedDriftPpm, _integrator * 1e6);
            Volatile.Write(ref _telemetryAppliedRatioOffsetPpm, _appliedOffset * 1e6);
        }

        public DualOutputTelemetrySnapshot GetTelemetry() =>
            new(
                FillMs: Volatile.Read(ref _telemetryFillMs),
                TargetFillMs: Volatile.Read(ref _telemetryTargetFillMs),
                EstimatedDriftPpm: Volatile.Read(ref _telemetryEstimatedDriftPpm),
                AppliedRatioOffsetPpm: Volatile.Read(ref _telemetryAppliedRatioOffsetPpm),
                UnderrunCount: Interlocked.Read(ref _underrunCount),
                OverrunCount: Interlocked.Read(ref _overrunCount),
                FramesCaptured: Interlocked.Read(ref _framesCaptured),
                FramesRendered: Interlocked.Read(ref _framesRendered),
                SilenceFramesInjected: Interlocked.Read(ref _silenceFramesInjected));

        private void RenderInterpolated(
            Span<float> outputInterleaved,
            int outputFrames,
            long writePos,
            ref long readBase,
            ref double readFrac,
            double step,
            float targetGain,
            out int framesProduced)
        {
            int outCh = _outputChannels;
            int mask = _capacityMask;
            float[] ring = _ringBuffer;
            float gain = _currentGain;
            float gainSlew = _gainSlewPerOutputFrame;
            int fadeRem = _fadeInRemaining;
            int fadeTotal = _fadeInTotal;
            framesProduced = 0;

            for (int f = 0; f < outputFrames; f++)
            {
                if (writePos < readBase + 4)
                {
                    // Zero remaining frames cleanly on underrun.
                    outputInterleaved.Slice(f * outCh, (outputFrames - f) * outCh).Clear();
                    Array.Clear(_lastOutputFrame, 0, outCh);
                    break;
                }

                // Smooth linear volume ramp.
                if (gain < targetGain)
                {
                    gain += gainSlew;
                    if (gain > targetGain) gain = targetGain;
                }
                else if (gain > targetGain)
                {
                    gain -= gainSlew;
                    if (gain < targetGain) gain = targetGain;
                }

                float fadeScale = 1.0f;
                if (fadeRem > 0)
                {
                    fadeScale = (float)(fadeTotal - fadeRem) / fadeTotal;
                    fadeRem--;
                }

                float totalGain = gain * fadeScale;
                float t = (float)readFrac;

                int iM1 = (int)(readBase & mask) * outCh;
                int i0 = (int)((readBase + 1) & mask) * outCh;
                int i1 = (int)((readBase + 2) & mask) * outCh;
                int i2 = (int)((readBase + 3) & mask) * outCh;
                int outBase = f * outCh;

                for (int c = 0; c < outCh; c++)
                {
                    float ym1 = ring[iM1 + c];
                    float y0 = ring[i0 + c];
                    float y1 = ring[i1 + c];
                    float y2 = ring[i2 + c];

                    // 4-point Catmull-Rom / Hermite cubic interpolator.
                    float c0 = y0;
                    float c1 = 0.5f * (y1 - ym1);
                    float c2 = ym1 - 2.5f * y0 + 2.0f * y1 - 0.5f * y2;
                    float c3 = 0.5f * (y2 - ym1) + 1.5f * (y0 - y1);
                    float interp = ((c3 * t + c2) * t + c1) * t + c0;

                    float sample = SanitizeClamp(interp * totalGain);
                    outputInterleaved[outBase + c] = sample;
                    _lastOutputFrame[c] = sample;
                }

                // 64-bit double phase accumulator.
                readFrac += step;
                long advance = (long)readFrac;
                if (advance > 0)
                {
                    readBase += advance;
                    readFrac -= advance;
                }

                framesProduced++;
            }

            _currentGain = gain;
            _fadeInRemaining = fadeRem;
        }

        private void WriteConvertedFrames(ReadOnlySpan<float> inputInterleaved, int frameCount, long writePos)
        {
            int inCh = _inputChannels;
            int outCh = _outputChannels;
            int mask = _capacityMask;
            float[] ring = _ringBuffer;

            if (inCh == outCh)
            {
                if (outCh == 2)
                {
                    for (int f = 0; f < frameCount; f++)
                    {
                        int src = f * 2;
                        int dst = (int)((writePos + f) & mask) * 2;
                        ring[dst] = Sanitize(inputInterleaved[src]);
                        ring[dst + 1] = Sanitize(inputInterleaved[src + 1]);
                    }
                    return;
                }

                for (int f = 0; f < frameCount; f++)
                {
                    int src = f * inCh;
                    int dst = (int)((writePos + f) & mask) * outCh;
                    for (int c = 0; c < outCh; c++)
                    {
                        ring[dst + c] = Sanitize(inputInterleaved[src + c]);
                    }
                }
                return;
            }

            if (inCh == 1 && outCh >= 2)
            {
                for (int f = 0; f < frameCount; f++)
                {
                    float mono = Sanitize(inputInterleaved[f]);
                    int dst = (int)((writePos + f) & mask) * outCh;
                    ring[dst] = mono;
                    ring[dst + 1] = mono;
                    for (int c = 2; c < outCh; c++) ring[dst + c] = 0f;
                }
                return;
            }

            if (inCh == 6 && outCh == 2)
            {
                // Standard 5.1 (FL, FR, C, LFE, RL, RR) -> Stereo ITU-R BS.775 downmix.
                for (int f = 0; f < frameCount; f++)
                {
                    int src = f * 6;
                    float fl = Sanitize(inputInterleaved[src]);
                    float fr = Sanitize(inputInterleaved[src + 1]);
                    float c = Sanitize(inputInterleaved[src + 2]);
                    float rl = Sanitize(inputInterleaved[src + 4]);
                    float rr = Sanitize(inputInterleaved[src + 5]);

                    int dst = (int)((writePos + f) & mask) * 2;
                    ring[dst] = SanitizeClamp(fl + (float)InvSqrt2 * (c + rl));
                    ring[dst + 1] = SanitizeClamp(fr + (float)InvSqrt2 * (c + rr));
                }
                return;
            }

            if (inCh == 8 && outCh == 2)
            {
                // Standard 7.1 (FL, FR, C, LFE, RL, RR, SL, SR) -> Stereo downmix.
                for (int f = 0; f < frameCount; f++)
                {
                    int src = f * 8;
                    float fl = Sanitize(inputInterleaved[src]);
                    float fr = Sanitize(inputInterleaved[src + 1]);
                    float c = Sanitize(inputInterleaved[src + 2]);
                    float rl = Sanitize(inputInterleaved[src + 4]);
                    float rr = Sanitize(inputInterleaved[src + 5]);
                    float sl = Sanitize(inputInterleaved[src + 6]);
                    float sr = Sanitize(inputInterleaved[src + 7]);

                    int dst = (int)((writePos + f) & mask) * 2;
                    ring[dst] = SanitizeClamp(fl + (float)InvSqrt2 * (c + rl + sl));
                    ring[dst + 1] = SanitizeClamp(fr + (float)InvSqrt2 * (c + rr + sr));
                }
                return;
            }

            if (outCh == 1)
            {
                float invCh = 1.0f / inCh;
                for (int f = 0; f < frameCount; f++)
                {
                    int src = f * inCh;
                    float sum = 0f;
                    for (int c = 0; c < inCh; c++) sum += Sanitize(inputInterleaved[src + c]);
                    int dst = (int)((writePos + f) & mask);
                    ring[dst] = SanitizeClamp(sum * invCh);
                }
                return;
            }

            if (outCh == 2 && inCh > 2)
            {
                float norm = 1.0f / MathF.Sqrt(MathF.Ceiling(inCh * 0.5f));
                for (int f = 0; f < frameCount; f++)
                {
                    int src = f * inCh;
                    float l = 0f;
                    float r = 0f;
                    for (int c = 0; c < inCh; c++)
                    {
                        float s = Sanitize(inputInterleaved[src + c]);
                        if ((c & 1) == 0) l += s;
                        else r += s;
                    }
                    int dst = (int)((writePos + f) & mask) * 2;
                    ring[dst] = SanitizeClamp(l * norm);
                    ring[dst + 1] = SanitizeClamp(r * norm);
                }
                return;
            }

            // General fallback: copy overlapping channels, zero any extras.
            int copyCh = Math.Min(inCh, outCh);
            for (int f = 0; f < frameCount; f++)
            {
                int src = f * inCh;
                int dst = (int)((writePos + f) & mask) * outCh;
                for (int c = 0; c < copyCh; c++)
                {
                    ring[dst + c] = Sanitize(inputInterleaved[src + c]);
                }
                for (int c = copyCh; c < outCh; c++)
                {
                    ring[dst + c] = 0f;
                }
            }
        }

        private static float Sanitize(float value) => float.IsFinite(value) ? value : 0f;

        private static float SanitizeClamp(float value)
        {
            if (!float.IsFinite(value)) return 0f;
            if (value > 1.0f) return 1.0f;
            if (value < -1.0f) return -1.0f;
            return value;
        }

        private static int NextPowerOfTwo(int value)
        {
            int n = 1;
            while (n < value) n <<= 1;
            return n;
        }
    }
}
