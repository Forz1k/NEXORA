using System.Globalization;
using System.Text;

namespace Nexora.Core;

// Read-only format verification for the rotated generation produced by LocalLog.
// The normal cleanup planner has no category for this file.
internal static class CareArchiveObservation
{
    internal const int MinBytes = 128 * 1024, MaxBytes = 256 * 1024;
    internal const string Leaf = "nexora.log.1";
    internal const int EntryLimit = 4096;

    internal static bool Complete(Stream input)
    {
        long left = input.Length;
        if(left is < MinBytes or > MaxBytes)return false;
        Span<byte> block=stackalloc byte[4096];
        Span<byte> line=stackalloc byte[512];
        Span<char> stamp=stackalloc char[33];
        Span<char> canonical=stackalloc char[33];
        input.Position=0;
        int used=0;
        bool known=false;
        while(left>0)
        {
            int n=(int)Math.Min(left,block.Length);
            input.ReadExactly(block[..n]);
            left-=n;
            foreach(byte value in block[..n])
            {
                if(value==(byte)'\n')
                {
                    if(used<35 || line[33]!=(byte)' ' || !line[27..33].SequenceEqual("+00:00"u8) ||
                         line[..33].IndexOfAnyInRange((byte)128,byte.MaxValue)>=0)return false;
                    Encoding.ASCII.GetChars(line[..33],stamp);
                    if(!DateTimeOffset.TryParseExact(stamp,"O",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time) ||
                        !time.TryFormat(canonical,out int units,"O",CultureInfo.InvariantCulture) ||
                        units!=stamp.Length || !stamp.SequenceEqual(canonical))return false;
                    var token=line[34..used];
                    if(!char.IsAsciiLetter((char)token[0]))return false;
                    foreach(byte b in token)
                        if(!char.IsAsciiLetterOrDigit((char)b) && b is not ((byte)'_' or (byte)'.' or (byte)'-'))return false;
                    known|=Named(token,"settings_"u8)||Named(token,"wallpaper_"u8)||
                           Named(token,"preview_cache_clean_"u8)||Named(token,"gaming_"u8);
                    used=0;
                }
                else
                {
                    if(used==line.Length)return false;
                    line[used++]=value;
                }
            }
        }
        return known && used==0;

        static bool Named(ReadOnlySpan<byte> token, ReadOnlySpan<byte> prefix) =>
            token.Length > prefix.Length && token.StartsWith(prefix);
    }
}
