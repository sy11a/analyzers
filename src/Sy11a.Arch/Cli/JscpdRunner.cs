using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Arch.Cli;

// Runs the pinned jscpd binary (spec R-040, R-041; lab facts). The runner is a thin wrapper
// around `jscpd` invoked via the cache-installed path, with the gate-owned config file that
// blocks a consumer's own `.jscpd.json` or `package.json` from changing the result. The
// config also pins the scan list: the `path` array of the solution's compiled .cs files
// (`JscpdSources`, R-040, #287), so no positional scan root is passed and jscpd never scans
// loose C# outside the solution. That list is the single authority on what is scanned: no
// `ignore` glob is passed or written any more, because jscpd matched the globs against the
// absolute `path` entries — a repository checked out under any parent directory named
// `bin` or `obj` (`/home/u/bin/repo`) made every file match `**/bin/**` and jscpd analyzed
// no files without an error (measured, 5.4.1). The `.git`/`bin`/`obj` exclusion therefore
// lives in `JscpdSources`, on the repo-relative path. Exit 0 and 1 are results (the JSON
// in `--output` is the data); any other exit or a missing JSON is a `SY-JSCPD` tool
// failure with the tail of stderr.
//
// The temp dir holds the JSON report and the gate-owned `.jscpd.json`; the runner deletes
// it after the run. The runner never passes `--changed`, `--baseline` or `--update-baseline`
// (they write `.jscpd-baseline.json` into the repository, decision 0006) and never passes
// `--fail-on-new-clones` (the JSON's `isNew` is the truth).
internal static class JscpdRunner
{
    // The CLI flags that do not depend on the mode.
    private static readonly string[] _modeAgnostic =
    [
        "--format", "csharp",
        "--ignore-identifiers",
        "--ignore-literals",
        "--reporters", "json",
        "--silent",
        // The scan list is the config's `path` array, so no positional path is passed
        // (measured: a positional path overrides the array and jscpd scans everything
        // again). With several paths jscpd otherwise names each file relative to the path
        // argument it came from (`Cli/BuildClassifier.cs` for two different projects),
        // so `--absolute` keeps the report's names unambiguous;
        // `ClonePass.RepoRelative` trims them back to repo-relative form.
        "--absolute",
    ];

    // Public API: a single jscpd run. The output JSON lives under `tempDir/jscpd-report.json`
    // (jscpd's default name when `--reporters json` writes a single file). `extraFlags`
    // are appended after the mode-agnostic ones so the caller can add
    // `--baseline-from-ref <ref>` (affected runs) or `--max-gap-lines <n>` (advisory run).
    public static async Task<JscpdRunResult> RunAsync(
        JscpdPlatform platform,
        string jscpdExecutablePath,
        string repositoryRoot,
        string tempDir,
        IReadOnlyList<string> sources,
        IReadOnlyList<string> extraFlags,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentException.ThrowIfNullOrWhiteSpace(jscpdExecutablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(tempDir);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(extraFlags);

        // A solution with no hand-written .cs file must not start jscpd (R-040, #287):
        // with nothing to scan jscpd falls back to its default scan root — the working
        // directory, i.e. the whole repository. An empty successful report is the
        // truthful result: no duplicates, nothing scanned.
        if (sources.Count is 0)
        {
            return JscpdRunResult.Ok(new JscpdReport());
        }

        string configPath = Path.Combine(tempDir, ".jscpd.json");
        string reportPath = Path.Combine(tempDir, "jscpd-report.json");

        // The two steps before the process starts, each with its own failure
        // answer below: the temp dir (the report and the config live there)
        // and the gate-owned config file.
        string? tempProblem = TryPrepareTemp(tempDir);
        if (tempProblem is not null)
        {
            return JscpdRunResult.Fail(tempProblem);
        }

        JscpdRunResult? configProblem = await TryWriteConfigAsync(configPath, sources, cancellationToken).ConfigureAwait(false);
        if (configProblem is not null)
        {
            return configProblem;
        }

        List<string> arguments = BuildArguments(extraFlags, tempDir, configPath);

        (int exitCode, string output, JscpdRunResult? failure) = await StartAndCaptureAsync(jscpdExecutablePath, arguments, repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        if (exitCode is not (0 or 1))
        {
            return JscpdRunResult.Fail($"jscpd exited with code {exitCode.ToString(CultureInfo.InvariantCulture)}: {OutputTail.Tail(output, 20)}");
        }

        return await TryReadReportAsync(reportPath, output, cancellationToken).ConfigureAwait(false);
    }

    // Starts the pinned binary and captures its full output, the run part of
    // `RunAsync` above. The start answers first (#1094, the #972 review's
    // minor 1): the pinned jscpd binary runs by its full path or not at all -
    // a relative path (the cache root under a relative HOME, say) would have
    // the kernel search the gate's own, unfiltered PATH, and an entry under
    // the checkout would then be the program the duplicate detector runs.
    // The shared factory refuses such a path by throwing, and the throw
    // happens while the start info is built - outside the caller's try - so
    // it is answered here, as the runner's own failure (the SY-JSCPD tool
    // problem the caller maps it to), never an exception out of the run.
    // The exit code is meaningless with a failure (the caller returns the
    // failure first); -1 is the "did not run" value.
    private static async Task<(int ExitCode, string Output, JscpdRunResult? Failure)> StartAndCaptureAsync(
        string jscpdExecutablePath,
        IReadOnlyList<string> arguments,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(jscpdExecutablePath))
        {
            return (-1, string.Empty, JscpdRunResult.Fail(
                $"the jscpd executable is not a fully qualified path, never a bare name the PATH would search (#972): {jscpdExecutablePath}"));
        }

        ProcessStartInfo startInfo = BuildStartInfo(jscpdExecutablePath, arguments, repositoryRoot);

        using Process process = new() { StartInfo = startInfo };
        if (!TryStart(process, jscpdExecutablePath, out string? startError))
        {
            return (-1, string.Empty, JscpdRunResult.Fail(startError ?? $"could not start jscpd at '{jscpdExecutablePath}'"));
        }

        string output = await RunAsync(process, cancellationToken).ConfigureAwait(false);
        return (process.ExitCode, output, null);
    }

    // Reads and parses the JSON report jscpd wrote into `--output`. The captured process
    // `output` is only used to explain a missing report file.
    private static async Task<JscpdRunResult> TryReadReportAsync(string reportPath, string output, CancellationToken cancellationToken)
    {
        if (!File.Exists(reportPath))
        {
            return JscpdRunResult.Fail($"jscpd produced no report at '{reportPath}': {OutputTail.Tail(output, 20)}");
        }

        JscpdReport? report;
        try
        {
            string json = await File.ReadAllTextAsync(reportPath, cancellationToken).ConfigureAwait(false);
            report = JsonSerializer.Deserialize<JscpdReport>(json, JscpdJson.Options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return JscpdRunResult.Fail($"could not read jscpd report at '{reportPath}': {ex.Message}");
        }

        return report is null
            ? JscpdRunResult.Fail($"jscpd report at '{reportPath}' was empty or null")
            : JscpdRunResult.Ok(report);
    }

    private static string? TryPrepareTemp(string tempDir)
    {
        try
        {
            _ = Directory.CreateDirectory(tempDir);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"could not create jscpd temp directory '{tempDir}': {ex.Message}";
        }
    }

    // Writes the gate-owned config file — the one JSON config that ships with the gate,
    // every flag pinned here. jscpd reads `.jscpd.json` / `.config/jscpd.json` /
    // `package.json` from the repository, so the only way to keep a consumer from
    // changing the result is to pass `--config` pointing at a gate-owned file outside
    // the repository (and the temp dir is exactly that). `BuildConfigJson` serialises
    // with `Utf8JsonWriter` (a source path can contain quotes or backslashes that JSON
    // must escape) and emits UTF-8 without a BOM: jscpd's cosmiconfig loader chokes on
    // a BOM at byte 0 (`expected value at line 1 column 1`), and the BOM is otherwise
    // useless here.
    private static async Task<JscpdRunResult?> TryWriteConfigAsync(string configPath, IReadOnlyList<string> sources, CancellationToken cancellationToken)
    {
        byte[] json = BuildConfigJson(sources);
        try
        {
            await File.WriteAllBytesAsync(configPath, json, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return JscpdRunResult.Fail($"could not write jscpd config '{configPath}': {ex.Message}");
        }
    }

    // The per-run config body: `format` and the `path` array (R-040, #287) — no `ignore`
    // array, because the scan list from `JscpdSources` is the single authority on what
    // is scanned (see the class comment for why the globs had to go). The paths are
    // absolute on purpose: jscpd resolves relative config paths against the config's own
    // directory, and the config lives in the gate's temp dir outside the repository, so
    // relative paths would scan nothing (or the wrong thing).
    private static byte[] BuildConfigJson(IReadOnlyList<string> sources)
    {
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("format", "csharp");

            writer.WritePropertyName("path");
            writer.WriteStartArray();
            foreach (string source in sources)
            {
                writer.WriteStringValue(source);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    private static List<string> BuildArguments(IReadOnlyList<string> extraFlags, string tempDir, string configPath)
    {
        List<string> arguments =
        [
            with(_modeAgnostic.Length + extraFlags.Count + 8),
            .. _modeAgnostic,
            "--output",
            tempDir,
            "--config",
            configPath,
            "--min-tokens",
            JscpdPolicy.MinTokens.ToString(CultureInfo.InvariantCulture),
            .. extraFlags,
        ];
        return arguments;
    }

    private static bool TryStart(Process process, string jscpdExecutablePath, out string? error)
    {
        try
        {
            if (process.Start())
            {
                // #1481: the child's stdin is a pipe closed right after the
                // start - jscpd reads end-of-file, never the caller's
                // terminal; a failed close has killed the tree and is the
                // could-not-start answer.
                string? closeFailure = ChildProcessStartInfo.CloseStandardInput(process);
                error = closeFailure is null ? null : $"could not start jscpd at '{jscpdExecutablePath}': {closeFailure}";
                return closeFailure is null;
            }
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            error = $"could not start jscpd at '{jscpdExecutablePath}': {ex.Message}";
            return false;
        }
        catch (InvalidOperationException ex)
        {
            error = $"could not start jscpd at '{jscpdExecutablePath}': {ex.Message}";
            return false;
        }

        error = $"could not start jscpd at '{jscpdExecutablePath}'";
        return false;
    }

    // The shared ProcessStartInfo shape for the jscpd invocation: the
    // `ChildProcessStartInfo.Create` factory's redirected/no-shell/no-window
    // output and one-entry-per-argument list, then GitEnvironment (#893) —
    // ApplyEnvironment, not Apply, because jscpd is not git: Apply's
    // `-c protocol.allow=never` would land in front of jscpd's own
    // arguments, where jscpd reads them as its own (`-c` is its
    // `--config`). The environment alone is what it needs: every
    // inherited GIT_* variable is erased and the gate's own are set — no
    // lazy fetch, no replace objects, no prompt, and no transport for a
    // git that jscpd or its child shell may start itself — so a
    // consumer's GIT_DIR/GIT_WORK_TREE cannot redirect jscpd or that
    // child to a foreign index/tree. The PATH is filtered by the
    // repository jscpd scans (#921): no program that child looks up
    // by name on it is one committed in the repository.
    private static ProcessStartInfo BuildStartInfo(string jscpdExecutablePath, IReadOnlyList<string> arguments, string workingDirectory)
    {
        ProcessStartInfo startInfo = ChildProcessStartInfo.Create(jscpdExecutablePath, arguments, workingDirectory);
        GitEnvironment.ApplyEnvironment(startInfo, workingDirectory);
        return startInfo;
    }

    private static async Task<string> RunAsync(Process process, CancellationToken cancellationToken)
    {
        BuildProcess.OutputCapture capture = new();
        capture.Start(process);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            ProcessHelpers.KillProcessTree(process);
            throw;
        }

        return await capture.DrainAsync(process, cancellationToken).ConfigureAwait(false);
    }

    // The temp directory is owned by the gate and lives outside the repository, so the
    // cleanest reset is a recursive directory delete.
    public static void DeleteTempDir(string tempDir)
    {
        try
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
