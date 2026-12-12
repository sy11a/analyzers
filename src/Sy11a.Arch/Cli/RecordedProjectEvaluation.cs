namespace Sy11a.Arch.Cli;

// IProjectEvaluation answered from a validated load result (#1369 S2b): the
// evaluation ran in the sandboxed load child, so the parent evaluates no
// project file itself (evaluation runs SDK resolvers and property functions
// and imports package .props). Keyed by the normalized project path, as the
// callers normalize theirs. A project the result recorded no evaluation for
// throws ProjectEvaluationException (SY-LOAD at the call sites), as does one
// whose evaluation failed in the child; a name outside RecordedEvaluation's
// table throws InvalidOperationException.
internal sealed class RecordedProjectEvaluation : IProjectEvaluation
{
    private readonly IReadOnlyDictionary<string, RecordedProjectEntry> _entries;

    public RecordedProjectEvaluation(IReadOnlyDictionary<string, RecordedProjectEntry> entries) => _entries = entries;

    // The evaluation of no project: every question throws
    // ProjectEvaluationException (LoadedSolution's default).
    public static RecordedProjectEvaluation None { get; } = new(new Dictionary<string, RecordedProjectEntry>(StringComparer.Ordinal));

    public IReadOnlyList<EvaluatedProjectReference> Read(string projectPath)
        => Entry(projectPath).References;

    public string GetProperty(string projectPath, string name)
    {
        RecordedEvaluation.RequireProperty(name);
        return Entry(projectPath).Properties.TryGetValue(name, out string? value) ? value : string.Empty;
    }

    public IReadOnlyList<string> ReadItems(string projectPath, string itemName)
    {
        RecordedEvaluation.RequireItem(itemName);
        return Entry(projectPath).Items.TryGetValue(itemName, out IReadOnlyList<string>? paths) ? paths : [];
    }

    private RecordedProjectEntry Entry(string projectPath)
    {
        if (!_entries.TryGetValue(ProcessHelpers.NormalizeFullPath(projectPath), out RecordedProjectEntry? entry))
        {
            throw new ProjectEvaluationException(projectPath, "the workspace load result recorded no evaluation of it (#1369)");
        }

        return entry.Error is null ? entry : throw new ProjectEvaluationException(projectPath, entry.Error);
    }
}
