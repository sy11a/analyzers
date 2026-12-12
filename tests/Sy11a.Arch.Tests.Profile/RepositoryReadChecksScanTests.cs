using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Arch.Cli;
using Sy11a.Arch.Cli.Load.Child;
using Sy11a.Gate;

namespace Sy11a.Arch.Tests;

/// <summary>
/// SYA1004 (#1233) in this process: <c>RepositoryReadChecks.Run</c> on real test project files in a temporary repository, with the real
/// <c>ProjectReferenceReader</c> (MSBuild evaluation of a plain project file) and parsed sources. The rows of <c>RepositoryReadChecksTests</c> run the
/// tool as a child process, which no coverage reaches; these rows execute every shape of the scan (<c>IsPathCombine</c>, <c>ReportRead</c>, the root
/// aliases, the declaration matching, the project filters) and assert the finding or its absence. Every row fails on the base commit, where
/// <c>RepositoryReadChecks</c> and <c>ProjectReferenceReader.ReadItems</c> do not exist (the project does not compile there).
/// The rows evaluate project files in this process, and the evaluation enters the process-wide build-host environment (#1369,
/// <c>BuildHostEnvironment</c>: the whole environment is replaced for its duration): the class runs in the non-parallel environment collection.
/// </summary>
[Collection(EnvironmentCollection.Name)]
public sealed class RepositoryReadChecksScanTests : IAsyncLifetime
{
    private const string Reads = "Reads.Tests";

    private readonly TempDirectory _temp = new();

    // MSBuild is registered in this process by the first in-process load child (InProcessMsBuild) before any row runs.
    public async ValueTask InitializeAsync() => await InProcessMsBuild.RegisterAsync();

    public ValueTask DisposeAsync()
    {
        _temp.Dispose();
        return ValueTask.CompletedTask;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Source(string members, string expression)
    {
        return "using System.IO;\n\nnamespace Fix;\n\npublic static class Reads\n{\n"
            + members
            + "    public static void Run(string name, string folder, string temp)\n    {\n"
            + "        string result = " + expression + ";\n    }\n}\n";
    }

    private static string Project(string items) => "<Project>\n" + items + "</Project>\n";

    private static string Declares(params string[] includes)
        => "  <ItemGroup>\n" + string.Concat(includes.Select(include => "    <Sy11aTestRepositoryReads Include=\"" + include + "\" />\n")) + "  </ItemGroup>\n";

    private static string Pattern(string pattern)
        => "  <PropertyGroup>\n    <Sy11aTestRepositoryReadPatterns>$(MSBuildThisFileDirectory)" + pattern + "</Sy11aTestRepositoryReadPatterns>\n  </PropertyGroup>\n";

    [MethodImpl(MethodImplOptions.NoInlining)]
    private List<Finding> Check(HashSet<string>? allowed, params (string Name, string Items, string Source, bool IsTest)[] projects)
    {
        Assert.True(InProcessMsBuild.Registered);
        List<ProjectData> data = [];
        foreach ((string name, string items, string source, bool isTest) in projects)
        {
            string projectFile = _temp.WriteFile($"{name}/{name}.csproj", Project(items));
            string sourceFile = _temp.WriteFile($"{name}/Reads.cs", source);
            SyntaxTree tree = CSharpSyntaxTree.ParseText(File.ReadAllText(sourceFile), path: sourceFile, cancellationToken: Token);
            CSharpCompilation compilation = CSharpCompilation.Create(name, [tree]);
            data.Add(new ProjectData(new LoadedProject(name, projectFile, name, isTest, ProjectId.CreateNewId(name), compilation)));
        }

        return RunOn(allowed, data);
    }

    private List<Finding> CheckOne(string members, string expression, string items = "")
        => Check(allowed: null, (Reads, items, Source(members, expression), true));

    // The read shapes the rule reports as an undeclared repository read: the pattern names the file, one segment per argument, `*` where the rule cannot
    // name a segment.
    [Theory]
    [InlineData("", "Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")", "catalog/rules.json")]
    [InlineData("", "System.IO.Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")", "catalog/rules.json")]
    [InlineData("", "Path.Combine(Sy11a.Lint.Tests.RepositoryRoot.Find(), \"catalog\", \"rules.json\")", "catalog/rules.json")]
    [InlineData("", "Path.Combine(Support.FindRepositoryRoot(), \"tools\", \"run.sh\")", "tools/run.sh")]
    [InlineData("", "Path.Combine(Fixture.RepositoryRoot, \"docs\", \"guide.md\")", "docs/guide.md")]
    [InlineData("", "Path.Combine(RepositoryRoot.Find(), \"a/b\", \"c.txt\")", "a/b/c.txt")]
    [InlineData("", "Path.Combine(RepositoryRoot.Find(), \"catalog\", name)", "catalog/*")]
    [InlineData("", "Path.Combine(RepositoryRoot.Find(), \"catalog\", 5)", "catalog/*")]
    [InlineData("", "Path.Combine(RepositoryRoot.Find(), \"schemas\", $\"{name}.json\")", "schemas/*.json")]
    [InlineData("", "Path.Combine(RepositoryRoot.Find(), \"schemas\", $\"prefix-{name}-suffix.json\")", "schemas/prefix-*-suffix.json")]
    [InlineData("", "Path.Combine(RepositoryRoot.Find(), \"schemas\", $\"fixed.json\")", "schemas/fixed.json")]
    [InlineData("    private static readonly string Root = RepositoryRoot.Find();\n", "Path.Combine(Root, \"docs\", \"guide.md\")", "docs/guide.md")]
    [InlineData("    private static string Root { get; } = RepositoryRoot.Find();\n", "Path.Combine(Root, \"docs\", \"guide.md\")", "docs/guide.md")]
    [InlineData("    private static string Root => RepositoryRoot.Find();\n", "Path.Combine(Root, \"docs\", \"guide.md\")", "docs/guide.md")]
    [InlineData("    private static string First => RepositoryRoot.Find();\n    private static string Second => First;\n", "Path.Combine(Second, \"docs\", \"guide.md\")", "docs/guide.md")]
    [InlineData("    private static string Second => First;\n    private static string First => RepositoryRoot.Find();\n", "Path.Combine(Second, \"docs\", \"guide.md\")", "docs/guide.md")]
    public void AnUndeclaredRead_IsASya1004AtTheReadWithItsPattern(string members, string expression, string pattern)
    {
        List<Finding> findings = CheckOne(members, expression);

        Finding finding = Assert.Single(findings);
        Assert.Equal("SYA1004", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal($"{Reads}/Reads.cs", finding.Path);
        Assert.Equal([Reads], finding.Projects);
        Assert.Contains($"'{pattern}'", finding.Message, StringComparison.Ordinal);
        Assert.Contains($"test project '{Reads}'", finding.Message, StringComparison.Ordinal);
        Assert.Contains("Sy11aTestRepositoryReads", finding.Message, StringComparison.Ordinal);
        Assert.Equal(finding.StartLine, finding.EndLine);
        Assert.Equal(finding.StartColumn, finding.EndColumn);
        Assert.True(finding.StartLine > 0);
    }

    // The finding sits at the read: the line and the column of the `Path.Combine` invocation.
    [Fact]
    public void TheFinding_SitsAtTheLineAndColumnOfTheRead()
    {
        string source = Source(string.Empty, "Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")");
        string[] lines = source.Split('\n');
        int line = Array.FindIndex(lines, text => text.Contains("rules.json", StringComparison.Ordinal)) + 1;
        int column = lines[line - 1].IndexOf("Path.Combine", StringComparison.Ordinal) + 1;

        Finding finding = Assert.Single(Check(allowed: null, (Reads, string.Empty, source, true)));

        Assert.Equal(line, finding.StartLine);
        Assert.Equal(column, finding.StartColumn);
    }

    // The shapes that are no repository read of a file: no finding.
    [Theory]
    [InlineData("", "Path.Combine(temp, \"fixture.json\")")]
    [InlineData("", "Path.Combine(RepositoryRoot.Find())")]
    [InlineData("", "Path.Combine(RepositoryRoot.Find(), string.Empty)")]
    [InlineData("", "Path.Combine(RepositoryRoot.Find(), \"\")")]
    [InlineData("", "Path.Combine(RepositoryRoot.Find(), folder, \"first.json\")")]
    [InlineData("", "Path.Combine(RepositoryRoot.Find(), \"catalog\", \"patterns\")")]
    [InlineData("", "Path.Combine(RepositoryRoot.Find(), \"src\", \"App\", \"bin\", \"out.dll\")")]
    [InlineData("", "Path.Combine(RepositoryRoot.Find(), \"src\", \"App\", \"obj\", \"project.assets.json\")")]
    [InlineData("", "Path.Combine(RepositoryRoot.Find(), \".git\", \"config.txt\")")]
    [InlineData("", "Path.Combine(RepositoryRoot.Find(name), \"catalog\", \"rules.json\")")]
    [InlineData("", "Path.Combine(Other.Find(), \"catalog\", \"rules.json\")")]
    [InlineData("", "Path.Combine(Support.Locate(), \"catalog\", \"rules.json\")")]
    [InlineData("", "Path.Combine(Find(), \"catalog\", \"rules.json\")")]
    [InlineData("", "Path.Combine(name, \"catalog\", \"rules.json\")")]
    [InlineData("    private static string Root = \"fixed\";\n", "Path.Combine(Root, \"catalog\", \"rules.json\")")]
    [InlineData("    private static string Root;\n", "Path.Combine(Root, \"catalog\", \"rules.json\")")]
    [InlineData("    private static string Root { get; set; }\n", "Path.Combine(Root, \"catalog\", \"rules.json\")")]
    [InlineData("", "Path.GetFullPath(\"catalog/rules.json\")")]
    [InlineData("", "Other.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")")]
    [InlineData("", "System.Other.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")")]
    [InlineData("", "Make().Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")")]
    [InlineData("", "Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")")]
    [InlineData("", "(name)(RepositoryRoot.Find(), \"catalog\", \"rules.json\")")]
    public void ANonRead_IsNoFinding(string members, string expression)
        => Assert.Empty(CheckOne(members, expression));

    // A read the project declares is no finding: the file itself, a wildcard declaration, a declared file under the directory the read names, a
    // pattern property, and a declaration of the same shape as a wildcard-last read.
    [Theory]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")", "../catalog/rules.json", "")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"catalog\", name)", "../catalog/*", "")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"src\", name, \"Cli\", \"CliRoot.cs\")", "../src/*/Cli/CliRoot.cs", "")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"src\", \"Tool.Net\")", "../src/Tool.Net/Tool.Net.csproj", "")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"docs\", \"guide.md\")", "../docs/guide.md;../docs/other.md", "")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"schemas\", $\"{name}.json\")", "", "../schemas/*.json")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"docs\", \"guide.md\")", "", "../docs/guide.md")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"docs\", \"guide.md\")", "../elsewhere.txt", "../docs/guide.md;../x/*.txt")]
    public void ADeclaredRead_IsNoFinding(string expression, string include, string pattern)
    {
        // MSBuild expands a glob of an item against the disk: the files the globs of the rows match.
        _ = _temp.WriteFile("catalog/one.json", "{}");
        _ = _temp.WriteFile("src/A/Cli/CliRoot.cs", "// root");
        string items = (include.Length is 0 ? string.Empty : Declares(include.Split(';')))
            + (pattern.Length is 0 ? string.Empty : Pattern(pattern));

        Assert.Empty(CheckOne(string.Empty, expression, items));
    }

    // A declaration that does not name the read leaves the finding: another file, a deeper file under a wildcard-last read, a wildcard declaration of
    // another segment count, a declaration that is a wildcard of another directory, and declarations outside the repository.
    [Theory]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")", "../catalog/other.json", "")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")", "../catalog/sub/rules.json", "")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")", "../catalog/sub/*", "")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"src\", name)", "../src/Gate/Settings/x.txt", "")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"src\", name)", "../src/Gate/*", "")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")", "../../outside/rules.json", "")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")", "", "../../outside/*.json")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")", "", "../catalog/other/*.json")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")", "", ";;")]
    public void AnUndeclaredRead_IsStillAFindingBesideOtherDeclarations(string expression, string include, string pattern)
    {
        string items = (include.Length is 0 ? string.Empty : Declares(include.Split(';')))
            + (pattern.Length is 0 ? string.Empty : Pattern(pattern));

        _ = Assert.Single(CheckOne(string.Empty, expression, items));
    }

    // Every read of the file is judged on its own: two reads, one declared and one not.
    [Fact]
    public void TwoReadsOfOneFile_AreJudgedSeparately()
    {
        const string source = "using System.IO;\n\nnamespace Fix;\n\npublic static class Reads\n{\n    public static void Run()\n    {\n"
            + "        string declared = Path.Combine(RepositoryRoot.Find(), \"docs\", \"guide.md\");\n"
            + "        string missing = Path.Combine(RepositoryRoot.Find(), \"docs\", \"missing.md\");\n"
            + "    }\n}\n";

        Finding finding = Assert.Single(Check(allowed: null, (Reads, Declares("../docs/guide.md"), source, true)));

        Assert.Contains("'docs/missing.md'", finding.Message, StringComparison.Ordinal);
        Assert.Equal(10, finding.StartLine);
    }

    // A project that is no test project is not checked.
    [Fact]
    public void ANonTestProject_IsNotChecked()
    {
        string source = Source(string.Empty, "Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")");

        Assert.Empty(Check(allowed: null, ("Lib", string.Empty, source, false)));
    }

    // The affected run looks at the allowed projects only (a null set is the whole solution).
    [Fact]
    public void TheAllowedSet_NarrowsTheProjectsChecked()
    {
        string source = Source(string.Empty, "Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")");
        (string Name, string Items, string Source, bool IsTest) first = ("First.Tests", string.Empty, source, true);
        (string Name, string Items, string Source, bool IsTest) second = ("Second.Tests", string.Empty, source, true);

        List<Finding> everything = Check(allowed: null, first, second);
        List<Finding> onlyFirst = Check(new HashSet<string>([ProcessHelpers.NormalizeFullPath(_temp.Combine("First.Tests", "First.Tests.csproj"))], StringComparer.Ordinal), first, second);
        List<Finding> none = Check([with(StringComparer.Ordinal)], first, second);

        Assert.Equal(2, everything.Count);
        Finding only = Assert.Single(onlyFirst);
        Assert.Equal(["First.Tests"], only.Projects);
        Assert.Empty(none);
    }

    // A source outside the repository (or with no path) is not scanned: its reads are no test of this repository's.
    [Fact]
    public void ASourceOutsideTheRepository_IsNotScanned()
    {
        Assert.True(InProcessMsBuild.Registered);
        using TempDirectory elsewhere = new();
        string outside = elsewhere.WriteFile("Reads.cs", Source(string.Empty, "Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")"));
        string projectFile = _temp.WriteFile("Out.Tests/Out.Tests.csproj", Project(string.Empty));
        SyntaxTree outsideTree = CSharpSyntaxTree.ParseText(File.ReadAllText(outside), path: outside, cancellationToken: Token);
        SyntaxTree unnamedTree = CSharpSyntaxTree.ParseText(Source(string.Empty, "Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")"), cancellationToken: Token);
        CSharpCompilation compilation = CSharpCompilation.Create("Out.Tests", [outsideTree, unnamedTree]);
        ProjectData data = new(new LoadedProject("Out.Tests", projectFile, "Out.Tests", IsTestProject: true, ProjectId.CreateNewId("Out.Tests"), compilation));

        List<Finding> findings = RunOn(allowed: null, [data]);

        Assert.Empty(findings);
    }

    // What the checkout holds decides file or directory (#1245): a dotless file on disk is a file; not on disk, a well-known dotless file name is a
    // file too.
    [Theory]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \".githooks\", \"pre-commit\")", ".githooks/pre-commit")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"LICENSE\")", "LICENSE")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"src\", \"Dockerfile\")", "src/Dockerfile")]
    public void ADotlessFile_OnDiskOrByWellKnownName_IsAFinding(string expression, string pattern)
    {
        _ = _temp.WriteFile(".githooks/pre-commit", "#!/bin/sh\n");

        Finding finding = Assert.Single(CheckOne(string.Empty, expression));

        Assert.Contains($"'{pattern}'", finding.Message, StringComparison.Ordinal);
    }

    // A dotless file the checkout holds is declared like any file: the declaration of it clears the read.
    [Fact]
    public void ADotlessFileOnDisk_TheProjectDeclares_IsNoFinding()
    {
        _ = _temp.WriteFile(".githooks/pre-commit", "#!/bin/sh\n");

        Assert.Empty(CheckOne(string.Empty, "Path.Combine(RepositoryRoot.Find(), \".githooks\", \"pre-commit\")", Declares("../.githooks/pre-commit")));
    }

    // A directory is no read of a file: a dotted directory the checkout holds, a dotless name the checkout does not hold, and a path the source spells
    // with a trailing separator, even with a dotted last segment.
    [Theory]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"src\", \"A.B\")")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"catalog\", \"patterns\")")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"docs/\")")]
    [InlineData("Path.Combine(RepositoryRoot.Find(), \"guide.md/\")")]
    [InlineData("$\"{RepositoryRoot.Find()}/docs/\"")]
    public void ADirectory_OnDiskOrBySpelling_IsNoFinding(string expression)
    {
        _ = _temp.WriteFile("src/A.B/A.B.csproj", "<Project />\n");

        Assert.Empty(CheckOne(string.Empty, expression));
    }

    private static string SupportProperty(string value) => "  <PropertyGroup>\n    <Sy11aTestSupport>" + value + "</Sy11aTestSupport>\n  </PropertyGroup>\n";

    private static string References(params string[] names)
        => "  <ItemGroup>\n" + string.Concat(names.Select(name => $"    <ProjectReference Include=\"../{name}/{name}.csproj\" />\n")) + "  </ItemGroup>\n";

    private static string NoRead => Source(string.Empty, "Path.Combine(temp, \"fixture.json\")");

    private static string GlobalJsonRead => Source(string.Empty, "Path.Combine(RepositoryRoot.Find(), \"global.json\")");

    // A read in a test-support library the test project references, directly or through another support library, is the test project's read: the
    // finding sits at the support library's source and names the test project.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReadOfAReferencedSupportLibrary_IsAFindingAtTheSupportSourceNamingTheTestProject(bool throughAnotherSupport)
    {
        (string Name, string Items, string Source, bool IsTest)[] projects = throughAnotherSupport
            ?
            [
                (Reads, References("Outer.Support"), NoRead, true),
                ("Outer.Support", SupportProperty("true") + References("Inner.Support"), NoRead, false),
                ("Inner.Support", SupportProperty("true"), GlobalJsonRead, false),
            ]
            :
            [
                (Reads, References("Inner.Support"), NoRead, true),
                ("Inner.Support", SupportProperty("true"), GlobalJsonRead, false),
            ];

        Finding finding = Assert.Single(Check(allowed: null, projects));

        Assert.Equal("SYA1004", finding.RuleId);
        Assert.Equal("Inner.Support/Reads.cs", finding.Path);
        Assert.Equal([Reads], finding.Projects);
        Assert.Contains($"test project '{Reads}'", finding.Message, StringComparison.Ordinal);
        Assert.Contains("'global.json'", finding.Message, StringComparison.Ordinal);
    }

    // Every test project that references the support library is told, each at the support library's source.
    [Fact]
    public void AReadOfASupportLibrary_TwoTestProjectsReference_IsAFindingForEach()
    {
        List<Finding> findings = Check(
            allowed: null,
            ("First.Tests", References("Inner.Support"), NoRead, true),
            ("Second.Tests", References("Inner.Support"), NoRead, true),
            ("Inner.Support", SupportProperty("true"), GlobalJsonRead, false));

        Assert.Equal(2, findings.Count);
        Assert.All(findings, finding => Assert.Equal("Inner.Support/Reads.cs", finding.Path));
        string[] projects = [.. findings.SelectMany(finding => finding.Projects).Order(StringComparer.Ordinal)];
        Assert.Equal(["First.Tests", "Second.Tests"], projects);
    }

    // No finding: the test project declares the support library's read, the referenced library is no support library (no property, or `false`), and
    // the support library is reached only through a library that is no support library.
    [Theory]
    [InlineData("declared")]
    [InlineData("no-property")]
    [InlineData("false")]
    [InlineData("through-non-support")]
    public void AReadOfAReferencedLibrary_DeclaredOrNoSupport_IsNoFinding(string shape)
    {
        (string Name, string Items, string Source, bool IsTest)[] projects = shape switch
        {
            "declared" =>
            [
                (Reads, References("Inner.Support") + Declares("../global.json"), NoRead, true),
                ("Inner.Support", SupportProperty("true"), GlobalJsonRead, false),
            ],
            "no-property" =>
            [
                (Reads, References("Inner.Support"), NoRead, true),
                ("Inner.Support", string.Empty, GlobalJsonRead, false),
            ],
            "false" =>
            [
                (Reads, References("Inner.Support"), NoRead, true),
                ("Inner.Support", SupportProperty("false"), GlobalJsonRead, false),
            ],
            _ =>
            [
                (Reads, References("Middle.Lib"), NoRead, true),
                ("Middle.Lib", References("Inner.Support"), NoRead, false),
                ("Inner.Support", SupportProperty("true"), GlobalJsonRead, false),
            ],
        };

        Assert.Empty(Check(allowed: null, projects));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private List<Finding> RunOn(HashSet<string>? allowed, IReadOnlyList<ProjectData> data)
    {
        using ProjectReferenceReader reader = new();
        RulePassContext context = new(
            loaded: null!,
            manifest: null!,
            manifestPath: _temp.Combine("architecture.yaml"),
            repositoryRoot: _temp.Path,
            graph: null!,
            projects: data,
            sourceNamespaces: [],
            cycleEdges: [],
            engine: null!,
            referenceReader: reader);
        List<Finding> findings = [];

        RepositoryReadChecks.Run(context, allowed, findings, Token);

        return findings;
    }
}
