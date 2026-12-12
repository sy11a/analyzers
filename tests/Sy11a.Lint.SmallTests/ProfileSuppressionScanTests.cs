using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Verdicts;
using Sy11a.Lint.Cli.Profile;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// R-083 in-process: <see cref="ProfileSuppressionScan.Run"/> over hand-built change sets turns a suppression site on a
/// changed line that names a gated rule into SY-SUPPRESS at the site's own line.
/// </summary>
public sealed class ProfileSuppressionScanTests : IDisposable
{
    private const string Sha = "0123456789abcdef0123456789abcdef01234567";
    private const string Usings = "using System.Diagnostics.CodeAnalysis;\n";

    // Line 5 is a pragma; line 6 is a method; line 7 restores.
    private const string PragmaSource = """
        namespace App;

        internal sealed class C
        {
        #pragma warning disable CA2000
            internal void M() { }
        #pragma warning restore CA2000
        }
        """;

    // The attribute spans lines 6 to 8; the method is on line 9.
    private const string MultiLineAttributeSource = """
        using System.Diagnostics.CodeAnalysis;
        namespace App;

        internal sealed class C
        {
            [SuppressMessage(
                "Reliability",
                "CA2000:Dispose objects")]
            internal void M() { }
        }
        """;

    private static readonly string[] _gatedIds = ["CA2000", "CA1822", "CA1031", "CA1861"];
    private static readonly string[] _ungatedIds = ["CA1062", "CS8618", "CS0168", "NOTARULE0001"];

    private readonly CscWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task APragmaOnAChangedLineNamingAGatedRule_FailsAtThePragmaLineAsync()
    {
        VerdictCompilations compilations = await _workspace.BuildAsync(WrittenProject(("App/C.cs", PragmaSource)));

        Finding finding = Assert.Single(Run(compilations, Change(("App/C.cs", Lines((5, 5))))));

        Assert.Equal(("SY-SUPPRESS", "error", "App/C.cs", 5, 5), (finding.RuleId, finding.Level, finding.Path, finding.StartLine, finding.EndLine));
        Assert.Contains("CA2000", finding.Message, StringComparison.Ordinal);
        Assert.Equal(["App"], finding.Projects);
        Assert.Equal(["net10.0"], finding.TargetFrameworks);
    }

    [Fact]
    public async Task APragmaOnUnchangedLines_StaysAnOldSuppressionAndGivesNoFindingAsync()
    {
        VerdictCompilations compilations = await _workspace.BuildAsync(WrittenProject(("App/C.cs", PragmaSource)));

        Assert.Empty(Run(compilations, Change(("App/C.cs", Lines((6, 6))))));
        Assert.Empty(Run(compilations, Change(("App/C.cs", Lines((1, 4), (8, 8))))));
    }

    [Fact]
    public async Task APragmaRestoreOnAChangedLine_GivesNoFindingAsync()
    {
        VerdictCompilations compilations = await _workspace.BuildAsync(WrittenProject(("App/C.cs", PragmaSource)));

        Assert.Empty(Run(compilations, Change(("App/C.cs", Lines((7, 7))))));
    }

    [Fact]
    public async Task ANewFile_CountsEverySiteInItAsync()
    {
        VerdictCompilations compilations = await _workspace.BuildAsync(WrittenProject(("App/C.cs", PragmaSource)));

        Finding finding = Assert.Single(Run(compilations, Change(("App/C.cs", new ChangedFileLines(WholeFile: true, [])))));

        Assert.Equal(5, finding.StartLine);
    }

    [Fact]
    public async Task APragmaWithSeveralIds_FailsOncePerGatedIdAsync()
    {
        VerdictCompilations compilations = await _workspace.BuildAsync(WrittenProject(("App/C.cs", "namespace App;\n\n#pragma warning disable CA1062, CA2000, CA1822\ninternal sealed class C { }\n")));

        IReadOnlyList<Finding> findings = Run(compilations, Change(("App/C.cs", Lines((3, 3)))));

        Assert.Equal(2, findings.Count);
        Assert.Contains("CA2000", findings[0].Message, StringComparison.Ordinal);
        Assert.Contains("CA1822", findings[1].Message, StringComparison.Ordinal);
        Assert.All(findings, f => Assert.Equal(3, f.StartLine));
    }

    [Theory]
    [InlineData("#pragma warning disable CA1062")]
    [InlineData("#pragma warning disable CS8618")]
    [InlineData("#pragma warning disable 168")]
    [InlineData("#pragma warning disable NOTARULE0001")]
    [InlineData("#pragma warning disable")]
    [InlineData("#pragma warning restore CA2000")]
    [InlineData("#nullable disable")]
    public async Task AnUngatedIdARestoreABareDisableOrNullable_GivesNoFindingAsync(string directive)
    {
        VerdictCompilations compilations = await _workspace.BuildAsync(WrittenProject(("App/C.cs", "namespace App;\n\n" + directive + "\ninternal sealed class C { }\n")));

        Assert.Empty(Run(compilations, Change(("App/C.cs", Lines((3, 3))))));
    }

    [Fact]
    public void TheIdsTheUngatedCasesRelyOn_AreNotGatedByThePlainPolicy()
    {
        Assert.All(_ungatedIds, id => Assert.False(EmbeddedRuleCatalog.Value.IsGated(id), id));
        Assert.All(_gatedIds, id => Assert.True(EmbeddedRuleCatalog.Value.IsGated(id), id));
    }

    [Theory]
    [InlineData("ca2000")]
    [InlineData("Ca2000")]
    public async Task AGatedIdInAnyCase_FailsAsTheUpperCaseIdAsync(string id)
    {
        VerdictCompilations compilations = await _workspace.BuildAsync(WrittenProject(
            ("App/C.cs", $"namespace App;\n\n#pragma warning disable {id}\ninternal sealed class C {{ }}\n"),
            ("App/D.cs", Usings + $"namespace App;\n\ninternal sealed class D\n{{\n    [SuppressMessage(\"X\", \"{id}:text\")]\n    internal void M() => throw null;\n}}\n")));

        IReadOnlyList<Finding> findings = Run(compilations, Change(("App/C.cs", Lines((3, 3))), ("App/D.cs", Lines((6, 6)))));

        Assert.Equal([("App/C.cs", 3), ("App/D.cs", 6)], findings.Select(f => (f.Path, f.StartLine)));
        Assert.All(findings, f => Assert.Contains("CA2000", f.Message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ide0005_GEN", "IDE0005_gen")]
    [InlineData("IDE0005_gen", "IDE0005_gen")]
    [InlineData("rcs1002fadeout", "RCS1002FadeOut")]
    [InlineData("RCS1002FADEOUT", "RCS1002FadeOut")]
    public async Task AGatedCatalogIdWithMixedCaseWrittenInAnotherCase_FailsAndTheMessageShowsTheCatalogSpellingAsync(string written, string spelling)
    {
        Assert.True(EmbeddedRuleCatalog.Value.IsGated(spelling), spelling);
        VerdictCompilations compilations = await _workspace.BuildAsync(WrittenProject(
            ("App/C.cs", $"namespace App;\n\n#pragma warning disable {written}\ninternal sealed class C {{ }}\n"),
            ("App/D.cs", Usings + $"namespace App;\n\ninternal sealed class D\n{{\n    [SuppressMessage(\"x\", \"{written}\")]\n    internal void M() {{ }}\n}}\n")));

        IReadOnlyList<Finding> findings = Run(compilations, Change(("App/C.cs", Lines((3, 3))), ("App/D.cs", Lines((6, 6)))));

        Assert.Equal([("App/C.cs", 3), ("App/D.cs", 6)], findings.Select(f => (f.Path, f.StartLine)));
        Assert.All(findings, f => Assert.Contains(spelling, f.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AMultiLineAttributeWhoseSecondLineIsTheChangedOne_FailsAtTheAttributeStartAsync()
    {
        VerdictCompilations compilations = await _workspace.BuildAsync(WrittenProject(("App/C.cs", MultiLineAttributeSource)));

        Finding finding = Assert.Single(Run(compilations, Change(("App/C.cs", Lines((7, 7))))));

        Assert.Equal((6, 8), (finding.StartLine, finding.EndLine));
        Assert.Contains("CA2000", finding.Message, StringComparison.Ordinal);
        _ = Assert.Single(Run(compilations, Change(("App/C.cs", Lines((8, 8))))));
        Assert.Empty(Run(compilations, Change(("App/C.cs", Lines((9, 9))))));
        Assert.Empty(Run(compilations, Change(("App/C.cs", Lines((1, 5))))));
    }

    [Fact]
    public async Task AliasedUnconditionalAndAssemblyLevelAttributes_FailAtTheirOwnLinesAsync()
    {
        VerdictCompilations compilations = await _workspace.BuildAsync(WrittenProject(
            ("App/Globals.cs", "global using GSM = System.Diagnostics.CodeAnalysis.SuppressMessageAttribute;\n"),
            ("App/Local.cs", "using SM = System.Diagnostics.CodeAnalysis.SuppressMessageAttribute;\n\nnamespace App;\n\ninternal sealed class Local\n{\n    [SM(\"Design\", \"CA2000\")]\n    internal void M() { }\n}\n"),
            ("App/Other.cs", Usings + "namespace App;\n\ninternal sealed class Other\n{\n    [GSM(\"Design\", \"CA1822\")]\n    [UnconditionalSuppressMessage(\"Trimming\", \"CA1031\", Justification = \"j\")]\n    internal void M() { }\n}\n"),
            ("App/GlobalSuppressions.cs", Usings + "\n[assembly: SuppressMessage(\"Design\", \"CA1861:Prefer static readonly\", Scope = \"member\", Target = \"~M:App.Other.M\")]\n")));
        WorkingTreeChange change = Change(
            ("App/Local.cs", Lines((7, 7))),
            ("App/Other.cs", Lines((6, 7))),
            ("App/GlobalSuppressions.cs", Lines((3, 3))));

        IReadOnlyList<Finding> findings = Run(compilations, change);

        Assert.Equal([("App/Local.cs", 7, "CA2000"), ("App/Other.cs", 6, "CA1822"), ("App/Other.cs", 7, "CA1031"), ("App/GlobalSuppressions.cs", 3, "CA1861")],
            findings.Select(f => (f.Path, f.StartLine, GatedIdIn(f.Message))));
    }

    [Theory]
    [InlineData("[SuppressMessage(\"X\", Dynamic)]")]
    [InlineData("[SuppressMessage(\"X\", Dynamic + \":text\")]")]
    [InlineData("[SuppressMessage(\"X\")]")]
    [InlineData("[SuppressMessage]")]
    public async Task ACheckIdThatCannotBeRead_FailsClosedAtTheAttributeAsync(string attribute)
    {
        VerdictCompilations compilations = await _workspace.BuildAsync(WrittenProject(("App/C.cs", Usings + "namespace App;\n\ninternal sealed class C\n{\n    private static readonly string Dynamic = \"CA2000\";\n\n    " + attribute + "\n    internal void M() { }\n}\n")));

        Finding finding = Assert.Single(Run(compilations, Change(("App/C.cs", Lines((8, 8))))));

        Assert.Equal(("SY-SUPPRESS", 8), (finding.RuleId, finding.StartLine));
        Assert.Contains("fails closed", finding.Message, StringComparison.Ordinal);
        Assert.Empty(Run(compilations, Change(("App/C.cs", Lines((9, 9))))));
    }

    [Fact]
    public async Task APragmaIdThatIsNotAnIdentifierOrNumber_FailsClosedAsync()
    {
        VerdictCompilations compilations = await _workspace.BuildAsync(WrittenProject(("App/C.cs", "namespace App;\n\n#pragma warning disable \"CA2000\"\ninternal sealed class C { }\n")));

        Finding finding = Assert.Single(Run(compilations, Change(("App/C.cs", Lines((3, 3))))));

        Assert.Equal("#pragma warning disable with an unrecognised ID on a changed line (fails closed)", finding.Message);
    }

    [Fact]
    public async Task AnAttributeInsideAnIfOfOneTargetFramework_FailsWithBothFrameworksListedAsync()
    {
        _workspace.Write("App/C.cs", "namespace App;\n#if NET8_0\n[System.Diagnostics.CodeAnalysis.SuppressMessage(\"X\", \"CA2000\")]\n#endif\ninternal sealed class C { }\n");
        VerdictCompilations compilations = await _workspace.BuildAsync(
            _workspace.Invocation("App", "net10.0", ["App/C.cs"]),
            _workspace.Invocation("App", "net8.0", ["App/C.cs"], ["NET8_0"]));

        Finding finding = Assert.Single(Run(compilations, Change(("App/C.cs", Lines((3, 3))))));

        Assert.Equal(3, finding.StartLine);
        Assert.Equal(["App"], finding.Projects);
        Assert.Equal(["net10.0", "net8.0"], finding.TargetFrameworks);
    }

    [Fact]
    public async Task NoChangedCSharpFileOrAChangedFileOutsideEveryCompilation_GivesNothingAsync()
    {
        _workspace.Write("App/Unbuilt.cs", "#pragma warning disable CA2000\n");
        VerdictCompilations compilations = await _workspace.BuildAsync(WrittenProject(("App/C.cs", PragmaSource)));
        ChangedFileLines whole = new(WholeFile: true, []);

        Assert.Empty(Run(compilations, Change(("App/App.csproj", whole))));
        Assert.Empty(Run(compilations, Change(("App/Unbuilt.cs", whole))));
        Assert.Empty(Run(compilations, Change()));
    }

    private static string GatedIdIn(string message)
        => _gatedIds.Single(id => message.Contains(id, StringComparison.Ordinal));

    private static IReadOnlyList<Finding> Run(VerdictCompilations compilations, WorkingTreeChange change)
        => ProfileSuppressionScan.Run(compilations, change, EmbeddedRuleCatalog.Value);

    private static ChangedFileLines Lines(params (int Start, int End)[] ranges)
        => new(WholeFile: false, [.. ranges.Select(r => new ChangedLineRange(r.Start, r.End))]);

    private static WorkingTreeChange Change(params (string Path, ChangedFileLines Lines)[] files)
        => new("main", Sha, new ChangedLines(files.ToDictionary(f => f.Path, f => f.Lines, StringComparer.Ordinal), NoRepositoryRoot.Value));

    // Writes the files under the temporary root and answers the invocation of one project, one target framework, over them.
    private CscInvocation WrittenProject(params (string Path, string Content)[] files)
    {
        foreach ((string path, string content) in files)
        {
            _workspace.Write(path, content);
        }

        return _workspace.Invocation("App", "net10.0", [.. files.Select(f => f.Path)]);
    }
}
