using Sy11a.Gate;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// SY-BUILDPROP for a repository nuget.config: the package sources must be exactly nuget.org and the Sy11a GitHub feed
/// after a <c>&lt;clear /&gt;</c>, and the trusted analyzer ids may be mapped only to their own feed.
/// </summary>
public sealed class NuGetConfigTests : IDisposable
{
    private const string Rule = "SY-BUILDPROP";
    private const string NuGetOrg = "https://api.nuget.org/v3/index.json";
    private const string GitHub = "https://nuget.pkg.github.com/sy11a/index.json";
    private const string NotKnown = "is not a known source";
    private const string NoClear = "packageSources has no <clear />";

    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private static string[] Sources(params string[] adds)
    {
        return
        [
            "  <packageSources>",
            "    <clear />",
            .. adds,
            "  </packageSources>",
        ];
    }

    private static string[] StandardSources()
    {
        return Sources(
            $"    <add key=\"nuget.org\" value=\"{NuGetOrg}\" protocolVersion=\"3\" />",
            $"    <add key=\"github\" value=\"{GitHub}\" protocolVersion=\"3\" />");
    }

    private static string[] Mapped(params string[][] packageSources)
    {
        return
        [
            "  <packageSourceMapping>",
            .. packageSources.SelectMany(s => s),
            "  </packageSourceMapping>",
        ];
    }

    private static string[] MappedKey(string key, params string[] patterns)
    {
        return
        [
            $"    <packageSource key=\"{key}\">",
            .. patterns.Select(p => $"      <package pattern=\"{p}\" />"),
            "    </packageSource>",
        ];
    }

    private static string[] Config(params string[][] parts)
    {
        return
        [
            "<configuration>",
            .. parts.SelectMany(p => p),
            "</configuration>",
        ];
    }

    private static string[] Raw(params string[] lines) => lines;

    private string[] Write(string path, params string[][] parts)
    {
        string[] lines = Config(parts);
        _ = _repo.WriteSource(path, lines);
        return lines;
    }

    private List<Finding> Scan()
    {
        _ = _repo.AddScanned("App", "net10.0", p => p with { ProjectPath = _repo.FullPath("src/App/App.csproj") });
        return [.. _repo.Build().Findings.Where(f => string.Equals(f.RuleId, Rule, StringComparison.Ordinal))];
    }

    /// <summary>
    /// The 1-based line of the first line holding <paramref name="marker"/> (after <paramref name="after"/> lines) and the
    /// 1-based column of <paramref name="token"/> on it.
    /// </summary>
    private static (int Line, int Column) Locate(string[] lines, string marker, string token, int after = 0)
    {
        for (int i = after; i < lines.Length; i++)
        {
            if (lines[i].Contains(marker, StringComparison.Ordinal))
            {
                return (i + 1, lines[i].IndexOf(token, StringComparison.Ordinal) + 1);
            }
        }

        throw new InvalidOperationException($"no line holds {marker}");
    }

    private static Finding AssertSingleAt(List<Finding> findings, string path, (int Line, int Column) at, string fragment)
    {
        Finding finding = Assert.Single(findings);
        Assert.Equal(path, finding.Path);
        Assert.Equal(at.Line, finding.StartLine);
        Assert.Equal(at.Column, finding.StartColumn);
        Assert.Contains(fragment, finding.Message, StringComparison.Ordinal);
        return finding;
    }

    /// <summary>
    /// Every finding sits at the one position (a pattern that routes several trusted ids reports once per id).
    /// </summary>
    private static void AssertAllAt(List<Finding> findings, string path, (int Line, int Column) at, string fragment)
    {
        Assert.NotEmpty(findings);
        Assert.All(findings, f =>
        {
            Assert.Equal(path, f.Path);
            Assert.Equal(at.Line, f.StartLine);
            Assert.Equal(at.Column, f.StartColumn);
        });
        Assert.Contains(findings, f => f.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase));
    }

    // ---- sources ----

    [Fact]
    public void TheConsumerConfig_IsNotAFinding()
    {
        _ = Write("nuget.config", StandardSources(), Mapped(MappedKey("nuget.org", "*"), MappedKey("github", "Sy11a.*")));

        Assert.Empty(Scan());
    }

    [Fact]
    public void TheConsumerConfigWithTheSourcesListedInTheOtherOrder_IsNotAFinding()
    {
        _ = Write(
            "NuGet.Config",
            Sources(
                $"    <add key=\"github\" value=\"{GitHub}\" />",
                $"    <add key=\"nuget.org\" value=\"{NuGetOrg}\" />"),
            Mapped(MappedKey("github", "Sy11a.*"), MappedKey("nuget.org", "*")));

        Assert.Empty(Scan());
    }

    [Theory]
    [InlineData("/var/feed")]
    [InlineData("file:///var/feed")]
    [InlineData(@"\\server\share")]
    [InlineData("../feed")]
    [InlineData("https://example.test/index.json")]
    [InlineData("https://api.nuget.org/v3/index.json/")]
    [InlineData("")]
    public void AnUnknownSource_IsBuildPropAtTheValue(string value)
    {
        string[] lines = Write("nuget.config", Sources(
            $"    <add key=\"nuget.org\" value=\"{NuGetOrg}\" />",
            $"    <add key=\"other\" value=\"{value}\" />"));

        _ = AssertSingleAt(Scan(), "nuget.config", Locate(lines, "key=\"other\"", "value="), NotKnown);
    }

    [Fact]
    public void AnUnknownSource_NamesTheKeyAndTheValue()
    {
        _ = Write("nuget.config", Sources("    <add key=\"mirror\" value=\"https://example.test/index.json\" />"));

        Finding finding = Assert.Single(Scan());

        Assert.Equal(
            $"package source \"mirror\" (https://example.test/index.json) is not a known source; only {NuGetOrg} and {GitHub} are allowed",
            finding.Message);
    }

    [Theory]
    [InlineData("HTTPS://API.NUGET.ORG/V3/INDEX.JSON")]
    [InlineData("  https://api.nuget.org/v3/index.json  ")]
    [InlineData("https://NuGet.Pkg.GitHub.com/SY11A/index.json")]
    public void ADifferentCasingOrPaddingOfAKnownUrl_IsNotAFinding(string value)
    {
        _ = Write("nuget.config", Sources($"    <add key=\"feed\" value=\"{value}\" />"));

        Assert.Empty(Scan());
    }

    [Fact]
    public void PackageSourcesWithoutClear_IsBuildPropAtThePackageSourcesElement()
    {
        string[] lines = Write(
            "nuget.config",
            Raw(
                "  <packageSources>",
                $"    <add key=\"nuget.org\" value=\"{NuGetOrg}\" />",
                "  </packageSources>"));

        // an element is located at its name, one column after the '<'
        (int line, int column) = Locate(lines, "<packageSources>", "<packageSources");
        _ = AssertSingleAt(Scan(), "nuget.config", (line, column + 1), NoClear);
    }

    [Fact]
    public void NoPackageSourcesElement_IsBuildPropAtLineOneColumnOne()
    {
        _ = Write("nuget.config", Raw("  <config>", "    <add key=\"signatureValidationMode\" value=\"require\" />", "  </config>"));

        _ = AssertSingleAt(Scan(), "nuget.config", (1, 1), NoClear);
    }

    [Fact]
    public void ANestedConfigWithoutClear_IsBuildPropAtItsOwnPath()
    {
        _ = Write("nuget.config", StandardSources());
        string[] lines = Write(
            "sub/nuget.config",
            Raw(
                "  <packageSources>",
                $"    <add key=\"nuget.org\" value=\"{NuGetOrg}\" />",
                "  </packageSources>"));

        (int line, int column) = Locate(lines, "<packageSources>", "<packageSources");
        _ = AssertSingleAt(Scan(), "sub/nuget.config", (line, column + 1), NoClear);
    }

    [Fact]
    public void ANestedConfigWithAnUnknownSource_IsBuildPropAtItsOwnPath()
    {
        _ = Write("nuget.config", StandardSources());
        string[] lines = Write("sub/nuget.config", Sources("    <add key=\"feed\" value=\"../feed\" />"));

        _ = AssertSingleAt(Scan(), "sub/nuget.config", Locate(lines, "key=\"feed\"", "value="), NotKnown);
    }

    // ---- source mapping ----

    [Fact]
    public void NoMapping_IsNotAFinding()
    {
        _ = Write("nuget.config", StandardSources());

        Assert.Empty(Scan());
    }

    [Fact]
    public void AMappingWithNoPatternThatMatchesATrustedId_IsNotAFinding()
    {
        _ = Write("nuget.config", StandardSources(), Mapped(MappedKey("github", "Contoso.*")));

        Assert.Empty(Scan());
    }

    [Fact]
    public void TheExactIdMappedToNuGetOrg_BeatsThePrefixAndIsBuildPropAtThePattern()
    {
        string[] lines = Write(
            "nuget.config",
            StandardSources(),
            Mapped(MappedKey("nuget.org", "*", "Sy11a.Analyzers"), MappedKey("github", "Sy11a.*")));

        _ = AssertSingleAt(
            Scan(),
            "nuget.config",
            Locate(lines, "Sy11a.Analyzers", "pattern="),
            $"pattern \"Sy11a.Analyzers\" under source \"nuget.org\" routes the trusted analyzer sy11a.analyzers to {NuGetOrg}; it may come only from {GitHub}");
    }

    [Fact]
    public void AMeziantouPrefixMappedToGitHub_IsBuildPropAtThePattern()
    {
        string[] lines = Write(
            "nuget.config",
            StandardSources(),
            Mapped(MappedKey("nuget.org", "*"), MappedKey("github", "Sy11a.*", "Meziantou.*")));

        AssertAllAt(Scan(), "nuget.config", Locate(lines, "Meziantou.*", "pattern="), $"it may come only from {NuGetOrg}");
    }

    [Fact]
    public void AStarMappedToGitHub_IsBuildPropAtThePatternForTheIdsNothingMoreSpecificCovers()
    {
        string[] lines = Write("nuget.config", StandardSources(), Mapped(MappedKey("github", "*")));

        List<Finding> findings = Scan();

        AssertAllAt(findings, "nuget.config", Locate(lines, "pattern=\"*\"", "pattern="), $"it may come only from {NuGetOrg}");
        Assert.DoesNotContain(findings, f => f.Message.Contains("trusted analyzer sy11a.analyzers", StringComparison.Ordinal));
    }

    [Fact]
    public void AStarToNuGetOrgWithTheSy11aPrefixToGitHub_IsNotAFinding()
    {
        _ = Write("nuget.config", StandardSources(), Mapped(MappedKey("github", "Sy11a.*"), MappedKey("nuget.org", "*")));

        Assert.Empty(Scan());
    }

    [Fact]
    public void TheSy11aIdMappedOnlyByAStarToNuGetOrg_IsBuildPropAtTheStar()
    {
        string[] lines = Write("nuget.config", StandardSources(), Mapped(MappedKey("nuget.org", "*")));

        _ = AssertSingleAt(
            Scan(),
            "nuget.config",
            Locate(lines, "pattern=\"*\"", "pattern="),
            $"pattern \"*\" under source \"nuget.org\" routes the trusted analyzer sy11a.analyzers to {NuGetOrg}; it may come only from {GitHub}");
    }

    [Fact]
    public void ALongerPrefixBeatsAShorterOne_SoTheShortOneToGitHubIsNotAFinding()
    {
        _ = Write(
            "nuget.config",
            StandardSources(),
            Mapped(MappedKey("nuget.org", "*", "Sy11.*"), MappedKey("github", "Sy11a.*")));

        Assert.Empty(Scan());
    }

    [Fact]
    public void ALongerPrefixToNuGetOrgBeatsTheSy11aPrefixToGitHub()
    {
        string[] lines = Write(
            "nuget.config",
            StandardSources(),
            Mapped(MappedKey("nuget.org", "*", "Sy11a.Ana*"), MappedKey("github", "Sy11a.*")));

        _ = AssertSingleAt(Scan(), "nuget.config", Locate(lines, "Sy11a.Ana*", "pattern="), "routes the trusted analyzer sy11a.analyzers");
    }

    [Fact]
    public void TheSameWinningPatternUnderTwoKeys_IsBuildPropAtTheNonCanonicalOneOnly()
    {
        string[] lines = Write(
            "nuget.config",
            StandardSources(),
            Mapped(
                MappedKey("nuget.org", "*", "Meziantou.*"),
                MappedKey("github", "Sy11a.*", "Meziantou.*")));

        // the nuget.org copy comes first; the finding belongs to the github one
        (int line, _) = Locate(lines, "<packageSource key=\"github\">", "key=");

        AssertAllAt(Scan(), "nuget.config", Locate(lines, "Meziantou.*", "pattern=", after: line), "under source \"github\"");
    }

    [Fact]
    public void AMappingKeyWithNoAdd_IsBuildPropAtThePatternAsAnUnresolvedSource()
    {
        string[] lines = Write(
            "nuget.config",
            StandardSources(),
            Mapped(MappedKey("nuget.org", "*"), MappedKey("github", "Sy11a.*"), MappedKey("mirror", "Meziantou.*")));

        AssertAllAt(Scan(), "nuget.config", Locate(lines, "Meziantou.*", "pattern="), "routes the trusted analyzer meziantou.analyzer to an unresolved source");
    }

    [Fact]
    public void ADuplicateAddWithAnotherUrl_IsAnUnknownSourceAndBreaksTheMapping()
    {
        string[] lines = Write(
            "nuget.config",
            Sources(
                $"    <add key=\"nuget.org\" value=\"{NuGetOrg}\" />",
                $"    <add key=\"github\" value=\"{GitHub}\" />",
                "    <add key=\"github\" value=\"https://example.test/index.json\" />"),
            Mapped(MappedKey("nuget.org", "*"), MappedKey("github", "Sy11a.*")));

        List<Finding> findings = Scan();

        Assert.Equal(2, findings.Count);
        (int sourceLine, int sourceColumn) = Locate(lines, "example.test", "value=");
        Finding source = Assert.Single(findings, f => f.Message.Contains(NotKnown, StringComparison.Ordinal));
        Assert.Equal((sourceLine, sourceColumn), (source.StartLine, source.StartColumn));
        (int patternLine, int patternColumn) = Locate(lines, "Sy11a.*", "pattern=");
        Finding mapping = Assert.Single(findings, f => f.Message.Contains("routes the trusted analyzer", StringComparison.Ordinal));
        Assert.Equal((patternLine, patternColumn), (mapping.StartLine, mapping.StartColumn));
        Assert.Contains("to https://example.test/index.json", mapping.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APatternInAnotherCase_StillMatches_AndIsNotAFindingWhenItRoutesToTheCanonicalSource()
    {
        _ = Write("nuget.config", StandardSources(), Mapped(MappedKey("nuget.org", "*"), MappedKey("github", "SY11A.*")));

        Assert.Empty(Scan());
    }

    [Fact]
    public void AnExactPatternInAnotherCase_StillBeatsThePrefix()
    {
        string[] lines = Write(
            "nuget.config",
            StandardSources(),
            Mapped(MappedKey("nuget.org", "*", "SY11A.ANALYZERS"), MappedKey("github", "Sy11a.*")));

        _ = AssertSingleAt(Scan(), "nuget.config", Locate(lines, "SY11A.ANALYZERS", "pattern="), "pattern \"SY11A.ANALYZERS\" under source \"nuget.org\"");
    }

    [Fact]
    public void ANestedConfigsMapping_IsCheckedInItsOwnFile()
    {
        _ = Write("nuget.config", StandardSources(), Mapped(MappedKey("nuget.org", "*"), MappedKey("github", "Sy11a.*")));
        string[] lines = Write("sub/nuget.config", StandardSources(), Mapped(MappedKey("github", "*")));

        AssertAllAt(Scan(), "sub/nuget.config", Locate(lines, "pattern=\"*\"", "pattern="), $"it may come only from {NuGetOrg}");
    }

    // ---- several sections and casing variants ----

    private static void AssertOneAt(List<Finding> findings, string path, (int Line, int Column) at, string fragment)
    {
        Finding finding = Assert.Single(findings, f => f.Message.Contains(fragment, StringComparison.Ordinal));
        Assert.Equal(path, finding.Path);
        Assert.Equal(at.Line, finding.StartLine);
        Assert.Equal(at.Column, finding.StartColumn);
    }

    /// <summary>
    /// The position of an element: its name, one column after the '&lt;'.
    /// </summary>
    private static (int Line, int Column) LocateElement(string[] lines, string tag, int after = 0)
    {
        (int line, int column) = Locate(lines, tag, tag, after);
        return (line, column + 1);
    }

    [Fact]
    public void ASecondPackageSourcesWithALocalPath_IsBuildPropForTheSectionAndForTheSource()
    {
        string[] lines = Write(
            "nuget.config",
            StandardSources(),
            Sources("    <add key=\"local\" value=\"/local/feed\" />"));

        List<Finding> findings = Scan();

        Assert.Equal(2, findings.Count);
        (int firstLine, _) = LocateElement(lines, "<packageSources>");
        AssertOneAt(findings, "nuget.config", LocateElement(lines, "<packageSources>", after: firstLine), "more than one <packageSources> section; keep one");
        AssertOneAt(findings, "nuget.config", Locate(lines, "key=\"local\"", "value="), NotKnown);
    }

    [Fact]
    public void APackageSourcesInAnotherCase_IsBuildPropAndItsClearDoesNotCount()
    {
        string[] lines = Write(
            "nuget.config",
            Raw(
                "  <PackageSources>",
                "    <clear/>",
                $"    <add key=\"nuget.org\" value=\"{NuGetOrg}\" />",
                $"    <add key=\"github\" value=\"{GitHub}\" />",
                "  </PackageSources>"));

        List<Finding> findings = Scan();

        Assert.Equal(2, findings.Count);
        (int, int) section = LocateElement(lines, "<PackageSources>");
        AssertOneAt(findings, "nuget.config", section, "<PackageSources> must be spelled packageSources; NuGet section names are case-sensitive");
        AssertOneAt(findings, "nuget.config", section, NoClear);
    }

    [Fact]
    public void ASecondPackageSourceMappingRoutingATrustedIdToGitHub_IsBuildPropForTheSectionAndForThePackage()
    {
        string[] lines = Write(
            "nuget.config",
            StandardSources(),
            Mapped(MappedKey("nuget.org", "*"), MappedKey("github", "Sy11a.*")),
            Mapped(MappedKey("github", "Meziantou.Analyzer")));

        List<Finding> findings = Scan();

        Assert.Equal(2, findings.Count);
        (int firstLine, _) = LocateElement(lines, "<packageSourceMapping>");
        AssertOneAt(findings, "nuget.config", LocateElement(lines, "<packageSourceMapping>", after: firstLine), "more than one <packageSourceMapping> section; keep one");
        AssertOneAt(
            findings,
            "nuget.config",
            Locate(lines, "Meziantou.Analyzer", "pattern="),
            $"pattern \"Meziantou.Analyzer\" under source \"github\" routes the trusted analyzer meziantou.analyzer to {GitHub}; it may come only from {NuGetOrg}");
    }

    [Fact]
    public void AnAddInAnotherCase_IsBuildPropForTheSpellingOnly()
    {
        string[] lines = Write(
            "nuget.config",
            Sources($"    <Add key=\"nuget.org\" value=\"{NuGetOrg}\" />"));

        _ = AssertSingleAt(Scan(), "nuget.config", LocateElement(lines, "<Add "), "<Add> must be spelled add; NuGet section names are case-sensitive");
    }

    [Fact]
    public void AValueAttributeInAnotherCase_IsBuildPropForTheSpellingAndForTheUnknownSource()
    {
        string[] lines = Write("nuget.config", Sources("    <add key=\"x\" Value=\"/local/feed\" />"));

        List<Finding> findings = Scan();

        Assert.Equal(2, findings.Count);
        (int, int) at = Locate(lines, "key=\"x\"", "Value=");
        AssertOneAt(findings, "nuget.config", at, "the attribute Value must be spelled value; NuGet section names are case-sensitive");
        AssertOneAt(findings, "nuget.config", at, NotKnown);
    }

    [Fact]
    public void APatternAttributeInAnotherCase_IsBuildPropForTheSpellingOnly()
    {
        string[] lines = Write(
            "nuget.config",
            StandardSources(),
            Mapped(
                Raw("    <packageSource key=\"nuget.org\">", "      <package Pattern=\"*\" />", "    </packageSource>"),
                MappedKey("github", "Sy11a.*")));

        _ = AssertSingleAt(
            Scan(),
            "nuget.config",
            Locate(lines, "Pattern=", "Pattern="),
            "the attribute Pattern must be spelled pattern; NuGet section names are case-sensitive");
    }

    [Fact]
    public void AClearInAnotherCase_IsBuildPropForTheSpellingAndForTheMissingClear()
    {
        string[] lines = Write(
            "nuget.config",
            Raw(
                "  <packageSources>",
                "    <Clear />",
                $"    <add key=\"nuget.org\" value=\"{NuGetOrg}\" />",
                "  </packageSources>"));

        List<Finding> findings = Scan();

        Assert.Equal(2, findings.Count);
        AssertOneAt(findings, "nuget.config", LocateElement(lines, "<Clear"), "<Clear> must be spelled clear; NuGet section names are case-sensitive");
        AssertOneAt(findings, "nuget.config", LocateElement(lines, "<packageSources>"), NoClear);
    }

    // ---- disabledPackageSources and <remove> ----

    private static string[] Disabled(params string[] entries)
    {
        return
        [
            "  <disabledPackageSources>",
            .. entries,
            "  </disabledPackageSources>",
        ];
    }

    [Fact]
    public void ADisabledKnownSource_IsBuildPropAtTheAddNamingTheKey()
    {
        string[] lines = Write("nuget.config", StandardSources(), Disabled("    <add key=\"nuget.org\" value=\"true\" />"));

        Finding finding = AssertSingleAt(
            Scan(),
            "nuget.config",
            LocateElement(lines, "<add key=\"nuget.org\" value=\"true\""),
            "\"nuget.org\"");
        Assert.Equal("disabledPackageSources disables \"nuget.org\"; the known sources must stay enabled", finding.Message);
    }

    [Theory]
    [InlineData("True ")]
    [InlineData("  TRUE")]
    [InlineData("true")]
    public void ADisabledSourceInAnotherCaseOrPadding_IsBuildProp(string value)
    {
        string[] lines = Write("nuget.config", StandardSources(), Disabled($"    <add key=\"github\" value=\"{value}\" />"));

        _ = AssertSingleAt(Scan(), "nuget.config", LocateElement(lines, $"<add key=\"github\" value=\"{value}\""), "\"github\"");
    }

    [Fact]
    public void ADisabledSourceWithValueFalse_IsNotAFinding()
    {
        _ = Write("nuget.config", StandardSources(), Disabled("    <add key=\"nuget.org\" value=\"false\" />"));

        Assert.Empty(Scan());
    }

    [Fact]
    public void AClearUnderDisabledPackageSources_IsNotAFinding()
    {
        _ = Write("nuget.config", StandardSources(), Disabled("    <clear />"));

        Assert.Empty(Scan());
    }

    [Fact]
    public void ASecondDisabledPackageSourcesSection_IsBuildPropForTheSectionAndForTheDisable()
    {
        string[] lines = Write(
            "nuget.config",
            StandardSources(),
            Disabled("    <clear />"),
            Disabled("    <add key=\"github\" value=\"true\" />"));

        List<Finding> findings = Scan();

        Assert.Equal(2, findings.Count);
        (int firstLine, _) = LocateElement(lines, "<disabledPackageSources>");
        AssertOneAt(
            findings,
            "nuget.config",
            LocateElement(lines, "<disabledPackageSources>", after: firstLine),
            "more than one <disabledPackageSources> section; keep one");
        AssertOneAt(findings, "nuget.config", LocateElement(lines, "<add key=\"github\" value=\"true\""), "disables \"github\"");
    }

    [Fact]
    public void ADisabledPackageSourcesInAnotherCase_IsBuildPropForTheSpellingAndForTheDisable()
    {
        string[] lines = Write(
            "nuget.config",
            StandardSources(),
            Raw(
                "  <DisabledPackageSources>",
                "    <add key=\"nuget.org\" value=\"true\" />",
                "  </DisabledPackageSources>"));

        List<Finding> findings = Scan();

        Assert.Equal(2, findings.Count);
        AssertOneAt(
            findings,
            "nuget.config",
            LocateElement(lines, "<DisabledPackageSources>"),
            "<DisabledPackageSources> must be spelled disabledPackageSources; NuGet section names are case-sensitive");
        AssertOneAt(findings, "nuget.config", LocateElement(lines, "<add key=\"nuget.org\" value=\"true\""), "disables \"nuget.org\"");
    }

    [Fact]
    public void ARemoveUnderPackageSources_IsBuildPropAtTheKeyNamingIt()
    {
        string[] lines = Write(
            "nuget.config",
            Sources(
                $"    <add key=\"nuget.org\" value=\"{NuGetOrg}\" />",
                $"    <add key=\"github\" value=\"{GitHub}\" />",
                "    <remove key=\"github\" />"));

        Finding finding = AssertSingleAt(Scan(), "nuget.config", Locate(lines, "<remove", "key="), "\"github\"");
        Assert.Equal("packageSources removes source \"github\"; the known sources must stay listed", finding.Message);
    }

    [Fact]
    public void ARemoveWithoutAKey_IsBuildPropAtTheElement()
    {
        string[] lines = Write(
            "nuget.config",
            Sources(
                $"    <add key=\"nuget.org\" value=\"{NuGetOrg}\" />",
                $"    <add key=\"github\" value=\"{GitHub}\" />",
                "    <remove />"));

        _ = AssertSingleAt(Scan(), "nuget.config", LocateElement(lines, "<remove"), "<remove> with no key");
    }

    [Fact]
    public void TheConsumerConfigWithAClearAndAnEmptyDisabledSection_IsNotAFinding()
    {
        _ = Write(
            "nuget.config",
            StandardSources(),
            Disabled(),
            Mapped(MappedKey("nuget.org", "*"), MappedKey("github", "Sy11a.*")));

        Assert.Empty(Scan());
    }
}
