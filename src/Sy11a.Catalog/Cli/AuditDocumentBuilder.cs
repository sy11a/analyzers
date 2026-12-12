using System.Globalization;
using System.Text.Json;
using Sy11a.Gate.FileTree;

namespace Sy11a.Catalog.Cli;

// Owns the final audit document: builds the `AuditDocument` from the loop
// results, writes it to the output path, prints the summary to stdout, and reads
// source lines for the per-rule sample set.
internal static class AuditDocumentBuilder
{
    public static AuditDocument Build(AuditInputs inputs, AuditResults results)
    {
        List<RuleOutput> ruleOutputs = [.. results.RuleStates.Values
            .Select(state => BuildRuleOutput(state))
            .OrderBy(r => r.Id, StringComparer.Ordinal)
            .ThenBy(r => r.Package, StringComparer.Ordinal),];

        List<AnalyzerFailureEntry> analyzerFailures = [.. results.AnalyzerFailures.Values
            .SelectMany(list => list)
            .Distinct(AnalyzerFailureEntryComparer.Instance)
            .OrderBy(f => f.Repository, StringComparer.Ordinal)
            .ThenBy(f => f.Message, StringComparer.Ordinal),];

        IReadOnlyList<OverlapEntry> overlaps = RuleOverlaps.ComputeOverlaps(results.RuleStates.Values);

        return new AuditDocument(
            inputs.UsePolicy ? "policy" : "all",
            1,
            inputs.SdkVersion,
            results.RepositoryAudits.Values
                .OrderBy(r => r.Name, StringComparer.Ordinal)
                .ToList(),
            ruleOutputs,
            overlaps,
            analyzerFailures);
    }

    // The audit document through the link-safe write the fleet's reports
    // share (TreeReportFile): the directories come with the write, a link
    // below the repository root is refused before anything could follow
    // it, and the refusal is the command's own failure — the message on
    // stderr, the exit code 2.
    public static TreeWriteRefusal? Write(AuditDocument audit, string outputPath, string repositoryRoot)
    {
        return TreeReportFile.Write(
            outputPath,
            repositoryRoot,
            stream =>
            {
                JsonSerializer.Serialize(stream, audit, AuditJson.WriterOptions);
                stream.WriteByte((byte)'\n');
            });
    }

    public static void PrintSummary(AuditDocument audit, string outputPath)
    {
        int totalHits = audit.Rules.Sum(r => r.Hits);
        int totalFired = audit.Rules.Count(r => r.Hits > 0);
        int zeroHitRules = audit.Rules.Count(r => r.Hits is 0);
        Console.WriteLine(
            string.Create(CultureInfo.InvariantCulture, $"audit: total-hits={totalHits} rules-fired={totalFired} rules-zero={zeroHitRules}")
            + string.Create(CultureInfo.InvariantCulture, $" analyzer-failures={audit.AnalyzerFailures.Count} output={outputPath}"));
    }

    private static RuleOutput BuildRuleOutput(RuleState state)
    {
        return new(
            state.Id,
            state.Package,
            state.ByRepository.Total,
            PositiveCounts(state.ByRepository),
            PositiveCounts(state.Suppressed),
            state.GetSamples((root, path, line) => ReadSourceLine(root, path, line)));
    }

    // The positive counts of one counter, in ordinal name order: the
    // document's per-rule maps carry no zero entries.
    private static Dictionary<string, int> PositiveCounts(Counter counter)
    {
        return counter.Snapshot()
            .Where(kvp => kvp.Value > 0)
            .OrderBy(kvp => kvp.Key, StringComparer.Ordinal)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.Ordinal);
    }

    private static string? ReadSourceLine(string root, string relativePath, int line)
    {
        if (line <= 0)
        {
            return null;
        }
        try
        {
            string normalized = relativePath.Replace('\\', '/');
            while (normalized.StartsWith("./", StringComparison.Ordinal))
            {
                normalized = normalized[2..];
            }
            string full = Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full))
            {
                return null;
            }

            using StreamReader reader = new(full);
            for (int i = 0; i < line; i++)
            {
                string? read = reader.ReadLine();
                if (read is null)
                {
                    return null;
                }

                if (i == line - 1)
                {
                    string trimmed = read.Trim();
                    return trimmed.Length > 200 ? trimmed[..200] : trimmed;
                }
            }
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}