#!/usr/bin/env python3
"""Pure stdlib PNG asset generator for RA (Solar Aperture · Ultraviolet Voltage).

Generates all required Xbox UWP tile, logo, and splash screen PNGs without
requiring Pillow or any external image libraries.

Design language:
  - Ink Navy base (#171C2C) with deep vignette (#0E121E) and elevated core (#1F263D)
  - Muted Indigo (#45465F) broken orbital solar aperture ring + corner calibration ticks
  - Toxic Chartreuse (#B5FF00) upper eclipse arc, cantilevered diagonal monolith, and solar core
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

# Official Ultraviolet Voltage palette
INK_VOID = (14, 18, 30)          # #0E121E deep vignette
INK_NAVY = (23, 28, 44)          # #171C2C primary quiet base
INK_CORE = (31, 38, 61)          # #1F263D subtle radial elevation
MUTED_INDIGO = (69, 70, 95)      # #45465F secondary quiet structural ring
INDIGO_LIGHT = (104, 107, 145)   # #686B91 calibration ticks & rim hint
TOXIC_VOLT = (181, 255, 0)       # #B5FF00 dominant signature accent
VOLT_GLOW = (150, 224, 0)        # controlled halo tint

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


def _blend(
    dst: tuple[float, float, float],
    src: tuple[int, int, int],
    alpha: float,
) -> tuple[float, float, float]:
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


def _angle_diff(a: float, b: float) -> float:
    """Smallest signed angular distance in radians [-pi, pi]."""
    d = (a - b + math.pi) % (2.0 * math.pi) - math.pi
    return d


def _render_asset(width: int, height: int, draw_frame: bool) -> bytes:
    cx = (width - 1) * 0.5
    cy = (height - 1) * 0.5
    min_dim = float(min(width, height))
    aa = max(1.0, min_dim * 0.009)
    if min_dim <= 32:
        aa = 0.9

    max_r = math.hypot(width * 0.52, height * 0.52)

    # Solar Aperture geometry scaled proportionally
    outer_r = min_dim * 0.295
    outer_w = max(1.4, min_dim * 0.030)

    arc_r = min_dim * 0.215
    arc_w = max(1.5, min_dim * 0.034)

    # Cantilevered diagonal monolith ascending lower-left -> upper-right (RA ray)
    m_x1, m_y1 = -min_dim * 0.215, min_dim * 0.220
    m_x2, m_y2 = min_dim * 0.095, -min_dim * 0.145
    monolith_w = max(1.6, min_dim * 0.056)

    # Crisp centered solar core dot
    core_x, core_y = min_dim * 0.020, -min_dim * 0.015
    core_r = max(1.6, min_dim * 0.052)

    # Subtle architectural calibration frame (large tiles & splash only)
    frame_hw = width * 0.43 if width > height * 1.4 else min_dim * 0.41
    frame_hh = min_dim * 0.40
    tick_len = min_dim * 0.055
    tick_w = max(1.0, min_dim * 0.008)

    rows = bytearray()
    for y in range(height):
        rows.append(0)  # PNG filter type: None
        dy = y - cy
        for x in range(width):
            dx = x - cx
            dist = math.hypot(dx, dy)
            angle = math.atan2(dy, dx)

            # Deep Ink Navy architectural gradient + controlled vignette
            r_norm = _clamp(dist / max_r)
            if r_norm < 0.45:
                t = r_norm / 0.45
                col = (
                    _lerp(INK_CORE[0], INK_NAVY[0], t),
                    _lerp(INK_CORE[1], INK_NAVY[1], t),
                    _lerp(INK_CORE[2], INK_NAVY[2], t),
                )
            else:
                t = _clamp((r_norm - 0.45) / 0.55)
                col = (
                    _lerp(INK_NAVY[0], INK_VOID[0], t * t),
                    _lerp(INK_NAVY[1], INK_VOID[1], t * t),
                    _lerp(INK_NAVY[2], INK_VOID[2], t * t),
                )

            # Subtle directional solar light wash from upper-left
            sun_wash = _clamp(1.0 - math.hypot(dx + min_dim * 0.14, dy + min_dim * 0.18) / (min_dim * 0.72))
            if sun_wash > 0.0:
                col = _blend(col, MUTED_INDIGO, sun_wash * sun_wash * 0.18)

            # Corner calibration ticks on wide/large assets
            if draw_frame:
                adx = abs(dx)
                ady = abs(dy)
                near_h_edge = abs(ady - frame_hh)
                near_v_edge = abs(adx - frame_hw)
                in_h_tick = (frame_hw - tick_len) <= adx <= frame_hw + tick_w
                in_v_tick = (frame_hh - tick_len) <= ady <= frame_hh + tick_w
                if in_h_tick and near_h_edge < tick_w + aa:
                    a_tick = _clamp((tick_w * 0.5 + aa * 0.5 - near_h_edge) / aa)
                    col = _blend(col, INDIGO_LIGHT, a_tick * 0.55)
                if in_v_tick and near_v_edge < tick_w + aa:
                    a_tick = _clamp((tick_w * 0.5 + aa * 0.5 - near_v_edge) / aa)
                    col = _blend(col, INDIGO_LIGHT, a_tick * 0.55)

            # 1) Muted Indigo broken orbital aperture ring (aperture gap at upper-right ~ -42 deg)
            ring_dist = abs(dist - outer_r)
            gap_center = -0.73  # ~ -42 deg
            gap_half = 0.52     # ~ 60 deg clean opening
            ang_to_gap = abs(_angle_diff(angle, gap_center))
            if ring_dist < outer_w + aa and ang_to_gap > gap_half - 0.08:
                radial_a = _clamp((outer_w * 0.5 + aa * 0.5 - ring_dist) / aa)
                gap_fade = _clamp((ang_to_gap - (gap_half - 0.04)) / 0.10)
                col = _blend(col, MUTED_INDIGO, radial_a * gap_fade * 0.96)

            # 2) Subtle inner zenith rim line (ultra-thin architectural precision ring)
            inner_rim = abs(dist - (outer_r * 0.72))
            if min_dim >= 48 and inner_rim < 1.2:
                rim_a = _clamp((0.65 - inner_rim) / 0.9) * 0.22
                col = _blend(col, INDIGO_LIGHT, rim_a)

            # 3) Toxic Chartreuse upper eclipse crescent arc (centered at top-left zenith ~ -2.0 rad)
            eclipse_center = -1.96
            eclipse_half = 0.88
            ang_to_arc = abs(_angle_diff(angle, eclipse_center))
            arc_dist = abs(dist - arc_r)
            if arc_dist < arc_w + aa * 2.5 and ang_to_arc < eclipse_half + 0.12:
                # Restrained solar aura strictly along the eclipse arc
                aura = _clamp(1.0 - arc_dist / (arc_w * 2.6)) * _clamp(1.0 - ang_to_arc / (eclipse_half + 0.1))
                col = _blend(col, VOLT_GLOW, aura * 0.14)
                arc_a = _clamp((arc_w * 0.5 + aa * 0.5 - arc_dist) / aa)
                end_a = _clamp((eclipse_half - ang_to_arc) / 0.09 + 0.5)
                if arc_a > 0.0 and end_a > 0.0:
                    col = _blend(col, TOXIC_VOLT, arc_a * end_a)

            # 4) Cantilevered diagonal monolith bar (Ink Navy beveled shadow + Toxic Chartreuse face)
            d_shadow = _seg_dist(dx - min_dim * 0.008, dy - min_dim * 0.012, m_x1, m_y1, m_x2, m_y2)
            a_shadow = _clamp((monolith_w * 0.5 + aa - d_shadow) / (aa * 1.4)) * 0.55
            if a_shadow > 0.0:
                col = _blend(col, INK_VOID, a_shadow)

            d_mono = _seg_dist(dx, dy, m_x1, m_y1, m_x2, m_y2)
            a_mono = _clamp((monolith_w * 0.5 + aa * 0.5 - d_mono) / aa)
            # Clean diagonal bevel cut: fade top cleanly into the aperture gap
            if a_mono > 0.0:
                col = _blend(col, TOXIC_VOLT, a_mono)

            # 5) Dark optical cutout separating solar core from monolith for crisp legibility
            d_core = math.hypot(dx - core_x, dy - core_y)
            cut_r = core_r * 1.58
            if d_core < cut_r + aa:
                a_cut = _clamp((cut_r + aa * 0.5 - d_core) / aa)
                col = _blend(col, INK_NAVY, a_cut * 0.96)

            # 6) Luminous Toxic Chartreuse solar core
            if d_core < core_r * 2.8:
                core_halo = _clamp(1.0 - d_core / (core_r * 2.8)) * 0.20
                col = _blend(col, VOLT_GLOW, core_halo)
            if d_core < core_r + aa:
                a_core = _clamp((core_r + aa * 0.5 - d_core) / aa)
                col = _blend(col, TOXIC_VOLT, a_core)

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
        print(f"Generated RA Solar Aperture {filename} ({w}x{h}) -> {out_path.stat().st_size} bytes")


if __name__ == "__main__":
    main()
