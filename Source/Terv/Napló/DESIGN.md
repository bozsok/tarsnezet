---
name: Fluent Slate Mica
colors:
  surface: '#f8f9ff'
  surface-dim: '#cfdbf0'
  surface-bright: '#f8f9ff'
  surface-container-lowest: '#ffffff'
  surface-container-low: '#eff3ff'
  surface-container: '#e6eeff'
  surface-container-high: '#dee9fe'
  surface-container-highest: '#d8e3f8'
  on-surface: '#111c2b'
  on-surface-variant: '#414751'
  inverse-surface: '#263141'
  inverse-on-surface: '#ebf1ff'
  outline: '#717783'
  outline-variant: '#c1c7d3'
  surface-tint: '#0060ab'
  primary: '#004f8f'
  on-primary: '#ffffff'
  primary-container: '#0067b8'
  on-primary-container: '#d6e5ff'
  inverse-primary: '#a3c9ff'
  secondary: '#515f74'
  on-secondary: '#ffffff'
  secondary-container: '#d5e3fc'
  on-secondary-container: '#57657a'
  tertiary: '#00527e'
  on-tertiary: '#ffffff'
  tertiary-container: '#006ba3'
  on-tertiary-container: '#d0e7ff'
  error: '#ba1a1a'
  on-error: '#ffffff'
  error-container: '#ffdad6'
  on-error-container: '#93000a'
  primary-fixed: '#d3e3ff'
  primary-fixed-dim: '#a3c9ff'
  on-primary-fixed: '#001c39'
  on-primary-fixed-variant: '#004883'
  secondary-fixed: '#d5e3fc'
  secondary-fixed-dim: '#b9c7df'
  on-secondary-fixed: '#0d1c2e'
  on-secondary-fixed-variant: '#3a485b'
  tertiary-fixed: '#cce5ff'
  tertiary-fixed-dim: '#93ccff'
  on-tertiary-fixed: '#001d31'
  on-tertiary-fixed-variant: '#004b73'
  background: '#f8f9ff'
  on-background: '#111c2b'
  surface-variant: '#d8e3f8'
typography:
  display:
    fontFamily: Segoe UI Variable Display
    fontSize: 36px
    fontWeight: '600'
    lineHeight: 44px
    letterSpacing: -0.02em
  headline-lg:
    fontFamily: Segoe UI Variable Display
    fontSize: 28px
    fontWeight: '600'
    lineHeight: 36px
    letterSpacing: -0.015em
  headline-md:
    fontFamily: Segoe UI Variable Display
    fontSize: 22px
    fontWeight: '600'
    lineHeight: 28px
    letterSpacing: -0.01em
  headline-sm:
    fontFamily: Segoe UI Variable Display
    fontSize: 18px
    fontWeight: '600'
    lineHeight: 24px
    letterSpacing: -0.005em
  title:
    fontFamily: Segoe UI Variable Text
    fontSize: 16px
    fontWeight: '600'
    lineHeight: 22px
  subtitle:
    fontFamily: Segoe UI Variable Text
    fontSize: 14px
    fontWeight: '600'
    lineHeight: 20px
  body-lg:
    fontFamily: Segoe UI Variable Text
    fontSize: 15px
    fontWeight: '400'
    lineHeight: 22px
  body-md:
    fontFamily: Segoe UI Variable Text
    fontSize: 13px
    fontWeight: '400'
    lineHeight: 18px
  body-sm:
    fontFamily: Segoe UI Variable Text
    fontSize: 12px
    fontWeight: '400'
    lineHeight: 16px
  label-md:
    fontFamily: Segoe UI Variable Small
    fontSize: 12px
    fontWeight: '600'
    lineHeight: 16px
    letterSpacing: 0.01em
  label-sm:
    fontFamily: Segoe UI Variable Small
    fontSize: 11px
    fontWeight: '500'
    lineHeight: 14px
  code:
    fontFamily: JetBrains Mono
    fontSize: 12px
    fontWeight: '400'
    lineHeight: 18px
rounded:
  sm: 0.125rem
  DEFAULT: 0.25rem
  md: 0.375rem
  lg: 0.5rem
  xl: 0.75rem
  full: 9999px
spacing:
  gutter: 0.75rem
  gutter-loose: 1.25rem
  margin: 1rem
  margin-window: 1.5rem
  space-xs: 0.25rem
  space-sm: 0.5rem
  space-md: 0.75rem
  space-lg: 1rem
  space-xl: 1.5rem
---

## Brand & Style

This design system targets Windows 11 desktop productivity environments, specifically engineered for data inspection, companion views, and multi-window analytical tooling. The emotional tone balances calm authority, precision, and low visual fatigue over extended working sessions.

The aesthetic philosophy reinterprets Fluent Design:
- **Materiality & Translucency:** Mica-inspired background tonality that avoids both stark blinding whites (#FFFFFF canvas) and pitch-black void tones (#0E0E0E). Instead, it introduces a calibrated "silvered slate" neutral spectrum (`#E2E7EE` base canvas) reminiscent of anodized alloy and frosted desktop acrylic.
- **Architectural Hierarchy:** Structured depth relies on subtle tonal stepping, micro-drop shadows, and soft internal highlights (subtle 1px top bevel illumination) rather than noisy heavy borders.
- **Precision Typography:** Modern geometric sans-serif clarity tailored to high-DPI desktop scaling, tabular datasets, side-by-side split view panes, and command ribbon architectures.

## Colors

The palette establishes a non-white light appearance. The foundational workspace background employs a cool, soft slate-tinted canvas (`#E2E7EE`) that mitigates eye strain during prolonged screen exposure. Container surfaces ascend in value to provide crisp separation without ever resorting to a fully saturated blinding white wash.

### Surface Tiers
- **Canvas Base (Mica Tint):** `#E2E7EE` — Window background, inactive pane backdrops, and root chrome.
- **Surface Layer 1 (Sub-pane / Sidebar):** `#EAEEF4` — Navigation drawers, collapsable trees, and grouped panels.
- **Surface Layer 2 (Standard Card & Input):** `#F4F6F9` — Primary cards, table bodies, and field fills.
- **Surface Layer 3 (Raised Popover / Active Card):** `#FFFFFF` with 92% opacity or solid `#FAFBFD` — Flyouts, dropdown menus, context popovers.
- **Border Default:** `#CBD5E1` (soft slate outline, 1px).
- **Border Subtle:** `#E2E8F0` (divider lines and recessed track borders).

### Text & Accents
- **Text Primary:** `#0F172A` (deep slate charcoal for optimum legibility against muted surfaces).
- **Text Secondary:** `#475569` (muted metadata, table column headers).
- **Text Disabled:** `#94A3B8`.
- **System Accent (Primary):** `#0067B8` (Fluent Cobalt Blue for active focus rings, primary action buttons, selected tabs).
- **System Accent Hover:** `#005A9E`.
- **Accent Subtle:** `#E0F2FE` (selection tint, badge fills, hover pills).
- **Status Indicators:** Success `#15803D`, Warning `#B45309`, Critical `#DC2626`.

## Typography

The type system prioritizes desktop data density, vertical optical alignment, and multi-monitor readability. It leverages Segoe UI Variable (with fallbacks to Aptos or Inter when Segoe UI Variable is unavailable).

### Typographic Rules
- **Numerical & Data Density:** All numeric tabular data (grid listings, logs, counters) must leverage tabular figures (`font-variant-numeric: tabular-nums`) to ensure zero jitter during real-time synchronization.
- **Weight Restraint:** Limit weights strictly to regular (400) for prose/body and semi-bold (600) for controls and section headers. Reserve 500 solely for secondary captions.
- **Desktop Scale Constraints:** Standard body text is pinned at `13px` with an `18px` line height—optimized specifically for high-density Windows desktop grids, inspector panels, and ribbon buttons.

## Layout & Spacing

The layout model is tailored to a master-detail split-screen desktop paradigm with collapsible command sidebars and independent horizontal/vertical scrolling viewports.

### Grid & Layout Rules
- **Title Bar & Window Chrome:** Integrated 32px to 40px command header holding the app identifier, companion view toggles, and window management controls.
- **Pane Layout:** Two-pane or three-pane split layout. The master pane defaults to a min-width of 280px, while detail companion viewports fluidly adapt to remaining horizontal space with a minimum threshold of 480px.
- **Base Modular Unit (4px):** All paddings, row heights, and inline gaps are strictly calculated on a 4px rhythm (`4px`, `8px`, `12px`, `16px`, `24px`).
- **Responsive Adaptations:**
  - *Compact Window (< 768px):* Sidebars collapse into overlay slide-ins; companion panels fold into tabbed toggle views.
  - *Standard Window (768px – 1366px):* Standard split view with 12px gutters between docked cards.
  - *Ultra-Wide / Multi-Window (> 1366px):* Enables quad-view split matrix with lockable synchronization scroll bars.

## Elevation & Depth

Visual hierarchy uses Fluent Design's layered surface hierarchy with ambient lighting tokens, subtle dual-layer shadows, and hairline interior highlights.

### Layer Hierarchy
1. **Base Mica Level (0dp):** Tone `#E2E7EE`. No shadow. Flat desktop backdrop.
2. **Resting Container / Card (1dp):** Tone `#F4F6F9`. Border: `1px solid rgba(203, 213, 225, 0.8)`. Shadow: `0px 1px 2px rgba(15, 23, 42, 0.04), 0px 1px 3px rgba(15, 23, 42, 0.03)`. Top edge highlight: `inset 0px 1px 0px rgba(255, 255, 255, 0.7)`.
3. **Hovered Interactive Item (2dp):** Surface elevates slightly to `#FAFBFD`. Shadow: `0px 2px 6px rgba(15, 23, 42, 0.08), 0px 1px 2px rgba(15, 23, 42, 0.04)`.
4. **Flyout / Context Menu / Modal Dialog (3dp):** Surface `#FFFFFF`. Border: `1px solid #CBD5E1`. Shadow: `0px 8px 16px -2px rgba(15, 23, 42, 0.12), 0px 3px 6px -1px rgba(15, 23, 42, 0.06)`.

### Outline & Bevel Techniques
Avoid stark high-contrast borders. Apply a delicate top-edge specular highlight (`inset 0 1px 0 rgba(255, 255, 255, 0.6)`) inside cards and button containers to emulate subtle acrylic edge reflection under ambient workspace lighting.

## Shapes

The design system implements Windows 11 rounded geometry, adhering to a refined, soft curvature:
- **Base Components (Inputs, Buttons, Badges):** `4px` (`rounded-sm` / `0.25rem`) radius for functional, dense utility.
- **Cards, Panels, & Viewport Windows:** `8px` (`rounded-lg` / `0.5rem`) for grouping and structural separation.
- **Flyouts & Dialog Windows:** `12px` (`rounded-xl` / `0.75rem`) to signify elevated modal focus.
- **Pills / Status Chips:** Pill curvature is restricted strictly to transient presence badges and notification dots; actionable interactive targets must retain the standard 4px or 8px corners.

## Components

### Buttons
- **Primary:** Background `#0067B8`, foreground `#FFFFFF`, border `1px solid #005A9E`, subtle top inner highlight `inset 0 1px 0 rgba(255, 255, 255, 0.2)`. Hover: `#005A9E`. Active: `#004E8C`.
- **Secondary / Standard:** Background `#FAFBFD`, foreground `#0F172A`, border `1px solid #CBD5E1`, shadow `0 1px 2px rgba(15, 23, 42, 0.05)`. Hover: `#F1F5F9`.
- **Subtle / Ghost (Command Bar):** Transparent background, foreground `#475569`. Hover: background `#DDE3EA`, foreground `#0F172A`.

### Text Inputs & Search Fields
- **Resting:** Background `#FAFBFD`, border `1px solid #CBD5E1`, bottom border reinforced `1px solid #94A3B8`. Padding `6px 10px`, typography `body-md`.
- **Focus:** Background `#FFFFFF`, outline none, bottom border indicator `2px solid #0067B8` with an active focus glow `0 0 0 2px rgba(0, 103, 184, 0.25)`.

### Companion View Split Cards & Panels
- **Container Structure:** Background `#F4F6F9`, border `1px solid #CBD5E1`, inner corner radius `8px`.
- **Header Strip:** Height `36px`, integrated border-bottom `1px solid #E2E8F0`, carrying pane title (`title` typography) and contextual toolbar actions.
- **Scroll Track:** Thin, autohiding custom scrollbars with an 8px track, thumb `#94A3B8` hoverable to `#64748B`.

### Lists & Data Grids
- **Header Row:** Background `#EAEEF4`, font weight 600 (`label-md`), text color `#475569`, height `32px`.
- **Content Row:** Height `32px` to `36px` depending on density mode. Hover: background `#E2E7EE`. Selected: background `#E0F2FE`, border-left `3px solid #0067B8`.

### Checkboxes, Radio Buttons, & Toggles
- **Checkbox:** Width/height 16px, corner radius 3px. Unchecked: background `#FAFBFD`, border `1.5px solid #64748B`. Checked: background `#0067B8`, icon `#FFFFFF`.
- **Toggle Switch:** Width 40px, height 20px, rounded pill. Track unchecked `#94A3B8`, track checked `#0067B8`. Thumb diameter 14px, white solid.

### Status Badges & Chips
- **Neutral:** Background `#E2E8F0`, text `#334155`.
- **Active / Info:** Background `#E0F2FE`, text `#0369A1`.
- **Success:** Background `#DCFCE7`, text `#15803D`.
- **Warning:** Background `#FEF3C7`, text `#92400E`.