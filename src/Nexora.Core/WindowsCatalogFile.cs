using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace Nexora.Core;

// Narrow app-owned catalog artifact identity/cleanup helper. Callers must
// already restrict paths to the fixed catalog names; this is not a scanner or
// arbitrary deletion API. Retain the existing same-handle local path guard.
internal static class WindowsCatalogFile
{
    internal readonly record struct Identity(uint Volume, ulong FileId);

    internal static Identity? ReadIdentity(FileStream stream, string path,bool strictWorkflow=false)
    {
        if (!OperatingSystem.IsWindows()) return null;
        WindowsLocalReadPath.Check(stream, path);
        if (!GetFileInformationByHandle(stream.SafeFileHandle, out var item) || item.Links != 1 ||
            (item.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline)) != 0 || strictWorkflow&&UnsafeWorkflowAttributes(item.Attributes))
            throw new InvalidDataException("Not an ordinary single-link catalog file.");
        ulong id = ((ulong)item.IdHigh << 32) | item.IdLow;
        if (id == 0) throw new InvalidDataException("Catalog file identity unavailable.");
        return new(item.Volume, id);
    }

    // Workflow stores pin each ancestor from the drive root, denying writes
    // and rename of the directory object. The next component is opened
    // without following its own reparse point.
    internal static SafeFileHandle PinWorkflowDirectory(string path)
    {
        var handle=CreateFileW(@"\\?\"+path,0x80,1,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
        try
        {
            if(handle.IsInvalid||!GetFileInformationByHandle(handle,out var item)||
                (item.Attributes&FileAttributes.Directory)==0||UnsafeWorkflowAttributes(item.Attributes))
                throw new InvalidDataException("Workflow profile directory is not plain.");
            WindowsLocalReadPath.Check(handle,path);
            return handle;
        }
        catch{handle.Dispose();throw;}
    }

    // Position writers identify the pinned profile directory itself, not a
    // textual alias, for their cross-session per-user cooperative mutex.
    internal static Identity ReadPinnedProfileDirectoryIdentity(SafeFileHandle handle,string path)
    {
        if (!OperatingSystem.IsWindows() || handle.IsInvalid) throw new InvalidDataException("Native profile identity required.");
        WindowsLocalReadPath.Check(handle,path);
        if(!GetFileInformationByHandle(handle,out var item) ||
            (item.Attributes&FileAttributes.Directory)==0||UnsafeWorkflowAttributes(item.Attributes))
            throw new InvalidDataException("Plain profile directory identity unavailable.");
        ulong id=((ulong)item.IdHigh<<32)|item.IdLow;
        if(id==0)throw new InvalidDataException("Profile directory file identity unavailable.");
        return new(item.Volume,id);
    }

    private static bool UnsafeWorkflowAttributes(FileAttributes attrs)=>
        (attrs&(FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Device|(FileAttributes)0x40000|(FileAttributes)0x400000))!=0;

    internal static FileStream OpenOwnedRead(string path)
    {
        var handle=CreateFileW(@"\\?\"+path,0x80000000,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
        try
        {
            if(handle.IsInvalid||!GetFileInformationByHandle(handle,out var item)||UnsafeWorkflowAttributes(item.Attributes))
                throw new IOException("Workflow catalog unavailable.");
            return new FileStream(handle,FileAccess.Read);
        }
        catch{handle.Dispose();throw;}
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

    // Used by the fixed note/workflow profile writers. Keep the newly created
    // source (and DELETE access) on the same handle until publication or cleanup.
    internal static FileStream CreateOwnedStage(string path)
    {
        var handle = CreateFileW(@"\\?\" + path, 0xC0010000u, 1, IntPtr.Zero, 1, 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid) { handle.Dispose(); throw new IOException("Profile stage could not be created."); }
        try { return new FileStream(handle, FileAccess.ReadWrite); }
        catch
        {
            byte delete=1;
            _=SetFileInformationByHandle(handle,4,ref delete,sizeof(byte));
            handle.Dispose();
            throw;
        }
    }

    internal static (int Status,int IoStatus) RenameNoteStage(FileStream stream, string fixedName, bool replace)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            !string.Equals(fixedName, DesktopNoteStore.FileName, StringComparison.Ordinal))
            throw new InvalidDataException("Unsupported note stage target.");
        return RenameFixedProfileStage(stream, fixedName, replace);
    }

    internal static (int Status,int IoStatus) RenameWidgetPositionStage(FileStream stream, bool replace)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new InvalidDataException("Unsupported desktop position stage target.");
        return RenameFixedProfileStage(stream, DesktopWidgetPositionStore.FileName, replace);
    }

    private static (int Status,int IoStatus) RenameFixedProfileStage(FileStream stream,string fixedName,bool replace)
    {
        // FILE_RENAME_INFORMATION (x64), RootDirectory=NULL, one fixed bare
        // basename in the exact source handle's existing parent. No path fallback.
        byte[] name = System.Text.Encoding.Unicode.GetBytes(fixedName);
        IntPtr data = Marshal.AllocHGlobal(24 + name.Length);
        try
        {
            Marshal.Copy(new byte[24 + name.Length], 0, data, 24 + name.Length);
            Marshal.WriteByte(data, replace ? (byte)1 : (byte)0);
            Marshal.WriteInt32(data, 16, name.Length);
            Marshal.Copy(name, 0, data + 20, name.Length);
            int status = NtSetInformationFile(stream.SafeFileHandle, out var io, data, (uint)(24 + name.Length), 10);
            return (status, unchecked((int)io.Status.ToInt64()));
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock { internal IntPtr Status; internal nuint Information; }
    [DllImport("ntdll.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtSetInformationFile(SafeFileHandle file, out IoStatusBlock io, IntPtr data, uint size, int kind);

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
