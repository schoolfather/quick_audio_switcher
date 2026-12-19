using System;
using System.Runtime.InteropServices;
using System.Threading;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services;

/// <summary>
/// Pure 0-MB user-mode WASAPI shared-mode render DSP synthesizer for ambient focus soundscapes.
/// Channels: Rain (Free), Brown (Free), Pink (Pro), WarmWind (Pro), Cafe (Pro), Gamma40Hz (Pro),
/// plus optional subtle LFO oscillation (Pro) and a built-in Sleep / Pomodoro fade-out timer.
/// Zero audio asset files, zero external packages, zero kernel drivers.
/// </summary>
public sealed class AmbientSoundscapeService : IAmbientSoundscapeService
{
    private const uint CLSCTX_ALL = 0x17;
    private const int AUDCLNT_SHAREMODE_SHARED = 0;
    private const ushort WAVE_FORMAT_IEEE_FLOAT = 3;
    private const ushort WAVE_FORMAT_EXTENSIBLE = 0xFFFE;
    private static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new("00000003-0000-0010-8000-00AA00389B71");

    private readonly SettingsManager? _settingsManager;
    private readonly Func<DateTime> _utcNow;
    private readonly bool _enableAudioOutput;
    private readonly object _stateLock = new();

    private readonly double[] _channelVolumes = new double[6];
    private double _masterVolume = 0.65;
    private bool _enabled;
    private bool _isPlaying;
    private bool _pausedForCall;
    private bool _callActive;
    private bool _enableOscillation;
    private bool _pauseDuringCalls = true;

    private CancellationTokenSource? _renderCts;
    private Thread? _renderThread;

    private Timer? _sleepTimer;
    private DateTime? _timerEndUtc;
    private int _fadeOutSeconds = 30;
    private bool _isTimerRunning;
    private bool _disposed;

    public event EventHandler? StateChanged;
    public event EventHandler? TimerTick;
    public event EventHandler? TimerFinished;

    public AmbientSoundscapeService(
        SettingsManager? settingsManager = null,
        Func<DateTime>? utcNow = null,
        bool enableAudioOutput = true)
    {
        _settingsManager = settingsManager;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _enableAudioOutput = enableAudioOutput;

        if (_settingsManager != null)
        {
            var s = _settingsManager.CurrentSettings.Soundscape ?? new SoundscapeSettings();
            _masterVolume = Clamp01(s.MasterVolume);
            _channelVolumes[(int)SoundscapeChannel.Rain] = Clamp01(s.RainVolume);
            _channelVolumes[(int)SoundscapeChannel.Brown] = Clamp01(s.BrownVolume);
            _channelVolumes[(int)SoundscapeChannel.Pink] = Clamp01(s.PinkVolume);
            _channelVolumes[(int)SoundscapeChannel.WarmWind] = Clamp01(s.WarmWindVolume);
            _channelVolumes[(int)SoundscapeChannel.Cafe] = Clamp01(s.CafeVolume);
            _channelVolumes[(int)SoundscapeChannel.Gamma40Hz] = Clamp01(s.Gamma40HzVolume);
            _enableOscillation = s.EnableOscillation;
            _pauseDuringCalls = s.PauseDuringCalls;
            _fadeOutSeconds = Math.Clamp(_settingsManager.CurrentSettings.SleepTimer?.FadeOutSeconds ?? 30, 0, 120);
        }
    }

    public bool IsPlaying { get { lock (_stateLock) return _isPlaying; } }
    public bool IsPausedForCall { get { lock (_stateLock) return _pausedForCall; } }
    public bool IsEnabled { get { lock (_stateLock) return _enabled; } }
    public double MasterVolume { get { lock (_stateLock) return _masterVolume; } }
    public bool EnableOscillation { get { lock (_stateLock) return _enableOscillation; } }
    public bool IsTimerRunning { get { lock (_stateLock) return _isTimerRunning; } }

    public bool PauseDuringCalls
    {
        get { lock (_stateLock) return _pauseDuringCalls; }
        set
        {
            bool changed = false;
            lock (_stateLock)
            {
                if (_pauseDuringCalls == value) return;
                _pauseDuringCalls = value;
                if (!value && _pausedForCall)
                {
                    _pausedForCall = false;
                    changed = ReconcilePlaybackLocked();
                }
                else if (value && _callActive && _enabled && !_pausedForCall)
                {
                    _pausedForCall = true;
                    changed = ReconcilePlaybackLocked();
                }
            }
            if (changed) RaiseStateChanged();
        }
    }

    public TimeSpan Remaining
    {
        get
        {
            lock (_stateLock)
            {
                if (!_isTimerRunning || _timerEndUtc == null) return TimeSpan.Zero;
                var rem = _timerEndUtc.Value - _utcNow();
                return rem > TimeSpan.Zero ? rem : TimeSpan.Zero;
            }
        }
    }

    public double CurrentFadeMultiplier
    {
        get
        {
            lock (_stateLock)
            {
                if (!_isTimerRunning || _timerEndUtc == null || _fadeOutSeconds <= 0)
                    return 1.0;

                double remainingSeconds = (_timerEndUtc.Value - _utcNow()).TotalSeconds;
                if (remainingSeconds >= _fadeOutSeconds) return 1.0;
                if (remainingSeconds <= 0) return 0.0;
                // Smooth cosine fade-out curve
                double t = remainingSeconds / _fadeOutSeconds;
                return 0.5 - 0.5 * Math.Cos(Math.PI * t);
            }
        }
    }

    public void SetEnabled(bool enabled)
    {
        bool changed;
        lock (_stateLock)
        {
            if (_disposed) return;
            if (_enabled == enabled && !(!enabled && _pausedForCall)) return;
            _enabled = enabled;
            if (!enabled)
            {
                _pausedForCall = false;
            }
            else if (_pauseDuringCalls && _callActive)
            {
                _pausedForCall = true;
            }
            changed = ReconcilePlaybackLocked() || true;
        }
        PersistSoundscapeToSettings();
        if (changed) RaiseStateChanged();
    }

    public void SetMasterVolume(double volume)
    {
        double clamped = Clamp01(volume);
        bool changed;
        lock (_stateLock)
        {
            if (_disposed) return;
            changed = Math.Abs(_masterVolume - clamped) > 0.0001;
            _masterVolume = clamped;
        }
        if (changed)
        {
            PersistSoundscapeToSettings();
            RaiseStateChanged();
        }
    }

    public double GetChannelVolume(SoundscapeChannel channel)
    {
        int idx = (int)channel;
        if ((uint)idx >= (uint)_channelVolumes.Length) return 0.0;
        lock (_stateLock) return _channelVolumes[idx];
    }

    public void SetChannelVolume(SoundscapeChannel channel, double volume)
    {
        int idx = (int)channel;
        if ((uint)idx >= (uint)_channelVolumes.Length) return;
        double clamped = Clamp01(volume);
        bool changed;
        lock (_stateLock)
        {
            if (_disposed) return;
            changed = Math.Abs(_channelVolumes[idx] - clamped) > 0.0001;
            _channelVolumes[idx] = clamped;
        }
        if (changed)
        {
            PersistSoundscapeToSettings();
            RaiseStateChanged();
        }
    }

    public void SetOscillation(bool enabled)
    {
        bool changed;
        lock (_stateLock)
        {
            if (_disposed) return;
            changed = _enableOscillation != enabled;
            _enableOscillation = enabled;
        }
        if (changed)
        {
            PersistSoundscapeToSettings();
            RaiseStateChanged();
        }
    }

    public void ApplySettings(SoundscapeSettings settings)
    {
        if (settings == null) throw new ArgumentNullException(nameof(settings));
        lock (_stateLock)
        {
            if (_disposed) return;
            _masterVolume = Clamp01(settings.MasterVolume);
            _channelVolumes[(int)SoundscapeChannel.Rain] = Clamp01(settings.RainVolume);
            _channelVolumes[(int)SoundscapeChannel.Brown] = Clamp01(settings.BrownVolume);
            _channelVolumes[(int)SoundscapeChannel.Pink] = Clamp01(settings.PinkVolume);
            _channelVolumes[(int)SoundscapeChannel.WarmWind] = Clamp01(settings.WarmWindVolume);
            _channelVolumes[(int)SoundscapeChannel.Cafe] = Clamp01(settings.CafeVolume);
            _channelVolumes[(int)SoundscapeChannel.Gamma40Hz] = Clamp01(settings.Gamma40HzVolume);
            _enableOscillation = settings.EnableOscillation;
            _pauseDuringCalls = settings.PauseDuringCalls;
            _enabled = settings.Enabled;
            if (!_enabled)
            {
                _pausedForCall = false;
            }
            else if (_pauseDuringCalls && _callActive)
            {
                _pausedForCall = true;
            }
            ReconcilePlaybackLocked();
        }
        RaiseStateChanged();
    }

    public void SetCallActive(bool isCallActive)
    {
        bool changed = false;
        lock (_stateLock)
        {
            if (_disposed) return;
            _callActive = isCallActive;
            if (isCallActive)
            {
                if (_pauseDuringCalls && _enabled && !_pausedForCall)
                {
                    _pausedForCall = true;
                    changed = ReconcilePlaybackLocked() || true;
                }
            }
            else
            {
                if (_pausedForCall)
                {
                    _pausedForCall = false;
                    changed = ReconcilePlaybackLocked() || true;
                }
            }
        }
        if (changed) RaiseStateChanged();
    }

    public void StartTimer(int minutes)
    {
        int clampedMinutes = Math.Clamp(minutes, 1, 240);
        lock (_stateLock)
        {
            if (_disposed) return;
            _fadeOutSeconds = Math.Clamp(_settingsManager?.CurrentSettings.SleepTimer?.FadeOutSeconds ?? 30, 0, 120);
            _timerEndUtc = _utcNow().AddMinutes(clampedMinutes);
            _isTimerRunning = true;
            _sleepTimer?.Dispose();
            _sleepTimer = new Timer(_ => OnTimerCallback(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }
        RaiseStateChanged();
        RaiseTimerTick();
    }

    public void CancelTimer()
    {
        bool wasRunning;
        lock (_stateLock)
        {
            wasRunning = _isTimerRunning;
            _isTimerRunning = false;
            _timerEndUtc = null;
            _sleepTimer?.Dispose();
            _sleepTimer = null;
        }
        if (wasRunning)
        {
            RaiseStateChanged();
        }
    }

    /// <summary>Evaluates the countdown timer immediately (used by internal timer and deterministic unit tests).</summary>
    public bool ProcessTimerTick()
    {
        bool finished = false;
        bool ticked = false;

        lock (_stateLock)
        {
            if (!_isTimerRunning || _timerEndUtc == null) return false;

            if (_utcNow() >= _timerEndUtc.Value)
            {
                _isTimerRunning = false;
                _timerEndUtc = null;
                _sleepTimer?.Dispose();
                _sleepTimer = null;
                _enabled = false;
                _pausedForCall = false;
                ReconcilePlaybackLocked();
                finished = true;
            }
            else
            {
                ticked = true;
            }
        }

        if (finished)
        {
            PersistSoundscapeToSettings();
            RaiseStateChanged();
            RaiseTimerFinished();
        }
        else if (ticked)
        {
            RaiseTimerTick();
        }

        return finished;
    }

    private void OnTimerCallback()
    {
        try { ProcessTimerTick(); }
        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
    }

    private bool ReconcilePlaybackLocked()
    {
        bool shouldPlay = _enabled && !_pausedForCall;
        if (shouldPlay == _isPlaying) return false;

        if (shouldPlay)
        {
            _isPlaying = true;
            if (_enableAudioOutput)
            {
                StartRenderThreadLocked();
            }
        }
        else
        {
            _isPlaying = false;
            StopRenderThreadLocked();
        }
        return true;
    }

    private void StartRenderThreadLocked()
    {
        StopRenderThreadLocked();
        var cts = new CancellationTokenSource();
        _renderCts = cts;
        var token = cts.Token;

        _renderThread = new Thread(() => RunWasapiRenderLoop(token))
        {
            Name = "SoundBar-AmbientSoundscape",
            IsBackground = true,
            Priority = ThreadPriority.Normal
        };
        _renderThread.SetApartmentState(ApartmentState.MTA);
        _renderThread.Start();
    }

    private void StopRenderThreadLocked()
    {
        var cts = _renderCts;
        var thread = _renderThread;
        _renderCts = null;
        _renderThread = null;

        try { cts?.Cancel(); }
        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }

        if (thread != null && thread.IsAlive && thread != Thread.CurrentThread)
        {
            try { thread.Join(500); }
            catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
        }

        cts?.Dispose();
    }

    private void RunWasapiRenderLoop(CancellationToken ct)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? renderDevice = null;
        IAudioClient? audioClient = null;
        IAudioRenderClient? renderClient = null;
        IntPtr mixFormatPtr = IntPtr.Zero;

        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out renderDevice) != 0 || renderDevice == null)
            {
                DiagnosticLogger.Instance.LogInfo("[AmbientSoundscape] No active render endpoint; skipping playback safely.");
                return;
            }

            Guid audioClientIid = typeof(IAudioClient).GUID;
            if (renderDevice.Activate(ref audioClientIid, CLSCTX_ALL, IntPtr.Zero, out object clientObj) != 0 || clientObj is not IAudioClient client)
                return;
            audioClient = client;

            if (audioClient.GetMixFormat(out mixFormatPtr) != 0 || mixFormatPtr == IntPtr.Zero)
                return;

            var fmt = Marshal.PtrToStructure<WAVEFORMATEX>(mixFormatPtr);
            if (!IsIeeeFloatFormat(mixFormatPtr, fmt))
            {
                DiagnosticLogger.Instance.LogInfo("[AmbientSoundscape] Non-float WASAPI mix format; skipping playback safely.");
                return;
            }

            const long hnsBufferDuration = 1_000_000; // 100ms shared-mode smooth buffer (very low CPU)
            if (audioClient.Initialize(AUDCLNT_SHAREMODE_SHARED, 0, hnsBufferDuration, 0, mixFormatPtr, IntPtr.Zero) != 0)
                return;

            if (audioClient.GetBufferSize(out uint bufferFrames) != 0 || bufferFrames == 0)
                return;

            Guid renderClientIid = typeof(IAudioRenderClient).GUID;
            if (audioClient.GetService(ref renderClientIid, out object renderObj) != 0 || renderObj is not IAudioRenderClient rClient)
                return;
            renderClient = rClient;

            int channels = Math.Max(1, (int)fmt.nChannels);
            int sampleRate = Math.Clamp((int)fmt.nSamplesPerSec, 8000, 384000);
            var dspState = new DspState();
            float[] scratch = new float[bufferFrames * channels];

            if (audioClient.Start() != 0)
                return;

            while (!ct.IsCancellationRequested)
            {
                if (audioClient.GetCurrentPadding(out uint paddingFrames) != 0)
                    break;

                uint framesAvailable = bufferFrames > paddingFrames ? bufferFrames - paddingFrames : 0;
                if (framesAvailable == 0)
                {
                    Thread.Sleep(20);
                    continue;
                }

                if (renderClient.GetBuffer(framesAvailable, out IntPtr dataPtr) != 0)
                    break;

                try
                {
                    int needed = (int)framesAvailable * channels;
                    if (needed > scratch.Length) scratch = new float[needed];

                    double master;
                    double rain, brown, pink, wind, cafe, gamma;
                    bool oscillate;
                    lock (_stateLock)
                    {
                        master = _masterVolume;
                        rain = _channelVolumes[(int)SoundscapeChannel.Rain];
                        brown = _channelVolumes[(int)SoundscapeChannel.Brown];
                        pink = _channelVolumes[(int)SoundscapeChannel.Pink];
                        wind = _channelVolumes[(int)SoundscapeChannel.WarmWind];
                        cafe = _channelVolumes[(int)SoundscapeChannel.Cafe];
                        gamma = _channelVolumes[(int)SoundscapeChannel.Gamma40Hz];
                        oscillate = _enableOscillation;
                    }

                    float effectiveMaster = (float)(master * CurrentFadeMultiplier);
                    var span = scratch.AsSpan(0, needed);
                    RenderFrames(
                        span,
                        channels,
                        sampleRate,
                        dspState,
                        (float)rain,
                        (float)brown,
                        (float)pink,
                        (float)wind,
                        (float)cafe,
                        (float)gamma,
                        oscillate,
                        effectiveMaster);

                    Marshal.Copy(scratch, 0, dataPtr, needed);
                }
                finally
                {
                    renderClient.ReleaseBuffer(framesAvailable, 0);
                }

                Thread.Sleep(15);
            }
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogError("[AmbientSoundscape] Render loop terminated", ex);
        }
        finally
        {
            try { audioClient?.Stop(); } catch { }
            if (mixFormatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFormatPtr);
            SafeReleaseCom(renderClient);
            SafeReleaseCom(audioClient);
            SafeReleaseCom(renderDevice);
            SafeReleaseCom(enumerator);

            bool notifyStopped = false;
            lock (_stateLock)
            {
                if (_isPlaying && !ct.IsCancellationRequested)
                {
                    _isPlaying = false;
                    notifyStopped = true;
                }
            }
            if (notifyStopped) RaiseStateChanged();
        }
    }

    /// <summary>Deterministic pure DSP state for the 6-channel ambient soundscape synthesizer.</summary>
    public sealed class DspState
    {
        internal uint RngState = 0x6D2B79F5u;
        internal float BrownL, BrownR;
        internal float RainLpL, RainLpR, RainHpPrevInL, RainHpPrevOutL, RainHpPrevInR, RainHpPrevOutR;
        internal float PinkB0L, PinkB1L, PinkB2L, PinkB3L, PinkB4L, PinkB5L, PinkB6L;
        internal float PinkB0R, PinkB1R, PinkB2R, PinkB3R, PinkB4R, PinkB5R, PinkB6R;
        internal float WindLp1L, WindLp2L, WindLp1R, WindLp2R;
        internal float CafeLp1, CafeLp2, CafeEnv;
        internal double LfoPhase;
        internal double WindPhase;
        internal double CafePhase;
        internal double GammaCarrierPhase;
        internal double GammaModPhase;

        internal float NextWhite()
        {
            // Fast xorshift32 PRNG in [-1, 1]
            uint x = RngState;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            RngState = x;
            return (x / (float)uint.MaxValue) * 2f - 1f;
        }
    }

    /// <summary>
    /// Renders interleaved IEEE float frames for all 6 mixable soundscape channels.
    /// Pure &amp; hardware-independent so unit tests can verify DSP stability and bounds directly.
    /// </summary>
    public static void RenderFrames(
        Span<float> interleaved,
        int channels,
        int sampleRate,
        DspState state,
        float rainVol,
        float brownVol,
        float pinkVol,
        float windVol,
        float cafeVol,
        float gammaVol,
        bool enableOscillation,
        float masterGain)
    {
        if (interleaved.IsEmpty || channels <= 0 || sampleRate <= 0) return;

        float effMaster = float.IsNaN(masterGain) || float.IsInfinity(masterGain) ? 0f : Math.Clamp(masterGain, 0f, 1f);
        bool anyActive = effMaster > 0.0001f &&
                         (rainVol > 0.0001f || brownVol > 0.0001f || pinkVol > 0.0001f ||
                          windVol > 0.0001f || cafeVol > 0.0001f || gammaVol > 0.0001f);

        if (!anyActive)
        {
            interleaved.Clear();
            return;
        }

        int frames = interleaved.Length / channels;
        double invSr = 1.0 / sampleRate;
        double twoPi = 2.0 * Math.PI;
        double lfoInc = twoPi * 0.095 * invSr;
        double windInc = twoPi * 0.07 * invSr;
        double cafeInc = twoPi * 0.45 * invSr;
        double gammaCarrierInc = twoPi * 200.0 * invSr;
        double gammaModInc = twoPi * 40.0 * invSr;

        for (int f = 0; f < frames; f++)
        {
            float left = 0f;
            float right = 0f;

            float wL = state.NextWhite();
            float wR = state.NextWhite();

            // 1. Rain (band-shaped noise with gentle droplet impulses)
            if (rainVol > 0.0001f)
            {
                float dropL = state.NextWhite() > 0.9965f ? state.NextWhite() * 0.9f : 0f;
                float dropR = state.NextWhite() > 0.9965f ? state.NextWhite() * 0.9f : 0f;

                state.RainLpL += 0.22f * ((wL * 0.45f + dropL) - state.RainLpL);
                state.RainLpR += 0.22f * ((wR * 0.45f + dropR) - state.RainLpR);

                float hpL = 0.96f * (state.RainHpPrevOutL + state.RainLpL - state.RainHpPrevInL);
                state.RainHpPrevInL = state.RainLpL;
                state.RainHpPrevOutL = hpL;

                float hpR = 0.96f * (state.RainHpPrevOutR + state.RainLpR - state.RainHpPrevInR);
                state.RainHpPrevInR = state.RainLpR;
                state.RainHpPrevOutR = hpR;

                left += hpL * rainVol * 0.70f;
                right += hpR * rainVol * 0.70f;
            }

            // 2. Brown Noise (warm leaky integrator)
            if (brownVol > 0.0001f)
            {
                state.BrownL = (state.BrownL + 0.02f * wL) * 0.995f;
                state.BrownR = (state.BrownR + 0.02f * wR) * 0.995f;
                left += state.BrownL * brownVol * 1.4f;
                right += state.BrownR * brownVol * 1.4f;
            }

            // 3. Pink Noise (Paul Kellet approximation)
            if (pinkVol > 0.0001f)
            {
                state.PinkB0L = 0.99886f * state.PinkB0L + wL * 0.0555179f;
                state.PinkB1L = 0.99332f * state.PinkB1L + wL * 0.0750759f;
                state.PinkB2L = 0.96900f * state.PinkB2L + wL * 0.1538520f;
                state.PinkB3L = 0.86650f * state.PinkB3L + wL * 0.3104856f;
                state.PinkB4L = 0.55000f * state.PinkB4L + wL * 0.5329522f;
                state.PinkB5L = -0.7616f * state.PinkB5L - wL * 0.0168980f;
                float pL = (state.PinkB0L + state.PinkB1L + state.PinkB2L + state.PinkB3L + state.PinkB4L + state.PinkB5L + state.PinkB6L + wL * 0.5362f) * 0.085f;
                state.PinkB6L = wL * 0.115926f;

                state.PinkB0R = 0.99886f * state.PinkB0R + wR * 0.0555179f;
                state.PinkB1R = 0.99332f * state.PinkB1R + wR * 0.0750759f;
                state.PinkB2R = 0.96900f * state.PinkB2R + wR * 0.1538520f;
                state.PinkB3R = 0.86650f * state.PinkB3R + wR * 0.3104856f;
                state.PinkB4R = 0.55000f * state.PinkB4R + wR * 0.5329522f;
                state.PinkB5R = -0.7616f * state.PinkB5R - wR * 0.0168980f;
                float pR = (state.PinkB0R + state.PinkB1R + state.PinkB2R + state.PinkB3R + state.PinkB4R + state.PinkB5R + state.PinkB6R + wR * 0.5362f) * 0.085f;
                state.PinkB6R = wR * 0.115926f;

                left += pL * pinkVol;
                right += pR * pinkVol;
            }

            // 4. Warm Wind (dual swept low-pass noise)
            if (windVol > 0.0001f)
            {
                state.WindPhase = WrapPhase(state.WindPhase + windInc, twoPi);
                float sweep = 0.012f + 0.028f * (0.5f + 0.5f * (float)Math.Sin(state.WindPhase));
                state.WindLp1L += sweep * (wL - state.WindLp1L);
                state.WindLp2L += sweep * (state.WindLp1L - state.WindLp2L);
                state.WindLp1R += sweep * (wR - state.WindLp1R);
                state.WindLp2R += sweep * (state.WindLp1R - state.WindLp2R);
                left += state.WindLp2L * windVol * 1.15f;
                right += state.WindLp2R * windVol * 1.15f;
            }

            // 5. Cafe Murmur (warm low-mid filtered noise with syllabic envelope)
            if (cafeVol > 0.0001f)
            {
                state.CafePhase = WrapPhase(state.CafePhase + cafeInc, twoPi);
                float envTarget = 0.45f + 0.35f * (float)Math.Sin(state.CafePhase) * (float)Math.Sin(state.CafePhase * 2.3 + 0.7);
                state.CafeEnv += 0.001f * (envTarget - state.CafeEnv);
                float mono = 0.5f * (wL + wR);
                state.CafeLp1 += 0.09f * (mono - state.CafeLp1);
                state.CafeLp2 += 0.05f * (state.CafeLp1 - state.CafeLp2);
                float murmur = (state.CafeLp1 - state.CafeLp2 * 0.4f) * state.CafeEnv * 0.9f;
                left += murmur * cafeVol;
                right += murmur * cafeVol;
            }

            // 6. 40Hz Gamma Focus (subtle 200Hz carrier amplitude-modulated at 40Hz)
            if (gammaVol > 0.0001f)
            {
                state.GammaCarrierPhase = WrapPhase(state.GammaCarrierPhase + gammaCarrierInc, twoPi);
                state.GammaModPhase = WrapPhase(state.GammaModPhase + gammaModInc, twoPi);
                float mod = 0.5f + 0.5f * (float)Math.Sin(state.GammaModPhase);
                float carrier = (float)Math.Sin(state.GammaCarrierPhase);
                float tone = carrier * mod * 0.22f * gammaVol;
                left += tone;
                right += tone;
            }

            // Subtle stereo breathing LFO oscillation (Pro)
            if (enableOscillation)
            {
                state.LfoPhase = WrapPhase(state.LfoPhase + lfoInc, twoPi);
                float lfo = (float)Math.Sin(state.LfoPhase);
                left *= 0.88f + 0.12f * lfo;
                right *= 0.88f - 0.12f * lfo;
            }

            left = Math.Clamp(left * effMaster, -0.95f, 0.95f);
            right = Math.Clamp(right * effMaster, -0.95f, 0.95f);

            int baseIdx = f * channels;
            if (channels == 1)
            {
                interleaved[baseIdx] = 0.5f * (left + right);
            }
            else
            {
                interleaved[baseIdx] = left;
                interleaved[baseIdx + 1] = right;
                for (int c = 2; c < channels; c++)
                {
                    interleaved[baseIdx + c] = 0f;
                }
            }
        }
    }

    private void PersistSoundscapeToSettings()
    {
        if (_settingsManager == null) return;
        try
        {
            var s = _settingsManager.CurrentSettings.Soundscape;
            if (s == null) return;
            lock (_stateLock)
            {
                s.Enabled = _enabled;
                s.MasterVolume = _masterVolume;
                s.RainVolume = _channelVolumes[(int)SoundscapeChannel.Rain];
                s.BrownVolume = _channelVolumes[(int)SoundscapeChannel.Brown];
                s.PinkVolume = _channelVolumes[(int)SoundscapeChannel.Pink];
                s.WarmWindVolume = _channelVolumes[(int)SoundscapeChannel.WarmWind];
                s.CafeVolume = _channelVolumes[(int)SoundscapeChannel.Cafe];
                s.Gamma40HzVolume = _channelVolumes[(int)SoundscapeChannel.Gamma40Hz];
                s.EnableOscillation = _enableOscillation;
                s.PauseDuringCalls = _pauseDuringCalls;
            }
            _ = _settingsManager.SaveSettingsAsync(_settingsManager.CurrentSettings);
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Instance.LogSwallowed(ex);
        }
    }

    private void RaiseStateChanged()
    {
        try { StateChanged?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
    }

    private void RaiseTimerTick()
    {
        try { TimerTick?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
    }

    private void RaiseTimerFinished()
    {
        try { TimerFinished?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
    }

    private static double Clamp01(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) ? 0.0 : Math.Clamp(value, 0.0, 1.0);

    private static double WrapPhase(double phase, double twoPi) =>
        phase >= twoPi ? phase - twoPi : phase;

    private static bool IsIeeeFloatFormat(IntPtr fmtPtr, WAVEFORMATEX fmt)
    {
        if (fmt.wFormatTag == WAVE_FORMAT_IEEE_FLOAT && fmt.wBitsPerSample == 32) return true;
        if (fmt.wFormatTag == WAVE_FORMAT_EXTENSIBLE && fmt.wBitsPerSample == 32 && fmt.cbSize >= 22)
        {
            var ext = Marshal.PtrToStructure<WAVEFORMATEXTENSIBLE>(fmtPtr);
            return ext.SubFormat == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
        }
        return false;
    }

    private static void SafeReleaseCom(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj))
        {
            try { Marshal.ReleaseComObject(obj); } catch { }
        }
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
            _enabled = false;
            _isPlaying = false;
            _isTimerRunning = false;
            _timerEndUtc = null;
            _sleepTimer?.Dispose();
            _sleepTimer = null;
            StopRenderThreadLocked();
        }
        GC.SuppressFinalize(this);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WAVEFORMATEXTENSIBLE
    {
        public WAVEFORMATEX Format;
        public ushort wValidBitsPerSample;
        public uint dwChannelMask;
        public Guid SubFormat;
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int ShareMode, uint StreamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr AudioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
        [PreserveSig] int GetStreamLatency(out long phnsLatency);
        [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
        [PreserveSig] int IsFormatSupported(int ShareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
        [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport]
    [Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint NumFramesRequested, out IntPtr ppData);
        [PreserveSig] int ReleaseBuffer(uint NumFramesWritten, uint dwFlags);
    }
}
