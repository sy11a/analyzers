namespace Sy11a.Gate;

// The path checks the tool sandboxes' host-side read-only roots share
// (#1425 ToolHostPackagesRoot, #1447 ProfileWorkspaceBind): the root's
// real path, refused when it cannot be resolved or is a file system root
// (a read-only bind of / would close the repository too), and the refusal
// of a root that is or contains a writable root of the plan (the read-only
// bind, mounted after the writable stage, would close it). Every refusal is
// a BuildSandboxException (SY-SANDBOX) in the caller's wording.
internal static class ReadOnlyRootChecks
{
    // The normalised spelling of a fully qualified `path` and its real
    // path, resolved through every link: a read-only bind of a linked
    // spelling would leave the real directory writable through
    // --dev-bind / /.
    internal static (string Spelled, string Real) ResolveReal(string path, ReadOnlyRootWording words, string sandboxSubject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(words);
        string spelled = PathHelper.NormalizeAbsolute(path);
        string real = PathHelper.ResolveFinal(spelled) is { Length: > 0 } resolved
            ? resolved
            : throw new BuildSandboxException($"{words.What} {spelled}{words.Tag} cannot be resolved to a real path ({PathHelper.UnresolvableReason}); {sandboxSubject} cannot keep {words.Kept} read-only {words.Reference}");
        if (string.Equals(Path.GetPathRoot(real), real, StringComparison.Ordinal))
        {
            throw new BuildSandboxException($"{words.What} {real}{words.Tag} is a file system root; {sandboxSubject} cannot bind it read-only without closing the repository {words.Reference}");
        }

        return (spelled, real);
    }

    // Refuses a root (`real`) that is or contains a writable root of the
    // plan - compared by the writable root's spelling and by its real path -
    // with the message `coversRefusal` builds for that writable root, and
    // says whether the root lies inside one (there the writable bind, not
    // the read-only $HOME, is what the sandbox sees). Null or empty entries
    // are skipped.
    internal static bool InsideWritable(string real, IReadOnlyList<string?> writable, Func<string, string> coversRefusal)
    {
        ArgumentNullException.ThrowIfNull(writable);
        ArgumentNullException.ThrowIfNull(coversRefusal);
        bool insideWritable = false;
        foreach (string? root in writable)
        {
            if (string.IsNullOrEmpty(root))
            {
                continue;
            }

            string normalizedRoot = PathHelper.NormalizeAbsolute(root);
            string realRoot = PathHelper.ResolveFinal(normalizedRoot) is { Length: > 0 } resolvedRoot ? resolvedRoot : normalizedRoot;
            if (SandboxHomeGuards.EqualsOrUnder(realRoot, real) || SandboxHomeGuards.EqualsOrUnder(normalizedRoot, real))
            {
                throw new BuildSandboxException(coversRefusal(root));
            }

            insideWritable |= SandboxHomeGuards.EqualsOrUnder(real, realRoot);
        }

        return insideWritable;
    }
}
