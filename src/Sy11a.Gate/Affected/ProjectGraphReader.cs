using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Sy11a.Gate.Affected;

public static class ProjectGraphReader
{
    public static async Task<ProjectGraph> RunAsync(
        string target,
        string runDir,
        string targetsPath,
        string buildWorkingDirectory,
        string dotnetPath,
        CancellationToken ct,
        string targetName = "Sy11aLintListReferences",
        string runDirProperty = "Sy11aLintRunDir")
    {
        string[] arguments = PrepareRun(target, runDir, targetsPath, targetName, runDirProperty);
        // #1368 C8: the MSBuild graph read is the `graph` phase (a stderr line only).
        (string outputText, int exitCode) = await PhaseTiming.TimeAsync(
            "graph",
            async () => await RunMsbuildAsync(arguments, buildWorkingDirectory, dotnetPath, ct).ConfigureAwait(false)).ConfigureAwait(false);
        return GraphOf(runDir, outputText, exitCode);
    }

    // #1369: the lint's graph read inside the build sandbox. The same
    // arguments as the read above (the lint's target and run-dir property),
    // started through BuildProcess under `sandbox` - the restore's plan with
    // the network unshared (#1438: the read fetches nothing, and a shared
    // namespace would open the host's abstract unix sockets), so the
    // repository targets the read executes meet the restore's read-only
    // $HOME, tool directory and per-run targets copy, its PID namespace and
    // its --die-with-parent, but not the host's network - with the environment allowlist BuildProcess
    // applies to the restore and the build. The outputs are the same
    // `*.ref.txt` files under `runDir`, which the plan binds writable. A
    // sandbox that did not start, or could not be built, throws
    // BuildSandboxException; the lint maps it to SY-SANDBOX. #1369 S4-2a:
    // `targetName` and `runDirProperty` name another tool's listing target
    // (the lint's by default, as in the host read), and `environment` adds
    // the child's variables (ToolLoadRun.PackagesEnvironment: a read that
    // must see the MSBuild SDKs its restore fetched into the run folder);
    // null adds none, the lint's read. #1369 S4-2b: `hostGraphDirectory`,
    // when given, is the host's own graph directory: after a read that
    // exited 0 the run directory's top-level regular files are copied
    // there (ToolRunOutput.CopyBack, which resets it first and refuses a
    // link, a folder or another non-regular file the read left, SY-GRAPH)
    // and the graph is read from there, so nothing the sandboxed read
    // wrote is followed; null reads the run directory, the lint's read.
    public static async Task<ProjectGraph> RunAsync(
        string target,
        string runDir,
        string targetsPath,
        string buildWorkingDirectory,
        string dotnetPath,
        BuildSandbox sandbox,
        CancellationToken ct,
        string targetName = "Sy11aLintListReferences",
        string runDirProperty = "Sy11aLintRunDir",
        IReadOnlyList<KeyValuePair<string, string>>? environment = null,
        string? hostGraphDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(sandbox);

        // A program the sandboxed path refuses to start (not fully qualified)
        // is the sandbox's failure, like a bwrap that did not start.
        if (BuildProcess.UnqualifiedProgramRefusal(dotnetPath, sandbox) is { } refusal)
        {
            throw new BuildSandboxException("the build sandbox did not start: " + refusal);
        }

        string[] arguments = PrepareRun(target, runDir, targetsPath, targetName, runDirProperty);
        // #1368 C8: the sandboxed graph read is the same `graph` phase.
        BuildProcessResult result = await PhaseTiming.TimeAsync(
            "graph",
            async () => await BuildProcess.RunAsync(dotnetPath, arguments, buildWorkingDirectory, environment, sandbox, ct).ConfigureAwait(false)).ConfigureAwait(false);

        // #590's label, as for the restore and the build: bwrap's own
        // failure is a BuildSandboxException (SY-SANDBOX), never SY-GRAPH.
        BuildProcess.ThrowIfSandboxDidNotStart(sandbox, result);
        if (hostGraphDirectory is null || result.ExitCode is not 0)
        {
            return GraphOf(runDir, result.Output, result.ExitCode);
        }

        if (ToolRunOutput.CopyBack(runDir, hostGraphDirectory, "the graph read") is { } copyRefusal)
        {
            throw new AffectedException(copyRefusal);
        }

        return GraphOf(hostGraphDirectory, result.Output, result.ExitCode);
    }

    // What both reads do before the child starts: the argument checks, the
    // run directory and the argument list.
    private static string[] PrepareRun(string target, string runDir, string targetsPath, string targetName, string runDirProperty)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(runDir);
        ArgumentNullException.ThrowIfNull(targetsPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetName);
        ArgumentException.ThrowIfNullOrWhiteSpace(runDirProperty);

        _ = Directory.CreateDirectory(runDir);
        return BuildArguments(target, targetsPath, runDir, targetName, runDirProperty);
    }

    // The checks both reads share once the child has exited: a failed exit,
    // a missing run directory and an empty one are each the SY-GRAPH failure.
    private static ProjectGraph GraphOf(string runDir, string outputText, int exitCode)
    {
        if (exitCode is not 0)
        {
            throw new AffectedException(
                string.Create(CultureInfo.InvariantCulture, $"dotnet msbuild failed (exit {exitCode}): {Tail(outputText, 20)}"));
        }

        if (!Directory.Exists(runDir))
        {
            throw new AffectedException(
                $"dotnet msbuild succeeded but run directory does not exist: {runDir}{Environment.NewLine}{Tail(outputText, 20)}");
        }

        return LoadGraphFromRunDir(runDir, outputText);
    }

    private static string[] BuildArguments(string target, string targetsPath, string runDir, string targetName, string runDirProperty)
    {
        // The target comes from the command line, so it is passed absolute
        // (Path.GetFullPath): an absolute path starts with '/' or a drive letter and
        // can never be parsed as an option the way a leading '-' would.
        string fullTarget = Path.GetFullPath(target);

        string[] arguments =
        [
            "msbuild",
            fullTarget,
            "-t:" + targetName,
            "-nologo",
            // Per M4 review 3 finding 5: do not auto-apply any Directory.Build.rsp
            // and do not reuse an MSBuild server. The graph reader runs the same
            // child environment as BuildRunner.
            "-noAutoResponse",
            "-nodeReuse:false",
            // Per M4 review 2 "outside M4" note: same injection point as BuildRunner.
            // Per M4 review 5 finding 2: a multi-targeted project's outer
            // cross-targeting build loads Microsoft.Common.CrossTargeting.targets
            // (not Microsoft.Common.targets) and therefore does not import
            // CustomAfterDirectoryBuildTargets. Inject the targets file through
            // CustomAfterMicrosoftCommonCrossTargetingTargets as well so the
            // graph read works for any project shape MSBuild accepts.
            // Each -p:Name=value stays one argument.
            "-p:CustomAfterDirectoryBuildTargets=" + targetsPath,
            "-p:CustomAfterMicrosoftCommonCrossTargetingTargets=" + targetsPath,
            "-p:" + runDirProperty + "=" + runDir,
        ];
        return arguments;
    }

    private static ProcessStartInfo CreateStartInfo(IReadOnlyList<string> arguments, string buildWorkingDirectory, string dotnetPath)
    {
        // The shared factory (ChildProcessStartInfo.Create): one ArgumentList
        // entry per argument (no quoting or joining, so a value can never be
        // split or turned into extra switches), the full path of dotnet only
        // (#972), and stdin redirected (#1481) - this read runs repository
        // MSBuild code on the host, and with an inherited stdin that code
        // held the caller's terminal as fd 0. StartMsbuildAsync closes the pipe
        // right after the start. Per M4 review 2 should-fix 1: msbuild runs
        // from the lint's working dir for the same reason BuildRunner does
        // (nuget.config / global.json).
        ProcessStartInfo startInfo = ChildProcessStartInfo.Create(dotnetPath, arguments, buildWorkingDirectory);

        // Per M4 review 3 finding 5: same allowlisted environment and node-reuse
        // off as BuildRunner.
        GateEnvironment.ApplyAllowlist(startInfo, dotnetPath);
        startInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        return startInfo;
    }

    private static async Task<(string output, int exitCode)> RunMsbuildAsync(IReadOnlyList<string> arguments, string buildWorkingDirectory, string dotnetPath, CancellationToken ct)
    {
        StringBuilder output = new();
        Lock outputLock = new();
        Process? process = null;
        int exitCode;

        try
        {
            process = await StartMsbuildAsync(arguments, buildWorkingDirectory, dotnetPath, ct).ConfigureAwait(false);
            process.OutputDataReceived += (_, e) => AppendOutput(output, outputLock, e.Data);
            process.ErrorDataReceived += (_, e) => AppendOutput(output, outputLock, e.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            exitCode = process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            if (process is not null)
            {
                KillProcess(process);
            }

            throw;
        }
        catch (AffectedException)
        {
            throw;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new AffectedException(
                $"dotnet msbuild: could not start dotnet at {dotnetPath}: {ex.Message}", ex);
        }
        catch (Exception ex)
        {
            throw new AffectedException(
                $"dotnet msbuild: could not start dotnet: {ex.Message}", ex);
        }
        finally
        {
            process?.Dispose();
        }

        return (output.ToString(), exitCode);
    }

    // The start of the read's child, called inside RunMsbuildAsync's try:
    // the factory's refusal of a path that is not fully qualified (#972)
    // becomes its could-not-start answer there. #1481: the child's stdin is
    // closed before any read - msbuild and the repository targets it runs
    // read end-of-file, never the caller's terminal. A failed close has
    // killed the tree; the process is disposed here (the caller never got
    // it) and the AffectedException catch passes the could-not-start answer on.
    private static async Task<Process> StartMsbuildAsync(IReadOnlyList<string> arguments, string buildWorkingDirectory, string dotnetPath, CancellationToken ct)
    {
        ProcessStartInfo startInfo = CreateStartInfo(arguments, buildWorkingDirectory, dotnetPath);
        Process process = await ProcessStartRetry.StartAsync(startInfo, ProcessStartRetry.SystemStart, TimeProvider.System, ct).ConfigureAwait(false)
            ?? throw new AffectedException("dotnet msbuild: could not start dotnet.");
        if (ChildProcessStartInfo.CloseStandardInput(process) is { } closeFailure)
        {
            process.Dispose();
            throw new AffectedException("dotnet msbuild: could not start dotnet: " + closeFailure);
        }

        return process;
    }

    private static void AppendOutput(StringBuilder output, Lock outputLock, string? data)
    {
        if (data is null)
        {
            return;
        }

        lock (outputLock)
        {
            _ = output.AppendLine(data);
        }
    }

    private static void KillProcess(Process process)
    {
        try { if (!process.HasExited) { process.Kill(entireProcessTree: true); } }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static ProjectGraph LoadGraphFromRunDir(string runDir, string outputText)
    {
        List<string> refFiles = [];
        try
        {
            refFiles.AddRange(Directory.EnumerateFiles(runDir, "*.ref.txt"));
        }
        catch (Exception ex)
        {
            throw new AffectedException(
                $"failed to enumerate {runDir}: {ex.Message}", ex);
        }

        if (refFiles.Count is 0)
        {
            throw new AffectedException(
                $"no *.ref.txt files written to {runDir}: {Tail(outputText, 20)}");
        }

        Dictionary<string, IReadOnlyList<string>> edges = [with(StringComparer.Ordinal)];
        foreach (string file in refFiles)
        {
            MergeRefFile(edges, file);
        }

        return new ProjectGraph(edges);
    }

    private static void MergeRefFile(
        Dictionary<string, IReadOnlyList<string>> edges,
        string file)
    {
        string[] lines;
        try
        {
            lines = File.ReadAllLines(file);
        }
        catch (Exception ex)
        {
            throw new AffectedException(
                $"failed to read {file}: {ex.Message}", ex);
        }

        if (lines.Length is 0)
        {
            return;
        }

        string project = lines[0].Trim();
        if (string.IsNullOrEmpty(project))
        {
            return;
        }

        List<string> refs = [];
        for (int i = 1; i < lines.Length; i++)
        {
            string reference = lines[i].Trim();
            if (!string.IsNullOrEmpty(reference) && !refs.Contains(reference))
            {
                refs.Add(reference);
            }
        }

        if (edges.TryGetValue(project, out IReadOnlyList<string>? existing))
        {
            List<string> merged = [.. existing];
            foreach (string reference in refs)
            {
                if (!merged.Contains(reference))
                {
                    merged.Add(reference);
                }
            }
            edges[project] = merged;
        }
        else
        {
            edges[project] = refs;
        }
    }

    private static string Tail(string text, int lines)
    {
        string[] split = text.Split('\n');
        IEnumerable<string> tail = split
            .TakeLast(lines)
            .Select(l => l.TrimEnd('\r'))
            .Where(l => !string.IsNullOrWhiteSpace(l));
        return string.Join(Environment.NewLine, tail);
    }
}
