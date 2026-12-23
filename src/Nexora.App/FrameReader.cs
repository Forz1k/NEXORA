using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Nexora.App;

// Synchronous IMFSourceReader. All interfaces belong to one worker and never escape it.
// Slots follow mfobjects.h and mfreadwrite.h, including IUnknown (0..2).
internal sealed partial class FrameReader : IDisposable
{
    private const int Video = -4; // MF_SOURCE_READER_FIRST_VIDEO_STREAM
    private IntPtr reader;
    private static readonly object Gate = new();
    private static bool initialized, closing;
    private static int active;
    private bool registered;

    private static void ShutdownIfIdle()
    {
        if (closing && initialized && active == 0)
        {
            initialized = false;
            Release(ref commonContext); Release(ref commonDevice);
            Release(ref commonLegacy); Release(ref commonApi);
            MFShutdown();
        }
    }

    private static readonly System.Threading.Timer idleTrim = new(_ => TrimIdleDevices());
    internal static void ScheduleTrim()
    {
        lock (Gate) if (!closing) idleTrim.Change(3000, System.Threading.Timeout.Infinite);
    }

    private static void TrimIdleDevices()
    {
        lock (Gate)
        {
            if (active != 0) return;
            Release(ref commonContext); Release(ref commonDevice);
            Release(ref commonLegacy); Release(ref commonApi);
        }
    }

    internal static void Shutdown()
    {
        lock (Gate) { closing = true; ShutdownIfIdle(); }
    }
    internal int Width { get; }
    internal int Height { get; }
    private int stride, surfaceHeight;
    private delegate int GetGuid(IntPtr self, in Guid key, out Guid value);

    private void CheckFormat()
    {
        IntPtr type = default;
        try
        {
            Check(Method<GetTypeAt>(reader, 6)(reader, Video, out type));
            Check(Method<GetGuid>(type, 10)(type, new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), out var subtype));
            Check(Method<GetSize>(type, 8)(type, new Guid("1652c33d-d6b2-4012-b834-72030849a37d"), out ulong size));
            surfaceHeight = (int)size;
            if (subtype != new Guid(device == default ? "00000016-0000-0010-8000-00aa00389b71" : "00000015-0000-0010-8000-00aa00389b71") ||
                (int)(size >> 32) < Width || (int)(size >> 32) > Width + 31 || surfaceHeight < Height || surfaceHeight > Height + 31) throw new InvalidDataException("Unexpected format");
            if (Method<GetInt>(type, 7)(type, new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"), out stride) < 0)
                stride = -(int)(size >> 32) * 4;
            if (Math.Abs((long)stride) < Width * 4 || Math.Abs((long)stride) > 32768)
                throw new InvalidDataException("Frame stride");
        }
        finally { Release(ref type); }
    }
    internal long Timestamp { get; private set; }

    [DllImport("mfplat.dll")] private static extern int MFStartup(int version, int flags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(out IntPtr attributes, int size);
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MFCreateSourceReaderFromURL(string path, IntPtr attributes, out IntPtr source);

    private delegate int SetUInt(IntPtr self, in Guid key, int value);
    private delegate int SetGuid(IntPtr self, in Guid key, in Guid value);
    private delegate int GetSize(IntPtr self, in Guid key, out ulong value);
    private delegate int GetInt(IntPtr self, in Guid key, out int value);
    private delegate int SetType(IntPtr self, int stream, IntPtr reserved, IntPtr type);
    private delegate int GetTypeAt(IntPtr self, int stream, out IntPtr type);
    private delegate int ReadSample(IntPtr self, int stream, int flags, out int actual, out int status, out long pts, out IntPtr sample);
    private delegate int ToBuffer(IntPtr self, out IntPtr buffer);
    private delegate int LockBuffer(IntPtr self, out IntPtr data, out int max, out int length);
    private delegate int UnlockBuffer(IntPtr self);
    private static T Method<T>(IntPtr self, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self), slot * IntPtr.Size));

    private static void Check(int result) { if (result < 0) throw new COMException($"Media Foundation 0x{result:X8}", result); }
    private static void Release(ref IntPtr p) { if (p != IntPtr.Zero) Marshal.Release(p); p = IntPtr.Zero; }

    private IntPtr manager, device;
    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags,
        IntPtr levels, int count, int sdk, out IntPtr device, out int feature, out IntPtr context);
    [DllImport("mfplat.dll")] private static extern int MFCreateDXGIDeviceManager(out uint token, out IntPtr manager);
    private delegate int ResetDevice(IntPtr self, IntPtr device, uint token);
    private delegate int SetUnknown(IntPtr self, in Guid key, IntPtr value);
    private delegate int Protect(IntPtr self, int enabled);

    private static IntPtr commonDevice, commonContext, commonLegacy, commonApi;
    private static IntPtr Retain(IntPtr value) { Marshal.AddRef(value); return value; }

    private void EnableVideo(IntPtr attributes)
    {
        lock (Gate)
        {
            if (commonDevice == default)
                Check(D3D11CreateDevice(default, 1, default, 0x820, default, 0, 7, out commonDevice, out _, out commonContext));
            device = Retain(commonDevice);
            context = Retain(commonContext);
        }
        var iid = new Guid("9b7e4e00-342c-4106-a19f-4f2704f689f0");
        Check(Marshal.QueryInterface(device, in iid, out var multithread));
        try { Method<Protect>(multithread, 5)(multithread, 1); }
        finally { Release(ref multithread); }
        Check(MFCreateDXGIDeviceManager(out uint token, out manager));
        Check(Method<ResetDevice>(manager, 7)(manager, device, token));
        Check(Method<SetUnknown>(attributes, 27)(attributes, new Guid("ec822da2-e1e9-4b29-a0d8-563c719f5269"), manager));
        Check(Method<SetUInt>(attributes, 21)(attributes, new Guid("a634a91c-822b-41b9-a494-4de4643612b0"), 1));
        Check(Method<SetUInt>(attributes, 21)(attributes, new Guid("0f81da2c-b537-4672-a8b2-a681b17307a3"), 1));
    }

    internal FrameReader(string path, bool accelerated = true)
    {
        IntPtr attributes = default, format = default, actual = default;
        try
        {
            lock (Gate)
            {
                if (closing) throw new OperationCanceledException();
                if (!initialized) { Check(MFStartup(0x20070, 1)); initialized = true; }
                idleTrim.Change(System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
                active++;
                registered = true;
            }
            Check(MFCreateAttributes(out attributes, 3));
            if (accelerated) EnableVideo(attributes);
            else
            Check(Method<SetUInt>(attributes, 21)(attributes, new Guid("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d"), 1));
            Check(MFCreateSourceReaderFromURL(path, attributes, out reader));
            Check(MFCreateMediaType(out format));
            var set = Method<SetGuid>(format, 24);
            Check(set(format, new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), new Guid("73646976-0000-0010-8000-00aa00389b71")));
            Check(set(format, new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), new Guid(device == default ? "00000016-0000-0010-8000-00aa00389b71" : "00000015-0000-0010-8000-00aa00389b71")));
            Check(Method<SetType>(reader, 7)(reader, Video, IntPtr.Zero, format));
            Check(Method<GetTypeAt>(reader, 6)(reader, Video, out actual));
            Check(Method<GetSize>(actual, 8)(actual, new Guid("1652c33d-d6b2-4012-b834-72030849a37d"), out ulong size));
            Width = (int)(size >> 32);
            Height = (int)size;
            if (Width is <= 0 or > 4096 || Height is <= 0 or > 4096 || (long)Width * Height > 8294400)
                throw new InvalidDataException("Frame size");
            CheckFormat();
        }
        catch
        {
            Release(ref actual); Release(ref format); Release(ref attributes);
            Dispose();
            throw;
        }
        finally { Release(ref actual); Release(ref format); Release(ref attributes); }
    }

    private IntPtr held;
    internal bool Next(byte[]? pixels)
    {
        int row = Width * 4;
        Release(ref pending); Release(ref held);
        if (pixels != null && pixels.Length < row * Height) throw new ArgumentException(nameof(pixels));
        for (int attempt = 0; attempt < 16; attempt++)
        {
            IntPtr sample = default, buffer = default;
            try
            {
                Check(Method<ReadSample>(reader, 9)(reader, Video, 0, out _, out int flags, out long ticks, out sample));
                if ((flags & 1) != 0) throw new InvalidDataException("Reader error");
                if ((flags & 0x30) != 0) CheckFormat();
                if ((flags & 2) != 0) return false;
                if (sample == IntPtr.Zero) continue;
                Check(Method<ToBuffer>(sample, 41)(sample, out buffer));
                if (pixels == null)
                {
                    ReadTexture(buffer);
                    held = sample;
                    sample = default;
                    Timestamp = ticks;
                    return true;
                }
                Check(Method<LockBuffer>(buffer, 3)(buffer, out var data, out int max, out int length));
                try
                {
                    if (data == IntPtr.Zero || length > max || length < (surfaceHeight-1)*Math.Abs(stride)+row)
                        throw new InvalidDataException("Short frame");
                    if (stride == row) Marshal.Copy(data, pixels, 0, row * Height);
                    else for (int y = 0; y < Height; y++)
                        Marshal.Copy(data + (stride < 0 ? surfaceHeight-1-y : y) * Math.Abs(stride), pixels, y * row, row);
                    Timestamp = ticks;
                    return true;
                }
                finally { Check(Method<UnlockBuffer>(buffer, 4)(buffer)); }
            }
            finally { Release(ref buffer); Release(ref sample); }
        }
        throw new InvalidDataException("Too many empty samples");
    }

    public void Dispose()
    {
        Release(ref held); ReleaseTextures(); Release(ref reader); Release(ref manager); Release(ref device);
        lock (Gate)
        {
            if (registered) { active--; registered = false; }
            ShutdownIfIdle();
        }
    }
}
