using System.Globalization;
using Sy11a.Arch.Cli;
using static Sy11a.Arch.Tests.DuplicatesRepository;

namespace Sy11a.Arch.Tests;

/// <summary>
/// SYA1201 and the duplicate sections end to end (0004 R-040, R-040a, R-041, R-042, R-044, S-3, S-3a, S-4): <c>sy11a-arch check</c> as a child
/// process with the real jscpd from the cache, on a one-project git repository whose change is committed on a branch cut from <c>main</c>.
/// </summary>
public sealed class ArchDuplicatesTests
{
    internal const string DuplicatesHeading = "Duplicates (Type 1/2, full repository)";

    private const string AdvisoryHeading = "Advisory: Type 3 clones in changed lines";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static string RenamedMethod { get; } = Method("Sum", "items", "rate", "rush", "sum", "n", "rebate", "gross", "item", "k");

    private static int MethodLines { get; } = OriginalMethod.Split('\n').Length;

    // A class whose method is preceded and followed by members the original does not have, so the clone is exactly the method.
    internal static string Copy(string className, string method)
        => Usings + $"    public class {className}\n    {{\n        private int _marker;\n\n" + method + "\n\n        public int Marker() { return _marker; }\n    }\n}\n";

    private static string Note() => "namespace App\n{\n    public class Note\n    {\n    }\n}\n";

    private static string Row(string id, string idExpression)
        => $"            new RuleInfo(Id: {idExpression}, Title: \"t{id}\", FullDescription: null, HelpUri: null, Why: \"w\", Do: \"d\", Not: \"n\"),\n";

    private static string Rows(string? inserted)
    {
        string text = string.Empty;
        for (int i = 1; i <= 6; i++)
        {
            if (i is 4 && inserted is not null)
            {
                text += inserted;
            }

            string id = string.Create(CultureInfo.InvariantCulture, $"A{i}");
            text += Row(id, $"\"{id}\"");
        }

        return text;
    }

    // Two tables of the RuleInfoTable shape; they differ before `[` (a field and an expression-bodied property) so the clone is the collection.
    private static string Tables(string? firstInserted = null, string? secondInserted = null, string extraMembers = "")
    {
        return Usings
            + "    internal sealed record RuleInfo(string Id, string Title, string? FullDescription, string? HelpUri, string Why, string Do, string Not);\n\n"
            + "    internal static class Tables\n    {\n"
            + "        internal static readonly IReadOnlyList<RuleInfo> First =\n        [\n" + Rows(firstInserted) + "        ];\n\n"
            + "        internal static IReadOnlyList<RuleInfo> Second =>\n        [\n" + Rows(secondInserted) + "        ];\n"
            + extraMembers
            + "    }\n}\n";
    }

    private static string Dto(string typeName, string[] names)
    {
        string parameters = string.Join(
            ",\n",
            names.Select(static (name, index) => $"        [property: JsonPropertyName(\"{name.ToLowerInvariant()}\")] {(index % 2 is 0 ? "string?" : "int?")} {name} = null"));
        return $"    internal sealed record {typeName}(\n{parameters});\n";
    }

    private static string Dtos(string extra = "")
        => "using System.Text.Json.Serialization;\n\nnamespace App\n{\n" + Dto("AlphaDto", ["A", "B", "C", "D", "E", "F", "G", "H"]) + extra + "}\n";

    internal static async Task<SarifResult[]> Sya1201Async(string sarif)
        => [.. (await SarifReport.ReadAsync(sarif, Token)).Of("SYA1201")];

    /// <summary>
    /// A clone jscpd reports that the gate does not count: <c>--affected</c> exits 0 without SYA1201, and <c>--full</c> exits 0 and
    /// lists one table row that holds every one of <paramref name="rowParts"/>.
    /// </summary>
    internal static async Task AssertNotAFindingButFullListsAsync(TempDirectory directory, string solution, params string[] rowParts)
    {
        (CommandRun affected, SarifResult[] findings) = await AffectedRunAsync(directory, solution);
        Assert.True(affected.ExitCode is 0, affected.Describe());
        Assert.Empty(findings);

        using TempDirectory outside = new();
        CommandRun full = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution, "-o", outside.Combine("full.sarif"));
        Assert.True(full.ExitCode is 0, full.Describe());
        Assert.Contains(DuplicatesHeading, full.Output, StringComparison.Ordinal);
        AssertListedRow(full, rowParts);
    }

    /// <summary>
    /// The <c>--full</c> table has one row (a line that starts with <c>| Type</c>) that holds every one of <paramref name="parts"/>.
    /// </summary>
    internal static void AssertListedRow(CommandRun full, params string[] parts)
    {
        Assert.NotEmpty(parts);
        bool listed = full.Output.Split('\n').Any(line => line.StartsWith("| Type", StringComparison.Ordinal) && parts.All(part => line.Contains(part, StringComparison.Ordinal)));
        Assert.True(listed, "no table row holds " + string.Join(" and ", parts) + Environment.NewLine + full.Describe());
    }

    /// <summary>
    /// The row parts of a clone that starts at the line of <paramref name="fragment"/> in <c>App/Two.cs</c> and names <c>App/One.cs</c>.
    /// </summary>
    internal static string[] TwoStartingAt(TempDirectory directory, string fragment)
        => [string.Create(CultureInfo.InvariantCulture, $"App/Two.cs:{CheckFixtures.LineOf(directory.Combine("App", "Two.cs"), fragment)}-"), "App/One.cs:"];

    /// <summary>
    /// <c>--affected</c> exits 1; returns its SYA1201 results.
    /// </summary>
    internal static async Task<SarifResult[]> AffectedFindingsAsync(TempDirectory directory, string solution)
    {
        (CommandRun run, SarifResult[] findings) = await AffectedRunAsync(directory, solution);
        Assert.True(run.ExitCode is 1, run.Describe());
        return findings;
    }

    // `--affected` with the SARIF outside the repository: the run and its SYA1201 results.
    private static async Task<(CommandRun Run, SarifResult[] Findings)> AffectedRunAsync(TempDirectory directory, string solution)
    {
        using TempDirectory outside = new();
        string sarif = outside.Combine("check.sarif");
        return (await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "main", solution, "-o", sarif), await Sya1201Async(sarif));
    }

    private static async Task<(string Solution, string Sarif)> TypeTwoChangeAsync(TempDirectory directory, TempDirectory outside)
    {
        string solution = await BaseAsync(directory, ("App/Orders.cs", Orders()));
        await ChangeAsync(directory, ("App/Pricing.cs", Copy("Pricing", RenamedMethod)));
        return (solution, outside.Combine("check.sarif"));
    }

    [Fact]
    public async Task Affected_ARenamedPasteOfAMethodIsOneTypeTwoFindingOnTheNewFileNamingTheOldOneAsync()
    {
        using TempDirectory directory = new();
        using TempDirectory outside = new();
        (string solution, string sarif) = await TypeTwoChangeAsync(directory, outside);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "main", solution, "-o", sarif);

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifResult finding = Assert.Single(await Sya1201Async(sarif));
        Assert.Equal("App/Pricing.cs", finding.ArtifactPath);
        Assert.Equal(CheckFixtures.LineOf(directory.Combine("App", "Pricing.cs"), "public decimal Sum("), finding.Line);
        int oldStart = CheckFixtures.LineOf(directory.Combine("App", "Orders.cs"), "public decimal Total(");
        string oldRange = string.Create(CultureInfo.InvariantCulture, $"{oldStart}-{oldStart + MethodLines - 1}");
        Assert.StartsWith($"duplicate of App/Orders.cs:{oldRange} (", finding.Message, StringComparison.Ordinal);
        Assert.Contains("Type 2", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Affected_AnExactPasteOfAMethodIsATypeOneFindingAsync()
    {
        using TempDirectory directory = new();
        using TempDirectory outside = new();
        string solution = await BaseAsync(directory, ("App/Orders.cs", Orders()));
        await ChangeAsync(directory, ("App/Pricing.cs", Copy("Pricing", OriginalMethod)));
        string sarif = outside.Combine("check.sarif");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "main", solution, "-o", sarif);

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifResult finding = Assert.Single(await Sya1201Async(sarif));
        Assert.Equal("App/Pricing.cs", finding.ArtifactPath);
        Assert.Equal(CheckFixtures.LineOf(directory.Combine("App", "Pricing.cs"), "public decimal Total("), finding.Line);
        Assert.StartsWith("duplicate of App/Orders.cs:", finding.Message, StringComparison.Ordinal);
        Assert.Contains("Type 1", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Affected_ACloneThatNoChangeTouchesIsNotAFindingAsync()
    {
        using TempDirectory directory = new();
        using TempDirectory outside = new();
        string solution = await BaseAsync(directory, ("App/Orders.cs", Orders()), ("App/Pricing.cs", Copy("Pricing", RenamedMethod)));
        await ChangeAsync(directory, ("App/Note.cs", Note()));
        string sarif = outside.Combine("check.sarif");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "main", solution, "-o", sarif);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Empty(await Sya1201Async(sarif));
    }

    [Fact]
    public async Task Affected_ACopyAddedInTheSameFileIsAFindingAsync()
    {
        using TempDirectory directory = new();
        using TempDirectory outside = new();
        string solution = await BaseAsync(directory, ("App/Orders.cs", Orders()));
        await ChangeAsync(directory, ("App/Orders.cs", Orders("\n" + RenamedMethod + "\n")));
        string sarif = outside.Combine("check.sarif");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "main", solution, "-o", sarif);

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifResult finding = Assert.Single(await Sya1201Async(sarif));
        Assert.Equal("App/Orders.cs", finding.ArtifactPath);
        Assert.Equal(CheckFixtures.LineOf(directory.Combine("App", "Orders.cs"), "public decimal Sum("), finding.Line);
        Assert.StartsWith("duplicate of App/Orders.cs:", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Affected_ARowOfLiteralsInATableAndAMemberlessDtoRecordAreNotFindingsButFullStillListsThemAsync()
    {
        using TempDirectory directory = new();
        using TempDirectory outside = new();
        string solution = await BaseAsync(directory, ("App/Tables.cs", Tables()), ("App/Dtos.cs", Dtos()));
        await ChangeAsync(
            directory,
            ("App/Tables.cs", Tables(secondInserted: Row("N", "\"N\""))),
            ("App/Dtos.cs", Dtos(Dto("BetaDto", ["P", "Q", "R", "S", "T", "U", "V", "W"]))));
        string sarif = outside.Combine("check.sarif");

        CommandRun affected = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "main", solution, "-o", sarif);

        Assert.True(affected.ExitCode is 0, affected.Describe());
        Assert.Empty(await Sya1201Async(sarif));

        CommandRun full = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution, "-o", outside.Combine("full.sarif"));

        Assert.True(full.ExitCode is 0, full.Describe());
        Assert.Contains(DuplicatesHeading, full.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("No Type 1/2 clones.", full.Output, StringComparison.Ordinal);
        Assert.Contains("App/Tables.cs:", full.Output, StringComparison.Ordinal);
        Assert.Contains("App/Dtos.cs:", full.Output, StringComparison.Ordinal);
    }

    // A file that opens with 18 using lines of namespaces the fixture has, then a class; the lines differ only by the name, so they clone themselves shifted by one.
    private static string Wide(string body)
    {
        string usings = string.Concat(Enumerable.Range(1, 18).Select(static i => string.Create(CultureInfo.InvariantCulture, $"using App.Area{i};\n")));
        return "using System.Collections.Generic;\n" + usings + "\nnamespace App\n{\n" + body + "}\n";
    }

    private static string[] Areas()
        => [.. Enumerable.Range(1, 18).Select(static i => string.Create(CultureInfo.InvariantCulture, $"Area{i}"))];

    // The Anchor type uses a BCL type, so the manifest rule from App is not dead (SYA1102).
    private static (string Name, string Content)[] AreaFiles()
    {
        return
        [
            .. Areas().Select(static area => ($"App/{area}.cs", $"namespace App.{area}\n{{\n    public class Marker\n    {{\n    }}\n}}\n")),
            ("App/Anchor.cs", "namespace App\n{\n    public class Anchor\n    {\n        private readonly System.Text.StringBuilder _text = new System.Text.StringBuilder();\n    }\n}\n"),
        ];
    }

    [Fact]
    public async Task Affected_ABlockOfUsingDirectivesInANewFileIsNotAFindingAsync()
    {
        using TempDirectory directory = new();
        using TempDirectory outside = new();
        string solution = await BaseAsync(directory, AreaFiles());
        await ChangeAsync(directory, ("App/Wide.cs", Wide("    public class Wide\n    {\n    }\n")));
        string sarif = outside.Combine("check.sarif");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "main", solution, "-o", sarif);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Empty(await Sya1201Async(sarif));
    }

    [Fact]
    public async Task Affected_ABlockOfUsingDirectivesBeforeACopiedMethodIsStillAFindingOnTheMethodAsync()
    {
        using TempDirectory directory = new();
        using TempDirectory outside = new();
        (string Name, string Content)[] files = [.. AreaFiles(), ("App/Orders.cs", Orders())];
        string solution = await BaseAsync(directory, files);
        string body = "    public class Pricing\n    {\n        private int _marker;\n\n" + RenamedMethod + "\n    }\n";
        await ChangeAsync(directory, ("App/Wide.cs", Wide(body)));
        string sarif = outside.Combine("check.sarif");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "main", solution, "-o", sarif);

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifResult finding = Assert.Single(await Sya1201Async(sarif));
        Assert.Equal("App/Wide.cs", finding.ArtifactPath);
        Assert.Equal(CheckFixtures.LineOf(directory.Combine("App", "Wide.cs"), "public decimal Sum("), finding.Line);
        Assert.StartsWith("duplicate of App/Orders.cs:", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Affected_ATableRowThatCallsAMethodIsAFindingAsync()
    {
        using TempDirectory directory = new();
        using TempDirectory outside = new();
        string solution = await BaseAsync(directory, ("App/Tables.cs", Tables()));
        string logicRow = Row("N", "Make(\"N\")");
        await ChangeAsync(directory, ("App/Tables.cs", Tables(logicRow, logicRow, "\n        private static string Make(string id) { return id; }\n")));
        string sarif = outside.Combine("check.sarif");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "main", solution, "-o", sarif);

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifResult finding = Assert.Single(await Sya1201Async(sarif));
        Assert.Equal("App/Tables.cs", finding.ArtifactPath);
    }

    [Fact]
    public async Task Affected_ANearCopyIsListedAsATypeThreeAdvisoryRowAndNeverAsAGapFindingAsync()
    {
        using TempDirectory directory = new();
        using TempDirectory outside = new();
        string solution = await BaseAsync(directory, ("App/Orders.cs", Orders()));
        string near = OriginalMethod.Replace("count++;\n", "count++;\n                subtotal += 0.01m;\n", StringComparison.Ordinal);
        await ChangeAsync(directory, ("App/Near.cs", Copy("Near", near)));
        string sarif = outside.Combine("check.sarif");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "main", solution, "-o", sarif);

        int heading = run.Output.IndexOf(AdvisoryHeading, StringComparison.Ordinal);
        Assert.True(heading >= 0, run.Describe());
        string section = run.Output[heading..];
        Assert.DoesNotContain("No Type 3 clones in changed lines.", section, StringComparison.Ordinal);
        Assert.Matches(@"\| (gap|similar) \|", section);
        Assert.All(await Sya1201Async(sarif), static finding => Assert.Matches(@"\(\d+ tokens, Type [12]\)", finding.Message));
    }

    [Fact]
    public async Task Affected_TwoRunsOfTheSameRepositoryWriteIdenticalSarifAsync()
    {
        using TempDirectory directory = new();
        using TempDirectory outside = new();
        (string solution, string _) = await TypeTwoChangeAsync(directory, outside);
        string first = outside.Combine("first.sarif");
        string second = outside.Combine("second.sarif");

        CommandRun one = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "main", solution, "-o", first);
        CommandRun two = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "main", solution, "-o", second);

        Assert.True(one.ExitCode is 1, one.Describe());
        Assert.True(two.ExitCode is 1, two.Describe());
        Assert.Equal(await File.ReadAllBytesAsync(first, Token), await File.ReadAllBytesAsync(second, Token));
    }

    [Fact]
    public async Task Check_DoesNotWriteIntoTheRepositoryAsync()
    {
        using TempDirectory directory = new();
        using TempDirectory outside = new();
        (string solution, string sarif) = await TypeTwoChangeAsync(directory, outside);

        // The first run restores the project, which creates the ignored obj directory; the runs after it must leave the status as it is.
        CommandRun warmUp = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "main", solution, "-o", sarif);
        Assert.True(warmUp.ExitCode is 1, warmUp.Describe());
        string before = (await GitAsync(directory.Path, "status", "--porcelain", "--ignored")).Output;

        CommandRun affected = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "main", solution, "-o", sarif);
        CommandRun full = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution, "-o", outside.Combine("full.sarif"));

        Assert.True(affected.ExitCode is 1, affected.Describe());
        Assert.True(full.ExitCode is 0, full.Describe());
        Assert.Contains(DuplicatesHeading, full.Output, StringComparison.Ordinal);
        Assert.Equal(before, (await GitAsync(directory.Path, "status", "--porcelain", "--ignored")).Output);
    }

    [Fact]
    public async Task Check_AJscpdThatIsNotThePinnedOneEndsWithExitCodeTwoAndTheRecoveryHintAsync()
    {
        using TempDirectory directory = new();
        using TempDirectory cache = new();
        string solution = FixtureSolutions.LayeredWithManifest(directory);
        JscpdPlatform platform = Assert.IsType<JscpdPlatform>(JscpdPolicy.ResolvePlatform());
        string executable = cache.WriteFile(Path.Combine("sy11a-arch", "jscpd", JscpdPolicy.Version, platform.Executable), "not jscpd\n");
        string sarif = directory.Combine("artifacts", "sy11a-arch", "check.sarif");
        Dictionary<string, string> environment = new(StringComparer.Ordinal) { ["XDG_CACHE_HOME"] = cache.Path };

        CommandRun run = await CommandRunner.RunAsync("dotnet", [ArchTool.ToolPath, "check", "--full", solution], directory.Path, environment, Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-JSCPD", run.Output, StringComparison.Ordinal);
        Assert.Contains(platform.ExecutableSha256, run.Output, StringComparison.Ordinal);
        string removeCommand = OperatingSystem.IsWindows() ? $"del \"{executable}\"" : $"rm '{executable}'";
        Assert.Contains(removeCommand, run.Output, StringComparison.Ordinal);
        SarifReport report = await SarifReport.ReadAsync(sarif, Token);
        Assert.Empty(report.Results);
        Assert.Equal(["SY-JSCPD"], report.ProblemIds);
        Assert.Equal("not jscpd\n", await File.ReadAllTextAsync(executable, Token));
    }
}
