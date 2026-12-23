# Design System — XENON Architectural Instrument (`v0.3.0`)

> Precision-instrument visual language built natively for Xbox Series S / X around **4 spatial layers** and a strict **2 Quiet Colors + 1 Loud Color** discipline — moving beyond flat UI and generic card grids using real UWP `10.0.17763+` rendering capabilities.

## 1. Four Spatial Layers

| Layer | Name | Technique (UWP `17763+`) | Where Used |
| :--- | :--- | :--- | :--- |
| **Layer 0** | **Atmospheric Horizon Wash** | Soft vertical `LinearGradientBrush` tinted dynamically by real app state (`ready` blue, `ai` violet, `ok` emerald, `warn` amber, `error` coral) behind the TopBar + 2px `HorizonRibbon` | Top edge of shell |
| **Layer 1** | **Machined Recessed Wells** | Deep obsidian cavity (`#07090E`) with dark top inner edge (`#CC000000`) and faint bottom catch (`#18FFFFFF`) | Code Studio editor, Terminal output, Diff viewers, DAG graph canvas, Mission Control telemetry strip, Observability strip |
| **Layer 2** | **Beveled Anodized Panels** | Subtle vertical gradient (`#151924 → #0F131B`) framed by a machined specular rim (`#2EFFFFFF → #0CFFFFFF`) | Side rail, TopBar preset bezel, Contextual Inspector, hardware DAG node tiles |
| **Layer 3** | **Frosted Acrylic Overlays** | `AcrylicBrush` (`TintOpacity="0.95"`, solid obsidian fallback) with crisp `#38A1FF` rim | Universal Command Palette, Radial Quick Actions menu |

*No `ThemeShadow` (requires Windows 1903/18362+) and no `WebView2` are used anywhere.*

## 2. Color Discipline (2 Quiet + 1 Loud)

| Role | Hex / Token | Usage |
| :--- | :--- | :--- |
| **Quiet 1 — Deep Obsidian** | `#07090E` / `#0B0D12` / `#11141C` / `#151924` | Wells, canvas, chassis, anodized panels |
| **Quiet 2 — Cool Mist & Slate** | `#E6EAF2` / `#9AA4B8` / `#687287` | Primary ink, labels, secondary borders, standby LEDs |
| **Loud 1 — Electric Xenon Blue** | `#38A1FF` | Active `XYFocus`, Horizon ready, active presets/tabs, primary CTAs, completed DAG signal wires |
| **Selective AI Metadata** | `#9F7AEA` (Spectral Violet) | Strictly Gemini token counts, AI request metadata, AI Horizon state |
| **Semantic Telemetry & Safety** | Emerald `#34D399` / Amber `#E0A458` / Red `#E05A66` | Strictly genuine OK states, warnings/blocked DAG edges, errors/destructive actions |

## 3. Typography & Editorial Composition

- **UI Font**: Platform sans (`Segoe UI`) — zero `Inter` default.
- **Monospace Font**: `Cascadia Mono, Consolas, Courier New` (`XenonMonoFont`).
- **Editorial Section Indexing**: Clean monospace identifiers (`01 / MISSION CONTROL` .. `11 / RÉFÉRENCE`) instead of decorative eyebrow pills.
- **Tabular Telemetry**: Monospace aligned values inside Mission Control strip and System Observability meters.

## 4. Motion & Densities

- **GPU Transitions (`CompositionEffects.cs`)**: `Windows.UI.Composition` + `ElementCompositionPreview` subtle `Opacity` + `Translation` entrance (`150–160 ms`, ease-out cubic bezier) on view switches and overlays. **No FPS claim is made without physical Xbox Series S profiling.**
- **Reduced Motion**: User toggle in Settings (`_settings.ReducedMotion`) immediately switches transitions to static zero-delay rendering.
- **Adjustable Information Density**:
  - **TV** (192px rail, comfortable salon viewing)
  - **Studio** (176px rail, balanced)
  - **Compact** (160px rail, keyboard/mouse)

## 5. AI-First Entry, Adaptive Presets & Controller Mapping

- **State 0 — Hero Entry (launch default)**: Minimal Architectural Instrument screen opening directly on the prominent centered AI composer (`HomePromptBox` receives programmatic focus on startup). Navigation rail (`☰` / `Ctrl+B` / `GamepadView`), Inspector, and 4-Preset bar remain collapsed until needed.
- **Inline Composer Controls**: Agent Mode selector, Gemini Model chip, Permission Posture chip (`Demander` / `Session` / `Lecture seule`), Project Context chip, prompt template picker, and 4 starter intent chips.
- **State 1 — Active Conversation + Progressive Tool Drawer**: Submitting a prompt transitions smoothly into the chronological streaming thread, compact session bar, and a 4-tab right drawer (`Diff IA` | `Projet` | `Terminal` | `Activité`).

| Preset | Focus Stage | Inspector |
| :--- | :--- | :--- |
| **Mission** | `01 / Centre IA` | Visible |
| **Code** | `03 / Code Studio` | Auto-collapsed |
| **Orchestrate** | `04 / Agents & DAG` | Visible |
| **Terminal** | `05 / Terminal` | Auto-collapsed |

| Xbox Controller | Keyboard | Action |
| :--- | :--- | :--- |
| Left Stick / D-Pad | Arrow Keys / Tab | `XYFocus` navigation |
| `A` | `Enter` | Activate / engage editor inputs |
| `B` | `Esc` | Close overlay / exit Zen |
| `LB` / `RB` | — | Cycle 11 sections with focus handoff |
| `Y` | `Ctrl+K` | **Universal Searchable Palette** |
| `Menu` | `Alt+R` | Radial quick actions |
| `LT + RT` | `Ctrl+Shift+Z` | Toggle **Cockpit Zen** |
| — | `Ctrl+S` | Atomic save + SHA-256 checkpoint |
