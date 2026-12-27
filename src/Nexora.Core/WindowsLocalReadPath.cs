using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;

namespace Nexora.Core;

// Read-only guard for local project sources, never used to authorize deletion.
// Get the resolved path by the same handle that will be parsed/copied; do not reopen by name.
internal static class WindowsLocalReadPath
{
    internal static void Check(FileStream stream,string allowedPath)=>Check(stream.SafeFileHandle,allowedPath);
    internal static void Check(SafeFileHandle handle,string allowedPath)
    {
        if (!OperatingSystem.IsWindows()) return;
        string path = Path.GetFullPath(allowedPath);
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\')
            throw new InvalidDataException("A local drive path is required.");
        int capacity = Math.Clamp(path.Length + 8, 260, 32768);
        var buffer = new StringBuilder(capacity);
        uint count = GetFinalPathNameByHandleW(handle, buffer, (uint)capacity, 0);
        if (count >= capacity && count <= 32768)
        {
            capacity = (int)count;
            buffer = new StringBuilder(capacity);
            count = GetFinalPathNameByHandleW(handle, buffer, (uint)capacity, 0);
        }
        // Ordinal rather than ignore-case: some local NTFS directories enable per-folder case sensitivity.
        if (count == 0 || count >= capacity || !string.Equals(buffer.ToString(), @"\\?\" + path, StringComparison.Ordinal))
            throw new InvalidDataException("Project source could not be tied to the selected local path.");
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] StringBuilder path, uint size, uint flags);
}
