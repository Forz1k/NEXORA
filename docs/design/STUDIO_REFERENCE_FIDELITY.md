# Studio · Liquid Aurora reference pass

This revision changes the existing WPF Studio, not the desktop runtime, wallpaper activation policy, or release installer. The native title bar remains. The header back/forward history is session-only (24 routes). The editor's widget strip selects the existing draft controls; selecting a chip does not enable or apply it. Metric strokes and the filled regions both use the same bounded product observations; unknown sources have no line. Desktop free space and cleanup eligibility remain different measures.

Sources for the two new decorative JPEGs: original generated artwork prepared specifically for this project from Ilya's supplied visual direction. No borrowed interface screenshots, websites, or videos are bundled. These resources are used for Studio presentation only; the four existing selectable theme covers and wallpaper library remain intact.

| Asset under Assets/StudioScenes | SHA-256 |
| --- | --- |
| aurora-hero.jpg | 825e198ff59dfc39d41e2a1bdfd4aa8772cb1d1892a0d4e59cc6dde15fceffec |
| aurora-sidebar.jpg | c15d6fe4ae8cf5bb355ec719b606e0c6ff8b99baeb3287d40982c27eadbc655b |

The design workflow builds and runs the actual WPF window in an isolated hosted Windows fixture. It captures the actual window client and, separately, the same native control tree at the concept size 1672×941. It tests navigation and routed keyboard selection, Russian/English sidebar layouts at 960/1280, four palette selections, real gallery decoding, current profile-title contrast, and drawer/inspector visibility. The hosted fixture neither changes Windows contrast nor the owner's desktop, and does not stand in for physical validation. Judge fidelity against the original concept at the same size, not merely by the test counts.
