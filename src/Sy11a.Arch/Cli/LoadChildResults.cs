using Sy11a.Gate;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Arch.Cli;

// The parent's read of the load child's answer (#1369 S2b, plan section
// 1.3): after the child exited (its PID namespace is gone with it), each
// target's result is read by LoadResultReader - hostile input, checked
// against the exit code, the target's nonce, the allowed roots (ruling Q2:
// the repository, the packages roots - the run's packages folder and the
// host's packages root, #1369 S3 - and the trusted dotnet root) and
// the project files the parent read from the solution itself - and rebuilt
// by SolutionRebuilder, whose LoadedSolution carries the recorded
// evaluation the checks ask (IProjectEvaluation). Exit 0 means every
// target's Ok result; exit 2 means the batch's Failed result in the first
// target's file; any other exit is refused by the reader. A refusal of the
// child's answer (SY-SANDBOX) shows the child's output tail, neutralised.
internal static class LoadChildResults
{
    private const int TailLines = 20;

    private const int MaxTailLineChars = 400;

    public static async Task<LoadBatchOutcome> ReadAsync(LoadChildInvocation invocation, LoadRequest request, List<IReadOnlyList<string>> expected, string runDirectory, BuildProcessResult child, CancellationToken cancellationToken)
    {
        LoadResultRoots roots = new(invocation.RepositoryRoot, PackagesRoots(invocation.Packages), Path.GetDirectoryName(DotnetHost.Resolve()) ?? string.Empty);
        int answered = child.ExitCode is LoadChildProtocol.OkExit ? request.Targets.Count : 1;
        List<LoadOutcome.Ok> loaded = [];
        for (int i = 0; i < answered; i++)
        {
            LoadRequestTarget target = request.Targets[i];
            LoadResultReadOutcome read = LoadResultReader.Read(new LoadResultReadRequest(target.ResultFile, runDirectory, target.Nonce, child.ExitCode, roots, expected[i]));
            if (read is LoadResultReadOutcome.Refused refused)
            {
                return LoadBatchOutcome.Of(WithTail(refused.Failure, child));
            }

            LoadOutcome rebuilt = await SolutionRebuilder.RebuildAsync(((LoadResultReadOutcome.Accepted)read).Result, invocation.Packages?.RunFolder, cancellationToken).ConfigureAwait(false);
            if (rebuilt is LoadOutcome.Failed failed)
            {
                return LoadBatchOutcome.Of(failed);
            }

            loaded.Add((LoadOutcome.Ok)rebuilt);
        }

        // Exit 2 always ends in the Failed answer above; an Ok result under
        // exit 2 is refused by the reader as inconsistent.
        return new LoadBatchOutcome(Failure: null, loaded);
    }

    // The packages roots of a sandboxed load (the run's packages folder and
    // the host's packages root, NuGet's fallback folder, #1369 S3), or the
    // host's own folder of an unsandboxed one.
    private static IReadOnlyList<string> PackagesRoots(ToolPackages? packages)
    {
        string[] roots = packages is null ? [HostPackagesFolder()] : [packages.RunFolder, packages.HostRoot];
        return roots;
    }

    // The packages folder of an unsandboxed load (the platforms the sandbox
    // does not support): the host's own, as NuGet resolves it.
    private static string HostPackagesFolder()
    {
        return Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } configured
            ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
    }

    // One line of the tail, cut at MaxTailLineChars (#1369 review minor 2):
    // a child that writes one huge line cannot make the message huge. A
    // surrogate pair is never split, and the cut is said with its length.
    private static string Capped(string line)
    {
        if (line.Length <= MaxTailLineChars)
        {
            return line;
        }

        int kept = char.IsHighSurrogate(line[MaxTailLineChars - 1]) ? MaxTailLineChars - 1 : MaxTailLineChars;
        return $"{line[..kept]}... ({LoadResultText.Count(line.Length - kept)} more chars cut)";
    }

    // An SY-LOAD failure and any failure of a child that exited 0 keep their
    // reason; an SY-SANDBOX failure of a child that did not exit 0 (a crash,
    // a kill, no result, the in-child pin refusal) adds the output tail,
    // each line neutralised (the child's output is repository-controlled
    // text).
    private static LoadOutcome.Failed WithTail(LoadOutcome.Failed failure, BuildProcessResult child)
    {
        if (child.ExitCode is LoadChildProtocol.OkExit || failure.RuleId is not LoadOutcome.SandboxRuleId)
        {
            return failure;
        }

        IEnumerable<string> tail = OutputTail.Tail(child.Output, TailLines).Split('\n').Select(static line => ShownText.Neutralise(Capped(line.TrimEnd('\r'))));
        return failure with { Reason = $"{failure.Reason}. Output tail of the load child (exit {LoadResultText.Count(child.ExitCode)}):{Environment.NewLine}{string.Join(Environment.NewLine, tail)}" };
    }
}
