# NEXORA Liquid Aurora 2.0 — theme artwork

Four original scenery images were generated specifically for the NEXORA Studio project on 2026-12-22 UTC; no downloaded reference photography is included. Only the landscape, not a mockup of the app, is packaged. JPEG versions are 1500×844, quality 85; the original 1672×941 images are retained privately. The artwork is a static Studio resource, not a request to modify the user's actual Windows wallpaper.

| Theme | Visual target | Inspiration (not bundled) |
|---|---|---|
| Liquid Aurora | Snowy alpine lake at dusk, purple/rose mountain highlights | User's NEXORA concept (10 original Library PNGs); https://www.nps.gov/dena/learn/nature/aurora.htm ; https://science.nasa.gov/svs/alaskan-aurora-time-lapse/ |
| Sakura | Plum night, pale blossom branches over reflective water | https://www.japan.travel/en/blog/luminous-blossoms-nighttime-cherry-blossom-magic-in-japan/ ; https://www.japan.travel/en/spot/377/ |
| Abyss | Dark teal water, restrained bioluminescent cyan | https://oceanexplorer.noaa.gov/expedition-19biolum-multimedia/ ; https://oceanexplorer.noaa.gov/ocean-fact/bioluminescence/ |
| Ember | Charcoal and copper volcanic landscape | https://www.usgs.gov/media/videos/august-18-2022-timelapse-lava-lake-motion-halemaumau-kilauea ; https://www.usgs.gov/media/videos/kilauea-volcano-halemaumau-crater-summit-vent-lava-lake-4k |

Source image search results were inspected visually; official video pages and descriptions were reviewed for mood and movement, not copied or embedded in-app. Animated interfaces will use short, functional transitions only, taking general inspiration from https://reactbits.dev/ and coherent reusable token documentation from https://github.com/VoltAgent/awesome-design-md ; do not add React or a browser runtime for UI ornamentation. Icons use a consistent stroke family; if actual Lucide geometry is adapted, preserve https://github.com/lucide-icons/lucide/blob/main/LICENSE (ISC + listed Feather MIT notices).

## Signature materials / V7

The Gaming Boost banner uses an original, static illustration of an unbranded indigo controller created for this candidate with OpenAI ImageGen. The original 1939 × 811 PNG SHA-256 is `2227f42817b22c9468e06c25e4c932a6287baa8b4d4836c6e927cf27868fefa6`; the embedded 1200 × 500 JPEG `gaming-glass-hero.jpg` is `49a81c6a07ca97fccb780ddcb078872636639d999f0a9e818c3d2a17f3557503`. It is not a screenshot, UI layer, desktop background or imported library entry. The heading, actual mode status, primary button, accessible text and selection/focus are live WPF controls. Light, OLED, High Contrast and other scenes retain a native vector fallback. No extra network dependency.

Each scene has an original frozen WPF DrawingBrush: auroral ribbons, five-petal flowers on a branch, ocean currents with bubbles, or volcanic strata. These accents and bounded radial gradients are static. Windows High Contrast supplies system brushes; decorative motifs are suppressed in OLED and High Contrast. Metric and action channels use separately labelled, accessible violet, mint, blue, orchid and warm accents. Monitor area fills use **exactly** the same live points as the series; unavailable values do not produce a chart. Source of truth, permission checks, update intervals and the no-automatic-desktop-apply policy have not changed.
