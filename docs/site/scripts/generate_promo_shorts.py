#!/usr/bin/env python3
"""
Generate 8 crisp SoundBar v5.5.0.0 promo short videos (4 topics x 16:9 & 9:16)
plus lightweight web UI assets and OG/poster images for docs/site/.

Specs:
- 16:9: 1920x1080, 30 fps, H.264 (libx264), yuv420p, AAC 128k, +faststart
- 9:16: 1080x1920, 30 fps, H.264 (libx264), yuv420p, AAC 128k, +faststart
- Duration: 18.0 seconds (540 frames)

Windows safety:
- ffmpeg stdout/stderr are ALWAYS redirected to a log file (never PIPE).
"""

from __future__ import annotations

import math
import os
import subprocess
import sys
import tempfile
import wave
from dataclasses import dataclass
from pathlib import Path
from typing import Callable, List, Optional, Tuple

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

# Paths
SCRIPT_DIR = Path(__file__).resolve().parent
SITE_DIR = SCRIPT_DIR.parent
REPO_ROOT = SITE_DIR.parent.parent
SCREENSHOTS_DIR = REPO_ROOT / "artifacts" / "store-screenshots"
LOGOS_DIR = REPO_ROOT / "artifacts" / "store-logos"
OUT_DIR = REPO_ROOT / "artifacts" / "promo-videos"
LOGS_DIR = OUT_DIR / "_logs"
SAMPLES_DIR = OUT_DIR / "_samples"
SITE_ASSETS_DIR = SITE_DIR / "assets"

FPS = 30
DURATION_SEC = 18.0
TOTAL_FRAMES = int(FPS * DURATION_SEC)

# Color palette — macOS 26 Tahoe Liquid Glass Dark
BG_TOP = (8, 12, 26)
BG_BOT = (11, 20, 44)
ACCENT_BLUE = (10, 132, 255)
ACCENT_CYAN = (64, 200, 255)
ACCENT_GREEN = (48, 209, 88)
ACCENT_AMBER = (255, 159, 10)
ACCENT_RED = (255, 69, 58)
ACCENT_PURPLE = (142, 92, 255)
TEXT_WHITE = (248, 250, 255)
TEXT_MUTED = (182, 198, 224)
TEXT_DIM = (128, 148, 182)


def find_font(candidates: List[str], size: int) -> ImageFont.FreeTypeFont:
    fonts_dir = Path(r"C:\Windows\Fonts")
    for name in candidates:
        p = fonts_dir / name
        if p.exists():
            return ImageFont.truetype(str(p), size)
    return ImageFont.load_default()


FONT_BOLD = lambda s: find_font(["segoeuib.ttf", "arialbd.ttf"], s)
FONT_SEMI = lambda s: find_font(["seguisb.ttf", "segoeuib.ttf", "arialbd.ttf"], s)
FONT_REG = lambda s: find_font(["segoeui.ttf", "arial.ttf"], s)
FONT_LIGHT = lambda s: find_font(["segoeuisl.ttf", "segoeui.ttf", "arial.ttf"], s)
FONT_MONO = lambda s: find_font(["consolab.ttf", "consola.ttf", "courbd.ttf", "arial.ttf"], s)


def ease_out_cubic(t: float) -> float:
    t = max(0.0, min(1.0, t))
    return 1.0 - (1.0 - t) ** 3


def ease_out_back(t: float) -> float:
    t = max(0.0, min(1.0, t))
    c1 = 1.70158
    c3 = c1 + 1.0
    return 1.0 + c3 * ((t - 1.0) ** 3) + c1 * ((t - 1.0) ** 2)


def ease_in_out(t: float) -> float:
    t = max(0.0, min(1.0, t))
    return 3 * t * t - 2 * t * t * t


def smooth_alpha(t: float, start: float, end: float, fade_in: float = 0.38, fade_out: float = 0.35) -> float:
    if t < start or t > end:
        return 0.0
    if t < start + fade_in:
        return ease_out_cubic((t - start) / max(0.001, fade_in))
    if t > end - fade_out:
        return ease_out_cubic((end - t) / max(0.001, fade_out))
    return 1.0


def rounded_crop(img: Image.Image, box: Tuple[int, int, int, int], radius: int = 24,
                 border_alpha: int = 62, shadow_pad: int = 28) -> Image.Image:
    """Crop a region from a screenshot, apply rounded mask, specular rim, and soft shadow."""
    crop = img.crop(box).convert("RGBA")
    cw, ch = crop.size

    # Super-sample mask for crisp anti-aliased rounded corners
    ss = 2
    mask_hi = Image.new("L", (cw * ss, ch * ss), 0)
    md = ImageDraw.Draw(mask_hi)
    md.rounded_rectangle([0, 0, cw * ss - 1, ch * ss - 1], radius=radius * ss, fill=255)
    mask = mask_hi.resize((cw, ch), Image.Resampling.LANCZOS)

    out = Image.new("RGBA", (cw + shadow_pad * 2, ch + shadow_pad * 2), (0, 0, 0, 0))

    # Shadow layer
    shadow = Image.new("RGBA", out.size, (0, 0, 0, 0))
    sd = ImageDraw.Draw(shadow)
    sd.rounded_rectangle(
        [shadow_pad, shadow_pad + 8, shadow_pad + cw, shadow_pad + ch + 8],
        radius=radius, fill=(0, 0, 0, 145)
    )
    shadow = shadow.filter(ImageFilter.GaussianBlur(radius=16))
    out = Image.alpha_composite(out, shadow)

    # Paste rounded card
    card = Image.new("RGBA", (cw, ch), (0, 0, 0, 0))
    card.paste(crop, (0, 0), mask)
    out.alpha_composite(card, (shadow_pad, shadow_pad))

    # Subtle specular rim
    rim = Image.new("RGBA", out.size, (0, 0, 0, 0))
    rd = ImageDraw.Draw(rim)
    rd.rounded_rectangle(
        [shadow_pad, shadow_pad, shadow_pad + cw - 1, shadow_pad + ch - 1],
        radius=radius, outline=(255, 255, 255, border_alpha), width=2
    )
    out = Image.alpha_composite(out, rim)
    return out


def make_glass_panel(w: int, h: int, radius: int = 28,
                     fill: Tuple[int, int, int, int] = (20, 32, 62, 168),
                     rim: Tuple[int, int, int, int] = (255, 255, 255, 58),
                     glow: Optional[Tuple[int, int, int]] = None) -> Image.Image:
    pad = 22
    canvas = Image.new("RGBA", (w + pad * 2, h + pad * 2), (0, 0, 0, 0))
    if glow:
        g = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
        gd = ImageDraw.Draw(g)
        gd.rounded_rectangle([pad - 2, pad - 2, pad + w + 2, pad + h + 2], radius=radius + 2,
                             fill=(glow[0], glow[1], glow[2], 70))
        g = g.filter(ImageFilter.GaussianBlur(18))
        canvas = Image.alpha_composite(canvas, g)
    sh = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
    sd = ImageDraw.Draw(sh)
    sd.rounded_rectangle([pad, pad + 6, pad + w, pad + h + 6], radius=radius, fill=(0, 0, 0, 120))
    sh = sh.filter(ImageFilter.GaussianBlur(14))
    canvas = Image.alpha_composite(canvas, sh)

    body = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
    bd = ImageDraw.Draw(body)
    bd.rounded_rectangle([pad, pad, pad + w, pad + h], radius=radius, fill=fill, outline=rim, width=2)
    # Top inner highlight line
    bd.line([(pad + radius, pad + 2), (pad + w - radius, pad + 2)], fill=(255, 255, 255, 80), width=2)
    canvas = Image.alpha_composite(canvas, body)
    return canvas


def draw_pill(text: str, font: ImageFont.FreeTypeFont,
              bg: Tuple[int, int, int, int],
              fg: Tuple[int, int, int, int] = (255, 255, 255, 255),
              border: Tuple[int, int, int, int] = (255, 255, 255, 65),
              pad_x: int = 26, pad_y: int = 12,
              dot_color: Optional[Tuple[int, int, int]] = None) -> Image.Image:
    tmp = Image.new("RGBA", (10, 10))
    td = ImageDraw.Draw(tmp)
    bbox = td.textbbox((0, 0), text, font=font)
    tw, th = bbox[2] - bbox[0], bbox[3] - bbox[1]
    dot_space = 26 if dot_color else 0
    w = tw + pad_x * 2 + dot_space
    h = th + pad_y * 2 + 4
    img = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle([1, 1, w - 2, h - 2], radius=h // 2, fill=bg, outline=border, width=2)
    tx = pad_x + dot_space - bbox[0]
    ty = (h - th) // 2 - bbox[1] - 1
    if dot_color:
        cy = h // 2
        d.ellipse([pad_x - 2, cy - 6, pad_x + 10, cy + 6], fill=dot_color + (255,))
    d.text((tx, ty), text, font=font, fill=fg)
    return img


def wrap_lines(text: str, font: ImageFont.FreeTypeFont, max_w: int) -> List[str]:
    tmp = Image.new("RGBA", (10, 10))
    d = ImageDraw.Draw(tmp)
    words = text.split()
    lines: List[str] = []
    cur = ""
    for w in words:
        cand = w if not cur else f"{cur} {w}"
        if d.textbbox((0, 0), cand, font=font)[2] <= max_w:
            cur = cand
        else:
            if cur:
                lines.append(cur)
            cur = w
    if cur:
        lines.append(cur)
    return lines


def draw_multiline_block(lines: List[str], font: ImageFont.FreeTypeFont,
                         color: Tuple[int, int, int, int], align: str = "left",
                         line_gap: int = 10, shadow: bool = True) -> Image.Image:
    tmp = Image.new("RGBA", (10, 10))
    d = ImageDraw.Draw(tmp)
    widths = []
    heights = []
    bboxes = []
    for ln in lines:
        bb = d.textbbox((0, 0), ln, font=font)
        bboxes.append(bb)
        widths.append(bb[2] - bb[0])
        heights.append(bb[3] - bb[1])
    max_w = max(widths) + 16
    line_h = max(heights) + line_gap
    total_h = line_h * len(lines) + 16
    img = Image.new("RGBA", (max_w, total_h), (0, 0, 0, 0))
    dd = ImageDraw.Draw(img)
    for i, ln in enumerate(lines):
        w = widths[i]
        bb = bboxes[i]
        if align == "center":
            x = (max_w - w) // 2 - bb[0]
        elif align == "right":
            x = max_w - w - 8 - bb[0]
        else:
            x = 8 - bb[0]
        y = 8 + i * line_h - bb[1]
        if shadow:
            dd.text((x, y + 3), ln, font=font, fill=(0, 0, 0, 130))
        dd.text((x, y), ln, font=font, fill=color)
    return img


def make_vector_icon(kind: str, size: int, color: Tuple[int, int, int]) -> Image.Image:
    """Draw crisp anti-aliased vector badge icons (no emoji font dependencies)."""
    ss = 3
    s = size * ss
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    # Outer glass circle
    d.ellipse([4, 4, s - 5, s - 5], fill=(color[0], color[1], color[2], 46),
              outline=(color[0], color[1], color[2], 185), width=max(3, s // 26))

    c = (248, 252, 255, 255)
    lw = max(4, s // 18)
    cx, cy = s // 2, s // 2

    if kind == "headphones":
        d.arc([cx - s * 0.25, cy - s * 0.26, cx + s * 0.25, cy + s * 0.22], 180, 360, fill=c, width=lw)
        d.rounded_rectangle([cx - s * 0.29, cy - s * 0.02, cx - s * 0.14, cy + s * 0.24], radius=s // 14, fill=c)
        d.rounded_rectangle([cx + s * 0.14, cy - s * 0.02, cx + s * 0.29, cy + s * 0.24], radius=s // 14, fill=c)
    elif kind == "gamepad":
        d.rounded_rectangle([cx - s * 0.30, cy - s * 0.16, cx + s * 0.30, cy + s * 0.18], radius=s // 8, outline=c, width=lw)
        # D-pad
        d.line([(cx - s * 0.17, cy), (cx - s * 0.07, cy)], fill=c, width=lw)
        d.line([(cx - s * 0.12, cy - s * 0.05), (cx - s * 0.12, cy + s * 0.05)], fill=c, width=lw)
        # Buttons
        r = s * 0.032
        d.ellipse([cx + s * 0.10 - r, cy - s * 0.05 - r, cx + s * 0.10 + r, cy - s * 0.05 + r], fill=c)
        d.ellipse([cx + s * 0.18 - r, cy + s * 0.03 - r, cx + s * 0.18 + r, cy + s * 0.03 + r], fill=c)
    elif kind == "scroll":
        d.rounded_rectangle([cx - s * 0.18, cy - s * 0.26, cx + s * 0.18, cy + s * 0.26], radius=s // 6, outline=c, width=lw)
        d.rounded_rectangle([cx - s * 0.035, cy - s * 0.14, cx + s * 0.035, cy + s * 0.02], radius=s // 24, fill=color + (255,))
        d.line([(cx - s * 0.06, cy + s * 0.10), (cx, cy + s * 0.16), (cx + s * 0.06, cy + s * 0.10)], fill=c, width=lw - 1)
    elif kind == "wifi_shield":
        d.arc([cx - s * 0.26, cy - s * 0.20, cx + s * 0.26, cy + s * 0.28], 215, 325, fill=c, width=lw)
        d.arc([cx - s * 0.17, cy - s * 0.08, cx + s * 0.17, cy + s * 0.24], 215, 325, fill=c, width=lw)
        d.ellipse([cx - s * 0.045, cy + s * 0.10, cx + s * 0.045, cy + s * 0.19], fill=c)
        # Diagonal mute slash
        d.line([(cx - s * 0.22, cy - s * 0.20), (cx + s * 0.22, cy + s * 0.22)], fill=(ACCENT_RED[0], ACCENT_RED[1], ACCENT_RED[2], 255), width=lw + 2)
    elif kind == "check":
        d.line([(cx - s * 0.20, cy + s * 0.02), (cx - s * 0.05, cy + s * 0.16), (cx + s * 0.22, cy - s * 0.14)],
               fill=c, width=lw + 2, joint="curve")
    elif kind == "alert":
        d.line([(cx, cy - s * 0.20), (cx, cy + s * 0.06)], fill=c, width=lw + 2)
        d.ellipse([cx - lw * 0.65, cy + s * 0.14, cx + lw * 0.65, cy + s * 0.14 + lw * 1.3], fill=c)
    return img.resize((size, size), Image.Resampling.LANCZOS)


def make_background(w: int, h: int, accent_a: Tuple[int, int, int], accent_b: Tuple[int, int, int]) -> Image.Image:
    """Create rich macOS 26 Tahoe dark Liquid Glass gradient background with subtle grid + glow orbs."""
    y = np.linspace(0.0, 1.0, h)[:, None]
    x = np.linspace(0.0, 1.0, w)[None, :]

    base = np.zeros((h, w, 3), dtype=np.float32)
    for c in range(3):
        base[:, :, c] = BG_TOP[c] * (1.0 - y) + BG_BOT[c] * y

    # Radial ambient glow 1 (top-left)
    d1 = np.sqrt(((x - 0.18) * (w / max(w, h)) * 1.6) ** 2 + ((y - 0.22) * (h / max(w, h)) * 1.6) ** 2)
    g1 = np.exp(-d1 * d1 * 4.0) * 0.42
    for c in range(3):
        base[:, :, c] += accent_a[c] * g1

    # Radial ambient glow 2 (bottom-right)
    d2 = np.sqrt(((x - 0.84) * (w / max(w, h)) * 1.5) ** 2 + ((y - 0.78) * (h / max(w, h)) * 1.5) ** 2)
    g2 = np.exp(-d2 * d2 * 3.8) * 0.36
    for c in range(3):
        base[:, :, c] += accent_b[c] * g2

    base = np.clip(base, 0, 255).astype(np.uint8)
    img = Image.fromarray(base, mode="RGB").convert("RGBA")

    # Subtle architectural grid
    grid = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    gd = ImageDraw.Draw(grid)
    step = 96
    for gx in range(0, w, step):
        gd.line([(gx, 0), (gx, h)], fill=(255, 255, 255, 8), width=1)
    for gy in range(0, h, step):
        gd.line([(0, gy), (w, gy)], fill=(255, 255, 255, 8), width=1)
    img = Image.alpha_composite(img, grid)
    return img


def composite_alpha(base: Image.Image, overlay: Image.Image, x: int, y: int,
                    alpha: float = 1.0, scale: float = 1.0) -> None:
    if alpha <= 0.01:
        return
    src = overlay
    if abs(scale - 1.0) > 0.005:
        nw = max(1, int(round(overlay.width * scale)))
        nh = max(1, int(round(overlay.height * scale)))
        src = overlay.resize((nw, nh), Image.Resampling.BILINEAR)
        x += (overlay.width - nw) // 2
        y += (overlay.height - nh) // 2
    if alpha < 0.995:
        r, g, b, a = src.split()
        a = a.point(lambda px: int(px * alpha))
        src = Image.merge("RGBA", (r, g, b, a))
    base.alpha_composite(src, (int(x), int(y)))


def synthesize_audio(wav_path: Path, duration: float = DURATION_SEC, sr: int = 44100) -> None:
    """Create a subtle, pleasant warm glass ambient bed + gentle transition chimes."""
    n = int(sr * duration)
    t = np.linspace(0.0, duration, n, endpoint=False)

    # Warm soft ambient pad (very low volume Fmaj9-ish glass hum)
    freqs = [174.61, 220.00, 261.63, 329.63]
    pad = np.zeros(n, dtype=np.float64)
    for i, f in enumerate(freqs):
        lfo = 0.78 + 0.22 * np.sin(2 * np.pi * (0.14 + i * 0.03) * t + i)
        pad += np.sin(2 * np.pi * f * t + i * 0.7) * lfo * (0.018 / (i * 0.35 + 1.0))

    # Gentle fade in/out on pad
    env = np.ones(n, dtype=np.float64)
    fi = int(sr * 1.1)
    fo = int(sr * 1.4)
    env[:fi] = np.linspace(0, 1, fi)
    env[-fo:] = np.linspace(1, 0, fo)
    audio = pad * env

    # Soft macOS-style transition chimes at scene boundaries
    chimes = [
        (0.05, 523.25, 0.045, 0.45),
        (3.20, 440.00, 0.035, 0.42),
        (8.40, 659.25, 0.055, 0.55),
        (8.52, 987.77, 0.032, 0.60),
        (13.80, 523.25, 0.045, 0.70),
        (13.94, 783.99, 0.040, 0.85),
    ]
    for start, freq, amp, decay in chimes:
        s0 = int(start * sr)
        length = min(n - s0, int(decay * sr * 2.2))
        if length <= 0:
            continue
        lt = np.linspace(0, length / sr, length, endpoint=False)
        attack = np.minimum(1.0, lt / 0.012)
        bell = np.sin(2 * np.pi * freq * lt) * np.exp(-lt / (decay * 0.48)) * attack * amp
        audio[s0:s0 + length] += bell

    # Normalize safely
    audio = np.clip(audio, -0.45, 0.45)
    pcm = (audio * 32767.0).astype(np.int16)
    with wave.open(str(wav_path), "wb") as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)
        wf.setframerate(sr)
        wf.writeframes(pcm.tobytes())


@dataclass
class PromoTopic:
    slug: str
    icon: str
    accent_a: Tuple[int, int, int]
    accent_b: Tuple[int, int, int]
    hook_badge: str
    hook_title: str
    hook_sub: str
    compare_badge: str
    before_title: str
    before_points: List[str]
    after_title: str
    after_points: List[str]
    fix_badge: str
    fix_title: str
    fix_sub: str
    fix_pills: List[str]
    cta_sub: str
    ui_asset_key: str
    secondary_asset_key: Optional[str]
    poster_index: int


TOPICS: List[PromoTopic] = [
    PromoTopic(
        slug="01_bluetooth_muffled_fix",
        icon="headphones",
        accent_a=(255, 69, 58),
        accent_b=(10, 132, 255),
        hook_badge="WINDOWS BLUETOOTH BUG",
        hook_title="Why Do Your AirPods Sound Like a Phone Call?",
        hook_sub="Every time Discord, Zoom, or a game opens your mic, Windows drops stereo to muffled Hands-Free.",
        compare_badge="THE REAL CAUSE",
        before_title="Default Windows",
        before_points=[
            "Forces low-bitrate HFP profile",
            "Game & music turn flat & muddy",
            "Buried deep inside Control Panel",
        ],
        after_title="SoundBar v5.5",
        after_points=[
            "Locks headphones in A2DP Stereo HD",
            "Auto-routes mic to best USB/laptop mic",
            "Zero kernel drivers, 100% instant",
        ],
        fix_badge="1-CLICK FIX  •  FREE",
        fix_title="Bluetooth Stereo HD Guard",
        fix_sub="Keep crisp A2DP stereo while SoundBar automatically switches your mic to a non-Bluetooth fallback.",
        fix_pills=["Stereo HD Guard", "Auto Mic Fallback", "AirPods Battery Card"],
        cta_sub="Fix muffled Bluetooth audio automatically in seconds.",
        ui_asset_key="control_center",
        secondary_asset_key="airpods_card",
        poster_index=1,
    ),
    PromoTopic(
        slug="02_ps5_controller_hijack_fix",
        icon="gamepad",
        accent_a=(255, 159, 10),
        accent_b=(10, 132, 255),
        hook_badge="PC GAMING AUDIO BUG",
        hook_title="Plugged In a PS5 Controller — Now There’s No Sound?",
        hook_sub="Windows treats DualSense & Xbox controllers as your new default speaker every single time you charge.",
        compare_badge="STOP AUDIO HIJACKS",
        before_title="Default Windows",
        before_points=[
            "Switches audio to tiny controller jack",
            "Game sound vanishes mid-match",
            "Re-breaks after every USB reconnect",
        ],
        after_title="SoundBar v5.5",
        after_points=[
            "Hijack Guard blocks controller takeover",
            "Priority fallback restores your headset",
            "One toggle protects every USB device",
        ],
        fix_badge="HIJACK GUARD  •  FREE",
        fix_title="Stop Controllers Stealing Audio",
        fix_sub="Turn on Hijack Guard once. Plug in your DualSense to charge and keep hearing your real speakers.",
        fix_pills=["DualSense Blocked", "Priority Fallback", "Instant Swap Hotkey"],
        cta_sub="Never lose game audio to a charging cable again.",
        ui_asset_key="control_center",
        secondary_asset_key="osd_pill",
        poster_index=2,
    ),
    PromoTopic(
        slug="03_alt_scroll_per_app_volume",
        icon="scroll",
        accent_a=(64, 200, 255),
        accent_b=(10, 132, 255),
        hook_badge="WINDOWS VOLUME WORKFLOW",
        hook_title="Stop Alt-Tabbing Just to Turn Down One App.",
        hook_sub="No more opening Windows Volume Mixer just because Discord or Chrome is way too loud.",
        compare_badge="FASTER MIXING",
        before_title="Default Windows",
        before_points=[
            "Minimize game or open Settings",
            "Hunt through 10 tiny app sliders",
            "No instant focus-ducking shortcut",
        ],
        after_title="SoundBar v5.5",
        after_points=[
            "Hold Alt + Scroll over any app window",
            "Soft Focus (15%) ducks all other apps",
            "Per-App Output Routing — now FREE",
        ],
        fix_badge="PER-APP MIXER  •  FREE",
        fix_title="Alt + Scroll Any App Volume",
        fix_sub="Smooth 2% volume steps, Recent Sound Radar, Pin Favorite Apps, and free Per-App Audio Routing.",
        fix_pills=["Alt + Scroll Wheel", "Soft Focus (15%)", "Free App Routing"],
        cta_sub="Control every app’s volume without leaving your window.",
        ui_asset_key="mixer",
        secondary_asset_key="alt_scroll",
        poster_index=3,
    ),
    PromoTopic(
        slug="04_public_wifi_auto_mute",
        icon="wifi_shield",
        accent_a=(142, 92, 255),
        accent_b=(48, 209, 88),
        hook_badge="LAPTOP PRIVACY GUARD",
        hook_title="Opened Your Laptop in a Café — Speakers Blasted?",
        hook_sub="One accidental YouTube tab or notification chime at 80% volume turns every head in the room.",
        compare_badge="PUBLIC SAFE MODE",
        before_title="Default Windows",
        before_points=[
            "Stays unmuted on public Wi-Fi",
            "Undocking drops audio onto speakers",
            "Zero network-aware audio rules",
        ],
        after_title="SoundBar v5.5",
        after_points=[
            "Trust your home & office Wi-Fi once",
            "Auto-mutes speakers on untrusted Wi-Fi",
            "Headphones always keep working",
        ],
        fix_badge="PUBLIC SAFE MODE  •  FREE",
        fix_title="Auto-Mute on Public Wi-Fi",
        fix_sub="Automatically mute laptop speakers and pause playback on untrusted Wi-Fi or when undocking.",
        fix_pills=["Trusted Wi-Fi List", "Pause on Unplug", "Headphones Safe"],
        cta_sub="Open your laptop anywhere without embarrassing speaker blasts.",
        ui_asset_key="control_center",
        secondary_asset_key="airpods_card",
        poster_index=4,
    ),
]


def prepare_assets() -> dict:
    """Load screenshots, crop clean UI cards (zero outdated v5.4 labels), and export web copies."""
    SITE_ASSETS_DIR.mkdir(parents=True, exist_ok=True)
    SAMPLES_DIR.mkdir(parents=True, exist_ok=True)
    LOGS_DIR.mkdir(parents=True, exist_ok=True)

    s01 = Image.open(SCREENSHOTS_DIR / "01_ControlCenter_LiquidGlass.png").convert("RGBA")
    s02 = Image.open(SCREENSHOTS_DIR / "02_PerAppMixer_SoftFocus.png").convert("RGBA")
    s03 = Image.open(SCREENSHOTS_DIR / "03_FocusStudio_Soundscapes_Soundboard.png").convert("RGBA")
    s05 = Image.open(SCREENSHOTS_DIR / "05_LiquidGlass_Settings_4Languages.png").convert("RGBA")
    s06 = Image.open(SCREENSHOTS_DIR / "06_ProSuite_Bluetooth_HearingSafety.png").convert("RGBA")
    logo_raw = Image.open(LOGOS_DIR / "03_AppTile_300x300.png").convert("RGBA")

    # Rounded glass app logo
    logo_clean = rounded_crop(logo_raw, (18, 18, 282, 282), radius=56, border_alpha=90, shadow_pad=18)

    assets = {
        "logo": logo_clean,
        "logo_raw": logo_raw,
        "control_center": rounded_crop(s01, (1254, 92, 1784, 968), radius=26, border_alpha=75, shadow_pad=28),
        "airpods_card": rounded_crop(s06, (140, 718, 636, 892), radius=22, border_alpha=85, shadow_pad=22),
        "osd_pill": rounded_crop(s01, (736, 650, 1174, 740), radius=34, border_alpha=85, shadow_pad=20),
        "mixer": rounded_crop(s02, (1094, 82, 1656, 988), radius=26, border_alpha=75, shadow_pad=28),
        "alt_scroll": rounded_crop(s05, (688, 862, 1522, 1018), radius=20, border_alpha=80, shadow_pad=22),
        "focus": rounded_crop(s03, (1094, 82, 1656, 988), radius=26, border_alpha=75, shadow_pad=28),
    }

    # Export compact optimized web assets for docs/site/assets/
    logo_web = rounded_crop(logo_raw, (18, 18, 282, 282), radius=56, border_alpha=80, shadow_pad=4)
    logo_web.resize((160, 160), Image.Resampling.LANCZOS).save(SITE_ASSETS_DIR / "logo.png", optimize=True)

    assets["control_center"].resize(
        (int(assets["control_center"].width * 0.78), int(assets["control_center"].height * 0.78)),
        Image.Resampling.LANCZOS
    ).save(SITE_ASSETS_DIR / "ui-control-center.png", optimize=True)

    assets["mixer"].resize(
        (int(assets["mixer"].width * 0.76), int(assets["mixer"].height * 0.76)),
        Image.Resampling.LANCZOS
    ).save(SITE_ASSETS_DIR / "ui-mixer.png", optimize=True)

    assets["focus"].resize(
        (int(assets["focus"].width * 0.76), int(assets["focus"].height * 0.76)),
        Image.Resampling.LANCZOS
    ).save(SITE_ASSETS_DIR / "ui-focus.png", optimize=True)

    assets["airpods_card"].save(SITE_ASSETS_DIR / "ui-airpods-card.png", optimize=True)
    assets["alt_scroll"].resize(
        (int(assets["alt_scroll"].width * 0.85), int(assets["alt_scroll"].height * 0.85)),
        Image.Resampling.LANCZOS
    ).save(SITE_ASSETS_DIR / "ui-alt-scroll.png", optimize=True)

    # Generate crisp 1200x630 OpenGraph cover image
    og = make_background(1200, 630, ACCENT_BLUE, ACCENT_PURPLE)
    cc_og = assets["control_center"].copy()
    cc_og.thumbnail((420, 560), Image.Resampling.LANCZOS)
    og.alpha_composite(cc_og, (760, 38))
    ap_og = assets["airpods_card"].copy()
    ap_og.thumbnail((340, 140), Image.Resampling.LANCZOS)
    og.alpha_composite(ap_og, (475, 430))
    lg = logo_web.resize((74, 74), Image.Resampling.LANCZOS)
    og.alpha_composite(lg, (66, 92))
    d = ImageDraw.Draw(og)
    d.text((156, 102), "SoundBar v5.5", font=FONT_BOLD(42), fill=TEXT_WHITE)
    d.text((158, 150), "FREE & OPEN SOURCE  •  GPL-3.0", font=FONT_SEMI(16), fill=ACCENT_CYAN)
    headline = draw_multiline_block(
        ["Control Center Audio", "for Windows 10 & 11."],
        FONT_BOLD(52), TEXT_WHITE + (255,), align="left", line_gap=8
    )
    og.alpha_composite(headline, (58, 224))
    sub = draw_multiline_block(
        ["1-click device switching, Alt+Scroll per-app mixer,", "free output routing & automatic Windows audio fixes."],
        FONT_REG(24), TEXT_MUTED + (255,), align="left", line_gap=8
    )
    og.alpha_composite(sub, (58, 372))
    cta = draw_pill("Get Free on Microsoft Store", FONT_SEMI(22), ACCENT_BLUE + (255,), border=(255, 255, 255, 95), pad_x=28, pad_y=14)
    og.alpha_composite(cta, (66, 480))
    og.convert("RGB").save(SITE_ASSETS_DIR / "og-cover.png", optimize=True)

    return assets


def fit_image(img: Image.Image, max_w: int, max_h: int) -> Image.Image:
    copy = img.copy()
    copy.thumbnail((max_w, max_h), Image.Resampling.LANCZOS)
    return copy


def build_scene_elements(topic: PromoTopic, assets: dict, w: int, h: int) -> dict:
    """Pre-render crisp text/pill/card overlays for one resolution (16:9 or 9:16)."""
    is_vert = h > w
    e: dict = {}

    e["bg_hook"] = make_background(w, h, topic.accent_a, ACCENT_BLUE)
    e["bg_fix"] = make_background(w, h, ACCENT_BLUE, topic.accent_b)
    e["bg_cta"] = make_background(w, h, ACCENT_BLUE, ACCENT_PURPLE)

    # Top brand header (persistent subtle pill)
    brand_h = 56 if is_vert else 50
    brand_w = 290 if is_vert else 260
    brand_bar = Image.new("RGBA", (brand_w, brand_h), (0, 0, 0, 0))
    bd = ImageDraw.Draw(brand_bar)
    bd.rounded_rectangle([1, 1, brand_w - 2, brand_h - 2], radius=brand_h // 2,
                         fill=(14, 24, 48, 175), outline=(255, 255, 255, 55), width=2)
    mini_logo = assets["logo_raw"].resize((brand_h - 16, brand_h - 16), Image.Resampling.LANCZOS)
    lm = Image.new("L", mini_logo.size, 0)
    ImageDraw.Draw(lm).rounded_rectangle([0, 0, mini_logo.width - 1, mini_logo.height - 1], radius=8, fill=255)
    brand_bar.paste(mini_logo, (10, 8), lm)
    bd.text((brand_h + 6, (brand_h - 24) // 2 - 2), "SoundBar", font=FONT_BOLD(22), fill=TEXT_WHITE)
    bd.text((brand_h + 114, (brand_h - 18) // 2), "v5.5", font=FONT_SEMI(17), fill=ACCENT_CYAN)
    e["brand_bar"] = brand_bar

    # Scene 1: Hook
    e["hook_icon"] = make_vector_icon(topic.icon, 132 if is_vert else 112, topic.accent_a)
    e["hook_badge"] = draw_pill(
        topic.hook_badge, FONT_BOLD(20 if is_vert else 18),
        bg=(topic.accent_a[0], topic.accent_a[1], topic.accent_a[2], 58),
        fg=(255, 232, 228, 255),
        border=(topic.accent_a[0], topic.accent_a[1], topic.accent_a[2], 195),
        dot_color=topic.accent_a,
        pad_x=24, pad_y=11
    )
    h_font = FONT_BOLD(68 if is_vert else 74)
    h_max = w - 128 if is_vert else 1180
    e["hook_title"] = draw_multiline_block(
        wrap_lines(topic.hook_title, h_font, h_max), h_font, TEXT_WHITE + (255,),
        align="center" if is_vert else "left", line_gap=14
    )
    s_font = FONT_REG(33 if is_vert else 31)
    s_max = w - 150 if is_vert else 980
    e["hook_sub"] = draw_multiline_block(
        wrap_lines(topic.hook_sub, s_font, s_max), s_font, TEXT_MUTED + (255,),
        align="center" if is_vert else "left", line_gap=10
    )

    # Scene 2: Before vs After cards
    e["compare_badge"] = draw_pill(
        topic.compare_badge, FONT_BOLD(20 if is_vert else 18),
        bg=(255, 255, 255, 26), fg=TEXT_WHITE + (255,), border=(255, 255, 255, 70),
        pad_x=26, pad_y=11
    )
    cw = w - 120 if is_vert else 740
    ch = 400 if is_vert else 430

    def render_compare_card(title: str, points: List[str], accent: Tuple[int, int, int], is_good: bool) -> Image.Image:
        panel = make_glass_panel(cw, ch, radius=30,
                                 fill=(18, 28, 56, 200) if not is_good else (12, 34, 62, 212),
                                 rim=(accent[0], accent[1], accent[2], 140),
                                 glow=accent if is_good else None)
        d = ImageDraw.Draw(panel)
        ox, oy = 22, 22
        icon = make_vector_icon("check" if is_good else "alert", 54, accent)
        panel.alpha_composite(icon, (ox + 34, oy + 36))
        d.text((ox + 106, oy + 42), title, font=FONT_BOLD(36 if is_vert else 34), fill=TEXT_WHITE)
        d.line([(ox + 34, oy + 112), (ox + cw - 34, oy + 112)], fill=(255, 255, 255, 38), width=2)
        pf = FONT_REG(30 if is_vert else 28)
        for idx, pt in enumerate(points):
            py = oy + 148 + idx * (74 if is_vert else 80)
            dot_c = accent + (255,)
            d.ellipse([ox + 42, py + 12, ox + 58, py + 28], fill=dot_c)
            d.text((ox + 78, py), pt, font=pf, fill=TEXT_WHITE if is_good else TEXT_MUTED)
        return panel

    e["card_before"] = render_compare_card(topic.before_title, topic.before_points, ACCENT_RED, False)
    e["card_after"] = render_compare_card(topic.after_title, topic.after_points, ACCENT_GREEN, True)

    # Scene 3: Fix showcase + real UI screenshots
    e["fix_badge"] = draw_pill(
        topic.fix_badge, FONT_BOLD(19 if is_vert else 17),
        bg=(10, 132, 255, 68), fg=(225, 244, 255, 255),
        border=(64, 200, 255, 195), dot_color=ACCENT_GREEN,
        pad_x=24, pad_y=10
    )
    ft_font = FONT_BOLD(58 if is_vert else 62)
    ft_max = w - 120 if is_vert else 860
    e["fix_title"] = draw_multiline_block(
        wrap_lines(topic.fix_title, ft_font, ft_max), ft_font, TEXT_WHITE + (255,),
        align="center" if is_vert else "left", line_gap=10
    )
    fs_font = FONT_REG(29 if is_vert else 28)
    fs_max = w - 140 if is_vert else 820
    e["fix_sub"] = draw_multiline_block(
        wrap_lines(topic.fix_sub, fs_font, fs_max), fs_font, TEXT_MUTED + (255,),
        align="center" if is_vert else "left", line_gap=8
    )
    e["fix_pills"] = [
        draw_pill(lbl, FONT_SEMI(22 if is_vert else 20),
                  bg=(18, 36, 70, 210), fg=TEXT_WHITE + (255,),
                  border=(64, 200, 255, 125), dot_color=ACCENT_CYAN,
                  pad_x=22, pad_y=10)
        for lbl in topic.fix_pills
    ]

    if is_vert:
        e["ui_main"] = fit_image(assets[topic.ui_asset_key], 540, 820)
        e["ui_sec"] = fit_image(assets[topic.secondary_asset_key], 640, 220) if topic.secondary_asset_key else None
    else:
        e["ui_main"] = fit_image(assets[topic.ui_asset_key], 560, 860)
        e["ui_sec"] = fit_image(assets[topic.secondary_asset_key], 560, 200) if topic.secondary_asset_key else None

    # Scene 4: CTA outro
    e["cta_logo"] = fit_image(assets["logo"], 184 if is_vert else 172, 184 if is_vert else 172)
    e["cta_title"] = draw_multiline_block(
        ["SoundBar v5.5"], FONT_BOLD(76 if is_vert else 80), TEXT_WHITE + (255,), align="center"
    )
    e["cta_sub"] = draw_multiline_block(
        wrap_lines(topic.cta_sub, FONT_REG(33 if is_vert else 31), w - 160 if is_vert else 1080),
        FONT_REG(33 if is_vert else 31), TEXT_MUTED + (255,), align="center", line_gap=10
    )
    e["cta_badges"] = draw_pill(
        "Free  •  GPL-3.0 Open Source  •  Zero Kernel Drivers",
        FONT_SEMI(22 if is_vert else 21),
        bg=(255, 255, 255, 22), fg=TEXT_WHITE + (255,), border=(255, 255, 255, 70),
        pad_x=28, pad_y=12
    )
    e["cta_btn"] = draw_pill(
        "Get Free on Microsoft Store",
        FONT_BOLD(32 if is_vert else 30),
        bg=ACCENT_BLUE + (255,), fg=(255, 255, 255, 255), border=(160, 215, 255, 220),
        pad_x=44, pad_y=20
    )
    e["cta_cmd"] = draw_pill(
        "winget install 9PC7TTDCCN2V --source msstore",
        FONT_MONO(22 if is_vert else 24),
        bg=(8, 14, 28, 225), fg=ACCENT_CYAN + (255,), border=(64, 200, 255, 115),
        pad_x=28, pad_y=14
    )
    e["cta_url"] = draw_multiline_block(
        ["github.com/schoolfather/quick_audio_switcher"],
        FONT_REG(24 if is_vert else 22), TEXT_DIM + (255,), align="center"
    )

    return e


def render_frame(t: float, topic: PromoTopic, e: dict, w: int, h: int) -> Image.Image:
    is_vert = h > w

    # Select smooth background blend across scenes
    if t < 7.9:
        frame = e["bg_hook"].copy()
    elif t < 8.7:
        p = ease_in_out((t - 7.9) / 0.8)
        frame = Image.blend(e["bg_hook"], e["bg_fix"], p)
    elif t < 13.4:
        frame = e["bg_fix"].copy()
    elif t < 14.2:
        p = ease_in_out((t - 13.4) / 0.8)
        frame = Image.blend(e["bg_fix"], e["bg_cta"], p)
    else:
        frame = e["bg_cta"].copy()

    # Persistent subtle top brand pill
    if t < 13.9:
        ba = min(1.0, ease_out_cubic(t / 0.4)) * (1.0 - max(0.0, (t - 13.5) / 0.4))
        composite_alpha(frame, e["brand_bar"], 52 if is_vert else 64, 86 if is_vert else 46, alpha=ba)

    # --- Scene 1: Pain Hook (0.0 -> 3.45s) ---
    a1 = smooth_alpha(t, 0.0, 3.45, fade_in=0.32, fade_out=0.35)
    if a1 > 0.01:
        p = ease_out_cubic(t / 0.55)
        dy = int((1.0 - p) * 44)
        sc = 0.92 + 0.08 * ease_out_back(min(1.0, t / 0.65))
        if is_vert:
            cx = w // 2
            composite_alpha(frame, e["hook_icon"], cx - e["hook_icon"].width // 2, 410 + dy, alpha=a1, scale=sc)
            composite_alpha(frame, e["hook_badge"], cx - e["hook_badge"].width // 2, 600 + dy, alpha=a1)
            composite_alpha(frame, e["hook_title"], cx - e["hook_title"].width // 2, 690 + dy, alpha=a1)
            composite_alpha(frame, e["hook_sub"], cx - e["hook_sub"].width // 2, 690 + e["hook_title"].height + 28 + dy, alpha=a1 * 0.96)
        else:
            x0 = 110
            composite_alpha(frame, e["hook_icon"], x0, 225 + dy, alpha=a1, scale=sc)
            composite_alpha(frame, e["hook_badge"], x0 + 140, 252 + dy, alpha=a1)
            composite_alpha(frame, e["hook_title"], x0 - 6, 388 + dy, alpha=a1)
            composite_alpha(frame, e["hook_sub"], x0 - 4, 388 + e["hook_title"].height + 26 + dy, alpha=a1 * 0.96)
            # Preview faded right-side UI silhouette hint
            hint = e["ui_main"]
            hx = w - hint.width - 108 + int((1.0 - p) * 50)
            hy = (h - hint.height) // 2 + 20
            composite_alpha(frame, hint, hx, hy, alpha=a1 * 0.28)

    # --- Scene 2: Before vs After (3.15 -> 8.60s) ---
    a2 = smooth_alpha(t, 3.15, 8.60, fade_in=0.35, fade_out=0.35)
    if a2 > 0.01:
        p1 = ease_out_cubic((t - 3.20) / 0.55)
        p2 = ease_out_cubic((t - 4.10) / 0.60)
        dy1 = int((1.0 - p1) * 50)
        dy2 = int((1.0 - p2) * 56)
        if is_vert:
            cx = w // 2
            composite_alpha(frame, e["compare_badge"], cx - e["compare_badge"].width // 2, 310 + dy1, alpha=a2)
            composite_alpha(frame, e["card_before"], cx - e["card_before"].width // 2, 420 + dy1, alpha=a2 * p1)
            composite_alpha(frame, e["card_after"], cx - e["card_after"].width // 2, 910 + dy2, alpha=a2 * p2)
        else:
            cx = w // 2
            composite_alpha(frame, e["compare_badge"], cx - e["compare_badge"].width // 2, 170 + dy1, alpha=a2)
            total_w = e["card_before"].width + e["card_after"].width + 36
            lx = (w - total_w) // 2
            rx = lx + e["card_before"].width + 36
            cy = 290
            composite_alpha(frame, e["card_before"], lx, cy + dy1, alpha=a2 * p1)
            composite_alpha(frame, e["card_after"], rx, cy + dy2, alpha=a2 * p2)

    # --- Scene 3: 1-Click SoundBar Fix + Real UI (8.25 -> 13.95s) ---
    a3 = smooth_alpha(t, 8.25, 13.95, fade_in=0.35, fade_out=0.35)
    if a3 > 0.01:
        p = ease_out_cubic((t - 8.30) / 0.65)
        float_y = int(math.sin((t - 8.3) * 1.9) * 8)
        dy = int((1.0 - p) * 44)
        if is_vert:
            cx = w // 2
            composite_alpha(frame, e["fix_badge"], cx - e["fix_badge"].width // 2, 224 + dy, alpha=a3)
            composite_alpha(frame, e["fix_title"], cx - e["fix_title"].width // 2, 304 + dy, alpha=a3)
            sub_y = 304 + e["fix_title"].height + 16 + dy
            composite_alpha(frame, e["fix_sub"], cx - e["fix_sub"].width // 2, sub_y, alpha=a3 * 0.96)
            # UI main card centered cleanly below text
            um = e["ui_main"]
            uy = 606 + float_y + dy
            composite_alpha(frame, um, cx - um.width // 2, uy, alpha=a3)
            if e["ui_sec"] is not None:
                us = e["ui_sec"]
                us_p = ease_out_cubic((t - 9.0) / 0.55)
                composite_alpha(frame, us, cx - us.width // 2, 1310 - float_y + int((1 - us_p) * 30), alpha=a3 * us_p)
            # Pills row at safe bottom area
            pill_y = 1560
            total_pw = sum(pl.width for pl in e["fix_pills"]) + 16 * (len(e["fix_pills"]) - 1)
            if total_pw <= w - 80:
                px = (w - total_pw) // 2
                for i, pl in enumerate(e["fix_pills"]):
                    pp = ease_out_cubic((t - (9.2 + i * 0.16)) / 0.45)
                    composite_alpha(frame, pl, px, pill_y + int((1 - pp) * 18), alpha=a3 * pp)
                    px += pl.width + 16
            else:
                # 2 + 1 wrap cleanly
                r1 = e["fix_pills"][:2]
                r1w = sum(pl.width for pl in r1) + 14
                px = (w - r1w) // 2
                for i, pl in enumerate(r1):
                    pp = ease_out_cubic((t - (9.2 + i * 0.16)) / 0.45)
                    composite_alpha(frame, pl, px, pill_y - 34 + int((1 - pp) * 18), alpha=a3 * pp)
                    px += pl.width + 14
                pl3 = e["fix_pills"][2]
                pp = ease_out_cubic((t - 9.52) / 0.45)
                composite_alpha(frame, pl3, (w - pl3.width) // 2, pill_y + 38 + int((1 - pp) * 18), alpha=a3 * pp)
        else:
            x0 = 96
            composite_alpha(frame, e["fix_badge"], x0, 224 + dy, alpha=a3)
            composite_alpha(frame, e["fix_title"], x0 - 6, 304 + dy, alpha=a3)
            sub_y = 304 + e["fix_title"].height + 20 + dy
            composite_alpha(frame, e["fix_sub"], x0 - 4, sub_y, alpha=a3 * 0.96)
            # Feature pills
            px = x0
            py = sub_y + e["fix_sub"].height + 34
            for i, pl in enumerate(e["fix_pills"]):
                pp = ease_out_cubic((t - (9.1 + i * 0.18)) / 0.45)
                if px + pl.width > 980:
                    px = x0
                    py += 64
                composite_alpha(frame, pl, px, py + int((1 - pp) * 18), alpha=a3 * pp)
                px += pl.width + 14
            # Secondary widget below pills
            if e["ui_sec"] is not None:
                us = e["ui_sec"]
                us_p = ease_out_cubic((t - 9.5) / 0.55)
                composite_alpha(frame, us, x0 - 14, py + 92 + int((1 - us_p) * 28) - float_y // 2, alpha=a3 * us_p)
            # Right side real UI flyout
            um = e["ui_main"]
            composite_alpha(frame, um, w - um.width - 108 + int((1 - p) * 48), (h - um.height) // 2 + float_y, alpha=a3)

    # --- Scene 4: CTA Outro (13.65 -> 18.0s) ---
    a4 = smooth_alpha(t, 13.65, 18.0, fade_in=0.40, fade_out=0.28)
    if a4 > 0.01:
        p = ease_out_cubic((t - 13.65) / 0.65)
        dy = int((1.0 - p) * 38)
        breathe = 1.0 + 0.025 * math.sin((t - 13.7) * 3.0)
        cx = w // 2
        if is_vert:
            composite_alpha(frame, e["cta_logo"], cx - e["cta_logo"].width // 2, 430 + dy, alpha=a4, scale=breathe)
            composite_alpha(frame, e["cta_title"], cx - e["cta_title"].width // 2, 650 + dy, alpha=a4)
            composite_alpha(frame, e["cta_sub"], cx - e["cta_sub"].width // 2, 764 + dy, alpha=a4)
            composite_alpha(frame, e["cta_badges"], cx - e["cta_badges"].width // 2, 916 + dy, alpha=a4)
            composite_alpha(frame, e["cta_btn"], cx - e["cta_btn"].width // 2, 1080 + dy, alpha=a4, scale=0.97 + 0.03 * ease_out_back(min(1.0, (t - 14.0) / 0.5)))
            composite_alpha(frame, e["cta_cmd"], cx - e["cta_cmd"].width // 2, 1214 + dy, alpha=a4)
            composite_alpha(frame, e["cta_url"], cx - e["cta_url"].width // 2, 1324 + dy, alpha=a4)
        else:
            composite_alpha(frame, e["cta_logo"], cx - e["cta_logo"].width // 2, 150 + dy, alpha=a4, scale=breathe)
            composite_alpha(frame, e["cta_title"], cx - e["cta_title"].width // 2, 360 + dy, alpha=a4)
            composite_alpha(frame, e["cta_sub"], cx - e["cta_sub"].width // 2, 470 + dy, alpha=a4)
            composite_alpha(frame, e["cta_badges"], cx - e["cta_badges"].width // 2, 560 + dy, alpha=a4)
            composite_alpha(frame, e["cta_btn"], cx - e["cta_btn"].width // 2, 672 + dy, alpha=a4, scale=0.97 + 0.03 * ease_out_back(min(1.0, (t - 14.0) / 0.5)))
            composite_alpha(frame, e["cta_cmd"], cx - e["cta_cmd"].width // 2, 796 + dy, alpha=a4)
            composite_alpha(frame, e["cta_url"], cx - e["cta_url"].width // 2, 886 + dy, alpha=a4)

    # Bottom subtle progress bar
    prog = max(0.0, min(1.0, t / DURATION_SEC))
    pd = ImageDraw.Draw(frame)
    bar_h = 8 if is_vert else 6
    pd.rectangle([0, h - bar_h, w, h], fill=(255, 255, 255, 28))
    pd.rectangle([0, h - bar_h, int(w * prog), h], fill=ACCENT_CYAN + (225,))

    return frame.convert("RGB")


def encode_video(topic: PromoTopic, assets: dict, w: int, h: int, suffix: str, audio_wav: Path) -> Path:
    out_mp4 = OUT_DIR / f"{topic.slug}_{suffix}.mp4"
    log_path = LOGS_DIR / f"{topic.slug}_{suffix}.log"
    elements = build_scene_elements(topic, assets, w, h)

    cmd = [
        "ffmpeg", "-y",
        "-f", "rawvideo",
        "-vcodec", "rawvideo",
        "-pix_fmt", "rgb24",
        "-s", f"{w}x{h}",
        "-r", str(FPS),
        "-i", "-",
        "-i", str(audio_wav),
        "-c:v", "libx264",
        "-preset", "medium",
        "-crf", "20",
        "-pix_fmt", "yuv420p",
        "-movflags", "+faststart",
        "-c:a", "aac",
        "-b:a", "128k",
        "-shortest",
        str(out_mp4),
    ]

    sample_frames = {int(FPS * 1.4): "hook", int(FPS * 10.6): "fix", int(FPS * 15.8): "cta"}

    # CRITICAL: redirect stdout & stderr to a file to prevent Windows PIPE deadlock
    with open(log_path, "wb") as log_f:
        proc = subprocess.Popen(cmd, stdin=subprocess.PIPE, stdout=log_f, stderr=log_f)
        try:
            assert proc.stdin is not None
            for i in range(TOTAL_FRAMES):
                t = i / FPS
                img = render_frame(t, topic, elements, w, h)
                proc.stdin.write(img.tobytes())
                if i in sample_frames:
                    tag = sample_frames[i]
                    sample_path = SAMPLES_DIR / f"{topic.slug}_{suffix}_{tag}.jpg"
                    img.resize((w // 2, h // 2), Image.Resampling.LANCZOS).save(sample_path, quality=90)
                    # Also save crisp poster for guide pages from 16:9 fix frame
                    if suffix == "16x9" and tag == "fix":
                        img.resize((960, 540), Image.Resampling.LANCZOS).save(
                            SITE_ASSETS_DIR / f"poster-0{topic.poster_index}.jpg", quality=88, optimize=True
                        )
            proc.stdin.close()
            rc = proc.wait()
        except Exception:
            proc.kill()
            proc.wait()
            raise

    if rc != 0:
        raise RuntimeError(f"ffmpeg failed (rc={rc}) for {out_mp4.name}. Check log: {log_path}")

    size_mb = out_mp4.stat().st_size / (1024 * 1024)
    print(f"[OK] {out_mp4.name} ({w}x{h}, {DURATION_SEC:.0f}s, {size_mb:.2f} MB)")
    return out_mp4


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    LOGS_DIR.mkdir(parents=True, exist_ok=True)
    SAMPLES_DIR.mkdir(parents=True, exist_ok=True)
    SITE_ASSETS_DIR.mkdir(parents=True, exist_ok=True)

    print("Preparing clean UI crops & web assets...")
    assets = prepare_assets()

    with tempfile.TemporaryDirectory() as tmp:
        audio_wav = Path(tmp) / "ambient_bed.wav"
        synthesize_audio(audio_wav, duration=DURATION_SEC)
        print(f"Synthesized subtle audio bed: {audio_wav}")

        for topic in TOPICS:
            encode_video(topic, assets, 1920, 1080, "16x9", audio_wav)
            encode_video(topic, assets, 1080, 1920, "9x16", audio_wav)

    print("Done! All 8 MP4 promo videos, sample frames, and web assets rendered.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
