# Dock without system mutation in the private shell rehearsal

Manually ports the standalone Dock and allowlisted Windows settings links from frozen 0.4 `c9ea9c983fe3a182facc84294d365a564f7a8956`. The prototype does not package or execute pointer-trail preview, hotplug observer commands or shell-startup recovery routines. The Dock is separate from the taskbar and opens only on an explicit normal-mode action; protected mode disables live controls. Installed smoke checks simulated launch routing without opening another app or changing Windows settings.

PR #4 stays frozen and unmodified. Physical Dock, DPI and Explorer acceptance remain separate. This does not mark the overall project as signed, merged, released or ready for public distribution.
