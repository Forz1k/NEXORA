# Windows 10 unified acceptance draft

Private validation build layered over #18 (which contains the #17 Widget refresh fix); it does not replace pinned original #12. On December 8 the owner deferred Windows 11 testing. Windows 10 22H2 x64 build 19045 is the target of this acceptance round; Windows 11 is not tested or declared compatible by this round.

Port only the filtered PNG previous/next changes from #15 and the already verified GIF and two safe media QA routes from #20. Includes the existing #18 optional operator fullscreen route. No new system writes, actual live wallpapers, lighting writes, background profiles, online Workshop, or unrelated features. For historical exact evidence see the separate #11 matrix. Prior client results are for those binaries, not this one.

After hosted verification, verify SHA, source and signature status before staging. Scan the matching folder in a separate Defender step. Use one fresh temporary installation and distinct synthetic profiles for Widgets reopen and media; use the local Effects probe as needed. Interactive fullscreen is only in an agreed scene with the operator; no Explorer restart, pointer, hotplug, scale, sleep, game, or hardware state manipulation as part of this default smoke. No release, merge, or paid resources authorized.
