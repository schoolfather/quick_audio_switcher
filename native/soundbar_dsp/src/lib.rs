use std::f32::consts::PI;
use std::slice;

use nnnoiseless::DenoiseState;

pub const EQ_BAND_COUNT: usize = 10;
pub const DENOISE_FRAME_SIZE: usize = 480;
const EQ_FREQS_HZ: [f32; EQ_BAND_COUNT] = [
    62.5, 116.0, 214.0, 397.0, 735.0, 1360.0, 2520.0, 4670.0, 8640.0, 16000.0,
];
const EQ_DEFAULT_Q: f32 = 1.4142135;
const LIMITER_CEILING: f32 = 0.96605086; // -0.3 dBFS
const PCM16_SCALE: f32 = 32768.0;
const INV_PCM16_SCALE: f32 = 1.0 / 32768.0;

#[derive(Clone, Copy)]
struct BiquadCoeffs {
    b0: f32,
    b1: f32,
    b2: f32,
    a1: f32,
    a2: f32,
    bypass: bool,
}

impl Default for BiquadCoeffs {
    fn default() -> Self {
        Self {
            b0: 1.0,
            b1: 0.0,
            b2: 0.0,
            a1: 0.0,
            a2: 0.0,
            bypass: true,
        }
    }
}

impl BiquadCoeffs {
    fn peaking(sample_rate: f32, freq_hz: f32, q: f32, gain_db: f32) -> Self {
        let gain_db = gain_db.clamp(-12.0, 12.0);
        if gain_db.abs() < 0.05 || freq_hz <= 0.0 || freq_hz >= sample_rate * 0.49 {
            return Self::default();
        }
        let a = 10.0_f32.powf(gain_db / 40.0);
        let w0 = 2.0 * PI * freq_hz / sample_rate;
        let (sin_w0, cos_w0) = w0.sin_cos();
        let alpha = sin_w0 / (2.0 * q.max(0.25));

        let b0 = 1.0 + alpha * a;
        let b1 = -2.0 * cos_w0;
        let b2 = 1.0 - alpha * a;
        let a0 = 1.0 + alpha / a;
        let a1 = -2.0 * cos_w0;
        let a2 = 1.0 - alpha / a;

        let inv_a0 = 1.0 / a0;
        Self {
            b0: b0 * inv_a0,
            b1: b1 * inv_a0,
            b2: b2 * inv_a0,
            a1: a1 * inv_a0,
            a2: a2 * inv_a0,
            bypass: false,
        }
    }

    fn low_shelf(sample_rate: f32, freq_hz: f32, gain_db: f32) -> Self {
        let gain_db = gain_db.clamp(-12.0, 12.0);
        if gain_db.abs() < 0.05 || freq_hz <= 0.0 || freq_hz >= sample_rate * 0.49 {
            return Self::default();
        }
        let a = 10.0_f32.powf(gain_db / 40.0);
        let w0 = 2.0 * PI * freq_hz / sample_rate;
        let (sin_w0, cos_w0) = w0.sin_cos();
        let sqrt_a_2 = 2.0 * a.sqrt() * (sin_w0 * 0.5_f32.sqrt());

        let b0 = a * ((a + 1.0) - (a - 1.0) * cos_w0 + sqrt_a_2);
        let b1 = 2.0 * a * ((a - 1.0) - (a + 1.0) * cos_w0);
        let b2 = a * ((a + 1.0) - (a - 1.0) * cos_w0 - sqrt_a_2);
        let a0 = (a + 1.0) + (a - 1.0) * cos_w0 + sqrt_a_2;
        let a1 = -2.0 * ((a - 1.0) + (a + 1.0) * cos_w0);
        let a2 = (a + 1.0) + (a - 1.0) * cos_w0 - sqrt_a_2;

        let inv_a0 = 1.0 / a0;
        Self {
            b0: b0 * inv_a0,
            b1: b1 * inv_a0,
            b2: b2 * inv_a0,
            a1: a1 * inv_a0,
            a2: a2 * inv_a0,
            bypass: false,
        }
    }

    fn high_shelf(sample_rate: f32, freq_hz: f32, gain_db: f32) -> Self {
        let gain_db = gain_db.clamp(-12.0, 12.0);
        if gain_db.abs() < 0.05 || freq_hz <= 0.0 || freq_hz >= sample_rate * 0.49 {
            return Self::default();
        }
        let a = 10.0_f32.powf(gain_db / 40.0);
        let w0 = 2.0 * PI * freq_hz / sample_rate;
        let (sin_w0, cos_w0) = w0.sin_cos();
        let sqrt_a_2 = 2.0 * a.sqrt() * (sin_w0 * 0.5_f32.sqrt());

        let b0 = a * ((a + 1.0) + (a - 1.0) * cos_w0 + sqrt_a_2);
        let b1 = -2.0 * a * ((a - 1.0) + (a + 1.0) * cos_w0);
        let b2 = a * ((a + 1.0) + (a - 1.0) * cos_w0 - sqrt_a_2);
        let a0 = (a + 1.0) - (a - 1.0) * cos_w0 + sqrt_a_2;
        let a1 = 2.0 * ((a - 1.0) - (a + 1.0) * cos_w0);
        let a2 = (a + 1.0) - (a - 1.0) * cos_w0 - sqrt_a_2;

        let inv_a0 = 1.0 / a0;
        Self {
            b0: b0 * inv_a0,
            b1: b1 * inv_a0,
            b2: b2 * inv_a0,
            a1: a1 * inv_a0,
            a2: a2 * inv_a0,
            bypass: false,
        }
    }
}

#[derive(Clone, Copy, Default)]
struct BiquadState {
    z1: f32,
    z2: f32,
}

impl BiquadState {
    #[inline]
    fn process(&mut self, c: &BiquadCoeffs, x: f32) -> f32 {
        if c.bypass {
            return x;
        }
        let y = c.b0 * x + self.z1;
        self.z1 = c.b1 * x - c.a1 * y + self.z2;
        self.z2 = c.b2 * x - c.a2 * y;
        y
    }
}

// 10 graphic bands + footstep low-cut + footstep presence + bass peak + clarity shelf
const TOTAL_BIQUADS: usize = EQ_BAND_COUNT + 4;

pub struct SbEqState {
    sample_rate: f32,
    channels: usize,
    coeffs: [BiquadCoeffs; TOTAL_BIQUADS],
    states: Vec<[BiquadState; TOTAL_BIQUADS]>,
    preamp_lin: f32,
    clarity_drive: f32,
    dynamic_boost: f32,
    limiter_env: f32,
    limiter_gain: f32,
}

impl SbEqState {
    fn new(sample_rate: u32, channels: u32) -> Self {
        let sr = (sample_rate.max(8000)) as f32;
        let ch = (channels.clamp(1, 8)) as usize;
        Self {
            sample_rate: sr,
            channels: ch,
            coeffs: [BiquadCoeffs::default(); TOTAL_BIQUADS],
            states: vec![[BiquadState::default(); TOTAL_BIQUADS]; ch],
            preamp_lin: 1.0,
            clarity_drive: 0.0,
            dynamic_boost: 0.0,
            limiter_env: 0.0,
            limiter_gain: 1.0,
        }
    }

    fn update_params(
        &mut self,
        bands_db: &[f32; EQ_BAND_COUNT],
        footstep: f32,
        clarity: f32,
        bass: f32,
        dynamic_boost: f32,
        preamp_db: f32,
    ) {
        let sr = self.sample_rate;
        for i in 0..EQ_BAND_COUNT {
            let db = if bands_db[i].is_finite() { bands_db[i] } else { 0.0 };
            self.coeffs[i] = BiquadCoeffs::peaking(sr, EQ_FREQS_HZ[i], EQ_DEFAULT_Q, db);
        }

        let fs = footstep.clamp(0.0, 1.0);
        let cl = clarity.clamp(0.0, 1.0);
        let bs = bass.clamp(0.0, 1.0);
        let db_boost = dynamic_boost.clamp(0.0, 1.0);
        let pre = if preamp_db.is_finite() { preamp_db.clamp(-12.0, 12.0) } else { 0.0 };

        // Macro stage 10: Footstep low-shelf sub-bass cut (100 Hz)
        self.coeffs[10] = BiquadCoeffs::low_shelf(sr, 100.0, -4.5 * fs);
        // Macro stage 11: Footstep presence boost (2.8 kHz)
        self.coeffs[11] = BiquadCoeffs::peaking(sr, 2800.0, 1.1, 6.5 * fs);
        // Macro stage 12: Bass punch (90 Hz)
        self.coeffs[12] = BiquadCoeffs::peaking(sr, 90.0, 0.9, 6.0 * bs);
        // Macro stage 13: Clarity air shelf (6.5 kHz)
        self.coeffs[13] = BiquadCoeffs::high_shelf(sr, 6500.0, 4.5 * cl);

        self.preamp_lin = 10.0_f32.powf((pre + 6.0 * db_boost) / 20.0);
        self.clarity_drive = cl * 0.25;
        self.dynamic_boost = db_boost;
    }

    fn process_interleaved(&mut self, buf: &mut [f32], frames: usize) {
        let ch = self.channels;
        let expected = frames.saturating_mul(ch);
        if buf.len() < expected || ch == 0 {
            return;
        }

        let all_bypassed = self.coeffs.iter().all(|c| c.bypass)
            && (self.preamp_lin - 1.0).abs() < 0.0005
            && self.clarity_drive < 0.0005
            && self.dynamic_boost < 0.0005;

        let attack_coeff = (-1.0 / (self.sample_rate * 0.001)).exp();
        let release_coeff = (-1.0 / (self.sample_rate * 0.050)).exp();

        for f in 0..frames {
            let base = f * ch;
            let mut frame_peak = 0.0_f32;

            for c in 0..ch {
                let mut s = buf[base + c];
                if !s.is_finite() {
                    s = 0.0;
                }

                if !all_bypassed {
                    s *= self.preamp_lin;
                    let st = &mut self.states[c];
                    for b in 0..TOTAL_BIQUADS {
                        s = st[b].process(&self.coeffs[b], s);
                    }
                    if self.clarity_drive > 0.0005 {
                        // Gentle odd-harmonic exciter blended cleanly
                        let excited = s.tanh();
                        s += (excited - s * 0.65) * self.clarity_drive * 0.35;
                    }
                }

                if !s.is_finite() {
                    s = 0.0;
                }

                let abs_s = s.abs();
                if abs_s > frame_peak {
                    frame_peak = abs_s;
                }
                buf[base + c] = s;
            }

            // Envelope-tracked brickwall safety limiter at -0.3 dBFS
            let coeff = if frame_peak > self.limiter_env { attack_coeff } else { release_coeff };
            self.limiter_env = coeff * self.limiter_env + (1.0 - coeff) * frame_peak;
            let target_gain = if frame_peak > LIMITER_CEILING {
                LIMITER_CEILING / frame_peak
            } else if self.limiter_env > LIMITER_CEILING {
                LIMITER_CEILING / self.limiter_env
            } else {
                1.0
            };

            if target_gain < self.limiter_gain {
                self.limiter_gain = target_gain;
            } else {
                self.limiter_gain = release_coeff * self.limiter_gain + (1.0 - release_coeff) * target_gain;
            }

            for c in 0..ch {
                let limited = (buf[base + c] * self.limiter_gain).clamp(-LIMITER_CEILING, LIMITER_CEILING);
                buf[base + c] = limited;
            }
        }
    }
}

pub struct SbDenoiseState {
    denoiser: Box<DenoiseState<'static>>,
    hp_prev_in: f32,
    hp_prev_out: f32,
    in_buf: [f32; DENOISE_FRAME_SIZE],
    out_buf: [f32; DENOISE_FRAME_SIZE],
}

impl SbDenoiseState {
    fn new() -> Self {
        Self {
            denoiser: DenoiseState::new(),
            hp_prev_in: 0.0,
            hp_prev_out: 0.0,
            in_buf: [0.0; DENOISE_FRAME_SIZE],
            out_buf: [0.0; DENOISE_FRAME_SIZE],
        }
    }

    fn process_frame_48k(&mut self, frame: &mut [f32], gate_threshold: f32) -> (f32, f32) {
        if frame.len() != DENOISE_FRAME_SIZE {
            return (0.0, 0.0);
        }

        // 1st-order ~80 Hz high-pass filter @ 48 kHz to strip DC offset & desk rumble
        const ALPHA: f32 = 0.9896;
        let mut in_sum_sq = 0.0_f64;
        for i in 0..DENOISE_FRAME_SIZE {
            let x = if frame[i].is_finite() { frame[i] } else { 0.0 };
            let y = ALPHA * (self.hp_prev_out + x - self.hp_prev_in);
            self.hp_prev_in = x;
            self.hp_prev_out = y;
            in_sum_sq += (y as f64) * (y as f64);
            // nnnoiseless expects 16-bit PCM float range [-32768.0, 32767.0]
            self.in_buf[i] = (y * PCM16_SCALE).clamp(-PCM16_SCALE, 32767.0);
        }
        let in_rms = (in_sum_sq / DENOISE_FRAME_SIZE as f64).sqrt() as f32;

        let vad_prob = self.denoiser.process_frame(&mut self.out_buf, &self.in_buf);

        let mut out_sum_sq = 0.0_f64;
        for i in 0..DENOISE_FRAME_SIZE {
            let mut s = self.out_buf[i] * INV_PCM16_SCALE;
            if !s.is_finite() {
                s = 0.0;
            }
            s = s.clamp(-0.98, 0.98);
            frame[i] = s;
            out_sum_sq += (s as f64) * (s as f64);
        }
        let out_rms = (out_sum_sq / DENOISE_FRAME_SIZE as f64).sqrt() as f32;

        let clamped_gate = gate_threshold.clamp(0.0, 0.25);
        if clamped_gate > 0.0 && vad_prob < 0.15 && out_rms < clamped_gate {
            for s in frame.iter_mut() {
                *s *= 0.05;
            }
        }

        let atten_db = if in_rms > 1e-6 {
            let ratio = (out_rms / in_rms).clamp(0.001, 1.0);
            (20.0 * ratio.log10()).min(0.0)
        } else {
            0.0
        };

        (atten_db, vad_prob.clamp(0.0, 1.0))
    }
}

#[no_mangle]
pub extern "C" fn sb_eq_create(sample_rate: u32, channels: u32) -> *mut SbEqState {
    Box::into_raw(Box::new(SbEqState::new(sample_rate, channels)))
}

#[no_mangle]
pub extern "C" fn sb_eq_update_params(
    state: *mut SbEqState,
    bands_db: *const f32,
    footstep: f32,
    clarity: f32,
    bass: f32,
    dynamic_boost: f32,
    preamp_db: f32,
) {
    if state.is_null() {
        return;
    }
    let st = unsafe { &mut *state };
    let bands: [f32; EQ_BAND_COUNT] = if bands_db.is_null() {
        [0.0; EQ_BAND_COUNT]
    } else {
        let s = unsafe { slice::from_raw_parts(bands_db, EQ_BAND_COUNT) };
        let mut arr = [0.0; EQ_BAND_COUNT];
        arr.copy_from_slice(s);
        arr
    };
    st.update_params(&bands, footstep, clarity, bass, dynamic_boost, preamp_db);
}

#[no_mangle]
pub extern "C" fn sb_eq_process_interleaved(
    state: *mut SbEqState,
    buffer: *mut f32,
    frames: usize,
) {
    if state.is_null() || buffer.is_null() || frames == 0 {
        return;
    }
    let st = unsafe { &mut *state };
    let len = match frames.checked_mul(st.channels) {
        Some(n) => n,
        None => return,
    };
    let slice = unsafe { slice::from_raw_parts_mut(buffer, len) };
    st.process_interleaved(slice, frames);
}

#[no_mangle]
pub extern "C" fn sb_eq_destroy(state: *mut SbEqState) {
    if !state.is_null() {
        unsafe {
            drop(Box::from_raw(state));
        }
    }
}

#[no_mangle]
pub extern "C" fn sb_denoise_create() -> *mut SbDenoiseState {
    Box::into_raw(Box::new(SbDenoiseState::new()))
}

#[no_mangle]
pub extern "C" fn sb_denoise_process_frame_48k(
    state: *mut SbDenoiseState,
    frame_480: *mut f32,
    gate_threshold: f32,
    vad_prob_out: *mut f32,
) -> f32 {
    if state.is_null() || frame_480.is_null() {
        return 0.0;
    }
    let st = unsafe { &mut *state };
    let frame = unsafe { slice::from_raw_parts_mut(frame_480, DENOISE_FRAME_SIZE) };
    let (atten_db, vad) = st.process_frame_48k(frame, gate_threshold);
    if !vad_prob_out.is_null() {
        unsafe {
            *vad_prob_out = vad;
        }
    }
    atten_db
}

#[no_mangle]
pub extern "C" fn sb_denoise_destroy(state: *mut SbDenoiseState) {
    if !state.is_null() {
        unsafe {
            drop(Box::from_raw(state));
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn rms(data: &[f32]) -> f32 {
        let sum: f64 = data.iter().map(|&x| (x as f64) * (x as f64)).sum();
        (sum / data.len().max(1) as f64).sqrt() as f32
    }

    #[test]
    fn flat_eq_is_transparent() {
        let mut eq = SbEqState::new(48000, 2);
        eq.update_params(&[0.0; 10], 0.0, 0.0, 0.0, 0.0, 0.0);
        let original: Vec<f32> = (0..960)
            .map(|i| 0.25 * (2.0 * PI * 440.0 * (i / 2) as f32 / 48000.0).sin())
            .collect();
        let mut buf = original.clone();
        eq.process_interleaved(&mut buf, 480);
        for (a, b) in original.iter().zip(buf.iter()) {
            assert!((a - b).abs() < 1e-6, "expected bit transparency, got {a} vs {b}");
        }
    }

    #[test]
    fn footstep_boost_lifts_3khz_over_80hz() {
        let frames = 4800;
        let mut low: Vec<f32> = (0..frames)
            .map(|i| 0.2 * (2.0 * PI * 80.0 * i as f32 / 48000.0).sin())
            .collect();
        let mut high: Vec<f32> = (0..frames)
            .map(|i| 0.2 * (2.0 * PI * 2800.0 * i as f32 / 48000.0).sin())
            .collect();
        let low_in = rms(&low[1200..]);
        let high_in = rms(&high[1200..]);

        let mut eq = SbEqState::new(48000, 1);
        eq.update_params(&[0.0; 10], 1.0, 0.0, 0.0, 0.0, 0.0);
        eq.process_interleaved(&mut low, frames);
        eq.process_interleaved(&mut high, frames);

        let low_ratio = rms(&low[1200..]) / low_in;
        let high_ratio = rms(&high[1200..]) / high_in;
        assert!(high_ratio > 1.5, "expected 2.8 kHz boost > 1.5x, got {high_ratio}");
        assert!(low_ratio < 0.9, "expected 80 Hz cut < 0.9x, got {low_ratio}");
    }

    #[test]
    fn brickwall_limiter_clamps_hot_signal_without_nan() {
        let mut eq = SbEqState::new(48000, 2);
        eq.update_params(&[12.0; 10], 1.0, 1.0, 1.0, 1.0, 12.0);
        let mut buf: Vec<f32> = (0..2048)
            .map(|i| 4.0 * (2.0 * PI * 1000.0 * (i / 2) as f32 / 48000.0).sin())
            .collect();
        eq.process_interleaved(&mut buf, 1024);
        for &s in &buf {
            assert!(s.is_finite(), "limiter produced non-finite value");
            assert!(s.abs() <= LIMITER_CEILING + 1e-5, "exceeded -0.3 dBFS ceiling: {s}");
        }
    }

    #[test]
    fn rnnoise_attenuates_stationary_noise() {
        let mut dn = SbDenoiseState::new();
        let mut seed: u32 = 0x1234_5678;
        let mut last_atten = 0.0_f32;
        let mut last_rms_out = 1.0_f32;
        let mut in_rms_ref = 0.0_f32;

        for _ in 0..100 {
            let mut frame = [0.0_f32; DENOISE_FRAME_SIZE];
            for s in frame.iter_mut() {
                seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
                let n = ((seed >> 8) as f32 / 8_388_608.0) - 1.0;
                *s = n * 0.04;
            }
            in_rms_ref = rms(&frame);
            let (atten, _vad) = dn.process_frame_48k(&mut frame, 0.05);
            last_atten = atten;
            last_rms_out = rms(&frame);
        }

        assert!(last_atten < -6.0, "expected >= 6 dB attenuation on white noise, got {last_atten} dB");
        assert!(last_rms_out < in_rms_ref * 0.5, "expected output rms < 50% input rms");
    }
}
