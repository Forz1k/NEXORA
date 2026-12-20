using System.Text;

namespace Nexora.Core;

internal static class PriorityLeaseControl
{
    // Private ASCII commands are short and pipe EOF/invalid input must not authorize an action.
    // The guard separately limits how long the anonymous read may block.
    internal static string? ReadBoundedLine(TextReader reader)
    {
        const int limit=96;
        var line=new StringBuilder(32);
        while (true)
        {
            int next=reader.Read();
            if (next=='\n' || (next=='\r' && reader.Read()=='\n')) return line.ToString();
            if (next is < 32 or > 126 || line.Length==limit) return null;
            line.Append((char)next);
        }
    }
}
