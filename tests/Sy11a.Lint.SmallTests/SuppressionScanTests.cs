using Sy11a.Gate.Verdicts;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// R-083 syntax scan, <see cref="VerdictCompilations.ScanSuppressions"/>: which suppression sites a compiled file has
/// and which rule each one names. Whether a site touches a changed line and whether its rule is gated are decided
/// later, see <see cref="ProfileSuppressionScanTests"/>.
/// </summary>
public sealed class SuppressionScanTests : IDisposable
{
    private const string FailsClosed = "";
    private const string Usings = "using System.Diagnostics.CodeAnalysis;\n";

    private readonly CscWorkspace _workspace = new();

    public static TheoryData<string, string> CheckIdForms()
    {
        TheoryData<string, string> data = [];
        data.Add("[SuppressMessage(\"Reliability\", \"CA2000\")]", "CA2000");
        data.Add("[SuppressMessage(\"Reliability\", \"CA2000:Dispose objects\")]", "CA2000");
        data.Add("[SuppressMessage(\"Reliability\", \" CA1822 :Mark members as static\")]", "CA1822");
        data.Add("[SuppressMessage(checkId: \"CA2000\", category: \"X\")]", "CA2000");
        data.Add("[SuppressMessage(category: \"X\", checkId: \"CA1822\")]", "CA1822");
        data.Add("[SuppressMessage(\"X\", checkId: \"CA1031\")]", "CA1031");
        data.Add("[SuppressMessage(category: \"CA1822\", checkId: \"CA2000\")]", "CA2000");
        data.Add("[SuppressMessage(\"X\", \"CA2000\", Justification = \"CA1822\")]", "CA2000");
        data.Add("[SuppressMessage(\"X\", \"CA\" + \"1861\")]", "CA1861");
        data.Add("[SuppressMessageAttribute(\"X\", \"CA2000\")]", "CA2000");
        data.Add("[System.Diagnostics.CodeAnalysis.SuppressMessage(\"X\", \"CA2000\")]", "CA2000");
        data.Add("[global::System.Diagnostics.CodeAnalysis.SuppressMessage(\"X\", \"CA2000\")]", "CA2000");
        data.Add("[UnconditionalSuppressMessage(\"Trimming\", \"CA1822:Mark\", Justification = \"j\")]", "CA1822");
        data.Add("[UnconditionalSuppressMessageAttribute(\"Trimming\", \"CA1031\", Justification = \"j\")]", "CA1031");
        data.Add("[SuppressMessage(\"X\", Dynamic)]", FailsClosed);
        data.Add("[SuppressMessage(\"X\", Dynamic + \"2000\")]", FailsClosed);
        data.Add("[SuppressMessage(\"X\", null)]", FailsClosed);
        data.Add("[SuppressMessage(\"X\")]", FailsClosed);
        data.Add("[SuppressMessage(category: \"X\")]", FailsClosed);
        data.Add("[SuppressMessage]", FailsClosed);
        data.Add("[SuppressMessage()]", FailsClosed);
        return data;
    }

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [MemberData(nameof(CheckIdForms))]
    public async Task ScanSuppressions_ReadsTheCheckIdOfAnAttributeOrFailsClosedAsync(string attribute, string expectedRule)
    {
        _workspace.Write("App/C.cs", Usings + "namespace App;\n\ninternal sealed class C\n{\n    private static readonly string Dynamic = \"CA2000\";\n\n    " + attribute + "\n    internal void M() { }\n}\n");
        VerdictCompilations compilations = await _workspace.BuildAsync(_workspace.Invocation("App", "net10.0", ["App/C.cs"]));

        SuppressionSite site = Assert.Single(compilations.ScanSuppressions(["App/C.cs"]));

        Assert.Equal((expectedRule.Length is 0 ? null : expectedRule, 8, "attribute"), (site.RuleId, site.StartLine, site.Kind));
    }

    [Fact]
    public async Task ScanSuppressions_ConstantsAndNameofInTheCheckId_AreReadAsTheirValueAsync()
    {
        _workspace.Write(
            "App/C.cs",
            Usings + """
            namespace App;

            internal static class Ids { public const string Dispose = "CA2000:Dispose"; }

            internal static class CA1822 { }

            internal sealed class C
            {
                private const string Local = "CA1031";

                [SuppressMessage("X", Ids.Dispose)]
                internal void A() { }

                [SuppressMessage("X", Local)]
                internal void B() { }

                [SuppressMessage("X", nameof(CA1822))]
                internal void D() { }
            }
            """);
        VerdictCompilations compilations = await _workspace.BuildAsync(_workspace.Invocation("App", "net10.0", ["App/C.cs"]));

        IReadOnlyList<SuppressionSite> sites = compilations.ScanSuppressions(["App/C.cs"]);

        Assert.Equal([("CA2000", 12), ("CA1031", 15), ("CA1822", 18)], sites.Select(s => (s.RuleId, s.StartLine)));
    }

    [Fact]
    public async Task ScanSuppressions_AMultiLineAttribute_SpansAllItsLinesAsync()
    {
        _workspace.Write(
            "App/C.cs",
            Usings + """
            namespace App;

            internal sealed class C
            {
                [SuppressMessage(
                    "Reliability",
                    "CA2000:Dispose objects")]
                internal void M() { }
            }
            """);
        VerdictCompilations compilations = await _workspace.BuildAsync(_workspace.Invocation("App", "net10.0", ["App/C.cs"]));

        SuppressionSite site = Assert.Single(compilations.ScanSuppressions(["App/C.cs"]));

        Assert.Equal(("CA2000", 6, 8), (site.RuleId, site.StartLine, site.EndLine));
    }

    [Fact]
    public async Task ScanSuppressions_TwoAttributesInOneListOnOneLine_AreTwoSitesAsync()
    {
        _workspace.Write("App/C.cs", Usings + "namespace App;\n\ninternal sealed class C\n{\n    [SuppressMessage(\"a\", \"CA2000\"), SuppressMessage(\"b\", \"CA1822\")]\n    internal void M() { }\n}\n");
        VerdictCompilations compilations = await _workspace.BuildAsync(_workspace.Invocation("App", "net10.0", ["App/C.cs"]));

        IReadOnlyList<SuppressionSite> sites = compilations.ScanSuppressions(["App/C.cs"]);

        Assert.Equal(["CA2000", "CA1822"], sites.Select(s => s.RuleId), StringComparer.Ordinal);
        Assert.All(sites, s => Assert.Equal(6, s.StartLine));
    }

    [Fact]
    public async Task ScanSuppressions_AnAliasOfTheAttributeInTheFileOrAGlobalAliasInAnotherFile_IsFoundAsync()
    {
        _workspace.Write("App/Globals.cs", "global using GSM = System.Diagnostics.CodeAnalysis.SuppressMessageAttribute;\nglobal using GUSM = System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessageAttribute;\n");
        _workspace.Write("App/Local.cs", "using SM = System.Diagnostics.CodeAnalysis.SuppressMessageAttribute;\n\nnamespace App;\n\ninternal sealed class Local\n{\n    [SM(\"Design\", \"CA2000\")]\n    internal void M() { }\n}\n");
        _workspace.Write("App/Other.cs", "namespace App;\n\ninternal sealed class Other\n{\n    [GSM(\"Design\", \"CA1822\")]\n    [GUSM(\"Design\", \"CA1031\", Justification = \"j\")]\n    internal void M() { }\n}\n");
        VerdictCompilations compilations = await _workspace.BuildAsync(_workspace.Invocation("App", "net10.0", ["App/Globals.cs", "App/Local.cs", "App/Other.cs"]));

        IReadOnlyList<SuppressionSite> sites = compilations.ScanSuppressions(["App/Local.cs", "App/Other.cs"]);

        Assert.Equal([("App/Local.cs", "CA2000", 7), ("App/Other.cs", "CA1822", 5), ("App/Other.cs", "CA1031", 6)], sites.Select(s => (s.Path, s.RuleId, s.StartLine)));
    }

    [Fact]
    public async Task ScanSuppressions_AnAssemblyLevelAttributeInGlobalSuppressions_IsFoundAsync()
    {
        _workspace.Write("App/GlobalSuppressions.cs", Usings + "\n[assembly: SuppressMessage(\"Design\", \"CA1031:Do not catch general exception types\", Scope = \"member\", Target = \"~M:App.C.M\")]\n");
        _workspace.Write("App/C.cs", "namespace App;\n\ninternal sealed class C\n{\n    internal void M() { }\n}\n");
        VerdictCompilations compilations = await _workspace.BuildAsync(_workspace.Invocation("App", "net10.0", ["App/GlobalSuppressions.cs", "App/C.cs"]));

        SuppressionSite site = Assert.Single(compilations.ScanSuppressions(["App/GlobalSuppressions.cs", "App/C.cs"]));

        Assert.Equal(("App/GlobalSuppressions.cs", "CA1031", 3, "attribute"), (site.Path, site.RuleId, site.StartLine, site.Kind));
    }

    [Fact]
    public async Task ScanSuppressions_AQualifiedNameThatDoesNotBind_StillCountsAsync()
    {
        _workspace.Write("App/C.cs", "namespace App;\n\ninternal sealed class C\n{\n    [Missing.Ns.SuppressMessage(\"X\", \"CA2000\")]\n    internal void A() { }\n\n    [Missing.Ns.UnconditionalSuppressMessageAttribute(\"X\", \"CA1822\", Justification = \"j\")]\n    internal void B() { }\n}\n");
        VerdictCompilations compilations = await _workspace.BuildAsync(_workspace.Invocation("App", "net10.0", ["App/C.cs"]));

        IReadOnlyList<SuppressionSite> sites = compilations.ScanSuppressions(["App/C.cs"]);

        Assert.Equal([("CA2000", 5), ("CA1822", 8)], sites.Select(s => (s.RuleId, s.StartLine)));
    }

    [Fact]
    public async Task ScanSuppressions_TheFrameworkNameWithNoReferencesAtAll_StillCountsAsync()
    {
        _workspace.Write("App/C.cs", "namespace App;\n\ninternal sealed class C\n{\n    [System.Diagnostics.CodeAnalysis.SuppressMessage(\"X\", \"CA2000\")]\n    internal void A() { }\n}\n");
        VerdictCompilations compilations = await _workspace.BuildAsync(_workspace.Invocation("App", "net10.0", ["App/C.cs"], withReferences: false));

        SuppressionSite site = Assert.Single(compilations.ScanSuppressions(["App/C.cs"]));

        Assert.Equal(("attribute", 5), (site.Kind, site.StartLine));
    }

    [Fact]
    public async Task ScanSuppressions_OtherAttributes_AreNotSitesAsync()
    {
        _workspace.Write("App/C.cs", Usings + "using System;\n\nnamespace App;\n\ninternal sealed class MyAttribute : Attribute\n{\n    public MyAttribute(string a, string b) { }\n}\n\ninternal sealed class C\n{\n    [Obsolete(\"CA2000\")]\n    [My(\"X\", \"CA2000\")]\n    [CLSCompliant(false)]\n    internal void M() { }\n}\n");
        VerdictCompilations compilations = await _workspace.BuildAsync(_workspace.Invocation("App", "net10.0", ["App/C.cs"]));

        Assert.Empty(compilations.ScanSuppressions(["App/C.cs"]));
    }

    [Fact]
    public async Task ScanSuppressions_PragmaDisable_IsOneSitePerIdAndRestoreBareDisableAndNullableAreNotAsync()
    {
        _workspace.Write(
            "App/C.cs",
            "#pragma warning disable CA2000, CA1822\nnamespace App;\n\n#pragma warning restore CA2000\n#pragma warning disable\n#nullable disable\n#pragma warning restore\ninternal sealed class C { }");
        VerdictCompilations compilations = await _workspace.BuildAsync(_workspace.Invocation("App", "net10.0", ["App/C.cs"]));

        IReadOnlyList<SuppressionSite> sites = compilations.ScanSuppressions(["App/C.cs"]);

        Assert.Equal([("CA2000", 1, "pragma"), ("CA1822", 1, "pragma")], sites.Select(s => (s.RuleId, s.StartLine, s.Kind)));
    }

    [Theory]
    [InlineData("168", "CS0168")]
    [InlineData("CS0168", "CS0168")]
    [InlineData("\"CA2000\"", null)]
    public async Task ScanSuppressions_APragmaIdThatIsNumericOrNotAnIdentifier_IsReadLikeTheCompilerOrFailsClosedAsync(string id, string? expectedRule)
    {
        _workspace.Write("App/C.cs", $"namespace App;\n\n#pragma warning disable {id}\ninternal sealed class C {{ }}\n");
        VerdictCompilations compilations = await _workspace.BuildAsync(_workspace.Invocation("App", "net10.0", ["App/C.cs"]));

        SuppressionSite site = Assert.Single(compilations.ScanSuppressions(["App/C.cs"]));

        Assert.Equal((expectedRule, 3, "pragma"), (site.RuleId, site.StartLine, site.Kind));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ScanSuppressions_AnAttributeOnlyInsideAnIfOfOneTargetFramework_IsFoundOnceWhicheverFrameworkComesFirstAsync(bool conditionalFirst)
    {
        _workspace.Write("App/C.cs", "namespace App;\n#if NET8_0\n[System.Diagnostics.CodeAnalysis.SuppressMessage(\"X\", \"CA2000\")]\n#endif\n#pragma warning disable CA1822\ninternal sealed class C { }\n");
        CscInvocation conditional = _workspace.Invocation("App", "net8.0", ["App/C.cs"], ["NET8_0"]);
        CscInvocation plain = _workspace.Invocation("App", "net10.0", ["App/C.cs"]);
        VerdictCompilations compilations = await _workspace.BuildAsync(conditionalFirst ? [conditional, plain] : [plain, conditional]);

        IReadOnlyList<SuppressionSite> sites = compilations.ScanSuppressions(["App/C.cs"]);
        (IReadOnlyList<string> projects, IReadOnlyList<string> targetFrameworks) = compilations.ProjectsOf("App/C.cs");

        Assert.Equal([("CA2000", 3, "attribute"), ("CA1822", 5, "pragma")], sites.OrderBy(s => s.StartLine).Select(s => (s.RuleId, s.StartLine, s.Kind)));
        Assert.Equal(["App"], projects);
        Assert.Equal(["net10.0", "net8.0"], targetFrameworks);
    }

    [Fact]
    public async Task ScanSuppressions_TheSameFileInTwoProjects_IsOneSiteAsync()
    {
        _workspace.Write("Shared/C.cs", "namespace App;\n\n#pragma warning disable CA2000\ninternal sealed class C { }\n");
        VerdictCompilations compilations = await _workspace.BuildAsync(
            _workspace.Invocation("A", "net10.0", ["Shared/C.cs"]),
            _workspace.Invocation("B", "net10.0", ["Shared/C.cs"]));

        _ = Assert.Single(compilations.ScanSuppressions(["Shared/C.cs"]));
        Assert.Equal(["A", "B"], compilations.ProjectsOf("Shared/C.cs").Projects);
    }

    [Fact]
    public async Task ScanSuppressions_APathNoCompilationIncludes_OrNoPaths_GivesNothingAsync()
    {
        _workspace.Write("App/C.cs", "namespace App;\n\n#pragma warning disable CA2000\ninternal sealed class C { }\n");
        _workspace.Write("App/Unbuilt.cs", "#pragma warning disable CA2000\n");
        VerdictCompilations compilations = await _workspace.BuildAsync(_workspace.Invocation("App", "net10.0", ["App/C.cs"]));

        Assert.Empty(compilations.ScanSuppressions(["App/Unbuilt.cs", "App/Missing.cs", string.Empty]));
        Assert.Empty(compilations.ScanSuppressions([]));
        Assert.Empty(compilations.ProjectsOf("App/Unbuilt.cs").Projects);
    }
}
