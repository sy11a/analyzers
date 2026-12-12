using System.Text.Json.Nodes;

namespace Sy11a.Gate.Tests;

/// <summary>
/// A finding may point relative to a named SARIF base besides the repository (case 0011, a host finding relative to the
/// dotnet root): the base is declared next to SRCROOT in <c>originalUriBaseIds</c>, the result names it in
/// <c>uriBaseId</c>, and the Markdown shows it in front of the path. Findings without a base are unchanged.
/// </summary>
public sealed class UriBaseTests
{
    private const string Root = "/repo";

    private const string DotnetRoot = "/usr/share/dotnet";

    private static FindingDetails Based(string baseId) => new(Subject: null, FixSafety: null, FixCommand: null, FixSharedRef: null, PathBaseId: baseId);

    private static Finding FindingAt(string path, int line, FindingDetails? details)
        => new("SYV0020", "error", "the message", path, line, 0, 0, 0, [], [], details);

    private static CheckReportSections Bases(params (string Id, string Path)[] bases)
    {
        return new(
            Settings: null,
            NotChecked: null,
            Advisory: null,
            UriBases: bases.ToDictionary(b => b.Id, b => b.Path, StringComparer.Ordinal));
    }

    private static CheckReport ReportOf(IReadOnlyList<Finding> findings, CheckReportSections? sections)
        => new(CheckStatus.Findings, ExitCode: 1, Rules: [], Findings: findings, Problems: [], SourceLogs: [], Run: null, Sections: sections);

    private static string SarifText(CheckReport report)
    {
        using MemoryStream stream = new();
        SarifReportWriter.Write(report, Root, "1.2.3", stream);
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static JsonNode Sarif(CheckReport report) => JsonNode.Parse(SarifText(report))!;

    private static JsonNode Location(JsonNode sarif, int result)
        => sarif["runs"]![0]!["results"]![result]!["locations"]![0]!["physicalLocation"]!;

    [Fact]
    public void A_based_finding_names_its_base_and_the_base_is_declared_as_a_file_uri_with_a_trailing_slash()
    {
        CheckReport report = ReportOf(
            [FindingAt("shared/Microsoft.NETCore.App/10.0.6/", 0, Based("DOTNET_ROOT"))],
            Bases(("DOTNET_ROOT", DotnetRoot)));

        JsonNode sarif = Sarif(report);

        JsonNode artifact = Location(sarif, 0)["artifactLocation"]!;
        Assert.Equal("shared/Microsoft.NETCore.App/10.0.6/", (string?)artifact["uri"]);
        Assert.Equal("DOTNET_ROOT", (string?)artifact["uriBaseId"]);
        JsonNode bases = sarif["runs"]![0]!["originalUriBaseIds"]!;
        Assert.Equal("file:///usr/share/dotnet/", (string?)bases["DOTNET_ROOT"]!["uri"]);
        Assert.Equal("file:///repo/", (string?)bases["SRCROOT"]!["uri"]);
    }

    [Fact]
    public void A_based_finding_with_line_zero_has_no_region()
    {
        CheckReport report = ReportOf(
            [FindingAt("sdk/10.0.106/", 0, Based("DOTNET_ROOT"))],
            Bases(("DOTNET_ROOT", DotnetRoot)));

        Assert.Null(Location(Sarif(report), 0)["region"]);
    }

    [Fact]
    public void A_finding_without_a_base_keeps_SRCROOT_next_to_a_based_one()
    {
        CheckReport report = ReportOf(
            [
                FindingAt("sdk/10.0.106/", 0, Based("DOTNET_ROOT")),
                FindingAt("src/A.cs", 3, details: null),
                FindingAt("src/B.cs", 4, new FindingDetails(Subject: null, FixSafety: null, FixCommand: null, FixSharedRef: null)),
            ],
            Bases(("DOTNET_ROOT", DotnetRoot)));

        JsonNode sarif = Sarif(report);

        Assert.Equal("DOTNET_ROOT", (string?)Location(sarif, 0)["artifactLocation"]!["uriBaseId"]);
        Assert.Equal("SRCROOT", (string?)Location(sarif, 1)["artifactLocation"]!["uriBaseId"]);
        Assert.Equal("SRCROOT", (string?)Location(sarif, 2)["artifactLocation"]!["uriBaseId"]);
    }

    [Fact]
    public void Several_bases_are_declared_in_ordinal_key_order_after_SRCROOT()
    {
        CheckReport report = ReportOf(
            [FindingAt("a/", 0, Based("ZED"))],
            Bases(("ZED", "/z"), ("ALPHA", "/a")));

        JsonObject bases = Sarif(report)["runs"]![0]!["originalUriBaseIds"]!.AsObject();

        Assert.Equal(["SRCROOT", "ALPHA", "ZED"], bases.Select(p => p.Key), StringComparer.Ordinal);
    }

    [Fact]
    public void A_base_named_SRCROOT_in_the_sections_does_not_replace_the_repository_base()
    {
        CheckReport report = ReportOf([FindingAt("src/A.cs", 1, details: null)], Bases(("SRCROOT", "/elsewhere")));

        JsonNode bases = Sarif(report)["runs"]![0]!["originalUriBaseIds"]!;

        Assert.Equal("file:///repo/", (string?)bases["SRCROOT"]!["uri"]);
    }

    [Fact]
    public void A_report_with_empty_or_missing_UriBases_writes_the_same_bytes_as_without_sections()
    {
        Finding[] findings = [FindingAt("src/A.cs", 3, details: null)];
        string plain = SarifText(ReportOf(findings, sections: null));

        string emptyBases = SarifText(ReportOf(findings, Bases()));
        string nullBases = SarifText(ReportOf(findings, new CheckReportSections(Settings: null, NotChecked: null, Advisory: null)));

        Assert.Equal(plain, emptyBases);
        Assert.Equal(plain, nullBases);
        Assert.DoesNotContain("DOTNET_ROOT", plain, StringComparison.Ordinal);
    }

    [Fact]
    public void A_based_finding_whose_base_is_not_declared_is_refused_with_an_InvalidOperationException()
    {
        CheckReport report = ReportOf([FindingAt("sdk/10.0.106/", 0, Based("GHOST"))], Bases(("DOTNET_ROOT", DotnetRoot)));

        _ = Assert.Throws<InvalidOperationException>(() => SarifText(report));
    }

    [Fact]
    public void An_undeclared_base_names_the_id_and_nothing_reaches_the_output_stream()
    {
        CheckReport report = ReportOf(
            [FindingAt("src/A.cs", 2, details: null), FindingAt("sdk/10.0.106/", 0, Based("GHOST"))],
            Bases(("DOTNET_ROOT", DotnetRoot)));
        using MemoryStream stream = new();

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => SarifReportWriter.Write(report, Root, "1.2.3", stream));

        Assert.Contains("GHOST", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, stream.Length);
    }

    [Fact]
    public void A_based_finding_with_no_UriBases_at_all_is_refused_too()
    {
        CheckReport report = ReportOf([FindingAt("sdk/10.0.106/", 0, Based("DOTNET_ROOT"))], sections: null);

        _ = Assert.Throws<InvalidOperationException>(() => SarifText(report));
    }

    [Fact]
    public void A_finding_based_on_SRCROOT_by_name_is_not_an_undeclared_base()
    {
        CheckReport report = ReportOf([FindingAt("src/A.cs", 2, Based("SRCROOT"))], sections: null);

        JsonNode sarif = Sarif(report);

        Assert.Equal("SRCROOT", (string?)Location(sarif, 0)["artifactLocation"]!["uriBaseId"]);
    }

    [Fact]
    public void A_based_finding_with_an_absolute_looking_path_stays_relative_to_its_base()
    {
        CheckReport report = ReportOf([FindingAt("/sdk/10.0.106/", 0, Based("DOTNET_ROOT"))], Bases(("DOTNET_ROOT", DotnetRoot)));

        JsonNode artifact = Location(Sarif(report), 0)["artifactLocation"]!;

        Assert.Equal("DOTNET_ROOT", (string?)artifact["uriBaseId"]);
    }

    [Fact]
    public void Markdown_prints_the_base_in_front_of_the_path_of_a_based_finding_and_no_line_zero()
    {
        CheckReport report = ReportOf(
            [FindingAt("shared/Microsoft.NETCore.App/10.0.6/", 0, Based("DOTNET_ROOT"))],
            Bases(("DOTNET_ROOT", DotnetRoot)));

        string markdown = MarkdownReport.Render(report, Root).ReplaceLineEndings("\n");

        Assert.Contains("- `DOTNET_ROOT/shared/Microsoft.NETCore.App/10.0.6/`: the message\n", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain(":0", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Markdown_prints_the_line_of_a_based_finding_that_has_one()
    {
        CheckReport report = ReportOf([FindingAt("conf/x.json", 7, Based("DOTNET_ROOT"))], Bases(("DOTNET_ROOT", DotnetRoot)));

        string markdown = MarkdownReport.Render(report, Root).ReplaceLineEndings("\n");

        Assert.Contains("- `DOTNET_ROOT/conf/x.json`:7: the message\n", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Markdown_of_an_unbased_finding_keeps_its_path_and_line_zero()
    {
        CheckReport report = ReportOf([FindingAt("src/A.cs", 0, details: null)], sections: null);

        string markdown = MarkdownReport.Render(report, Root).ReplaceLineEndings("\n");

        Assert.Contains("- `src/A.cs`:0: the message\n", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Markdown_never_reads_a_snippet_for_a_based_finding_even_when_the_path_exists_under_the_repository_root()
    {
        // The small tier of the Gate tests may open files; the repository root here is a real temporary directory that
        // holds a file at the very path the based finding names.
        using TempDirectory directory = new();
        _ = directory.WriteFile(Path.Combine("conf", "x.json"), "line one\nSECRET-SNIPPET\nline three\n");
        CheckReport report = ReportOf([FindingAt("conf/x.json", 2, Based("DOTNET_ROOT"))], Bases(("DOTNET_ROOT", DotnetRoot)));

        string markdown = MarkdownReport.Render(report, directory.Path);

        Assert.DoesNotContain("SECRET-SNIPPET", markdown, StringComparison.Ordinal);
    }
}
