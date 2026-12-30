# Third-party notices and reference register

## NEXORA identity
The owner-supplied V5 Flow masters RibbonWordmark_Refined.png, RibbonWordmark_Refined_Light.png and Signature_Premium.png are embedded unchanged in the Studio assembly. No motion exports, QA fonts, reference artwork from other products, or external runtime dependencies are included. See specs/052-liquid-aurora-studio/identity.md.

References only, not bundled components. No code, icons, graphics, recordings or UI assets from these references are approved for reuse.

| Reference | Declared project license / relationship | Design lesson, not reused code |
| --- | --- | --- |
| [Lively](https://github.com/lively-community/lively) | GPL-3.0 repository tag | Separate media/rendering modes, display-scoped policies and fullscreen pause. |
| [Rainmeter](https://github.com/rainmeter/rainmeter) | GPL-2.0 repository tag | Separate widget presentation from data providers. |
| [TranslucentTB](https://github.com/TranslucentTB/TranslucentTB) | GPL-3.0 repository tag | Treat shell styling as version-sensitive; graceful fallback on unsupported builds. |
| [Windhawk](https://github.com/ramensoftware/windhawk/blob/main/ARCHITECTURE.md) | GPL-3.0 repository tag | Separate manager, core and mods; do not adopt injection/hooking architecture. |
| [OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB/-/blob/master/LICENSE) | GNU GPL v2 or later; exact files and SDK terms require release-version review | Optional adapter to user-installed software only; capability checks and no drivers bundled. |
| Veil demonstration; Wallpaper Engine | Inspiration only, no granted content license | Unified workflow, previews and performance controls; use original visuals/layout. |

Before locking each dependency, record exact version/commit, upstream/license URL, SPDX expression, purpose and obligations. Add full required notices and a versioned bill of materials to any binary that includes third-party runtime files (including a self-contained .NET publish); this reference list alone is not a distributable notice bundle.

## Studio navigation icons

Lucide icon outlines, adapted as WPF geometries from https://github.com/lucide-icons/lucide at 92e9f3192b35c5ef10375626234e68bf29afde52. No JavaScript, runtime download or font dependency.

ISC License

Copyright (c) 2026 Lucide Icons and Contributors

Permission to use, copy, modify, and/or distribute this software for any
purpose with or without fee is hereby granted, provided that the above
copyright notice and this permission notice appear in all copies.

THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES
WITH REGARD TO THIS SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF
MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR
ANY SPECIAL, DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES
WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN
ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF
OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THIS SOFTWARE.

---

The following Lucide icons are derived from the Feather project:

airplay, alert-circle, alert-octagon, alert-triangle, aperture, arrow-down-circle, arrow-down-left, arrow-down-right, arrow-down, arrow-left-circle, arrow-left, arrow-right-circle, arrow-right, arrow-up-circle, arrow-up-left, arrow-up-right, arrow-up, at-sign, calendar, cast, check, chevron-down, chevron-left, chevron-right, chevron-up, chevrons-down, chevrons-left, chevrons-right, chevrons-up, circle, clipboard, clock, code, columns, command, compass, corner-down-left, corner-down-right, corner-left-down, corner-left-up, corner-right-down, corner-right-up, corner-up-left, corner-up-right, crosshair, database, divide-circle, divide-square, dollar-sign, download, external-link, feather, frown, hash, headphones, help-circle, info, italic, key, layout, life-buoy, link-2, link, loader, lock, log-in, log-out, maximize, meh, minimize, minimize-2, minus-circle, minus-square, minus, monitor, moon, more-horizontal, more-vertical, move, music, navigation-2, navigation, octagon, pause-circle, percent, plus-circle, plus-square, plus, power, radio, rss, search, server, share, shopping-bag, sidebar, smartphone, smile, square, table-2, tablet, target, terminal, trash-2, trash, triangle, tv, type, upload, x-circle, x-octagon, x-square, x, zoom-in, zoom-out

The MIT License (MIT) (for the icons listed above)

Copyright (c) 2013-present Cole Bemis

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

## Connect offline QR generator (optional Connect executable only)

Net.Codecrete.QrCodeGenerator 3.2.1, MIT, exact NuGet locked dependency with no transitive dependencies. See [module provenance](src/Nexora.Connect/QR_DEPENDENCY.md) and [full upstream MIT notice](src/Nexora.Connect/QR_LICENSE.txt), distributed as a sidecar with Connect. Not a dependency of Studio or the default native Host.

## Open-Meteo (optional weather card)

Weather and city search by [Open-Meteo.com](https://open-meteo.com/), data under CC BY 4.0. Called only after the owner chooses a city. The free endpoint is for non-commercial use; a commercial release needs its own plan. No Open-Meteo code is bundled.

### Island 3.0 synthetic visual QA fixtures
Discord and Telegram mark SVG assets are sourced from Simple Icons, exact commit bdb4f106a53f2468024038146b41b590200caa87. The upstream CC0-1.0 dedication and individual brand-source links are included alongside the assets; trademark rights are separate. Fixture-only identification, no affiliation.
