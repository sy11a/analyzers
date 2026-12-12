namespace Sy11a.Lint.Report;

// #1368 C4a: the verdicts of one package's candidates, before they land in the
// run's signature-trust cache. The packages are verified at once, so a
// verification only returns its outcome; the cache is written afterwards,
// serially and in the packages' own order (PackageSignatureTrust.EvaluateAsync),
// and the SY-TRUST message and the reasons read the same as the
// one-after-the-other run.
//
// Either the verification answered - each candidate carries its reason, null
// when it is trusted - or it is the gate's own failure (#1064): every candidate
// then carries that failure as its neutral reason and is marked "no verdict".
internal sealed class PackageGroupOutcome
{
    private readonly IReadOnlyList<PackageSignatureTrust.Candidate> _candidates;
    private readonly IReadOnlyList<string?> _reasons;
    private readonly string? _gateFailure;

    private PackageGroupOutcome(IReadOnlyList<PackageSignatureTrust.Candidate> candidates, IReadOnlyList<string?> reasons, string? gateFailure)
    {
        _candidates = candidates;
        _reasons = reasons;
        _gateFailure = gateFailure;
    }

    // The verification answered: `reasons[i]` is the verdict of `candidates[i]`.
    public static PackageGroupOutcome Verdicts(IReadOnlyList<PackageSignatureTrust.Candidate> candidates, IReadOnlyList<string?> reasons)
    {
        if (candidates.Count != reasons.Count)
        {
            throw new ArgumentException("every candidate needs exactly one reason", nameof(reasons));
        }

        return new PackageGroupOutcome(candidates, reasons, gateFailure: null);
    }

    // The gate's failure of the package: no verdict about any of its candidates.
    public static PackageGroupOutcome NoVerdict(IReadOnlyList<PackageSignatureTrust.Candidate> candidates, string reason)
        => new(candidates, [], reason);

    // The outcome into the cache, in the candidates' order: the gate's failure
    // first, then its "no verdict" marks, as the serial run recorded them.
    public void RecordInto(PackageSignatureTrust.Cache cache)
    {
        if (_gateFailure is not { } gateFailure)
        {
            for (int i = 0; i < _candidates.Count; i++)
            {
                cache.Record(_candidates[i], _reasons[i]);
            }

            return;
        }

        cache.RecordGateFailure(gateFailure);
        foreach (PackageSignatureTrust.Candidate candidate in _candidates)
        {
            cache.RecordNoVerdict(candidate, gateFailure);
        }
    }
}
