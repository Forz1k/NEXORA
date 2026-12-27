using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Nexora.App;

// MF's existing source reader opens the video by name. Keep each ordinary ancestor
// in place through decode, pausing and replay; never request write/delete access.
internal sealed class DesktopVideoDirectoryPins : IDisposable
{
    private readonly List<SafeFileHandle> handles = [];
    internal static DesktopVideoDirectoryPins Acquire(string root, string videoHash)
    {
        if (!Path.IsPathFullyQualified(root) || videoHash is not { Length: 64 } ||
            !System.Linq.Enumerable.All(videoHash, char.IsAsciiHexDigit)) throw new InvalidDataException();
        var dirs = new Stack<string>();
        var clip = Path.GetFullPath(Path.Combine(root, "video-library-v1", videoHash));
        string? drive = Path.GetPathRoot(clip);
        if (drive is not { Length: 3 } || new DriveInfo(drive).DriveType != DriveType.Fixed)
            throw new InvalidDataException("A fixed local video library is required.");
        for (string? p = clip; p is not null && p != drive; p = Path.GetDirectoryName(p))
        {
            if (dirs.Count >= 64) throw new InvalidDataException("Profile nesting exceeds the worker limit.");
            dirs.Push(p);
        }
        var result = new DesktopVideoDirectoryPins();
        try
        {
            foreach (var p in dirs)
            {
                var h = CreateFileW(p, 0x80 /* FILE_READ_ATTRIBUTES */, 3 /* no DELETE sharing */,
                    IntPtr.Zero, 3 /* OPEN_EXISTING */, 0x02200000 /* BACKUP_SEMANTICS | OPEN_REPARSE_POINT */, IntPtr.Zero);
                result.handles.Add(h);
                if (h.IsInvalid || !GetFileInformationByHandleEx(h, 9 /* FileAttributeTagInfo */, out var attrs, 8) ||
                    (attrs.Attributes & (0x10 | 0x400)) != 0x10 || attrs.Tag != 0)
                    throw new IOException("Cannot bind the library directory for playback.");
            }
            return result;
        }
        catch { result.Dispose(); throw; }
    }
    // GIF bytes are decoded from a held immutable snapshot rather than
    // reopened by path. Still pin its exact managed NTFS ancestor chain.
    internal static DesktopVideoDirectoryPins AcquireGif(string root)=>AcquireFixedNtfs(root,"gif-library-v1");
    internal static DesktopVideoDirectoryPins AcquirePlaylistVideo(string root,string hash)
    {
        if(hash is not {Length:64}||!System.Linq.Enumerable.All(hash,c=>char.IsAsciiDigit(c)||c is >= 'A' and <= 'F'))
            throw new InvalidDataException("Invalid playlist video identity.");
        return AcquireFixedNtfs(root,Path.Combine("video-library-v1",hash));
    }
    private static DesktopVideoDirectoryPins AcquireFixedNtfs(string root,string fixedFolder)
    {
        if(!Path.IsPathFullyQualified(root))throw new InvalidDataException("Verified profile required.");
        string folder=Path.GetFullPath(Path.Combine(root,fixedFolder));
        string? drive=Path.GetPathRoot(folder);
        if(drive is not { Length:3 } || new DriveInfo(drive) is not {DriveType:DriveType.Fixed} disk ||
            !string.Equals(disk.DriveFormat,"NTFS",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Fixed local NTFS required.");
        var chain=new Stack<string>();
        for(string? p=folder;p is not null && !string.Equals(p,drive,StringComparison.OrdinalIgnoreCase);p=Path.GetDirectoryName(p))
        {if(chain.Count>=64)throw new InvalidDataException("Profile nesting exceeds worker limit.");chain.Push(p);}
        var result=new DesktopVideoDirectoryPins();
        try
        {
            foreach(var part in chain)result.handles.Add(Nexora.Core.NativeRuntimePackagePin.PinPackageDirectory(part));
            return result;
        }
        catch{result.Dispose();throw;}
    }

    public void Dispose()
    {
        for (int i = handles.Count - 1; i >= 0; i--) handles[i].Dispose();
        handles.Clear();
    }
    [StructLayout(LayoutKind.Sequential)] private struct TagInfo { public uint Attributes, Tag; }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling=true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int cls, out TagInfo info, uint size);
}
