using System.Globalization;
using System.Text;

namespace Sy11a.Arch.Cli;

// Shared entry text for the `metric_debt` block (case 0004 R-066).
// `init` writes a fresh file from `InitDraft`; `debt` splices the
// block into an existing file. Both must produce the same per-entry
// YAML or the diff in the second run is a reflow. The format is
// identical to what `init` has always written: project and symbol
// double-quoted, metric values plain integers, four-space indent
// under a two-space list item, one entry per line group.
internal static class MetricDebtYamlFormat
{
    public const string BlockKey = "metric_debt:";

    public static void AppendBlock(StringBuilder builder, IReadOnlyList<MetricDebtDraftEntry> entries, string lineEnding)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(lineEnding);

        _ = builder.Append(BlockKey).Append(lineEnding);
        foreach (MetricDebtDraftEntry entry in entries)
        {
            _ = builder.Append(Indent(2)).Append("- project: ").Append(EscapeScalar(entry.Project)).Append(lineEnding);
            _ = builder.Append(Indent(4)).Append("symbol: ").Append(EscapeScalar(entry.Symbol)).Append(lineEnding);
            AppendIntMetric(builder, "cyclomatic_complexity", entry.CyclomaticComplexity, lineEnding);
            AppendIntMetric(builder, "maintainability_index", entry.MaintainabilityIndex, lineEnding);
            AppendIntMetric(builder, "class_coupling", entry.ClassCoupling, lineEnding);
            AppendIntMetric(builder, "depth_of_inheritance", entry.DepthOfInheritance, lineEnding);
        }
    }

    private static void AppendIntMetric(StringBuilder builder, string key, int? value, string lineEnding)
    {
        if (value is null)
        {
            return;
        }

        _ = builder.Append(Indent(4)).Append(key).Append(": ")
            .Append(value.Value.ToString(CultureInfo.InvariantCulture))
            .Append(lineEnding);
    }

    private static string Indent(int level) => new(' ', level);

    private static string EscapeScalar(string value)
    {
        StringBuilder builder = new(value.Length + 2);
        _ = builder.Append('"');
        foreach (char c in value)
        {
            if (c is '\\' or '"')
            {
                _ = builder.Append('\\');
            }

            _ = builder.Append(c);
        }

        _ = builder.Append('"');
        return builder.ToString();
    }
}
