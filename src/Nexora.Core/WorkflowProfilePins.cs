using Microsoft.Win32.SafeHandles;

namespace Nexora.Core;

// A bounded trusted profile chain (never an arbitrary user-selected path).
// Windows fixed NTFS only. Existing ancestors are held during traversal,
// read and publication. On Linux this is a fixture-only pathname guard.
internal sealed class WorkflowProfilePins : IDisposable
{
    private readonly Stack<SafeFileHandle> pins=[];
    internal bool Exists {get;private set;}
    internal WorkflowProfilePins(string root,bool create)
    {
        try
        {
            string drive=Path.GetPathRoot(root)??"";
            if(OperatingSystem.IsWindows()&&(drive.Length!=3||drive[1]!=':'||
                new DriveInfo(drive) is not {DriveType:DriveType.Fixed} disk||
                !string.Equals(disk.DriveFormat,"NTFS",StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Workflow profile requires fixed local NTFS.");
            var chain=new Stack<string>();
            for(string? part=root;part is not null;part=Path.GetDirectoryName(part))
            {
                if(chain.Count>=64||part.Length>1024)throw new InvalidDataException("Workflow profile path bound.");
                chain.Push(part);
            }
            foreach(var part in chain)
            {
                FileAttributes attrs;
                try{attrs=File.GetAttributes(part);}
                catch(Exception e) when(e is FileNotFoundException or DirectoryNotFoundException)
                {
                    if(!create)return;
                    // Every existing parent is already held, and the newly
                    // created leaf will itself be checked with OPEN_REPARSE_POINT.
                    Directory.CreateDirectory(part);
                    attrs=File.GetAttributes(part);
                }
                if((attrs&FileAttributes.Directory)==0||
                    (attrs&(FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Device|(FileAttributes)0x40000|(FileAttributes)0x400000))!=0)
                    throw new InvalidDataException("Redirected or unavailable workflow profile.");
                if(OperatingSystem.IsWindows()&&!string.Equals(part,drive,StringComparison.OrdinalIgnoreCase))pins.Push(WindowsCatalogFile.PinWorkflowDirectory(part));
            }
            Exists=true;
        }
        catch{Dispose();throw;}
    }
    public void Dispose(){while(pins.TryPop(out var handle))handle.Dispose();}
}
