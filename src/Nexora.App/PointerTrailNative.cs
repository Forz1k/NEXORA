using System;
using System.IO;
using System.Runtime.InteropServices;
using Nexora.Core;

namespace Nexora.App;

internal static class PointerTrailNative
{
    internal static bool Supported =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19045) &&
        Environment.UserInteractive && !System.Windows.Forms.SystemInformation.TerminalServerSession;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetParameter(uint action, uint value, out int data, uint flags);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetParameter(uint action, uint value, IntPtr data, uint flags);

    internal static int? Read() =>
        Supported && GetParameter(0x005E, 0, out int value, 0) ? value : null;

    // Do not write to the user's profile (SPIF_UPDATEINIFILE is intentionally omitted).
    internal static bool Write(int value) =>
        Supported && value is >= 0 and <= 32 && SetParameter(0x005D, (uint)value, IntPtr.Zero, 0);

    internal static PointerTrailPreview Open(string profile) =>
        new(Path.Combine(profile, "customizer"), Read, Write);
}
