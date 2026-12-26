using Nexora.Core;

namespace Nexora.AuroraActionRouterV2;

// v2 is an in-process authorization contract, NOT a new version of the existing
// SDK v1 TCP wire protocol. No network, named pipe, model input, or listener.
internal enum Capability : byte { PreviewGamingAppearance = 1, PreviewEcoWallpaperLimits = 2 }
internal readonly record struct ActionRequest(byte Version, Capability Capability);
internal enum Outcome
{
    Ready, Success, IncompatibleVersion, UnknownCapability, NotAuthorized, ScopeMismatch,
    Expired, Cancelled, Replay, Unavailable
}
internal abstract record Preview;
internal sealed record GamingAppearance(string Name, string Theme, string Accent, bool ReduceMotion) : Preview;
internal sealed record EcoWallpaperLimits(int LongSide, int ShortSide, int VideoFps, int GifFps) : Preview;
internal readonly record struct ActionResult(Outcome Outcome, Preview? Value = null);

internal static class Catalog
{
    internal const byte Version = 2;
    internal static bool Supports(Capability capability) => capability is
        Capability.PreviewGamingAppearance or Capability.PreviewEcoWallpaperLimits;

    internal static string Describe(Capability capability) => capability switch
    {
        Capability.PreviewGamingAppearance => "Показать встроенный шаблон оформления «Игра» (не текущий профиль и не Gaming Boost)?",
        Capability.PreviewEcoWallpaperLimits => "Показать ограничения встроенного Eco-режима обоев (не текущие обои)?",
        _ => throw new ArgumentOutOfRangeException(nameof(capability))
    };

    // Both actions call the existing product's pure built-in catalog; there is
    // no filesystem, profile, process, telemetry collection or side-effect API.
    internal static Preview? Read(Capability capability) => capability switch
    {
        Capability.PreviewGamingAppearance => ReadAppearance(),
        Capability.PreviewEcoWallpaperLimits => ReadWallpaper(),
        _ => null
    };

    private static GamingAppearance? ReadAppearance()
    {
        var preset = ModePresetCatalog.Find("games");
        // Bound and validate the safe subset before rendering. Never return an
        // arbitrary document, text command or personal/user-selected preset.
        if (preset is null || !ModeProfile.IsValid(preset) || preset.Name.Length > 48 ||
            preset.Theme is not ("Dark" or "Light" or "System") || preset.Accent.Length != 7)
            return null;
        return new(preset.Name, preset.Theme, preset.Accent, preset.ReduceMotion);
    }

    private static EcoWallpaperLimits? ReadWallpaper()
    {
        var value = WallpaperPlaybackLimits.For(WallpaperQuality.Eco);
        if (value.LongSide is < 1 or > 8192 || value.ShortSide is < 1 or > 8192 ||
            value.VideoFps is < 1 or > 120 || value.GifFps is < 1 or > 120)
            return null;
        return new(value.LongSide, value.ShortSide, value.VideoFps, value.GifFps);
    }
}

/// <summary>
/// One negotiation, one owner-confirmed scope, one read. Handles are in-memory
/// reference identities held only by a trusted local UI; not wire grants,
/// signatures or secrets. No input from a model can mint one.
/// </summary>
internal sealed class LocalActionSession(TimeProvider clock)
{
    internal sealed class Pending(ActionRequest request)
    {
        internal ActionRequest Request { get; } = request;
    }
    internal sealed class Consent;
    internal static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);
    private readonly object gate = new();
    private Pending? pending;
    private Consent? consent;
    private bool used, cancelled, expired;
    private long started;

    internal Outcome Negotiate(ActionRequest request, out Pending? proposal)
    {
        lock (gate)
        {
            proposal = null;
            if (cancelled) return Outcome.Cancelled;
            if (used || pending is not null) return Outcome.Replay;
            if (request.Version != Catalog.Version) return Outcome.IncompatibleVersion;
            if (!Catalog.Supports(request.Capability)) return Outcome.UnknownCapability;
            started = clock.GetTimestamp();
            pending = proposal = new(request);
            return Outcome.Ready;
        }
    }

    // Called after the real UI confirmation, never via a data message. Merely
    // negotiating a capability (even an allowed one) does not issue consent.
    internal Outcome Approve(Pending? proposal, out Consent? grant)
    {
        lock (gate)
        {
            grant = null;
            if (cancelled) return Outcome.Cancelled;
            if (used || consent is not null) return Outcome.Replay;
            if (pending is null || !ReferenceEquals(proposal, pending)) return Outcome.NotAuthorized;
            if (!InTime()) return Outcome.Expired;
            consent = grant = new();
            return Outcome.Ready;
        }
    }

    internal ActionResult Execute(ActionRequest request, Consent? grant, CancellationToken token)
    {
        lock (gate)
        {
            if (cancelled || token.IsCancellationRequested) { cancelled = true; return new(Outcome.Cancelled); }
            if (used) return new(Outcome.Replay);
            if (pending is null || consent is null || !ReferenceEquals(grant, consent))
                return new(Outcome.NotAuthorized);
            if (!InTime()) return new(Outcome.Expired);
            used = true; // Consume the issued handle even if the request is malformed or unavailable.
            consent = null;
            if (request.Version != Catalog.Version) return new(Outcome.IncompatibleVersion);
            if (!Catalog.Supports(request.Capability)) return new(Outcome.UnknownCapability);
            if (request != pending.Request) return new(Outcome.ScopeMismatch);
        }
        if (token.IsCancellationRequested) return new(Outcome.Cancelled);
        Preview? value = Catalog.Read(request.Capability);
        lock (gate)
        {
            if (cancelled || token.IsCancellationRequested) return new(Outcome.Cancelled);
            if (!InTime()) return new(Outcome.Expired);
            return value is null ? new(Outcome.Unavailable) : new(Outcome.Success, value);
        }
    }

    internal void Cancel()
    {
        lock (gate) { cancelled = true; consent = null; }
    }

    internal bool InTime()
    {
        lock (gate)
        {
            if (pending is null || expired) return false;
            long now = clock.GetTimestamp();
            // Monotonic time, no renewal on approval/read. Regression and expiry
            // permanently invalidate the entire negotiation.
            expired = now < started || clock.GetElapsedTime(started, now) >= Lease;
            return !expired;
        }
    }
}
