# NEXORA Studio motion design

This private design draft replaces the overview shell while keeping the existing module actions and data model. The first screen centres the user's workspace: overview, a responsive hand-built aurora illustration, and direct access to Effects and Wallpapers. The side navigation keeps its real keyboard controls and labels and stays scrollable on short screens. A separate monitor card keeps factual display controls below the presentation.

- Screen change: 180 ms header reveal, 200 ms page fade, 245 ms eased vertical settle. Overview art settles once (440 ms), never on a loop.
- Motion is removed for Reduce Motion, disabled Windows animation, High Contrast, protected/read-only mode, hidden or minimised windows, and nonactivating client QA. Rapid navigation removes previous clocks. No animation launches desktop Effects or wallpaper changes.
- Accent treatment adapts to both themes and keeps text/control contrast when custom accents are dark or light. High Contrast uses system colours and hides decorative art. The compact layout removes the illustration and wraps actions without a horizontal scroll.
- Installed hosted WPF QA renders dark, light and compact snapshots, checks shortcut bounds and behaviour, rapid navigation, settled animation and reduced motion. This does not claim Windows 10 client acceptance or system-level effects. The owner's deferred physical session and release restrictions remain unchanged.


Liquid Aurora branch extends the shell to all existing modules. The bundled original ImageGen Aurora artwork is displayed as a downsampled decorative layer behind editable WPF vectors. It never replaces Windows wallpaper by itself. Hosted installed QA records real UI transition frames and timestamps for a short demonstration, as well as stills of all module routes.


### Editable design handoff

The owner selected the FORZIK team. [Native Figma draft](https://www.figma.com/design/cthzVuwDuScnAVGZNvSnpD) is the private import target, not a populated design: the Starter team has a three-page cap, and the MCP action budget stopped the live import. The [self-contained editable source](design/liquid-aurora-figma/README.md) uses three pages with the 17 requested sections, layers, variables, components and prototype connections. The bundle passes its mock object-graph test; actual native import remains unverified. It does not publish or change access.

The Creative Production board connector was not available; the generated Aurora asset is an original ImageGen asset and the editable brand/system artwork is in WPF and the Figma import source.
