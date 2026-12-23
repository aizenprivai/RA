# Design System — Xenon Cockpit (2 Quiet + 1 Loud)

> Calm, architectural, precision-instrument UI built natively for Xbox Series S / X around a strict **2 Quiet Colors + 1 Loud Color** design language.

## 1. Color Hierarchy

| Role | Token | Hex / Value | Usage |
| :--- | :--- | :--- | :--- |
| **Quiet 1 — Deep Obsidian** | `XenonBgBaseBrush` / `Panel` / `Elevated` | `#0B0D12` / `#11141C` / `#171B26` | Canvas, rails, bars, modals |
| **Quiet 2 — Cool Mist & Slate** | `XenonTextPrimary` / `Secondary` / `Muted` | `#E6EAF2` / `#8F99AD` / `#586174` | Typography, standby pills, hairline dividers |
| **Loud 1 — Electric Xenon Blue** | `XenonAccentBlueBrush` | `#38A1FF` | **Sole decorative accent**: `XYFocus`, Horizon Synchrone, active rail/tab, primary CTAs, `neofetch` prism |
| **Hairlines** | `XenonBorderSubtle` / `Strong` | `#14FFFFFF` / `#24FFFFFF` | 1px refined structural borders |
| **Safety only (never decorative)** | `XenonWarning` / `XenonDanger` | `#E0A458` / `#E05A66` | Recovery/warning notices & destructive Delete buttons |

### Code Studio Syntax Hierarchy
- Keywords: `#38A1FF` (Loud 1)
- Types: `#8CC7FF` (Soft tint of Loud 1)
- Strings: `#D0D8E8` (Bright Quiet 2)
- Numbers: `#FFFFFF` (High-contrast ink)
- Comments: `#586174` (Muted Quiet 2)
- Punctuation: `#8F99AD` (Secondary Quiet 2)

## 2. Surfaces & Motion

- **Translucency**: Controlled UWP `AcrylicBrush` on top bar, left rail, and overlays (with solid `#11141C` / `#171B26` fallback toggle in Settings).
- **Motion**: Calm, lightweight native XAML `Storyboard` animations currently (target transitions: 120–180ms ease-out; frame-pacing profiling happens in Phase 8 without unverified FPS claims).
- **Discreet Agent Pills**: Monochrome quiet obsidian/slate pills (`Arch`, `Dev`, `Rev`) kept idle/standby until Phase 4 actually runs live agent tasks.
- **Horizon Synchrone**: 2px top telemetry ribbon reflecting real app states (calm blue idle/active/confirmed, muted amber recovery/warning).

## 3. Typography

- **UI Font**: `Segoe UI Variable`, `Segoe UI` (clean legibility at TV viewing distance and monitor range).
- **Monospace Font**: `Cascadia Code`, `Consolas` (Code Studio and Internal Terminal).
- **Icons**: Thin geometric vector glyphs (`Segoe MDL2 Assets`). Zero emoji icons.

## 4. Input Mapping

| Xbox Controller | Keyboard | Action |
| :--- | :--- | :--- |
| Left Stick / D-Pad | Arrow Keys / Tab | `XYFocus` navigation / scroll |
| `A` | `Enter` | Activate / engage `RichEditBox` / confirm |
| `B` | `Esc` | Back / disengage / close overlay / exit Zen |
| `LB` / `RB` | — | Cycle 9 main sections |
| `Y` | `Ctrl+K` | Command palette |
| `Menu` | `Ctrl+M` | Radial quick-actions menu |
| `LT + RT` | `Ctrl+Shift+Z` | Toggle **Cockpit Zen** mode |
| — | `Ctrl+B` | Toggle right context panel |
| — | `Ctrl+S` | Save active file (atomic + checkpoint) |

## 5. Localization

- Complete **French (`fr-FR`)** and **English (`en-US`)** resource parity enforced automatically by `scripts/verify_repo.py`.
