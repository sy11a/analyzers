namespace Sy11a.Gate.BuildLogger;

// #923 (ruling of spec 0001, session 2026-10-27): in gate mode the build logger
// records the link status of the trust paths at build time, and the lint uses
// only that record (part 2) - a link swapped between build and lint can no
// longer fool the disk probe the lint used to run. This is the per-Csc-task
// recorder behind BuildEvidenceTask.TrustPathAgreement: for every Analyzers /
// AdditionalFiles / AnalyzerConfigFiles item spec that holds a `.` or `..`
// segment it stores TrustPathPrefixes.Agree's answer when the task's inputs are
// logged, and re-evaluates it where CompileInputHashes re-checks its hashes
// (TaskFinished). #923: the answer is judged on the spec JOINED with the
// project directory (JoinedTrustPath below) - the spelling the lint applies
// the answer to, because BuildEvidencePaths.NormalizeTrustPath gets
// MSBuildProjectDirectory + spec - while the RAW spec stays the map key,
// exactly as logged. An empty project directory with a relative spec records
// false (fail closed), never Agree on the bare relative spec. An answer that
// changed inside the compile window is stored false (do not collapse), which
// matches no trusted collapse, so the lint fails closed on the swap. Written
// only under the `hashInputs` logger parameter, exactly like the input-file
// hashes; a binlog replay records nothing.
internal sealed class TrustPathAgreements
{
    private readonly string _projectDirectory;
    private readonly Dictionary<string, bool> _answers = [with(StringComparer.Ordinal)];

    // Like CompileInputHashes: the directory a relative spec is joined to
    // before Agree judges it (#923). The build logger passes the directory of
    // the project that ran the Csc task.
    public TrustPathAgreements(string projectDirectory)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);
        _projectDirectory = projectDirectory;
    }

    // True only for the three Csc parameters whose items the lint resolves as
    // trust paths (#923). The list is closed on purpose - the same shape as
    // CompileInputHashes.IsHashedParameter - so a project cannot smuggle the
    // recording onto an unrelated parameter.
    public static bool IsRecordedParameter(string taskName, string parameterName)
    {
        return taskName.Equals(CompilerTaskClassifier.CscTaskName, StringComparison.OrdinalIgnoreCase)
            && parameterName is "Analyzers" or "AdditionalFiles" or "AnalyzerConfigFiles";
    }

    // #923: the join every build-time trust-path judgement spells the path by:
    // a fully qualified spec stays, a relative one is combined with the project
    // directory - the same spelling the lint's NormalizeTrustPath hands its
    // agreement func. Shared with CompileInputHashes.HashedPathOf so the
    // recorded answer, the hashed file, and the lint's collapse decision can
    // never be about two different spellings.
    internal static string JoinedTrustPath(string projectDirectory, string itemSpec)
        => Path.IsPathFullyQualified(itemSpec) ? itemSpec : Path.Combine(projectDirectory, itemSpec);

    // #923: Agree's verdict on the spec joined with the project directory,
    // failing closed - a relative spec with an empty project directory, or a
    // join the platform refuses (ArgumentException), is false, never Agree on
    // the bare relative spec.
    internal static bool AgreeOnJoinedSpec(string projectDirectory, string itemSpec)
    {
        if (!Path.IsPathFullyQualified(itemSpec) && string.IsNullOrEmpty(projectDirectory))
        {
            return false;
        }

        try
        {
            return TrustPathPrefixes.Agree(JoinedTrustPath(projectDirectory, itemSpec));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    // Records Agree's answer on the joined spelling when the spec holds a `.`
    // or `..` segment; a spec with no such segment has nothing to disagree
    // about and gets no entry. An empty itemSpec is ignored. Keyed by the raw
    // itemSpec, Ordinal, exactly as logged (#923); the answer itself is judged
    // on the spec joined with this task's project directory, so it is the
    // verdict the lint applies to that same joined spelling.
    public void Add(string itemSpec)
    {
        if (itemSpec.Length is 0 || !TrustPathPrefixes.HasRelativeSegment(itemSpec))
        {
            return;
        }

        _answers[itemSpec] = AgreeOnJoinedSpec(_projectDirectory, itemSpec);
    }

    // Re-evaluates every recorded answer at TaskFinished, on the same joined
    // spelling Add judged. A changed answer means a link moved between the
    // task's input logging and its finish; the recorded answer becomes false
    // (do not collapse) regardless of the direction of the change, so the
    // lint fails closed on the swap.
    public void Recheck()
    {
        foreach (string spec in _answers.Keys.ToArray())
        {
            if (AgreeOnJoinedSpec(_projectDirectory, spec) != _answers[spec])
            {
                _answers[spec] = false;
            }
        }
    }

    // A copy of the spec -> answer map with an explicit Ordinal comparer, or
    // null when nothing was recorded (the build had no eligible specs, or none
    // of them held a `.`/`..` segment); null is the schema's signal that
    // recording was off, exactly like CompileInputHashes.ToEvidence.
    public IReadOnlyDictionary<string, bool>? ToEvidence()
    {
        if (_answers.Count is 0)
        {
            return null;
        }

        return new Dictionary<string, bool>(_answers, StringComparer.Ordinal);
    }
}
