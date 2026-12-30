# NEXORA Studio — Liquid Aurora

## Studio V2 · Liquid Aurora (private draft)
V2 temporarily collapses below 700 client DIP, honors the saved 62 DIP preference and expands to 192/224. Bound preview height to client space and separate device metrics from private board geometry. [Qualification](specs/057-liquid-aurora-v2/acceptance.md).

### Studio V1 shell (candidate)
224 DIP navigation, 192 DIP at intermediate widths, 62 DIP compact. Below 560 DIP the rail collapses temporarily. Keep the saved choice intact. The preview uses a bundled image, local clock, monitor count and widget count. Current scene does not mean applied wallpaper. The system panel reuses existing demand-only sources. Use the approved V5 static dark/light wordmarks and compact symbol. System High Contrast prefers system brushes and the text name. Retain the native frame.

Current design uses a quiet darker studio for Windows 10: ground `#090B12`, panels `#141824`, elevation `#1D2233`, violet `#9D87FF`, mint `#65DFD2`, ink `#F3F5FF`, secondary text `#9EA7BF`. Semantic WPF resources in `src/Nexora.App/Themes/LiquidAurora.xaml`; runtime chooses contrast-safe text on each accent. Light and OLED variants and OS High Contrast maintain hierarchy without transparency.

- Segoe UI Variable, Windows Segoe UI fallback; vector/MDL2 geometry, not emoji. Layout uses explicit content and a responsive two-column overview with the live display diagram as the focal workspace card.
- Persistent compact navigation, text search/commands (`Ctrl+K`), focus cues, Studio Settings and Diagnostics. Preserve standard Windows non-client frame and Snap.
- Shell motion: Off, Minimal, Balanced, Cinematic. Page 145/245 ms Cubic Ease Out; pointer 125/100 ms; theme 160/300 ms; overview art 440/540 ms once. No idle animation, splash delay, permanent blur or system effects by default. Reduced/system motion, High Contrast, Safe Mode and protected data override motion.
- Locale catalog covers major controls in Russian/English without system locale writes. Personal Studio UI settings are stored separately from app profile data for older-version compatibility.
- Artwork, library previews and actual effects never render the contents of the user's desktop; the monitor map is real geometry, RGB workspace art is simulated, Workshop remains offline.

## Foundation historical reference


This is a Foundation design specification, not a feature or acceptance claim.
The local [dashboard study](docs/design/dashboard.svg) is an original design reference, not a screenshot or a live implementation.

## Principles

- The desktop is the subject; the app is its quiet frame. Colour and motion live primarily in the preview.
- Report actual state. Show monitor inventory from Windows and distinguish the current Windows wallpaper from sample concept artwork. Never label sample data as live.
- Don't surface placeholder controls. Controls outside the milestone can go in the roadmap, not a fake settings page.
- Keep orientation, quick changes and diagnostics within one navigation model. Irreversible actions are deliberately absent from Foundation.

## Colour tokens

| Semantic token | Dark | Light | Role |
|---|---|---|---|
| Canvas | `#0C1020` | `#F2F4FF` | Root surface |
| Surface | `#151A2D` | `#FFFFFF` | Cards, menu |
| SurfaceRaised | `#1D2440` | `#E9EDFC` | Hover, selected nav background |
| Divider | `#303A58` | `#C8D1EB` | Decorative separators only |
| ControlBorder | `#737E9E` | `#687594` | Outlines needed to identify fields |
| TextPrimary | `#F3F5FF` | `#171E34` | Labels and headlines |
| TextSecondary | `#A9B2CC` | `#4C5879` | Supporting copy |
| Action | `#9D87FF` | `#593AC4` | Primary action, selected state accent |
| OnAction | `#120D26` | `#FFFFFF` | Foreground over Action |
| Positive | `#73E3C5` | `#146B58` | Positive state foreground paired with text |
| Warning | `#FFD287` | `#8A4F07` | Warning and degraded-state foreground |
| Error | `#FF9CAD` | `#A52843` | Error foreground |

Provide System/Dark/Light modes; resolve System from Windows. High Contrast overrides brand tokens with system brushes (including selected/focus states); accents never override it. Custom accent picker stores a preference, not arbitrary resources; derive accessible action/on-action pair or revert when contrast fails. Aim at 4.5:1 for normal text and 3:1 for explicitly large text and essential graphical boundaries. An action/focus state must not depend on hue alone.

## Layout and typography

- 4 DIP base grid; spacing ramps 4/8/12/16/20/24/28/32/40/48. Corner radius 8 control, 12 module card, 16 preview. No hard shadows in High Contrast.
- Segoe UI Variable / Segoe UI was the approved reference family. The V3.1.2 typography candidate uses original app-local Inter v4.1 Regular, Medium, SemiBold and Bold with system fallback and High Contrast system typography; previous reference captures retain their own provenance. Main title 34/42 semibold; section 20/28 semibold; card title 15/22 semibold; body 14/21; status/caption 12/18. Avoid setting very short line heights where font fallback or display scaling can crop Cyrillic. Preserve semantic icon-only font and code-font exceptions. Reaccept actual WPF captures after changing metric families, rather than assuming reference parity.
- 1120×760 DIP reference: 224 DIP sidebar and 28 DIP main padding. Below ~1040 available DIP allow stacked cards; below ~880 DIP narrow navigation if labels and keyboard discoverability are preserved (otherwise keep labels and use vertical flow). Test Russian strings and 200% scale. Don't scale an entire layout with a Viewbox to squeeze it in.
- Main screen order: section title; desktop preview and its truthfulness label; monitor inventory; actual module or environment status. Theme and active quick actions stay discoverable. Monitor names and capabilities may wrap; empty/disconnected states keep surrounding controls usable.

## Components and states

- Navigation: current section has a high-contrast accent marker and explicit selected state; icons always have visible labels, or names/tooltips when rail is compressed. Tab order follows the reading order. Restore focus after any modal interaction.
- Action: primary only for the main action in context. Secondary as outlined/surface, destructive gets a separately named confirmation and restoration path. Indicate busy state without moving focus. Disabled text explains its reason when useful.
- Cards: consistent title, subordinate details and optional single CTA. Failure exposes useful detail and a path to retry or recover. Monitor status never relies only on a dot.
- Interactive bounds at least 36 by 36 DIP for mouse and keyboard; target 44 DIP where space permits. Focus outline is separate from hover. Expose meaningful accessible names via UI Automation.
- Don't assume Mica/Acrylic availability: base mode is readable opaque surfaces; backdrop support is progressive enhancement, and changes have identical contrast requirements. Never rely on transparency over wallpaper for readable copy.

## Motion budget

- 120 ms hover/selection, 180 ms disclosure/opacity transition, 240 ms major local transition. Use ease-out. Avoid animations that resize outer layouts or block input.
- Respect reduced motion / Windows animation setting; no continuous ambient animation inside idle Foundation. Don't let wallpaper processes run merely for a thumbnail.
- Functional feedback remains when motion is disabled. Effects beyond Foundation require independent resource measurement and a user off switch.

## Design acceptance checklist

Verify tab/keyboard use (including theme and tray settings), high contrast, light/dark, 100/150/200% DPI, narrow and wide layouts, monitor added/removed states, Windows fallback surfaces, and reduced motion. Check foreground labels over accent swatches, not merely palettes in isolation. Record WPF captures separately from this illustrative SVG. A missing Figma source or native capture must not be presented as complete.
