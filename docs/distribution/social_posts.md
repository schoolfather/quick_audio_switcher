# Social & Community Launch Posts — SoundBar v5.6.0

English post templates with **unique Microsoft Store Partner Center campaign IDs (`?cid=`)** so every channel's installs can be tracked cleanly.

## Tracking Link Reference

| Channel | Link |
|---|---|
| `r/Windows11` | `https://apps.microsoft.com/detail/9PC7TTDCCN2V?cid=reddit-windows11` |
| `r/pcgaming` | `https://apps.microsoft.com/detail/9PC7TTDCCN2V?cid=reddit-pcgaming` |
| `r/headsets` | `https://apps.microsoft.com/detail/9PC7TTDCCN2V?cid=reddit-headsets` |
| YouTube Shorts | `https://apps.microsoft.com/detail/9PC7TTDCCN2V?cid=youtube-shorts` |
| TikTok | `https://apps.microsoft.com/detail/9PC7TTDCCN2V?cid=tiktok` |
| GitHub Repo | `https://github.com/schoolfather/quick_audio_switcher` |

> **Before posting:** Confirm the `v5.6.0` Microsoft Store update is live AND the `v5.6.0` GitHub Release (with Portable ZIP + SHA256) is published. Attach a short clip from `artifacts/promo-videos/` (16:9 for Reddit/desktop, 9:16 for Shorts/TikTok).

---

## 1. `r/Windows11`

**Flair:** `Apps` or `Showcase`
**Suggested Video:** `03_alt_scroll_per_app_volume_16x9.mp4`

**Title:**
> I got tired of Windows 11 audio bugs, so I open-sourced SoundBar (GPL-3.0) — 1-click device switcher, free per-app routing, and a 1-click Audio Doctor

**Body:**
```markdown
Hey r/Windows11,

I've been building a native tray audio utility called **SoundBar** (formerly Quick Audio Switcher) and with **v5.6.0** the whole codebase is open-source under **GPL-3.0** with **per-app output routing 100% free**.

It runs purely on Windows Core Audio APIs (WASAPI) — no virtual audio drivers, no telemetry, and no background bloat.

**What v5.6.0 does:**
- **1-click device switching** from a compact tray flyout or hotkey (pin favorites, hide unused HDMI devices, swap to previous device).
- **Per-app volume & free output routing** — sliders, `Alt + Scroll` over any window, Soft Focus (15%), and dropdown/drag-and-drop routing to any speaker or headset.
- **Audio Doctor (1-click fixes)** — scans and auto-fixes the 5 most annoying Windows audio quirks:
  1. Bluetooth Hands-Free making your headset sound underwater
  2. PS5/Xbox controllers or HDMI monitors hijacking your default playback
  3. Default mic silently muted or stuck at low volume
  4. Headphone volume blasting above 85% with no safety cap
  5. `eMultimedia` and `eCommunications` default devices getting out of sync
- **Optional Pro extras (one-time Store add-on, 7-day trial, zero drivers):** **Dual Output** (mirror audio to 2 wired/USB/Bluetooth devices simultaneously with `0–400 ms` sync offset) and **Unified Meeting Mode** (multi-mic + browser call detection with exact media resume).

**Install:**
- Microsoft Store: https://apps.microsoft.com/detail/9PC7TTDCCN2V?cid=reddit-windows11
- WinGet (Store): `winget install 9PC7TTDCCN2V --source msstore`
- Portable ZIP & Source (GPL-3.0): https://github.com/schoolfather/quick_audio_switcher

The core app is completely free and open source (and works offline as a portable ZIP). Official Store builds have an optional one-time Pro add-on for extra automation/soundscape features, no subscription.

Happy to answer questions or hear what other Windows 11 audio annoyances Audio Doctor should catch next!
```

---

## 2. `r/pcgaming`

**Flair:** `Tools / Software` (check sub rules on self-promo days)
**Suggested Video:** `02_ps5_controller_hijack_fix_16x9.mp4`

**Title:**
> Plugging in a PS5 DualSense or Xbox controller keeps stealing your PC audio? I made a free open-source tool that stops it + gives you free per-app routing

**Body:**
```markdown
Every time you plug in a DualSense or Xbox controller over USB, Windows loves making it your default playback device and muting your game.

I just pushed **v5.6.0** of **SoundBar** (open-source GPL-3.0, zero kernel drivers):
- **Audio Doctor** detects controller & HDMI display audio hijacks, switches you right back to your real headset/speakers, and turns on hijack protection automatically.
- **Per-App Output Routing is now 100% free** — send Discord to your headset, game audio to speakers, or whatever split you want without installing virtual cables.
- **`Alt + Mouse Wheel`** adjusts the volume of whichever app/game window your cursor is over.
- **Hearing Safety Cap** + **Push-to-Talk / Cough Mute** hold key built in.
- **Optional Pro add-on (zero drivers):** **Dual Output** to mirror audio to 2 headsets/speakers at once (`0–400 ms` sync offset) and **Unified Meeting Mode** (auto-pause/duck calls with exact media resume).

Free on Microsoft Store or grab the Portable ZIP from GitHub (no install required):
- Microsoft Store: https://apps.microsoft.com/detail/9PC7TTDCCN2V?cid=reddit-pcgaming
- Source & Portable ZIP (GPL-3.0): https://github.com/schoolfather/quick_audio_switcher

Full disclosure: I'm the solo dev. Everything above is free/GPL-3.0 with zero telemetry; there's an optional one-time Pro add-on on the Store (Chat-Mix balance, auto-ducking, soundboard) if you want extras. Feedback welcome!
```

---

## 3. `r/headsets`

**Flair:** `Software / Guide`
**Suggested Video:** `01_bluetooth_muffled_fix_16x9.mp4`

**Title:**
> Built a 1-click fix for Bluetooth headsets dropping into muffled Hands-Free mode on Windows (free & open-source)

**Body:**
```markdown
If you've ever joined a call on Windows with AirPods, Sony WH-1000XM, or Bose headphones and had all your music turn into AM radio, Windows switched your headset from **A2DP Stereo** to **Hands-Free (HFP/AG Audio)**.

I wrote a quick manual guide here: https://schoolfather.github.io/quick_audio_switcher/guides/bluetooth-headset-muffled-mic.html

And I built **Audio Doctor** inside **SoundBar v5.6.0** (free, open-source GPL-3.0, zero virtual drivers) to fix it automatically in one click:
- Detects when your active output or mic is stuck on Hands-Free / AG Audio
- Switches playback back to stereo **A2DP**
- Moves your default mic to your best non-Bluetooth fallback mic
- Enables Bluetooth Stereo Guard so it stops happening mid-session
- Also adds a **Hearing Safety Cap** so Bluetooth volume spikes don't blast your ears
- Need audio on **2 outputs at once** (e.g., Bluetooth + wired)? The optional Pro add-on also includes driver-free **Dual Output** with `0–400 ms` sync delay offset & Bluetooth-as-Primary pairing advisor, plus **Unified Meeting Mode**.

Try it free:
- Microsoft Store: https://apps.microsoft.com/detail/9PC7TTDCCN2V?cid=reddit-headsets
- GitHub (GPL-3.0 + Portable ZIP): https://github.com/schoolfather/quick_audio_switcher

Let me know which Bluetooth headsets give you the worst trouble on Windows 10/11 — happy to tune the detector rules!
```

---

## 4. YouTube Shorts

Use the 9:16 renders in `artifacts/promo-videos/` (`*_9x16.mp4`). Paste the link into the **Description** and **Pinned Comment** (Shorts captions don't hyperlink inline).

### Short 1 — `01_bluetooth_muffled_fix_9x16.mp4`
- **Title:** `Fix Muffled Bluetooth Headset Audio on Windows 11 in 1 Click! #windows11 #bluetooth #headsets`
- **Description:**
  ```text
  Why do AirPods and Sony headphones sound underwater on Windows calls? Hands-Free mode (HFP) cuts audio quality in half.
  SoundBar v5.6.0 Audio Doctor fixes it in 1 click — free & open-source (GPL-3.0), zero drivers.

  Get it free on Microsoft Store: https://apps.microsoft.com/detail/9PC7TTDCCN2V?cid=youtube-shorts
  WinGet: winget install 9PC7TTDCCN2V --source msstore
  Source & Portable ZIP: https://github.com/schoolfather/quick_audio_switcher
  ```

### Short 2 — `02_ps5_controller_hijack_fix_9x16.mp4`
- **Title:** `Stop PS5 DualSense Controller From Stealing Your PC Audio #pcgaming #dualsense #windows11`
- **Description:**
  ```text
  Plugged in your PS5 DualSense or Xbox controller and all your PC sound disappeared?
  SoundBar v5.6.0 reclaims your speakers/headset in 1 click and blocks future hijacks — free & open-source (GPL-3.0).

  Get it free on Microsoft Store: https://apps.microsoft.com/detail/9PC7TTDCCN2V?cid=youtube-shorts
  Source & Portable ZIP: https://github.com/schoolfather/quick_audio_switcher
  ```

### Short 3 — `03_alt_scroll_per_app_volume_9x16.mp4`
- **Title:** `Adjust ANY App's Volume With Alt + Scroll on Windows 11 #windows11 #pctips #productivity`
- **Description:**
  ```text
  Stop opening Windows Volume Mixer just to turn down one loud tab or game.
  Hover over any window + Alt + Scroll, plus 100% Free Per-App Output Routing in SoundBar v5.6.0 (open-source GPL-3.0).

  Get it free on Microsoft Store: https://apps.microsoft.com/detail/9PC7TTDCCN2V?cid=youtube-shorts
  Source & Portable ZIP: https://github.com/schoolfather/quick_audio_switcher
  ```

### Short 4 — `04_public_wifi_auto_mute_9x16.mp4`
- **Title:** `Auto-Mute Your Laptop Speakers on Public Wi-Fi #pctips #laptop #windows11`
- **Description:**
  ```text
  Never accidentally blast YouTube or a game at full volume in a cafe or library again.
  SoundBar's Public Safe Mode detects untrusted Wi-Fi and keeps your speakers safe — free & open-source (GPL-3.0).

  Get it free on Microsoft Store: https://apps.microsoft.com/detail/9PC7TTDCCN2V?cid=youtube-shorts
  Source & Portable ZIP: https://github.com/schoolfather/quick_audio_switcher
  ```

---

## 5. TikTok

Use the matching 9:16 renders in `artifacts/promo-videos/` (`*_9x16.mp4`). Put the campaign URL in your **Bio** (or pinned comment if links are unlocked).

- **Bio / Pinned Comment Link:** `https://apps.microsoft.com/detail/9PC7TTDCCN2V?cid=tiktok`

| Clip | Hook Caption (Ready to Paste) |
|---|---|
| `01_bluetooth_muffled_fix_9x16.mp4` | `POV: You joined a Discord call and Windows turned your $300 Bluetooth headphones into a 1998 landline 📞😭 Fixed it in 1 click with SoundBar (free + open source). Link in bio! #windows11 #pctips #bluetooth #airpods #headsets #techtok` |
| `02_ps5_controller_hijack_fix_9x16.mp4` | `Windows really thinks I want game audio coming out of my PS5 controller instead of my headset 🎮🔇 Built a free 1-click Audio Doctor to stop it forever. Link in bio! #pcgaming #dualsense #ps5 #windows11 #pctips #gamingpc` |
| `03_alt_scroll_per_app_volume_9x16.mp4` | `This should be built into Windows 11: hold Alt + Scroll over ANY window to control that app's volume — plus free per-app audio routing 🔊✨ Open-source SoundBar, link in bio! #windows11 #pctips #techhacks #desksetup #opensource` |
| `04_public_wifi_auto_mute_9x16.mp4` | `Saved myself from blasting audio in a quiet cafe ☕🔇 Auto-mute laptop speakers on public Wi-Fi with SoundBar (free + open source). Link in bio! #pctips #studenttech #laptop #windows11 #workfromanywhere #techtok` |
