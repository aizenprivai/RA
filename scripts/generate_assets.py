#!/usr/bin/env python3
"""Pure stdlib PNG asset generator for XENON Studio (Xenon Cockpit identity).

Generates all required Xbox UWP tile, logo, and splash screen PNGs without
requiring Pillow or any external image libraries.
"""

from __future__ import annotations

import math
import pathlib
import struct
import zlib

ASSETS_DIR = (
    pathlib.Path(__file__).resolve().parent.parent
    / "src"
    / "UI"
    / "XenonStudio.Xbox"
    / "Assets"
)

# Xenon Cockpit palette — strict 2 Quiet + 1 Loud
BG_BASE = (11, 13, 18)        # Quiet 1: Obsidian #0B0D12
BG_CENTER = (23, 27, 38)      # Quiet 1 elevated: #171B26
BORDER_SUBTLE = (46, 54, 72)  # Quiet 2 hairline
ACCENT_BLUE = (56, 161, 255)  # Loud 1: Electric Xenon Blue #38A1FF
ACCENT_VIOLET = (143, 153, 173) # Quiet 2: Cool Mist/Slate #8F99AD

TARGETS: list[tuple[str, int, int, bool]] = [
    ("Square44x44Logo.scale-200.png", 88, 88, False),
    ("Square44x44Logo.targetsize-24_altform-unplated.png", 24, 24, False),
    ("Square150x150Logo.scale-200.png", 300, 300, True),
    ("Wide310x150Logo.scale-200.png", 620, 300, True),
    ("SplashScreen.scale-200.png", 1240, 600, True),
    ("StoreLogo.png", 50, 50, False),
    ("LockScreenLogo.scale-200.png", 48, 48, False),
]


def _clamp(val: float, lo: float = 0.0, hi: float = 1.0) -> float:
    return lo if val < lo else (hi if val > hi else val)


def _lerp(a: float, b: float, t: float) -> float:
    return a + (b - a) * t


def _blend(dst: tuple[float, float, float], src: tuple[int, int, int], alpha: float) -> tuple[float, float, float]:
    a = _clamp(alpha)
    return (
        _lerp(dst[0], src[0], a),
        _lerp(dst[1], src[1], a),
        _lerp(dst[2], src[2], a),
    )


def _seg_dist(px: float, py: float, x1: float, y1: float, x2: float, y2: float) -> float:
    dx = x2 - x1
    dy = y2 - y1
    denom = dx * dx + dy * dy
    if denom == 0.0:
        return math.hypot(px - x1, py - y1)
    t = _clamp(((px - x1) * dx + (py - y1) * dy) / denom)
    return math.hypot(px - (x1 + t * dx), py - (y1 + t * dy))


def _render_asset(width: int, height: int, draw_frame: bool) -> bytes:
    cx = (width - 1) * 0.5
    cy = (height - 1) * 0.5
    min_dim = float(min(width, height))
    arm = min_dim * 0.24
    stroke = max(1.6, min_dim * 0.055)
    aa = 1.25
    max_r = math.hypot(width * 0.55, height * 0.55)

    # Outer geometric frame (for larger tiles and splash screen)
    frame_half_w = min_dim * 0.36
    frame_half_h = min_dim * 0.36
    frame_thickness = max(1.0, min_dim * 0.012)

    rows = bytearray()
    for y in range(height):
        rows.append(0)  # PNG filter type: None
        dy = y - cy
        for x in range(width):
            dx = x - cx
            dist_center = math.hypot(dx, dy)
            vignette = _clamp(1.0 - dist_center / max_r)
            glow = vignette * vignette * 0.72
            col = (
                _lerp(BG_BASE[0], BG_CENTER[0], glow),
                _lerp(BG_BASE[1], BG_CENTER[1], glow),
                _lerp(BG_BASE[2], BG_CENTER[2], glow),
            )

            # Subtle precision outer square reticle
            if draw_frame:
                rx = abs(dx) - frame_half_w
                ry = abs(dy) - frame_half_h
                box_sdf = abs(max(rx, ry)) if (rx > 0 or ry > 0) else abs(max(rx, ry))
                if abs(dx) <= frame_half_w + frame_thickness + aa and abs(dy) <= frame_half_h + frame_thickness + aa:
                    edge_a = _clamp((frame_thickness + aa * 0.5 - box_sdf) / aa)
                    # Emphasize corners slightly for cockpit feel
                    corner = _clamp((abs(dx) + abs(dy)) / (frame_half_w + frame_half_h) - 0.35)
                    col = _blend(col, BORDER_SUBTLE, edge_a * (0.35 + 0.55 * corner))

            # Diagonal 1 (top-left -> bottom-right): Electric blue -> spectral violet
            d1 = _seg_dist(dx, dy, -arm, -arm, arm, arm)
            # Diagonal 2 (bottom-left -> top-right): Spectral violet -> electric blue
            d2 = _seg_dist(dx, dy, -arm, arm, arm, -arm)

            t1 = _clamp((dx + dy) / (4.0 * arm) + 0.5)
            c1 = (
                int(_lerp(ACCENT_BLUE[0], ACCENT_VIOLET[0], t1)),
                int(_lerp(ACCENT_BLUE[1], ACCENT_VIOLET[1], t1)),
                int(_lerp(ACCENT_BLUE[2], ACCENT_VIOLET[2], t1)),
            )
            a1 = _clamp((stroke * 0.5 + aa * 0.5 - d1) / aa)

            t2 = _clamp((dx - dy) / (4.0 * arm) + 0.5)
            c2 = (
                int(_lerp(ACCENT_VIOLET[0], ACCENT_BLUE[0], t2)),
                int(_lerp(ACCENT_VIOLET[1], ACCENT_BLUE[1], t2)),
                int(_lerp(ACCENT_VIOLET[2], ACCENT_BLUE[2], t2)),
            )
            a2 = _clamp((stroke * 0.5 + aa * 0.5 - d2) / aa)

            # Controlled subtle aura around the X glyph (never neon-cheesy)
            halo = _clamp(1.0 - min(d1, d2) / (stroke * 2.8)) * 0.14
            if halo > 0.0:
                col = _blend(col, c1 if d1 < d2 else c2, halo)

            if a1 > 0.0:
                col = _blend(col, c1, a1)
            if a2 > 0.0:
                col = _blend(col, c2, a2)

            rows.append(int(_clamp(col[0], 0, 255)))
            rows.append(int(_clamp(col[1], 0, 255)))
            rows.append(int(_clamp(col[2], 0, 255)))
            rows.append(255)

    return _encode_png(width, height, bytes(rows))


def _png_chunk(chunk_type: bytes, data: bytes) -> bytes:
    crc = zlib.crc32(chunk_type + data) & 0xFFFFFFFF
    return struct.pack(">I", len(data)) + chunk_type + data + struct.pack(">I", crc)


def _encode_png(width: int, height: int, rgba_rows: bytes) -> bytes:
    ihdr = struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)  # 8-bit RGBA
    idat = zlib.compress(rgba_rows, level=9)
    return (
        b"\x89PNG\r\n\x1a\n"
        + _png_chunk(b"IHDR", ihdr)
        + _png_chunk(b"IDAT", idat)
        + _png_chunk(b"IEND", b"")
    )


def main() -> None:
    ASSETS_DIR.mkdir(parents=True, exist_ok=True)
    for filename, w, h, draw_frame in TARGETS:
        out_path = ASSETS_DIR / filename
        out_path.write_bytes(_render_asset(w, h, draw_frame))
        print(f"Generated {filename} ({w}x{h}) -> {out_path.stat().st_size} bytes")


if __name__ == "__main__":
    main()
