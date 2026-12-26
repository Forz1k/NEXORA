using System.Net;
using Net.Codecrete.QrCodeGenerator;

namespace Nexora.Connect;

// QR data originates only from the already-verified listening IP and port.
// It cannot accept text, an invitation, a credential or a caller-provided URI.
internal sealed record PairingQr(string Origin, string[] Rows)
{
    internal const int QuietZone = 4;
    internal static PairingQr? Create(IPAddress address, int port)
    {
        if (port is < 1 or > 65535 ||
            (!IPAddress.Loopback.Equals(address) && PrivateLanPolicy.ParsePrivate(address.ToString()) is null))
            return null;
        var origin = FormattableString.Invariant($"https://{address}:{port}");
        var qr = QrCode.EncodeText(origin, QrCode.Ecc.Medium);
        // IPv4 HTTPS origin is <= 29 ASCII characters; refuse unexpected symbol growth.
        if (qr.Size is < 21 or > 33) return null;
        var side = qr.Size + 2 * QuietZone;
        var rows = new string[side];
        for (int y = 0; y < side; y++)
        {
            var row = new char[side * 2];
            for (int x = 0; x < side; x++)
            {
                var cell = qr.GetModule(x - QuietZone, y - QuietZone) ? '█' : ' ';
                row[x * 2] = row[x * 2 + 1] = cell;
            }
            rows[y] = new string(row);
        }
        return new PairingQr(origin, rows);
    }

    private string Render() =>
        $"QR_BEGIN {Rows.Length}{Environment.NewLine}{string.Join(Environment.NewLine, Rows)}{Environment.NewLine}QR_END";

    // One WriteLine for the entire symbol avoids interleaving owner request notices
    // inside the QR. In a real console, explicitly use dark modules / light background
    // and restore prior colors. A narrow or incompatible terminal gets the URL instead.
    internal bool TryWriteOwner()
    {
        if (Console.IsOutputRedirected || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR")) ||
            (!OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("TERM") is (null or "" or "dumb")))
            return false;
        try
        {
            var encoding = Console.OutputEncoding;
            if (encoding.GetString(encoding.GetBytes("█")) != "█") return false;
            if (Console.WindowWidth <= Rows[0].Length) return false;
            var foreground = Console.ForegroundColor;
            var background = Console.BackgroundColor;
            try
            {
                Console.ForegroundColor = ConsoleColor.Black;
                Console.BackgroundColor = ConsoleColor.White;
                if (Console.ForegroundColor != ConsoleColor.Black || Console.BackgroundColor != ConsoleColor.White)
                    return false;
                Console.WriteLine(Render());
                return true;
            }
            finally
            {
                // Restore the terminal colors even if output fails.
                Console.ResetColor();
                if (Enum.IsDefined(foreground)) Console.ForegroundColor = foreground;
                if (Enum.IsDefined(background)) Console.BackgroundColor = background;
            }
        }
        catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }
}
