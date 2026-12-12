using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Sy11a.Gate;

namespace Sy11a.Lint.SmallTests;

public sealed class SarifReportWriterTests : IDisposable
{
    private static readonly JsonSchema _schema = SarifSchema.Instance;

    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private JsonNode Write(CheckReport report)
    {
        using MemoryStream stream = new();
        SarifReportWriter.Write(report, _repo.Root, "1.2.3", stream);
        stream.Position = 0;
        JsonNode node = JsonNode.Parse(stream)!;
        EvaluationResults result = _schema.Evaluate(JsonSerializer.SerializeToElement(node), new EvaluationOptions { OutputFormat = OutputFormat.List });
        Assert.True(result.IsValid, node.ToJsonString());
        return node;
    }

    private static JsonNode Invocation(JsonNode sarif) => sarif["runs"]![0]!["invocations"]![0]!;

    [Fact]
    public void Clean_ValidatesAndHasContractFields()
    {
        _ = _repo.AddProject("App", "net10.0");

        JsonNode sarif = Write(_repo.Build());

        JsonNode run = sarif["runs"]!.AsArray().Single()!;
        Assert.Equal("sy11a-lint", (string?)run["tool"]!["driver"]!["name"]);
        Assert.Equal("1.2.3", (string?)run["tool"]!["driver"]!["version"]);
        JsonNode inv = Invocation(sarif);
        Assert.Equal("clean", (string?)inv["properties"]!["sy11a.status"]);
        Assert.Equal(0, (int?)inv["properties"]!["sy11a.exitCode"]);
        Assert.Equal("full", (string?)inv["properties"]!["sy11a.mode"]);
        Assert.True((bool?)inv["executionSuccessful"]);
        Assert.Empty(run["results"]!.AsArray());
        Assert.Equal(["artifacts/App.net10.0.sarif"],
            inv["properties"]!["sy11a.sourceLogs"]!.AsArray().Select(n => (string?)n).ToArray());
    }

    [Fact]
    public void ToolName_SetsTheDriverName()
    {
        _ = _repo.AddProject("App", "net10.0");

        using MemoryStream stream = new();
        SarifReportWriter.Write(_repo.Build(), _repo.Root, "1.2.3", stream, "sy11a-test");
        stream.Position = 0;
        JsonNode sarif = JsonNode.Parse(stream)!;

        Assert.Equal("sy11a-test", (string?)sarif["runs"]![0]!["tool"]!["driver"]!["name"]);
    }

    private CheckReport BuildWithOtherConfigurations(IReadOnlyList<RunOtherConfiguration>? otherConfigurations)
        => _repo.BuildFullRun(otherConfigurations);

    [Fact]
    public void OtherConfigurations_AreWrittenAsProjectPathAndConfigurationObjects()
    {
        CheckReport report = BuildWithOtherConfigurations(
        [
            new RunOtherConfiguration("Lib", "Lib/Lib.csproj", "Release"),
            new RunOtherConfiguration("Tool", "Tool/Tool.csproj", "Staging"),
        ]);

        JsonArray rows = Invocation(Write(report))["properties"]!["sy11a.otherConfigurations"]!.AsArray();

        Assert.Equal(2, rows.Count);
        Assert.Equal("Lib", (string?)rows[0]!["project"]);
        Assert.Equal("Lib/Lib.csproj", (string?)rows[0]!["path"]);
        Assert.Equal("Release", (string?)rows[0]!["configuration"]);
        Assert.Equal("Tool", (string?)rows[1]!["project"]);
        Assert.Equal("Tool/Tool.csproj", (string?)rows[1]!["path"]);
        Assert.Equal("Staging", (string?)rows[1]!["configuration"]);
    }

    [Fact]
    public void WithoutOtherConfigurations_ThePropertyIsAbsent()
    {
        JsonNode properties = Invocation(Write(BuildWithOtherConfigurations(otherConfigurations: null)))["properties"]!;

        Assert.Null(properties["sy11a.otherConfigurations"]);
        Assert.Equal(1.5, (double?)properties["sy11a.buildSeconds"]);
    }

    [Fact]
    public void SrcRoot_IsFileUriEndingWithSlash()
    {
        JsonNode sarif = Write(_repo.Build());

        string? uri = (string?)sarif["runs"]![0]!["originalUriBaseIds"]!["SRCROOT"]!["uri"];

        Assert.NotNull(uri);
        Assert.StartsWith("file:///", uri, StringComparison.Ordinal);
        Assert.EndsWith("/", uri, StringComparison.Ordinal);
    }

    [Fact]
    public void Findings_ValidateAndCarryLocationAndProperties()
    {
        string file = _repo.WriteSource(Path.Combine("src", "A.cs"), "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file, 4, 7, "bad"));
        _ = _repo.AddProject("App", "net8.0", new Diag("MA0001", "warning", file, 4, 7, "bad"));

        JsonNode sarif = Write(_repo.Build());

        JsonNode inv = Invocation(sarif);
        Assert.Equal("findings", (string?)inv["properties"]!["sy11a.status"]);
        Assert.Equal(1, (int?)inv["properties"]!["sy11a.exitCode"]);
        Assert.True((bool?)inv["executionSuccessful"]);
        JsonNode result = sarif["runs"]![0]!["results"]!.AsArray().Single()!;
        Assert.Equal("MA0001", (string?)result["ruleId"]);
        Assert.Equal("warning", (string?)result["level"]);
        Assert.Equal("bad", (string?)result["message"]!["text"]);
        JsonNode phys = result["locations"]!.AsArray().Single()!["physicalLocation"]!;
        Assert.Equal("src/A.cs", (string?)phys["artifactLocation"]!["uri"]);
        Assert.Equal("SRCROOT", (string?)phys["artifactLocation"]!["uriBaseId"]);
        Assert.Equal(4, (int?)phys["region"]!["startLine"]);
        Assert.Equal(7, (int?)phys["region"]!["startColumn"]);
        Assert.Equal(["App"],
            result["properties"]!["sy11a.projects"]!.AsArray().Select(n => (string?)n).ToArray());
        Assert.Equal(["net10.0", "net8.0"],
            result["properties"]!["sy11a.targetFrameworks"]!.AsArray().Select(n => (string?)n).ToArray());
        JsonNode rule = sarif["runs"]![0]!["tool"]!["driver"]!["rules"]!.AsArray().Single()!;
        Assert.Equal("MA0001", (string?)rule["id"]);
        Assert.Equal("Title of MA0001", (string?)rule["shortDescription"]!["text"]);
        Assert.Equal("https://example.test/MA0001", (string?)rule["helpUri"]);
    }

    [Fact]
    public void RuleWithWhy_WritesSy11aWhyDoNotProperties()
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file));
        _repo.Catalog = RuleCatalog.Parse(/*lang=json,strict*/ """{"rules":[{"id":"MA0001","title":"T","text":{"why":"W","do":"D","not":"N"}}]}""");

        JsonNode sarif = Write(_repo.Build());

        JsonNode rule = sarif["runs"]![0]!["tool"]!["driver"]!["rules"]!.AsArray().Single()!;
        Assert.Equal("W", (string?)rule["properties"]!["sy11a.why"]);
        Assert.Equal("D", (string?)rule["properties"]!["sy11a.do"]);
        Assert.Equal("N", (string?)rule["properties"]!["sy11a.not"]);
    }

    [Fact]
    public void RuleWithoutWhy_HasNoProperties()
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file));

        JsonNode sarif = Write(_repo.Build());

        JsonNode rule = sarif["runs"]![0]!["tool"]!["driver"]!["rules"]!.AsArray().Single()!;
        Assert.Null(rule["properties"]);
    }

    [Fact]
    public void Error_ValidatesAndListsNotifications()
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("AD0001", "note", file, Message: "analyzer crashed"));
        _ = _repo.AddRaw("Gone", "net10.0", content: null);

        JsonNode sarif = Write(_repo.Build(new ToolProblem("SY-BUILD", "msbuild failed")));

        JsonNode inv = Invocation(sarif);
        Assert.Equal("error", (string?)inv["properties"]!["sy11a.status"]);
        Assert.Equal(2, (int?)inv["properties"]!["sy11a.exitCode"]);
        Assert.False((bool?)inv["executionSuccessful"]);
        string?[] ids =
        [
            .. inv["toolExecutionNotifications"]!.AsArray()
                .Select(n => (string?)n!["descriptor"]!["id"]).Order(StringComparer.Ordinal),
        ];
        Assert.Equal(["AD0001", "SY-BUILD", "SY-NOSARIF"], ids);
        Assert.All(inv["toolExecutionNotifications"]!.AsArray(),
            n => Assert.False(string.IsNullOrEmpty((string?)n!["message"]!["text"])));
    }

    [Fact]
    public void FindingWithoutLocation_HasNoLocationsAndValidates()
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file, NoLocation: true));

        JsonNode sarif = Write(_repo.Build());

        JsonNode result = sarif["runs"]![0]!["results"]!.AsArray().Single()!;
        Assert.Null(result["locations"]);
    }

    [Fact]
    public void FileOutsideRoot_IsAbsoluteFileUriWithoutUriBaseId()
    {
        string outside = _repo.OutsidePath("Gen.cs");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", outside));

        JsonNode sarif = Write(_repo.Build());

        JsonNode artifact = sarif["runs"]![0]!["results"]![0]!["locations"]![0]!["physicalLocation"]!["artifactLocation"]!;
        Assert.Equal(new Uri(outside).AbsoluteUri, (string?)artifact["uri"]);
        Assert.Null(artifact["uriBaseId"]);
    }

    [Fact]
    public void PathWithSpace_ValidatesAndRoundTrips()
    {
        string file = _repo.WriteSource(Path.Combine("my dir", "A b.cs"), "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file));

        JsonNode sarif = Write(_repo.Build());

        JsonNode artifact = sarif["runs"]![0]!["results"]![0]!["locations"]![0]!["physicalLocation"]!["artifactLocation"]!;
        Assert.Equal("SRCROOT", (string?)artifact["uriBaseId"]);
        Assert.Equal("my%20dir/A%20b.cs", (string?)artifact["uri"]);
        Assert.Equal("my dir/A b.cs", Uri.UnescapeDataString((string)artifact["uri"]!));
    }

    [Fact]
    public void SameInput_GivesSameOutput()
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file));
        CheckReport report = _repo.Build();

        Assert.Equal(Write(report).ToJsonString(), Write(report).ToJsonString());
    }
}
