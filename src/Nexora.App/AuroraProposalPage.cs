using System;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Nexora.AuroraBridge;

namespace Nexora.App;

public partial class MainWindow
{
    // One in-memory local offer. No background probe, listener, saved profile field,
    // shell launch, automatic retry, provider access, audio or command execution.
    private string? auroraPreview;
    private ushort auroraPreviewPort;
    private CancellationTokenSource? auroraProposalActive;
    private long auroraProposalGeneration;
    private bool auroraProposalReady, auroraProposalResetting, auroraProposalClosed;

    private bool AuroraProposalAvailable => auroraProposalReady && !auroraProposalClosed &&
        !safeMode && !readOnly && !gaming && desktopNotificationsActive && !desktopSessionLocked && AesGcm.IsSupported;
    private bool AuroraProposalOpen => AuroraProposalAvailable && IsVisible && WindowState != WindowState.Minimized &&
        SettingsPage.IsVisible && AuroraProposalPanel.IsExpanded;
    private bool AuroraProposalEditable => AuroraProposalOpen && auroraProposalActive is null;

    private const string ProposalIdle = "Предпросмотр не создаёт соединение.";
    private const string ProposalPreviewReady = "Проверь текст. Для передачи понадобится одноразовый код из Aurora.";
    private const string ProposalConnecting = "Проверка локального сопряжения…";
    private const string ProposalWaiting = "Ожидается подтверждение локального приёма в Aurora.";
    private const string ProposalReceived = "Aurora подтвердила приём по локальному каналу. Проверь предложение в Aurora. Это не отправка модели и не её ответ.";
    private const string ProposalUnconfirmed = "Подтверждение не получено. Текст мог дойти до Aurora; проверь там, автоматического повтора нет.";
    private const string ReplyWaiting = "Ожидается явное разрешение передачи завершённого ответа в Aurora.";
    private const string ReplyReceived = "Получен один завершённый текст из Aurora. Команды не выполняются.";
    private const string ReplyUnconfirmed = "Ответ не подтверждён. Повтор возможен только с новым одноразовым кодом.";
    private const string ReplyCancelled = "Приём отменён. Никаких действий не выполнено.";
    private const string ProposalCancelled = "Отменено. Если текст уже был передан, проверь локальный черновик в Aurora.";
    private const string ProposalInvalid = "Проверь локальный порт, текст до 2048 байт UTF-8 и код из 32 шестнадцатеричных символов.";

    private void InitializeAuroraProposal()
    {
        auroraProposalReady = true;
        AuroraProposalPanel.Expanded += (_, _) =>
        {
            if (!auroraProposalResetting)
            {
                if (!AuroraProposalAvailable) InvalidateAuroraProposal();
                else { AuroraProposalStatus.Text = TranslateStudio(ProposalIdle); RefreshAuroraProposalControls(); }
            }
        };
        AuroraProposalPanel.Collapsed += (_, _) =>
        {
            if (!auroraProposalResetting) ResetAuroraProposal(ProposalIdle, collapse: false);
        };
        AuroraProposalPanel.IsVisibleChanged += (_, _) =>
        {
            if (!AuroraProposalPanel.IsVisible && !auroraProposalResetting) ResetAuroraProposal(ProposalIdle, collapse: true);
            else RefreshAuroraProposalControls();
        };
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) InvalidateAuroraProposal();
            else RefreshAuroraProposalControls();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) InvalidateAuroraProposal();
            else RefreshAuroraProposalControls();
        };
        Closing += (_, _) => InvalidateAuroraProposal();
        Closed += (_, _) => { auroraProposalClosed = true; InvalidateAuroraProposal(); };
        AuroraProposalStatus.Text = TranslateStudio(ProposalIdle);
        RefreshAuroraProposalControls();
    }

    private void InvalidateAuroraProposal()
    {
        if (auroraProposalReady) ResetAuroraProposal(ProposalIdle, collapse: true);
    }

    private void ResetAuroraProposal(string status, bool collapse)
    {
        if (!auroraProposalReady || auroraProposalResetting) return;
        auroraProposalResetting = true;
        try
        {
            ++auroraProposalGeneration; // reject stale tickets and completion after any revocation
            auroraProposalActive?.Cancel();
            ClearAuroraProposalFields();
            if (collapse) AuroraProposalPanel.IsExpanded = false;
            AuroraProposalStatus.Text = TranslateStudio(status);
        }
        finally { auroraProposalResetting = false; }
        RefreshAuroraProposalControls();
    }

    private void ClearAuroraProposalFields()
    {
        // WPF's non-undoable text controls do not persist a history. Managed
        // strings cannot be guaranteed to be overwritten in process memory;
        // drop references promptly. The binary key is explicitly zeroed below.
        auroraPreview = null; auroraPreviewPort = 0;
        AuroraProposalInput.Clear(); AuroraProposalPort.Clear(); AuroraProposalKey.Clear();
        AuroraProposalPreviewText.Clear(); AuroraProposalTicket.Clear();
        AuroraReplyText.Clear(); AuroraReplyPanel.Visibility = Visibility.Collapsed;
        AuroraProposalPreviewPanel.Visibility = AuroraProposalTicketPanel.Visibility = Visibility.Collapsed;
    }

    private void RefreshAuroraProposalControls()
    {
        if (!auroraProposalReady || auroraProposalResetting) return;
        bool editable = AuroraProposalEditable;
        AuroraProposalPanel.IsEnabled = AuroraProposalAvailable;
        AuroraProposalAvailability.Text = TranslateStudio(!desktopNotificationsActive && !safeMode && !readOnly
            ? "Недоступно: нет уведомлений Windows о блокировке и сне."
            : !AuroraProposalAvailable
                ? "Недоступно в текущем режиме или без поддерживаемой криптографии."
                : "Только по запросу. До отправки соединение с Aurora не проверяется.");
        AuroraProposalInput.IsEnabled = AuroraProposalPort.IsEnabled = AuroraProposalKey.IsEnabled =
            AuroraProposalPreviewButton.IsEnabled = editable;
        using var secret = AuroraProposalKey.SecurePassword;
        AuroraProposalSend.IsEnabled = editable && auroraPreview != null && secret.Length == 32;
        AuroraProposalCancel.IsEnabled = AuroraProposalOpen;
        AuroraReplyReceive.IsEnabled = editable && secret.Length == 32 && auroraPreview is null
            && string.IsNullOrEmpty(AuroraProposalInput.Text) && TryReplyPort(out _);
    }

    private static string NormalizeAuroraProposal(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private bool TryProposalInput(out ushort port, out string text)
    {
        text = NormalizeAuroraProposal(AuroraProposalInput.Text);
        return ushort.TryParse(AuroraProposalPort.Text, NumberStyles.None, CultureInfo.InvariantCulture, out port) &&
            port != 0 && AuroraProposalSession.ValidText(text);
    }

    private bool TryReplyPort(out ushort port)
        => ushort.TryParse(AuroraProposalPort.Text, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port != 0;

    private void AuroraProposalEdited(object sender, TextChangedEventArgs e)
    {
        if (!auroraProposalReady || auroraProposalResetting) return;
        AuroraReplyText.Clear(); AuroraReplyPanel.Visibility = Visibility.Collapsed;
        if (auroraPreview != null)
        {
            auroraProposalResetting = true;
            try
            {
                auroraPreview = null; auroraPreviewPort = 0;
                AuroraProposalPreviewText.Clear(); AuroraProposalPreviewPanel.Visibility = Visibility.Collapsed;
                AuroraProposalKey.Clear();
            }
            finally { auroraProposalResetting = false; }
        }
        // Inputs are disabled during a session. A defensive programmatic edit
        // must revoke that exact proposal as well.
        if (auroraProposalActive is not null) { ResetAuroraProposal(ProposalCancelled, collapse: false); return; }
        AuroraProposalStatus.Text = TranslateStudio(ProposalIdle);
        RefreshAuroraProposalControls();
    }

    private void AuroraProposalKeyChanged(object sender, RoutedEventArgs e) => RefreshAuroraProposalControls();

    private void PreviewAuroraProposal(object sender, RoutedEventArgs e)
    {
        if (!AuroraProposalEditable) return;
        if (!TryProposalInput(out ushort port, out string text))
        {
            AuroraProposalStatus.Text = TranslateStudio(ProposalInvalid);
            return;
        }
        auroraPreview = text; auroraPreviewPort = port;
        AuroraProposalPreviewText.Text = text; AuroraProposalPreviewPanel.Visibility = Visibility.Visible;
        AuroraProposalStatus.Text = TranslateStudio(ProposalPreviewReady);
        RefreshAuroraProposalControls();
    }

    // PasswordBox supplies a private SecureString copy; don't create the immutable
    // Password string in production. The native temporary and rejected binary key
    // are zeroed. The valid binary key is owned by one attempt and zeroed on exit.
    private static byte[]? ReadAuroraCode(PasswordBox field)
    {
        using var secret = field.SecurePassword;
        if (secret.Length != 32) return null;
        byte[] key = new byte[16];
        bool accepted = false;
        IntPtr raw = IntPtr.Zero;
        try
        {
            raw = Marshal.SecureStringToGlobalAllocUnicode(secret);
            for (int i = 0; i < 32; i++)
            {
                int c = Marshal.ReadInt16(raw, i * 2);
                int digit = c is >= '0' and <= '9' ? c - '0' :
                    c is >= 'a' and <= 'f' ? c - 'a' + 10 :
                    c is >= 'A' and <= 'F' ? c - 'A' + 10 : -1;
                if (digit < 0) return null;
                key[i / 2] |= (byte)(digit << ((i & 1) == 0 ? 4 : 0));
            }
            accepted = true; return key;
        }
        finally
        {
            if (raw != IntPtr.Zero) Marshal.ZeroFreeGlobalAllocUnicode(raw);
            if (!accepted) CryptographicOperations.ZeroMemory(key);
        }
    }

    private async void SendAuroraProposal(object sender, RoutedEventArgs e)
    {
        if (!AuroraProposalEditable || auroraPreview is null || !TryProposalInput(out ushort port, out string text) ||
            port != auroraPreviewPort || !string.Equals(text, auroraPreview, StringComparison.Ordinal)) return;
        await ExchangeAurora(port, text);
    }

    private async void ReceiveAuroraReply(object sender, RoutedEventArgs e)
    {
        if (!AuroraProposalEditable || auroraPreview is not null || !string.IsNullOrEmpty(AuroraProposalInput.Text)
            || !TryReplyPort(out ushort port)) return;
        // A separate explicit button, no fallback to v1 or outbound proposal.
        await ExchangeAurora(port, null);
    }

    private async System.Threading.Tasks.Task ExchangeAurora(ushort port, string? proposal)
    {
        bool receiveReply = proposal is null;
        byte[]? key = ReadAuroraCode(AuroraProposalKey);
        // From the moment the binary key exists, every setup/clear/refresh/
        // cancellation and transport exit is covered by this wipe.
        CancellationTokenSource? attempt = null;
        long generation = 0;
        string result = receiveReply ? ReplyUnconfirmed : ProposalUnconfirmed;
        string? reply = null;
        try
        {
            AuroraProposalKey.Clear(); // a failed attempt never reuses a code
            if (key is null)
            {
                AuroraProposalStatus.Text = TranslateStudio(ProposalInvalid);
                return;
            }
            attempt = new CancellationTokenSource();
            auroraProposalActive = attempt;
            generation = ++auroraProposalGeneration;
            AuroraProposalStatus.Text = TranslateStudio(ProposalConnecting);
            RefreshAuroraProposalControls();
            void ShowComparison(string ticket)
            {
                if (generation != auroraProposalGeneration || !AuroraProposalOpen || !ReferenceEquals(auroraProposalActive, attempt))
                { attempt.Cancel(); return; }
                AuroraProposalTicket.Text = ticket;
                AuroraProposalTicketPanel.Visibility = Visibility.Visible;
                AuroraProposalStatus.Text = TranslateStudio(receiveReply ? ReplyWaiting : ProposalWaiting);
            }
            if (receiveReply)
            {
                reply = await AuroraProposalSession.ReceiveReplyAsync(port,key,ShowComparison,attempt.Token);
                result = ReplyReceived;
            }
            else
            {
                var receipt = await AuroraProposalSession.ProposeAsync(port,key,proposal!,ShowComparison,attempt.Token);
                if (receipt.ProtocolVersion == 2) result = ProposalReceived;
            }
        }
        catch (OperationCanceledException) { result = receiveReply ? ReplyCancelled : ProposalCancelled; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SocketException or InvalidOperationException or CryptographicException or NotSupportedException or ArgumentException)
        {
            // Do not log exceptions or data; even an authenticated offer followed
            // by a lost receipt may have reached the local draft.
            result = receiveReply ? ReplyUnconfirmed : ProposalUnconfirmed;
        }
        finally
        {
            if (key is not null) CryptographicOperations.ZeroMemory(key);
            if (attempt is not null)
            {
                if (ReferenceEquals(auroraProposalActive, attempt)) auroraProposalActive = null;
                attempt.Dispose();
            }
            if (key is not null && (attempt is null || generation == auroraProposalGeneration) && !auroraProposalClosed)
            {
                auroraProposalResetting = true;
                try
                {
                    ClearAuroraProposalFields();
                    AuroraProposalStatus.Text = TranslateStudio(result);
                    // Inert plain read-only text. Never interpreted as a path, shell action,
                    // URI, markup, command, or direct input to another assistant.
                    if (reply is not null && AuroraProposalOpen && result == ReplyReceived)
                    {
                        AuroraReplyText.Text = reply;
                        AuroraReplyPanel.Visibility = Visibility.Visible;
                    }
                }
                finally { auroraProposalResetting = false; }
            }
            RefreshAuroraProposalControls();
        }
    }

    private void CancelAuroraProposal(object sender, RoutedEventArgs e)
    {
        if (AuroraProposalOpen) ResetAuroraProposal(auroraProposalActive is null ? ProposalIdle : auroraPreview is null ? ReplyCancelled : ProposalCancelled, collapse: false);
    }
}
