using System.Globalization;
using System.Text.Json.Nodes;
using Sy11a.Gate.Workspace;

namespace Sy11a.Gate.Tests;

public sealed class WorkspaceCensusWriterTests : IDisposable
{
    private readonly string _workspace = Directory.CreateTempSubdirectory("sy11a-wscensus-").FullName;

    public void Dispose() => Directory.Delete(_workspace, recursive: true);

    [Fact]
    public void Write_NamesTheFileAfterTheDayUnderCensus()
    {
        string path = WorkspaceCensusWriter.Write(_workspace, new CensusReport([], [], 0, []), new DateOnly(2026, 3, 9));

        Assert.Equal(Path.Combine(_workspace, "census", "2026-03-09.json"), path);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Write_UnsortedInput_IsSortedOrdinalByRuleIdAndByProjectNameThenFramework()
    {
        CensusReport report = new(
            [new("CA2007", 1, 1), new("CA1822", 3, 1), new("IDE0005", 2, 2), new("CA1031", 5, 4)],
            [
                new("b", "net8.0", "12.0"),
                new("a", "net9.0", "13.0"),
                new("B", "net10.0", "14.0"),
                new("a", "net10.0", "14.0"),
                new("b", "net10.0", "14.0"),
            ],
            0,
            []);

        string path = WorkspaceCensusWriter.Write(_workspace, report, new DateOnly(2026, 1, 2));

        JsonNode json = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal(["CA1031", "CA1822", "CA2007", "IDE0005"], json["rules"]!.AsArray().Select(n => (string)n!["ruleId"]!), StringComparer.Ordinal);
        Assert.Equal(
            ["B/net10.0", "a/net10.0", "a/net9.0", "b/net10.0", "b/net8.0"],
            json["projects"]!.AsArray().Select(n => (string)n!["name"]! + "/" + (string)n["targetFramework"]!),
            StringComparer.Ordinal);
        JsonNode rule = json["rules"]!.AsArray()[1]!;
        Assert.Equal(("CA1822", 3, 1), ((string)rule["ruleId"]!, (int)rule["findings"]!, (int)rule["files"]!));
        Assert.Equal("12.0", (string)json["projects"]!.AsArray()[4]!["languageVersion"]!);
    }

    [Fact]
    public void Write_DifferentInputOrders_AreByteIdenticalAndASameDayRerunOverwrites()
    {
        CensusRule[] rules = [new("CA1822", 3, 1), new("CA1031", 5, 4)];
        CensusProject[] projects = [new("App", "net10.0", "14.0"), new("Lib", "net10.0", "14.0")];
        DateOnly day = new(2026, 5, 6);

        string first = WorkspaceCensusWriter.Write(_workspace, new CensusReport(rules, projects, 7, []), day);
        byte[] firstBytes = File.ReadAllBytes(first);
        string second = WorkspaceCensusWriter.Write(_workspace, new CensusReport([.. rules.Reverse()], [.. projects.Reverse()], 7, []), day);

        Assert.Equal(first, second);
        Assert.Equal(firstBytes, File.ReadAllBytes(second));
        _ = Assert.Single(Directory.GetFiles(Path.Combine(_workspace, "census")));
    }

    [Fact]
    public void Write_CarriesTheCSharpFileCountAndSortsVariantsByFamilyAndTheirCountsByVariant()
    {
        CensusReport report = new(
            [],
            [],
            42,
            [
                new("var-vs-explicit", ["IDE0008"], [new("var", 5), new("explicit", 1)]),
                new("braces", ["RCS1004", "IDE0011"], [new("omitted", 0), new("always", 9)]),
            ]);

        string path = WorkspaceCensusWriter.Write(_workspace, report, new DateOnly(2026, 1, 2));

        JsonNode json = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal(42, (int)json["cSharpFiles"]!);
        JsonArray variants = json["variants"]!.AsArray();
        Assert.Equal(["braces", "var-vs-explicit"], variants.Select(v => (string)v!["family"]!), StringComparer.Ordinal);
        Assert.Equal(["IDE0011", "RCS1004"], variants[0]!["ruleIds"]!.AsArray().Select(r => (string)r!), StringComparer.Ordinal);
        Assert.Equal(["always=9", "omitted=0"], variants[0]!["counts"]!.AsArray().Select(c => CountText(c!)), StringComparer.Ordinal);
        Assert.Equal(["explicit=1", "var=5"], variants[1]!["counts"]!.AsArray().Select(c => CountText(c!)), StringComparer.Ordinal);
    }

    private static string CountText(JsonNode count)
        => (string)count["variant"]! + "=" + ((int)count["sites"]!).ToString(CultureInfo.InvariantCulture);

    [Fact]
    public void WriteProposal_WritesTheGlobalConfigWithoutBomAndTheSidecar_AndASecondCallOverwrites()
    {
        DateOnly day = new(2026, 10, 19);
        const string text = "# one\nsome_key = value\n";

        string directory = WorkspaceCensusWriter.WriteProposal(_workspace, day, text, "1.2.3");

        Assert.Equal(Path.Combine(_workspace, "census", "2026-10-19-profile"), directory);
        byte[] bytes = File.ReadAllBytes(Path.Combine(directory, "profile.globalconfig"));
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(text), bytes);
        Assert.False(bytes is [0xEF, 0xBB, 0xBF, ..], "the file starts with a BOM.");
        JsonNode sidecar = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "sy11a-profile.json")))!;
        Assert.Equal(["policyVersion", "schemaVersion"], sidecar.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal(1, (int)sidecar["schemaVersion"]!);
        Assert.Equal("1.2.3", (string)sidecar["policyVersion"]!);

        string again = WorkspaceCensusWriter.WriteProposal(_workspace, day, "# two\nother = x\n", "4.5.6");

        Assert.Equal(directory, again);
        Assert.Equal("# two\nother = x\n", File.ReadAllText(Path.Combine(directory, "profile.globalconfig")));
        Assert.Equal("4.5.6", (string)JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "sy11a-profile.json")))!["policyVersion"]!);
        Assert.Equal(["profile.globalconfig", "sy11a-profile.json"], Directory.GetFiles(directory).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }
}
