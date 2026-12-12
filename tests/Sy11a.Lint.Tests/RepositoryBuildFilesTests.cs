using Sy11a.Gate;

namespace Sy11a.Lint.Tests;

/// <summary>
/// SY-BUILDPROP for what a repository's build files do to the gate: set the properties the gate records, import the
/// SDK a second time, swap the compiler, move the packages folder. Every tracked and untracked build file is read.
/// </summary>
public sealed class RepositoryBuildFilesTests : IDisposable
{
    private const string Rule = "SY-BUILDPROP";

    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private IReadOnlyList<Finding> Scan(bool selfPolicy = false)
    {
        _repo.SelfPolicy = selfPolicy;
        _ = _repo.AddScanned("App", "net10.0", p => p with { ProjectPath = _repo.FullPath("src/App/App.csproj") });
        return [.. _repo.Build().Findings.Where(f => string.Equals(f.RuleId, Rule, StringComparison.Ordinal))];
    }

    private static List<Finding> At(IReadOnlyList<Finding> findings, string path, int line)
    {
        List<Finding> matches = [.. findings.Where(f => string.Equals(f.Path, path, StringComparison.Ordinal) && f.StartLine == line)];
        return matches;
    }

    private static bool Names(IReadOnlyList<Finding> findings, string path, int line, string message) =>
        At(findings, path, line).Exists(f => string.Equals(f.Message, message, StringComparison.Ordinal));

    public static TheoryData<string> GateNames()
    {
        return
        [
            "Sy11aAnalyzersVersion",
            "Sy11aAuditedSdkVersion",
            "Sy11aAnalyzersPackageDir",
            "Sy11aProfileMode",
            "NuGetPackageRoot",
            "NETCoreSdkVersion",
            "NetCoreRoot",
            "RestorePackagesPath",
            "AfterMicrosoftNETSdkTargets",
            "BeforeMicrosoftNETSdkTargets",
            "CustomBeforeMicrosoftCommonTargets",
            "CustomAfterMicrosoftCommonTargets",
            "CustomBeforeDirectoryBuildTargets",
            "CustomAfterDirectoryBuildTargets",
            "CustomBeforeMicrosoftCommonProps",
            "CustomAfterMicrosoftCommonProps",
            "CustomAfterMicrosoftCommonCrossTargetingTargets",
            "TreatAsLocalProperty",
            "ErrorLog",
            "errorlog",
            "Sy11aLintRunDir",
            "CscToolPath",
            "CscToolExe",
            "CSharpCoreTargetsPath",
            "RoslynTargetsPath",
            "CodeAnalysisRuleSet",
        ];
    }

    // The scan names the gate property as a build property at line 3 of Directory.Build.props, with its removal wording; the
    // findings are the failure message.
    private static void AssertNamesGateToken(IReadOnlyList<Finding> findings, string name)
    {
        Assert.True(
            Names(findings, "Directory.Build.props", 3, $"{name} is a gate token; remove the element"),
            string.Join(Environment.NewLine, findings.Select(f => FindingFormat.Where(f) + " " + f.Message)));
    }

    [Theory]
    [MemberData(nameof(GateNames))]
    public void SettingAGateProperty_IsBuildPropAtItsLine(string name)
    {
        _ = _repo.WriteSource("Directory.Build.props", TestRepo.PropsWith($"    <{name}>x</{name}>"));

        AssertNamesGateToken(Scan(), name);
    }

    [Theory]
    [InlineData("Sy11aProfileMode")]
    [InlineData("SY11APROFILEMODE")]
    public void SettingTheProfileModeSignal_IsBuildPropAlsoUnderSelfPolicy(string name)
    {
        _ = _repo.WriteSource("Directory.Build.props", TestRepo.PropsWith($"    <{name}>true</{name}>"));

        AssertNamesGateToken(Scan(selfPolicy: true), name);
    }

    [Fact]
    public void AnAttributeThatNamesAGateProperty_IsBuildProp()
    {
        _ = _repo.WriteSource("src/App/App.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\">",
            "  <Target Name=\"T\">",
            "    <MSBuild Projects=\"x.proj\" Properties=\"ErrorLog=x;CustomAfterDirectoryBuildTargets=y\" />",
            "  </Target>",
            "</Project>");

        IReadOnlyList<Finding> findings = Scan();

        Assert.True(Names(findings, "src/App/App.csproj", 3, "ErrorLog is set or used; remove the line or move the property to where the package sets it"));
        Assert.True(Names(findings, "src/App/App.csproj", 3, "CustomAfterDirectoryBuildTargets is set or used; remove the line or move the property to where the package sets it"));
    }

    [Fact]
    public void PropertyListsInAMultiLineAttribute_AreReadToo()
    {
        _ = _repo.WriteSource("Directory.Build.targets",
            "<Project>",
            "  <Target Name=\"T\">",
            "    <MSBuild Projects=\"x.proj\" Properties=\"A=1;",
            "      CscToolPath=y\" />",
            "  </Target>",
            "</Project>");

        IReadOnlyList<Finding> findings = Scan();

        Assert.True(Names(findings, "Directory.Build.targets", 3, "CscToolPath is set or used; remove the line or move the property to where the package sets it"));
    }

    [Fact]
    public void GateTokenInATextNode_IsBuildProp()
    {
        _ = _repo.WriteSource("Directory.Build.props",
            "<Project>",
            "  <PropertyGroup>",
            "    <Foo>$(_Sy11aLintManifestFile) and sy11a-lint</Foo>",
            "  </PropertyGroup>",
            "</Project>");

        IReadOnlyList<Finding> findings = Scan();

        Assert.True(Names(findings, "Directory.Build.props", 3, "_Sy11aLintManifestFile is a gate token; remove the value or move it to where the package sets it"));
        Assert.True(Names(findings, "Directory.Build.props", 3, "sy11a-lint is a gate token; remove the value or move it to where the package sets it"));
    }

    [Fact]
    public void GateTokenInAnAttributeValue_IsBuildProp()
    {
        _ = _repo.WriteSource("Directory.Build.props",
            "<Project>",
            "  <PropertyGroup>",
            "    <Foo Bar=\"run sy11a-lint\" />",
            "  </PropertyGroup>",
            "</Project>");

        IReadOnlyList<Finding> findings = Scan();

        Assert.True(Names(findings, "Directory.Build.props", 3, "sy11a-lint is a gate token; remove the value or move it to where the package sets it"));
    }

    [Fact]
    public void ReadingARecordedValueInsideAnExpression_IsNotASetter()
    {
        _ = _repo.WriteSource("Directory.Build.props",
            "<Project>",
            "  <PropertyGroup>",
            "    <Foo>$(NuGetPackageRoot)</Foo>",
            "  </PropertyGroup>",
            "</Project>");

        Assert.Empty(At(Scan(), "Directory.Build.props", 3));
    }

    [Fact]
    public void LintTokenMatchingIsWholeIdentifierAndCaseInsensitive()
    {
        _ = _repo.WriteSource("Directory.Build.props",
            "<Project>",
            "  <PropertyGroup>",
            "    <Foo>my_sy11alint_thing</Foo>",
            "    <Bar>SY11ALINT-x</Bar>",
            "    <Baz>_SY11ALINTFOO</Baz>",
            "  </PropertyGroup>",
            "</Project>");

        IReadOnlyList<Finding> findings = Scan();

        Assert.Empty(At(findings, "Directory.Build.props", 3));
        _ = Assert.Single(At(findings, "Directory.Build.props", 4));
        _ = Assert.Single(At(findings, "Directory.Build.props", 5));
    }

    [Theory]
    [InlineData("TreatAsLocalProperty")]
    [InlineData("TREATASLOCALPROPERTY")]
    [InlineData("treataslocalproperty")]
    public void TreatAsLocalPropertyAttributeOnTheProjectRoot_NamingAGateProperty_IsBuildProp(string attribute)
    {
        _ = _repo.WriteSource("Directory.Build.props", $"<Project {attribute}=\"Other; ErrorLog\">", "</Project>");

        IReadOnlyList<Finding> findings = Scan();

        Assert.True(Names(findings, "Directory.Build.props", 1, "TreatAsLocalProperty names gate property ErrorLog; remove the attribute or stop using it on this property"));
        // The attribute value is also a text the gate-token scan reads, so the name is reported there too.
        Assert.True(Names(findings, "Directory.Build.props", 1, "ErrorLog is set or used; remove the line or move the property to where the package sets it"));
        Assert.Equal(2, At(findings, "Directory.Build.props", 1).Count);
    }

    [Fact]
    public void TreatAsLocalPropertyNamingARecordedPolicyProperty_IsBuildProp()
    {
        _ = _repo.WriteSource("Directory.Build.props", "<Project TreatAsLocalProperty=\"AnalysisLevel\">", "</Project>");

        Assert.True(Names(Scan(), "Directory.Build.props", 1, "TreatAsLocalProperty names gate property AnalysisLevel; remove the attribute or stop using it on this property"));
    }

    // ---- the SDK a second time, the compiler, expressions the gate cannot evaluate ----

    [Theory]
    [InlineData("""<Import Project="Sdk.targets" Sdk="Microsoft.NET.Sdk" />""")]
    [InlineData("""<Import Project="Sdk.props" Sdk="Microsoft.NET.Sdk" />""")]
    [InlineData("""<Import Project="Sdk.targets" Sdk="Microsoft.NET.Sdk/10.0.0" />""")]
    [InlineData("""<Import Project="Sdk.targets" Sdk="Microsoft.NET.Sdk.Web" />""")]
    [InlineData("""<Import Project="Sdk.targets" Sdk="microsoft.net.sdk" />""")]
    public void ExplicitSdkImport_IsBuildProp(string import)
    {
        _ = _repo.WriteSource("Directory.Build.targets", "<Project>", "  " + import, "</Project>");

        IReadOnlyList<Finding> findings = Scan();

        Finding finding = Assert.Single(At(findings, "Directory.Build.targets", 2));
        Assert.StartsWith("an explicit Import of Sdk.targets/Sdk.props imports the SDK a second time", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Microsoft.NET.Sdk")]
    [InlineData("Microsoft.NET.Sdk.Web")]
    [InlineData("Microsoft.NET.Sdk/10.0.0")]
    public void SdkElementNamingTheSdk_IsBuildProp(string name)
    {
        _ = _repo.WriteSource("Directory.Build.props", "<Project>", $"  <Sdk Name=\"{name}\" />", "</Project>");

        Finding finding = Assert.Single(At(Scan(), "Directory.Build.props", 2));

        Assert.Equal($"an explicit <Sdk Name=\"{name}\"/> re-imports the SDK a second time and overrides the gate's recorded properties; remove the element", finding.Message);
    }

    [Fact]
    public void ProjectSdkAttributeOnTheRoot_AndAPlainFileImport_AreNotFindings()
    {
        _ = _repo.WriteSource("src/App/App.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\">",
            "  <Import Project=\"$(MSBuildProjectDirectory)/x.props\" />",
            "</Project>");

        IReadOnlyList<Finding> findings = Scan();

        Assert.Empty(At(findings, "src/App/App.csproj", 1));
        Assert.Empty(At(findings, "src/App/App.csproj", 2));
    }

    [Fact]
    public void OrdinaryPolicyElements_AreNotGateTokens()
    {
        _ = _repo.WriteSource("Directory.Build.props", TestRepo.PropsWith(
            "    <AnalysisLevel>11.0-all</AnalysisLevel>",
            "    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>"));

        IReadOnlyList<Finding> findings = Scan();

        Assert.DoesNotContain(findings, f => f.Message.Contains("gate token", StringComparison.Ordinal));
        Assert.Empty(findings);
    }

    [Theory]
    [InlineData("""<PackageReference Include="Microsoft.Net.Compilers.Toolset" Version="1" />""")]
    [InlineData("""<PackageReference Include="microsoft.net.compilers.toolset" Version="1" />""")]
    [InlineData("""<PackageReference Include="Microsoft.Net.Compilers.Toolset.Framework" Version="1" />""")]
    [InlineData("""<PackageReference Include="Microsoft.Net.Compilers" Version="1" />""")]
    [InlineData("""<PackageReference Include="Microsoft.NETCore.Compilers" Version="1" />""")]
    [InlineData("""<PackageReference Include="Other;Microsoft.Net.Compilers.Toolset" Version="1" />""")]
    [InlineData("""<PackageReference Update="A; Microsoft.Net.Compilers.Toolset" Version="1" />""")]
    [InlineData("""<PackageReference Include="Microsoft.Net.Compilers&#46;Toolset" Version="1" />""")]
    [InlineData("""<PackageVersion Include="Microsoft.Net.Compilers.Toolset" Version="1" />""")]
    [InlineData("""<GlobalPackageReference Include="Microsoft.Net.Compilers.Toolset" Version="1" />""")]
    public void CompilerToolsetPackage_IsBuildProp(string item)
    {
        _ = _repo.WriteSource("Directory.Packages.props", "<Project>", "  <ItemGroup>", "    " + item, "  </ItemGroup>", "</Project>");

        Finding finding = Assert.Single(At(Scan(), "Directory.Packages.props", 3));

        Assert.EndsWith("replaces the SDK's compiler with a foreign toolset; remove the PackageReference", finding.Message, StringComparison.Ordinal);
        Assert.StartsWith("Microsoft.", finding.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CompilerToolsetPackageOnSeveralLines_IsLocatedAtTheElement()
    {
        _ = _repo.WriteSource("Directory.Build.props",
            "<Project>",
            "  <ItemGroup>",
            "    <PackageReference",
            "        Include=\"Microsoft.Net.Compilers.Toolset\"",
            "        Version=\"1\" />",
            "  </ItemGroup>",
            "</Project>");

        _ = Assert.Single(At(Scan(), "Directory.Build.props", 3));
    }

    [Theory]
    [InlineData("""<PackageReference Include="$(Toolset)" Version="1" />""")]
    [InlineData("""<PackageReference Update="@(Items)" Version="1" />""")]
    [InlineData("""<PackageVersion Include="%(Id)" Version="1" />""")]
    [InlineData("""<Sdk Name="$(S)" />""")]
    [InlineData("""<Import Project="x.props" Sdk="$(S)" />""")]
    [InlineData("""<Import Project="$(P)" Sdk="Other.Sdk" />""")]
    public void ExpressionsTheGateCannotEvaluate_InSdkAndPackageItems_AreBuildProp(string item)
    {
        _ = _repo.WriteSource("Directory.Build.props", "<Project>", "  " + item, "</Project>");

        Finding finding = Assert.Single(At(Scan(), "Directory.Build.props", 2));

        Assert.Equal("the gate cannot evaluate this expression", finding.Message);
    }

    // ---- response files, nuget.config, files that are not XML ----

    [Theory]
    [InlineData("Directory.Build.rsp")]
    [InlineData("directory.build.RSP")]
    [InlineData("src/App/Directory.Build.rsp")]
    public void BuildResponseFile_IsBuildPropAtItsFirstLine(string path)
    {
        _ = _repo.WriteSource(path, "-p:RunAnalyzers=false");

        Finding finding = Assert.Single(At(Scan(), path, 1));

        Assert.Equal("response files are not applied by the gate; move the switches into build files", finding.Message);
    }

    [Theory]
    [InlineData("globalPackagesFolder")]
    [InlineData("repositoryPath")]
    [InlineData("GLOBALPACKAGESFOLDER")]
    public void NuGetConfigMovingThePackagesFolder_IsBuildProp(string key)
    {
        _ = _repo.WriteSource("nuget.config",
            "<configuration>",
            "  <config>",
            $"    <add key=\"{key}\" value=\"packages\" />",
            "  </config>",
            "</configuration>");

        Finding finding = Assert.Single(At(Scan(), "nuget.config", 3));

        Assert.Equal($"the repository must not move the global packages folder; remove the `add key=\"{key}\"` line", finding.Message);
    }

    [Fact]
    public void NuGetConfigWithOrdinarySources_IsNotAFinding()
    {
        _ = _repo.WriteSource("NuGet.config",
            "<configuration>",
            "  <packageSources>",
            "    <clear />",
            "    <add key=\"nuget.org\" value=\"https://api.nuget.org/v3/index.json\" protocolVersion=\"3\" />",
            "    <add key=\"github\" value=\"https://nuget.pkg.github.com/sy11a/index.json\" protocolVersion=\"3\" />",
            "  </packageSources>",
            "  <packageSourceMapping>",
            "    <packageSource key=\"nuget.org\"><package pattern=\"*\" /></packageSource>",
            "    <packageSource key=\"github\"><package pattern=\"Sy11a.*\" /></packageSource>",
            "  </packageSourceMapping>",
            "</configuration>");

        Assert.Empty(Scan());
    }

    [Theory]
    [InlineData("Broken.props")]
    [InlineData("src/App/Other.targets")]
    [InlineData("nuget.config")]
    public void BuildFileThatIsNotXml_IsBuildPropAtLineOne(string path)
    {
        _ = _repo.WriteSource(path, "this is not xml <<<");

        Finding finding = Assert.Single(At(Scan(), path, 1));

        Assert.Equal("not well-formed; the gate cannot check it", finding.Message);
    }

    [Fact]
    public void EntityEncodedAttributeValues_AreDecodedBeforeTheyAreChecked()
    {
        _ = _repo.WriteSource("Directory.Build.props",
            "<Project>",
            "  <Target Name=\"T\">",
            "    <MSBuild Projects=\"x.proj\" Properties=\"&#69;rrorLog&#61;x\" />",
            "  </Target>",
            "</Project>");

        Assert.True(Names(Scan(), "Directory.Build.props", 3, "ErrorLog is set or used; remove the line or move the property to where the package sets it"));
    }

    [Fact]
    public void MultiLineElementForm_OfAGateProperty_IsLocatedAtTheOpeningLine()
    {
        _ = _repo.WriteSource("Directory.Build.props",
            "<Project>",
            "  <PropertyGroup>",
            "    <ErrorLog>",
            "      x",
            "    </ErrorLog>",
            "  </PropertyGroup>",
            "</Project>");

        Assert.True(Names(Scan(), "Directory.Build.props", 3, "ErrorLog is a gate token; remove the element"));
    }

    // ---- directories the walk reads ----

    [Fact]
    public void LeanWorkerDirectory_IsScannedForConsumers()
    {
        _ = _repo.WriteSource(".lean-worker/x/Directory.Build.props", TestRepo.PropsWith("    <ErrorLog>x</ErrorLog>"));

        Assert.True(Names(Scan(), ".lean-worker/x/Directory.Build.props", 3, "ErrorLog is a gate token; remove the element"));
    }

    [Fact]
    public void LeanWorkerDirectory_IsSkippedOnlyWithSelfPolicyAndNothingTrackedUnderIt()
    {
        _ = _repo.WriteSource(".lean-worker/x/Directory.Build.props", TestRepo.PropsWith("    <ErrorLog>x</ErrorLog>"));

        Assert.Empty(At(Scan(selfPolicy: true), ".lean-worker/x/Directory.Build.props", 3));
    }

    [Fact]
    public async Task LeanWorkerDirectory_IsScannedWithSelfPolicyWhenAFileUnderItIsTrackedAsync()
    {
        string file = _repo.WriteSource(".lean-worker/x/Directory.Build.props", TestRepo.PropsWith("    <ErrorLog>x</ErrorLog>"));
        await _repo.TrackAsync(file);

        Assert.True(Names(Scan(selfPolicy: true), ".lean-worker/x/Directory.Build.props", 3, "ErrorLog is a gate token; remove the element"));
    }

    [Theory]
    [InlineData("bin/x.props")]
    [InlineData("obj/x.props")]
    [InlineData("node_modules/p/x.props")]
    [InlineData("artifacts/x.props")]
    public void BuildOutputDirectories_AreNotWalked(string path)
    {
        _ = _repo.WriteSource(path, TestRepo.PropsWith("    <ErrorLog>x</ErrorLog>"));

        Assert.Empty(Scan());
    }

    [Fact]
    public void BuildFileInsideAFixturesDirectory_IsScannedLikeAnyOther()
    {
        // No location exemption: a real project that imports a build file under fixtures/ gets that file read.
        _ = _repo.WriteSource("fixtures/Bypass/Directory.Build.targets", TestRepo.PropsWith("    <CscToolPath>x</CscToolPath>"));
        _ = _repo.WriteSource("src/App/App.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\">",
            "  <Import Project=\"../../fixtures/Bypass/Directory.Build.targets\" />",
            "</Project>");

        IReadOnlyList<Finding> findings = Scan();

        Assert.True(Names(findings, "fixtures/Bypass/Directory.Build.targets", 3, "CscToolPath is a gate token; remove the element"));
    }

    // ---- --self-policy: the package-set names in the four exact files, nothing else ----

    [Fact]
    public void PackageSetProperty_InTheRootDirectoryBuildProps_IsFlaggedWithoutSelfPolicy()
    {
        _ = _repo.WriteSource("Directory.Build.props", TestRepo.PropsWith("    <Sy11aAnalyzersVersion>1.0.0</Sy11aAnalyzersVersion>"));

        Assert.NotEmpty(At(Scan(), "Directory.Build.props", 3));
    }

    [Theory]
    [InlineData("Sy11aAnalyzersVersion")]
    [InlineData("Sy11aAuditedSdkVersion")]
    [InlineData("Sy11aAnalyzersPackageDir")]
    public void PackageSetProperty_InTheFourExactFiles_IsExemptWithSelfPolicy(string name)
    {
        string line = $"    <{name}>x</{name}>";
        _ = _repo.WriteSource("Directory.Build.props", TestRepo.PropsWith(line));
        _ = _repo.WriteSource("src/Sy11a.Analyzers/Sy11a.Analyzers.csproj", TestRepo.PropsWith(line));
        _ = _repo.WriteSource("src/Sy11a.Analyzers/Sy11a.SdkHelper.props", TestRepo.PropsWith(line));
        _ = _repo.WriteSource("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.props", TestRepo.PropsWith(line));

        IReadOnlyList<Finding> findings = Scan(selfPolicy: true);

        Assert.Empty(At(findings, "Directory.Build.props", 3));
        Assert.Empty(At(findings, "src/Sy11a.Analyzers/Sy11a.Analyzers.csproj", 3));
        Assert.Empty(At(findings, "src/Sy11a.Analyzers/Sy11a.SdkHelper.props", 3));
        Assert.Empty(At(findings, "src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.props", 3));
    }

    [Theory]
    [InlineData("foo/buildTransitive/x.props")]
    [InlineData("src/Sy11a.Analyzers/buildTransitive/sub/x.props")]
    [InlineData("src/Sy11a.Analyzers/Other.props")]
    [InlineData("src/App/Directory.Build.props")]
    public void PackageSetProperty_InAnyOtherFile_IsFlaggedEvenWithSelfPolicy(string path)
    {
        _ = _repo.WriteSource(path, TestRepo.PropsWith("    <Sy11aAnalyzersVersion>1.0.0</Sy11aAnalyzersVersion>"));
        _ = _repo.WriteSource("Directory.Build.props", TestRepo.PropsWith("    <Sy11aAnalyzersVersion>1.0.0</Sy11aAnalyzersVersion>"));

        IReadOnlyList<Finding> findings = Scan(selfPolicy: true);

        Assert.NotEmpty(At(findings, path, 3));
        Assert.Empty(At(findings, "Directory.Build.props", 3));
    }

    [Theory]
    [InlineData("NuGetPackageRoot", "Directory.Build.props")]
    [InlineData("NetCoreRoot", "Directory.Build.props")]
    [InlineData("NETCoreSdkVersion", "Directory.Build.props")]
    [InlineData("RestorePackagesPath", "Directory.Build.props")]
    [InlineData("ErrorLog", "Directory.Build.props")]
    [InlineData("NuGetPackageRoot", "src/Sy11a.Analyzers/Sy11a.Analyzers.csproj")]
    [InlineData("NetCoreRoot", "src/Sy11a.Analyzers/Sy11a.Analyzers.csproj")]
    [InlineData("NETCoreSdkVersion", "src/Sy11a.Analyzers/Sy11a.Analyzers.csproj")]
    [InlineData("RestorePackagesPath", "src/Sy11a.Analyzers/Sy11a.Analyzers.csproj")]
    [InlineData("ErrorLog", "src/Sy11a.Analyzers/Sy11a.Analyzers.csproj")]
    [InlineData("NuGetPackageRoot", "src/Sy11a.Analyzers/Sy11a.SdkHelper.props")]
    [InlineData("NetCoreRoot", "src/Sy11a.Analyzers/Sy11a.SdkHelper.props")]
    [InlineData("NETCoreSdkVersion", "src/Sy11a.Analyzers/Sy11a.SdkHelper.props")]
    [InlineData("RestorePackagesPath", "src/Sy11a.Analyzers/Sy11a.SdkHelper.props")]
    [InlineData("ErrorLog", "src/Sy11a.Analyzers/Sy11a.SdkHelper.props")]
    [InlineData("NuGetPackageRoot", "src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.props")]
    [InlineData("NetCoreRoot", "src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.props")]
    [InlineData("NETCoreSdkVersion", "src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.props")]
    [InlineData("RestorePackagesPath", "src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.props")]
    [InlineData("ErrorLog", "src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.props")]
    public void NonPackageSetProperty_InAnExemptFile_IsStillFlaggedWithSelfPolicy(string name, string path)
    {
        _ = _repo.WriteSource(path, TestRepo.PropsWith($"    <{name}>x</{name}>"));

        IReadOnlyList<Finding> findings = Scan(selfPolicy: true);

        Assert.NotEmpty(At(findings, path, 3));
    }

    [Fact]
    public void ExemptLine_PlusABypassingPackageDirFromOutsideTheRepository_IsStillBuildProp()
    {
        // The allowed line sits in Directory.Build.props; the effective value came from somewhere else
        // (an import outside the repository) and points at an untrusted place, so the package is not applied.
        _ = _repo.WriteSource("Directory.Build.props", TestRepo.PropsWith("    <Sy11aAnalyzersPackageDir>x</Sy11aAnalyzersPackageDir>"));
        string untrusted = _repo.OutsidePath("evil/buildTransitive");
        _ = Directory.CreateDirectory(untrusted);
        _repo.SelfPolicy = true;
        _ = _repo.AddScanned("App", "net10.0", p =>
        {
            Dictionary<string, string> properties = new(p.Properties, StringComparer.OrdinalIgnoreCase)
            {
                ["Sy11aAnalyzersPackageDir"] = untrusted,
            };
            return p with { ProjectPath = _repo.FullPath("src/App/App.csproj"), Properties = properties };
        });

        IReadOnlyList<Finding> findings = [.. _repo.Build().Findings.Where(f => f.RuleId is Rule)];

        Assert.Contains(findings, f => f.Message.StartsWith("the package's Sy11a.Analyzers.globalconfig is not applied", StringComparison.Ordinal));
    }

    [Fact]
    public void ExemptLine_PlusABypassingVersionFromOutsideTheRepository_IsStillFlagged()
    {
        _ = _repo.WriteSource("Directory.Build.props", TestRepo.PropsWith("    <Sy11aAnalyzersVersion>x</Sy11aAnalyzersVersion>"));
        _repo.SelfPolicy = true;
        _ = _repo.AddScanned("App", "net10.0", p =>
        {
            Dictionary<string, string> properties = new(p.Properties, StringComparer.OrdinalIgnoreCase)
            {
                ["Sy11aAnalyzersVersion"] = "9.9.9",
            };
            return p with { ProjectPath = _repo.FullPath("src/App/App.csproj"), Properties = properties };
        });

        CheckReport report = _repo.Build();

        Assert.Contains(report.Findings, f => f.RuleId is "SY-POLICYVERSION");
        Assert.Contains(report.Findings, f => f.RuleId is Rule && f.Message.StartsWith("the package's Sy11a.Analyzers.globalconfig is not applied", StringComparison.Ordinal));
    }

    [Fact]
    public void LintTargetsCopy_IsScannedWithoutSelfPolicy()
    {
        string lintTargets = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "sy11a-lint.targets"));
        _ = _repo.WriteSource("src/Sy11a.Lint/sy11a-lint.targets", lintTargets);

        IReadOnlyList<Finding> findings = Scan();

        Assert.Contains(findings, f => f.Path is "src/Sy11a.Lint/sy11a-lint.targets" && f.Message.StartsWith("Sy11aLint", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LintTargetsCopy_AtTheTrackedInTreePathWithSelfPolicy_IsExemptOnlyForTheLintTokensAsync()
    {
        string lintTargets = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sy11a-lint.targets"), TestContext.Current.CancellationToken);
        // Exact bytes: the exemption compares the file with the targets file next to the lint's dll.
        string inTree = _repo.FullPath("src/Sy11a.Lint/sy11a-lint.targets");
        string edited = _repo.FullPath("other/sy11a-lint.targets");
        foreach (string path in new[] { inTree, edited })
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, lintTargets, TestContext.Current.CancellationToken);
        }

        await _repo.TrackAsync(inTree, edited);

        IReadOnlyList<Finding> findings = Scan(selfPolicy: true);

        Assert.DoesNotContain(findings, f => f.Path is "src/Sy11a.Lint/sy11a-lint.targets");
        Assert.Contains(findings, f => f.Path is "other/sy11a-lint.targets");
    }

    [Fact]
    public async Task EditedLintTargetsAtTheTrackedInTreePath_IsNotExemptAsync()
    {
        string lintTargets = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sy11a-lint.targets"), TestContext.Current.CancellationToken);
        string inTree = _repo.WriteSource("src/Sy11a.Lint/sy11a-lint.targets", lintTargets + "\n<!-- edited -->\n");
        await _repo.TrackAsync(inTree);

        IReadOnlyList<Finding> findings = Scan(selfPolicy: true);

        Assert.Contains(findings, f => f.Path is "src/Sy11a.Lint/sy11a-lint.targets");
    }

    // ---- the package-set names the build did not record (an older package version) are not SY-BUILDPROP ----

    private static readonly string[] _packageSetNames = ["Sy11aAnalyzersVersion", "Sy11aAuditedSdkVersion", "Sy11aAnalyzersPackageDir"];

    private CheckReport BuildWithMarkers(Func<Dictionary<string, string>, Dictionary<string, string>> markers)
    {
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            ProjectPath = _repo.FullPath("src/App/App.csproj"),
            Properties = markers(new Dictionary<string, string>(p.Properties, StringComparer.OrdinalIgnoreCase)),
            ConfigFiles = [],
        });
        return _repo.Build();
    }

    private static bool NamesPackageSetProperty(Finding f) =>
        f.RuleId is Rule && _packageSetNames.Any(name => f.Message.StartsWith(name + " is ", StringComparison.Ordinal));

    [Theory]
    [InlineData("empty")]
    [InlineData("absent")]
    public void PackageReferencedWithEmptyMarkers_IsNotBuildPropForThePackageSetNames(string shape)
    {
        CheckReport report = BuildWithMarkers(properties =>
        {
            foreach (string name in _packageSetNames)
            {
                if (shape is "empty")
                {
                    properties[name] = string.Empty;
                }
                else
                {
                    _ = properties.Remove(name);
                }
            }

            return properties;
        });

        Assert.DoesNotContain(report.Findings, f => NamesPackageSetProperty(f));
    }

    [Theory]
    [InlineData("Sy11aAnalyzersVersion", "9.9.9")]
    [InlineData("Sy11aAuditedSdkVersion", "0.0.1")]
    [InlineData("Sy11aAnalyzersPackageDir", "/nowhere/evil/buildTransitive")]
    public void PackageReferencedWithANonEmptyWrongMarker_IsStillBuildProp(string name, string value)
    {
        CheckReport report = BuildWithMarkers(properties =>
        {
            properties[name] = value;
            return properties;
        });

        Finding finding = Assert.Single(report.Findings, f => f.RuleId is Rule && f.Message.StartsWith(name + " is ", StringComparison.Ordinal));
        Assert.StartsWith($"{name} is '{value}'", finding.Message, StringComparison.Ordinal);
    }
}
