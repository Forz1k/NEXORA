# Studio · Liquid Aurora reference pass

This revision changes the existing WPF Studio, not the desktop runtime, wallpaper activation policy, or release installer. The native title bar remains. The header back/forward history is session-only (24 routes). The editor's widget strip selects the existing draft controls; selecting a chip does not enable or apply it. Metric strokes and the filled regions both use the same bounded product observations; unknown sources have no line. Desktop free space and cleanup eligibility remain different measures.

Sources for the two new decorative JPEGs: original generated artwork prepared specifically for this project from Ilya's supplied visual direction. No borrowed interface screenshots, websites, or videos are bundled. These resources are used for Studio presentation only; the four existing selectable theme covers and wallpaper library remain intact.

| Asset under Assets/StudioScenes | SHA-256 |
| --- | --- |
| aurora-hero.jpg | 825e198ff59dfc39d41e2a1bdfd4aa8772cb1d1892a0d4e59cc6dde15fceffec |
| aurora-sidebar.jpg | c15d6fe4ae8cf5bb355ec719b606e0c6ff8b99baeb3287d40982c27eadbc655b |

The design workflow builds and runs the actual WPF window in an isolated hosted Windows fixture. It captures the actual window client and, separately, the same native control tree at the concept size 1672×941. It tests navigation and routed keyboard selection, Russian/English sidebar layouts at 960/1280, four palette selections, real gallery decoding, current profile-title contrast, and drawer/inspector visibility. The hosted fixture neither changes Windows contrast nor the owner's desktop, and does not stand in for physical validation. Judge fidelity against the original concept at the same size, not merely by the test counts.

## V6.1 – library, focus and activity

Selecting the optional eight-image collection imports checked bundled JPEGs through the existing canonical PNG library. Four original gallery-only assets are 768×512, deliberately not advertised as videos or 4K. The first four remain the existing 1500×844 themes. Duplicate imports keep a single record; none of these actions applies wallpaper. Selection and per-item favorites are independent. Picker history focus follows active navigation only when keyboard focus was already on a route, not while typing into an editor. The activity rail shows actual in-session events with local time, not mock OS telemetry. The workflow retains old checks for the four individual imports and adds the eight-file import, repeat/dedup, PNG dimensions, persisted favorite/filter, viewport scrolling, and actual decoding for all eight.

Gallery images were generated specifically for the project from an original four-panel atlas (full image SHA-256 5702d873cd1bc4fcea8a4de7da4579beea74f301aefef4fa7290332770aac819). The JPEGs are 768×512 quadrant crops, not an upscaled image. No external project script is loaded.

| JPEG | SHA-256 |
| --- | --- |
| sakura-moon.jpg | 65468aec8d5b8a3a8a5c25b0bf8f6b449cd3c6705c879ac93b3baa0f801f0abf |
| neon-rain.jpg | 19e90588651da98039d73733271bbe30d7ece87f7664171cece2bca8e2d3b12e |
| northern-lights.jpg | 0705d9065685f243b81de261a18304469db4b3b60e8de90f11b614664eb7d868 |
| forest-light.jpg | 02568136cf40c021668571cb6219e4af8eaad1016e0149c9504ed6ac03c29355 |
