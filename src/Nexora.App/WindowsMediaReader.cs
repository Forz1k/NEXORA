using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;

namespace Nexora.App;

internal sealed record WindowsMediaSnapshot(bool Present, string Title, string Artist, bool Playing, byte[]? Cover);

/// <summary>
/// Reads the current Windows media session (the one shown in the volume flyout) on its own MTA thread.
/// Uses the documented WinRT ABI directly, so Studio keeps its target framework and gains no package.
/// Titles and covers stay in memory and are dropped when the reader stops.
/// </summary>
internal sealed class WindowsMediaReader : IDisposable
{
    internal enum Command { Toggle, Next, Previous }

    private readonly ConcurrentQueue<Command> commands = new();
    private readonly AutoResetEvent wake = new(false);
    private readonly Action<WindowsMediaSnapshot> changed;
    private volatile bool stopping;
    private WindowsMediaSnapshot last = new(false, "", "", false, null);

    internal WindowsMediaReader(Action<WindowsMediaSnapshot> changed)
    {
        this.changed = changed;
        var thread = new Thread(Run) { IsBackground = true, Name = "NEXORA media session" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    internal void Send(Command command)
    {
        if (commands.Count < 4) commands.Enqueue(command);
        Signal();
    }

    public void Dispose()
    {
        stopping = true;
        Signal();
    }

    private void Signal()
    {
        try { wake.Set(); }
        catch (ObjectDisposedException) { }
    }

    private void Run()
    {
        IntPtr manager = IntPtr.Zero;
        try
        {
            _ = RoInitialize(1);
            while (!stopping)
            {
                if (manager == IntPtr.Zero) manager = OpenManager();
                WindowsMediaSnapshot next = new(false, "", "", false, null);
                if (manager != IntPtr.Zero && Pointer(manager, 6, out var session) && session != IntPtr.Zero)
                {
                    try
                    {
                        while (commands.TryDequeue(out var command)) Execute(session, command);
                        next = Read(session);
                    }
                    finally { Marshal.Release(session); }
                }
                commands.Clear();
                if (!Same(next, last))
                {
                    last = next;
                    if (!stopping) changed(next);
                }
                wake.WaitOne(1000);
            }
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException or IOException) { }
        finally
        {
            if (manager != IntPtr.Zero) Marshal.Release(manager);
            wake.Dispose();
        }
    }

    private static bool Same(WindowsMediaSnapshot a, WindowsMediaSnapshot b) => a.Present == b.Present && a.Title == b.Title &&
        a.Artist == b.Artist && a.Playing == b.Playing && ReferenceEquals(a.Cover, b.Cover);

    private static IntPtr OpenManager()
    {
        const string name = "Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager";
        if (WindowsCreateString(name, name.Length, out var text) < 0) return IntPtr.Zero;
        IntPtr statics = IntPtr.Zero;
        try
        {
            var iid = new Guid("2050c4ee-11a0-57de-aed7-c97c70338245");
            if (RoGetActivationFactory(text, ref iid, out statics) < 0) return IntPtr.Zero;
            return Pointer(statics, 6, out var operation) ? Finish(operation) : IntPtr.Zero;
        }
        finally
        {
            _ = WindowsDeleteString(text);
            if (statics != IntPtr.Zero) Marshal.Release(statics);
        }
    }

    private WindowsMediaSnapshot Read(IntPtr session)
    {
        bool playing = false;
        if (Pointer(session, 9, out var info) && info != IntPtr.Zero)
        {
            try { playing = Slot<GetInt>(info, 7)(info, out int status) >= 0 && status == 4; }
            finally { Marshal.Release(info); }
        }
        if (!Pointer(session, 7, out var operation)) return new(true, "", "", playing, null);
        var properties = Finish(operation);
        if (properties == IntPtr.Zero) return new(true, "", "", playing, null);
        try
        {
            string title = Text(properties, 6), artist = Text(properties, 9);
            // A new track needs its cover once. The same track keeps the loaded bytes.
            byte[]? cover = last.Present && last.Title == title && last.Artist == artist && last.Cover is not null
                ? last.Cover : Cover(properties);
            return new(true, title, artist, playing, cover);
        }
        finally { Marshal.Release(properties); }
    }

    private static void Execute(IntPtr session, Command command)
    {
        int slot = command switch { Command.Toggle => 20, Command.Next => 16, _ => 17 };
        if (!Pointer(session, slot, out var operation) || operation == IntPtr.Zero) return;
        try { Wait(operation); }
        finally { Marshal.Release(operation); }
    }

    private static byte[]? Cover(IntPtr properties)
    {
        if (!Pointer(properties, 15, out var reference) || reference == IntPtr.Zero) return null;
        IntPtr stream = IntPtr.Zero;
        try
        {
            if (!Pointer(reference, 6, out var operation)) return null;
            stream = Finish(operation);
            if (stream == IntPtr.Zero) return null;
            var iid = new Guid("0000000c-0000-0000-C000-000000000046");
            if (CreateStreamOverRandomAccessStream(stream, ref iid, out var source) < 0 || source is null) return null;
            try
            {
                using var output = new MemoryStream();
                var block = new byte[32768];
                IntPtr count = Marshal.AllocCoTaskMem(sizeof(int));
                try
                {
                    while (output.Length <= 6 * 1024 * 1024)
                    {
                        source.Read(block, block.Length, count);
                        int read = Marshal.ReadInt32(count);
                        if (read <= 0) return output.Length > 0 ? output.ToArray() : null;
                        output.Write(block, 0, read);
                    }
                }
                finally { Marshal.FreeCoTaskMem(count); }
                return null;
            }
            finally { Marshal.ReleaseComObject(source); }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { return null; }
        finally
        {
            if (stream != IntPtr.Zero) Marshal.Release(stream);
            Marshal.Release(reference);
        }
    }

    private static string Text(IntPtr source, int slot)
    {
        if (!Pointer(source, slot, out var value) || value == IntPtr.Zero) return "";
        try
        {
            IntPtr raw = WindowsGetStringRawBuffer(value, out uint length);
            string text = raw == IntPtr.Zero ? "" : Marshal.PtrToStringUni(raw, (int)Math.Min(length, 200));
            return text.Trim();
        }
        finally { _ = WindowsDeleteString(value); }
    }

    /// <summary>Waits, takes the interface result and releases the operation.</summary>
    private static IntPtr Finish(IntPtr operation)
    {
        if (operation == IntPtr.Zero) return IntPtr.Zero;
        try { return Wait(operation) && Pointer(operation, 8, out var result) ? result : IntPtr.Zero; }
        finally { Marshal.Release(operation); }
    }

    private static bool Wait(IntPtr operation)
    {
        var iid = new Guid("00000036-0000-0000-C000-000000000046");
        if (Marshal.QueryInterface(operation, in iid, out var info) < 0) return false;
        try
        {
            for (int i = 0; i < 200; i++)
            {
                if (Slot<GetInt>(info, 7)(info, out int status) < 0) return false;
                if (status != 0) return status == 1;
                Thread.Sleep(10);
            }
            return false;
        }
        finally { Marshal.Release(info); }
    }

    private static bool Pointer(IntPtr source, int slot, out IntPtr value) => Slot<GetPointer>(source, slot)(source, out value) >= 0;

    private static T Slot<T>(IntPtr source, int index) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(source), index * IntPtr.Size));

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetPointer(IntPtr self, out IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetInt(IntPtr self, out int value);

    [DllImport("combase.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RoInitialize(int type);
    [DllImport("combase.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RoGetActivationFactory(IntPtr name, ref Guid iid, out IntPtr factory);
    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WindowsCreateString(string source, int length, out IntPtr value);
    [DllImport("combase.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WindowsDeleteString(IntPtr value);
    [DllImport("combase.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr value, out uint length);
    [DllImport("shcore.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CreateStreamOverRandomAccessStream(IntPtr source, ref Guid iid, out IStream? stream);
}
