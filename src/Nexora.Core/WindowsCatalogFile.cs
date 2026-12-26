using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace Nexora.Core;

// Narrow app-owned catalog artifact identity/cleanup helper. Callers must
// already restrict paths to the fixed catalog names; this is not a scanner or
// arbitrary deletion API. Retain the existing same-handle local path guard.
internal static class WindowsCatalogFile
{
    internal readonly record struct Identity(uint Volume, ulong FileId);

    internal static Identity? ReadIdentity(FileStream stream, string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        WindowsLocalReadPath.Check(stream, path);
        if (!GetFileInformationByHandle(stream.SafeFileHandle, out var item) || item.Links != 1 ||
            (item.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline)) != 0)
            throw new InvalidDataException("Not an ordinary single-link catalog file.");
        ulong id = ((ulong)item.IdHigh << 32) | item.IdLow;
        if (id == 0) throw new InvalidDataException("Catalog file identity unavailable.");
        return new(item.Volume, id);
    }

    internal static FileStream OpenForDelete(string path)
    {
        // GENERIC_READ + DELETE, OPEN_EXISTING, OPEN_REPARSE_POINT, no sharing.
        // Marking disposition is separate and occurs only after path/ID/bytes
        // have been verified through this exact live handle.
        var handle = CreateFileW(@"\\?\" + path, 0x80010000u, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid) { handle.Dispose(); throw new IOException("Catalog recovery file could not be pinned."); }
        try { return new FileStream(handle, FileAccess.Read); }
        catch { handle.Dispose(); throw; }
    }

    internal static void MarkDelete(FileStream stream)
    {
        byte delete = 1;
        if (!SetFileInformationByHandle(stream.SafeFileHandle, 4, ref delete, sizeof(byte)))
            throw new IOException("Catalog artifact deletion was not confirmed.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoNative
    {
        public FileAttributes Attributes;
        public uint CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IdHigh, IdLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoNative info);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref byte value, int size);
}
