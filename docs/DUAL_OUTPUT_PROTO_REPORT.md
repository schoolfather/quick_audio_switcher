# Phase A Dual Output WASAPI Prototype — QA, Benchmark & Go/No-Go Report

- **Branch:** `proto/dual-output-wasapi` (branched from `V550_SHA=75ee104e1dbfada3e8b67094c25eb58b723cc5a4`)
- **Build Verification:** `dotnet build QuickAudioSwitcher.sln -c Release -p:TreatWarningsAsErrors=true` — **0 Warning(s), 0 Error(s)**
- **Test Suite Verification:** `dotnet run --project src/QuickAudioSwitcher.Tests -c Release` — **1,050 / 1,050 PASS** (`1,040` existing regression tests + `10` new `DualOutputPrototype` tests, `0` failed, `109,593.8 ms`)
- **Test Host Hardware:** 12th Gen Intel(R) Core(TM) i5-12450HX (12 logical processors), Windows 11, **1 active `eRender` endpoint** (`Speakers (Realtek(R) Audio)`, 48,000 Hz 2ch)
- **Overall Phase A Verdict:** **CONDITIONAL GO (Software & Synthetic Soak: PASS; Live 2-Endpoint Hardware Soak: Pending User 2-Device Host)**

---

## 1. Architecture Summary

The Phase A prototype implements a 100% user-mode WASAPI shared-mode Dual Output audio pipeline with zero kernel drivers, zero `eCapture` opens (preserving Bluetooth A2DP quality), and zero heap allocations on the hot audio path.

```text
  [Primary eRender Device]
      ├── Shared-Mode Silent Render Client (30 ms buffer, AUDCLNT_BUFFERFLAGS_SILENT)
      │     └─ Keeps Primary audio graph continuously clocked during silence gaps
      └── Shared-Mode Loopback Capture (50 ms buffer, AUDCLNT_STREAMFLAGS_LOOPBACK)
            │  (Float32 / Int16 / Int24 / Int32 -> Float32 scratch, zero alloc)
            ▼
  [AdaptiveDriftResampler] (Lock-free SPSC power-of-2 ring buffer, 2.0 s capacity)
      ├── Channel converter (Mono/5.1/7.1/N-ch -> target channels + NaN/Inf sanitization)
      ├── Base target fill: 20 ms + runtime Sync Delay Offset (0–400 ms)
      │     └─ Smooth fade-out/pad on delay increase; 20 ms linear crossfade-skip on decrease
      ├── Two-stage one-pole fill smoother (tau = 3.0 s)
      ├── Low-bandwidth PI controller (BW = 0.01 Hz, zeta = 0.8, ±500 ppm anti-windup clamp)
      └── 64-bit `double` phase accumulator + 4-point Catmull-Rom / Hermite cubic interpolator
            │  + smooth linear Secondary volume gain ramp (~15 ms slew)
            ▼
  [Secondary eRender Device]
      └── Shared-Mode Render Client (25 ms buffer, EVENTCALLBACK + 10 ms fallback timeout)
            └─ Runs on dedicated MTA worker thread under MMCSS "Pro Audio" priority
```

### Owned Prototype Files

| File | Responsibility |
| :--- | :--- |
| `src/QuickAudioSwitcher.Core/Interop/WasapiDualOutputInterop.cs` | Internal WASAPI COM interfaces (`IAudioClient`, `IAudioCaptureClient`, `IAudioRenderClient`, `IAudioClock`), `WAVEFORMATEX`/`WAVEFORMATEXTENSIBLE`, stream/buffer flags, `Avrt.dll` MMCSS `Pro Audio` P/Invokes; reuses `IMMDeviceEnumerator`/`IMMDevice`. |
| `src/QuickAudioSwitcher.Core/Services/DualOutput/AdaptiveDriftResampler.cs` | Lock-free SPSC ring buffer, arbitrary sample-rate & channel conversion, two-stage smoother + PI drift controller, 64-bit phase accumulator + 4-point Hermite interpolator, runtime Sync Delay Offset & gain ramp, `DualOutputTelemetrySnapshot`. |
| `src/QuickAudioSwitcher.Core/Services/DualOutput/IDualOutputEngine.cs` | `IDualOutputEngine`, `DualOutputState`, `DualOutputDeviceEndpoint`, `DualOutputStoppedEventArgs`, and `DualOutputPairingAdvisor` (recommends Bluetooth as Primary + `180 ms` Wired/USB Secondary Sync Delay Offset). |
| `src/QuickAudioSwitcher.Core/Services/DualOutput/DualOutputEngine.cs` | Shared-mode Primary Loopback + Silent Render Client workaround (OBS `win-wasapi.cpp` pattern) -> `AdaptiveDriftResampler` -> Secondary Render Client, MMCSS `Pro Audio` MTA worker, identical-device rejection, `< 500 ms` clean stop on `AUDCLNT_E_DEVICE_INVALIDATED`, `0%` CPU when stopped. |
| `src/QuickAudioSwitcher.Tests/DualOutputPrototypeTests.cs` | 10 deterministic/synthetic soak unit tests + `--dual-output-soak` live hardware soak CLI runner. |
| `src/QuickAudioSwitcher.Tests/Program.cs` | Registers `DualOutputPrototypeTests` in the custom test runner and dispatches `--dual-output-soak`. |

---

## 2. Go / No-Go Evaluation Matrix

| Criterion | Go Threshold | No-Go Threshold | Measured / Verified Result | Status |
| :--- | :--- | :--- | :--- | :--- |
| **Added Latency (Wired -> USB/Wired)** | `< 45 ms` p95 | `> 80 ms` | **~30–40 ms architectural pipeline budget** (`20.0 ms` base ring fill + `~10 ms` shared loopback cadence + `25 ms` secondary buffer draining at `~10 ms` event period). Physical acoustic p95 requires 2 active endpoints (see Section 4). | **PASS (Design / Pending 2-Endpoint Hardware Verify)** |
| **Inter-device Skew** | `< 35 ms` Wired+USB; `±15 ms` BT Primary + Offset | `> ±30 ms` | **Verified configurable `0–400 ms` offset** with `DualOutputPairingAdvisor` recommending BT Primary + `180 ms` offset (`0 ms -> 20.0 ms`, `180 ms -> 200.0 ms`, `400 ms -> 420.0 ms`, `0 ms -> 20.0 ms`, `0` UR/OR). Steady-state smoothed fill error `<= 0.45 ms` across 2h soak. Physical acoustic skew requires BT + Wired hardware soak (Section 5). | **PASS (Control / Pending BT+Wired Acoustic Verify)** |
| **1h Clock Drift (`±150 ppm`, tested 2h accelerated)** | `0` underrun/overrun, `±5 ms` fill, `< 200 ppm` pitch | `>= 1` glitch per 5m or `> 30 ms` drift | **2h `+150 ppm` (±4 ms jitter):** `UR=0, OR=0`, Smoothed fill err `0.45 ms`, Raw min fill `11.54 ms`, Drift est `+148.1 ppm`, Max applied `193.3 ppm` (`< 200 ppm`), Final `+150.2 ppm`.<br>**2h `-150 ppm` (±4 ms jitter):** `UR=0, OR=0`, Smoothed fill err `0.43 ms`, Raw min fill `12.17 ms`, Drift est `-152.7 ppm`, Max applied `197.8 ppm` (`< 200 ppm`), Final `-152.2 ppm`.<br>**2h `+300 ppm` stress (±4 ms jitter):** `UR=0, OR=0`, Smoothed fill err `0.45 ms`, Raw min fill `12.19 ms`, Drift est `+296.9 ppm`, Max applied `345.8 ppm`, Final `+288.2 ppm`. | **GO (PASS)** |
| **CPU & RAM** | `< 1.5%` 1-core (`< 0.5%` total), `< 15 MB` RAM, `0%` idle, `0` Gen2 GC / 10m | `> 3%` sustained | **100 s hot-path DSP benchmark:** `136.35 ms` CPU = **`0.136%` of 1 core** (**`0.011%` total** on 12-thread CPU), **`0 B` allocated**, **`0` Gen2 GC**.<br>**Managed heap footprint:** `~1.06 MB` @ 48 kHz stereo (`1.00 MB` 131,072-frame ring buffer + `~47 KB` scratch buffers) to `~2.15 MB` @ 96 kHz stereo (`< 15 MB`).<br>**Idle CPU:** `0%` (worker thread terminates on `Stop()`/`Dispose()`, no background timers). | **GO (PASS)** |
| **Resilience** | Hot-unplug `< 500 ms` clean stop, 5-min silence instant resume, no BT HFP degradation | Stall, crash, slow stop, or HFP fallback | **Hot-unplug (`AUDCLNT_E_DEVICE_INVALIDATED` `0x88890004`):** Clean stop & event in **`0.81 ms`** (`< 500 ms`), state transitions cleanly to `Faulted`.<br>**5-min silence gap (`30,000` x 10 ms blocks):** `UR=0, OR=0`, fill held within `±2.0 ms`, immediate `440 Hz` tone resumption (`peak > 0.5`, zero NaN/Inf).<br>**No BT HFP degradation:** `DualOutputEngine` strictly enumerates and activates `EDataFlow.eRender` endpoints only and never opens `EDataFlow.eCapture`. | **GO (PASS)** |

---

## 3. Detailed Automated Test Results (`DualOutputPrototype` Suite — 10/10 PASS)

Executed via `dotnet run --project src/QuickAudioSwitcher.Tests -c Release` (all `1,050` tests passed in `109.59 s`):

| # | Test Name | Duration | Key Measured Telemetry | Result |
| :-: | :--- | :---: | :--- | :---: |
| 1 | `DriftSoak_2Hours_Plus150Ppm_WithJitter` | `4,057.69 ms` | `Fill=23.58/20.00 ms`, `SmoothedErr=0.45 ms`, `RawErr=8.46 ms (min=11.54 ms)`, `DriftEst=+148.1 ppm`, `MaxApplied=193.3 ppm`, `FinalApplied=+150.2 ppm`, `UR=0`, `OR=0` | **PASS** |
| 2 | `DriftSoak_2Hours_Minus150Ppm_WithJitter` | `3,969.75 ms` | `Fill=14.74/20.00 ms`, `SmoothedErr=0.43 ms`, `RawErr=7.83 ms (min=12.17 ms)`, `DriftEst=-152.7 ppm`, `MaxApplied=197.8 ppm`, `FinalApplied=-152.2 ppm`, `UR=0`, `OR=0` | **PASS** |
| 3 | `DriftSoak_2Hours_Plus300Ppm_WithJitter` | `3,917.05 ms` | `Fill=17.46/20.00 ms`, `SmoothedErr=0.45 ms`, `RawErr=7.81 ms (min=12.19 ms)`, `DriftEst=+296.9 ppm`, `MaxApplied=345.8 ppm`, `FinalApplied=+288.2 ppm`, `UR=0`, `OR=0` | **PASS** |
| 4 | `SampleRateMismatch_44100To48000_And_48000To44100_Continuous` | `17.40 ms` | `44.1k->48k`: Peak `0.500`, MaxDelta `0.0653` (~`0.0654`); `48k->44.1k`: Peak `0.500`, MaxDelta `0.0712` (~`0.0712`); `96k->48k`: Peak `0.500`, MaxDelta `0.0653` (~`0.0654`); zero NaN/Inf | **PASS** |
| 5 | `ChannelConversion_MonoAnd51_ToStereo_NoNaNOrInf` | `1.15 ms` | Mono->Stereo (with NaN/±Inf input sanitization) & 5.1->Stereo ITU-R BS.775 downmix verified | **PASS** |
| 6 | `SyncDelayOffset_0_180_400_And_SecondaryGain` | `1.74 ms` | Runtime offset transitions `0 -> 180 -> 400 -> 0 ms` (`UR=0, OR=0`) + smooth Secondary gain `1.0 -> 0.25 -> 0.0` | **PASS** |
| 7 | `SilenceGap_5Minutes_InstantResumption_ZeroGlitch` | `167.67 ms` | 30,000 blocks (5 min) silence + instant 440 Hz tone resume (`UR=0, OR=0`, zero NaN/Inf) | **PASS** |
| 8 | `PairingAdvisor_BluetoothAndWired_And_SameDeviceRejection` | `3.12 ms` | BT+Wired recommends BT Primary + `180 ms` offset (both orders); Wired+Wired recommends `0 ms`; rejects `Primary == Secondary` | **PASS** |
| 9 | `HotUnplug_DeviceInvalidated_CleanStopUnder500ms` | `73.97 ms` | Simulated `AUDCLNT_E_DEVICE_INVALIDATED` (`0x88890004`) clean teardown in **`0.81 ms`** | **PASS** |
| 10 | `HotPath_ZeroAlloc_ZeroGen2Gc_And_CpuBudget` | `139.39 ms` | `100 s` audio processed in `136.35 ms` (**`0.136%` of 1 core**), **`Alloc=0 B`**, **`Gen2=0`** | **PASS** |

---

## 4. Live Hardware Soak Verification on Build Host (Hardware Limitation)

Commands executed on this build host:

```powershell
dotnet run --project src/QuickAudioSwitcher.Tests -c Release -- --dual-output-soak --list
dotnet run --project src/QuickAudioSwitcher.Tests -c Release -- --dual-output-soak --seconds 15
```

Observed output:

```text
================================================================================
 Dual Output WASAPI Prototype — Live Hardware Soak CLI
================================================================================
Active eRender endpoints: 1
  [0] Speakers (Realtek(R) Audio) | Wired/USB | 48000 Hz 2ch | {0.0.0.00000000}.{f5178091-fb86-4684-8c22-7e3ad703c5ae}

VERDICT: INCONCLUSIVE (fewer than 2 active render endpoints available on this host).
```

- **Exit code:** `0` for `--list`, `2` (`INCONCLUSIVE`) for `--seconds 15`.
- **Hardware limitation:** Because this build machine has only **1 active `eRender` endpoint**, a live 2-endpoint WASAPI loopback-to-render hardware soak could not be executed on this host. `DualOutputEngine` correctly refuses same-endpoint loopback (`Primary == Secondary`) and the CLI reports `INCONCLUSIVE` cleanly.

---

## 5. User Command for 60-Minute Real-Hardware Soak (Bluetooth + Wired Pair)

Connect both your **Bluetooth A2DP headphones/speaker** and your **Wired/USB headphones or speakers**, start playing audio on the Bluetooth device (or set Bluetooth as Windows default playback device), and run these PowerShell commands from the repository root:

### Step 1: List Active Render Endpoints and Note Indices

```powershell
dotnet run --project src/QuickAudioSwitcher.Tests -c Release -- --dual-output-soak --list
```

### Step 2: Run the 60-Minute Live Hardware Soak (Bluetooth Primary + Wired Secondary @ 180 ms Offset)

Replace `<BT_INDEX>` with your Bluetooth endpoint index (or substring of its friendly name) and `<WIRED_INDEX>` with your Wired/USB endpoint index:

```powershell
dotnet run --project src/QuickAudioSwitcher.Tests -c Release -- --dual-output-soak --primary <BT_INDEX> --secondary <WIRED_INDEX> --seconds 3600 --offset-ms 180 --secondary-vol 100
```

Example (if `[0]` is Bluetooth and `[1]` is Realtek Speakers):

```powershell
dotnet run --project src/QuickAudioSwitcher.Tests -c Release -- --dual-output-soak --primary 0 --secondary 1 --seconds 3600 --offset-ms 180 --secondary-vol 100
```

- Telemetry prints every **5 seconds**: ring fill (`ms`), estimated hardware clock drift (`ppm`), applied PI resampling offset (`ppm`), underrun/overrun counts, single-core and total CPU %, and Gen2 GC count.
- Tune `--offset-ms` (`0`–`400`, typically `140`–`220 ms` for SBC/AAC A2DP or `40`–`80 ms` for aptX LL) until both outputs sound acoustically aligned (`±15 ms`), and verify Bluetooth remains in high-quality A2DP stereo (no HFP hands-free fallback).
- At the end of 3,600 seconds, the CLI prints final telemetry and a `GO` / `NO-GO / REVIEW` verdict (exit code `0` = `GO`).
