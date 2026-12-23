# Design System — RA · ULTRAVIOLET VOLTAGE (`v0.4.0`)

> Original architectural software identity designed natively for Xbox Series S / X — combining **Solar Aperture** geometric symbolism, machined dark depth, and a disciplined **70 / 20 / 10** palette.

## 1. Brand Emblem — RA Solar Aperture

- **Concept**: Abstract solar aperture combining a broken **Muted Indigo** orbital ring (open toward the upper-right zenith), a **Toxic Chartreuse** upper eclipse crescent, a cantilevered diagonal ray monolith, and a centered optical-cut solar core.
- **No clichés**: No pyramids, pharaohs, hieroglyphics, or purple-pink gradients.
- **Delivered Assets**:
  - 7 pure-stdlib generated PNGs in `src/UI/XenonStudio.Xbox/Assets/` (via `scripts/generate_assets.py`).
  - Inline vector XAML marks in `MainPage.xaml` (26px header mark + 54px Chat Mode launch mark).

## 2. Color System — ULTRAVIOLET VOLTAGE (70 / 20 / 10)

| Tier | Name | Hex | Role |
| :--- | :--- | :--- | :--- |
| **70% Primary Quiet** | **Ink Navy** | `#171C2C` *(void `#0E121E`, elevated `#262D45`)* | Main backgrounds, canvas, recessed code/terminal wells |
| **20% Secondary Quiet** | **Muted Indigo** | `#45465F` *(surface `#2C3048`)* | Secondary panels, bezels, structural borders, inactive beacons |
| **10% Dominant Signature** | **Toxic Chartreuse** | `#B5FF00` *(ink `#0D1119`)* | Primary CTAs, active mode/tab bar, `XYFocus` laser, live agent beacon, logo focal elements |
| **Typography Ink** | Cool White / Slate | `#F2F4F8` / `#A8AEC4` / `#767C96` | Primary prose, labels, metadata |
| **Semantic Status** | Emerald / Amber / Coral / Sky | `#4CE68A` / `#FFB84D` / `#FF5470` / `#8EC5FF` | Strictly real status feedback only |

### Code Syntax Grammar
- Keywords: `#B5FF00` (Toxic Chartreuse)
- Types: `#8EC5FF` (Ice Blue)
- Strings: `#E8E2B8` (Warm Parchment)
- Numbers: `#FFFFFF` (Pure White)
- Comments: `#6D7391` (Muted Indigo Slate)
- Punctuation: `#A8AEC4` (Cool Slate)

## 3. Typography & Materials

- **Display Font (`RaDisplayFont`)**: `Bahnschrift, Segoe UI`
- **Body Font (`RaBodyFont`)**: `Segoe UI Variable Text, Segoe UI`
- **Mono Font (`RaMonoFont`)**: `Cascadia Mono, Consolas, Courier New`
- **Materials (UWP `10.0.17763+` safe — zero `ThemeShadow`, zero `WebView2`)**:
  - `RaSolarWashBrush` (+ Ok/Warn/Error state washes for **Horizon Synchrone**)
  - `RaAnodizedSurfaceBrush` + `RaSpecularRimBrush` (machined panel tops)
  - `RaRecessedRimBrush` + `RaVoidBrush` (code, terminal, DAG cavities)
  - `RaRailAcrylicBrush` / `RaOverlayAcrylicBrush` (with Ink Navy fallback)

## 4. Interaction Model — Two Unified Modes

1. **Chat Mode (default launch)**:
   - Opens directly onto atmospheric negative space + **RA Solar Aperture** + **`"Que construisons-nous ?"`** + minimal composer.
   - Single **`+`** inline drawer houses attachment toggle, Agent selector, Permission posture, Rust prompt templates, and quick jumps.
   - Editorial message stream renders prose + recessed code wells with inline **`Copier`** & **`Diff`** buttons.
   - Collapsible left **Sessions** sidebar and collapsible right **Artifact & Tool Sheet**.
2. **Professional Mode**:
   - 8 unified domains sharing identical state: `Projets`, `Code`, `Terminal`, `Agents`, `GitHub`, `Fournisseurs IA`, `Console & Build`, `Paramètres`.

## 5. Controller & Keyboard Mapping

| Xbox Controller | Keyboard | Action |
| :--- | :--- | :--- |
| Left Stick / D-Pad | Arrow Keys / Tab | `XYFocus` navigation (`#B5FF00` focus laser) |
| `A` | `Enter` | Confirm / send / engage `RichEditBox` |
| `B` | `Esc` | Close overlay, `+` drawer, Find bar, or exit Zen |
| `LB` / `RB` | — | Switch Chat → Pro, cycle 8 Pro domains |
| `Y` | `Ctrl+K` | Universal Command Palette |
| `Menu` | `Alt+R` | Radial quick actions |
| `View` | `Ctrl+B` | Toggle Sessions sidebar |
| `LT + RT` | `Ctrl+Shift+Z` | Toggle Zen full-screen mode |
| — | `Ctrl+S` | Save active file (atomic + SHA-256 checkpoint) |

## 6. Adjustable Information Density

- **TV** (208px Pro rail, 14px mono)
- **Studio** (188px Pro rail, 13px mono)
- **Compact** (168px Pro rail, 12px mono)
