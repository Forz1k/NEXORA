using System;
using System.Runtime.InteropServices;

namespace Nexora.App;

/// <summary>Launches only the registered Microsoft Calculator in the current Windows session.</summary>
internal static class WindowsCalculator
{
    private const string PackageFamily = "Microsoft.WindowsCalculator_8wekyb3d8bbwe";
    private const string AppUserModelId = PackageFamily + "!App";
    private const int ErrorInsufficientBuffer = 122;
    private static readonly Guid ActivationManagerClass = new("45BA127D-10A8-46EA-8AB7-56EA9078943C");

    internal static bool IsRegistered()
    {
        uint count = 0, chars = 0;
        // A size-only query: no other account, installation or shell changes.
        int result = GetPackagesByPackageFamily(PackageFamily, ref count, IntPtr.Zero, ref chars, IntPtr.Zero);
        return (result is 0 or ErrorInsufficientBuffer) && count > 0;
    }

    internal static bool TryActivate()
    {
        if (!IsRegistered()) return false;
        try
        {
            var type = Type.GetTypeFromCLSID(ActivationManagerClass, throwOnError: true)!;
            if (Activator.CreateInstance(type) is not IApplicationActivationManager manager) return false;
            const uint aoNone = 0;
            return manager.ActivateApplication(AppUserModelId, null, aoNone, out uint pid) >= 0 && pid != 0;
        }
        catch (COMException) { return false; }
        catch (InvalidCastException) { return false; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(
        string packageFamilyName, ref uint count, IntPtr packageFullNames, ref uint bufferLength, IntPtr buffer);

    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication(
            [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)] string? arguments, uint options, out uint processId);
    }
}
