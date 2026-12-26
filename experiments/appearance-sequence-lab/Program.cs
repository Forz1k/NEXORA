using System.Text;
using System.Text.Json;
using Nexora.Core;
using Nexora.AppearanceSequenceLab;

Console.OutputEncoding = Encoding.UTF8;
if (args is [] or ["--capabilities"])
{
    Console.WriteLine("NEXORA Appearance Sequence Lab · experimental, new isolated temp profile only.");
    Console.WriteLine("--create: named ordered appearance steps; --import: paste bounded V1 JSON. No production profile, timers, shell or network.");
    return 0;
}
if (args is not (["--create"] or ["--import"])) { Console.Error.WriteLine("UNKNOWN_ACTION"); return 2; }
if (Console.IsInputRedirected || Console.IsOutputRedirected || Console.IsErrorRedirected)
{ Console.Error.WriteLine("NOT_AUTHORIZED: private interactive terminal required."); return 2; }
using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(3));
ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancel.Cancel(); };
Console.CancelKeyPress += handler;
AppearanceSession? session = null;
AppearancePreview? preview = null;
string? root = null;
bool committed = false;
int result = Run();
if (session is not null && root is not null)
{
    var history=session.History;
    // Preserve actual bounded outcomes in a new fixture-only file; failure is
    // explicit and never represented as a successful durable history.
    try { WriteNew(Path.Combine(root,"history.json"),JsonSerializer.SerializeToUtf8Bytes(history)); Console.WriteLine("HISTORY="+string.Join(',',history.Select(x=>x.Outcome))); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine("HISTORY_UNAVAILABLE"); result=4; }
}
Console.CancelKeyPress -= handler;
return result;

int Run()
{
    try
    {
        AppearanceSequence? sequence;
        if (args[0] == "--create")
        {
            Console.WriteLine("Sequence name (1–48 chars):");
            string name = ReadLine(48, cancel.Token);
            Console.WriteLine("Steps: preset games/work/stream/night/music; theme Dark/Light/System; accent #RRGGBB; motion reduce/normal. Max 8.");
            Console.WriteLine("list, remove-last, done, cancel. No step executes during editing.");
            var steps = new List<AppearanceStep>();
            bool done = false;
            for (int attempt=0; attempt<24; attempt++)
            {
                Console.WriteLine($"Step {steps.Count+1}:");
                string line = ReadLine(80, cancel.Token);
                if (line == "cancel") return 3;
                if (line == "done") { done = true; break; }
                if (line == "list") { foreach (var step in steps) Console.WriteLine($"{step.WireKind} {step.Value}"); continue; }
                if (line == "remove-last") { if (steps.Count>0) steps.RemoveAt(steps.Count-1); continue; }
                var parts = line.Split(' ');
                if (parts.Length != 2 || AppearanceStep.Parse(parts[0],parts[1]) is not { } typed || steps.Count == AppearanceSequence.MaximumSteps)
                { Console.WriteLine("INVALID_STEP"); continue; }
                steps.Add(typed);
            }
            sequence = done ? AppearanceSequence.Create(name,steps) : null;
        }
        else
        {
            Console.WriteLine("Paste one-line schema=1 JSON (max 4096 UTF-8 bytes):");
            string data = ReadLine(AppearanceSequence.MaximumBytes, cancel.Token);
            sequence = AppearanceSequence.Import(AppearanceSequence.StrictUtf8.GetBytes(data));
        }
        if (sequence is null) { Console.Error.WriteLine("INVALID_SEQUENCE"); return 2; }
        cancel.Token.ThrowIfCancellationRequested();
        // No path from arguments or the document. Use a fresh private OS temp
        // directory and only these fixed app-owned fixture filenames.
        root = CreateFixture();
        var store = new SettingsStore(root);
        store.Save(new() { Theme="Light", Accent="#223344", ReduceMotion=true }); // nonempty synthetic initial fixture
        WriteNew(Path.Combine(root,"sequence.json"),sequence.Export());
        Console.WriteLine("ISOLATED_PROFILE="+root);
        session = new AppearanceSession(store,TimeProvider.System);
        if (session.Preview(sequence,out preview)!=SessionOutcome.Previewed || preview is null)
        { Console.WriteLine("UNAVAILABLE"); return 4; }
        Console.WriteLine("PREVIEW "+preview.Name);
        Console.WriteLine("Before: "+Describe(preview.Before));
        foreach(var stage in preview.Stages) Console.WriteLine($"{stage.Step.WireKind} {stage.Step.Value} → {Describe(stage.Result)}");
        Console.WriteLine("Final: "+Describe(preview.After));
        Console.WriteLine("Apply only final appearance to the fresh test profile? Approval expires after 60s. [Y/N]");
        bool yes;
        using (var approval = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token))
        {
            approval.CancelAfter(AppearanceSession.ApprovalTtl);
            try { yes = ReadLine(1,approval.Token).Equals("y",StringComparison.OrdinalIgnoreCase); }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested && approval.IsCancellationRequested)
            {
                // No late acceptance. Commit checks the original monotonic deadline;
                // there is no extension from entering the prompt or from this timer.
                Console.WriteLine("COMMIT="+session.Commit(preview,false,approval.Token));
                return 3;
            }
        }
        var outcome = session.Commit(preview,yes,cancel.Token);
        committed = outcome==SessionOutcome.Saved;
        Console.WriteLine("COMMIT="+outcome);
        if (committed)
        {
            Console.WriteLine("Restore the exact prior fixture appearance now? [Y/N]");
            bool restore = ReadLine(1,cancel.Token).Equals("y",StringComparison.OrdinalIgnoreCase);
            var undo = session.Restore(restore,cancel.Token);
            committed = false;
            Console.WriteLine("UNDO="+undo);
            return undo is SessionOutcome.Restored or SessionOutcome.Cancelled ? 0 : 4;
        }
        return outcome switch { SessionOutcome.Unchanged=>0, SessionOutcome.Cancelled or SessionOutcome.Expired=>3, _=>4 };
    }
    catch (OperationCanceledException)
    {
        if (session is not null)
        {
            if (committed) Console.WriteLine("UNDO="+session.Restore(false,cancel.Token));
            else if (preview is not null) Console.WriteLine("COMMIT="+session.Commit(preview,false,cancel.Token));
        }
        Console.WriteLine("CANCELLED"); return 3;
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or InvalidDataException)
    {
        if (session is not null)
        {
            if (committed) Console.WriteLine("UNDO="+session.Restore(false,cancel.Token));
            else if (preview is not null && session.History.LastOrDefault()?.Outcome==SessionOutcome.Previewed.ToString())
                Console.WriteLine("COMMIT="+session.Commit(preview,false,cancel.Token));
        }
        Console.Error.WriteLine(ex is InvalidDataException ? "INVALID_INPUT" : "UNAVAILABLE");
        return ex is InvalidDataException ? 2 : 4;
    }
}

static string CreateFixture()
{
    string temp = Path.GetFullPath(Path.GetTempPath());
    if (temp.Any(c=>char.IsControl(c) || char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format))
        throw new InvalidDataException("Invalid temporary directory.");
    if (OperatingSystem.IsWindows())
    {
        string drive = Path.GetPathRoot(temp)!;
        if (drive.StartsWith(@"\\",StringComparison.Ordinal) || new DriveInfo(drive).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidDataException("Local temporary directory required.");
    }
    for (DirectoryInfo? part=new(temp);part is not null;part=part.Parent)
        if ((part.Attributes & FileAttributes.ReparsePoint)!=0) throw new InvalidDataException("Linked temporary directory not supported.");
    var created = Directory.CreateTempSubdirectory("nexora-appearance-lab-");
    if ((created.Attributes & FileAttributes.ReparsePoint)!=0 || created.EnumerateFileSystemInfos().Any())
        throw new InvalidDataException("New plain fixture required.");
    return created.FullName;
}

static string Describe(Preferences p)=>$"{p.Theme} {p.Accent} motion={(p.ReduceMotion ? "reduce" : "normal")}";
static void WriteNew(string path,byte[] bytes)
{
    using var file = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
    file.Write(bytes); file.Flush(true);
}
// Finite interactive input, no arbitrary command invocation or unbounded ReadLine.
static string ReadLine(int maxChars,CancellationToken cancel)
{
    var line=new StringBuilder();
    while (true)
    {
        cancel.ThrowIfCancellationRequested();
        if (!Console.KeyAvailable) { Thread.Sleep(40); continue; }
        var key=Console.ReadKey(intercept:true);
        if (key.Key==ConsoleKey.Escape) throw new OperationCanceledException();
        if (key.Key==ConsoleKey.Enter) { Console.WriteLine(); return line.ToString(); }
        if (key.Key==ConsoleKey.Backspace && line.Length>0) { line.Length--; Console.Write("\b \b"); continue; }
        char c=key.KeyChar;
        if (char.IsControl(c) || char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format || line.Length>=maxChars)
            throw new InvalidDataException("Invalid or oversized input.");
        line.Append(c); Console.Write(c);
    }
}
