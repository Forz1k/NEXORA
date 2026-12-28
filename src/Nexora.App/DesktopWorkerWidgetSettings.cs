using Nexora.Core;
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nexora.App;

// A separate explicit opt-in binds the exact persisted layout. Opening Studio or having an
// older v1 layout does not authorize an independent worker. Saved display names are never paths.
internal static class DesktopWorkerWidgetSettings
{
    internal const string Marker = "desktop-widgets-worker-v19.txt";
    internal const string Layout = "desktop-widgets-v1.json";
    private const string Prefix = "NEXORA-WIDGETS-V19:";
    private static readonly byte[] Disabled = "disabled"u8.ToArray();
    internal static bool Enabled(string root) => TryRead(root).Length > 0;
    internal static bool HasMarker(string root) => File.Exists(Path.Combine(root, Marker));

    private static string At(string root, string fixedName)
    {
        if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root) ||
            (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("A plain profile directory is required.");
        string path = Path.Combine(root, fixedName);
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("A redirected setting is not supported.");
        return path;
    }

    internal static DesktopWidgetPlacement[] TryRead(string root)
    {
        if (!Directory.Exists(root)) return [];
        try
        {
            var marker = ReadMarker(root);
            if (marker == null || marker.AsSpan().SequenceEqual(Disabled)) return [];
            var bytes = MainWindow.ReadWidgetLayoutBytes(At(root, Layout));
            if (bytes is null || !marker.AsSpan().SequenceEqual(Bind(bytes))) return [];
            var rows = JsonSerializer.Deserialize<DesktopWidgetPlacement[]>(bytes, DesktopWidgetLayout.Json);
            return rows is not null && MainWindow.ValidDesktopWidgetLayout(rows) ? rows : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        { return []; }
    }

    private const string QaTarget = "v19-widget-secondary-target.sha256";
    internal static string? ReadPinnedQaTarget(string root)
    {
        try
        {
            using var stream = File.OpenRead(At(root, QaTarget));
            if (stream.Length != 64) return null;
            var bytes = new byte[64]; stream.ReadExactly(bytes);
            string hash = Encoding.ASCII.GetString(bytes);
            return stream.ReadByte() == -1 && hash.All(c => char.IsAsciiDigit(c) || c is >= 'A' and <= 'F') ? hash : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { return null; }
    }

    internal static bool PrepareSecondaryQa(string root, string display)
    {
        if (!DesktopQaProfileV19.Isolated ||
            !string.Equals(root, DesktopQaProfileV19.Profile, StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            DesktopWidgetPlacement[] rows = [new("clock", display, 4, 8, 80, true),
                new("cpu", display, 26, 8, 80, true), new("ram", display, 48, 8, 80, true),
                new("gpu", display, 70, 8, 80, true), new("vram", display, 94, 8, 80, true)];
            string? token = DesktopWorkerWallpaper.DisplayToken(display);
            if (!MainWindow.ValidDesktopWidgetLayout(rows) || !DesktopWidgetHost.QaOnlySecondary(rows, token)) return false;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(rows);
            string layout = At(root, Layout), marker = At(root, Marker), pinned = At(root, QaTarget);
            if (File.Exists(layout) || File.Exists(marker) || File.Exists(pinned)) return false;
            // Bind ENABLING marker last: interrupted preparation cannot enable a partial board.
            // Every write is CreateNew, even if a concurrent operation beats the preflight.
            static void New(string file, byte[] payload)
            {
                using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                output.Write(payload); output.Flush(true);
            }
            New(pinned, Encoding.ASCII.GetBytes(token!));
            New(layout, bytes);
            if (!DesktopWidgetHost.QaOnlySecondary(rows, token)) return false;
            New(marker, Bind(bytes));
            return TryRead(root).SequenceEqual(rows) && ReadPinnedQaTarget(root) == token;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or System.Runtime.InteropServices.ExternalException or
            System.ComponentModel.Win32Exception or NotSupportedException)
        { return false; }
    }

    private static byte[] Bind(byte[] layout) => Encoding.ASCII.GetBytes(Prefix + Convert.ToHexString(SHA256.HashData(layout)));
    private static byte[]? ReadMarker(string root)
    {
        try
        {
            using var input = new FileStream(At(root, Marker), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length is < 1 or > 96) return null;
            var bytes = new byte[(int)input.Length];
            input.ReadExactly(bytes);
            return input.ReadByte() == -1 ? bytes : null;
        }
        catch (FileNotFoundException) { return null; }
    }

    internal static WindowsCatalogFile.Identity? Save(string root, byte[]? exactLayout,Action? fence=null)
    {
        fence?.Invoke();
        var path = At(root, Marker);
        var next = exactLayout is null ? Disabled : Bind(exactLayout);
        var prior = ReadMarker(root);
        if (prior is null && exactLayout is null && !HasMarker(root)) return null;
        if (prior != null && prior.AsSpan().SequenceEqual(next)) return null;
        // Never open the stable name for writing or truncate an existing target.
        // Supported Studio transactions additionally verify the stage identity
        // at the final name and serialize all cooperating writers under lease.
        string tmp = Path.Combine(root, ".widgets-" + Guid.NewGuid().ToString("N") + ".tmp");
        WindowsCatalogFile.Identity? stageIdentity=null;bool created=false;
        try
        {
            using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                created=true;
                if(fence is not null)stageIdentity=WindowsCatalogFile.ReadIdentity(stream,tmp,true)??throw new InvalidDataException("Marker stage identity required.");
                stream.Write(next);stream.Flush(true);
            }
            fence?.Invoke();File.Move(tmp,path,overwrite:prior is not null||fence is null);
            return stageIdentity;
        }
        finally
        {
            if(fence is not null)MainWindow.CleanupPositionStage(tmp,stageIdentity);
            else if(created)File.Delete(tmp);
        }
    }
}


internal static partial class NamedRuntimePilot
{
    internal static bool HasV19WidgetPackage => IsPackaged && PortableRuntimeHash is { Length: 64 } &&
        PortableRuntimeHash.All(char.IsAsciiHexDigit);
}
