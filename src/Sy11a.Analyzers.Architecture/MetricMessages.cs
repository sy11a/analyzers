using System.Globalization;

namespace Sy11a.Analyzers.Architecture;

// The message formats of SYA0101 to SYA0104, shared by MetricAnalyzer
// and ArchProfileMetrics, plus the profile-mode SYA0107 message and
// the report-only 'worse than the base' note.
public static class MetricMessages
{
    public const string CyclomaticComplexityFormat = "'{0}' has a cyclomatic complexity of {1}, over the limit of {2}. Fix: split the method into smaller ones that each make one decision, or replace branch chains with a lookup or polymorphism.";

    public const string MaintainabilityIndexFormat = "'{0}' has a maintainability index of {1}, under the limit of {2}. Fix: extract cohesive parts into named methods or types until each piece is short and does one thing.";

    public const string ClassCouplingFormat = "'{0}' is coupled with {1} types, over the limit of {2}. Fix: split the type by responsibility so that each part depends on few types, or put a facade or an interface in front of a cluster it only passes through.";

    public const string DepthOfInheritanceFormat = "'{0}' has a depth of inheritance of {1}, over the limit of {2}. Fix: flatten the hierarchy by composing the behaviours as fields or interfaces instead of inheriting them.";

    // The SYA0107 message for a method that grew past its base value:
    // '{symbol}' has a cyclomatic complexity of {head}, up from {base} at {baseRef} (limit {threshold}).
    public const string WorseThanBaselineFormat = "'{0}' has a cyclomatic complexity of {1}, up from {2} at {3} (limit {4})";

    // The report-only "worse than the base" message for MI, coupling,
    // and depth. '{symbol}' has a {metric words} of {head}, worse than {base} at {baseRef} (limit {threshold}).
    public const string ReportOnlyWorseThanBaselineFormat = "'{0}' has a {1} of {2}, worse than {3} at {4} (limit {5})";

    // Key -> over-the-threshold message format, the same mapping as
    // MetricAnalyzer.DescriptorFor. InvariantCulture is left to the caller
    // (string.Format with CultureInfo.InvariantCulture).
    public static string OverThresholdFormat(string key)
    {
        return key switch
        {
            "cyclomatic_complexity" => CyclomaticComplexityFormat,
            "maintainability_index" => MaintainabilityIndexFormat,
            "class_coupling" => ClassCouplingFormat,
            _ => DepthOfInheritanceFormat,
        };
    }

    // Human-readable metric words for the report-only SYA0102 to SYA0104
    // verdict, paired by key.
    public static string WordsFor(string key)
    {
        return key switch
        {
            "maintainability_index" => "maintainability index",
            "class_coupling" => "class coupling",
            _ => "depth of inheritance",
        };
    }

    // Convenience: format the over-threshold message with InvariantCulture.
    public static string FormatOverThreshold(string key, string symbol, int value, int threshold)
        => string.Format(CultureInfo.InvariantCulture, OverThresholdFormat(key), symbol, value, threshold);

    public static string FormatWorseThanBaseline(string symbol, int head, int baseValue, string baseRef, int threshold)
        => string.Format(CultureInfo.InvariantCulture, WorseThanBaselineFormat, symbol, head, baseValue, baseRef, threshold);

    public static string FormatReportOnlyWorseThanBaseline(string symbol, string metricWords, int head, int baseValue, string baseRef, int threshold)
        => string.Format(CultureInfo.InvariantCulture, ReportOnlyWorseThanBaselineFormat, symbol, metricWords, head, baseValue, baseRef, threshold);
}
