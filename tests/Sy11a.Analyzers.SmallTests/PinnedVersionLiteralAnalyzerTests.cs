using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.TestGate;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// SYT0010 (#1119) runs in process on a real compilation with the analyzed solution's Directory.Packages.props handed over as an
/// additional file, the way the package's target does: the decision table, case by case. The pins are Foo.Pkg 3.0.291 and
/// Bar.Pkg 1.2.3.
/// </summary>
public sealed class PinnedVersionLiteralAnalyzerTests
{
    private const string Id = "SYT0010";

    private const string PackagesProps =
        "<Project><ItemGroup>"
        + "<PackageVersion Include=\"Foo.Pkg\" Version=\"3.0.291\" />"
        + "<PackageVersion Include=\"Bar.Pkg\" Version=\"1.2.3\" />"
        + "</ItemGroup></Project>";

    private const string Usings = "using System; using System.Collections.Generic; ";

    // (a) adjacent and equal to that package's pin: a finding.
    [Fact]
    public async Task AdjacentAndEqualToThePin_IsAFindingAsync()
    {
        string[] ids = await AnalyzeAsync(
            "class T { static void Use(string a, string b) { } static void M() { Use(\"Foo.Pkg\", \"3.0.291\"); } }",
            PackagesProps);

        Assert.Equal([Id], ids);
    }

    // (a') the N4 row: the same shape with the pin in a named const is still a finding. Widening the const exemption to
    // case (a) turns this row red.
    [Fact]
    public async Task ConstHoldingThePinOfAPackageTheFileNames_IsStillAFindingAsync()
    {
        string[] ids = await AnalyzeAsync(
            "class T { const string Version = \"3.0.291\"; const string Package = \"Foo.Pkg\"; }",
            PackagesProps);

        Assert.Equal([Id], ids);
    }

    // (b) adjacent and different, bare: a finding.
    [Fact]
    public async Task AdjacentAndDifferentBare_IsAFindingAsync()
    {
        string[] ids = await AnalyzeAsync(
            "class T { static void Use(string a, string b) { } static void M() { Use(\"Foo.Pkg\", \"9.9.9\"); } }",
            PackagesProps);

        Assert.Equal([Id], ids);
    }

    // (b') the same different version in a named const: no finding.
    [Fact]
    public async Task AdjacentAndDifferentInANamedConst_IsSilentAsync()
    {
        string[] ids = await AnalyzeAsync(
            "class T { const string Version = \"9.9.9\"; const string Package = \"Foo.Pkg\"; }",
            PackagesProps);

        Assert.Empty(ids);
    }

    // (c) not adjacent and equal to any pin, bare: a finding.
    [Fact]
    public async Task NotAdjacentAndEqualToAnyPin_IsAFindingAsync()
    {
        string[] ids = await AnalyzeAsync(
            "class T { static string M() { string version = \"1.2.3\"; return version; } }",
            PackagesProps);

        Assert.Equal([Id], ids);
    }

    // (c') the same value in a named const, and the file names no pinned package: no finding.
    [Fact]
    public async Task NotAdjacentAndEqualToAnyPinInANamedConst_IsSilentAsync()
    {
        string[] ids = await AnalyzeAsync(
            "class T { const string Version = \"1.2.3\"; }",
            PackagesProps);

        Assert.Empty(ids);
    }

    // (d) a version-shaped literal beside a package the repository does not pin, and one that equals no pin: silent.
    [Fact]
    public async Task VersionOfAPackageTheRepositoryDoesNotPin_IsSilentAsync()
    {
        string[] ids = await AnalyzeAsync(
            "class T { static void Use(string a, string b) { } static void M() { Use(\"Other.Pkg\", \"4.5.6\"); string v = \"9.9.9\"; } }",
            PackagesProps);

        Assert.Empty(ids);
    }

    // (d) a version inside a longer literal is out of the rule's reach, unless it is the pinned id and its pin (D-15, below).
    [Fact]
    public async Task VersionInsideALongerLiteral_IsSilentAsync()
    {
        string[] ids = await AnalyzeAsync(
            "class T { static string M() { return \"Meziantou.Analyzer/3.0.291\"; } static string N() { return \"Other.Pkg/3.0.291\"; } }",
            PackagesProps);

        Assert.Empty(ids);
    }

    // The scope is the nearest one: a second pair in the same collection does not borrow the first pair's package.
    [Fact]
    public async Task TwoPairsInOneTable_AnotherPairsVersionIsSilentAsync()
    {
        string[] ids = await AnalyzeAsync(
            "class T { static object M() { return new[] { (\"Foo.Pkg\", \"2.9.9\"), (\"Other.Pkg\", \"4.5.6\") }; } }",
            PackagesProps);

        Assert.Equal([Id], ids);
    }

    [Fact]
    public async Task LambdaBodyNamingAPackageInOneCall_IsSilentForAnotherCallAsync()
    {
        string[] ids = await AnalyzeAsync(
            "class T { static void Use(string a) { } static void Check(string a) { } static void Run(Action a) { } static void M() { Run(() => { Use(\"Foo.Pkg\"); Check(\"4.5.6\"); }); } }",
            PackagesProps);

        Assert.Empty(ids);
    }

    [Theory]
    [InlineData("2")]
    [InlineData("0")]
    [InlineData("2026-11-06")]
    public async Task BareNumberOrDateBesideAPackage_IsSilentAsync(string literal)
    {
        string[] ids = await AnalyzeAsync(
            "class T { static void Use(string a, string b) { } static void M() { Use(\"Foo.Pkg\", \"" + literal + "\"); } }",
            PackagesProps);

        Assert.Empty(ids);
    }

    [Fact]
    public async Task TwoPartLiteralEqualToAPinOfNoNeighbour_IsSilentAsync()
    {
        string[] ids = await AnalyzeAsync(
            "class T { static string M() { return \"1.2\"; } }",
            "<Project><ItemGroup><PackageVersion Include=\"Foo.Pkg\" Version=\"1.2\" /></ItemGroup></Project>");

        Assert.Empty(ids);
    }

    private const string UseSource = "class T { static void Use(string a, string b) { } static void M() { Use(\"Foo.Pkg\", \"";

    private static string Props(string element) => "<Project><ItemGroup>" + element + "</ItemGroup></Project>";

    // The shapes of the scopes: an interpolated string, an attribute argument list, a concatenation, the dll name.
    [Theory]
    [InlineData("class T { static string M(int n) { return $\"Foo.Pkg {n} 3.0.291\"; } }")]
    [InlineData("class PkgAttribute : Attribute { public PkgAttribute(string a, string b) { } } [Pkg(\"Foo.Pkg\", \"3.0.291\")] class U { }")]
    [InlineData("class T { static string M() { return \"Foo.Pkg\" + \"/\" + \"3.0.291\"; } }")]
    [InlineData("class T { static void Use(string a, string b) { } static void M() { Use(\"Foo.Pkg.dll\", \"3.0.291\"); } }")]
    [InlineData("class T { static void Use(string a, string b) { } static void M() { Use(\"foo.pkg\", \"3.0.291\"); } }")]
    public async Task PackageAndPinInOneScope_IsAFindingAsync(string source)
    {
        string[] ids = await AnalyzeAsync(source, PackagesProps);

        Assert.Equal([Id], ids);
    }

    // The package id sits in a const, a comment or a local: the file names the package, a const holding its pin is a finding.
    [Theory]
    [InlineData("// Foo.Pkg\nclass T { const string V = \"3.0.291\"; }")]
    [InlineData("// the Foo.Pkg.dll file\nclass T { const string V = \"3.0.291\"; }")]
    [InlineData("class T { const string N = \"Foo.Pkg\"; const string V = \"3.0.291\"; }")]
    [InlineData("class T { static void M() { const string N = \"foo.pkg.dll\"; const string V = \"3.0.291\"; } }")]
    public async Task ConstHoldingThePinInAFileThatNamesThePackage_IsAFindingAsync(string source)
    {
        string[] ids = await AnalyzeAsync(source, PackagesProps);

        Assert.Equal([Id], ids);
    }

    [Theory]
    [InlineData("// Foo.Pkg.Extra\nclass T { const string V = \"3.0.291\"; }")]
    [InlineData("// xFoo.Pkg and Foo.Pkg-more\nclass T { const string V = \"3.0.291\"; }")]
    [InlineData("class T { const string N = \"see Foo.Pkg here\"; const string V = \"3.0.291\"; }")]
    [InlineData("class T { const string V = \"3.0.291\"; }")]
    public async Task ConstHoldingThePinInAFileThatDoesNotNameThePackage_IsSilentAsync(string source)
    {
        string[] ids = await AnalyzeAsync(source, PackagesProps);

        Assert.Empty(ids);
    }

    [Fact]
    public async Task FileWithoutLiterals_IsSilentAsync()
    {
        string[] ids = await AnalyzeAsync("class T { static int M() { return 1; } }", PackagesProps);

        Assert.Empty(ids);
    }

    // IsVersion: what is a version on its own.
    [Theory]
    [InlineData("1.2.3-beta")]
    [InlineData("1.2.3+build")]
    [InlineData("1.2.3-beta.1+build.5")]
    [InlineData("1.2.3.4")]
    public async Task VersionShapesBesideAPackage_AreFindingsAsync(string literal)
    {
        string[] ids = await AnalyzeAsync(UseSource + literal + "\"); } }", PackagesProps);

        Assert.Equal([Id], ids);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1.2.3.4.5")]
    [InlineData("01.2.3")]
    [InlineData("1..3")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3+")]
    [InlineData("1.2.3-be$ta")]
    [InlineData("1.2.3-a..b")]
    [InlineData("1.2.x")]
    [InlineData("1.2.3+b$")]
    public async Task NonVersionShapesBesideAPackage_AreSilentAsync(string literal)
    {
        string[] ids = await AnalyzeAsync(UseSource + literal + "\"); } }", PackagesProps);

        Assert.Empty(ids);
    }

    // The props file: the pins it spells in each of the forms the scan reads.
    [Theory]
    [InlineData("<PackageVersion Include=\"Foo.Pkg\"><Version>3.0.291</Version></PackageVersion>")]
    [InlineData("<PackageVersion Include=\"Foo.Pkg\">\n  <Version Condition=\"true\"> 3.0.291 </Version>\n</PackageVersion>")]
    [InlineData("<PackageVersion Include='Foo.Pkg' Version='3.0.291' />")]
    [InlineData("<PackageVersion   Include = \"Foo.Pkg\"   Version = \"3.0.291\"   Condition=\"'$(X)' > ''\" />")]
    [InlineData("<PackageVersion Include=\"Foo.Pkg\" Version=\"[3.0.291]\" />")]
    [InlineData("<PackageVersion Include=\"Foo.Pkg\" Version=\"(3.0.291)\" />")]
    [InlineData("<PackageVersion Include=\"Foo.Pkg\" Version=\" 3.0.291 \" />")]
    [InlineData("<!-- <PackageVersion Include=\"Foo.Pkg\" Version=\"9.9.9\" /> --><PackageVersion Include=\"Foo.Pkg\" Version=\"3.0.291\" />")]
    [InlineData("<PackageVersions Include=\"Zed\" Version=\"1.1.1\" /><PackageVersion Include=\"Foo.Pkg\" Version=\"3.0.291\" />")]
    [InlineData("<PackageVersion\nInclude=\"Foo.Pkg\"\nVersion=\"3.0.291\"\n/>")]
    public async Task PinSpelledInAReadableForm_IsReadAsync(string element)
    {
        string[] ids = await AnalyzeAsync(UseSource + "3.0.291\"); } }", Props(element));

        Assert.Equal([Id], ids);
    }

    // A two-bound range pins no single version, but the package is still pinned: a different bare literal beside it is case (b).
    [Fact]
    public async Task TwoBoundRangePin_KeepsItsTextAndTheNeighbourIsCaseBAsync()
    {
        string[] ids = await AnalyzeAsync(UseSource + "3.0.291\"); } }", Props("<PackageVersion Include=\"Foo.Pkg\" Version=\"[1.0,2.0)\" />"));

        Assert.Equal([Id], ids);
    }

    [Fact]
    public async Task PrereleasePin_IsReadWholeAsync()
    {
        string[] ids = await AnalyzeAsync(
            "class T { static void Use(string a, string b) { } static void M() { Use(\"Foo.Pkg\", \"3.0.291-beta.2\"); } }",
            Props("<PackageVersion Include=\"Foo.Pkg\" Version=\"3.0.291-beta.2\" />"));

        Assert.Equal([Id], ids);
    }

    // A pin the scan cannot read is no pin, and the literal beside the package is then a case-(b) finding only when
    // the package is a pin at all: with no readable pin the rule is silent.
    [Theory]
    [InlineData("<PackageVersion Include=\"Foo.Pkg\" />")]
    [InlineData("<PackageVersion Version=\"3.0.291\" />")]
    [InlineData("<PackageVersion Include=\"\" Version=\"3.0.291\" />")]
    [InlineData("<PackageVersion Include=\"Foo.Pkg\" Version=\"\" />")]
    [InlineData("<PackageVersion Include=\"Foo.Pkg\"><Version/></PackageVersion>")]
    [InlineData("<PackageVersion Include=\"Foo.Pkg\"><Other>3.0.291</Other></PackageVersion>")]
    [InlineData("<PackageVersion Include=\"Foo.Pkg\"><Version>3.0.291</PackageVersion>")]
    [InlineData("<PackageVersion Include=\"Foo.Pkg\"><Version>3.0.291")]
    [InlineData("<PackageVersion Include=\"Foo.Pkg\" Version=3.0.291 />")]
    [InlineData("<PackageVersion Include=\"Foo.Pkg\" Version=\"3.0.291 />")]
    [InlineData("<PackageVersion Include=\"Foo.Pkg\" Version")]
    [InlineData("<PackageVersion Include=\"Foo.Pkg\" Version=\"3.0.291\"")]
    [InlineData("<PackageVersion Include=\"Foo.Pkg\" Version=\"3.0.291\"></PackageVersio")]
    [InlineData("<!-- <PackageVersion Include=\"Foo.Pkg\" Version=\"3.0.291\" />")]
    [InlineData("<PackageVersion")]
    public async Task PinTheScanCannotRead_LeavesTheRuleSilentAsync(string element)
    {
        string[] ids = await AnalyzeAsync(UseSource + "3.0.291\"); } }", Props(element));

        Assert.Empty(ids);
    }

    // The props file is found by its name wherever it is and whatever else is handed over.
    [Theory]
    [InlineData("C:\\solution\\Directory.Packages.props")]
    [InlineData("/solution/directory.packages.PROPS")]
    [InlineData("Directory.Packages.props")]
    public async Task PropsFileFoundByName_IsReadAsync(string path)
    {
        string[] ids = await AnalyzeAsync(UseSource + "3.0.291\"); } }", PackagesProps, path);

        Assert.Equal([Id], ids);
    }

    [Fact]
    public async Task OnlyAFileOfAnotherName_IsNoPinsAsync()
    {
        string[] ids = await AnalyzeAsync(UseSource + "3.0.291\"); } }", PackagesProps, "/solution/Directory.Build.props");

        Assert.Empty(ids);
    }

    // No Directory.Packages.props handed over: there is no pin, and the rule is silent, even for the shape of case (a).
    [Fact]
    public async Task NoPackagesFile_IsSilentAsync()
    {
        string[] ids = await AnalyzeAsync(
            "class T { static void Use(string a, string b) { } static void M() { Use(\"Foo.Pkg\", \"3.0.291\"); string v = \"1.2.3\"; } }",
            packagesProps: null);

        Assert.Empty(ids);
    }

    // The pins the scan reads beyond Directory.Packages.props PackageVersion attributes (#1119): a property of the same file's
    // PropertyGroup, a GlobalPackageReference, and the VersionOverride of a PackageReference, as attribute or as child.
    [Theory]
    [InlineData("<PropertyGroup><FooVersion>3.0.291</FooVersion></PropertyGroup><ItemGroup><PackageVersion Include=\"Foo.Pkg\" Version=\"$(FooVersion)\" /></ItemGroup>")]
    [InlineData("<PropertyGroup Condition=\"true\"><Base>3.0</Base><FooVersion>$(base).291</FooVersion></PropertyGroup><ItemGroup><PackageVersion Include=\"Foo.Pkg\" Version=\"[$(FooVersion)]\" /></ItemGroup>")]
    [InlineData("<PropertyGroup><FooVersion>1.1.1</FooVersion></PropertyGroup><PropertyGroup><FooVersion>3.0.291</FooVersion></PropertyGroup><ItemGroup><PackageVersion Include=\"Foo.Pkg\" Version=\"$(FooVersion)\" /></ItemGroup>")]
    [InlineData("<ItemGroup><GlobalPackageReference Include=\"Foo.Pkg\" Version=\"3.0.291\" /></ItemGroup>")]
    [InlineData("<ItemGroup><GlobalPackageReference Include=\"Foo.Pkg\"><Version>3.0.291</Version></GlobalPackageReference></ItemGroup>")]
    [InlineData("<ItemGroup><PackageReference Include=\"Foo.Pkg\" VersionOverride=\"3.0.291\" /></ItemGroup>")]
    [InlineData("<ItemGroup><PackageReference Include=\"Foo.Pkg\"><VersionOverride>3.0.291</VersionOverride></PackageReference></ItemGroup>")]
    public async Task PinFromAPropertyGlobalReferenceOrOverride_IsReadAsync(string body)
    {
        // Case (c): the literal stands beside no package, so it is a finding only when the pin itself was read.
        string[] ids = await AnalyzeAsync("class T { static string M() { string v = \"3.0.291\"; return v; } }", "<Project>" + body + "</Project>");

        Assert.Equal([Id], ids);
    }

    // What the scan does not read: an unresolved property, an imported or undefined one, and a plain PackageReference Version (no pin).
    // The literal beside the package is then silent, because no pin names the package.
    [Theory]
    [InlineData("<ItemGroup><PackageVersion Include=\"Foo.Pkg\" Version=\"$(Missing)\" /></ItemGroup>")]
    [InlineData("<PropertyGroup><FooVersion>$(Other)</FooVersion></PropertyGroup><ItemGroup><PackageVersion Include=\"Foo.Pkg\" Version=\"$(FooVersion)\" /></ItemGroup>")]
    [InlineData("<ItemGroup><PackageReference Include=\"Foo.Pkg\" Version=\"3.0.291\" /></ItemGroup>")]
    [InlineData("<ItemGroup><PackageReference Include=\"Foo.Pkg\" VersionOverrideX=\"3.0.291\" /></ItemGroup>")]
    public async Task PinThroughWhatTheScanDoesNotRead_IsSilentAsync(string body)
    {
        string[] ids = await AnalyzeAsync(UseSource + "3.0.291\"); } }", "<Project>" + body + "</Project>");

        Assert.Empty(ids);
    }

    // D-15: `<id>/<ver>` and `<id>.<ver>` of a pinned id with its pin are findings inside a longer literal, and a named const does not hide them.
    [Theory]
    [InlineData("class T { static string M() { return \"/home/u/.nuget/packages/foo.pkg/3.0.291/analyzers/Foo.dll\"; } }")]
    [InlineData("class T { static string M() { return \"Foo.Pkg/3.0.291\"; } }")]
    [InlineData("class T { static string M() { return \"foo.pkg.3.0.291.nupkg\"; } }")]
    [InlineData("class T { static string M() { return \"x: Foo.Pkg.3.0.291, y\"; } }")]
    [InlineData("class T { const string Path = \"packages/Bar.Pkg/1.2.3/lib\"; }")]
    [InlineData("class T { static string M(int n) { return $\"packages/Foo.Pkg/3.0.291/{n}\"; } }")]
    public async Task IdWithItsPinInALongerLiteral_IsAFindingAsync(string source)
    {
        string[] ids = await AnalyzeAsync(source, PackagesProps);

        Assert.Equal([Id], ids);
    }

    // The same forms that are not the pin, not the id on its own, or a longer version stay silent; so does an id the repository does not pin.
    [Theory]
    [InlineData("class T { static string M() { return \"Foo.Pkg/3.0.292\"; } }")]
    [InlineData("class T { static string M() { return \"Foo.Pkg/3.0.2911\"; } }")]
    [InlineData("class T { static string M() { return \"Foo.Pkg/3.0.291.4\"; } }")]
    [InlineData("class T { static string M() { return \"Foo.Pkg/3.0.291-beta\"; } }")]
    [InlineData("class T { static string M() { return \"Other.Foo.Pkg/3.0.291\"; } }")]
    [InlineData("class T { static string M() { return \"Foo.Pkg/3.0.29\"; } }")]
    [InlineData("class T { static string M() { return \"Baz.Pkg/3.0.291\"; } }")]
    public async Task IdWithSomethingOtherThanItsPinInALongerLiteral_IsSilentAsync(string source)
    {
        string[] ids = await AnalyzeAsync(source, PackagesProps);

        Assert.Empty(ids);
    }

    // #1322, case (c-): a version equal to a pin but beside the dotted id of a package the solution does not pin, in a file
    // that does not name the pinned package, is that package's version and shares the pin's number by chance: silent, in each
    // scope shape (a tuple, an attribute or InlineData row, a call, a `+` chain).
    [Theory]
    [InlineData("class T { static object M() { return (\"Other.Pkg\", \"1.2.3\"); } }")]
    [InlineData("class AAttribute : Attribute { public AAttribute(string a, string b) { } } [A(\"Other.Pkg\", \"1.2.3\")] class U { }")]
    [InlineData("class T { static void Use(string a, string b) { } static void M() { Use(\"other.pkg\", \"1.2.3\"); } }")]
    [InlineData("class T { static string M() { return \"other.pkg\" + \"/\" + \"1.2.3\"; } }")]
    public async Task PinnedVersionBesideAnUnpinnedId_IsSilentAsync(string source)
    {
        string[] ids = await AnalyzeAsync(source, PackagesProps);

        Assert.Empty(ids);
    }

    // #1322: the escape is per scope: in one table the pinned package's own pair is still a finding, and only that one.
    [Fact]
    public async Task TableWithAPinnedPairAndAnUnpinnedPair_ReportsOnlyThePinnedPairAsync()
    {
        (string id, string message) = Assert.Single(await AnalyzeFindingsAsync(
            "class T { static object M() { return new[] { (\"Foo.Pkg\", \"3.0.291\"), (\"Other.Pkg\", \"1.2.3\") }; } }",
            PackagesProps));

        Assert.Equal(Id, id);
        Assert.Contains("'Foo.Pkg'", message, StringComparison.Ordinal);
    }

    // #1322: what the escape does not reach stays case (c): a single word or a version beside the literal, an id held in a
    // const, an id outside the literal's nearest scope, an id inside an interpolated string, and a pinned id beside a made-up
    // one (case a). A bare version with no id at all is NotAdjacentAndEqualToAnyPin_IsAFindingAsync above.
    [Theory]
    [InlineData("class T { static object M() { return (\"dll\", \"1.2.3\"); } }")]
    [InlineData("class T { static object M() { return (\"1.2.3.4\", \"1.2.3\"); } }")]
    [InlineData("class T { const string Name = \"Other.Pkg\"; static object M() { return (Name, \"1.2.3\"); } }")]
    [InlineData("class T { static object M() { return (\"Other.Pkg\", new[] { \"1.2.3\" }); } }")]
    [InlineData("class T { static string M(int n) { return $\"other.pkg {n} 1.2.3\"; } }")]
    [InlineData("class T { static object M() { return (\"Foo.Pkg\", \"fake.name\", \"3.0.291\"); } }")]
    public async Task PinnedVersionWithNoUnpinnedIdInReach_IsAFindingAsync(string source)
    {
        string[] ids = await AnalyzeAsync(source, PackagesProps);

        Assert.Equal([Id], ids);
    }

    // #1322: the dodge. A file that names the pinned package is about it, so a made-up id beside its pin does not hide it, and
    // the finding names the package the file names.
    [Fact]
    public async Task MadeUpIdBesideThePinInAFileThatNamesThePackage_IsAFindingNamingItAsync()
    {
        (string id, string message) = Assert.Single(await AnalyzeFindingsAsync(
            "// Bar.Pkg\nclass T { static object M() { return (\"fake.name\", \"1.2.3\"); } }",
            PackagesProps));

        Assert.Equal(Id, id);
        Assert.Contains("'Bar.Pkg'", message, StringComparison.Ordinal);
    }

    // #1322, the shape the issue met: the ILLink trusted version "11.0.0" beside the ILLink id, while another package is pinned
    // at 11.0.0. Silent, unless the file names that other package.
    [Theory]
    [InlineData("", 0)]
    [InlineData("// System.Security.Cryptography.Pkcs\n", 1)]
    public async Task IlLinkVersionEqualToAnotherPackagesPin_IsReportedOnlyWhenTheFileNamesThatPackageAsync(string comment, int findings)
    {
        string[] ids = await AnalyzeAsync(
            comment + "class T { static object M() { return new[] { (\"microsoft.net.illink.tasks\", \"10.0.15\"), (\"microsoft.net.illink.tasks\", \"11.0.0\") }; } }",
            Props("<PackageVersion Include=\"System.Security.Cryptography.Pkcs\" Version=\"[11.0.0]\" />"));

        Assert.Equal(Enumerable.Repeat(Id, findings), ids, StringComparer.Ordinal);
    }

    // The test-scope gate: the case (a) finding in a compilation that is neither a test project nor test support reports
    // nothing.
    [Fact]
    public async Task AdjacentAndEqualToThePin_IsNotReportedOutsideATestProjectAsync()
    {
        string[] ids = await AnalyzeAsync(
            "class T { static void Use(string a, string b) { } static void M() { Use(\"Foo.Pkg\", \"3.0.291\"); } }",
            PackagesProps,
            scope: TestGateAnalyzerHarness.NotATestProject());

        Assert.Empty(ids);
    }

    // The description names what the scan reads and what it does not.
    [Fact]
    public void Description_NamesWhatTheRuleDoesNotRead()
    {
        string description = new PinnedVersionLiteralAnalyzer().SupportedDiagnostics[0].Description.ToString(System.Globalization.CultureInfo.InvariantCulture);

        Assert.Contains("Pins not read: imported props files", description, StringComparison.Ordinal);
        Assert.Contains("Condition", description, StringComparison.Ordinal);
        Assert.Contains("GlobalPackageReference", description, StringComparison.Ordinal);
        Assert.Contains("VersionOverride", description, StringComparison.Ordinal);
    }

    // Used the harness's real compile (CompileWithoutErrors over the platform references); the harness's own AnalyzeAsync
    // passes no additional files, so the analysis here is built with AnalyzerOptions that carry the props file.
    private static async Task<string[]> AnalyzeAsync(
        string source,
        string? packagesProps,
        string propsPath = "/solution/Directory.Packages.props",
        Dictionary<string, string>? scope = null)
    {
        (string Id, string Message)[] findings = await AnalyzeFindingsAsync(source, packagesProps, propsPath, scope);
        return [.. findings.Select(f => f.Id)];
    }

    // The findings with their messages: the id, and the message as the user reads it.
    private static async Task<(string Id, string Message)[]> AnalyzeFindingsAsync(
        string source,
        string? packagesProps,
        string propsPath = "/solution/Directory.Packages.props",
        Dictionary<string, string>? scope = null)
    {
        CSharpCompilation compilation = TestGateAnalyzerHarness.CompileWithoutErrors(Usings + source, TestGateAnalyzerHarness.PlatformReferences);
        ImmutableArray<AdditionalText> files = packagesProps is null
            ? []
            : [new PropsFile("/solution/notes.txt", "Foo.Pkg 3.0.291"), new PropsFile(propsPath, packagesProps)];

        CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers(
            [new PinnedVersionLiteralAnalyzer()],
            new AnalyzerOptions(files, new TestGateAnalyzerHarness.FixedOptionsProvider(scope ?? TestGateAnalyzerHarness.TestProject())));

        ImmutableArray<Diagnostic> diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        return [.. diagnostics.Select(d => (d.Id, d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)))];
    }

    private sealed class PropsFile(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }
}
