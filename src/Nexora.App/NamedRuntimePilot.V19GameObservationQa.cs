using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Nexora.Core;

namespace Nexora.App;

internal static partial class NamedRuntimePilot
{
    // Real Windows process observation using only our exact disposable Host and default
    // inherited-stdio Hello/EOF. No game, listener, desktop/window action or OS setting.
    private static async Task<string?> QaV19OwnedGameObservation(VerifiedHost package)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows") return null;
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        WallpaperLibrary.RequireLocal(root);
        var drive = new DriveInfo(Path.GetPathRoot(root)!);
        if (drive.DriveType != DriveType.Fixed || !string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Owned observation requires fixed NTFS.");
        string fixture = Path.Combine(root, "NEXORA-v19-observed-"+Guid.NewGuid().ToString("N"));
        string exe = Path.Combine(fixture,"nx19"+Guid.NewGuid().ToString("N")[..16]+".exe");
        string libraryPath = Path.Combine(fixture,"gaming-library-v1.json");
        if (Directory.Exists(fixture) || File.Exists(fixture) || !GameProcessProbe.IsLocalGamePath(exe) || exe.Length > 240)
            throw new InvalidDataException("Invalid owned observation path.");
        var pins = new Stack<SafeFileHandle>();
        bool created = false, wroteExe = false, wroteLibrary = false;
        try
        {
            Directory.CreateDirectory(fixture);
            created = true;
            var chain = new Stack<string>();
            for (string? p = fixture; p is not null && !string.Equals(p,drive.RootDirectory.FullName,StringComparison.OrdinalIgnoreCase);
                p = Path.GetDirectoryName(p))
                chain.Push(p);
            if (chain.Count > 64) throw new InvalidDataException("Owned observation path is too deep.");
            foreach (var part in chain)
            {
                var pinned = CreateFileW(part,0x80,3,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
                pins.Push(pinned);
                VerifiedHost.RequireExact(pinned,part,true);
            }
            // The input is already pinned against changes by VerifiedHost. The copied
            // executable is independently re-hashed while its no-write/delete handle is held.
            using (var source = File.OpenRead(package.PathName))
            using (var copy = new FileStream(exe,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                wroteExe = true;
                source.CopyTo(copy);
                copy.Flush(flushToDisk:true);
            }
            using var held = new FileStream(exe,FileMode.Open,FileAccess.Read,FileShare.Read);
            VerifiedHost.RequireExact(held.SafeFileHandle,exe,false);
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(held),Convert.FromHexString(HostHash!)))
                throw new InvalidDataException("Owned observation executable digest mismatch.");

            new GameLibraryStore(fixture).Save(new([new GameProfile("Synthetic owned Host",exe,true)],[]));
            wroteLibrary = true;
            var states = new List<bool>();
            using var observer = new DesktopGameObserverV19(fixture,states.Add);
            observer.Start();
            if (!observer.IsObservingProfiles || states.Count != 0)
                throw new InvalidDataException("Owned observation armed an impossible initial hold.");

            var startInfo = new ProcessStartInfo(exe) {
                UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=fixture,
                RedirectStandardInput=true, RedirectStandardOutput=true,
                StandardInputEncoding=new UTF8Encoding(encoderShouldEmitUTF8Identifier:false)
            };
            startInfo.Environment.Remove("PATH");
            using var child = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start owned observation fixture.");
            try
            {
                _ = child.SafeHandle; // Pin only the process we just created.
                int pid = child.Id;
                long born = child.StartTime.ToUniversalTime().ToFileTimeUtc();
                var input = child.StandardInput.BaseStream;
                var output = child.StandardOutput.BaseStream;
                using var expiry = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var request = new byte[16];
                var reply = new byte[16];
                "NX10"u8.CopyTo(request);
                request[4]=1; request[6]=1; // Version 1, Hello, zero-byte request body.
                uint message = 0;
                while (states.Count == 0)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(8),++message);
                    await input.WriteAsync(request,expiry.Token);
                    await input.FlushAsync(expiry.Token);
                    await output.ReadExactlyAsync(reply,expiry.Token);
                    request[7]=0x80;
                    if (!request.AsSpan().SequenceEqual(reply)) throw new InvalidDataException("Unexpected owned Host Hello reply.");
                    request[7]=0;
                    await Task.Delay(750,expiry.Token);
                }
                if (!states.SequenceEqual([true]) || child.HasExited || born <= 0 ||
                    GameProcessProbe.Observe(exe) != (GamePresence.Running,new GameProcessGeneration(pid,born)))
                    throw new InvalidDataException("Automatic hold did not coincide with the exact running child.");
                child.StandardInput.Close();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
                if (child.ExitCode != 0) throw new InvalidDataException("Owned observation fixture did not exit naturally.");
                long waited = Stopwatch.GetTimestamp();
                while (states.Count == 1 && Stopwatch.GetElapsedTime(waited)<TimeSpan.FromSeconds(13))
                    await Task.Delay(50);
                if (!states.SequenceEqual([true,false]))
                    throw new InvalidDataException("Automatic hold did not release on owned fixture exit.");
                return FormattableString.Invariant($"NEXORA V19 auto game observer: pid={pid} creationFileTime={born} childExit=0 hold=1 release=1");
            }
            finally
            {
                child.StandardInput.Close();
                try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1)); }
                catch (TimeoutException) { StopOwnedFixture(child); }
            }
        }
        finally
        {
            while (pins.TryPop(out var dir)) dir.Dispose();
            if (wroteLibrary) File.Delete(libraryPath);
            if (wroteExe) File.Delete(exe);
            if (created) Directory.Delete(fixture,recursive:false);
        }
    }
}
