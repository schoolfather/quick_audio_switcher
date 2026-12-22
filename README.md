<div align="center">

<img src="src/QuickAudioSwitcher/Assets/Square150x150Logo.png" alt="SoundBar logo" width="104" />

# SoundBar

*(formerly Quick Audio Switcher)*

**macOS 26 Tahoe Liquid Glass Audio Control Center & Focus Studio for Windows 10/11.**

Switch playback and recording devices, mix per-app volume with 1-click Soft Focus, blend ambient soundscapes, and protect your hearing — built natively on .NET 8 with zero kernel drivers.

[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20(x64)-0078D4)](#requirements)
[![.NET](https://img.shields.io/badge/.NET-8.0-512BD4)](https://dotnet.microsoft.com/)
[![Languages](https://img.shields.io/badge/languages-EN%20%7C%20VI%20%7C%20DE%20%7C%20PT--BR-0A84FF)](#localization)
[![Version](https://img.shields.io/badge/version-v5.4.1-27C93F)](https://github.com/hoangmanhtruong-dev/quick_audio_switcher/releases/tag/v5.4.1)
[![License](https://img.shields.io/badge/license-Proprietary-lightgrey)](LICENSE)

[**Get it from Microsoft Store**](https://apps.microsoft.com/detail/9PC7TTDCCN2V) · [Releases](https://github.com/hoangmanhtruong-dev/quick_audio_switcher/releases) · [Privacy Policy](PRIVACY_POLICY.md)

</div>

---

## About

**SoundBar** puts your speakers, headphones, microphones, per-app mixer, and focus audio tools inside a sleek **Liquid Glass** tray flyout crafted for Windows 10 and Windows 11. It talks directly to the Windows Core Audio APIs (WASAPI) — no virtual audio drivers, no background bloat, and no telemetry.

Developed by **MTD Studio**. The core app is **free**, and **SoundBar Pro** is an optional **one-time purchase** via Microsoft Store (no subscription). A **7-day Pro trial** is included for new installs (and **14 days** for returning Beta users).

---

## Highlights

- **macOS 26 Tahoe Liquid Glass UI** — Acrylic vibrancy backdrop, hairline rim lighting, rounded corners, macOS traffic-light Settings window with Instant Apply, `Ctrl+K` Settings search, and smooth GPU-friendly motion.
- **4-Tab Control Center Flyout** — `Devices` · `Apps` · `Focus` · `Chat-Mix` in a compact, keyboard-first tray popover.
- **Zero Kernel Drivers** — Pure user-mode WASAPI/COM interop with dedicated background threads for low latency and stability.
- **4 Languages** — Full parity across English (`en-US`), Vietnamese (`vi-VN`), German (`de-DE`), and Brazilian Portuguese (`pt-BR`).
- **Guided Onboarding & Tour** — 4-step welcome setup (language + glass material picker) and an interactive 4-step Flyout tour guide.

---

## Features

### Free Core

| Category | Features |
|---|---|
| **Device Switching** | Instant playback & recording switching, swap to previous device, hide unused devices, favorites, Recent Sound Radar (60s), and on-screen switch notifications. |
| **Per-App Volume Mixer** | Smooth per-app sliders, <kbd>Alt</kbd> + mouse wheel volume over any window, **Soft Focus (15%)** with selective restore, pinned apps, Reset All to 100%, and auto Quick Filter (`≥ 5` apps). |
| **Mic & Call Controls** | Global mic mute with on-screen indicator, **Push-to-Talk & Cough Mute** hold key, and tray wheel volume control. |
| **Hearing Safety** | Max Volume Cap (`50%–95%`) to guard against sudden volume spikes. |
| **Focus Ambient Engine** | Built-in zero-MB DSP ambient soundscape generator (Rain, Brown/Pink Noise, Warm Wind, etc.) with Pomodoro / Sleep fade-out timer (`30s` ramp) and automatic call pause. |
| **Backup & Settings** | Export / import settings JSON, Instant Apply macOS-style Settings, UI sound feedback toggle, and `Ctrl+K` quick search. |

### SoundBar Pro *(One-Time Store Add-on)*

| Pillar | Highlights |
|---|---|
| **Multi-Layer Soundscape Studio** | Blend 6 DSP ambient layers simultaneously with Oscillation, 40Hz Gamma binaural focus wave, and Task Headline. |
| **Audio Scenes & 8-Pad Soundboard** | 1-click workflow presets (Deep Work, On Air, FPS Gaming, Meeting) and instant low-latency WAV/MP3 sound pads. |
| **Pro Desk Setup Visuals** | Draggable album-art **Mini Now Playing Pill** and click-through GPU **Edge Visualizer** (auto-suspended in Game Mode, Privacy Mode & Battery Saver). |
| **Priority Fallback & Pro Routing** | Preferred output device priority order, per-app output routing, Virtual **Chat-Mix** balance between game & voice chat, Auto-Ducking, and Call Autopilot. |

> Microsoft Store availability may trail the latest GitHub tag while a submission is in certification.

---

## Installation

Install from **[Microsoft Store](https://apps.microsoft.com/detail/9PC7TTDCCN2V)** (recommended — Microsoft-signed with automatic updates).

Any MSIX attached to [GitHub Releases](https://github.com/hoangmanhtruong-dev/quick_audio_switcher/releases) is the **unsigned** Store package (`QuickAudioSwitcher_<version>_x64.msix`), so Windows will not install it by double-clicking. To test locally from source, build a signed sideload package using [`build/package.ps1`](build/package.ps1) with `-Mode Sideload`.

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

SoundBar ships with full localization parity (**1,164 keys**) across 4 languages:

- **English** (`en-US`) — default
- **Tiếng Việt** (`vi-VN`)
- **Deutsch** (`de-DE`)
- **Português (Brasil)** (`pt-BR`)

---

## What's New in v5.4.1

- **Crisp Liquid Glass Buttons** — Fixed Dark Mode Primary button contrast (`#FFFFFF` on `#0A84FF`) while preserving rounded WPF-UI pill styling.
- **Glyph & Tab Sync Fixes** — Replaced truncated UTF-16 symbols with verified BMP icons across the app and synced Flyout segmented tab text highlighting.
- **Updated Paywall & Onboarding Copy** — Aligned Paywall pillars to the 4 v5.4 Pro suites, cleaned legacy Beta labels from Onboarding, and synced welcome language selection to the active culture.
- **Focus & Apps Tab Polish** — Collapsed creator tools expander by default, localized all 4 Audio Scenes with distinct icons, widened Chat Apps input, and unified the embedded SoundBar brand mark.

---

## Requirements

- Windows 10 version 2004 (build `19041`) or later, or Windows 11
- x64 processor

---

## Building from Source

Requires the [.NET SDK 8.0+](https://dotnet.microsoft.com/download) on Windows (and Windows SDK tools `makepri` / `makeappx` for MSIX packaging). Please review the [license](#license) first.

```powershell
# Run the full release gate (Release build, warnings-as-errors, test suite & smoke test)
.\build\release-gate.ps1

# Or build & run tests directly
dotnet build QuickAudioSwitcher.sln -c Release -p:TreatWarningsAsErrors=true
dotnet run --project src/QuickAudioSwitcher.Tests -c Release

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
├── QuickAudioSwitcher.Core/    # Core Audio WASAPI interop, DSP soundscape, mixer, routing & safety services
├── QuickAudioSwitcher/         # WPF Liquid Glass UI: tray, 4-tab flyout, settings, onboarding, overlays, 4x .resx
└── QuickAudioSwitcher.Tests/   # Automated unit, integration, localization & stress test suite (1,027 tests)
build/                          # Release gate, Store/Sideload MSIX packaging, icon & soak scripts
docs/                           # Release checklists & documentation
```

---

## Privacy

SoundBar collects **zero telemetry, analytics, or advertising data**, and **never records, stores, or uploads audio**.

- **Optional Synced Lyrics (`lrclib.net`)**: When enabled, only track title, artist, and duration are queried. You can turn it off anytime in Settings, and it is automatically suspended whenever Presentation Privacy Mode is active.
- Details: [Privacy Policy](PRIVACY_POLICY.md).

---

## Feedback & Support

Report bugs or request features in [GitHub Issues](https://github.com/hoangmanhtruong-dev/quick_audio_switcher/issues).

---

## License

Copyright © 2026 **MTD Studio**. All rights reserved.

This is **proprietary, source-available** software, not open source. The repository is published for viewing and reference; copying, redistributing, modifying, or selling it requires prior written permission. See [LICENSE](LICENSE).

Third-party libraries — including [WPF-UI](https://github.com/lepoco/wpfui), [Hardcodet NotifyIcon for WPF](https://github.com/hardcodet/wpf-notifyicon), and [CsWin32](https://github.com/microsoft/CsWin32) — remain under their respective licenses.
