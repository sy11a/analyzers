using System.Runtime.Versioning;
using Sy11a.Gate.GitProcess;
using static Sy11a.Arch.Tests.OfflineConsumer;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The workspace load runs in the build sandbox (#1369 S2b, #1377; plan section 4, PR 3): repository code that runs during the
/// load - a source generator in the load child, a design-time target in its build host - cannot write the real <c>$HOME</c>,
/// the run's packages folder or the host packages root (#1369 S3), cannot end the verdict process, and cannot forge the answer the gate reads; and the generators'
/// output still reaches the checks through the gate's replay. Each row runs <c>sy11a-arch</c> as a child process on a consumer
/// under a test-owned <c>HOME</c> (warm), <c>XDG_CACHE_HOME</c> and <c>TMPDIR</c>; a host without a usable bwrap skips them.
/// Each row says what the base commit (the load in the gate's own process) did.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class LoadSandboxTests : IDisposable
{
    private readonly SandboxConsumer _consumer = new();

    public void Dispose() => _consumer.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The tool on `arguments` from the repository root; a crash of the tool itself is not a verdict.
    private async Task<CommandRun> ArchAsync(Dictionary<string, string>? environment, params string[] arguments)
    {
        CommandRun run = await RunAsync(environment, arguments);
        Assert.False(run.Error.Contains("Unhandled exception.", StringComparison.Ordinal), "sy11a-arch crashed: " + run.Describe());
        return run;
    }

    // The same, with no crash check: the load child's output tail may show the child's own crash.
    private async Task<CommandRun> RunAsync(Dictionary<string, string>? environment, params string[] arguments)
    {
        CommandRun run = await CommandRunner.RunAsync("dotnet", [ArchTool.ToolPath, .. arguments], _consumer.Repository, environment ?? _consumer.Environment(), Token);
        return run;
    }

    // App (namespace App) references Core and uses `usedType` of it (Core.Widget is a type only Core's generator emits); the
    // manifest allows App nothing but the BCL. With `coreItems` in Core's project file (the generator reference, a target).
    private string EdgeFixture(string coreItems, string usedType = "Core.Engine")
    {
        _ = _consumer.Temp.WriteFile("repo/architecture.yaml", CheckFixtures.AppDoesNotUseCore);
        _ = _consumer.Temp.WriteFile("repo/Core/Core.csproj", Project(coreItems));
        _ = _consumer.Temp.WriteFile("repo/Core/Engine.cs", "namespace Core\n{\n    public class Engine\n    {\n    }\n}\n");
        _ = _consumer.Temp.WriteFile("repo/App/App.csproj", Project(CheckFixtures.ProjectReferences("../Core/Core.csproj")));
        _ = _consumer.Temp.WriteFile("repo/App/Thing.cs", "namespace App\n{\n    public class Thing\n    {\n        public " + usedType + " Part = new " + usedType + "();\n    }\n}\n");
        return _consumer.Temp.WriteFile("repo/Fixture.slnx", "<Solution>\n  <Project Path=\"App/App.csproj\" />\n  <Project Path=\"Core/Core.csproj\" />\n</Solution>\n");
    }

    // The fixture with the generator emitted at test time from `body`, referenced by Core.
    private string GeneratorFixture(string body, string members = "")
    {
        HostileGenerator.Emit(_consumer.Temp.Combine("repo", "gen", "Hostile.Generator.dll"), body, members);
        return EdgeFixture("  <ItemGroup>\n    <Analyzer Include=\"../gen/Hostile.Generator.dll\" />\n  </ItemGroup>\n", "Core.Widget");
    }

    private static void AssertSandboxRefusal(CommandRun run, string words)
    {
        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-SANDBOX", run.Output + run.Error, StringComparison.Ordinal);
        Assert.Contains(words, run.Output + run.Error, StringComparison.Ordinal);
    }

    // The proof file a generator writes into the repository: its process id and PID namespace.
    private static string RanProof(string path)
    {
        return "            string facts = Environment.ProcessId + \" \" + (new FileInfo(\"/proc/self/ns/pid\").LinkTarget ?? \"?\");\n"
            + "            File.WriteAllText(@\"" + path + "\", facts);\n";
    }

    // check --full on the generator fixture whose generator writes its proof (RanProof) and then runs `body`, on a host with
    // a usable sandbox; the generator is asserted to have run. The run and the proof's path.
    private async Task<(CommandRun Run, string Ran)> RunGeneratorAsync(string body)
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_consumer.Repository);
        string ran = _consumer.Temp.Combine("repo", "generator.ran");
        string solution = GeneratorFixture(RanProof(ran) + body);
        CommandRun run = await ArchAsync(environment: null, "check", "--full", solution);
        Assert.True(File.Exists(ran), "the generator did not run: " + run.Describe());
        return (run, ran);
    }

    private static string OwnPidNamespace() => new FileInfo("/proc/self/ns/pid").LinkTarget ?? "?";

    // G1 (#1377): Core's generator writes $HOME/generator.marker and emits Core.Widget, the only Core type App uses, across
    // the forbidden edge. No marker in the host's home, the generator ran in another PID namespace (the load child's sandbox),
    // and the replay brings Core.Widget back: App's reference to Core is used (no SYA1001, which a dropped Widget would
    // raise) and not allowed (SYA1002), and the exit is the finding's, not 0. On the base commit the generator ran in the
    // gate process: the marker is written there.
    [Fact]
    public async Task AGeneratorsSideEffect_StaysInTheSandbox_AndItsOutputStillCarriesTheEdgeAsync()
    {
        (CommandRun run, string ran) = await RunGeneratorAsync(
            "            try { File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable(\"HOME\") ?? \"/nonexistent\", \"generator.marker\"), facts); } catch (Exception) { }\n");

        Assert.False(File.Exists(Path.Combine(_consumer.Home, "generator.marker")), "the generator wrote the host's home: " + run.Describe());
        string[] facts = (await File.ReadAllTextAsync(ran, Token)).Split(' ');
        Assert.NotEqual(OwnPidNamespace(), facts[1], StringComparer.Ordinal);
        Assert.True(run.ExitCode is 1, run.Describe());
        SarifReport report = await SarifReport.ReadAsync(_consumer.SarifPath, Token);
        string results = string.Join(System.Environment.NewLine, report.Results);
        Assert.Empty(report.ProblemIds);
        Assert.False(report.Of("SYA1001").Any(), "App's only use of Core is the generated Core.Widget; SYA1001 means the replay dropped it: " + results);
        SarifResult edge = Assert.Single(report.Of("SYA1002"));
        Assert.Equal("App/App.csproj", edge.ArtifactPath);
        Assert.Contains("no rule in architecture.yaml allows App to use Core", edge.Message, StringComparison.Ordinal);
    }

    // G2: the generator ends its process with exit 0 while the forbidden edge exists. The process it ends is the load child,
    // which leaves no result: SY-SANDBOX, exit 2, never the 0 of a green verdict. On the base commit it ended the gate itself
    // with 0, a false green.
    [Fact]
    public async Task AGeneratorThatExitsZero_IsSySandboxNeverAGreenVerdictAsync()
    {
        (CommandRun run, _) = await RunGeneratorAsync("            Environment.Exit(0);\n");

        AssertSandboxRefusal(run, "the workspace load result was refused: the result file ");
    }

    // T1: a design-time target (BeforeTargets CoreCompile, DesignTimeBuild only, so the restore does not run it) writes a
    // marker into the real $HOME, into the run's packages folder ($(NUGET_PACKAGES), #1369 S3) and into the host packages root
    // ($(NUGET_FALLBACK_PACKAGES)), records whether the run-folder write went through, and writes a proof into the repository.
    // The proof shows it ran; the run-folder write was refused and no marker exists: the load sandbox binds all three
    // read-only. The writes ignore their exit code: MSBuildWorkspace reports every MSBuild warning of the design-time build as
    // a Failure diagnostic, so a failed Exec, even one with ContinueOnError, ends the load with SY-LOAD (fail closed); this row
    // looks past that to the load's own verdict. On the base commit the design-time build ran on the host and wrote the home
    // and the gate's packages folder.
    [Fact]
    public async Task ADesignTimeTarget_LeavesNoMarkerInTheHomeOrThePackagesFoldersAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_consumer.Repository);
        string homeMarker = Path.Combine(_consumer.Home, "designtime.marker");
        string hostMarker = Path.Combine(_consumer.HostRoot, "designtime.marker");
        string target = "  <Target Name=\"PlantDesignTime\" BeforeTargets=\"CoreCompile\" Condition=\"'$(DesignTimeBuild)' == 'true'\">\n"
            + "    <WriteLinesToFile File=\"$(MSBuildProjectDirectory)/designtime.ran\" Lines=\"ran\" Overwrite=\"true\" />\n"
            + "    <Exec IgnoreExitCode=\"true\" IgnoreStandardErrorWarningFormat=\"true\" Command=\"echo planted &gt; &quot;" + homeMarker + "&quot;\" />\n"
            + "    <Exec IgnoreExitCode=\"true\" IgnoreStandardErrorWarningFormat=\"true\" Command=\"echo planted &gt; &quot;$(NUGET_FALLBACK_PACKAGES)/designtime.marker&quot;\" />\n"
            + "    <Exec IgnoreExitCode=\"true\" IgnoreStandardErrorWarningFormat=\"true\" Command=\"if (echo planted &gt; &quot;$(NUGET_PACKAGES)/designtime.marker&quot;) 2&gt;/dev/null; then echo wrote; else echo refused; fi &gt; &quot;$(MSBuildProjectDirectory)/run-folder.write&quot;\" />\n"
            + "  </Target>\n";
        string solution = EdgeFixture(target);

        CommandRun run = await ArchAsync(environment: null, "check", "--full", solution);

        Assert.True(File.Exists(_consumer.Temp.Combine("repo", "Core", "designtime.ran")), "the design-time target did not run: " + run.Describe());
        Assert.False(File.Exists(homeMarker), "the design-time build wrote the home: " + run.Describe());
        Assert.False(File.Exists(hostMarker), "the design-time build wrote the host packages root: " + run.Describe());
        Assert.Equal("refused", (await File.ReadAllTextAsync(_consumer.Temp.Combine("repo", "Core", "run-folder.write"), Token)).Trim(), StringComparer.Ordinal);
        Assert.True(run.ExitCode is 1, run.Describe());
    }

    // T2 (new path only; the base commit has no result file): repository code in the load child forges the answer after the
    // child wrote it - a generator's ProcessExit handler replaces the result with a link to it, grows it past the 128 MiB bound
    // (sparse), or flips one character of its nonce. Each is SY-SANDBOX, exit 2: the child did not deliver a valid answer.
    [Theory]
    [InlineData("link", "string moved = result + \".real\"; File.Move(result, moved); File.CreateSymbolicLink(result, moved);", "the workspace load result was refused: the result file ")]
    [InlineData("oversized", "using (FileStream stream = new FileStream(result, FileMode.Open, FileAccess.Write)) { stream.SetLength(128L * 1024 * 1024 + 1); }", "the workspace load result was refused: the result file ")]
    [InlineData("nonce", "string text = File.ReadAllText(result); int at = text.IndexOf(\"\\\"nonce\\\":\\\"\", StringComparison.Ordinal) + 9; File.WriteAllText(result, text.Substring(0, at) + (text[at] == '0' ? '1' : '0') + text.Substring(at + 1));", "the result's nonce is not the one the request carried")]
    public async Task AResultForgedAfterTheChildWroteIt_IsSySandboxAsync(string forgery, string forge, string words)
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_consumer.Repository);
        string forged = _consumer.Temp.Combine("repo", "forged.ran");
        string members = "    private static bool _hooked;\n\n"
            + "    private static void Forge()\n    {\n"
            + "        string[] args = Environment.GetCommandLineArgs();\n"
            + "        int index = Array.IndexOf(args, \"--request\");\n"
            + "        if (index < 0 || index + 1 >= args.Length) { return; }\n"
            + "        foreach (string result in Directory.GetFiles(Path.GetDirectoryName(args[index + 1])!, \"load-result-*.json\"))\n        {\n"
            + "            " + forge + "\n"
            + "            File.AppendAllText(@\"" + forged + "\", \"" + forgery + "\\n\");\n"
            + "        }\n    }\n";
        string solution = GeneratorFixture("            if (!_hooked) { _hooked = true; AppDomain.CurrentDomain.ProcessExit += (_, _) => Forge(); }\n", members);

        CommandRun run = await ArchAsync(environment: null, "check", "--full", solution);

        Assert.True(File.Exists(forged), "the forgery did not run: " + run.Describe());
        AssertSandboxRefusal(run, words);
    }

    // T2, before the write: a design-time target finds the load request in its own PID namespace and plants a link where the
    // child will write its result. The child's exclusive create fails, and the gate refuses the child's answer: SY-SANDBOX,
    // exit 2.
    [Fact]
    public async Task AResultPathPlantedWithALinkBeforeTheChildWrites_IsSySandboxAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_consumer.Repository);
        string planted = _consumer.Temp.Combine("repo", "planted.ran");
        _ = _consumer.Temp.WriteFile(
            "repo/plant.sh",
            "req=$(for f in /proc/[0-9]*/cmdline; do tr '\\000' '\\n' < \"$f\" 2>/dev/null | grep 'load-request.json$'; done | head -n 1)\n"
            + "[ -n \"$req\" ] || exit 0\n"
            + "d=$(dirname \"$req\")\n"
            + "ln -s load-request.json \"$d/load-result-0.json\" && echo \"$d\" > '" + planted + "'\n");
        const string target = "  <Target Name=\"PlantLink\" BeforeTargets=\"CoreCompile\" Condition=\"'$(DesignTimeBuild)' == 'true'\">\n"
            + "    <Exec ContinueOnError=\"true\" Command=\"sh ../plant.sh\" />\n"
            + "  </Target>\n";
        string solution = EdgeFixture(target);

        CommandRun run = await RunAsync(environment: null, "check", "--full", solution);

        Assert.True(File.Exists(planted), "the link was not planted: " + run.Describe());
        AssertSandboxRefusal(run, "the workspace load result was refused: ");
    }

    // The rewrite of ProjectReferenceReaderEnvironmentTests (#1369): the project evaluation runs in the load child, whose
    // environment is the gate's allowlist - a planted MSBUILDENABLEALLPROPERTYFUNCTIONS, DOTNET_ROOT and an unlisted variable
    // are not there, NUGET_PACKAGES is the load's own packages folder under TMPDIR, not the host's, and the host's root is
    // NUGET_FALLBACK_PACKAGES (#1369 S3). DOTNET_HOST_PATH is the pinned dotnet
    // (the one running this process), PATH starts with the trusted dotnet folder, and no startup hook is set. The project reads
    // them into the version property, which SY-POLICYVERSION quotes.
    [Fact]
    public async Task TheLoadChildsEvaluation_SeesTheAllowlistedEnvironmentAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_consumer.Repository);
        _ = _consumer.Temp.WriteFile(
            "repo/Directory.Build.props",
            "<Project>\n  <PropertyGroup>\n    <Sy11aAnalyzersVersion>{$(NUGET_PACKAGES)}[$(MSBUILDENABLEALLPROPERTYFUNCTIONS)][$(SY11A_PLANTED)][$(NUGET_FALLBACK_PACKAGES)][$(DOTNET_HOST_PATH)][$(DOTNET_ROOT)][$(DOTNET_STARTUP_HOOKS)][$(PATH)]</Sy11aAnalyzersVersion>\n  </PropertyGroup>\n</Project>\n");
        string solution = EdgeFixture(string.Empty);
        Dictionary<string, string> environment = _consumer.Environment();
        environment["MSBUILDENABLEALLPROPERTYFUNCTIONS"] = "1";
        environment["SY11A_PLANTED"] = "planted";
        // A missing host packages root is created read-only since #1425, so the host's value is a creatable folder under the
        // row's temp directory, beside (not under) the test-owned HOME; since #1369 S3 the load child reads it as NuGet's
        // fallback folder by its real path.
        string hostPackages = _consumer.Temp.Combine("host-nuget-packages");
        environment["NUGET_PACKAGES"] = hostPackages;
        environment["DOTNET_ROOT"] = "/host/dotnet-root";
        string dotnet = DotnetHost.Resolve();

        CommandRun run = await ArchAsync(environment, "check", "--full", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        string problem = await _consumer.ProblemMessageAsync("SY-POLICYVERSION", Token);
        string runFolder = "App uses Sy11a.Analyzers {" + Path.Combine(Sy11a.Gate.PathHelper.ResolveFinal(_consumer.Tmp) ?? _consumer.Tmp, "sy11a-arch-packages-");
        string expected = "}[][][" + Sy11a.Gate.PathHelper.ResolveFinal(hostPackages) + "][" + dotnet + "][][][" + Path.GetDirectoryName(dotnet) + Path.PathSeparator;
        Assert.True(problem.Contains(runFolder, StringComparison.Ordinal), "expected " + runFolder + System.Environment.NewLine + problem + System.Environment.NewLine + run.Describe());
        Assert.True(problem.Contains(expected, StringComparison.Ordinal), "expected " + expected + System.Environment.NewLine + problem + System.Environment.NewLine + run.Describe());
        Assert.DoesNotContain("planted", problem + run.Output + run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("/host/dotnet-root", problem + run.Output + run.Error, StringComparison.Ordinal);
    }

    // #1369 review minor 2: with the phase switch on, the parent echoes the load child's output lines that have exactly the
    // shape of a child phase line and are shorter than 80 characters; a longer one is skipped (before any copy of it is
    // made). Core's generator writes the lines to the child's stdout. A control row: the base commit's bound was the same.
    [Fact]
    public async Task OnlyShortChildPhaseLines_AreEchoedAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_consumer.Repository);
        const string prefix = "phase: load.child.";
        const string shortLine = prefix + "planted 1.00s";
        string longestLine = prefix + new string('a', 55) + " 1.00s";
        string boundLine = prefix + new string('b', 56) + " 1.00s";
        string hugeLine = prefix + new string('c', 100_000) + " 1.00s";
        Assert.Equal(79, longestLine.Length);
        Assert.Equal(80, boundLine.Length);
        string solution = GeneratorFixture(
            "            Console.Out.WriteLine(\"" + shortLine + "\");\n"
            + "            Console.Out.WriteLine(\"" + longestLine + "\");\n"
            + "            Console.Out.WriteLine(\"" + boundLine + "\");\n"
            + "            Console.Out.WriteLine(\"" + prefix + "\" + new string('c', 100000) + \" 1.00s\");\n"
            + "            Console.Out.Flush();\n");
        Dictionary<string, string> environment = _consumer.Environment();
        environment[Sy11a.Gate.PhaseTiming.SwitchVariable] = "1";

        CommandRun run = await ArchAsync(environment, "check", "--full", solution);

        Assert.True(run.ExitCode is 1, run.Describe());
        string[] lines = [.. run.Error.Split('\n').Select(static line => line.TrimEnd('\r'))];
        Assert.Contains(shortLine, lines, StringComparer.Ordinal);
        Assert.Contains(longestLine, lines, StringComparer.Ordinal);
        Assert.DoesNotContain(boundLine, lines, StringComparer.Ordinal);
        Assert.DoesNotContain(lines, line => line.StartsWith(prefix + "ccc", StringComparison.Ordinal));
        Assert.DoesNotContain(hugeLine, run.Output + run.Error, StringComparison.Ordinal);
    }

    // Two loads of the same fixture - a generator whose output the replay brings back across a forbidden edge - give
    // byte-identical SARIF: the parallel parse, the concurrent compile and the read-failure order leave no trace in the report.
    [Fact]
    public async Task TwoLoadsOfOneFixture_GiveByteIdenticalSarifAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_consumer.Repository);
        string solution = GeneratorFixture(string.Empty);

        CommandRun first = await ArchAsync(environment: null, "check", "--full", solution);
        byte[] firstSarif = await File.ReadAllBytesAsync(_consumer.SarifPath, Token);
        CommandRun second = await ArchAsync(environment: null, "check", "--full", solution);
        byte[] secondSarif = await File.ReadAllBytesAsync(_consumer.SarifPath, Token);

        Assert.True(first.ExitCode is 1 && second.ExitCode is 1, first.Describe() + second.Describe());
        _ = Assert.Single((await SarifReport.ReadAsync(_consumer.SarifPath, Token)).Of("SYA1002"));
        Assert.True(firstSarif.AsSpan().SequenceEqual(secondSarif), "the two loads' SARIF differ:" + System.Environment.NewLine + System.Text.Encoding.UTF8.GetString(firstSarif) + System.Environment.NewLine + System.Text.Encoding.UTF8.GetString(secondSarif));
        Assert.Equal(first.Output, second.Output);
    }
}
