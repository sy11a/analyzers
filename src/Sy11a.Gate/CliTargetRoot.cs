using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate;

// #881: the one target-resolution step the CLI commands share: the
// target's full path, the repository root that owns it, and the
// refusal each command writes to stderr. A target named through a
// folder link inside the repository is a tool error, not a root
// outside the repository.
//
// #965: the entry helper owns the git probe: `ResolveEntryAsync`
// calls `GitRepositoryRoot.ShowToplevel` itself (same assembly; the
// manifest's Gate -> GateGitProcess edge allows it), so the command
// entries pass no probe. The delegate-taking members keep their probe
// parameter because the unit tests inject a fake through them.
//
// #1219 item 5: a git probe that refuses (no trusted git, a start
// failure, a timeout) is not "there is no repository here": the
// resolver refuses the target, and these members report that refusal
// as the tool error the command exits 2 on. Only "there is no
// repository here" keeps the lexical fallback of today.
public static class CliTargetRoot
{
    // #881: the repository root that owns the target: the shared
    // `TargetRepositoryRoot.Resolve` resolver with the git probe the
    // caller passes as a delegate (`GitRepositoryRoot.ShowToplevel`
    // in production; the unit tests inject a fake). A refused probe
    // comes back as a refusal and not as a root: the caller reports it
    // and exits 2.
    public static TargetRepositoryRootResult Resolve(string targetFullPath, Func<string, GitProbeResult> showToplevel)
        => TargetRepositoryRoot.Resolve(targetFullPath, showToplevel);

    // #881: the root that owns the target, or null after the refusal
    // was written to `error` as "<tool>: <refusal>". A refused git
    // probe is such a refusal: the report names the probe's own text,
    // and the command exits 2.
    public static async Task<string?> ResolveOrReportAsync(string targetFullPath, string toolName, TextWriter error, Func<string, GitProbeResult> showToplevel)
    {
        TargetRepositoryRootResult resolvedRoot = Resolve(targetFullPath, showToplevel);
        if (!resolvedRoot.TryResolve(out string? repositoryRoot, out string? refusal))
        {
            await error.WriteLineAsync($"{toolName}: {refusal}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }

        return repositoryRoot;
    }

    // #881, #927: the "target not found" prelude: the target's full
    // path, or null after "<tool>: target not found: <target>" was
    // written to `error`. A null target is the current directory, and
    // the refusal names the target as it was resolved.
    //
    // #927: a deleted current directory is a refusal, not a crash: the
    // process's working directory may be gone by the time the CLI
    // resolves the target, and reading it then throws. A null target
    // and a relative one read it, so both are covered; an absolute
    // target does not read it at all. The refusal names the current
    // directory as gone.
    public static async Task<string?> ResolveTargetFullPathAsync(string? target, string toolName, TextWriter error)
    {
        string? targetFullPath = FullPathOrNull(target);
        if (targetFullPath is null)
        {
            await error.WriteLineAsync($"{toolName}: target not found: {target ?? "the current directory"} (the current directory no longer exists)", CancellationToken.None).ConfigureAwait(false);
            return null;
        }

        if (!Directory.Exists(targetFullPath) && !File.Exists(targetFullPath))
        {
            await error.WriteLineAsync($"{toolName}: target not found: {target ?? targetFullPath}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }

        return targetFullPath;
    }

    // #927: the target's full path, or null when the current
    // directory cannot be read: on Unix (Linux and macOS) getcwd
    // fails with ENOENT for a deleted directory and .NET throws
    // FileNotFoundException, an IOException; Windows cannot delete a
    // process's current directory, so the case does not arise there.
    // Only that read is guarded, so the null means exactly this and
    // not "the target could not be resolved": an absolute target is
    // resolved without the current directory and still resolves under
    // a deleted one. An empty target keeps the one-argument
    // GetFullPath (it throws, as before), never the current directory.
    // On Windows a drive-relative `D:foo` becomes `D:\foo` when D: is
    // not the current directory's drive, not D:'s own current directory.
    private static string? FullPathOrNull(string? target)
    {
        if (target is not null && (target.Length is 0 || Path.IsPathFullyQualified(target)))
        {
            return Path.GetFullPath(target);
        }

        string currentDirectory;
        try
        {
            currentDirectory = Directory.GetCurrentDirectory();
        }
        catch (IOException)
        {
            return null;
        }

        return Path.GetFullPath(target ?? currentDirectory, currentDirectory);
    }

    // #881: the whole step, one call per command: the target's full
    // path and the repository root that owns it, or null after the
    // refusal was written to `error`. One call and not two, so the
    // call sites stay under the duplicate detector's minimum.
    public static async Task<(string TargetFullPath, string RepositoryRoot)?> ResolveAsync(string? target, string toolName, TextWriter error, Func<string, GitProbeResult> showToplevel)
    {
        string? targetFullPath = await ResolveTargetFullPathAsync(target, toolName, error).ConfigureAwait(false);
        if (targetFullPath is null)
        {
            return null;
        }

        string? repositoryRoot = await ResolveOrReportAsync(targetFullPath, toolName, error, showToplevel).ConfigureAwait(false);
        if (repositoryRoot is null)
        {
            return null;
        }

        return (targetFullPath, repositoryRoot);
    }

    // #964: the command prelude the tools share: the working directory captured
    // before resolution, then the whole target-root step, or null after the
    // refusal was written to `error`.
    //
    // The working directory is captured inside the helper, before the
    // resolution, so it is the value the commands had before: the process's
    // current directory when the command started. Every dotnet invocation
    // keeps seeing the repository's nuget.config / global.json exactly as
    // before.
    //
    // #965: the helper owns the git probe: it passes
    // `GitRepositoryRoot.ShowToplevel` to `ResolveAsync` itself, so the
    // command entries carry no delegate.
    public static async Task<CliCommandEntry?> ResolveEntryAsync(string? target, string toolName, TextWriter error)
    {
        string workingDirectory = Directory.GetCurrentDirectory();
        if (await ResolveAsync(target, toolName, error, directory => GitRepositoryRoot.ShowToplevel(directory)).ConfigureAwait(false) is not { } resolved)
        {
            return null;
        }

        return new CliCommandEntry(workingDirectory, resolved.TargetFullPath, resolved.RepositoryRoot);
    }

    // #964: what the command prelude hands back: the working directory the
    // commands captured before the resolution, the target's full path and the
    // repository root that owns it.
    public sealed record CliCommandEntry(string WorkingDirectory, string TargetFullPath, string RepositoryRoot);
}
