namespace Sy11a.Arch.Tests;

/// <summary>
/// SYA1004 (#1233) through the tool, on small on-disk solutions of test projects: a test project that names a repository path without declaring it in
/// <c>Sy11aTestRepositoryReads</c> (or the <c>Sy11aTestRepositoryReadPatterns</c> property) is a finding at the read. Every row fails on the base commit, where
/// the rule does not exist: the report holds no SYA1004 result at all.
/// </summary>
public sealed class RepositoryReadChecksTests
{
    private const string Rule = "SYA1004";

    // The repository's test support hands out the repository root by these names; the scan recognises them by name, so the fixtures declare them to compile.
    private const string RootSource = """
        namespace Fix
        {
            internal static class RepositoryRoot
            {
                public static string Find() => string.Empty;
            }

            internal static class Support
            {
                public static string FindRepositoryRoot() => string.Empty;
            }
        }

        """;

    // Every read is on its own line with its own literal, so a row finds its line by that literal.
    private const string ReadsSource = """
        using System.IO;

        namespace Fix
        {
            public static class Reads
            {
                public static void Run(string temp, string name, string folder)
                {
                    string literal = Path.Combine(RepositoryRoot.Find(), "catalog", "rules.json");
                    string root = RepositoryRoot.Find();
                    string alias = Path.Combine(root, "docs", "guide.md");
                    string finder = Path.Combine(Support.FindRepositoryRoot(), "tools", "run.sh");
                    string dynamicLast = Path.Combine(RepositoryRoot.Find(), "catalog", name);
                    string hole = Path.Combine(RepositoryRoot.Find(), "schemas", $"{name}.json");
                    string fixtureRoot = Path.Combine(temp, "fixture.json");
                    string output = Path.Combine(RepositoryRoot.Find(), "src", "App", "bin", "out.dll");
                    string directory = Path.Combine(RepositoryRoot.Find(), "catalog", "patterns");
                    string dynamicFirst = Path.Combine(RepositoryRoot.Find(), folder, "first.json");
                }
            }
        }

        """;

    private const string LinkedSource = """
        using System.IO;

        namespace Fix
        {
            public static class Linked
            {
                public static string PathOfGlobalJson() => Path.Combine(RepositoryRoot.Find(), "global.json");
            }
        }

        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string SarifOf(TempDirectory directory) => directory.Combine("artifacts", "sy11a-arch", "check.sarif");

    private static string TestProject(string items)
    {
        return "<Project Sdk=\"Microsoft.NET.Sdk\">\n"
            + "  <PropertyGroup>\n"
            + "    <TargetFramework>net10.0</TargetFramework>\n"
            + "    <Nullable>enable</Nullable>\n"
            + "    <ImplicitUsings>disable</ImplicitUsings>\n"
            + "    <IsTestProject>true</IsTestProject>\n"
            + "  </PropertyGroup>\n"
            + "  <ItemGroup>\n"
            + "    <CompilerVisibleProperty Include=\"IsTestProject\" />\n"
            + "    <Compile Include=\"../Shared/Root.cs\" Link=\"Root.cs\" />\n"
            + "  </ItemGroup>\n"
            + items
            + "</Project>\n";
    }

    private static string DeclaredReads(params string[] includes)
        => "  <ItemGroup>\n" + string.Concat(includes.Select(include => "    <Sy11aTestRepositoryReads Include=\"" + include + "\" />\n")) + "  </ItemGroup>\n";

    private static string LinkedItems(string declarations)
        => "  <ItemGroup>\n    <Compile Include=\"../Shared/Linked.cs\" Link=\"Linked.cs\" />\n  </ItemGroup>\n" + declarations;

    private static string Pattern(string pattern)
        => "  <PropertyGroup>\n    <Sy11aTestRepositoryReadPatterns>$(MSBuildThisFileDirectory)" + pattern + "</Sy11aTestRepositoryReadPatterns>\n  </PropertyGroup>\n";

    internal static string SourceReading(string expression)
    {
        return "using System.IO;\n\nnamespace Fix\n{\n    public static class Reads\n    {\n        public static string Run(string name)\n        {\n"
            + "            return " + expression + ";\n        }\n    }\n}\n";
    }

    internal static string Fixture(TempDirectory directory, params (string Name, string Items, string Source)[] projects)
    {
        _ = directory.WriteFile("architecture.yaml", CheckFixtures.AppUsesCore);
        _ = directory.WriteFile("Shared/Root.cs", RootSource);
        _ = directory.WriteFile("Shared/Linked.cs", LinkedSource);
        foreach ((string name, string items, string source) in projects)
        {
            _ = directory.WriteFile($"{name}/{name}.csproj", TestProject(items));
            _ = directory.WriteFile($"{name}/Reads.cs", source);
        }

        return directory.WriteFile(
            "Fixture.slnx",
            "<Solution>\n" + string.Concat(projects.Select(project => $"  <Project Path=\"{project.Name}/{project.Name}.csproj\" />\n")) + "</Solution>\n");
    }

    private static async Task<SarifReport> CheckFullAsync(TempDirectory directory, string solution)
    {
        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution);

        Assert.True(run.ExitCode is 0 or 1, run.Describe());
        return await SarifReport.ReadAsync(SarifOf(directory), Token);
    }

    private static SarifResult ResultFor(SarifReport report, string project, string fragment)
        => Assert.Single(report.Of(Rule), result => result.Message.Contains($"'{project}'", StringComparison.Ordinal) && result.Message.Contains(fragment, StringComparison.Ordinal));

    // The undeclared reads: the literal path, the repository root held in a local, the finder called through its type, a dynamic last segment and an
    // interpolated one are findings at the line of the read; the fixture root, a build output, a directory and a dynamic first segment are not.
    [Fact]
    public async Task Check_AnUndeclaredReadOfARepositoryPathIsASya1004AtTheReadAsync()
    {
        using TempDirectory directory = new();
        string solution = Fixture(
            directory,
            ("Undeclared.Tests", string.Empty, ReadsSource));
        string reads = directory.Combine("Undeclared.Tests", "Reads.cs");

        SarifReport report = await CheckFullAsync(directory, solution);

        Assert.Equal(5, report.Of(Rule).Count());
        SarifResult literal = ResultFor(report, "Undeclared.Tests", "'catalog/rules.json'");
        Assert.Equal("Undeclared.Tests/Reads.cs", literal.ArtifactPath, StringComparer.Ordinal);
        Assert.Equal(CheckFixtures.LineOf(reads, "\"rules.json\""), literal.Line);
        Assert.Contains("without declaring it", literal.Message, StringComparison.Ordinal);
        Assert.Equal(CheckFixtures.LineOf(reads, "\"guide.md\""), ResultFor(report, "Undeclared.Tests", "'docs/guide.md'").Line);
        Assert.Equal(CheckFixtures.LineOf(reads, "\"run.sh\""), ResultFor(report, "Undeclared.Tests", "'tools/run.sh'").Line);
        Assert.Equal(CheckFixtures.LineOf(reads, "\"catalog\", name"), ResultFor(report, "Undeclared.Tests", "'catalog/*'").Line);
        Assert.Equal(CheckFixtures.LineOf(reads, "$\"{name}.json\""), ResultFor(report, "Undeclared.Tests", "'schemas/*.json'").Line);
    }

    // The finding names its file repository-relative, like the other rules' findings (SYA1001 `App/App.csproj`, SYA1003): a path of the machine the
    // check ran on would make the report differ from one run to the next. The production finding carries the source tree's own path today
    // (RepositoryReadChecks.NewFinding), so this row is red until the writer relativises it.
    [Fact]
    public async Task Check_TheFindingNamesTheRepositoryRelativePathAsync()
    {
        using TempDirectory directory = new();
        string solution = Fixture(directory, ("Undeclared.Tests", string.Empty, SourceReading("Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")")));

        SarifReport report = await CheckFullAsync(directory, solution);

        Assert.Equal("Undeclared.Tests/Reads.cs", Assert.Single(report.Of(Rule)).ArtifactPath);
    }

    // A project that is no test project is not checked: its read is no test's read.
    [Fact]
    public async Task Check_ANonTestProjectIsNotCheckedAsync()
    {
        using TempDirectory directory = new();
        string solution = Fixture(directory);
        _ = directory.WriteFile("Lib/Lib.csproj", TestProject(string.Empty).Replace("<IsTestProject>true</IsTestProject>", "<IsTestProject>false</IsTestProject>", StringComparison.Ordinal));
        _ = directory.WriteFile("Lib/Reads.cs", ReadsSource);
        _ = directory.WriteFile("Fixture.slnx", "<Solution>\n  <Project Path=\"Lib/Lib.csproj\" />\n</Solution>\n");

        SarifReport report = await CheckFullAsync(directory, solution);

        Assert.Empty(report.Of(Rule));
    }

    // The declarations that satisfy a read: the file itself, a wildcard declaration, a glob in an item that matches files, a glob in the pattern property
    // that matches no file (the file the change deleted), and a declared file under a directory the read names.
    [Fact]
    public async Task Check_DeclaredReadsAreNotFindingsAsync()
    {
        using TempDirectory directory = new();
        _ = directory.WriteFile("catalog/one.json", "{}");
        _ = directory.WriteFile("src/A/Cli/CliRoot.cs", "// root");
        string solution = Fixture(
            directory,
            (
                "Declared.Tests",
                DeclaredReads("../catalog/rules.json", "../docs/guide.md", "../tools/run.sh", "../catalog/*") + Pattern("../schemas/*.json"),
                ReadsSource),
            (
                "Glob.Tests",
                DeclaredReads("../src/*/Cli/CliRoot.cs"),
                SourceReading("Path.Combine(RepositoryRoot.Find(), \"src\", name, \"Cli\", \"CliRoot.cs\")")),
            (
                "Pattern.Tests",
                Pattern("../src/*/Cli/CliRoot.cs"),
                SourceReading("Path.Combine(RepositoryRoot.Find(), \"src\", name, \"Cli\", \"CliRoot.cs\")")),
            (
                "Directory.Tests",
                DeclaredReads("../src/Some.Tool/Some.Tool.csproj"),
                SourceReading("Path.Combine(RepositoryRoot.Find(), \"src\", \"Some.Tool\")")));

        SarifReport report = await CheckFullAsync(directory, solution);

        Assert.Empty(report.Of(Rule));
    }

    // The prefix leniency of a declared file (a read of a directory is declared by a file under it) does not reach a read whose last segment is
    // a wildcard: `src/*` is no declaration of `src/Gate/Settings/x.txt`.
    [Fact]
    public async Task Check_AWildcardReadIsNotDeclaredByADeeperForeignFileAsync()
    {
        using TempDirectory directory = new();
        string solution = Fixture(
            directory,
            (
                "Prefix.Tests",
                DeclaredReads("../src/Gate/Settings/x.txt"),
                SourceReading("Path.Combine(RepositoryRoot.Find(), \"src\", name)")));

        SarifReport report = await CheckFullAsync(directory, solution);

        SarifResult finding = Assert.Single(report.Of(Rule));
        Assert.Contains("'src/*'", finding.Message, StringComparison.Ordinal);
    }

    // The shared source linked into two test projects is scanned once per project: a declaration in one clears that project only.
    [Fact]
    public async Task Check_ALinkedSourceIsCheckedPerLinkingProjectAsync()
    {
        using TempDirectory directory = new();
        string solution = Fixture(
            directory,
            ("LinkedA.Tests", LinkedItems(string.Empty), SourceReading("string.Empty")),
            ("LinkedB.Tests", LinkedItems(string.Empty), SourceReading("string.Empty")));

        SarifReport both = await CheckFullAsync(directory, solution);

        Assert.Equal(2, both.Of(Rule).Count());
        SarifResult first = ResultFor(both, "LinkedA.Tests", "'global.json'");
        SarifResult second = ResultFor(both, "LinkedB.Tests", "'global.json'");
        Assert.Equal("Shared/Linked.cs", first.ArtifactPath, StringComparer.Ordinal);
        Assert.Equal("Shared/Linked.cs", second.ArtifactPath, StringComparer.Ordinal);

        _ = directory.WriteFile("LinkedA.Tests/LinkedA.Tests.csproj", TestProject(LinkedItems(DeclaredReads("../global.json"))));

        SarifReport declaredInOne = await CheckFullAsync(directory, solution);

        SarifResult remaining = Assert.Single(declaredInOne.Of(Rule));
        Assert.Contains("'LinkedB.Tests'", remaining.Message, StringComparison.Ordinal);
    }

    // `check --affected` looks at the changed test projects: the unchanged one with the same undeclared read is not reported.
    [Fact]
    public async Task Check_AffectedLooksOnlyAtTheChangedTestProjectsAsync()
    {
        using TempDirectory directory = new();
        _ = directory.WriteFile(".gitignore", "bin/\nobj/\nartifacts/\n");
        string solution = Fixture(
            directory,
            ("Changed.Tests", string.Empty, SourceReading("Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")")),
            ("Unchanged.Tests", string.Empty, SourceReading("Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")")));
        await ReportFixtures.GitAsync(directory, Token, "init", "-q");
        await ReportFixtures.CommitAllAsync(directory, "fixture", Token);
        await File.AppendAllTextAsync(directory.Combine("Changed.Tests", "Reads.cs"), "// changed\n", Token);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "HEAD", solution);

        Assert.True(run.ExitCode is 0 or 1, run.Describe());
        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        SarifResult finding = Assert.Single(report.Of(Rule));
        Assert.Contains("'Changed.Tests'", finding.Message, StringComparison.Ordinal);
    }
}
