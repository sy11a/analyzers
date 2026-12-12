using System.Text;

namespace Sy11a.Gate;

// #1473 (PR #1484 review minor 4): the closed mounts of a build sandbox the
// build logger cannot learn inside it. The logger (Sy11a.Gate.BuildLogger)
// runs inside the sandboxed `dotnet build`, where TMPDIR is the sandbox's own
// /tmp: a host TMPDIR under $HOME outside ~/.cache (the closed root of
// SandboxHomeTmpfs.ClosedTempDirectory), and any other closed root of the
// plan (BuildSandbox.ClosedRoots, a TMPDIR such as /var/tmp, #1417), is not
// among the mounts it would compute, so an `<Import>` the tmpfs hid there was
// never recorded. The host therefore hands them over in the logger's
// Parameters, which MSBuild reads before any project code runs: one
// `closedMount=<base64 of the UTF-8 path>` part per mount beyond
// BuildSandboxArguments.TmpfsMounts (the logger always has those). Base64
// keeps a `;` or `=` in a path from splitting the Parameters string, where a
// split mount would silently drop out of the list.
public static class BuildLoggerClosedMounts
{
    private const string Prefix = "closedMount=";

    // The Parameters parts for `sandbox`, each starting with `;`, in
    // ClosedMounts' order and then the plan's closed roots, distinct; empty
    // when the sandbox closes nothing beyond /tmp and /run.
    public static string Parameters(BuildSandbox sandbox)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        IEnumerable<string> mounts = BuildSandboxArguments.ClosedMounts(sandbox.RestoreHome?.Home)
            .Concat(sandbox.ClosedRoots ?? [])
            .Except(BuildSandboxArguments.TmpfsMounts, StringComparer.Ordinal);
        return string.Concat(mounts.Select(mount => ";" + Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(mount))));
    }

    // One Parameters part (trimmed): true with the mount when it is a
    // closedMount part, false otherwise. A closedMount part whose value is
    // not base64 or not an absolute path is still claimed (true) with a null
    // mount, so the caller records a logger error (fail closed) instead of
    // ignoring it.
    public static bool TryRead(string part, out string? mount)
    {
        ArgumentNullException.ThrowIfNull(part);
        mount = null;
        if (!part.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        Span<byte> bytes = new byte[part.Length];
        if (!Convert.TryFromBase64String(part[Prefix.Length..], bytes, out int written)
            || Encoding.UTF8.GetString(bytes[..written]) is not { } decoded
            || !Path.IsPathFullyQualified(decoded))
        {
            return true;
        }

        mount = decoded;
        return true;
    }
}
