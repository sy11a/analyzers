using System.Text.Json.Nodes;
using static Sy11a.Lint.EndToEndTests.CheckRepo;
using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// Runs the real sy11a-lint against small fixture solutions copied to an isolated temp root. The root consumes the
/// packed Sy11a.Analyzers (see <see cref="PackedPolicy"/>) unless a test says otherwise, so a project that is meant to
/// be clean is clean under the gate's repository checks too.
/// </summary>
public sealed partial class CheckEndToEndTests : IDisposable
{
    private readonly CheckRepo _repo;

    public CheckEndToEndTests(PackedPolicy policy) => _repo = new CheckRepo(policy);

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task CleanLibrary_ExitsZeroAndReportsCleanAsync()
    {
        _repo.CopyFixture("Clean", "Clean");
        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(0);
        Assert.StartsWith("sy11a-lint: clean", run.Stdout, StringComparison.Ordinal);
        string lastLine = run.Stdout.TrimEnd().Split('\n')[^1].TrimEnd('\r');
        Assert.Equal("sarif: " + run.SarifPath, lastLine);
        Assert.Equal("clean", Property(run.Sarif, "sy11a.status"));
        Assert.Equal("full", Property(run.Sarif, "sy11a.mode"));
        AssertBuildSeconds(run);
    }

    // #1108: the lint walks up from each project to the nearest global.json, past the repository root. A fixture under the system
    // temp root would find a stray /tmp/global.json (and report "has no sdk.version" instead of "no global.json pins the SDK").
    // The planted file is version-less but valid, so the SDK resolves the same SDK and a concurrent run is not disturbed.
    [Fact]
    public async Task AStrayGlobalJsonInTheSystemTempRoot_DoesNotChangeTheVerdictAsync()
    {
        string planted = Path.Combine(Path.GetTempPath(), "global.json");
        Assert.SkipWhen(File.Exists(planted), planted + " already exists; the row does not touch a global.json it did not plant");

        File.Delete(Path.Combine(_repo.Root, "global.json"));
        _repo.CopyFixture("Clean", "Clean");

        ToolRun run;
        await File.WriteAllTextAsync(planted, """{"sdk":{"rollForward":"latestMajor"}}""", TestContext.Current.CancellationToken);
        try
        {
            run = await _repo.CheckCopiedAsync("Clean");
        }
        finally
        {
            File.Delete(planted);
        }

        run.AssertExit(1);
        AssertSingleAt(
            run,
            "SY-SDKPIN",
            "global.json",
            1,
            "no global.json pins the SDK; pin the SDK the policy was audited against with rollForward latestPatch");
        Assert.Equal(["SY-SDKPIN"], SyRuleIds(run));
    }

    [Fact]
    public async Task ProjectWithoutThePackage_IsNoPolicyAsync()
    {
        _repo.CopyFixture("Clean", "Clean");
        _repo.RemovePolicy();

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(1);
        AssertSingleAt(run, "SY-NOPOLICY", "Clean.csproj", 1, "Clean does not get the Sy11a.Analyzers policy");
        // Without the package nothing exempts the SDK's own analysis-level globalconfig, which the build now feeds to the compiler
        // and the record lists, so its CA1516 = none line is reported as well.
        Assert.Equal(["SY-NOPOLICY", "SY-SEVERITY"], SyRuleIds(run));
        JsonNode severity = Assert.Single(ResultsOf(run, "SY-SEVERITY"));
        Assert.Equal("dotnet_diagnostic.CA1516.severity = none lowers gated rule CA1516", (string?)severity["message"]!["text"]);
        Assert.EndsWith(
            "analysislevel_11_default.globalconfig",
            (string?)severity["locations"]![0]!["physicalLocation"]!["artifactLocation"]!["uri"],
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ca1822_IsAFindingWithRelativeUriAsync()
    {
        _repo.CopyFixture("Ca1822", "Ca1822");
        ToolRun run = await _repo.CheckCopiedAsync("Ca1822");

        run.AssertExit(1);
        JsonNode result = Assert.Single(Results(run.Sarif), r => (string?)r["ruleId"] is "CA1822");
        JsonNode location = result["locations"]![0]!["physicalLocation"]!["artifactLocation"]!;
        Assert.Equal("Widget.cs", (string?)location["uri"]);
        Assert.Equal("findings", Property(run.Sarif, "sy11a.status"));
    }

    [Fact]
    public async Task CompileError_IsAFindingNotAToolFailureAsync()
    {
        _repo.CopyFixture("CompileError", "CompileError");
        ToolRun run = await _repo.CheckCopiedAsync("CompileError");

        run.AssertExit(1);
        Assert.Contains(Results(run.Sarif), r => (string?)r["ruleId"] is "CS0103");
        Assert.DoesNotContain(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-BUILD");
        Assert.DoesNotContain("retrying after", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MultiTarget_ReportsOneResultListingBothFrameworksAsync()
    {
        _repo.CopyFixture("MultiTarget", "MultiTarget");
        ToolRun run = await _repo.CheckCopiedAsync("MultiTarget");

        run.AssertExit(1);
        JsonNode result = Assert.Single(Results(run.Sarif), r => (string?)r["ruleId"] is "CA1822");
        string?[] frameworks = [.. result["properties"]!["sy11a.targetFrameworks"]!.AsArray().Select(n => (string?)n).Order(StringComparer.Ordinal)];
        Assert.Equal(["net11.0", "net9.0"], frameworks);
        Assert.DoesNotContain(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-NOTBUILT" or "SY-GRAPH" or "SY-MANIFEST");
    }

    [Fact]
    public async Task CheckWithoutModeFlag_BehavesAsFullAsync()
    {
        _repo.CopyFixture("Ca1822", "Ca1822");
        string sarifPath = Path.Combine(_repo.Root, "out", "check.sarif");

        ToolRun run = await RunAsync(["check", Path.Combine(_repo.Root, "Ca1822"), "--output", sarifPath], _repo.Policy.Environment, workingDirectory: Path.Combine(_repo.Root, "Ca1822"));
        run = LoadSarif(run, sarifPath);

        run.AssertExit(1);
        Assert.Equal("full", Property(run.Sarif, "sy11a.mode"));
        Assert.Equal("findings", Property(run.Sarif, "sy11a.status"));
        Assert.Contains(Results(run.Sarif), r => (string?)r["ruleId"] is "CA1822");
        AssertBuildSeconds(run);
    }

    [Fact]
    public async Task SuppressedGatedRules_AreTwoSuppressFindingsAsync()
    {
        _repo.CopyFixture("Suppressed", "Suppressed");
        ToolRun run = await _repo.CheckCopiedAsync("Suppressed");

        run.AssertExit(1);
        JsonNode[] suppress = ResultsOf(run, "SY-SUPPRESS");
        Assert.Equal(2, suppress.Length);
        Assert.Equal(
            [(8, "CA1822 is suppressed by #pragma warning disable"), (12, "CA1822 is suppressed by [SuppressMessage]")],
            [.. suppress.Select(r => (StartLine(r), (string?)r["message"]!["text"])).Order()]);
        Assert.DoesNotContain(Results(run.Sarif), r => (string?)r["ruleId"] is "CA1822");
        Assert.Equal("findings", Property(run.Sarif, "sy11a.status"));
    }

    [Fact]
    public async Task BypassFixture_ReportsOneFindingPerBypassKindAsync()
    {
        _repo.CopyFixture("Bypass", "Bypass");
        ToolRun run = await _repo.CheckCopiedAsync("Bypass");

        run.AssertExit(1);
        AssertSingleAt(run, "SY-SEVERITY", ".editorconfig", 4, "dotnet_diagnostic.CA1861.severity = none lowers gated rule CA1861");
        AssertSingleAt(run, "SY-GENERATED", ".editorconfig", 5, "generated_code = true hides files from the analyzers");
        AssertSingleAt(run, "SY-NOWARN", "Bypass.csproj", 9, "CA1822 is listed in NoWarn");
        AssertSingleAt(run, "SY-PRAGMA", "Widget.cs", 3, "#pragma warning disable without a rule ID");
        AssertSingleAt(run, "SY-BUILDPROP", "Bypass.csproj", 8, "TreatWarningsAsErrors is 'false'; the policy sets 'true'");
        Assert.Equal(
            ["SY-BUILDPROP", "SY-GENERATED", "SY-NOWARN", "SY-PRAGMA", "SY-SEVERITY"],
            SyRuleIds(run));
        Assert.Equal("findings", Property(run.Sarif, "sy11a.status"));
    }

    [Fact]
    public async Task TrackedEditorConfigInAnOutDirAtTheProjectFolder_IsStillScannedAsync()
    {
        _repo.CopyFixture("BypassOutDir", "BypassOutDir");
        await Git.InitAsync(_repo.Root);
        _ = await Git.RunAsync(_repo.Root, "add", "-A");
        _ = await Git.RunAsync(_repo.Root, "commit", "-q", "-m", "fixture");

        ToolRun run = await _repo.CheckCopiedAsync("BypassOutDir");

        run.AssertExit(1);
        AssertSingleAt(run, "SY-SEVERITY", "BypassOutDir/.editorconfig", 4, "dotnet_diagnostic.CA1861.severity = none lowers gated rule CA1861");
        Assert.Equal(["SY-SEVERITY"], SyRuleIds(run));
    }

    [Fact]
    public async Task RuleInBothNoWarnAndWarningsNotAsErrors_IsTwoNoWarnFindingsAsync()
    {
        _repo.CopyFixture("NoWarnBoth", "NoWarnBoth");
        ToolRun run = await _repo.CheckCopiedAsync("NoWarnBoth");

        run.AssertExit(1);
        AssertSingleAt(run, "SY-NOWARN", "NoWarnBoth.csproj", 5, "CA1031 is listed in NoWarn");
        AssertSingleAt(run, "SY-NOWARN", "NoWarnBoth.csproj", 6, "CA1031 is listed in WarningsNotAsErrors");
        Assert.Equal(["SY-NOWARN", "SY-NOWARN"], SyRuleIds(run));
    }

    [Fact]
    public async Task MultiLineProjectValues_AreReadUntrimmedAndLocatedAtTheRightLineAsync()
    {
        _repo.CopyFixture("MultiLineProps", "MultiLineProps");
        ToolRun run = await _repo.CheckCopiedAsync("MultiLineProps");

        run.AssertExit(1);
        AssertSingleAt(run, "SY-BUILDPROP", "MultiLineProps.csproj", 8, "TreatWarningsAsErrors is 'false'; the policy sets 'true'");
        // Changed by #1246 ruling 3: the recorded value is kept untrimmed, as MSBuild compares it, and the message shows it
        // with its line breaks neutralised.
        AssertSingleAt(run, "SY-BUILDPROP", "MultiLineProps.csproj", 9, "AnalysisMode is '\\u000A      Minimum\\u000A    '");
        AssertSingleAt(run, "SY-NOWARN", "MultiLineProps.csproj", 14, "CA1822 is listed in NoWarn");
    }

    [Fact]
    public async Task VersionOverride_IsRecordedByTheBuildLoggerAndReportedAtItsLineAsync()
    {
        string version = _repo.Policy.PackageVersion;
        File.Delete(Path.Combine(_repo.Root, "Directory.Build.props"));
        _repo.Policy.WriteNuGetConfig(_repo.Root);
        _repo.WriteFile(
            "Directory.Packages.props",
            $"""
            <Project>
              <PropertyGroup>
                <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
              </PropertyGroup>
              <ItemGroup>
                <PackageVersion Include="Sy11a.Analyzers" Version="[{version}]" />
              </ItemGroup>
            </Project>
            """);
        _repo.WriteFile(
            "Over/Over.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Sy11a.Analyzers" PrivateAssets="all" VersionOverride="[{version}]" />
              </ItemGroup>
            </Project>
            """);
        _repo.WriteFile(
            "Over/Greeter.cs",
            """
            using System;

            [assembly: CLSCompliant(false)]

            namespace Over;

            public static class Greeter
            {
                public static string Hello() => "hello";
            }
            """);

        ToolRun run = await _repo.CheckCopiedAsync("Over");

        run.AssertExit(1);
        JsonNode[] overrides = ResultsOf(run, "SY-VERSIONOVERRIDE");
        JsonNode pinned = Assert.Single(overrides, r => ((string?)r["message"]!["text"])!.StartsWith("Sy11a.Analyzers is pinned to", StringComparison.Ordinal));
        Assert.Equal($"Sy11a.Analyzers is pinned to [{version}] by VersionOverride; the run expects {version}", (string?)pinned["message"]!["text"]);
        Assert.Equal("Over.csproj", (string?)pinned["locations"]![0]!["physicalLocation"]!["artifactLocation"]!["uri"]);
        Assert.Equal(6, StartLine(pinned));
    }

    [Fact]
    public async Task Build_RunsWithNodeReuseOffAndWithoutTheHostEnvironmentAsync()
    {
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile(
            "Clean/Directory.Build.targets",
            """
            <Project>
              <Target Name="Probe" BeforeTargets="CoreCompile">
                <WriteLinesToFile File="$(MSBuildProjectDirectory)/env.txt" Lines="reuse=$(MSBUILDDISABLENODEREUSE);noinproc=$(MSBUILDNOINPROCNODE);leak=$(SY11A_TEST_LEAK);packages=$(NUGET_PACKAGES)" Overwrite="true" />
              </Target>
            </Project>
            """);
        Dictionary<string, string> environment = new(_repo.Policy.Environment, StringComparer.Ordinal) { ["SY11A_TEST_LEAK"] = "leaked" };

        _ = await _repo.CheckCopiedAsync("Clean", environment);

        string[] lines = await File.ReadAllLinesAsync(Path.Combine(_repo.Root, "Clean", "env.txt"), TestContext.Current.CancellationToken);
        // ';' separates the items WriteLinesToFile writes, so each probe is its own line.
        Assert.Equal(["reuse=1", "noinproc=1", "leak=", $"packages={_repo.Policy.PackagesDirectory}"], lines);
    }

    // #1333: a package version outside the trusted closure whose folder is in the packages folder after the restore. The
    // post-restore closure check walks closure entries only, so it skips the folder; the signature rule
    // (SuppressorAllowlist.JudgeAnalyzer) decides, and a project that loads its analyzer loses the suppressor exemption. Each
    // package id below has other versions in the trusted closure, so only the version keeps the folder out of it.
    //
    // The unsigned and the relabelled rows use an ILLink version that left the closure (10.0.6, #1328). The machine cache
    // holds no 10.0.6, so its folder is planted from the real, Microsoft-signed nupkg of a version the cache does hold
    // (10.0.15) under the 10.0.6 folder and file names. The unsigned row strips the signature, so the signature check refuses
    // it before the signed id and version are read; the unaltered copy is refused because the version its signed nuspec
    // names (10.0.15) is not the 10.0.6 of its folder (#1340).
    private const string ILLinkId = "microsoft.net.illink.tasks";
    private const string DroppedILLinkVersion = "10.0.6";
    private const string ILLinkSourceVersion = "10.0.15";
    private const string ILLinkEntry = "analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll";

    // The altered row must reach the dll byte compare, so its nupkg is honestly filed: its signed nuspec names the id and
    // version of its folder (#1340 refuses anything else first). Every ILLink version in the machine cache is a trusted pair,
    // so the row uses Microsoft.CodeAnalysis.Analyzers 5.9.0: Microsoft author-signed, in the cache, its id trusted at 3.3.4
    // and 3.11.0 but not at 5.9.0.
    private const string CodeAnalysisId = "microsoft.codeanalysis.analyzers";
    private const string UntrustedCodeAnalysisVersion = "5.9.0";
    private const string CodeAnalysisEntry = "analyzers/dotnet/cs/Microsoft.CodeAnalysis.Analyzers.dll";

    // SYS0006 suppresses CA1852 (and MA0053) on a DispatchProxy subclass: an allowlisted suppression whose exemption depends on
    // every analyzer the project loads.
    private const string DispatchProxySubclass = """
        using System.Reflection;

        namespace Clean;

        internal class Forwarder : DispatchProxy
        {
            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => null;
        }
        """;

    // The Clean fixture with the DispatchProxy subclass, restoring into its own packages folder; returns that folder.
    private string CleanWithAForwarderAndItsOwnPackagesFolder()
    {
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile("Clean/Forwarder.cs", DispatchProxySubclass);
        return Directory.CreateDirectory(Path.Combine(_repo.Wrapper, "dropped-pin-packages")).FullName;
    }

    // Plants the real nupkg of `id` `sourceVersion` from the machine cache, and its analyzer dll, under the `version` folder
    // and file names of the packages folder, and has the Clean project load the dll; `id` `version` is not a trusted pair.
    private async Task<(string Nupkg, string Dll)> LoadAnUntrustedVersionFromAsync(
        string packages, string id, string sourceVersion, string version, string entry)
    {
        (string nupkg, string dll) = await RealPackages.PlantUntrustedVersionAsync(packages, PolicyRoot.LoadClosure(), id, sourceVersion, version, entry);
        _repo.InsertIntoProject("Clean/Clean.csproj", $"  <ItemGroup>\n    <Analyzer Include=\"{dll}\" />\n  </ItemGroup>");
        return (nupkg, dll);
    }

    private Dictionary<string, string> WithPackages(string packages)
        => new(_repo.Policy.Environment, StringComparer.Ordinal) { ["NUGET_PACKAGES"] = packages };

    // Every SY-SUPPRESS result of the run names the untrusted analyzer with the signature rule's reason; CA1852 is one of them.
    private static void AssertTheExemptionIsRefusedForTheUntrustedAnalyzer(ToolRun run, string id, string version, string entry, string reason)
    {
        Assert.True(run.ExitCode is 1, run.FirstLine(1) + Environment.NewLine + run.Describe());
        string[] suppress = [.. ResultsOf(run, "SY-SUPPRESS").Select(r => (string)r["message"]!["text"]!)];
        Assert.Contains(suppress, m => m.StartsWith("CA1852 is suppressed by DiagnosticSuppressor SYS0006;", StringComparison.Ordinal));
        string untrusted = $"; exemption refused: the project loads an untrusted analyzer </{id}/{version}/{entry} (package {id} {version}: {reason})>";
        Assert.All(suppress, m => Assert.True(m.EndsWith(untrusted, StringComparison.Ordinal), $"expected '{untrusted}' at the end of: {m}"));
        Assert.DoesNotContain(Notifications(run.Sarif), n => ((string?)n["message"]?["text"])?.Contains(id, StringComparison.Ordinal) is true);
    }

    private static void AssertTheExemptionIsRefusedForTheDroppedILLink(ToolRun run, string reason)
        => AssertTheExemptionIsRefusedForTheUntrustedAnalyzer(run, ILLinkId, DroppedILLinkVersion, ILLinkEntry, reason);

    // The control of the rows below: without the untrusted analyzer the same suppression keeps its exemption. The gate's
    // report holds no result for an honoured exemption (ReportBuilder drops a suppressed result whose suppressors are all
    // accepted), so the control reads it from the other side: CA1852 is gated, Forwarder raises it (the rows below name
    // it as suppressed by SYS0006), and the report has neither a CA1852 result nor a SY-SUPPRESS one, while Forwarder.cs was
    // analysed (its MA0182 finding is there). Had SYS0006 not fired, CA1852 would be a finding.
    [Fact]
    public async Task DispatchProxySubclass_KeepsTheSys0006ExemptionAsync()
    {
        string packages = CleanWithAForwarderAndItsOwnPackagesFolder();

        ToolRun run = await _repo.CheckCopiedAsync("Clean", WithPackages(packages));

        Assert.True(run.ExitCode is 0 or 1, run.Describe());
        Assert.Empty(ResultsOf(run, "SY-SUPPRESS"));
        Assert.Empty(ResultsOf(run, "CA1852"));
        Assert.Contains(ResultsOf(run, "MA0182"), r => ((string?)r["message"]!["text"])?.Contains("'Forwarder'", StringComparison.Ordinal) is true);
    }

    [Fact]
    public async Task AlteredCopyOfAnUntrustedSignedVersionInThePackagesFolder_RefusesTheSuppressorExemptionAsync()
    {
        string packages = CleanWithAForwarderAndItsOwnPackagesFolder();
        (_, string dll) = await LoadAnUntrustedVersionFromAsync(packages, CodeAnalysisId, UntrustedCodeAnalysisVersion, UntrustedCodeAnalysisVersion, CodeAnalysisEntry);
        await RealPackages.TamperAsync(dll);

        ToolRun run = await _repo.CheckCopiedAsync("Clean", WithPackages(packages));

        AssertTheExemptionIsRefusedForTheUntrustedAnalyzer(run, CodeAnalysisId, UntrustedCodeAnalysisVersion, CodeAnalysisEntry, "dll differs from the signed package");
    }

    [Fact]
    public async Task UnsignedCopyOfADroppedILLinkVersionInThePackagesFolder_RefusesTheSuppressorExemptionAsync()
    {
        string packages = CleanWithAForwarderAndItsOwnPackagesFolder();
        (string nupkg, _) = await LoadAnUntrustedVersionFromAsync(packages, ILLinkId, ILLinkSourceVersion, DroppedILLinkVersion, ILLinkEntry);
        RealPackages.RemoveEntry(nupkg, ".signature.p7s");

        ToolRun run = await _repo.CheckCopiedAsync("Clean", WithPackages(packages));

        AssertTheExemptionIsRefusedForTheDroppedILLink(run, "no author signature");
    }

    // #1340: the unaltered, validly signed 10.0.15 nupkg filed as 10.0.6. Its dll matches the signed bytes and its signature
    // is Microsoft's, but the id and version the signature covers (the nuspec) are not the folder's, so it is not 10.0.6.
    [Fact]
    public async Task UnalteredSignedNupkgOfAnotherVersionFiledAsTheDroppedVersion_RefusesTheSuppressorExemptionAsync()
    {
        string packages = CleanWithAForwarderAndItsOwnPackagesFolder();
        _ = await LoadAnUntrustedVersionFromAsync(packages, ILLinkId, ILLinkSourceVersion, DroppedILLinkVersion, ILLinkEntry);

        ToolRun run = await _repo.CheckCopiedAsync("Clean", WithPackages(packages));

        AssertTheExemptionIsRefusedForTheDroppedILLink(run, "id or version differs from the signed package");
    }

    private static void AssertBuildSeconds(ToolRun run)
    {
        JsonNode? seconds = Prop(run.Sarif, "sy11a.buildSeconds");
        Assert.True(seconds is not null, "sy11a.buildSeconds missing." + Environment.NewLine + run.Describe());
        Assert.True((double)seconds >= 0);
    }
}
