using Sy11a.Gate;

namespace Sy11a.Lint.Check;

// The credential-directory refusal for the sandbox's extra binds (#491, epic
// #1043): a NuGet.config in the repository can name a feed (or a config
// chain entry can point) at a well-known credential directory under $HOME.
// Such a path is visible in the sandbox anyway, and a "local feed" there
// invites the build to read or index keys and tokens. SandboxBindValidator
// calls RequireNone for every candidate BEFORE its tmpfs-mount test, so the
// check sees $HOME paths the later rules drop. The candidate is resolved
// after links (PathHelper.ResolveFinal) and compared with each credential
// directory resolved the same way, so a link into one and a credential
// directory that is itself a link are both caught; a path that cannot be
// resolved is refused (fail closed), never judged by its spelling. The
// comparison is whole-segment (equal or under, in both directions: an
// ancestor such as $HOME, $HOME/.config or "/" exposes the same credentials),
// so $HOME/.sshx,
// $HOME/.config/ghx and $HOME/notes/.ssh-backup are not credential
// directories. Every refusal is the BuildSandboxException the check
// pipeline maps to SY-SANDBOX, exit 2, naming the path and the directory.
// Residual: a feed outside the tmpfs mounts is not bound and NuGet opens it
// later, so a repository feed directory swapped for a link after validation
// is not caught here (small: $HOME is read-only in the sandbox, and
// repository local feeds are SY-BUILDPROP).
internal static class HomeCredentialDirectories
{
    // The ONE list, relative to $HOME ('/'-separated).
    internal static readonly IReadOnlyList<string> Relative =
    [
        ".ssh",
        ".gnupg",
        ".aws",
        ".azure",
        ".kube",
        ".docker",
        ".config/gh",
    ];

    // $HOME as the environment names it, or null when it is unset or not
    // absolute (RestoreHomeBinds refuses such a run on its own).
    internal static string? HomeFromEnvironment() => HomeFrom(Environment.GetEnvironmentVariable("HOME"));

    // The pure half: `raw` as the environment named it.
    internal static string? HomeFrom(string? raw)
    {
        return string.IsNullOrWhiteSpace(raw) || !Path.IsPathFullyQualified(raw)
            ? null
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
    }

    internal static void RequireNone(string candidate, string? home)
    {
        if (home is null)
        {
            return;
        }

        string? resolved = PathHelper.ResolveFinal(candidate);
        if (string.IsNullOrEmpty(resolved))
        {
            throw new BuildSandboxException(
                $"feed or config path {candidate} cannot be resolved, so it cannot be proven to stay out of the credential directories under $HOME");
        }

        // A filesystem root contains every credential directory; the
        // containment test below cannot say so for "/" (EqualsOrUnder builds
        // the prefix "//" there), so it is refused explicitly.
        if (string.Equals(Path.GetPathRoot(resolved), resolved, StringComparison.Ordinal))
        {
            throw new BuildSandboxException(
                $"feed or config path {candidate} resolves to the filesystem root {resolved}, which contains the credential directories under $HOME ({string.Join(", ", Relative)})");
        }

        foreach (string relative in Relative)
        {
            string directory = Path.Combine(home, relative);
            string? resolvedDirectory = PathHelper.ResolveFinal(directory);
            if (string.IsNullOrEmpty(resolvedDirectory))
            {
                throw new BuildSandboxException(
                    $"the credential directory {directory} under $HOME cannot be resolved, so feed or config path {candidate} cannot be proven to stay out of it");
            }

            if (PathHelper.EqualsOrUnder(resolved, resolvedDirectory, StringComparison.Ordinal)
                || PathHelper.EqualsOrUnder(resolved, directory, StringComparison.Ordinal))
            {
                throw new BuildSandboxException(
                    $"feed or config path {candidate} resolves to {resolved}, which is in the credential directory {directory} under $HOME");
            }

            // The other direction: the candidate is an ANCESTOR of the
            // credential directory ($HOME, $HOME/.config) and exposes it just
            // the same.
            if (PathHelper.EqualsOrUnder(resolvedDirectory, resolved, StringComparison.Ordinal)
                || PathHelper.EqualsOrUnder(directory, resolved, StringComparison.Ordinal))
            {
                throw new BuildSandboxException(
                    $"feed or config path {candidate} resolves to {resolved}, which contains the credential directory {directory} under $HOME");
            }
        }
    }
}
