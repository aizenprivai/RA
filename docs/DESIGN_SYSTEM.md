# Design System — Xenon Cockpit

> Calm, synchronized, precision-instrument UI inspired by the philosophy of Google Antigravity — built natively for Xbox Series S / X with zero generic "vibe-coded" clichés.

## 1. Color Tokens

| Role | Token | Hex / Value | Usage |
| :--- | :--- | :--- | :--- |
| Primary Background | `XenonBgBaseBrush` | `#0B0D12` | App canvas, deep charcoal |
| Panel Surface | `XenonBgPanelBrush` | `#11141C` | Left rail, top bar, right context panel |
| Elevated Surface | `XenonBgElevatedBrush` | `#171B26` | Modals, command palette, radial menu, active cards |
| Hairline Border | `XenonBorderSubtleBrush` | `#14FFFFFF` (`rgba(255,255,255,0.08)`) | 1px refined structural dividers |
| Strong Border | `XenonBorderStrongBrush` | `#24FFFFFF` | Active cards and inputs |
| Focus / Primary Accent | `XenonAccentBlueBrush` | `#38A1FF` | High-visibility Xbox `XYFocus` outline & primary actions |
| Agent / AI Accent | `XenonAccentVioletBrush` | `#A371F7` | AI indicators, top-bar agent pills, inline AI actions |
| Success | `XenonSuccessBrush` | `#2DD4A3` | Completed tasks, verified checks, online status |
| Warning | `XenonWarningBrush` | `#F5B041` | Pending approvals, offline notices |
| Error | `XenonDangerBrush` | `#F2636F` | Failed tasks, denied permissions, diagnostics alerts |
| Primary Text | `XenonTextPrimaryBrush` | `#E8ECF4` | Headings, active labels |
| Secondary Text | `XenonTextSecondaryBrush` | `#96A0B5` | Subtitles, metadata |
| Muted Text | `XenonTextMutedBrush` | `#636E84` | Controller legend, disabled hints |

## 2. Surfaces & Motion

- **Translucency**: Controlled UWP `AcrylicBrush` on the top bar, left rail, and overlay menus (with solid `#11141C` / `#171B26` fallback for low-power/opaque mode).
- **Motion**: Calm, lightweight native XAML `Storyboard` animations currently (target transitions: 120–180ms ease-out; frame-pacing profiling happens in Phase 8 without unverified FPS claims).
- **Discreet Agent Pills**: Top bar displays compact pills (`Arch`, `Dev`, `Rev`) kept idle/standby until Phase 4 actually runs live agent tasks.
- **Horizon Synchrone**: 2px top telemetry ribbon reflecting real app states (idle blue, busy violet, success emerald pulse, warning amber).

## 3. Typography

- **UI Font**: `Segoe UI Variable`, `Segoe UI` (clean geometric legibility at TV 10-foot viewing distance and monitor range).
- **Monospace Font**: `Cascadia Code`, `Consolas` (Code Studio, Diff Viewer, Internal Terminal).
- **Icons**: Thin geometric vector glyphs (`Segoe MDL2 Assets` / path vectors). Zero emoji icons.

## 4. Layout (AI-First)

- **Top Bar**: Workspace selector · open conversation/view tabs · discreet pulsing agent pills · Gemini & network status.
- **Left Icon Rail**: Collapsible navigation with clear `XYFocus` highlights.
- **Center Canvas**: AI-first workspace (discussions, plans, diffs, Phase 1 validation); Code Studio opens cleanly on demand.
- **Right Panel**: Collapsible plan / context / modified files inspector.
- **Bottom Legend**: Discreet controller keycap hints (`[LB/RB]`, `[Y]`, `[Menu]`, `[A]`).

## 5. Input Mapping

| Xbox Controller | Keyboard | Action |
| :--- | :--- | :--- |
| Left Stick / D-Pad | Arrow Keys / Tab | `XYFocus` navigation / scroll |
| `A` | `Enter` | Activate / open / confirm |
| `B` | `Esc` | Back / close overlay / disengage |
| `LB` / `RB` | `Ctrl+Tab` / `Ctrl+Shift+Tab` | Switch tabs |
| `Y` | `Ctrl+K` | Command palette / inline AI edit |
| `Menu` | `Ctrl+M` | Radial quick-actions menu |
| — | `Ctrl+B` | Toggle context panel |
| — | `Ctrl+P` | Quick file/view jump |

## 6. Localization

- Complete **French (`fr-FR`)** and **English (`en-US`)** resource parity enforced automatically by `scripts/verify_repo.py`.
