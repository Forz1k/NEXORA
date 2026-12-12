# Desktop widget candidate on Windows 10 22H2

In **Виджеты → Рабочий стол Windows**, choose clock/calendar, select a monitor for each, and adjust X/Y (percent of the usable area). Apply explicitly. The configuration is saved separately and prefilled on next launch, but no child window is shown until Apply is pressed. Hide stops both without deleting the layout, and unchecking a widget and applying removes it from the stored layout. Closing Studio to the tray leaves widgets in place; exiting NEXORA destroys them.

These are two simultaneous passive desktop cards, not the floating clock preview. This candidate intentionally avoids input capture and does not implement on-desktop dragging or resize. It searches only the shell process for a visible, unambiguous desktop icon view on 19045; a missing view or monitor fails closed without an ordinary-window fallback. It never writes Explorer settings or sends messages to reconfigure Explorer. A temporary hide of the same verified Explorer icon view hides the child windows without retiring them. A different or ambiguous view, geometry change on return, or monitor change stops the widgets while preserving the saved positions. No changes to wallpapers or effects are in this change.

## Acceptance pending on an isolated Windows 10 19045 session
1. Apply two widgets, optionally to different monitors; close Studio to tray, show desktop (Win+D), and assert both widgets are on the real desktop but not over other apps/fullscreen and absent from taskbar/Alt+Tab.
2. Place an icon directly under a visible widget. Confirm hover, left/right clicks, and desktop selection work as before, and the widget never acquires focus. Do not enable by default if this fails.
3. Move each by its X/Y controls, use keyboard access, remove one, hide all without clearing placement, exit and reopen, reapply, and compare positions. Confirm no activation in safe mode or while loading external/corrupt layout.
4. Verify physical mixed DPI monitors, disconnect, Win+D transitions, shell/Explorer restart and reapply. Confirm layout is preserved after fail-closed retirement and no unrelated window is affected.
5. The CI compiler can catch interop signatures and markup errors; hosted Windows Server cannot prove the desktop geometry, z-order, layering, or real focus behavior on client Windows.
