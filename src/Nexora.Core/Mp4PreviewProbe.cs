using System.Buffers.Binary;
using System.Text;

namespace Nexora.Core;

public sealed record Mp4PreviewSource(byte[] Bytes, int Width, int Height, double Seconds, double AverageFps);

/// <summary>Conservative preflight for a local, self-contained, silent AVC MP4 preview.</summary>
public static class Mp4PreviewProbe
{
    public const int MaxBytes = 256 * 1024 * 1024;

    public static Mp4PreviewSource Read(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A local MP4 is required.");
        WallpaperLibrary.RequireLocal(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        long length = stream.Length;
        if (length is < 64 or > 64 * 1024 * 1024) throw new InvalidDataException("MP4 size is outside the preview limit.");
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("MP4 changed while it was read.");
        return Parse(bytes);
    }

    public static Mp4PreviewSource Parse(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var info = Inspect(stream);
        return new(bytes, info.Width, info.Height, info.Seconds, info.AverageFps);
    }

    internal static void RequireSpace(string directory, long size)
    {
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(directory))!);
        if (drive.AvailableFreeSpace < size + 64L * 1024 * 1024)
            throw new IOException("Insufficient disk space for video copy.");
    }

    public static FileStream OpenVerified(string path, bool requireFinalPath = false)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A local MP4 is required.");
        WallpaperLibrary.RequireLocal(path);
        var file = File.OpenRead(path);
        try
        {
            if (requireFinalPath) WindowsLocalReadPath.Check(file, path);
            Inspect(file);
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    public sealed record Metadata(int Width, int Height, double Seconds, double AverageFps, double PeakFps);

    public static Metadata Inspect(Stream stream)
    {
        if (!stream.CanSeek || stream.Length is < 64 or > MaxBytes) throw new InvalidDataException("MP4 size limit.");
        try { return new Parser(new Window(stream)).Read(); }
        finally { stream.Position = 0; }
    }

    // Only metadata is parsed. Skip mdat payloads and keep a single bounded window.
    private sealed class Window(Stream stream)
    {
        private readonly byte[] buffer = new byte[32768];
        private int start = -1, available;
        public int Length { get; } = checked((int)stream.Length);
        public byte this[int index] => AsSpan(index, 1)[0];

        public ReadOnlySpan<byte> AsSpan(int offset, int count)
        {
            if (offset < 0 || count < 0 || offset > Length - count || count > buffer.Length)
                throw new InvalidDataException("Invalid MP4 offset.");
            if (start < 0 || offset < start || offset + count > start + available)
            {
                stream.Position = start = offset;
                available = Math.Min(Length - offset, buffer.Length);
                stream.ReadExactly(buffer.AsSpan(0, available));
            }
            return buffer.AsSpan(offset - start, count);
        }
    }

    private readonly record struct Atom(string Type, int Body, int End)
    {
        public int Length => End - Body;
    }

    private sealed class Parser(Window data)
    {
        private int atomCount;
        internal Metadata Read()
        {
            if (data.Length is < 64 or > MaxBytes) throw Invalid("MP4 size is outside the preview limit.");
            var top = Atoms(0, data.Length);
            if (top.Count == 0 || top[0].Type != "ftyp" ||
                top.Any(a => a.Type is not ("ftyp" or "moov" or "mdat" or "free" or "skip")))
                throw Invalid("Unsupported MP4 container.");
            var fileType = One(top, "ftyp");
            if (fileType.Length is < 8 or > 128 || fileType.Length % 4 != 0 ||
                Text(fileType.Body) is not ("isom" or "iso2" or "mp41" or "mp42" or "avc1" or "M4V "))
                throw Invalid("Unsupported MP4 file brand.");
            for (int i = fileType.Body + 8; i < fileType.End; i += 4)
                if (Text(i) is "qt  " or "dash" or "cmfc" or "cmfs")
                    throw Invalid("Fragmented and QuickTime containers are not supported.");
            var mediaData = top.Where(a => a.Type == "mdat" && a.Length > 0).ToArray();
            if (mediaData.Length == 0) throw Invalid("MP4 media data is missing.");

            var movie = Children(One(top, "moov"));
            if (movie.Any(a => a.Type is not ("mvhd" or "trak" or "udta" or "free" or "meta")))
                throw Invalid("Unsupported MP4 movie structure.");
            var clock = TimeScale(One(movie, "mvhd"));
            double duration = (double)clock.Ticks / clock.Scale;
            if (duration is <= 0 or > 180) throw Invalid("MP4 must be at most 180 seconds.");

            // This prototype intentionally accepts exactly one video track and no other media tracks.
            var track = Children(One(movie, "trak"));
            if (track.Any(a => a.Type is not ("tkhd" or "mdia" or "edts" or "udta" or "free" or "meta")))
                throw Invalid("Unsupported MP4 track.");
            foreach (var edit in track.Where(a => a.Type == "edts")) VerifyEdits(edit);
            var media = Children(One(track, "mdia"));
            if (media.Any(a => a.Type is not ("mdhd" or "hdlr" or "minf" or "elng" or "free")))
                throw Invalid("Unsupported MP4 media structure.");
            var handler = One(media, "hdlr");
            if (handler.Length < 12 || Text(handler.Body + 8) != "vide")
                throw Invalid("One video track without audio or other tracks is required.");
            var mediaClock = TimeScale(One(media, "mdhd"));
            if ((double)mediaClock.Ticks / mediaClock.Scale is <= 0 or > 180)
                throw Invalid("MP4 media duration is outside the preview limit.");

            var info = Children(One(media, "minf"));
            if (info.Any(a => a.Type is not ("vmhd" or "dinf" or "stbl" or "free")))
                throw Invalid("Unsupported MP4 media information.");
            var referenceBoxes = Children(One(info, "dinf"));
            if (referenceBoxes.Count != 1) throw Invalid("Unsupported MP4 data information.");
            var refs = One(referenceBoxes, "dref");
            if (refs.Length < 8 || U32(refs.Body) != 0 || U32(refs.Body + 4) != 1)
                throw Invalid("Unsupported MP4 data references.");
            var url = One(Atoms(refs.Body + 8, refs.End), "url ");
            if (url.Length != 4 || U32(url.Body) != 1 || url.End != refs.End || url.Body != refs.Body + 16)
                throw Invalid("External MP4 data references are not accepted.");

            var table = Children(One(info, "stbl"));
            if (table.Any(a => a.Type is not ("stsd" or "stts" or "stsc" or "stsz" or "stco" or "co64" or "stss" or "ctts" or "sdtp")))
                throw Invalid("Unsupported MP4 sample table.");
            var desc = One(table, "stsd");
            if (desc.Length < 8 || U32(desc.Body) != 0 || U32(desc.Body + 4) != 1)
                throw Invalid("Unsupported MP4 sample descriptions.");
            var samples = Atoms(desc.Body + 8, desc.End);
            if (samples.Count != 1 || samples[0].Type != "avc1" || samples[0].Length < 86)
                throw Invalid("An AVC/H.264 MP4 sample entry is required.");
            var codec = samples[0];
            int width = U16(codec.Body + 24), height = U16(codec.Body + 26);
            if (U16(codec.Body + 6) != 1 || width is < 1 or > 3840 || height is < 1 or > 3840 ||
                (long)width * height > 8_294_400)
                throw Invalid("MP4 exceeds the 4K preview budget or uses another data reference.");
            var settings = Atoms(codec.Body + 78, codec.End);
            if (settings.Any(a => a.Type is not ("avcC" or "pasp" or "colr" or "clap" or "btrt" or "fiel")) || One(settings, "avcC").Length < 7)
                throw Invalid("Unsupported AVC decoder configuration.");

            var timing = One(table, "stts");
            if (timing.Length < 16 || U32(timing.Body) != 0)
                throw Invalid("MP4 frame timing is missing.");
            uint rows = U32(timing.Body + 4);
            if (rows is < 1 or > 10800 || timing.Length != 8 + 8L * rows)
                throw Invalid("MP4 frame timing exceeds the preview limit.");
            long ticks = 0, frames = 0;
            uint shortestFrame = uint.MaxValue;
            for (int offset = timing.Body + 8; offset < timing.End; offset += 8)
            {
                uint count = U32(offset), delta = U32(offset + 4);
                if (count is 0 or > 10800 || delta == 0 || 60L * delta < mediaClock.Scale)
                    throw Invalid("MP4 frame rate exceeds 60 FPS or has invalid timing.");
                shortestFrame = Math.Min(shortestFrame, delta);
                frames += count;
                ticks += (long)count * delta;
                if (frames > 10800 || ticks > 180L * mediaClock.Scale) throw Invalid("MP4 frame budget exceeded.");
            }
            VerifyChunkRanges(table, mediaData, (int)frames);
            return new(width, height, duration, (double)frames * mediaClock.Scale / ticks, (double)mediaClock.Scale / shortestFrame);
        }

        private void VerifyEdits(Atom edit)
        {
            var entries = Children(edit);
            if (entries.Count != 1) throw Invalid("Unsupported MP4 edit list.");
            var box = One(entries, "elst");
            if (box.Length < 8 || data[box.Body] > 1) throw Invalid("Invalid MP4 edit list.");
            uint rows = U32(box.Body + 4);
            int size = data[box.Body] == 0 ? 12 : 20;
            if (rows is < 1 or > 8 || box.Length != 8 + rows * size)
                throw Invalid("Invalid MP4 edit length.");
            for (int p = box.Body + 8; p < box.End; p += size)
                if (U32(p + size - 4) != 0x00010000u)
                    throw Invalid("Variable playback speed is not supported.");
        }

        private void VerifyChunkRanges(List<Atom> table, Atom[] mediaData, int numFrames)
        {
            var sizes = One(table, "stsz");
            if (sizes.Length < 12 || U32(sizes.Body) != 0 || U32(sizes.Body + 8) != numFrames)
                throw Invalid("MP4 sample sizes do not match the frame table.");
            uint common = U32(sizes.Body + 4);
            if (sizes.Length != (common == 0 ? 12 + numFrames * 4 : 12))
                throw Invalid("MP4 sample sizes are malformed.");
            var offsets = table.Where(a => a.Type is "stco" or "co64").Take(2).ToArray();
            if (offsets.Length != 1 || offsets[0].Length < 12 || U32(offsets[0].Body) != 0)
                throw Invalid("MP4 chunk offsets are invalid.");
            var offsetBox = offsets[0];
            int offsetWidth = offsetBox.Type == "stco" ? 4 : 8;
            uint chunks = U32(offsetBox.Body + 4);
            if (chunks == 0 || chunks > numFrames || offsetBox.Length != 8 + (long)offsetWidth * chunks)
                throw Invalid("MP4 chunk count is invalid.");

            var mapping = One(table, "stsc");
            if (mapping.Length < 20 || U32(mapping.Body) != 0)
                throw Invalid("MP4 chunk mapping is missing.");
            uint mapCount = U32(mapping.Body + 4);
            if (mapCount == 0 || mapCount > chunks || mapping.Length != 8 + 12L * mapCount)
                throw Invalid("MP4 chunk mapping is invalid.");
            var runs = new List<(uint First, uint Samples)>();
            for (int p = mapping.Body + 8; p < mapping.End; p += 12)
            {
                uint first = U32(p), count = U32(p + 4);
                if (first == 0 || first > chunks || count == 0 || count > numFrames || U32(p + 8) != 1 ||
                    (runs.Count == 0 ? first != 1 : first <= runs[^1].First))
                    throw Invalid("MP4 chunk mapping is invalid.");
                runs.Add((first, count));
            }

            int sample = 0, group = 0;
            ulong priorEnd = 0;
            for (uint chunk = 1; chunk <= chunks; chunk++)
            {
                if (group + 1 < runs.Count && runs[group + 1].First == chunk) group++;
                int offsetPos = offsetBox.Body + 8 + ((int)chunk - 1) * offsetWidth;
                ulong start = offsetWidth == 4 ? U32(offsetPos) :
                    BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offsetPos, 8));
                if (start < priorEnd || start >= (ulong)data.Length) throw Invalid("MP4 chunks are outside the local data.");
                ulong end = start;
                for (uint n = 0; n < runs[group].Samples; n++)
                {
                    if (sample >= numFrames) throw Invalid("MP4 chunk mapping exceeds the sample count.");
                    uint length = common == 0 ? U32(sizes.Body + 12 + sample * 4) : common;
                    if (length == 0 || length > data.Length) throw Invalid("MP4 sample length is invalid.");
                    end += length;
                    if (end > (ulong)data.Length) throw Invalid("MP4 sample uses data outside the file.");
                    sample++;
                }
                if (!mediaData.Any(a => start >= (ulong)a.Body && end <= (ulong)a.End))
                    throw Invalid("MP4 sample uses data outside a local mdat box.");
                priorEnd = end;
            }
            if (sample != numFrames) throw Invalid("MP4 chunk mapping does not account for every sample.");
        }

        private (uint Scale, ulong Ticks) TimeScale(Atom atom)
        {
            if (atom.Length < 20) throw Invalid("MP4 time header is truncated.");
            byte version = data[atom.Body];
            uint scale;
            ulong ticks;
            if (version == 0)
            {
                scale = U32(atom.Body + 12);
                ticks = U32(atom.Body + 16);
            }
            else if (version == 1 && atom.Length >= 32)
            {
                scale = U32(atom.Body + 20);
                ticks = BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(atom.Body + 24, 8));
            }
            else throw Invalid("Unsupported MP4 time header.");
            if (scale == 0 || ticks == 0) throw Invalid("Invalid MP4 duration.");
            return (scale, ticks);
        }

        private List<Atom> Children(Atom parent) => Atoms(parent.Body, parent.End);
        private static Atom One(List<Atom> atoms, string name)
        {
            var match = atoms.Where(a => a.Type == name).Take(2).ToArray();
            if (match.Length != 1) throw Invalid("Expected exactly one " + name + " box.");
            return match[0];
        }

        private List<Atom> Atoms(int start, int end)
        {
            var list = new List<Atom>();
            for (int offset = start; offset < end;)
            {
                if (end - offset < 8 || ++atomCount > 4096) throw Invalid("Malformed or excessive MP4 boxes.");
                uint size = U32(offset);
                string type = Text(offset + 4);
                if (size < 8 || size > (uint)(end - offset))
                    throw Invalid("Unsupported or truncated MP4 box size.");
                list.Add(new(type, offset + 8, offset + (int)size));
                offset += (int)size;
            }
            return list;
        }

        private string Text(int offset) => Encoding.ASCII.GetString(data.AsSpan(offset, 4));
        private uint U32(int offset) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
        private ushort U16(int offset) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2));
        private static InvalidDataException Invalid(string reason) => new(reason);
    }
}
