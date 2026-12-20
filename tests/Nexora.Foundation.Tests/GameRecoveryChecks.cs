using Nexora.Core;

internal static class GameRecoveryChecks
{
    internal static void Run(string root)
    {
        PriorityLeaseChecks.Run(root);
        PerCase(root, "overlap", (directory, backend) =>
        {
            var a = Guid.NewGuid(); var b = Guid.NewGuid();
            var engine = new GameRecoveryEngine(directory, backend);
            Check(engine.Begin(a, [new("renderer", "paused")]).Outcome == GameRecoveryOutcome.Applied);
            Check(engine.Begin(a, [new("renderer", "paused")]).Outcome == GameRecoveryOutcome.AlreadyActive);
            Check(engine.Begin(b, [new("renderer", "different"), new("sampler", "paused")]).Outcome == GameRecoveryOutcome.Contended);
            Check(backend.Values["sampler"].Value == "normal");
            Check(engine.Begin(b, [new("renderer", "paused"), new("sampler", "paused")]).Outcome == GameRecoveryOutcome.Applied);
            Check(engine.End(a).Outcome == GameRecoveryOutcome.Released && backend.Values["renderer"].Value == "paused");
            Check(engine.End(b).Outcome == GameRecoveryOutcome.Released && backend.Values.Values.All(v => v.Value == "normal"));
            int writes = backend.Writes;
            Check(engine.RecoverAll().Outcome == GameRecoveryOutcome.Released && backend.Writes == writes);
        });
        PerCase(root, "partial", (directory, backend) =>
        {
            var owner = Guid.NewGuid();
            backend.AfterWrite = _ => throw new IOException("receipt lost after writing");
            Check(new GameRecoveryEngine(directory, backend).Begin(owner, [new("renderer", "paused")]).Outcome == GameRecoveryOutcome.RolledBack);
            Check(backend.Values["renderer"].Value == "normal" && backend.Writes == 2);
            backend.AfterWrite = null;
            backend.RefuseWrite = (cap, value) => cap == "sampler" && value.Value == "paused";
            Check(new GameRecoveryEngine(directory, backend).Begin(owner, [new("renderer", "paused"), new("sampler", "paused")]).Outcome == GameRecoveryOutcome.RolledBack);
            Check(backend.Values.Values.All(v => v.Value == "normal") && backend.Writes == 4);
        });
        PerCase(root, "missing-readback", (directory, backend) =>
        {
            var owner = Guid.NewGuid();
            backend.AfterWrite = _ => backend.FailRead = true;
            var result = new GameRecoveryEngine(directory, backend).Begin(owner, [new("renderer", "paused")]);
            Check(result.Outcome == GameRecoveryOutcome.Pending && result.PendingCount == 1 && backend.Writes == 1);
            Check(new GameRecoveryEngine(directory, backend).RecoverAll().Outcome == GameRecoveryOutcome.Pending);
            backend.FailRead = false;
            result = new GameRecoveryEngine(directory, backend).RecoverAll();
            Check(result.Outcome == GameRecoveryOutcome.Pending && backend.Values["renderer"].Value == "normal" && backend.Writes == 2);
            backend.FailRead = false;
            var restarted = new GameRecoveryEngine(directory, backend);
            Check(restarted.RecoverAll().Outcome == GameRecoveryOutcome.Released && backend.Writes == 2);
            Check(restarted.History().Last().Outcome == GameRecoveryOutcome.Released);
        });
        PerCase(root, "crash", (directory, backend) =>
        {
            backend.AfterWrite = _ => throw new TestCrash();
            try
            {
                new GameRecoveryEngine(directory, backend).Begin(Guid.NewGuid(), [new("renderer", "paused"), new("sampler", "paused")]);
                throw new Exception("injection did not fire");
            }
            catch (TestCrash) { }
            Check(backend.Writes == 1 && backend.Values["renderer"].Value == "paused");
            backend.AfterWrite = null;
            var restarted = new GameRecoveryEngine(directory, backend);
            Check(restarted.RecoverAll().Outcome == GameRecoveryOutcome.Released &&
                  backend.Values.Values.All(v => v.Value == "normal") && backend.Writes == 2);
        });
        PerCase(root, "aba", (directory, backend) =>
        {
            var owner = Guid.NewGuid();
            var engine = new GameRecoveryEngine(directory, backend);
            Check(engine.Begin(owner, [new("renderer", "paused"), new("sampler", "paused")]).Outcome == GameRecoveryOutcome.Applied);
            backend.ExternalEdit("renderer", "normal");
            backend.ExternalEdit("renderer", "paused"); // Original applied text, different identity.
            Check(engine.Begin(Guid.NewGuid(), [new("renderer", "paused")]).Outcome == GameRecoveryOutcome.Contended);
            Check(engine.End(owner).Outcome == GameRecoveryOutcome.ExternalChange && backend.Values["renderer"].Value == "paused");
            Check(backend.Values["sampler"].Value == "normal" && backend.Writes == 3);
            Check(engine.History().Any(e => e.Outcome == GameRecoveryOutcome.ExternalChange));
        });
        PerCase(root, "restore-race", (directory, backend) =>
        {
            var owner = Guid.NewGuid();
            var engine = new GameRecoveryEngine(directory, backend);
            Check(engine.Begin(owner, [new("renderer", "paused")]).Outcome == GameRecoveryOutcome.Applied);
            backend.BeforeCompare = cap => backend.ExternalEdit(cap, "different");
            Check(engine.End(owner).Outcome == GameRecoveryOutcome.ExternalChange);
            Check(backend.Values["renderer"].Value == "different" && backend.Writes == 1);
        });
        PerCase(root, "corruption", (directory, backend) =>
        {
            var engine = new GameRecoveryEngine(directory, backend);
            Check(engine.Begin(Guid.NewGuid(), [new("renderer", "paused")]).Outcome == GameRecoveryOutcome.Applied);
            var journal = Path.Combine(directory, "game-recovery.json");
            File.WriteAllText(journal, """{"Version":2,"Entries":[],"History":[]}""");
            try { engine.RecoverAll(); throw new Exception("invalid journal was accepted"); }
            catch (InvalidDataException) { }
            Check(backend.Values["renderer"].Value == "paused" && backend.Writes == 1);
        });
        PerCase(root, "lock", (directory, backend) =>
        {
            Directory.CreateDirectory(directory);
            using var guard = new FileStream(Path.Combine(directory, "game-recovery.lock"), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None);
            try { new GameRecoveryEngine(directory, backend).Begin(Guid.NewGuid(), [new("renderer", "paused")]);
                throw new Exception("competing journal writer was allowed"); }
            catch (IOException) { }
            Check(backend.Writes == 0);
        });
    }

    private static void PerCase(string root, string name, Action<string, Backend> run) =>
        run(Path.Combine(root, "game-recovery", name), new Backend());

    private static void Check(bool success)
    {
        if (!success) throw new InvalidOperationException("Recovery invariant failed.");
    }

    private sealed class TestCrash : Exception;

    private sealed class Backend : IGameSettingBackend
    {
        internal readonly Dictionary<string, GameSettingValue> Values = new()
        {
            ["renderer"] = new("normal", Guid.NewGuid()),
            ["sampler"] = new("normal", Guid.NewGuid())
        };
        internal int Writes { get; private set; }
        internal bool FailRead { get; set; }
        internal Action<string>? BeforeCompare { get; set; }
        internal Action<string>? AfterWrite { get; set; }
        internal Func<string, GameSettingValue, bool>? RefuseWrite { get; set; }
        public bool Supports(string capability, string value) =>
            Values.ContainsKey(capability) && value is "normal" or "paused" or "different";
        public GameSettingValue Read(string capability) =>
            FailRead ? throw new IOException("simulated read failure") : Values[capability];
        public bool CompareExchange(string capability, GameSettingValue expected, GameSettingValue replacement)
        {
            BeforeCompare?.Invoke(capability);
            if (Values[capability] != expected || RefuseWrite?.Invoke(capability, replacement) == true) return false;
            Values[capability] = replacement;
            ++Writes;
            AfterWrite?.Invoke(capability);
            return true;
        }
        internal void ExternalEdit(string capability, string value) => Values[capability] = new(value, Guid.NewGuid());
    }
}
