using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Nexora.Core;

namespace Nexora.App;

// Shared exact owned input lease for both the production worker and the
// isolated renderer proof. No source path enters via the private channel.
internal static class DesktopWorkerMedia
{
    internal readonly record struct Lease(DesktopVideoDirectoryPins Pins,FileStream File,GifPreviewSource? Gif,string? PlaybackPath);
    internal static Task<Lease> OpenAsync(string profileRoot,DesktopWallpaperSelectionStore config,
        DesktopWallpaperSelection choice,bool playlist,CancellationToken token,bool pair=false)=>Task.Run(async ()=>
    {
        bool gif=choice.SourceKind==DesktopWallpaperSource.Gif;
        var pins=gif?DesktopVideoDirectoryPins.AcquireGif(profileRoot):(playlist||pair)?
            DesktopVideoDirectoryPins.AcquirePlaylistVideo(profileRoot,choice.VideoHash):DesktopVideoDirectoryPins.Acquire(profileRoot,choice.VideoHash);
        try
        {
            if(gif)
            {
                var imported=await config.OpenImportedGifAsync(choice,token).ConfigureAwait(false);
                if(pair&&!DesktopWallpaperPair.AllowsGif(imported.Source))
                {imported.File.Dispose();throw new InvalidDataException("Paired GIF exceeds the decoded frame budget.");}
                return new Lease(pins,imported.File,imported.Source,null);
            }
            // FileStreams created from a held native handle have no useful
            // Name. The strict playlist path is the same fixed SHA directory
            // and basename verified through that exact held handle.
            string? path=(playlist||pair)?config.ImportedVideoPath(choice):null;
            var file=await config.OpenImportedAsync(choice,token,strictPlaylistIdentity:playlist||pair,pairBudget:pair).ConfigureAwait(false);
            return new Lease(pins,file,null,path??file.Name);
        }
        catch{pins.Dispose();throw;}
    },token);
}
