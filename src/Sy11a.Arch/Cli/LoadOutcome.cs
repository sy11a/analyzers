namespace Sy11a.Arch.Cli;

internal abstract record LoadOutcome
{
    // The tool-problem id of a load that failed: SY-LOAD for the load itself
    // (a restore that failed, a workspace Failure diagnostic), SY-SANDBOX
    // (#1369) when the restore or load sandbox could not be provided, the
    // load child's SDK pin refused, or the child did not deliver a valid
    // answer (S2b) - fail closed, exit 2, never retried and never answered
    // by an unsandboxed run.
    internal const string LoadRuleId = "SY-LOAD";

    internal const string SandboxRuleId = "SY-SANDBOX";

    internal sealed record Ok(LoadedSolution Solution, IReadOnlyList<LoadDiagnostic> Warnings) : LoadOutcome
    {
        // #1419: the root architecture.yaml as the repository pin read it
        // before the sandboxed load (RepositoryPin.Check sets it): its text,
        // or the SY-MANIFEST problem of a read that answered no bytes, judged
        // instead of a fresh read after the load. Null only on an outcome
        // that did not pass RepositoryPin.Check, which no Ok the loader
        // returns is (SolutionLoader.LoadAllAsync checks every batch).
        public PinnedManifest? PinnedManifest { get; init; }

        // The pinned manifest of an outcome that passed the pin; an Ok
        // without one breaks that invariant and throws instead of letting
        // the caller read the disk after the sandboxed load (#1419 review
        // minor 2: fail closed).
        public PinnedManifest RequirePinnedManifest()
            => PinnedManifest ?? throw new InvalidOperationException("#1419: a loaded outcome carries no repository pin's manifest; every Ok the loader returns passed RepositoryPin.Check, and the manifest is not read from disk after the sandboxed load");

        // The pinned manifest's text, null when there is none.
        public string? PinnedManifestText => PinnedManifest?.Text;
    }

    internal sealed record Failed(string Reason, string RuleId = LoadRuleId) : LoadOutcome;
}
