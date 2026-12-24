<div align="center">

<img src="src/QuickAudioSwitcher/Assets/Square150x150Logo.png" alt="SoundBar logo" width="104" />

# SoundBar

*(formerly Quick Audio Switcher)*

**Open-source Windows 10/11 audio switcher, per-app volume mixer with free routing, and 1-click Audio Doctor.**

Switch speakers and mics instantly, control per-app volume with `Alt` + Scroll, route any app to any output for free, and fix common Windows audio bugs automatically — zero kernel drivers, zero telemetry.

[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20(x64)-0078D4)](#requirements)
[![.NET](https://img.shields.io/badge/.NET-8.0-512BD4)](https://dotnet.microsoft.com/)
[![Languages](https://img.shields.io/badge/languages-EN%20%7C%20VI%20%7C%20DE%20%7C%20PT--BR-0A84FF)](#localization)
[![Version](https://img.shields.io/badge/version-v5.6.0-27C93F)](https://github.com/schoolfather/quick_audio_switcher/releases/tag/v5.6.0)
[![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)

[**Get it from Microsoft Store**](https://apps.microsoft.com/detail/9PC7TTDCCN2V?cid=github-readme) · [Portable ZIP](https://github.com/schoolfather/quick_audio_switcher/releases/tag/v5.6.0) · [Guides & Website](https://schoolfather.github.io/quick_audio_switcher/) · [Privacy Policy](PRIVACY_POLICY.md)

</div>

---

## Why SoundBar?

| 1. 1-Click Device Switching | 2. Per-App Volume & Free Routing | 3. Fix Windows Audio Bugs |
|---|---|---|
| Instant playback & recording switching from a compact Liquid Glass tray flyout or hotkey. Pin favorites, hide unused HDMI clutter, swap to previous device, and watch the 60s Recent Sound Radar. | Smooth per-app volume sliders, <kbd>Alt</kbd> + mouse wheel over any window, Soft Focus (15%), Reset All to 100%, and **100% Free Per-App Output Routing** via dropdown or drag-and-drop. | New in **v5.5.0**: built-in **Audio Doctor** scans and auto-fixes muffled Bluetooth Hands-Free audio, PS5/Xbox controller & HDMI hijacks, muted/too-low mics, unsafe headphone volume, and desynced default roles. |

Pure user-mode Windows Core Audio APIs (WASAPI) — **no virtual audio drivers**, **no background bloat**, and **zero telemetry**.

---

## Installation

### Microsoft Store *(Recommended — Automatic Updates)*

Install directly from the **[Microsoft Store](https://apps.microsoft.com/detail/9PC7TTDCCN2V?cid=github-readme)**, or via WinGet:

```powershell
winget install 9PC7TTDCCN2V --source msstore
```

### WinGet *(Portable Package)*

Manifests are included in [`docs/distribution/winget/`](docs/distribution/winget/) (available once merged into `winget-pkgs`):

```powershell
winget install MTDStudio.SoundBar
```

### Portable ZIP *(No Install Needed)*

Download `SoundBar_5.6.0.0_win-x64_portable.zip` (and its `.sha256` checksum) from **[GitHub Releases v5.6.0](https://github.com/schoolfather/quick_audio_switcher/releases/tag/v5.6.0)**, extract anywhere, and run `QuickAudioSwitcher.exe`. All Free features work 100% offline.

### Scoop

A ready-to-use Scoop manifest is maintained at [`docs/distribution/scoop/soundbar.json`](docs/distribution/scoop/soundbar.json):

```powershell
scoop install https://raw.githubusercontent.com/schoolfather/quick_audio_switcher/main/docs/distribution/scoop/soundbar.json
```

> **Note:** Unsigned Store `.msix` files attached to GitHub Releases are not meant for double-click install; use Microsoft Store, WinGet, Scoop, or the **Portable ZIP**. Store releases may trail the latest GitHub tag briefly during Microsoft certification.

---

## What's New in v5.6.0

- **Dual Output (Pro)** — Play audio simultaneously to **any 2 wired, USB, or Bluetooth outputs** using 100% user-mode WASAPI loopback with zero virtual drivers:
  - Adaptive PI + 64-bit Hermite clock-drift resampler (verified **49+ min continuous live BT 44.1 kHz → Wired 48 kHz + sleep/wake survival** with `0` underruns/overruns, `0.01 ms` fill error, and `~1.0%` 1-core CPU).
  - Configurable **Sync Delay Offset (`0–400 ms`)**, independent Secondary volume, and automatic **Bluetooth-as-Primary pairing advisor (`180 ms`)**.
- **Unified Meeting Mode (Pro)** — Replaces fragmented Call Autopilot & Smart Ducking with one unified card:
  - Scans **all** active capture microphones (fixes secondary USB mic blindness and Win11 `26200+` `ConsentStore` gaps) plus multi-PID browser window titles (supports listen-only Google Meet / Teams / Zoom).
  - Filters Discord notification pings (`> 1.2s` speech or mic), ignores OBS/NVIDIA Broadcast/Audacity by default, offers 1-click **"Ignore this call"** OSD toast, and resumes **only** the exact media sessions it paused.
  - Choose one media action (`Pause Music`, `Duck to X%`, or `Mute Media`) plus optional Meeting Profile switch/restore, Auto Mic Lock, and Focus Soundscape pause.

### Also in v5.5.0

- **Audio Doctor (Free)** — 1-click scan & auto-fix right from the Flyout header and **Settings → Sound & Headphones** for 5 notorious Windows audio bugs.
  1. **Bluetooth Hands-Free Muffled Audio** — Switches render back to A2DP stereo, picks a non-BT fallback mic, and enables Bluetooth Stereo Guard.
  2. **Controller / Display Audio Hijack** — Reclaims default output from DualSense/Xbox controllers or NVIDIA/AMD/Intel HDMI audio and enables hijack protection.
  3. **Mic Muted or Too Low** — Unmutes and restores your default microphone to a safe working level.
  4. **Unsafe Headphone Volume** — Clamps high headphone/BT output (> 85%) and turns on Hearing Safety Cap.
  5. **Desynced Default Roles** — Aligns `eCommunications` default playback back to `eMultimedia`.
- **Per-App Output Routing Is Now 100% Free** — Route any app to any playback device directly from the mixer dropdown or drag-and-drop, with zero Pro limits or paywalls.
- **Cleaner Settings** — Consolidated overlapping Hearing Safety / Connect Volume Cap and Bluetooth Stereo Guard / HFP Mitigation toggles into single unified controls in **Sound & Headphones**.
- **Open Source (GPL-3.0)** — Licensed under GNU GPL v3.0 with a dedicated [`TRADEMARKS.md`](TRADEMARKS.md) policy.
- **Portable ZIP Builds** — Self-contained `win-x64` Portable packaging added via `build/package.ps1 -Mode Portable`.

---

## Free Core vs. Optional SoundBar Pro

Every core utility is **free and open source under GPL-3.0** — including device switching, per-app volume, **per-app output routing**, Audio Doctor, Push-to-Talk / Cough Mute, Hearing Safety cap, and single-layer focus ambience.

Official Microsoft Store builds offer an optional **one-time purchase** (**SoundBar Pro**, no subscription, 7-day trial) to fund ongoing development and unlock convenience suites:

| Pro Suite | What It Adds |
|---|---|
| **Meeting Mode & Smart Automation** | Multi-mic call detection (incl. listen-only browser meetings), Pause/Duck/Mute, Auto-Switch Rules & Audio Profiles |
| **Dual Output & Virtual Chat-Mix** | Mirror audio to any 2 wired/Bluetooth devices with Sync Offset (`0–400 ms`) + live Game/Chat balance & device priority fallback |
| **Multi-Layer Focus Soundscapes** | Blend 6 DSP ambient layers with Oscillation, 40Hz Gamma focus wave & Task Headline |
| **Audio Scenes, 8-Pad Soundboard & Desk Visuals** | 1-click workflow scenes, WAV/MP3 sound pads, draggable Mini Now Playing Pill & click-through GPU Edge Visualizer |

---

## Extras Below the Fold

Beyond everyday audio switching and bug fixing, SoundBar packs optional desk-friendly tools:

- **macOS 26 Tahoe Liquid Glass UI** — Acrylic vibrancy, rounded corners, Instant Apply macOS-style Settings, `Ctrl+K` quick search, and a 4-step guided tour.
- **Mic & Call Safety** — Global mic mute with on-screen indicator, Push-to-Talk / Cough Mute hold key, Max Volume Cap (`50%–95%`), and tray wheel volume control.
- **Focus Studio & Ambience** — Zero-MB DSP ambient generator (Rain, Brown/Pink Noise, Warm Wind) with Pomodoro / Sleep fade-out timer (`30s` ramp) and automatic call pause.
- **Synced Lyrics & Desk Visuals** — Optional `lrclib.net` synced lyrics (local cache, auto-disabled in Presentation Privacy Mode), Mini Now Playing Pill, and GPU Edge Visualizer (auto-suspended in Game Mode & Battery Saver).
- **Backup & Integrations** — Settings JSON export/import (tokens & license data stripped), optional token-protected local API (`127.0.0.1`), and Stream Deck plugin support.

---

## Troubleshooting Guides

Step-by-step manual Windows fixes — plus 1-click SoundBar fixes — are published on the static site:

- [Fix Muffled Bluetooth Headset Audio & Mic in Windows 11](https://schoolfather.github.io/quick_audio_switcher/guides/bluetooth-headset-muffled-mic.html)
- [Stop PS5 DualSense / Xbox Controller From Taking Over PC Audio](https://schoolfather.github.io/quick_audio_switcher/guides/ps5-controller-takes-over-pc-audio.html)
- [Adjust Per-App Volume with Alt + Mouse Wheel on Windows](https://schoolfather.github.io/quick_audio_switcher/guides/per-app-volume-scroll-wheel.html)
- [Auto-Mute Laptop Speakers on Public Wi-Fi](https://schoolfather.github.io/quick_audio_switcher/guides/auto-mute-speakers-public-wifi.html)

---

## Default Hotkeys

All shortcuts can be customized or disabled in **Settings → Shortcuts**.

| Action | Default Shortcut |
|---|---|
| Open / toggle SoundBar Flyout | <kbd>Win</kbd> + <kbd>Alt</kbd> + <kbd>V</kbd> |
| Cycle playback devices | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>Q</kbd> |
| Cycle recording devices *(opt-in)* | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>W</kbd> |
| Swap to previous playback device *(opt-in)* | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>D</kbd> |
| Mute / unmute microphone | <kbd>Alt</kbd> + <kbd>M</kbd> |
| Mute focused app | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>M</kbd> |
| Route focused app to next device | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>S</kbd> |
| Soft Focus active app *(configurable)* | Unassigned by default |
| Push-to-Talk / Cough Mute hold key *(configurable)* | Unassigned by default |
| Search inside Settings | <kbd>Ctrl</kbd> + <kbd>K</kbd> |

---

## Localization

Full localization parity across 4 languages:

- **English** (`en-US`) — default
- **Tiếng Việt** (`vi-VN`)
- **Deutsch** (`de-DE`)
- **Português (Brasil)** (`pt-BR`)

---

## Requirements

- Windows 10 version 2004 (build `19041`) or later, or Windows 11
- x64 processor

---

## Building from Source

Requires the [.NET SDK 8.0+](https://dotnet.microsoft.com/download) on Windows (plus Windows SDK tools `makepri` / `makeappx` only for MSIX modes).

```powershell
# Run the full release gate (Release build, warnings-as-errors, automated tests & smoke test)
.\build\release-gate.ps1

# Or build & run tests directly
dotnet build QuickAudioSwitcher.sln -c Release -p:TreatWarningsAsErrors=true
dotnet run --project src/QuickAudioSwitcher.Tests -c Release

# Package Portable ZIP (+ .sha256 checksum)
.\build\package.ps1 -Mode Portable

# Package Store upload bundle (.msix + .appxsym + .msixupload)
.\build\package.ps1 -Mode Store -SizeBudgetMiB 66

# Package a signed local sideload MSIX for testing
.\build\package.ps1 -Mode Sideload -CertThumbprint <your-cert-thumbprint>
```

The single source of truth for the app version is [`Directory.Build.props`](Directory.Build.props). Build outputs are written to `artifacts/`.

---

## Project Structure

```text
src/
├── QuickAudioSwitcher.Core/    # WASAPI interop, Audio Doctor, DSP soundscape, mixer, routing & safety services
├── QuickAudioSwitcher/         # WPF Liquid Glass UI: tray, 4-tab flyout, settings, onboarding, overlays, 4x .resx
└── QuickAudioSwitcher.Tests/   # Automated unit, integration, localization & stress test suite
build/                          # Release gate, Store/Sideload/Portable packaging, icon & soak scripts
docs/                           # Static SEO site, WinGet/Scoop manifests, distribution kit & checklists
```

---

## Privacy

SoundBar collects **zero telemetry, analytics, or advertising data**, and **never records, stores, or uploads audio**.

- **Optional Synced Lyrics (`lrclib.net`)**: When enabled, only track title, artist, and duration are queried. You can turn it off anytime in Settings, and it is automatically suspended whenever Presentation Privacy Mode is active.
- Details: [Privacy Policy](PRIVACY_POLICY.md).

---

## Feedback & Contributing

Bug reports, translations, and pull requests are welcome at [GitHub Issues](https://github.com/schoolfather/quick_audio_switcher/issues).

---

## License & Trademarks

- **Source Code:** Licensed under the **[GNU General Public License v3.0 (GPL-3.0)](LICENSE)**. Copyright © 2026 **MTD Studio**.
- **Trademarks & Brand Assets:** The names **SoundBar** and **MTD Studio** and the official Store icons are protected under [`TRADEMARKS.md`](TRADEMARKS.md). Modified public forks must use their own name, package identity, and icons.
- **Third-Party Libraries:** Including [WPF-UI](https://github.com/lepoco/wpfui), [Hardcodet NotifyIcon for WPF](https://github.com/hardcodet/wpf-notifyicon), and [CsWin32](https://github.com/microsoft/CsWin32), remain under their respective licenses.
