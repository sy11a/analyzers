using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// One `dotnet <verb>` invocation (build or restore) via the shared Gate
// BuildProcess. The build logger dll ships next to the tool's own dll
// (Sy11a.Test.csproj adds a ProjectReference for Sy11a.Gate.BuildLogger; its
// CopyToOutputDirectory puts Sy11a.Gate.BuildLogger.dll in the tool's directory).
// With `-logger:` dotnet build loads it as an MSBuild logger from that location.
// The Parameters string is the file path the logger writes when Shutdown runs.
// The runner carries MSBUILDLOGTASKINPUTS=1 in the extra environment so the
// logger records every task input (Csc included) — the only way the Csc evidence
// T25b and T26b need reaches disk. Restore does not compile, so it omits the
// logger and the property. The run's own restore is sandboxed (TestRestore,
// #1369 S4-1b), and so is its build (BuildAsync, #1369 S4-2b);
// HostRestoreAsync is the vacuity base tree's, still on the host until
// #1369 S4-3.
internal static class TestBuild
{
    private const string Step = "build";

    private const string RunDirectoryPrefix = "sy11a-test-build-";

    public static readonly string LoggerAssemblyPath =
        Path.Combine(AppContext.BaseDirectory, "Sy11a.Gate.BuildLogger.dll");

    // #1369 S4-3: the vacuity base tree's restore still runs on the host
    // (residual until S4-3), with the arguments of the sandboxed restore
    // (ToolRestoreRun.Arguments).
    public static async Task<BuildResult> HostRestoreAsync(
        string target,
        string workingDirectory,
        string dotnetPath,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<string> arguments = ToolRestoreRun.Arguments(Path.GetFullPath(target), globalProperties: null);
        BuildProcessResult result = await BuildProcess.RunAsync(
            dotnetPath, arguments, workingDirectory, environment: null, sandbox: null, cancellationToken)
            .ConfigureAwait(false);
        return new BuildResult(result.ExitCode, result.Output);
    }

    // One build step (#1369 S4-2b) in the gate's tool load sandbox
    // (TestSandboxStep) under the run's decision, with --no-restore and the
    // restore's NuGet pair. The run's temp root is bound by no sandbox
    // (F4), so the logger writes its record into `<run>/build` of the
    // step's own run directory, under the file name of `recordPath` (the
    // name `evidence-NNN.json` is kept); after a build that exited 0 the
    // host copies that folder's regular files into the directory of
    // `recordPath` (ToolRunOutput.CopyBack, which resets it first, so the
    // record of an earlier step - already read - goes, and no forged one
    // survives). The run directory is deleted after the step. The outcome
    // is the build that ran (exit 0 or not) or the refusal, prefixed with
    // the step's RefusalPrefix: the run's decision, the run directory, the
    // plan, a bwrap that did not start, or an output the copy refuses (a
    // link, a folder or another non-regular file). Off the sandboxed
    // platform the build runs unsandboxed and says so on stderr.
    public static async Task<TestBuildOutcome> BuildAsync(
        string target,
        string recordPath,
        string workingDirectory,
        TestSandboxDecision sandbox,
        string dotnetPath,
        BuildKind kind,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recordPath);
        string recordDirectory = Path.GetDirectoryName(Path.GetFullPath(recordPath))
            ?? throw new ArgumentException("the record path names no directory", nameof(recordPath));
        (DirectoryInfo? run, string? refusal) = await TestSandboxStep.OpenRunDirectoryAsync(sandbox, RunDirectoryPrefix, cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            return Refused(refusal ?? "the run directory of the build was not created");
        }

        try
        {
            string output = Path.Combine(run.FullName, "build");
            _ = Directory.CreateDirectory(output);
            string fullTarget = Path.GetFullPath(target);
            string runRecordPath = Path.Combine(output, Path.GetFileName(recordPath));

            // The logger is named in the tool directory the plan binds
            // (#1369 S4-2b review minor 2), known once the plan is. The
            // step's request carries the tool-dir overlay (#1536): the
            // solution this step builds contains Sy11a.Test's own project,
            // whose bin output IS the directory the running tool executes
            // from, and MSBuild's copy targets write the freshly built
            // assemblies of the project and its references into it. A
            // read-only bind failed that build (MSB3021, eight nightly
            // failures); the overlay serves the real directory as its
            // read-only lower layer, the writes land in an upper layer
            // that dies with the sandbox, and the evidence, the build
            // graph and every finding stay exactly what they were.
            ToolLoadResult result = await ToolLoadRun.RunAsync(
                TestSandboxStep.Request(sandbox, dotnetPath, workingDirectory, Step, overlayTool: true),
                toolDirectory => BuildArguments(fullTarget, runRecordPath, kind, TestSandboxStep.InToolDirectory(LoggerAssemblyPath, toolDirectory)),
                run.FullName,
                [new("MSBUILDLOGTASKINPUTS", "1")], cancellationToken).ConfigureAwait(false);
            if (result.Process is not { } process)
            {
                return Refused(result.SandboxRefusal ?? "the build did not run");
            }

            if (process.ExitCode is 0
                && ToolRunOutput.CopyBack(output, recordDirectory, "the build") is { } copyRefusal)
            {
                return Refused(copyRefusal);
            }

            return new TestBuildOutcome(new BuildResult(process.ExitCode, process.Output), SandboxRefusal: null);
        }
        finally
        {
            ToolRunDirectories.Delete(run);
        }
    }

    private static TestBuildOutcome Refused(string refusal) =>
        new(Result: null, TestSandboxStep.RefusalPrefix(Step) + refusal);

    // The arguments of one build step (#1184).
    // Evidence: --no-incremental, so an up-to-date project cannot skip CoreCompile -
    // a skipped Csc is never recorded, and the empty record would silently bypass
    // T25b / T26b. This is the only kind of --full and of a whole-solution build.
    // Incremental: the same build without it; the affected mode builds the whole
    // solution this way once (the earlier incremental build of local-ci made it
    // current) and forces Csc only where the evidence is consumed.
    // ForcedRebuild: -t:Rebuild --no-dependencies. Rebuild runs Clean and Build of
    // the one project, which removes its intermediate assembly and so makes
    // CoreCompile run for certain; that is sturdier than touching a timestamp,
    // which an equal-time or a clock-skewed input can defeat. --no-dependencies
    // keeps the project references out of the rebuild (their outputs are current
    // from the incremental step), so the cost is one Csc per forced project.
    // Every kind runs --no-restore (#1369 S4-1b): the run's sandboxed restore
    // (TestRestore) restored the graph target, which covers every project the
    // run builds; an implicit restore here would run the repository's
    // restore-time targets again on the host and write the host's packages
    // root.
    // `loggerAssemblyPath` is the logger the sandboxed build loads, in the
    // tool directory its plan binds; LoggerAssemblyPath when not given.
    internal static string[] BuildArguments(string fullTarget, string recordPath, BuildKind kind, string? loggerAssemblyPath = null)
    {
        List<string> arguments = ["build", fullTarget, .. KindArguments(kind)];
        arguments.AddRange(
        [
            "--no-restore",
            "-p:UseMicrosoftTestingPlatformRunner=true",
            "-nologo",
            "-noAutoResponse",
            "-nodeReuse:false",
            // MSBuild's -logger: takes a <type>,<assembly>[;<parameters>] triple; the
            // logger splits Parameters on the first ';' so the record path sits
            // after the ';' and the logger sees it.
            "-logger:Sy11a.Gate.BuildLogger.Sy11aBuildLogger," + (loggerAssemblyPath ?? LoggerAssemblyPath) + ";" + recordPath,
        ]);
        return [.. arguments];
    }

    private static string[] KindArguments(BuildKind kind)
    {
        return kind switch
        {
            BuildKind.Evidence => ["--no-incremental"],
            BuildKind.ForcedRebuild => ["-t:Rebuild", "--no-dependencies"],
            BuildKind.Incremental => [],
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unknown build kind"),
        };
    }
}
