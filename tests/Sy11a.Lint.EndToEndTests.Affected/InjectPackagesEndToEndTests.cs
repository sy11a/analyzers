using System.Text.Json.Nodes;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// The exit codes of the policy closure and the Roslyn floor through the real <c>sy11a-lint check --changed --workspace</c>
/// process (R-022, R-023): every failure is exit 2 with its problem code in the report.
/// </summary>
public sealed class InjectPackagesEndToEndTests(ProfileRepoFixture repo, PackedPolicy policy) : IClassFixture<ProfileRepoFixture>, IAsyncLifetime
{
    // The compiler SARIF as an old Roslyn would have written it, once CoreCompile is done.
    private const string OldCompilerTargets = """
        <Project>
          <Target Name="OldCompiler" AfterTargets="CoreCompile">
            <PropertyGroup>
              <_Sarif>$(ErrorLog.Split(',')[0])</_Sarif>
            </PropertyGroup>
            <WriteLinesToFile File="$(_Sarif)" Lines='{"version":"2.1.0","runs":[{"tool":{"driver":{"name":"c","version":"4.7.0-3.23211.1 (abc)"}},"results":[]}]}' Overwrite="true" />
          </Target>
        </Project>
        """;

    private readonly List<PolicyRoot> _roots = [];

    public async ValueTask InitializeAsync() => await repo.ResetAsync();

    public ValueTask DisposeAsync()
    {
        foreach (PolicyRoot root in _roots)
        {
            root.Dispose();
        }

        return ValueTask.CompletedTask;
    }

    private PolicyRoot NewRoot(params string[] omit)
    {
        PolicyRoot root = PolicyRoot.Create(policy, omit);
        _roots.Add(root);
        return root;
    }

    private void ChangeSomething()
        => repo.Write("App/Fresh.cs", "namespace App;\n\ninternal sealed class Fresh\n{\n    internal int Value() => 1;\n}\n");

    // `workspace` defaults to the fixture's.
    private async Task<(ToolRun Run, JsonNode[] Problems)> RunAsync(IReadOnlyDictionary<string, string> environment, string? workspace = null)
    {
        (ToolRun run, JsonNode report) = await RunWithReportAsync(environment, workspace);
        JsonNode[] problems = [.. report["problems"]!.AsArray().Select(n => n!)];
        return (run, problems);
    }

    private async Task<(ToolRun Run, JsonNode Report)> RunWithReportAsync(IReadOnlyDictionary<string, string> environment, string? workspace = null)
    {
        ToolRun run = await ToolHarness.RunAsync(["check", "--changed", "--workspace", workspace ?? repo.Workspace], repo.ToolEnvironment(environment));
        string? reportLine = run.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(l => l.StartsWith("report: ", StringComparison.Ordinal));
        Assert.True(reportLine is not null, "no 'report: <path>' line on stdout." + Environment.NewLine + run.Describe());
        string json = await File.ReadAllTextAsync(reportLine["report: ".Length..], TestContext.Current.CancellationToken);
        return (run, JsonNode.Parse(json)!);
    }

    private static Dictionary<string, string> Environments(PolicyRoot root)
        => new(StringComparer.Ordinal) { ["NUGET_PACKAGES"] = root.PackagesRoot };

    [Fact]
    public async Task TamperedAnalyzerDllInThePackagesFolder_IsExitTwoAndATrustProblemAsync()
    {
        PolicyRoot root = NewRoot();
        await RealPackages.TamperAsync(root.Files("meziantou.analyzer", "analyzers").First(f => f.EndsWith(".dll", StringComparison.Ordinal)));
        ChangeSomething();

        (ToolRun run, JsonNode[] problems) = await RunAsync(Environments(root));

        run.AssertExit(2);
        Assert.Contains(problems, p => (string)p["id"]! is "SY-TRUST" && ((string)p["message"]!).Contains("meziantou.analyzer", StringComparison.Ordinal) && ((string)p["message"]!).Contains("hash mismatch", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MissingAnalyzerDllInThePackagesFolder_IsExitTwoAndATrustProblemAsync()
    {
        PolicyRoot root = NewRoot();
        File.Delete(root.Files("roslynator.analyzers", "analyzers").First(f => f.EndsWith(".dll", StringComparison.Ordinal)));
        ChangeSomething();

        (ToolRun run, JsonNode[] problems) = await RunAsync(Environments(root));

        run.AssertExit(2);
        Assert.Contains(problems, p => (string)p["id"]! is "SY-TRUST" && ((string)p["message"]!).Contains("missing on disk", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExtraFileInAVerifiedPackageFolder_IsExitTwoAndATrustProblemAsync()
    {
        PolicyRoot root = NewRoot();
        string analyzers = Path.Combine(root.PackageDirectory("meziantou.analyzer"), "analyzers");
        await File.WriteAllTextAsync(Path.Combine(analyzers, "Extra.txt"), "extra", TestContext.Current.CancellationToken);
        ChangeSomething();

        (ToolRun run, JsonNode[] problems) = await RunAsync(Environments(root));

        run.AssertExit(2);
        Assert.Contains(problems, p => (string)p["id"]! is "SY-TRUST"
            && ((string)p["message"]!).Contains("meziantou.analyzer", StringComparison.Ordinal)
            && ((string)p["message"]!).Contains("Extra.txt", StringComparison.Ordinal)
            && ((string)p["message"]!).Contains("not in the embedded set", StringComparison.Ordinal));
    }

    // #1333: a package version outside the trusted closure whose folder is in the packages folder after the restore. The
    // post-restore closure check walks closure entries only, so it skips the folder; the signature rule
    // (SuppressorAllowlist.JudgeAnalyzer) decides, and a project loading its analyzer loses the suppressor exemption. Each
    // package id below has other versions in the trusted closure, so only the version keeps the folder out of it.
    //
    // The unsigned row uses an ILLink version that left the closure (10.0.6, #1328). The machine cache holds no 10.0.6, so its
    // folder is planted from the real nupkg of a version the cache does hold (10.0.15) under the 10.0.6 folder and file
    // names; the row strips the signature, and the signature check refuses it before the signed id and version are read.
    private const string DroppedILLinkVersion = "10.0.6";
    private const string ILLinkSourceVersion = "10.0.15";
    private const string ILLinkId = "microsoft.net.illink.tasks";
    private const string ILLinkEntry = "analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll";

    // The altered row must reach the dll byte compare, so its nupkg is honestly filed: its signed nuspec names the id and
    // version of its folder (#1340 refuses anything else first). Every ILLink version in the machine cache is a trusted pair,
    // so the row uses Microsoft.CodeAnalysis.Analyzers 5.9.0: Microsoft author-signed, in the cache, its id trusted at 3.3.4
    // and 3.11.0 but not at 5.9.0.
    private const string UntrustedCodeAnalysisVersion = "5.9.0";
    private const string CodeAnalysisId = "microsoft.codeanalysis.analyzers";
    private const string CodeAnalysisEntry = "analyzers/dotnet/cs/Microsoft.CodeAnalysis.Analyzers.dll";

    // SYS0006 suppresses CA1852 (and MA0053) on a DispatchProxy subclass: an allowlisted suppression whose exemption depends
    // on every analyzer the project loads. ProfileSuppressionEndToEndTests holds the control: without the untrusted analyzer
    // the same suppression keeps its exemption.
    private const string DispatchProxySubclass = """
        using System.Reflection;

        namespace App;

        internal class Forwarder : DispatchProxy
        {
            protected override object Invoke(MethodInfo targetMethod, object[] args) => null;
        }
        """;

    // App loads the untrusted analyzer from the packages folder and adds the DispatchProxy subclass on a changed line.
    private void LoadUntrustedAnalyzerInApp(string dll)
    {
        repo.EditLine("App/App.csproj", "<ProjectReference Include=\"../Lib/Lib.csproj\" />",
            $"<ProjectReference Include=\"../Lib/Lib.csproj\" />\n    <Analyzer Include=\"{dll}\" />");
        repo.Write("App/Forwarder.cs", DispatchProxySubclass);
    }

    // The SY-SUPPRESS findings of the run; each names the untrusted analyzer and the signature rule's reason.
    private static JsonNode[] AssertSuppressionRefusedForTheUntrustedAnalyzer(
        ToolRun run, JsonNode report, string id, string version, string entry, string reason)
    {
        JsonNode[] failing = [.. report["failing"]!.AsArray().Select(n => n!)];
        JsonNode[] suppress = [.. failing.Where(f => (string)f["ruleId"]! is "SY-SUPPRESS")];
        string described = run.Describe() + Environment.NewLine + report.ToJsonString();
        Assert.True(
            suppress.Any(f => ((string)f["message"]!).StartsWith("CA1852 is suppressed by DiagnosticSuppressor SYS0006", StringComparison.Ordinal)),
            described);
        string untrusted = $"exemption refused: the project loads an untrusted analyzer </{id}/{version}/{entry} (package {id} {version}: {reason})>";
        Assert.All(suppress, f => Assert.True(((string)f["message"]!).Contains(untrusted, StringComparison.Ordinal), $"expected '{untrusted}' in: {f["message"]}"));
        Assert.DoesNotContain(report["problems"]!.AsArray(), p => ((string)p!["message"]!).Contains(id, StringComparison.Ordinal));
        return suppress;
    }

    // Plants `id` `sourceVersion` under the untrusted `version` (RealPackages.PlantUntrustedVersionAsync), applies the row's
    // mutation to the planted nupkg and dll, has App load the dll, and asserts the run fails with every SY-SUPPRESS finding
    // naming the untrusted analyzer with the signature rule's `reason`; returns those findings.
    private async Task<JsonNode[]> RefusedSuppressionsOfAMutatedPlantedVersionAsync(
        (string Id, string SourceVersion, string Version, string Entry) plant, Func<string, string, Task> mutate, string reason)
    {
        PolicyRoot root = NewRoot();
        (string nupkg, string dll) = await RealPackages.PlantUntrustedVersionAsync(
            root.PackagesRoot, root.Closure, plant.Id, plant.SourceVersion, plant.Version, plant.Entry);
        await mutate(nupkg, dll);
        LoadUntrustedAnalyzerInApp(dll);

        (ToolRun run, JsonNode report) = await RunWithReportAsync(Environments(root));

        Assert.True(run.ExitCode is 1, run.FirstLine(1) + Environment.NewLine + run.Describe() + Environment.NewLine + report.ToJsonString());
        return AssertSuppressionRefusedForTheUntrustedAnalyzer(run, report, plant.Id, plant.Version, plant.Entry, reason);
    }

    [Fact]
    public async Task AlteredCopyOfAnUntrustedSignedVersionInThePackagesFolder_RefusesTheSuppressorExemptionAsync()
    {
        JsonNode[] refused = await RefusedSuppressionsOfAMutatedPlantedVersionAsync(
            (CodeAnalysisId, UntrustedCodeAnalysisVersion, UntrustedCodeAnalysisVersion, CodeAnalysisEntry),
            async (_, dll) => await RealPackages.TamperAsync(dll),
            "dll differs from the signed package");

        Assert.NotEmpty(refused);
    }

    [Fact]
    public async Task UnsignedCopyOfADroppedILLinkVersionInThePackagesFolder_RefusesTheSuppressorExemptionAsync()
    {
        JsonNode[] refused = await RefusedSuppressionsOfAMutatedPlantedVersionAsync(
            (ILLinkId, ILLinkSourceVersion, DroppedILLinkVersion, ILLinkEntry),
            (nupkg, _) =>
            {
                RealPackages.RemoveEntry(nupkg, ".signature.p7s");
                return Task.CompletedTask;
            },
            "no author signature");

        Assert.NotEmpty(refused);
    }

    [Fact]
    public async Task BuiltLintAgainstTheRealPackedPolicyFolder_ResolvesWithoutProblemsAsync()
    {
        // A comment-only edit of an existing file: the run reaches the build, so a resolution problem is the only way to a problem.
        repo.Write("App/Legacy.cs", repo.Read("App/Legacy.cs") + "\n// touched\n");

        (ToolRun run, JsonNode[] problems) = await RunAsync(new Dictionary<string, string>(policy.Environment, StringComparer.Ordinal));

        Assert.True(problems.Length is 0, string.Join(Environment.NewLine, problems.Select(p => $"{p["id"]}: {p["message"]}")) + Environment.NewLine + run.Describe());
        run.AssertExit(0);
    }

    [Fact]
    public async Task MalformedEmbeddedClosure_IsExitTwoAndOneManifestProblemNamingTheReasonAsync()
    {
        // ResolvePolicyAsync reads the closure from its own assembly, so it cannot be fed a bad one. The narrowest level that
        // reaches that catch is the real process on a copy of the tool whose embedded closure is byte-patched (same length):
        // the package line of meziantou.analyzer names an id that is not in the expected set.
        string tool = Directory.CreateTempSubdirectory("sy11a-lint-badclosure-").FullName;
        try
        {
            ToolHarness.CopyDirectory(AppContext.BaseDirectory, tool);
            string dll = Path.Combine(tool, "Sy11a.Lint.dll");
            byte[] bytes = await File.ReadAllBytesAsync(dll, TestContext.Current.CancellationToken);
            byte[] marker = "package meziantou.analyzer "u8.ToArray();
            int at = bytes.AsSpan().IndexOf(marker);
            Assert.True(at >= 0, "the closure resource is not stored as plain UTF-8 text in Sy11a.Lint.dll.");
            Assert.Equal(-1, bytes.AsSpan(at + 1).IndexOf(marker));
            bytes[at + "package meziantou.analyze".Length] = (byte)'x';
            File.SetAttributes(dll, FileAttributes.Normal);
            await File.WriteAllBytesAsync(dll, bytes, TestContext.Current.CancellationToken);
            ChangeSomething();

            ToolRun run = await ToolHarness.RunAsync(["check", "--changed", "--workspace", repo.Workspace], policy.Environment, tool);

            run.AssertExit(2);
            string? reportLine = run.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .LastOrDefault(l => l.StartsWith("report: ", StringComparison.Ordinal));
            Assert.True(reportLine is not null, "no 'report: <path>' line on stdout." + Environment.NewLine + run.Describe());
            JsonNode report = JsonNode.Parse(await File.ReadAllTextAsync(reportLine["report: ".Length..], TestContext.Current.CancellationToken))!;
            JsonNode problem = Assert.Single(report["problems"]!.AsArray())!;
            Assert.Equal("SY-MANIFEST", (string)problem["id"]!);
            Assert.Equal("sy11a-lint: policy-closure.txt: missing package id 'meziantou.analyzer'", (string)problem["message"]!);
        }
        finally
        {
            Directory.Delete(tool, recursive: true);
        }
    }

    [Fact]
    public async Task PackageThatIsMissingAndCannotBeRestored_IsExitTwoAndAPackagesProblemAsync()
    {
        PolicyRoot root = NewRoot(PolicyRoot.PolicyId);
        string home = Directory.CreateDirectory(Path.Combine(root.BaseDirectory, "home")).FullName;
        Dictionary<string, string> environment = Environments(root);
        environment["HOME"] = home;

        // Beside the run's own HOME the gate admits no TMPDIR outside /tmp and it (#1422).
        environment["TMPDIR"] = "/tmp";
        foreach (string name in new[] { "HTTPS_PROXY", "HTTP_PROXY", "https_proxy", "http_proxy" })
        {
            environment[name] = "http://127.0.0.1:1";
        }

        ChangeSomething();

        // The run's own HOME holds its workspace (#1447).
        (ToolRun run, JsonNode[] problems) = await RunAsync(environment, repo.WorkspaceUnder(home));

        run.AssertExit(2);
        Assert.Contains(problems, p => (string)p["id"]! is "SY-PACKAGES" && ((string)p["message"]!).Contains(PolicyRoot.PolicyId, StringComparison.Ordinal));
    }

    [Fact]
    public async Task CompilerSarifOfRoslyn47_IsExitTwoAndARoslynProblemNamingBothVersionsAsync()
    {
        repo.Write("Directory.Build.targets", OldCompilerTargets);
        ChangeSomething();

        (ToolRun run, JsonNode[] problems) = await RunAsync(new Dictionary<string, string>(policy.Environment, StringComparer.Ordinal));

        run.AssertExit(2);
        JsonNode problem = Assert.Single(problems, p => (string)p["id"]! is "SY-ROSLYN");
        Assert.Contains("4.7.0", (string)problem["message"]!, StringComparison.Ordinal);
        Assert.Contains("4.8.0", (string)problem["message"]!, StringComparison.Ordinal);
    }
}
