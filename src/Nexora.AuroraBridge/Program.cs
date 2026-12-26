using System.Globalization;
using System.Security.Cryptography;
using System.Net.Sockets;
using System.Text;
using Nexora.AuroraBridge;

if (args is [] or ["--capabilities"])
{
    Console.WriteLine("NEXORA Aurora Bridge • Local SDK v1, Basic. По умолчанию отключён.");
    Console.WriteLine("Без соединения. Только ping/status после явного сопряжения (--connect).");
    Console.WriteLine("Чат, голос, модели и системные действия через этот интерфейс недоступны.");
    Console.WriteLine("Отдельно --propose-v2: только разовое локальное текстовое предложение в Aurora Desktop, не ответ ChatGPT.");
    return 0;
}
bool proposalV2 = args is ["--propose-v2"];
if (!proposalV2 && args is not ["--connect"]) { Console.Error.WriteLine("Допустимы только --capabilities, --connect и --propose-v2."); return 2; }
if (Console.IsInputRedirected || Console.IsOutputRedirected || Console.IsErrorRedirected)
{ Console.Error.WriteLine("Нужен приватный интерактивный терминал без перенаправления."); return 2; }
if (proposalV2 && !AesGcm.IsSupported) { Console.Error.WriteLine("НЕДОСТУПНО: локальное шифрование SDK v2 не поддерживается."); return 4; }
string? proposalText = null;
if (proposalV2)
{
    Console.WriteLine("Разовое локальное предложение. Не выполняет команду, не отправляет в ChatGPT и не включает голос. Не записывай терминалы.");
    Console.Write("Текст (Enter — продолжить, Esc — отменить): ");
    var text = new StringBuilder();
    while (true)
    {
        var k = Console.ReadKey(intercept: true);
        if (k.Key == ConsoleKey.Escape) return 3;
        if (k.Key == ConsoleKey.Enter) break;
        if (k.Key == ConsoleKey.Backspace && text.Length > 0) { text.Length--; Console.Write("\b \b"); continue; }
        if (char.IsControl(k.KeyChar) || text.Length >= AuroraProposalSession.MaxInputBytes) { Console.Error.WriteLine("\nНедопустимый или слишком длинный текст."); return 2; }
        text.Append(k.KeyChar); Console.Write(k.KeyChar);
    }
    Console.WriteLine();
    proposalText = text.ToString(); text.Clear();
    if (!AuroraProposalSession.ValidText(proposalText)) { Console.Error.WriteLine("Недопустимый или слишком длинный UTF-8 текст."); return 2; }
    Console.WriteLine("Открой в Aurora Desktop Интеллект → Разовый ChatGPT → Открыть локальный приём на 90 с.");
    Console.Write("Передать именно этот текст только в локальный черновик Aurora? (y и Enter — да): ");
    if (Console.ReadLine() != "y") return 3;
}
else Console.WriteLine("Открой aurora-sdk-host без --snapshot. Не записывай терминалы и не пересылай секрет.");
Console.Write("Порт из окна Aurora: ");
if (!ushort.TryParse(Console.ReadLine(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port == 0)
{ Console.Error.WriteLine("Порт недействителен."); return 2; }
Console.Write("Одноразовый код (скрытый ввод, Esc для отмены): ");
var key = new byte[16];
using var cancel = new CancellationTokenSource();
try
{
    int n = 0;
    while (true)
    {
        var k = Console.ReadKey(intercept: true);
        if (k.Key == ConsoleKey.Escape) return 3;
        if (k.Key == ConsoleKey.Enter) break;
        if (k.Key == ConsoleKey.Backspace && n > 0) { n--; key[n / 2] &= (byte)((n & 1) == 1 ? 0xF0 : 0); continue; }
        var c = k.KeyChar;
        int d = c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'f' ? c - 'a' + 10 : -1;
        if (n >= 32 || d < 0) { Console.Error.WriteLine("\nНеверный формат кода."); return 2; }
        key[n / 2] |= (byte)(d << ((n & 1) == 0 ? 4 : 0)); n++;
    }
    Console.WriteLine();
    if (n != 32) { Console.Error.WriteLine("Нужны ровно 32 символа."); return 2; }
    ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancel.Cancel(); };
    Console.CancelKeyPress += handler;
    try
    {
        if (proposalV2)
        {
            var delivered = await AuroraProposalSession.ProposeAsync(port, key, proposalText!, ticket =>
            {
                Console.WriteLine($"Сверь номер {ticket} в обоих окнах. Разрешение только на локальный текст выдаётся в Aurora.");
            }, cancel.Token);
            Console.WriteLine($"LOCAL_PROPOSAL_RECEIVED protocol={delivered.ProtocolVersion} session=closed; это не отправка модели и не её ответ.");
            return 0;
        }
        var receipt = await AuroraBasicSession.InspectAsync(port, key, ticket =>
        {
            Console.WriteLine($"Сверь номер {ticket} в обоих окнах. Разрешение выдаётся только в Aurora.");
        }, cancel.Token);
        Console.WriteLine($"BASIC_OK protocol={receipt.ProtocolVersion} ping=pong status=basic session=closed");
        return 0;
    }
    finally { Console.CancelKeyPress -= handler; }
}
catch (OperationCanceledException) { Console.Error.WriteLine("ОТМЕНЕНО или истекло время ожидания. Соединение закрыто."); return 3; }
catch (Exception e) when (e is IOException or InvalidDataException or SocketException or InvalidOperationException or CryptographicException or PlatformNotSupportedException)
{ Console.Error.WriteLine("НЕДОСТУПНО: Aurora не подключена, отозвала доступ либо не подтвердила протокол."); return 4; }
finally { CryptographicOperations.ZeroMemory(key); }
