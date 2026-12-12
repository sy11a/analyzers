namespace Sy11a.Gate.BuildLogger;

// #923 (ruling of spec 0001, session 2026-10-27): the one owner of the two
// per-Csc-task input recorders - the input-file hashes (issue #478) and the
// build-time trust-path link answers (#923) - so the build logger's task
// record carries a single input object per Csc task, created only under the
// `hashInputs` flag. Add routes each logged item spec to whichever recorder
// claims the parameter; Recheck re-checks both where the task finishes, the
// hashes first; the two ToEvidence results are the record's InputFileHashes
// and TrustPathAgreement.
internal sealed class CscInputRecord
{
    private readonly CompileInputHashes _inputHashes;
    private readonly TrustPathAgreements _trustAgreements;

    // #923: both recorders judge the Csc inputs joined with the project
    // directory - the spelling the lint applies their answers to - so they
    // take one and the same directory here; the link answers ride under the
    // same `hashInputs` flag as the input hashes - only the live build
    // records them.
    public CscInputRecord(string projectDirectory)
    {
        _inputHashes = new CompileInputHashes(projectDirectory);
        _trustAgreements = new TrustPathAgreements(projectDirectory);
    }

    // One logged item spec of one parameter: hashed when the parameter is a
    // hashed one, recorded when it is a recorded one - both when it is both
    // (#923: AdditionalFiles / AnalyzerConfigFiles are hashed and recorded,
    // Analyzers only recorded). An empty spec is ignored by the recorder it
    // reaches, exactly as before.
    public void Add(string taskName, string parameterName, string itemSpec)
    {
        if (CompileInputHashes.IsHashedParameter(taskName, parameterName))
        {
            _inputHashes.Add(itemSpec);
        }

        if (!TrustPathAgreements.IsRecordedParameter(taskName, parameterName))
        {
            return;
        }

        _trustAgreements.Add(itemSpec);
    }

    // TaskFinished: the hashes are re-checked first, then the link answers,
    // exactly as the two recorders were called before they grew this owner.
    public void Recheck()
    {
        _inputHashes.Recheck();
        _trustAgreements.Recheck();
    }

    public IReadOnlyDictionary<string, string>? InputFileHashes() => _inputHashes.ToEvidence();

    public IReadOnlyDictionary<string, bool>? TrustPathAgreement() => _trustAgreements.ToEvidence();
}
