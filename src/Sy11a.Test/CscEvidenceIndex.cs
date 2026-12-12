using System.Diagnostics.CodeAnalysis;
using Sy11a.Gate;

namespace Sy11a.Test;

// Index of CscEvidence keyed by the normalised absolute project path (plan 0002 M3,
// T25b, R-081 / R-082). One entry per project: when more than one record carries a
// project, the entry with the ordinal-smallest TargetFramework wins; for equal
// TargetFrameworks, the first record read wins (so the order BuildSelection.RunAsync
// collects records in is the order CscEvidenceIndex.Build sees them). TryGet's
// argument is normalised the same way ProjectPath was — callers can pass the head
// working tree's own *.csproj path. The index is empty whenever BuildSelection
// cannot accept any record: because a build failed, because the reader reported a
// SY-BUILDLOG on a record, or simply because no Csc task ran for any project.
internal sealed class CscEvidenceIndex
{
    public static readonly CscEvidenceIndex Empty = new([with(StringComparer.Ordinal)]);

    private readonly Dictionary<string, CscEvidence> _byKey;

    public IReadOnlyCollection<CscEvidence> Entries => _byKey.Values;

    private CscEvidenceIndex(Dictionary<string, CscEvidence> byKey) => _byKey = byKey;

    public static CscEvidenceIndex Build(IEnumerable<BuildEvidence> records)
    {
        ArgumentNullException.ThrowIfNull(records);

        Dictionary<string, CscEvidence> byKey = [with(StringComparer.Ordinal)];
        foreach (BuildEvidence evidence in records)
        {
            Accumulate(evidence, byKey);
        }

        return new CscEvidenceIndex(byKey);
    }

    public bool TryGet(string projectPath, [NotNullWhen(true)] out CscEvidence? evidence)
    {
        ArgumentNullException.ThrowIfNull(projectPath);
        string key = PathHelper.NormalizeAbsolute(projectPath);
        return _byKey.TryGetValue(key, out evidence);
    }

    private static void Accumulate(BuildEvidence evidence, Dictionary<string, CscEvidence> byKey)
    {
        foreach (BuildEvidenceProject entry in evidence.Projects)
        {
            BuildEvidenceTask? csc = FindFirstCsc(entry.Tasks);
            if (csc is null)
            {
                continue;
            }

            string key = PathHelper.NormalizeAbsolute(entry.ProjectPath);
            CscEvidence candidate = new(entry.ProjectPath, entry.TargetFramework, entry.Properties, csc);
            if (byKey.TryGetValue(key, out CscEvidence? existing))
            {
                if (string.CompareOrdinal(candidate.TargetFramework, existing.TargetFramework) < 0)
                {
                    byKey[key] = candidate;
                }
            }
            else
            {
                byKey[key] = candidate;
            }
        }
    }

    private static BuildEvidenceTask? FindFirstCsc(IReadOnlyList<BuildEvidenceTask> tasks)
    {
        foreach (BuildEvidenceTask task in tasks)
        {
            if (string.Equals(task.TaskName, "Csc", StringComparison.OrdinalIgnoreCase))
            {
                return task;
            }
        }

        return null;
    }
}
