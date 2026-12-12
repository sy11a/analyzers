using System.Globalization;
using System.Text;
using Sy11a.Gate;

namespace Sy11a.Test;

// The outcome of ChangedLinesCoverage.Evaluate: the changed executable lines
// and how many a test executed, the uncovered changed lines per file, and the
// paths no report measured.
internal sealed record ChangedLinesCoverageResult(
    int Total,
    int Covered,
    double? Percentage,
    IReadOnlyDictionary<string, IReadOnlyList<int>> UncoveredLinesByFile,
    IReadOnlyList<string> NotMeasuredPaths)
{
    // One finding per file with uncovered changed lines when the percentage
    // is below the floor (R-080: an error), and one note per not-measured
    // path independently (R-080, R-087: a note). The floor is a policy value
    // from the 2026-10-13 corpus audit, ratcheted by policy change (R-083).
    public List<Finding> ToFindings(double floor)
    {
        List<Finding> findings = [];
        if (Percentage is { } percentage)
        {
            // Round to the same precision the message prints, away from zero,
            // so 79.96% reads as "80.0%" and 80.0% stays out: the printed value
            // and the decision agree (otherwise a borderline result would say
            // "80.0% ..., below the floor of 80%" without firing).
            double displayed = Math.Round(percentage, 1, MidpointRounding.AwayFromZero);
            if (displayed < floor)
            {
                foreach (KeyValuePair<string, IReadOnlyList<int>> file in UncoveredLinesByFile)
                {
                    int firstLine = file.Value[0];
                    string message = string.Create(CultureInfo.InvariantCulture,
                        $"changed-lines coverage is {displayed:0.0}% ({Covered}/{Total}), below the floor of {floor:0}%; uncovered changed lines here: {FormatRanges(file.Value)}");
                    findings.Add(new Finding(
                        "SYT-COVERAGE",
                        "error",
                        message,
                        file.Key,
                        firstLine,
                        1,
                        firstLine,
                        1,
                        [],
                        []));
                }
            }
        }

        foreach (string path in NotMeasuredPaths)
        {
            findings.Add(new Finding(
                "SYT-COVERAGE",
                "note",
                $"{path} changed, but no test run measured it: no selected test project loads its assembly",
                path,
                1,
                1,
                1,
                1,
                [],
                []));
        }

        return findings;
    }

    // Collapses consecutive line numbers into ranges: 12-14, 20.
    private static string FormatRanges(IReadOnlyList<int> lines)
    {
        StringBuilder builder = new();
        int index = 0;
        while (index < lines.Count)
        {
            int start = lines[index];
            int end = start;
            index++;
            while (index < lines.Count && lines[index] == end + 1)
            {
                end = lines[index];
                index++;
            }

            if (builder.Length > 0)
            {
                _ = builder.Append(", ");
            }

            _ = start == end
                ? builder.Append(start.ToString(CultureInfo.InvariantCulture))
                : builder.Append(start.ToString(CultureInfo.InvariantCulture)).Append('-').Append(end.ToString(CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }
}
