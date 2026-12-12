using System.Globalization;
using Sy11a.Gate;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;
using Sy11a.Lint.Report;
using static Sy11a.Lint.Tests.TestRepo;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The build-file checks locate a weakening spelled the way MSBuild accepts it (#1246): a second element of one name on
/// the line, a CDATA section or a comment in the text, a self-closing element split across lines. Each row of a spelling
/// that was misread fails on b52bbfad with the finding at the project file (the fallback) instead of the element's line.
/// </summary>
public sealed class BuildFileSpellingLocationTests : IDisposable
{
    private readonly TestRepo _repo = new()
    {
        Catalog = TestRepo.CatalogOf(("CA1031", "error"), ("CA2007", "error")),
    };

    public void Dispose() => _repo.Dispose();

    private IReadOnlyList<Finding> Of(string ruleId, Func<CompiledProject, CompiledProject> configure)
    {
        _ = _repo.AddScanned("App", "net10.0", p => configure(p with { ProjectPath = _repo.FullPath("src/App/App.csproj") }));
        return [.. _repo.Build().Findings.Where(f => string.Equals(f.RuleId, ruleId, StringComparison.Ordinal))];
    }

    // The SY-BUILDPROP findings of a healthy consumer that records RunAnalyzers=false.
    private IReadOnlyList<Finding> RunAnalyzersFalse(params string[] lines) => Recording("RunAnalyzers", "false", lines);

    // The SY-BUILDPROP findings of a healthy consumer that records the value MSBuild evaluated for the property.
    private IReadOnlyList<Finding> Recording(string name, string recorded, params string[] lines) =>
        RecordingFile(name, recorded, PropsWith(lines));

    // The same, with the whole Directory.Build.props given.
    private IReadOnlyList<Finding> RecordingFile(string name, string recorded, string[] file)
    {
        _ = _repo.WriteSource("Directory.Build.props", file);
        return Of("SY-BUILDPROP", p => p with
        {
            Properties = new Dictionary<string, string>(_repo.HealthyProperties(), StringComparer.OrdinalIgnoreCase)
            {
                ["AnalysisLevel"] = "11.0-all",
                ["EnforceCodeStyleInBuild"] = "true",
                ["TreatWarningsAsErrors"] = "true",
                ["GenerateDocumentationFile"] = "true",
                [name] = recorded,
            },
            ConfigFiles = [_repo.MainConfigPath],
        });
    }

    private static int ColumnOf(string line, string text) => line.IndexOf(text, StringComparison.Ordinal) + 1;

    private static string At(string path, int line, int column) =>
        string.Create(CultureInfo.InvariantCulture, $"{path}:{line}:{column}");

    // ---- SY-BUILDPROP ----

    [Fact]
    public void TwoElementsOnALine_TheWeakeningLastOne_IsLocatedAtItsColumn()
    {
        const string line = "    <RunAnalyzers>true</RunAnalyzers><RunAnalyzers>false</RunAnalyzers>";

        Finding finding = Assert.Single(RunAnalyzersFalse(line));

        Assert.Equal(At("Directory.Build.props", 3, ColumnOf(line, "<RunAnalyzers>false")), FindingFormat.Where(finding));
        Assert.Equal("RunAnalyzers is 'false'", finding.Message);
    }

    // Pin: the weakening element is located when a later one restores the value (its condition may not hold).
    [Fact]
    public void TwoElementsOnALine_TheWeakeningFirstThenRestored_IsLocatedAtTheFirst()
    {
        Finding finding = Assert.Single(RunAnalyzersFalse(
            "    <RunAnalyzers>false</RunAnalyzers><RunAnalyzers>true</RunAnalyzers>"));

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    [Fact]
    public void ThreeElementsOnALine_TheConditionedMiddleOneWeakens_IsLocatedAtItsColumn()
    {
        const string line = "    <RunAnalyzers>true</RunAnalyzers>"
            + "<RunAnalyzers Condition=\"'$(X)' == ''\">false</RunAnalyzers>"
            + "<RunAnalyzers>true</RunAnalyzers>";

        Finding finding = Assert.Single(RunAnalyzersFalse(line));

        Assert.Equal(At("Directory.Build.props", 3, ColumnOf(line, "<RunAnalyzers Condition")), FindingFormat.Where(finding));
    }

    // Pin: a line gets one finding, at its first weakening element.
    [Fact]
    public void TwoWeakeningElementsOnALine_AreOneFindingAtTheFirst()
    {
        Finding finding = Assert.Single(RunAnalyzersFalse(
            "    <RunAnalyzers>false</RunAnalyzers><RunAnalyzers>false</RunAnalyzers>"));

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    [Theory]
    [InlineData("    <RunAnalyzers><![CDATA[false]]></RunAnalyzers>")]
    [InlineData("    <RunAnalyzers>false<!-- </RunAnalyzers> --></RunAnalyzers>")]
    [InlineData("    <RunAnalyzers><!-- off -->false</RunAnalyzers>")]
    [InlineData("    <RunAnalyzers><![CDATA[fal]]><![CDATA[se]]></RunAnalyzers>")]
    [InlineData("    <RunAnalyzers>fal<!-- x -->se</RunAnalyzers>")]
    [InlineData("    <RunAnalyzers>&#102;alse</RunAnalyzers>")]
    [InlineData("    <RunAnalyzers>fals&#101;</RunAnalyzers>")]
    [InlineData("    <RunAnalyzers>&#x66;alse</RunAnalyzers>")]
    public void AWeakeningValueInCdataOrAroundAComment_IsLocatedAtItsElement(string line)
    {
        Finding finding = Assert.Single(RunAnalyzersFalse(line));

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    [Fact]
    public void ACommentOverTheLinesHoldingTheCloseTag_TheValueAfterItIsLocated()
    {
        Finding finding = Assert.Single(RunAnalyzersFalse(
            "    <RunAnalyzers><!--",
            "      </RunAnalyzers> -->false",
            "    </RunAnalyzers>"));

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    // Corrected on 6652258a (the row expected the element): text before a CDATA section makes MSBuild's value the raw
    // inner XML, not "false", so this element did not record the false; the finding stays at the project file.
    [Fact]
    public void TextThenCdata_IsNotAWeakeningFalse_TheFindingStaysAtTheProjectFile()
    {
        Finding finding = Assert.Single(RunAnalyzersFalse("    <RunAnalyzers>fa<![CDATA[ls]]>e</RunAnalyzers>"));

        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
    }

    // Fails on 6652258a (M2): the CDATA section was unwrapped and the element read as the allowed "true" while
    // MSBuild's value is the raw "tr<![CDATA[u]]>e"; the finding fell back to the project file.
    [Fact]
    public void TextThenCdataSpellingTheAllowedValue_IsLocatedAtItsElement()
    {
        Finding finding = Assert.Single(Recording("EnforceCodeStyleInBuild", "tr<![CDATA[u]]>e",
            "    <EnforceCodeStyleInBuild>tr<![CDATA[u]]>e</EnforceCodeStyleInBuild>"));

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    // Fails on 6652258a (M3): both elements read as "true"; MSBuild's outer value is the raw inner XML.
    [Fact]
    public void TheSameElementNestedInItself_IsLocatedAtTheOuterElement()
    {
        Finding finding = Assert.Single(Recording("EnforceCodeStyleInBuild",
            "true<EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>",
            "    <EnforceCodeStyleInBuild>true<EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild></EnforceCodeStyleInBuild>"));

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    // Fails on 6652258a (M1): the "<!--" inside the processing instruction started a comment that never ended, so the
    // element after it was not indexed and the finding fell back to the project file.
    [Fact]
    public void AWeakeningElementAfterAProcessingInstruction_IsLocatedAtItsElement()
    {
        Finding finding = Assert.Single(RunAnalyzersFalse(
            "    <G><?pi <!-- ?></G>",
            "    <RunAnalyzers>false</RunAnalyzers>",
            "    <PropertyGroup Label=\"-->\" />"));

        Assert.Equal("Directory.Build.props:4:5", FindingFormat.Where(finding));
    }

    [Fact]
    public void AWeakeningElementAfterAProcessingInstructionOnItsLine_IsLocatedAtItsColumn()
    {
        const string line = "    <?pi <![CDATA[ ?><RunAnalyzers>false</RunAnalyzers>";

        Finding finding = Assert.Single(RunAnalyzersFalse(line, "    <X a=\"]]>\" />"));

        Assert.Equal(At("Directory.Build.props", 3, ColumnOf(line, "<RunAnalyzers>")), FindingFormat.Where(finding));
    }

    // ---- SY-NOWARN: the lines inside a split self-closing element ----

    // Fails on b52bbfad: the split self-closing <NoWarn> stayed open in the index, so the id on the
    // <WarningsAsErrors> line after it counted as a NoWarn entry too.
    [Fact]
    public void ASelfClosingNoWarnSplitAcrossLines_LeavesTheLinesAfterItOutside()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(
            "    <NoWarn",
            "      Condition=\"'$(X)' == 'y'\" />",
            "    <WarningsAsErrors>CA1031</WarningsAsErrors>",
            "    <NoWarn>$(NoWarn);CA1031</NoWarn>"));

        Finding finding = Assert.Single(Of("SY-NOWARN", p => p with { NoWarn = ["CA1031"] }));

        Assert.Equal(At("Directory.Build.props", 6, ColumnOf("    <NoWarn>$(NoWarn);CA1031</NoWarn>", "CA1031")), FindingFormat.Where(finding));
    }

    // Fails on 6652258a (M1): the NoWarn element after the processing instruction was not indexed.
    [Fact]
    public void ANoWarnAfterAProcessingInstruction_IsLocatedAtTheId()
    {
        const string line = "    <NoWarn>$(NoWarn);CA1031</NoWarn>";
        _ = _repo.WriteSource("Directory.Build.props", PropsWith("    <G><?pi <!-- ?></G>", line, "    <X a=\"-->\" />"));

        Finding finding = Assert.Single(Of("SY-NOWARN", p => p with { NoWarn = ["CA1031"] }));

        Assert.Equal(At("Directory.Build.props", 4, ColumnOf(line, "CA1031")), FindingFormat.Where(finding));
    }

    // Fails on 6652258a (G4): the id spelled with a character reference was not found on the line.
    [Fact]
    public void ANoWarnIdSpelledWithACharacterReference_IsLocatedAtTheReference()
    {
        const string line = "    <NoWarn>$(NoWarn);&#67;A1031</NoWarn>";
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(line));

        Finding finding = Assert.Single(Of("SY-NOWARN", p => p with { NoWarn = ["CA1031"] }));

        Assert.Equal(At("Directory.Build.props", 3, ColumnOf(line, "&#67;")), FindingFormat.Where(finding));
    }

    // ---- SY-VERSIONOVERRIDE ----

    private static Dictionary<string, string> Override(string version) =>
        new(StringComparer.OrdinalIgnoreCase) { ["Sy11a.Analyzers"] = version };

    [Fact]
    public void AVersionOverrideOnTheSecondPackageReferenceOfALine_IsLocatedAtThatLine()
    {
        const string line = "    <PackageReference Include=\"Other\" /><PackageReference Include=\"Sy11a.Analyzers\" VersionOverride=\"1.0.0\" />";
        _ = _repo.WriteSource("Directory.Build.props", "<Project>", "  <ItemGroup>", line, "  </ItemGroup>", "</Project>");

        Finding finding = Assert.Single(Of("SY-VERSIONOVERRIDE", p => p with { VersionOverrides = Override("1.0.0") }));

        // Since fba939c1 the anchor's column is the element's own '<'.
        Assert.Equal(At("Directory.Build.props", 3, ColumnOf(line, "<PackageReference Include=\"Sy11a")), FindingFormat.Where(finding));
    }

    // Pin: a self-closing PackageReference split across lines no longer keeps the index open, and a file of many
    // elements reads each one's own lines (linear; no read-count seam, so the row pins the result on a large N).
    [Fact]
    public void ManyPackageReferences_TheOverriddenOneAfterThem_IsLocated()
    {
        const int count = 5_000;
        List<string> lines = ["<Project>", "  <ItemGroup>", "    <PackageReference", "      Include=\"Split\" />"];
        for (int i = 0; i < count; i++)
        {
            lines.AddRange([string.Create(CultureInfo.InvariantCulture, $"    <PackageReference Include=\"Pkg{i}\">"), "      <Version>1.0.0</Version>", "    </PackageReference>"]);
        }

        lines.AddRange(["    <PackageReference Include=\"Sy11a.Analyzers\" VersionOverride=\"1.0.0\" />", "  </ItemGroup>", "</Project>"]);
        _ = _repo.WriteSource("Directory.Build.props", [.. lines]);

        Finding finding = Assert.Single(Of("SY-VERSIONOVERRIDE", p => p with { VersionOverrides = Override("1.0.0") }));

        Assert.Equal(At("Directory.Build.props", 5 + (3 * count), 5), FindingFormat.Where(finding));
    }

    // Where the SY-VERSIONOVERRIDE finding of a consumer pinning Sy11a.Analyzers to 0.1.0 lands, with the given lines of
    // the item group of Directory.Build.props (line 3 on).
    private string VersionOverrideWhere(params string[] itemLines) =>
        VersionOverrideWhereIn(["<Project>", "  <ItemGroup>", .. itemLines, "  </ItemGroup>", "</Project>"]);

    // The same, with the whole Directory.Build.props given.
    private string VersionOverrideWhereIn(string[] file)
    {
        _ = _repo.WriteSource("Directory.Build.props", file);
        return Span(Assert.Single(Of("SY-VERSIONOVERRIDE", p => p with { VersionOverrides = Override("0.1.0") })));
    }

    // Every SY-VERSIONOVERRIDE location of the same consumer, in order.
    private string[] VersionOverrideWheres(params string[] itemLines)
    {
        _ = _repo.WriteSource("Directory.Build.props", ["<Project>", "  <ItemGroup>", .. itemLines, "  </ItemGroup>", "</Project>"]);
        return [.. Of("SY-VERSIONOVERRIDE", p => p with { VersionOverrides = Override("0.1.0") }).Select(static f => Span(f)).Order(StringComparer.Ordinal)];
    }

    // review-fix-mb34 MC1: a VersionOverride anchor is a line range, from the element's open line to the line its value is
    // picked up on; "path:line:column" for one line, "path:line:column-endLine" for more.
    private static string Span(Finding finding)
    {
        string where = FindingFormat.Where(finding);
        return finding.EndLine == finding.StartLine ? where : where + "-" + finding.EndLine.ToString(CultureInfo.InvariantCulture);
    }

    // #1283 M1: an empty <VersionOverride> child is unset (MSBuild's last non-empty spelling wins), so a non-empty child
    // after it takes the value and anchors. Each row fails on 92985711: the empty child set ChildSeen, the non-empty one was
    // dropped, and the finding fell back to the project file's line 1.
    [Fact]
    public void AnEmptyVersionOverrideChildThenANonEmptyOne_OnOneLine_IsLocatedAtThePackageReference()
    {
        Assert.Equal("Directory.Build.props:3:5", VersionOverrideWhere(
            "    <PackageReference Update=\"Sy11a.Analyzers\"><VersionOverride></VersionOverride><VersionOverride>0.1.0</VersionOverride>",
            "    </PackageReference>"));
    }

    [Fact]
    public void AnEmptyVersionOverrideChildThenANonEmptyOne_OnTwoLines_IsLocatedAtThePackageReference()
    {
        Assert.Equal("Directory.Build.props:3:5-5", VersionOverrideWhere(
            "    <PackageReference Update=\"Sy11a.Analyzers\">",
            "      <VersionOverride></VersionOverride>",
            "      <VersionOverride>0.1.0</VersionOverride>",
            "    </PackageReference>"));
    }

    // The empty child runs over two lines and the non-empty value stands on a line of its own: since fba939c1 the anchor
    // is a range from the PackageReference to the value's closing line, so the value line is inside.
    [Fact]
    public void AnEmptyVersionOverrideChildOverTwoLines_ThenAValueOnItsOwnLine_IsARangeOverTheValue()
    {
        Assert.Equal("Directory.Build.props:3:5-8", VersionOverrideWhere(
            "    <PackageReference Update=\"Sy11a.Analyzers\">",
            "      <VersionOverride>",
            "      </VersionOverride>",
            "      <VersionOverride>",
            "        0.1.0",
            "      </VersionOverride>",
            "    </PackageReference>"));
    }

    // #1283 M1: an attribute spelled empty is unset too, so the child after it takes the value; 92985711 kept "" as the
    // value, skipped the child and fell back to the project file's line 1.
    [Fact]
    public void AnEmptyVersionOverrideAttributeAndANonEmptyChild_IsLocatedAtThePackageReference()
    {
        Assert.Equal("Directory.Build.props:3:5-4", VersionOverrideWhere(
            "    <PackageReference Include=\"Sy11a.Analyzers\" VersionOverride=\"\">",
            "      <VersionOverride>0.1.0</VersionOverride>",
            "    </PackageReference>"));
    }

    [Fact]
    public void AnEmptyVersionOverrideAttributeAndAChildValueOnItsOwnLine_IsARangeOverTheValue()
    {
        Assert.Equal("Directory.Build.props:3:5-6", VersionOverrideWhere(
            "    <PackageReference Include=\"Sy11a.Analyzers\" VersionOverride=\"\">",
            "      <VersionOverride>",
            "        0.1.0",
            "      </VersionOverride>",
            "    </PackageReference>"));
    }

    // fba939c1 (review-fix-mb34 MC2): no package-name judgement - every element that spells a non-empty VersionOverride
    // anchors at its element, whatever the name: a computed one, a list, padding, an escape (the MA1/MB1 regression rows),
    // and a plain other package or list of them (Other.Pkg, Foo;Bar, Foo%3BBar, Foo; Bar - these four fail on f31b2c0a,
    // which judged the name and fell back to the project file's 1:1).
    [Theory]
    [InlineData("$(GatedPackage)")]
    [InlineData("Sy11a.Analyzers;Other.Pkg")]
    [InlineData(" Sy11a.Analyzers ")]
    [InlineData("Sy11a%2EAnalyzers")]
    [InlineData("Other.Pkg")]
    [InlineData("Foo;Bar")]
    [InlineData("Foo%3BBar")]
    [InlineData("Foo; Bar")]
    public void AVersionOverrideUnderAnyPackageName_IsLocatedAtItsElement(string name)
    {
        Assert.Equal("Directory.Build.props:3:5", VersionOverrideWhere(
            "    <PackageReference Update=\"" + name + "\" VersionOverride=\"0.1.0\" />"));
    }

    // #1283 MA1: an ItemDefinitionGroup PackageReference names no package; its VersionOverride is the default of every
    // PackageReference, so it anchors (4514f939 compared the missing name and fell back to the project file's 1:1).
    [Fact]
    public void AnItemDefinitionGroupDefaultVersionOverride_IsLocatedAtItsElement()
    {
        Assert.Equal("Directory.Build.props:3:5", VersionOverrideWhereIn(
            ["<Project>", "  <ItemDefinitionGroup>", "    <PackageReference VersionOverride=\"0.1.0\" />", "  </ItemDefinitionGroup>", "</Project>"]));
    }

    // review-fix-mb34 MC1: the anchor is a range from the element's open line to the line the value is picked up on, so a
    // NEW <VersionOverride> line inside an existing multi-line PackageReference (here after its PrivateAssets child) is
    // inside the range; f31b2c0a anchored the open line alone (3:5), which an edit of line 5 does not touch.
    [Fact]
    public void ANewVersionOverrideChildInAnExistingPackageReference_IsInsideTheRange() =>
        Assert.Equal("Directory.Build.props:3:5-5", VersionOverrideWhere(_versionOverrideAfterPrivateAssets));

    // MC1: a VersionOverride attribute on a continuation line of a multi-line open tag is covered up to the tag's end line.
    [Fact]
    public void AVersionOverrideAttributeOnAContinuationLine_IsInsideTheRange()
    {
        Assert.Equal("Directory.Build.props:3:5-5", VersionOverrideWhere(
            "    <PackageReference Include=\"Sy11a.Analyzers\"",
            "      PrivateAssets=\"all\"",
            "      VersionOverride=\"0.1.0\" />"));
    }

    // review-fix-mb34 MC2: an unchanged transform copies Pin metadata into the Include, so a NEW PackageReference of another
    // name that spells the VersionOverride anchors its own line; f31b2c0a judged "Foo" and anchored the transform only.
    [Fact]
    public void ANewOtherPackageVersionOverrideCopiedByAnUnchangedTransform_AnchorsItsOwnLine()
    {
        Assert.Equal(["Directory.Build.props:3:5", "Directory.Build.props:4:5"], VersionOverrideWheres(
            "    <PackageReference Include=\"@(PackageReference->'%(Pin)')\" />",
            "    <PackageReference Include=\"Foo\" Pin=\"Sy11a.Analyzers\" VersionOverride=\"0.1.0\" />"));
    }

    // MC1 in profile mode: only line 5 (the new VersionOverride child, an inner line of the range) changed, and
    // ChangedLines.Touches tests the whole range, so the pin is NEW (failing), not a bypass in force; on f31b2c0a the
    // point anchor 3:5 was untouched and the pin read as in force.
    [Fact]
    public void ANewVersionOverrideOnAnInnerLineOfTheRange_IsNewInProfileMode()
    {
        _ = _repo.WriteSource("Directory.Build.props", ["<Project>", "  <ItemGroup>", .. _versionOverrideAfterPrivateAssets, "  </ItemGroup>", "</Project>"]);
        _ = _repo.AddScanned("App", "net10.0", p => p with { ProjectPath = _repo.FullPath("src/App/App.csproj"), VersionOverrides = Override("0.1.0") });

        ProfileReport profile = ProfileReportBuilder.Build(
            _repo.Build(), ProfileReportInputs.Lines("Directory.Build.props", 5, 5), _repo.Root, "0.0.0", "2026-01-01T00:00:00Z");

        Assert.Contains(profile.Failing, static f => f.RuleId is "SY-VERSIONOVERRIDE" && f.Path is "Directory.Build.props");
        Assert.DoesNotContain(profile.Bypasses, static b => b.RuleId is "SY-VERSIONOVERRIDE");
    }

    // An existing multi-line PackageReference (lines 3-6) with a PrivateAssets child and a new VersionOverride child on line 5.
    private static readonly string[] _versionOverrideAfterPrivateAssets =
    [
        "    <PackageReference Include=\"Sy11a.Analyzers\">",
        "      <PrivateAssets>all</PrivateAssets>",
        "      <VersionOverride>0.1.0</VersionOverride>",
        "    </PackageReference>",
    ];

    // #1283 MB2: the SDK copies a GlobalPackageReference into a PackageReference at evaluation, so its VersionOverride,
    // as an attribute or as a child, anchors at its element; c456bb5c read PackageReference elements only (1:1).
    [Fact]
    public void AGlobalPackageReferenceVersionOverrideAttribute_IsLocatedAtItsElement() =>
        Assert.Equal("Directory.Build.props:3:5", VersionOverrideWhere("    <GlobalPackageReference Include=\"Sy11a.Analyzers\" VersionOverride=\"0.1.0\" />"));

    [Fact]
    public void AGlobalPackageReferenceVersionOverrideChild_IsLocatedAtItsElement()
    {
        Assert.Equal("Directory.Build.props:3:5-4", VersionOverrideWhere(
            "    <GlobalPackageReference Include=\"Sy11a.Analyzers\">",
            "      <VersionOverride>0.1.0</VersionOverride>",
            "    </GlobalPackageReference>"));
    }

    // #1283 MB2: a private item carries the VersionOverride and a PackageReference copies it in through @(...): both the
    // item's line and the reference's line anchor; c456bb5c anchored neither and fell back to the project file.
    [Fact]
    public void APrivateItemVersionOverrideCopiedByAnItemReference_AnchorsAtBothLines()
    {
        Assert.Equal(["Directory.Build.props:3:5", "Directory.Build.props:4:5"], VersionOverrideWheres(
            "    <_Pinned Include=\"Sy11a.Analyzers\" VersionOverride=\"0.1.0\" />",
            "    <PackageReference Include=\"@(_Pinned)\" />"));
    }

    // #1283 MB3: a <VersionOverride> child belongs to its XML parent, so a same-name metadata child before it (MSBuild
    // accepts metadata named after the item type) or an item type named VersionOverride leaves the anchor on the item's
    // own line, not on the ItemGroup's; f9beb6d1 abandoned the outer element and anchored at the ItemGroup (2:5) instead.
    [Theory]
    [InlineData("    <PackageReference Include=\"Sy11a.Analyzers\"><PackageReference /><VersionOverride>0.1.0</VersionOverride></PackageReference>")]
    [InlineData("    <GlobalPackageReference Include=\"Sy11a.Analyzers\"><GlobalPackageReference /><VersionOverride>0.1.0</VersionOverride></GlobalPackageReference>")]
    [InlineData("    <VersionOverride Include=\"Sy11a.Analyzers\"><VersionOverride>0.1.0</VersionOverride></VersionOverride>")]
    public void AVersionOverrideChildAfterASameNameChild_IsLocatedAtItsParentItem(string line) =>
        Assert.Equal("Directory.Build.props:3:5", VersionOverrideWhere(line));

    // #1283 minor 2: an Include/Update that may copy other items ($(, @(, an entity) anchors on any element when the pin
    // fires, without a VersionOverride of its own; f9beb6d1 took @( on a PackageReference only (1:1 here).
    [Theory]
    [InlineData("    <PackageReference Include=\"$(GatedReference)\" />")]
    [InlineData("    <PackageReference Include=\"&#64;(_Pinned)\" />")]
    [InlineData("    <GlobalPackageReference Include=\"@(_Pinned)\" />")]
    public void AnElementThatMayCopyItems_IsLocatedAtItsElement(string line) =>
        Assert.Equal("Directory.Build.props:3:5", VersionOverrideWhere(line));

    // #1283 MB4: a non-PackageReference element anchors on any non-empty VersionOverride with no name check - a transform
    // can turn its plain other-package literal into the gated package - next to the unchanged reference that copies it;
    // f9beb6d1 compared the private item's name and anchored the reference's line only.
    [Fact]
    public void APrivateItemOfAnotherNameCopiedByATransform_AnchorsAtItsOwnLineToo()
    {
        Assert.Equal(["Directory.Build.props:3:5", "Directory.Build.props:4:5"], VersionOverrideWheres(
            "    <_Pinned Include=\"Foo\" VersionOverride=\"0.1.0\" />",
            "    <PackageReference Include=\"@(_Pinned->'Sy11a.Analyzers')\" />"));
    }

    // #1283 MA1 with minor 8: an unchanged exact pin earlier in the file does not hide a new computed one on a later line;
    // 4514f939 anchored the exact pin only.
    [Fact]
    public void AnExactPinThenAComputedOne_EachCarriesTheFinding()
    {
        Assert.Equal(["Directory.Build.props:3:5", "Directory.Build.props:4:5"], VersionOverrideWheres(
            "    <PackageReference Update=\"Sy11a.Analyzers\" VersionOverride=\"0.1.0\" Condition=\"false\" />",
            "    <PackageReference Update=\"$(GatedPackage)\" VersionOverride=\"0.1.0\" />"));
    }

    // #1283 minor 8: every matching element anchors a finding, so an older (unchanged, conditioned-off) match earlier in
    // the file cannot hide a new one on a later, changed line; 92985711 anchored the first match only.
    [Fact]
    public void TwoMatchingPackageReferences_EachCarriesTheFinding()
    {
        Assert.Equal(["Directory.Build.props:3:5", "Directory.Build.props:4:5"], VersionOverrideWheres(
            "    <PackageReference Update=\"Sy11a.Analyzers\" VersionOverride=\"0.1.0\" Condition=\"false\" />",
            "    <PackageReference Update=\"Sy11a.Analyzers\" VersionOverride=\"0.1.0\" />"));
    }

    [Fact]
    public void AnAttributeMatchThenALaterChildMatch_EachCarriesTheFinding()
    {
        Assert.Equal(["Directory.Build.props:3:5", "Directory.Build.props:4:5-7"], VersionOverrideWheres(
            "    <PackageReference Update=\"Sy11a.Analyzers\" VersionOverride=\"0.1.0\" Condition=\"false\" />",
            "    <PackageReference Update=\"Sy11a.Analyzers\">",
            "      <VersionOverride>",
            "        0.1.0",
            "      </VersionOverride>",
            "    </PackageReference>"));
    }

    // V1 (#1246): an open tag is followed to its '>' however many lines it runs; base gave up after 64 lines (1:1).
    [Fact]
    public void APackageReferenceOpenTagOverSeventyLines_IsLocatedAtItsOpenLine()
    {
        string[] attributes = [.. Enumerable.Range(0, 68).Select(static i => string.Create(CultureInfo.InvariantCulture, $"      A{i}=\"x\""))];

        Assert.Equal("Directory.Build.props:3:5-72", VersionOverrideWhere(
            ["    <PackageReference Include=\"Sy11a.Analyzers\"", .. attributes, "      VersionOverride=\"0.1.0\" />"]));
    }

    // V2 (#1246): a <VersionOverride> child after the '>' on the open tag's line, the close tag on a later line, is read.
    [Fact]
    public void AVersionOverrideChildAfterTheOpenTagOnItsLine_IsLocatedAtTheOpenLine()
    {
        Assert.Equal("Directory.Build.props:3:5", VersionOverrideWhere(
            "    <PackageReference Include=\"Sy11a.Analyzers\"><VersionOverride>0.1.0</VersionOverride>",
            "    </PackageReference>"));
    }

    // V3, V4 (#1246): attribute-like text inside another attribute's quoted value is not the attribute.
    [Theory]
    [InlineData("    <PackageReference Condition=\" VersionOverride='' \" Include=\"Sy11a.Analyzers\" VersionOverride=\"0.1.0\" />")]
    [InlineData("    <PackageReference Label=\" Include='Other' \" Include=\"Sy11a.Analyzers\" VersionOverride=\"0.1.0\" />")]
    public void AnAttributeLookAlikeInsideAQuotedValue_LeavesTheRealAttributeLocated(string line) =>
        Assert.Equal("Directory.Build.props:3:5", VersionOverrideWhere(line));

    // V5 (#1246): an open tag that never ends stops at the next element's '<', so it is not joined with the next
    // PackageReference's attributes; base read line 4's VersionOverride into line 3's tag and anchored line 3.
    [Fact]
    public void AnUnendedOpenTag_IsNotJoinedWithTheNextElement_TheRealElementAfterItIsLocated()
    {
        // Since fba939c1 the other package's line 4 anchors too; line 3 still does not.
        Assert.Equal(["Directory.Build.props:4:5", "Directory.Build.props:5:5"], VersionOverrideWheres(
            "    <PackageReference Include=\"Sy11a.Analyzers\"",
            "    <PackageReference Include=\"X\" VersionOverride=\"1\" />",
            "    <PackageReference Include=\"Sy11a.Analyzers\" VersionOverride=\"0.1.0\" />"));
    }

    // #1283 single pass: every PackageReference of one line is read, the overridden one the last of fifty.
    [Fact]
    public void FiftyPackageReferencesOnOneLine_TheOverriddenLastOne_IsLocatedAtThatLine()
    {
        string others = string.Concat(Enumerable.Range(0, 49).Select(static i => string.Create(CultureInfo.InvariantCulture, $"<PackageReference Include=\"Pkg{i}\" />")));

        string line = "    " + others + "<PackageReference Include=\"Sy11a.Analyzers\" VersionOverride=\"0.1.0\" />";

        Assert.Equal(At("Directory.Build.props", 4, ColumnOf(line, "<PackageReference Include=\"Sy11a")), VersionOverrideWhere("    <PackageReference Include=\"X\" />", line));
    }

    // #1283: elements with children on one line - the overridden one between two others - are each read as their own.
    [Fact]
    public void PackageReferencesWithChildrenOnOneLine_TheMiddleOneWithAVersionOverrideChild_IsLocatedAtThatLine()
    {
        const string line = "    <PackageReference Include=\"A\"><Version>1.0.0</Version></PackageReference>"
            + "<PackageReference Include=\"Sy11a.Analyzers\"><VersionOverride>0.1.0</VersionOverride></PackageReference>"
            + "<PackageReference Include=\"B\" />";

        Assert.Equal(At("Directory.Build.props", 3, ColumnOf(line, "<PackageReference Include=\"Sy11a")), VersionOverrideWhere(line));
    }

    // #1283: on one line, the override of another package is not read into the Sy11a.Analyzers element before it; since
    // fba939c1 it anchors at its own element's column (every spelled VersionOverride anchors), not at the analyzers'.
    [Theory]
    [InlineData("    <PackageReference Include=\"Sy11a.Analyzers\" /><PackageReference Include=\"X\" VersionOverride=\"1\" />")]
    [InlineData("    <PackageReference Include=\"Sy11a.Analyzers\"></PackageReference><PackageReference Include=\"X\"><VersionOverride>1</VersionOverride></PackageReference>")]
    public void AnotherPackagesOverrideOnTheSameLine_IsNotTheAnalyzersOverride_AnchorsAtItsOwnElement(string line) =>
        Assert.Equal(At("Directory.Build.props", 3, ColumnOf(line, "<PackageReference Include=\"X\"")), VersionOverrideWhere(line));

    // #1283, since fba939c1 a range: a <VersionOverride> child whose text stands on a line of its own anchors from the
    // PackageReference's open line to the child's closing line, so its text line is inside.
    [Fact]
    public void AVersionOverrideChildOverSeveralLines_IsARangeOverItsText()
    {
        Assert.Equal("Directory.Build.props:3:5-6", VersionOverrideWhere(
            "    <PackageReference Include=\"Sy11a.Analyzers\">",
            "      <VersionOverride>",
            "        0.1.0",
            "      </VersionOverride>",
            "    </PackageReference>"));
    }

    // #1283, since fba939c1 a range: a child text that itself runs over the line break is covered from the
    // PackageReference's open line to the line the child closes on.
    [Fact]
    public void AVersionOverrideChildTextOverTheLineBreak_IsARangeOverTheBreak()
    {
        Assert.Equal("Directory.Build.props:3:5-5", VersionOverrideWhere(
            "    <PackageReference Include=\"Sy11a.Analyzers\">",
            "      <VersionOverride>0.1",
            ".0</VersionOverride>",
            "    </PackageReference>"));
    }

    // Pin (#1283): a child on one line of its own, the text beside its open tag, keeps the PackageReference's line.
    [Fact]
    public void AVersionOverrideChildOnOneLine_IsLocatedAtThePackageReference()
    {
        Assert.Equal("Directory.Build.props:3:5-4", VersionOverrideWhere(
            "    <PackageReference Include=\"Sy11a.Analyzers\">",
            "      <VersionOverride>0.1.0</VersionOverride>",
            "    </PackageReference>"));
    }

    // Since fba939c1 another package's VersionOverride anchors too (no package-name judgement); the unended tag still is
    // not joined with it, so the anchor is the other element's line, not line 3.
    [Fact]
    public void AnUnendedOpenTag_FollowedOnlyByAnotherPackagesOverride_AnchorsAtThatElement()
    {
        Assert.Equal("Directory.Build.props:4:5", VersionOverrideWhere(
            "    <PackageReference Include=\"Sy11a.Analyzers\"",
            "    <PackageReference Include=\"X\" VersionOverride=\"1\" />"));
    }

    // V6 (#1246), linearity guard: 10,000 open tags that never end each stop at the next one's '<', so the walk stays
    // linear and the overridden element after them is still located.
    [Fact]
    public void TenThousandUnendedOpenTags_TheOverriddenOneAfterThem_IsLocated()
    {
        const int count = 10_000;
        string[] unended = [.. Enumerable.Range(0, count).Select(static i => string.Create(CultureInfo.InvariantCulture, $"    <PackageReference Include=\"Pkg{i}\""))];

        Assert.Equal(At("Directory.Build.props", 3 + count, 5), VersionOverrideWhere(
            [.. unended, "    <PackageReference Include=\"Sy11a.Analyzers\" VersionOverride=\"0.1.0\" />"]));
    }

    // Fails on b52bbfad: only the first element of the line was read, and its "false" hid the "true" after it.
    [Fact]
    public void ACentralOverrideSwitchedBackOnLaterOnItsLine_IsLocatedAtThatLine()
    {
        _ = _repo.WriteSource("Directory.Packages.props",
            "<Project>",
            "  <PropertyGroup>",
            "    <CentralPackageVersionOverrideEnabled>false</CentralPackageVersionOverrideEnabled>"
                + "<CentralPackageVersionOverrideEnabled>true</CentralPackageVersionOverrideEnabled>",
            "  </PropertyGroup>",
            "</Project>");

        Finding finding = Assert.Single(Of("SY-VERSIONOVERRIDE", p => p with
        {
            Properties = new Dictionary<string, string>(p.Properties, StringComparer.OrdinalIgnoreCase)
            {
                ["ManagePackageVersionsCentrally"] = "true",
            },
        }));

        Assert.Equal("Directory.Packages.props:3:5", FindingFormat.Where(finding));
    }

    // The SY-VERSIONOVERRIDE finding of a consumer that manages versions centrally, with the given
    // Directory.Packages.props property-group lines.
    private IReadOnlyList<Finding> CentralOverride(params string[] lines)
    {
        _ = _repo.WriteSource("Directory.Packages.props", PropsWith(lines));
        return Of("SY-VERSIONOVERRIDE", p => p with
        {
            Properties = new Dictionary<string, string>(p.Properties, StringComparer.OrdinalIgnoreCase)
            {
                ["ManagePackageVersionsCentrally"] = "true",
            },
        });
    }

    // Fails on 6652258a (M2): the element read as the locking "false" while MSBuild's value is the raw
    // "fa<![CDATA[ls]]>e", which leaves the override on; the finding fell back to the project file.
    [Fact]
    public void ACentralOverrideSpelledTextThenCdata_IsLocatedAtThatLine()
    {
        Finding finding = Assert.Single(CentralOverride(
            "    <CentralPackageVersionOverrideEnabled>fa<![CDATA[ls]]>e</CentralPackageVersionOverrideEnabled>"));

        Assert.Equal("Directory.Packages.props:3:5", FindingFormat.Where(finding));
    }

    // Fails on 6652258a (M1): the element after the processing instruction was not indexed.
    [Fact]
    public void ACentralOverrideAfterAProcessingInstruction_IsLocatedAtThatLine()
    {
        Finding finding = Assert.Single(CentralOverride(
            "    <G><?pi <!-- ?></G>",
            "    <CentralPackageVersionOverrideEnabled>true</CentralPackageVersionOverrideEnabled>",
            "    <X a=\"-->\" />"));

        Assert.Equal("Directory.Packages.props:4:5", FindingFormat.Where(finding));
    }

    // ---- round 2: xml:space, padding, NoWarn ids split by markup ----

    private static readonly string[] _preservingFile =
    [
        "<Project xml:space=\"preserve\"",
        "><PropertyGroup",
        "><EnforceCodeStyleInBuild><![CDATA[tr]]> <![CDATA[ue]]></EnforceCodeStyleInBuild",
        "><CentralPackageVersionOverrideEnabled><![CDATA[fal]]> <![CDATA[se]]></CentralPackageVersionOverrideEnabled",
        "></PropertyGroup",
        "></Project>",
    ];

    // Fails on d8a8b81b (R1): MSBuild's value is "tr ue" (measured: xml:space="preserve" keeps the whitespace node);
    // the reader dropped it, read "true" and the finding fell back to the project file.
    [Fact]
    public void ASafeValueSplitByPreservedWhitespace_IsLocatedAtItsElement()
    {
        Finding finding = Assert.Single(RecordingFile("EnforceCodeStyleInBuild", "tr ue", _preservingFile));

        Assert.Equal("Directory.Build.props:3:2", FindingFormat.Where(finding));
    }

    // Fails on d8a8b81b (R1): MSBuild's value is "fal se", which leaves the override on.
    [Fact]
    public void ACentralLockSplitByPreservedWhitespace_IsLocatedAtThatLine()
    {
        Finding finding = Assert.Single(CentralOverrideFile(_preservingFile));

        Assert.Equal("Directory.Packages.props:4:5", FindingFormat.Where(finding));
    }

    // Fails on d8a8b81b (R1): "tr<!-- --> <!-- -->ue" is "tr ue" to MSBuild under xml:space="preserve" (measured).
    [Fact]
    public void ASafeValueSplitByCommentsAndPreservedWhitespace_IsLocatedAtItsElement()
    {
        Finding finding = Assert.Single(RecordingFile("EnforceCodeStyleInBuild", "tr ue",
        [
            "<Project xml:space=\"preserve\">",
            "  <PropertyGroup>",
            "    <EnforceCodeStyleInBuild>tr<!-- --> <!-- -->ue</EnforceCodeStyleInBuild>",
            "  </PropertyGroup>",
            "</Project>",
        ]));

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    // Flipped by #1246 ruling 3: MSBuild keeps the padding (" true ", "\n  true\n", "&#32;true", "&#160;true"; measured) and
    // compares it untrimmed, as the recorder now keeps it, so a padded safe value is not safe and its element is the
    // location (on 1:1 before, when the recorder trimmed and the scan placed only the recorder's unsafe values).
    [Theory]
    [InlineData("    <EnforceCodeStyleInBuild> true </EnforceCodeStyleInBuild>")]
    [InlineData("    <EnforceCodeStyleInBuild>&#32;true</EnforceCodeStyleInBuild>")]
    [InlineData("    <EnforceCodeStyleInBuild>&#160;true</EnforceCodeStyleInBuild>")]
    public void APaddedSafeValue_IsLocatedAtItsElement(string line)
    {
        Finding finding = Assert.Single(Recording("EnforceCodeStyleInBuild", "false", line));

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    // Flipped by #1246 ruling 3: the value over the lines is "\n      true\n    " to MSBuild, untrimmed, so not the safe true.
    [Fact]
    public void ASafeValueOverTheLines_IsLocatedAtItsElement()
    {
        Finding finding = Assert.Single(Recording("EnforceCodeStyleInBuild", "false",
            "    <EnforceCodeStyleInBuild>", "      true", "    </EnforceCodeStyleInBuild>"));

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    // Flipped by #1246 ruling 3 (U5): only an exact "false" locks the central version, as MSBuild compares it untrimmed;
    // a padded false leaves the override on, so its element is the location (1:1 before).
    [Theory]
    [InlineData("    <CentralPackageVersionOverrideEnabled> false </CentralPackageVersionOverrideEnabled>")]
    [InlineData("    <CentralPackageVersionOverrideEnabled>&#32;false</CentralPackageVersionOverrideEnabled>")]
    public void APaddedCentralLock_IsLocatedAtItsElement(string line)
    {
        Finding finding = Assert.Single(CentralOverride(line));

        Assert.Equal("Directory.Packages.props:3:5", FindingFormat.Where(finding));
    }

    // U5 (#1246 ruling 3): a recorded " false " is not the locking value, so the open override is a finding; the recorder
    // trimmed it to "false" before, and the override went unreported.
    [Fact]
    public void ARecordedPaddedCentralLock_IsAFindingAtItsElement()
    {
        _ = _repo.WriteSource("Directory.Packages.props",
            PropsWith("    <CentralPackageVersionOverrideEnabled> false </CentralPackageVersionOverrideEnabled>"));

        Finding finding = Assert.Single(Of("SY-VERSIONOVERRIDE", p => p with
        {
            Properties = new Dictionary<string, string>(p.Properties, StringComparer.OrdinalIgnoreCase)
            {
                ["ManagePackageVersionsCentrally"] = "true",
                ["CentralPackageVersionOverrideEnabled"] = " false ",
            },
        }));

        Assert.Equal("Directory.Packages.props:3:5", FindingFormat.Where(finding));
        Assert.Equal(
            "ManagePackageVersionsCentrally=true allows VersionOverride on a PackageReference; set CentralPackageVersionOverrideEnabled=false to lock the central version",
            finding.Message);
    }

    // Pin: a padded "false" weakens (its recorded form is "false").
    [Theory]
    [InlineData("    <RunAnalyzers> false </RunAnalyzers>")]
    [InlineData("    <RunAnalyzers>&#32;false</RunAnalyzers>")]
    public void APaddedWeakeningValue_IsStillLocatedAtItsElement(string line)
    {
        Finding finding = Assert.Single(RunAnalyzersFalse(line));

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    [Fact]
    public void AWeakeningValueOverTheLines_IsStillLocatedAtItsElement()
    {
        Finding finding = Assert.Single(RunAnalyzersFalse("    <RunAnalyzers>", "      false", "    </RunAnalyzers>"));

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    // Fails on d8a8b81b (R3): MSBuild's value is CA1031 (measured: "CA10<!-- x -->31" and "<![CDATA[CA10]]>31" in
    // their own elements); the line search could not place the id and the finding fell back to the project file.
    [Theory]
    [InlineData("    <NoWarn>CA10<!-- x -->31</NoWarn>")]
    [InlineData("    <NoWarn><![CDATA[CA10]]>31</NoWarn>")]
    public void ANoWarnIdSplitByMarkup_IsLocatedAtItsElement(string line)
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(line));

        Finding finding = Assert.Single(Of("SY-NOWARN", p => p with { NoWarn = ["CA1031"] }));

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    private IReadOnlyList<Finding> CentralOverrideFile(string[] lines)
    {
        _ = _repo.WriteSource("Directory.Packages.props", lines);
        return Of("SY-VERSIONOVERRIDE", p => p with
        {
            Properties = new Dictionary<string, string>(p.Properties, StringComparer.OrdinalIgnoreCase)
            {
                ["ManagePackageVersionsCentrally"] = "true",
            },
        });
    }

    // ---- round 4: NoWarn elements whose value is unknown ----

    private IReadOnlyList<string> NoWarnWhere(string[] file, params string[] ids)
    {
        _ = _repo.WriteSource("Directory.Build.props", file);
        return
        [
            .. Of("SY-NOWARN", p => p with { NoWarn = ids })
                .Select(f => f.Message + " @ " + FindingFormat.Where(f))
                .Order(StringComparer.Ordinal),
        ];
    }

    // Fails on 5d97b1e3 (F1): MSBuild's value is "CA1031;CA2007" (measured); the comment mentions xml:space, so the
    // whitespace-only node between the comments leaves the value unknown and the split CA1031 fell back to the project
    // file. It is placed at the element now; CA2007 stays where the line search places it.
    [Fact]
    public void ANoWarnWhoseValueIsUnknown_TakesTheSplitIdAtItsElement()
    {
        const string line = "<Project><!-- xml:space --><PropertyGroup><NoWarn>CA10<!--x-->31;<!--y--> <!--z-->CA2007</NoWarn>"
            + "</PropertyGroup></Project>";

        Assert.Equal(
            [
                "CA1031 is listed in NoWarn @ " + At("Directory.Build.props", 1, ColumnOf(line, "<NoWarn>")),
                "CA2007 is listed in NoWarn @ " + At("Directory.Build.props", 1, ColumnOf(line, "CA2007")),
            ],
            NoWarnWhere([line], "CA1031", "CA2007"));
    }

    // Each NoWarn element whose value is unknown is a possible source: the unplaced id is placed at each. The
    // xml:space in the Project's open tag leaves both values unknown (#1246: only an open tag spells the attribute).
    // Since #1283 an element of unknown value is no proof the file sets the id: no element of known value lists it and
    // no line holds it, so it is also reported at the project file, said to be set outside.
    [Fact]
    public void TwoNoWarnsWhoseValuesAreUnknown_EachTakesTheUnplacedId()
    {
        Assert.Equal(
            [
                "CA1031 is listed in NoWarn" + FindingFormat.OutsideSuffix + " @ src/App/App.csproj:1:1",
                "CA1031 is listed in NoWarn @ Directory.Build.props:3:5",
                "CA1031 is listed in NoWarn @ Directory.Build.props:4:5",
            ],
            NoWarnWhere(
                [
                    "<Project xml:space=\"preserve\">",
                    "  <PropertyGroup>",
                    "    <NoWarn>CA10<!--x-->31;<!--y--> <!--z--></NoWarn>",
                    "    <NoWarn>$(NoWarn);<!--y--> <!--z--></NoWarn>",
                    "  </PropertyGroup>",
                    "</Project>",
                ],
                "CA1031"));
    }

    // Fails on 52bed11c (#1246): xml:space in a comment is no attribute and keeps no whitespace, so both values are
    // known; the split id is placed at the one element that holds it, the second element (no CA1031) is no source.
    [Fact]
    public void XmlSpaceInACommentOnly_LeavesTheValuesKnown_TheSplitIdTakesItsOwnElement()
    {
        Assert.Equal(
            ["CA1031 is listed in NoWarn @ Directory.Build.props:4:5"],
            NoWarnWhere(PropsWith(
                "    <!-- xml:space -->",
                "    <NoWarn>CA10<!--x-->31;<!--y--> <!--z--></NoWarn>",
                "    <NoWarn>$(NoWarn);<!--y--> <!--z--></NoWarn>"), "CA1031"));
    }

    // Fails on 52bed11c (#1246): an id that only a comment in the element names is no line-search hit; MSBuild's value
    // ("$(NoWarn) ") does not hold it, so the finding is not placed at that line: no build file of the repository sets
    // the id, and the finding falls back to the project file, said to be set outside.
    [Fact]
    public void AnIdNamedOnlyInACommentOfTheNoWarn_IsNotALineSearchHit()
    {
        Assert.Equal(
            ["CA1031 is listed in NoWarn" + FindingFormat.OutsideSuffix + " @ src/App/App.csproj:1:1"],
            NoWarnWhere(PropsWith("    <NoWarn>$(NoWarn) <!-- CA1031 --></NoWarn>"), "CA1031"));
    }

    // Pin (F2): a value listing the split id twice is one finding (one AddFinding per id and element).
    [Fact]
    public void ANoWarnListingASplitIdTwice_IsOneFinding()
    {
        Assert.Equal(
            ["CA1031 is listed in NoWarn @ Directory.Build.props:3:5"],
            NoWarnWhere(PropsWith("    <NoWarn>CA10<!--x-->31;ca10<!--y-->31</NoWarn>"), "CA1031"));
    }
}
