using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Nexora.App;

internal sealed partial class FrameReader
{
    // One DXGI texture per reader, opened on D3D11 and presented to WPF via D3D9Ex.
    private IntPtr context, d3d, legacy, texture, shared, surface, pending;
    private uint index;
    [StructLayout(LayoutKind.Sequential)]
    private struct Parameters
    {
        public uint Width, Height, Format, Count, Multi, Quality, Swap;
        public IntPtr Window;
        public int Windowed, Depth;
        public uint DepthFormat, Flags, Rate, Interval;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Description
    {
        public uint Width, Height, Levels, Array, Format, Count, Quality, Usage, Bind, Access, Misc;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Box { public int Left, Top, Front, Right, Bottom, Back; }
    [DllImport("d3d9.dll")] private static extern int Direct3DCreate9Ex(uint sdk, out IntPtr api);
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    private delegate int CreateEx(IntPtr api, uint adapter, int type, IntPtr focus, uint flags, ref Parameters parameters, IntPtr display, out IntPtr result);
    private delegate int CreateTexture(IntPtr self, int width, int height, int levels, int usage, int format, int pool, out IntPtr texture, ref IntPtr handle);
    private delegate int SurfaceLevel(IntPtr self, int level, out IntPtr result);
    private delegate int OpenTexture(IntPtr self, IntPtr handle, in Guid iid, out IntPtr result);
    private delegate int Resource(IntPtr self, in Guid iid, out IntPtr result);
    private delegate int Subresource(IntPtr self, out uint value);
    private delegate void Describe(IntPtr self, out Description desc);
    private delegate void CopyRegion(IntPtr self, IntPtr target, uint level, int x, int y, int z, IntPtr input, uint subresource, in Box region);
    private delegate void Flush(IntPtr self);
    private static readonly Guid TextureId = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    [StructLayout(LayoutKind.Sequential)]
    private struct SwapDescription
    {
        public int Width, Height;
        public uint Format, Stereo, Samples, Quality, Usage, Count, Scaling, Effect, Alpha, Flags;
    }
    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(in Guid iid, out IntPtr factory);
    private delegate int CreateChain(IntPtr factory, IntPtr device, IntPtr hwnd, in SwapDescription description, IntPtr fullscreen, IntPtr output, out IntPtr swap);
    private delegate int GetBuffer(IntPtr swap, uint slot, in Guid iid, out IntPtr resource);
    private delegate int PresentBuffer(IntPtr swap, int sync, int flags);
    private IntPtr swap;
    internal int LastStatus { get; private set; }
    internal IntPtr Target { get; set; }
    internal bool Submit()
    {
        if (swap == default)
        {
            Check(CreateDXGIFactory1(new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0"), out var factory));
            try
            {
                var desc = new SwapDescription { Width = Width, Height = Height, Format = 87, Samples = 1, Usage = 32, Count = 2, Effect = 4 };
                Check(Method<CreateChain>(factory, 15)(factory, device, Target, desc, default, default, out swap));
                Check(Method<GetBuffer>(swap, 9)(swap, 0, TextureId, out shared));
            }
            finally { Release(ref factory); }
        }
        Method<CopyRegion>(context, 46)(context, shared, 0, 0, 0, 0, pending, index,
            new Box { Right = Width, Bottom = Height, Back = 1 });
        int hr = Method<PresentBuffer>(swap, 8)(swap, 0, 8);
        LastStatus = hr;
        if (hr == unchecked((int)0x887A000A)) return false;
        Check(hr);
        return hr == 0;
    }

    private void ReadTexture(IntPtr buffer)
    {
        var iid = new Guid("e7174cfa-1c9e-48b1-8866-626226bfc258");
        Check(Marshal.QueryInterface(buffer, in iid, out var dxgi));
        try
        {
            Check(Method<Resource>(dxgi, 3)(dxgi, TextureId, out pending));
            Check(Method<Subresource>(dxgi, 4)(dxgi, out index));
            Method<Describe>(pending, 10)(pending, out var desc);
            if (desc.Width < Width || desc.Height < Height || desc.Count != 1 || desc.Levels != 1 ||
                index >= desc.Array || desc.Format != 87) throw new InvalidDataException($"DXGI {desc.Format}");
            if (Target != default || surface != default) return;
            lock (Gate)
            {
                if (commonApi == default) Check(Direct3DCreate9Ex(32, out commonApi));
                d3d = Retain(commonApi);
                if (commonLegacy == default)
                {
                    var p = new Parameters { Width = 1, Height = 1, Swap = 1, Window = GetDesktopWindow(), Windowed = 1 };
                    Check(Method<CreateEx>(d3d, 20)(d3d, 0, 1, p.Window, 0x46, ref p, default, out commonLegacy));
                }
                legacy = Retain(commonLegacy);
            }
            IntPtr handle = default;
            Check(Method<CreateTexture>(legacy, 23)(legacy, Width, Height, 1, 1, 21, 0, out texture, ref handle));
            Check(Method<OpenTexture>(device, 28)(device, handle, TextureId, out shared));
            Check(Method<SurfaceLevel>(texture, 18)(texture, 0, out surface));
        }
        finally { Release(ref dxgi); }
    }

    internal bool Present(D3DImage image)
    {
        if (!image.TryLock(new Duration(TimeSpan.FromMilliseconds(4)))) { image.Unlock(); return false; }
        try
        {
            image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, surface, true);
            Method<CopyRegion>(context, 46)(context, shared, 0, 0, 0, 0, pending, index,
                new Box { Right = Width, Bottom = Height, Back = 1 });
            Method<Flush>(context, 111)(context);
            image.AddDirtyRect(new Int32Rect(0, 0, Width, Height));
            return true;
        }
        finally { image.Unlock(); }
    }

    private void ReleaseTextures()
    {
        Release(ref pending);
        Release(ref surface);
        Release(ref shared); Release(ref swap);
        Release(ref texture);
        Release(ref legacy);
        Release(ref d3d);
        Release(ref context);
    }
}
