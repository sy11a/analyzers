namespace Sy11a.Catalog.Cli;

internal sealed class RuleState
{
    public string Id { get; }
    public string Package { get; }
    public Counter ByRepository { get; } = new();
    public Counter Suppressed { get; } = new();
    public HashSet<string> LineKeys { get; } = [with(StringComparer.Ordinal)];
    public List<HitCandidate> HitCandidates { get; } = [];

    public RuleState(string id, string package)
    {
        Id = id;
        Package = package;
    }

    public void AddLineKey(string key) => LineKeys.Add(key);

    public void AddHitCandidate(HitCandidate candidate) => HitCandidates.Add(candidate);

    public IReadOnlyList<SampleOutput> GetSamples(Func<string, string, int, string?> readSource)
    {
        if (HitCandidates.Count is 0)
        {
            return Array.Empty<SampleOutput>();
        }

        List<IGrouping<string, HitCandidate>> byRepo = [.. HitCandidates
            .GroupBy(c => c.Repository, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal),];

        int taken = 0;
        List<SampleOutput> output = [];
        for (int round = 0; taken < 3; round++)
        {
            bool added = false;
            foreach (IGrouping<string, HitCandidate> group in byRepo)
            {
                if (taken >= 3)
                {
                    break;
                }

                List<HitCandidate> ordered = [.. group
                    .OrderBy(c => c.Path, StringComparer.Ordinal)
                    .ThenBy(c => c.Line)
                    .ThenBy(c => c.Column)
                    .ThenBy(c => c.Ordinal),];
                if (round < ordered.Count)
                {
                    HitCandidate c = ordered[round];
                    string? code = readSource(RepoToCopyRoot(c.Repository), c.Path, c.Line);
                    output.Add(new SampleOutput(c.Repository, c.Path, c.Line, code));
                    taken++;
                    added = true;
                }
            }
            if (!added)
            {
                break;
            }
        }
        return output;
    }

    private static string RepoToCopyRoot(string repository) => RepositoryCopyRootAccessor.GetCopyRoot(repository);
}