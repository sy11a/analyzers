using System.ComponentModel;
using System.Diagnostics;

namespace Sy11a.Gate;

// The shared `ProcessStartInfo` factory for every child process the gate starts
// (the sy11a-arch jscpd runner, the sy11a-test dotnet-stryker tool install,
// `BuildProcess`'s `dotnet build` invocation, the lint's bump command, and the
// sy11a-git gh reader). The factory sets the shared
// shape (redirected stdin/stdout/stderr, no shell, no console window, the
// caller's working directory, one `ArgumentList` entry per argument); the
// callers close the child's stdin right after the start (#1481:
// CloseStandardInput below, or BoundedChild's own close) and add
// what they need on top (env stripping, the gate's allowlist, the dotnet-hosted
// environment).
public static class ChildProcessStartInfo
{
    // #1042: the resolution of a program the gate starts by a full path with
    // the ownership check on its answer (SandboxProgramTrust: the resolved
    // path root-owned and unwritable by group and others, with every
    // directory above it), the gh reader's face of it. The answer is the
    // full path, or the refusal text naming the path and the condition; both
    // null is "found on no trusted PATH entry". A tuple and not
    // SandboxProgramResolution: the same layering reason as above.
    public static (string? Path, string? Refused) ResolveTrustedProgram(
        string programName, string repositoryRoot, string description)
    {
        GitProcess.SandboxProgramResolution resolution =
            GitProcess.SandboxProgramTrust.Resolve(programName, repositoryRoot, description);
        return (resolution.Path, resolution.Refused);
    }

    // #912: the environment half of the factory's delegation, beside
    // ResolveProgram above: GitEnvironment.ApplyEnvironment's shared
    // environment for a child that is NOT git itself but starts git
    // under it — the sy11a-git gh reader, whose gh runs git for its
    // repository resolution and hands its environment through to that
    // git, so the inherited GIT_* strip, the no-transport words and the
    // filtered PATH (#921) must reach that git too. Delegation only,
    // like ResolveProgram: one copy of the rules, and the layering
    // holds — a caller whose layer may use the Gate component but not
    // the GitProcess namespace (SYA0001, tool-layering; sy11a-git's
    // Inputs) still gets the environment. The gh face of it
    // (GitEnvironment.ApplyGhEnvironment, #1446): XDG_CONFIG_HOME goes
    // too, and gh gets its own config directory as GH_CONFIG_DIR.
    public static void ApplyGitEnvironment(ProcessStartInfo startInfo, string repositoryRoot)
        => GitProcess.GitEnvironment.ApplyGhEnvironment(startInfo, repositoryRoot);

    // #1219 item 4: the trusted git's directory in front of the child's
    // PATH. A child that starts git by NAME looks it up on its own PATH
    // (the gh reader's gh does, for the repository resolution under `pr
    // view`), and that lookup is the kernel's: the first entry holding a
    // `git` wins. The gate's filtered PATH (#921) drops the entries that
    // could run a program of the checkout, and the trusted lookup reads
    // the same entries by the same rules, so the git the child finds is
    // the one the gate resolved. This puts the directory of that git in
    // front of the PATH, so the child's own lookup answers it first
    // whatever the entries behind it hold, and the directory it comes
    // from is root-owned and unwritable by group and others (#1042's
    // ownership check, the one GitExecutable.ResolveTrusted applies).
    //
    // A resolution that finds no git, or one the ownership check
    // refuses, leaves the PATH as it is: the filtered one, with nothing
    // of the caller's put in front of it. The child then keeps the PATH
    // the gate gave it, and the refusal stays the gate's own answer
    // (it names the path and the violated condition) — this helper
    // resolves, it does not report.
    public static void PrependTrustedGitDirectory(ProcessStartInfo startInfo, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        GitProcess.SandboxProgramResolution git = GitProcess.GitExecutable.ResolveTrusted(repositoryRoot);
        if (git.Path is not { } path
            || Path.GetDirectoryName(path) is not { } directory)
        {
            return;
        }

        string filtered = startInfo.Environment.TryGetValue("PATH", out string? current) && current is not null
            ? current
            : string.Empty;

        startInfo.Environment["PATH"] = filtered.Length is 0
            ? directory
            : string.Join(Path.PathSeparator, directory, filtered);
    }

    public static ProcessStartInfo Create(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        // #972: every child the gate starts through this factory runs by
        // its FULL path. A bare name (or a relative one) would have the
        // kernel search this process's own, unfiltered PATH, whose empty,
        // relative or in-repository entries run a program of the code
        // under check — a planted `gh` in the checkout, or a fake bwrap
        // that would BE the sandbox. The callers resolve the program
        // first — through this class's ResolveTrustedProgram (the
        // trusted lookup of #951 with the ownership check of #1042), bwrap through the sandbox decision,
        // dotnet through DotnetHost and the trust roots — and start the
        // resolved path; a bare name here is a caller bug, and it throws
        // instead of a lookup (fail closed).
        if (!Path.IsPathFullyQualified(fileName))
        {
            throw new ArgumentException(
                "the child executable must be a fully qualified path, never a bare name the PATH would search (#972)",
                nameof(fileName));
        }

        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);

        // #1481: stdin is a pipe of the child's own, never the caller's.
        // Without the redirect every child - the sandboxed restore, build
        // and graph read included, since bwrap hands fds 0-2 through - held
        // the terminal sy11a-lint ran from as its fd 0, and repository
        // MSBuild code inside the sandbox could read the user's keystrokes.
        // Every caller closes the pipe right after the start, so a child
        // that reads stdin sees end-of-file at once instead of waiting on
        // an open pipe.
        ProcessStartInfo startInfo = new(fileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    // #1481: the close of a started child's stdin, for every caller of
    // Create that starts its process itself (BoundedChild closes it on
    // its own, BoundedChildCore.CloseInput). The child reads end-of-file,
    // never the caller's terminal. Null when the pipe closed. A close that
    // fails (the pipe broken or already gone, the process in a state that
    // refuses it) kills the child's tree and answers the reason: the
    // caller turns it into its could-not-start answer - fail closed,
    // never a run that goes on with a stdin nobody closed.
    public static string? CloseStandardInput(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        try
        {
            process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException
            or IOException or ObjectDisposedException)
        {
            BuildProcess.KillProcessTree(process);
            return $"could not close the child's standard input (#1481): {ex.Message}";
        }

        return null;
    }
}
