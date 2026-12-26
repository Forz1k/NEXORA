using System.Net;
using Nexora.Connect;

internal static class QrChecks
{
    internal static void Run(Action<bool, string> check)
    {
        foreach (var (address, port) in new[]
        {
            ("127.0.0.1", 1), ("127.0.0.1", 65535),
            ("10.255.255.254", 34217), ("172.31.255.254", 443),
            ("192.168.255.254", 65535)
        })
        {
            // Pure fixtures; these addresses are never assigned, queried or bound.
            var result = PairingQr.Create(IPAddress.Parse(address), port);
            check(result is not null && result.Origin == $"https://{address}:{port}",
                "QR origin derived only from exact endpoint");
            var rows = result!.Rows;
            int quiet = PairingQr.QuietZone;
            check(rows.Length is >= 29 and <= 41 && rows.All(r => r.Length == 2 * rows.Length) &&
                rows.Take(quiet).Concat(rows.TakeLast(quiet)).All(r => r.All(c => c == ' ')) &&
                rows.All(r => r[..(2 * quiet)].All(c => c == ' ') && r[^(2 * quiet)..].All(c => c == ' ')) &&
                rows.All(r => Enumerable.Range(0, rows.Length).All(x =>
                    (r[2 * x] is ' ' or '█') && r[2 * x] == r[2 * x + 1])) &&
                rows.Any(r => r.Contains('█')), "QR matrix is bounded with four-module quiet zone");
        }
        foreach (var address in new[] { "0.0.0.0", "127.0.0.2", "169.254.1.1", "8.8.8.8", "224.1.1.1", "::1", "::ffff:192.168.1.1" })
            check(PairingQr.Create(IPAddress.Parse(address), 4000) is null, "QR refused unsupported endpoint");
        check(PairingQr.Create(IPAddress.Loopback, 0) is null &&
            PairingQr.Create(IPAddress.Loopback, -1) is null && PairingQr.Create(IPAddress.Loopback, 65536) is null,
            "QR refused invalid port");
        var first = PairingQr.Create(IPAddress.Loopback, 42000)!;
        var again = PairingQr.Create(IPAddress.Loopback, 42000)!;
        var next = PairingQr.Create(IPAddress.Loopback, 42001)!;
        check(first.Rows.SequenceEqual(again.Rows) && !first.Rows.SequenceEqual(next.Rows),
            "QR has stable origin rendering and changes with port");
    }
}
