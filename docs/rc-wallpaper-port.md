# Preview-only Wallpaper integration

Manually ports the exact `4b6118d4c48ab4d8fa333e4d1eb505bfa1f6f0a0` local wallpaper library, validation, filters and GIF/MP4 preview helpers. In this combined candidate the application flag for experimental wallpaper writes is off, and apply/restore UI handlers all honor it. The standalone draft still owns its existing guarded wallpaper work and was not changed. CI uses test-only locally generated fixtures and in-memory transaction test doubles. No actual desktop wallpaper assignment, physical tests, shell placement, merge or publication.
