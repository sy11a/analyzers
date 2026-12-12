using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sy11a.Lint.Report;

// Pure reader + renderer for the JSON `sy11a-test mutate` writes.
// CLI owns the file read and git lookup; here parses JSON, renders
// Markdown. Unknown JSON properties are ignored.
internal static class MutateSummary
{
    internal const string Heading = "## Mutation testing (report only)";
    internal const string RelativePath = "artifacts/sy11a-test/mutate.json";

    internal sealed record Report(
        string Head,
        string? BaseSha,
        string? BaseRef,
        IReadOnlyList<Survivor> Survivors,
        Counts Counts,
        IReadOnlyList<Run> Runs);

    internal sealed record Survivor(string File, int StartLine, string Mutator, int MethodComplexity);

    internal sealed record Counts(int SurvivedMutants, int SurvivedLines, int DroppedByCap, int NoFastTest);

    internal sealed record Run(string ProductionProject, string Tier, int Mutants, int? Tested, double? Score);

    internal readonly record struct ParseResult(string? Reason, Report? Value);

    private static readonly JsonSerializerOptions _readerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    // Parses the JSON. On failure Reason is set and Value is null;
    // the caller renders the one-line warning with that reason.
    internal static ParseResult TryParse(string jsonText)
    {
        if (string.IsNullOrWhiteSpace(jsonText))
        {
            return new ParseResult(Reason: "empty file", Value: null);
        }

        ReportDto dto;
        try
        {
            dto = JsonSerializer.Deserialize<ReportDto>(jsonText, _readerOptions)
                ?? throw new JsonException("empty JSON");
        }
        catch (JsonException ex)
        {
            return new ParseResult(Reason: ShortJsonMessage(ex.Message), Value: null);
        }

        if (string.IsNullOrEmpty(dto.Head))
        {
            return new ParseResult(Reason: "missing or empty `head`", Value: null);
        }

        List<Survivor> survivors = [with(dto.Survivors.Count)];
        foreach (SurvivorDto s in dto.Survivors)
        {
            survivors.Add(new Survivor(s.File, s.StartLine, s.Mutator ?? string.Empty, s.MethodComplexity));
        }

        CountsDto c = dto.Counts;
        Counts counts = new(c.SurvivedMutants, c.SurvivedLines, c.DroppedByCap, c.NoFastTest);

        List<Run> runs = [with(dto.Runs.Count)];
        foreach (RunDto r in dto.Runs)
        {
            runs.Add(new Run(
                r.ProductionProject ?? string.Empty,
                r.Tier ?? string.Empty,
                r.Mutants,
                r.Tested,
                r.Score));
        }

        Report report = new(
            dto.Head,
            dto.Base,
            dto.BaseRef,
            survivors,
            counts,
            runs);
        return new ParseResult(Reason: null, Value: report);
    }

    // Renders lines from the parsed report. `currentHeadSha` is the
    // trimmed `git rev-parse HEAD`, or null when git failed.
    internal static string Render(Report report, string? currentHeadSha)
    {
        StringBuilder sb = new();
        sb.AppendLine(Heading);

        string headShort = First12(report.Head);
        if (!string.Equals(report.Head, currentHeadSha, StringComparison.Ordinal))
        {
            string refText = currentHeadSha is null ? "(unknown)" : First12(currentHeadSha);
            sb.Append("Stale: from ").Append(headShort)
              .Append(", not the current HEAD ").Append(refText)
              .AppendLine("; run sy11a-test mutate again.");
            return sb.ToString();
        }

        AppendFromLine(sb, report, headShort);
        AppendCountsLine(sb, report);
        AppendRunsTable(sb, report.Runs);
        AppendTopSurvivors(sb, report.Survivors);
        sb.Append("Details: ").Append(RelativePath).AppendLine(".");
        return sb.ToString();
    }

    // One-line unreadable summary: heading + one warning.
    internal static string RenderUnreadable(string reason)
    {
        StringBuilder sb = new();
        sb.AppendLine(Heading);
        sb.Append(RelativePath).Append(" is not readable: ").Append(reason).AppendLine(".");
        return sb.ToString();
    }

    private static void AppendFromLine(StringBuilder sb, Report report, string headShort)
    {
        sb.Append("From sy11a-test mutate on ").Append(headShort);
        if (report.BaseSha is null || report.BaseRef is null)
        {
            sb.AppendLine(", no base.");
            return;
        }

        sb.Append(", base ").Append(report.BaseRef)
          .Append(" (").Append(First12(report.BaseSha)).AppendLine(").");
    }

    private static void AppendCountsLine(StringBuilder sb, Report report)
    {
        sb.Append("Survivors listed: ").Append(Count(report.Survivors.Count))
          .Append(". Survived mutants: ").Append(Count(report.Counts.SurvivedMutants))
          .Append(" on ").Append(Count(report.Counts.SurvivedLines)).Append(" lines")
          .Append("; dropped by the cap: ").Append(Count(report.Counts.DroppedByCap))
          .Append("; no fast test reaches: ").Append(Count(report.Counts.NoFastTest))
          .AppendLine(".");
    }

    private static void AppendRunsTable(StringBuilder sb, IReadOnlyList<Run> runs)
    {
        if (runs.Count is 0)
        {
            return;
        }

        sb.AppendLine("| Production project | Tier | Mutants | Tested | Score |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (Run run in runs)
        {
            sb.Append("| ").Append(run.ProductionProject)
              .Append(" | ").Append(run.Tier)
              .Append(" | ").Append(Count(run.Mutants))
              .Append(" | ").Append(FormatTested(run.Tested))
              .Append(" | ").Append(FormatScore(run.Score))
              .AppendLine(" |");
        }
    }

    private static void AppendTopSurvivors(StringBuilder sb, IReadOnlyList<Survivor> survivors)
    {
        if (survivors.Count is 0)
        {
            return;
        }

        sb.AppendLine("Top survivors:");
        int max = Math.Min(3, survivors.Count);
        for (int i = 0; i < max; i++)
        {
            Survivor s = survivors[i];
            sb.Append("- ").Append(s.File).Append(':').Append(Count(s.StartLine))
              .Append(' ').Append(s.Mutator)
              .Append(" (CC ").Append(Count(s.MethodComplexity)).AppendLine(")");
        }
    }

    private static string First12(string sha) =>
        sha.Length >= 12 ? sha[..12] : sha;

    private static string Count(int value) =>
        value.ToString(CultureInfo.InvariantCulture);

    private static string FormatScore(double? score)
    {
        if (score is null)
        {
            return "n/a";
        }

        return (score.Value * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";
    }

    private static string FormatTested(int? tested)
    {
        if (tested is null)
        {
            return "n/a";
        }

        return tested.Value.ToString(CultureInfo.InvariantCulture);
    }

    private static string ShortJsonMessage(string message)
    {
        int newlineAt = message.IndexOf('\n', StringComparison.Ordinal);
        string trimmed = newlineAt < 0 ? message : message[..newlineAt];
        return trimmed.TrimEnd().TrimEnd('.');
    }

    // DTOs match the JSON contract written by Sy11a.Test.Mutation.MutateOutput.
    // Properties are case-insensitive so `survivedMutants` and `SurvivedMutants`
    // both bind.
    private sealed class ReportDto
    {
        [JsonPropertyName("head")] public string? Head { get; set; }
        [JsonPropertyName("base")] public string? Base { get; set; }
        [JsonPropertyName("baseRef")] public string? BaseRef { get; set; }
        [JsonPropertyName("survivors")] public List<SurvivorDto> Survivors { get; set; } = [];
        [JsonPropertyName("counts")] public CountsDto Counts { get; set; } = new();
        [JsonPropertyName("runs")] public List<RunDto> Runs { get; set; } = [];
    }

    private sealed class SurvivorDto
    {
        [JsonPropertyName("file")] public string File { get; set; } = string.Empty;
        [JsonPropertyName("startLine")] public int StartLine { get; set; }
        [JsonPropertyName("mutator")] public string? Mutator { get; set; }
        [JsonPropertyName("methodComplexity")] public int MethodComplexity { get; set; }
    }

    private sealed class CountsDto
    {
        [JsonPropertyName("survivedMutants")] public int SurvivedMutants { get; set; }
        [JsonPropertyName("survivedLines")] public int SurvivedLines { get; set; }
        [JsonPropertyName("droppedByCap")] public int DroppedByCap { get; set; }
        [JsonPropertyName("noFastTest")] public int NoFastTest { get; set; }
    }

    private sealed class RunDto
    {
        [JsonPropertyName("productionProject")] public string? ProductionProject { get; set; }
        [JsonPropertyName("tier")] public string? Tier { get; set; }
        [JsonPropertyName("mutants")] public int Mutants { get; set; }
        [JsonPropertyName("tested")] public int? Tested { get; set; }
        [JsonPropertyName("score")] public double? Score { get; set; }
    }
}
