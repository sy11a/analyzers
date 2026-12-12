using System.Globalization;
using System.Text.Json;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Cli;

// One Stryker pair run (case 0002 M4, T42 / T45; R-090, R-093): the
// pinned Stryker install, the per-run directory and config file, the
// run request, the invocation, the report read, the hard-kill report,
// and the `--mutate` pattern build the affected flow needs. It lives
// apart from `MutateCommand`, which is over the SYA0103 coupling limit
// when the per-pair machinery lives in it (0003 R-050); `MutateCommand`
// stays the flow entry (`RunOnePairCoreAsync` delegates here). Stryker
// itself is still started by `StrykerRunner` on
// `Sy11a.Gate.DedicatedThreadProcessStarter`'s dedicated thread, with the lease
// held for the process's life (#312); nothing here starts a process
// any other way.
internal static class StrykerPairRun
{
    // The shared per-pair Stryker invocation (R-090, R-093): writes
    // the per-run dir and config file, runs Stryker, reads the JSON
    // report link-safely (#884) into the typed model. The caller
    // passes the patterns, the production project's resolved
    // LangVersion (into the config's `language-version`, #1541 - the
    // mutation build's dialect is decided there, not by MSBuild) and
    // the per-run hard timeout (null for `--full`, R-093). Returns
    // `Run` on a clean run, `ToolFailure` on any I/O, hash, exit-code
    // or report error.
    internal static async Task<MutateCommand.PairOutcome> RunAsync(
        TestProject testProject,
        string productionProjectPath,
        IReadOnlyList<string> patterns,
        TimeSpan? hardTimeout,
        string repositoryRoot,
        string strykerExecutablePath,
        string strykerVersionDirectory,
        string tempRoot,
        CancellationToken cancellationToken,
        string? languageVersion = null)
    {
        (string RunTempDirectory, string ConfigPath, string OutputDirectory)? prepared = await PrepareStrykerRunAsync(
            tempRoot, productionProjectPath, testProject, patterns, languageVersion).ConfigureAwait(false);
        if (prepared is null)
        {
            return MutateCommand.PairOutcome.ToolFailure();
        }

        StrykerRunRequest request = await BuildStrykerRequestAsync(
            testProject, strykerExecutablePath,
            strykerVersionDirectory, prepared.Value.RunTempDirectory, prepared.Value.ConfigPath, prepared.Value.OutputDirectory,
            repositoryRoot, cancellationToken).ConfigureAwait(false);

        StrykerRunResult? run = await InvokeStrykerAsync(request, testProject.Name, hardTimeout, cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            return MutateCommand.PairOutcome.ToolFailure();
        }

        MutationRunResult? result = await ReadStrykerReportAsync(
            run, testProject.Name, productionProjectPath, testProject.Tier.Tier,
            hardTimeout, prepared.Value.OutputDirectory, prepared.Value.RunTempDirectory, repositoryRoot).ConfigureAwait(false);
        return result is null ? MutateCommand.PairOutcome.ToolFailure() : MutateCommand.PairOutcome.Run(result);
    }

    // The Stryker install: the same pinned tool for `--affected` and
    // `--full` (R-090, R-093). A failed install (hash mismatch,
    // download failure, dotnet tool install non-zero) writes the
    // `sy11a-test` stderr line and returns null; the caller exits 2.
    internal static async Task<MutateCommand.StrykerInstall?> EnsureStrykerAsync(CancellationToken cancellationToken)
    {
        try
        {
            StrykerInstaller installer = StrykerInstaller.CreateDefault();
            StrykerInstallResult installResult = await installer.EnsureInstalledAsync(cancellationToken).ConfigureAwait(false);
            if (!installResult.IsSuccess)
            {
                await Console.Error.WriteLineAsync($"sy11a-test: could not install Stryker: {installResult.FailureMessage}", cancellationToken).ConfigureAwait(false);
                return null;
            }

            return new MutateCommand.StrykerInstall(installResult.ExecutablePath!, installResult.VersionDirectory!);
        }

        // #1094 (the #972 review's minor 1): the cache root cannot be computed
        // under a home that is not an absolute path, and the pinned tool lives
        // under it. The refusal is answered with this tool's own failure shape
        // - the stderr line and the exit 2 the caller gives - and never as an
        // exception out of the run.
        catch (ToolCacheRootException ex)
        {
            // The catch reports a failure, so the line carries no token:
            // it must reach the operator even when the run was cancelled.
            await Console.Error.WriteLineAsync($"sy11a-test: could not install Stryker: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }
        catch (IOException ex)
        {
            await Console.Error.WriteLineAsync($"sy11a-test: could not install Stryker: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }
        catch (UnauthorizedAccessException ex)
        {
            await Console.Error.WriteLineAsync($"sy11a-test: could not install Stryker: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }
    }

    // The per-run dir and the Stryker config file together form the
    // inputs of one Stryker invocation (R-090, lab L2). They share an
    // I/O step: the per-run dir holds the config file and the `out/`
    // subdirectory the bwrap sandbox reuses, and a failure to write
    // either means the run cannot start. The I/O errors map to the
    // same tool-failure shape as a Stryker crash. The three paths are
    // returned as a tuple to keep `MutateCommand`'s and this type's
    // coupling under the SYA0103 limit (0003 R-050).
    private static async Task<(string RunTempDirectory, string ConfigPath, string OutputDirectory)?> PrepareStrykerRunAsync(
        string tempRoot,
        string productionProjectPath,
        TestProject testProject,
        IReadOnlyList<string> patterns,
        string? languageVersion)
    {
        try
        {
            string runTempDirectory = CreateStrykerRunDirectory(tempRoot, out string configPath, out string outputDirectory);
            StrykerConfig.Write(
                configPath,
                projectFileName: Path.GetFileName(productionProjectPath),
                mutatePatterns: patterns,
                additionalTimeout: TimeSpan.FromMinutes(testProject.Tier.Minutes),
                // #1541: the mutation build compiles the production sources with
                // Stryker's own Roslyn and takes its dialect from this config, so
                // the production project's LangVersion fact travels here.
                languageVersion: languageVersion);
            return (runTempDirectory, configPath, outputDirectory);
        }
        catch (IOException ex)
        {
            await Console.Error.WriteLineAsync($"sy11a-test: could not prepare Stryker run: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }
        catch (UnauthorizedAccessException ex)
        {
            await Console.Error.WriteLineAsync($"sy11a-test: could not prepare Stryker run: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }
    }

    // Creates the per-run directory and the out/ subdirectory the
    // sandbox needs (R-090, lab L2): the small-tier sandbox mounts
    // a fresh tmpfs at /tmp, so the per-run dir and the out/ dir
    // must exist on the host before bwrap is started, and the bwrap
    // `--bind` argument is the per-run dir (so both the config file
    // and the out/ dir are visible at their absolute paths inside
    // the sandbox).
    private static string CreateStrykerRunDirectory(string tempRoot, out string configPath, out string outputDirectory)
    {
        string runTempDirectory = Path.Combine(tempRoot, "stryker", Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(runTempDirectory);
        configPath = Path.Combine(runTempDirectory, "stryker-config.json");
        outputDirectory = Path.Combine(runTempDirectory, "out");
        _ = Directory.CreateDirectory(outputDirectory);
        return runTempDirectory;
    }

    private static async Task<StrykerRunRequest> BuildStrykerRequestAsync(
        TestProject testProject,
        string strykerExecutablePath,
        string strykerVersionDirectory,
        string runTempDirectory,
        string configPath,
        string outputDirectory,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        List<string> arguments =
        [
            "--config-file", configPath,
            "--output", outputDirectory,
            "--skip-version-check",
        ];
        string testProjectSourceDirectory = Path.GetDirectoryName(testProject.ProjectPath)!;
        // Only the sandboxed small-tier run needs the NuGet packages
        // folder; medium runs use the host packages folder directly. A host
        // that cannot be resolved gives no packages folder, exactly as the
        // resolve itself answers null.
        string? dotnet = string.Equals(testProject.Tier.Tier, "small", StringComparison.Ordinal)
            ? HostPackagesRoot.ResolveDotnetOrNull()
            : null;
        string? nugetPackagesDirectory = dotnet is null
            ? null
            : await HostPackagesRoot.ResolveAsync(dotnet, cancellationToken).ConfigureAwait(false);
        return new StrykerRunRequest(
            StrykerExecutablePath: strykerExecutablePath,
            StrykerVersionDirectory: strykerVersionDirectory,
            StrykerArguments: arguments,
            RunTempDirectory: runTempDirectory,
            TestProjectSourceDirectory: testProjectSourceDirectory,
            RepositoryRoot: repositoryRoot,
            Tier: testProject.Tier.Tier,
            NuGetPackagesDirectory: nugetPackagesDirectory);
    }

    private static async Task<StrykerRunResult?> InvokeStrykerAsync(
        StrykerRunRequest request,
        string testProjectName,
        TimeSpan? hardTimeout,
        CancellationToken cancellationToken)
    {
        try
        {
            return await StrykerRunner.RunAsync(request, hardTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            await Console.Error.WriteLineAsync($"sy11a-test: Stryker crashed for {testProjectName}: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }
    }

    // The report read of one finished Stryker run: a hard kill and a
    // non-zero exit are the tool failures they always were (R-090),
    // and the report itself is read link-safely (#884): the per-run
    // directory is the sandbox's one writable bind, and inside that
    // sandbox run the repository's own test hosts — the same adversary
    // the results directory has — so RunResultFile walks the way,
    // refuses a link, a FIFO or anything that is not a regular file,
    // and bounds the read at the mutation-report cap. A refusal or a
    // missing file is the mutate tool-failure: a `sy11a-test` stderr
    // line and the null `RunAsync` maps to `ToolFailure`, never a
    // crash and never a link target's bytes. Internal for its unit
    // test (the planted-report rows drive the read directly; the
    // pair-run entry would need a Stryker process).
    internal static async Task<MutationRunResult?> ReadStrykerReportAsync(
        StrykerRunResult run,
        string testProjectName,
        string productionProjectPath,
        string tier,
        TimeSpan? hardTimeout,
        string outputDirectory,
        string runTempDirectory,
        string repositoryRoot)
    {
        // A kill is its own outcome: the per-run time bound elapsed,
        // the process tree is dead, and `StrykerRunner` left
        // `ExitCode` at the sentinel. Read `HardKilled` before the
        // exit code so a kill never ends as "Stryker exited ..."
        // (R-090: the hang guard is a tool-failure path distinct
        // from "Stryker exited non-zero"). A null bound never
        // hard-kills (R-093): `HardKilled` is only true when a
        // bound was active.
        if (run.HardKilled)
        {
            await ReportHardKillAsync(testProjectName, hardTimeout).ConfigureAwait(false);
            return null;
        }

        if (run.ExitCode is not 0)
        {
            string exitCodeText = run.ExitCode.ToString(CultureInfo.InvariantCulture);
            await Console.Error.WriteLineAsync(
                $"sy11a-test: Stryker exited {exitCodeText} for {testProjectName}. Output tail:{Environment.NewLine}{OutputTail.TailWithFirstException(run.Output, 20)}",
                CancellationToken.None)
                .ConfigureAwait(false);
            if (MutateCommand.SandboxBuildHint(tier, run.Output, testProjectName) is { } hint) { await Console.Error.WriteLineAsync(hint, CancellationToken.None).ConfigureAwait(false); }
            return null;
        }

        string reportPath = Path.Combine(outputDirectory, "reports", "mutation-report.json");
        RunResultRead read = RunResultFile.TryRead(reportPath, runTempDirectory, RunResultFile.MaxMutationReportFileBytes);
        if (read.Missing)
        {
            await Console.Error.WriteLineAsync(
                $"sy11a-test: Stryker report not found at {reportPath}. Output tail:{Environment.NewLine}{OutputTail.Tail(run.Output, 20)}",
                CancellationToken.None)
                .ConfigureAwait(false);
            return null;
        }

        if (read.Text is not { } json)
        {
            await Console.Error.WriteLineAsync(
                $"sy11a-test: could not read Stryker report at {reportPath}: {read.Refusal}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }

        try
        {
            return MutationReportReader.Read(json, testProjectName, Path.GetFileName(productionProjectPath), tier, repositoryRoot);
        }
        catch (JsonException ex)
        {
            await Console.Error.WriteLineAsync($"sy11a-test: Stryker report at {reportPath} is malformed: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }
    }

    // The kill outcome: the bound is formatted in minutes because that
    // is the unit Stryker's per-mutant tier limits are in (R-090);
    // sub-minute precision is not useful to the orchestrator.
    private static async Task ReportHardKillAsync(string testProjectName, TimeSpan? hardTimeout)
    {
        if (hardTimeout is { } bound)
        {
            int boundMinutes = (int)Math.Round(bound.TotalMinutes, MidpointRounding.AwayFromZero);
            string boundText = boundMinutes.ToString(CultureInfo.InvariantCulture);
            await Console.Error.WriteLineAsync(
                $"sy11a-test: Stryker did not finish within {boundText}m for {testProjectName}",
                CancellationToken.None)
                .ConfigureAwait(false);
        }
        else
        {
            await Console.Error.WriteLineAsync($"sy11a-test: Stryker hard-killed without an active bound for {testProjectName}", CancellationToken.None).ConfigureAwait(false);
        }
    }

    // Reads every changed file once and produces both the Stryker
    // `--mutate` patterns and the line-count map `ComputeHardBound`
    // needs for `WholeFile` changes. A deleted file (no head content)
    // is skipped without an entry in either output. A partial change
    // with no ranges is skipped for the same reason - no head ranges,
    // no patterns, no line count (R-070).
    internal static MutatePatterns BuildPatternsForFiles(
        string productionProjectDirectory,
        IReadOnlyList<string> changedFilesUnderProduction,
        ChangedLines changedLines,
        string repositoryRoot)
    {
        List<string> patterns = [];
        Dictionary<string, int> wholeFileLineCounts = [with(StringComparer.Ordinal)];
        foreach (string filePath in changedFilesUnderProduction)
        {
            ChangedFileLines fileLines = changedLines.Files[filePath];

            // A deleted file: present in the change set, no head content
            // to read, and the deletion is the whole change (no head
            // ranges). Skip it - there are no patterns to build and no
            // mutants to score. A partial change with no ranges is the
            // same: a `git diff` with only deletion points and no head
            // line changes, a corner case of R-070.
            if (!fileLines.WholeFile && fileLines.Ranges.Count is 0)
            {
                continue;
            }

            string diskPath = changedLines.GetDiskPath(filePath);
            string text;
            try
            {
                text = File.ReadAllText(Path.Combine(repositoryRoot, diskPath));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new MutateFileReadException(
                    $"could not read changed file {filePath} for Stryker patterns: {ex.Message}",
                    ex);
            }

            if (fileLines.WholeFile)
            {
                wholeFileLineCounts[filePath] = CountLines(text);
            }

            try
            {
                patterns.AddRange(MutateRanges.BuildPatterns(productionProjectDirectory, filePath, fileLines, text));
            }
            catch (ArgumentOutOfRangeException ex)
            {
                throw new MutateFileReadException(
                    $"could not build patterns for {filePath}: {ex.Message}",
                    ex);
            }
        }
        return new MutatePatterns(patterns, wholeFileLineCounts);
    }

    private static int CountLines(string text)
    {
        int count = 0;
        int index = 0;
        while (index <= text.Length)
        {
            int next = text.IndexOf('\n', index, StringComparison.Ordinal);
            if (next < 0)
            {
                if (index < text.Length)
                {
                    count++;
                }
                break;
            }

            count++;
            index = next + 1;
        }

        return count;
    }

    internal sealed record MutatePatterns(List<string> Patterns, Dictionary<string, int> WholeFileLineCounts);
}
