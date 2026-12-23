#!/usr/bin/env python3
"""Pure stdlib PNG asset generator for RA — Smoked Glass Observatory App Icon.

Generates all required Xbox UWP tile, logo, and splash screen PNGs without
requiring Pillow or any external image libraries.

Design language:
  - Deep Ink Navy obsidian glass backdrop (#0E121E -> #171C2C)
  - Elevated smoked-glass squircle monolith with crisp Muted Indigo (#45465F)
    specular bevel and subtle upper-left optical reflection
  - Bold geometric "RA" architectural monogram in crisp lunar white (#F2F4F8)
    intersected by a signature Toxic Chartreuse (#B5FF00) solar aperture slash
    and precision zenith prism dot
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

# Official Smoked Glass Observatory palette
INK_VOID = (11, 14, 24)          # #0B0E18 deep atmospheric base
INK_NAVY = (23, 28, 44)          # #171C2C primary quiet navy
GLASS_TOP = (38, 44, 70)         # #262C46 smoked glass top sheen
GLASS_BOT = (18, 22, 36)         # #121624 smoked glass lower depth
MUTED_INDIGO = (69, 70, 95)      # #45465F structural glass rim
SPECULAR_RIM = (138, 142, 184)   # #8A8EB8 subtle top-left optical rim
LUNAR_WHITE = (242, 244, 248)    # #F2F4F8 crisp geometric monogram
TOXIC_VOLT = (181, 255, 0)       # #B5FF00 signature chartreuse accent
VOLT_GLOW = (156, 232, 0)        # restrained optical glow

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


def _sd_round_box(px: float, py: float, bx: float, by: float, r: float) -> float:
    qx = abs(px) - bx + r
    qy = abs(py) - by + r
    return math.hypot(max(qx, 0.0), max(qy, 0.0)) + min(max(qx, qy), 0.0) - r


def _seg_dist(px: float, py: float, x1: float, y1: float, x2: float, y2: float) -> float:
    dx = x2 - x1
    dy = y2 - y1
    denom = dx * dx + dy * dy
    if denom == 0.0:
        return math.hypot(px - x1, py - y1)
    t = _clamp(((px - x1) * dx + (py - y1) * dy) / denom)
    return math.hypot(px - (x1 + t * dx), py - (y1 + t * dy))


def _arc_dist(px: float, py: float, cx: float, cy: float, r: float, a_min: float, a_max: float) -> float:
    dx = px - cx
    dy = py - cy
    ang = math.atan2(dy, dx)
    if a_min <= ang <= a_max:
        return abs(math.hypot(dx, dy) - r)
    x1, y1 = cx + r * math.cos(a_min), cy + r * math.sin(a_min)
    x2, y2 = cx + r * math.cos(a_max), cy + r * math.sin(a_max)
    return min(math.hypot(px - x1, py - y1), math.hypot(px - x2, py - y2))


def _render_asset(width: int, height: int, is_large: bool) -> bytes:
    cx = (width - 1) * 0.5
    cy = (height - 1) * 0.5
    min_dim = float(min(width, height))
    aa = max(0.85, min_dim * 0.008)
    max_r = math.hypot(width * 0.54, height * 0.54)

    # Smoked glass squircle emblem box
    emblem_half = min_dim * (0.37 if is_large else 0.43)
    emblem_rad = emblem_half * 0.44
    rim_w = max(1.1, min_dim * 0.014)

    # Normalized unit scale for the geometric "RA" monogram inside the squircle
    u = emblem_half * 0.56
    stroke = max(1.45, u * 0.205)

    # "R" geometry (left side: x in [-1.12u .. -0.16u], y in [-0.66u .. +0.66u])
    rx_l = -1.04 * u
    rx_m = -0.52 * u
    ry_t = -0.60 * u
    ry_m = 0.02 * u
    ry_b = 0.62 * u
    r_bowl_r = (ry_m - ry_t) * 0.5
    r_bowl_cy = (ry_t + ry_m) * 0.5
    r_leg_x2 = -0.18 * u

    # "A" geometry (right side: apex at (+0.58u, -0.60u), base legs at (+0.08u..+1.08u, +0.62u))
    ax_top = 0.58 * u
    ax_l = 0.08 * u
    ax_r = 1.08 * u
    ay_t = -0.60 * u
    ay_b = 0.62 * u

    # Signature Toxic Chartreuse diagonal solar slash & zenith dot
    slash_x1, slash_y1 = 0.25 * u, 0.22 * u
    slash_x2, slash_y2 = 0.90 * u, 0.22 * u
    slash_w = max(1.3, stroke * 0.88)

    dot_x, dot_y = 0.96 * u, -0.56 * u
    dot_r = max(1.3, u * 0.145)

    rows = bytearray()
    for y in range(height):
        rows.append(0)
        dy = y - cy
        for x in range(width):
            dx = x - cx
            dist = math.hypot(dx, dy)

            # 1) Atmospheric Ink Navy observatory background
            r_norm = _clamp(dist / max_r)
            col = (
                _lerp(INK_NAVY[0], INK_VOID[0], r_norm * r_norm),
                _lerp(INK_NAVY[1], INK_VOID[1], r_norm * r_norm),
                _lerp(INK_NAVY[2], INK_VOID[2], r_norm * r_norm),
            )

            # Subtle upper-left indigo horizon wash + restrained chartreuse corner aura
            indigo_wash = _clamp(1.0 - math.hypot(dx + min_dim * 0.22, dy + min_dim * 0.26) / (min_dim * 0.85))
            if indigo_wash > 0.0:
                col = _blend(col, MUTED_INDIGO, indigo_wash * indigo_wash * 0.24)
            volt_wash = _clamp(1.0 - math.hypot(dx - min_dim * 0.22, dy + min_dim * 0.20) / (min_dim * 0.55))
            if volt_wash > 0.0:
                col = _blend(col, VOLT_GLOW, volt_wash * volt_wash * 0.08)

            # 2) Smoked-glass squircle chassis (elevation shadow + glass fill + optical specular rim)
            sd_shadow = _sd_round_box(dx, dy - min_dim * 0.022, emblem_half, emblem_half, emblem_rad)
            if sd_shadow < min_dim * 0.09:
                sh_a = _clamp(1.0 - max(sd_shadow, 0.0) / (min_dim * 0.09))
                col = _blend(col, INK_VOID, sh_a * sh_a * 0.62)

            sd_box = _sd_round_box(dx, dy, emblem_half, emblem_half, emblem_rad)
            if sd_box < aa:
                in_box = _clamp((aa * 0.5 - sd_box) / aa)
                # Vertical smoked-glass gradient + diagonal top-left sheen
                gy = _clamp((dy + emblem_half) / (2.0 * emblem_half))
                glass_c = (
                    _lerp(GLASS_TOP[0], GLASS_BOT[0], gy),
                    _lerp(GLASS_TOP[1], GLASS_BOT[1], gy),
                    _lerp(GLASS_TOP[2], GLASS_BOT[2], gy),
                )
                sheen = _clamp(1.0 - ((dx + emblem_half) + (dy + emblem_half)) / (emblem_half * 1.65))
                if sheen > 0.0:
                    glass_c = _blend(glass_c, SPECULAR_RIM, sheen * sheen * 0.14)
                col = (
                    _lerp(col[0], glass_c[0], in_box),
                    _lerp(col[1], glass_c[1], in_box),
                    _lerp(col[2], glass_c[2], in_box),
                )

            # Specular glass rim around the squircle (brighter on top-left, subtle chartreuse highlight on top-right)
            rim_d = abs(sd_box)
            if rim_d < rim_w + aa:
                rim_a = _clamp((rim_w * 0.5 + aa * 0.5 - rim_d) / aa)
                diag = _clamp((-(dx + dy)) / (emblem_half * 1.4) * 0.5 + 0.5)
                rim_col = (
                    int(_lerp(MUTED_INDIGO[0], SPECULAR_RIM[0], diag)),
                    int(_lerp(MUTED_INDIGO[1], SPECULAR_RIM[1], diag)),
                    int(_lerp(MUTED_INDIGO[2], SPECULAR_RIM[2], diag)),
                )
                col = _blend(col, rim_col, rim_a * 0.85)
                # Subtle chartreuse glint near top-right corner of the rim
                glint = _clamp(1.0 - math.hypot(dx - emblem_half * 0.72, dy + emblem_half * 0.72) / (emblem_half * 0.65))
                if glint > 0.0:
                    col = _blend(col, TOXIC_VOLT, rim_a * glint * glint * 0.75)

            # 3) Geometric "RA" monogram (crisp Lunar White)
            d_r_stem = _seg_dist(dx, dy, rx_l, ry_t, rx_l, ry_b)
            d_r_top = _seg_dist(dx, dy, rx_l, ry_t, rx_m, ry_t)
            d_r_mid = _seg_dist(dx, dy, rx_l, ry_m, rx_m, ry_m)
            d_r_arc = _arc_dist(dx, dy, rx_m, r_bowl_cy, r_bowl_r, -math.pi * 0.5, math.pi * 0.5)
            d_r_leg = _seg_dist(dx, dy, rx_m + r_bowl_r * 0.15, ry_m + stroke * 0.1, r_leg_x2, ry_b)

            d_a_left = _seg_dist(dx, dy, ax_top, ay_t, ax_l, ay_b)
            d_a_right = _seg_dist(dx, dy, ax_top, ay_t, ax_r, ay_b)

            d_mono = min(d_r_stem, d_r_top, d_r_mid, d_r_arc, d_r_leg, d_a_left, d_a_right)
            if d_mono < stroke * 0.5 + aa:
                a_mono = _clamp((stroke * 0.5 + aa * 0.5 - d_mono) / aa)
                col = _blend(col, LUNAR_WHITE, a_mono)

            # 4) Signature Toxic Chartreuse crossbar on "A" + zenith solar dot (with restrained optical halo)
            d_slash = _seg_dist(dx, dy, slash_x1, slash_y1, slash_x2, slash_y2)
            if d_slash < slash_w * 2.4:
                halo = _clamp(1.0 - d_slash / (slash_w * 2.4))
                col = _blend(col, VOLT_GLOW, halo * halo * 0.22)
            if d_slash < slash_w * 0.5 + aa:
                a_sl = _clamp((slash_w * 0.5 + aa * 0.5 - d_slash) / aa)
                col = _blend(col, TOXIC_VOLT, a_sl)

            d_dot = math.hypot(dx - dot_x, dy - dot_y)
            if d_dot < dot_r * 3.0:
                d_halo = _clamp(1.0 - d_dot / (dot_r * 3.0))
                col = _blend(col, VOLT_GLOW, d_halo * d_halo * 0.28)
            if d_dot < dot_r + aa:
                a_dot = _clamp((dot_r + aa * 0.5 - d_dot) / aa)
                col = _blend(col, TOXIC_VOLT, a_dot)

            rows.append(int(_clamp(col[0], 0, 255)))
            rows.append(int(_clamp(col[1], 0, 255)))
            rows.append(int(_clamp(col[2], 0, 255)))
            rows.append(255)

    return _encode_png(width, height, bytes(rows))


def _png_chunk(chunk_type: bytes, data: bytes) -> bytes:
    crc = zlib.crc32(chunk_type + data) & 0xFFFFFFFF
    return struct.pack(">I", len(data)) + chunk_type + data + struct.pack(">I", crc)


def _encode_png(width: int, height: int, rgba_rows: bytes) -> bytes:
    ihdr = struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)
    idat = zlib.compress(rgba_rows, level=9)
    return (
        b"\x89PNG\r\n\x1a\n"
        + _png_chunk(b"IHDR", ihdr)
        + _png_chunk(b"IDAT", idat)
        + _png_chunk(b"IEND", b"")
    )


def main() -> None:
    ASSETS_DIR.mkdir(parents=True, exist_ok=True)
    for filename, w, h, is_large in TARGETS:
        out_path = ASSETS_DIR / filename
        out_path.write_bytes(_render_asset(w, h, is_large))
        print(f"Generated Smoked Glass RA icon {filename} ({w}x{h}) -> {out_path.stat().st_size} bytes")


if __name__ == "__main__":
    main()
