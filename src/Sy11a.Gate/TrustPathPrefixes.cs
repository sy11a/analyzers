namespace Sy11a.Gate;

// #867: a `..` is dangerous only when a link comes before it. This is the
// prefix-agreement rule behind the lint's BuildEvidencePaths.NormalizeTrustPath
// and the build logger's TrustPathAgreement record (#923): a `.`/`..` segment
// may be collapsed lexically only when every prefix before such a segment is an
// existing directory that resolves (PathHelper.ResolveFinal, the kernel's walk)
// to its own lexical full path, so the lexical collapse and the kernel name the
// same file.
//
// The rule probes the disk, so an answer is only as old as the moment it was
// taken. Ruling of spec 0001, session 2026-10-27 (#923): in gate mode the build
// logger records Agree's answer at build time (under the `hashInputs` logger
// parameter, next to the input-file hashes), and the lint's trust decision uses
// only that recorded answer - a link swapped between build and lint must not be
// able to change the verdict. The class is the one agreement rule both sides
// share (#867, #923): the build logger's build-time record in gate mode, and
// the lint's own probe in msbuild mode (that mode's documented residual).
public static class TrustPathPrefixes
{
    // True = collapsing every `.`/`..` segment of `spec` matches the kernel.
    // #867: every `.`/`..` segment is checked against the kernel: the prefix
    // before it must resolve to its own lexical full path, else a link before
    // the segment makes the kernel apply it to a different directory than the
    // spelling names. Segments split on '/' (and on '\' on Windows only,
    // #841); a spelling with no such segment agrees.
    public static bool Agree(string spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        (int start, int end) = NextRelativeSegment(spec, from: 0);
        while (start >= 0)
        {
            if (!PrefixAgreesWithKernel(spec[..start]))
            {
                return false;
            }

            (start, end) = NextRelativeSegment(spec, end + 1);
        }

        return true;
    }

    // #923: true when the spelling holds at least one `.`/`..` segment - the
    // specs the build logger records an answer for. A spec with no such
    // segment has nothing to disagree about and needs no entry.
    public static bool HasRelativeSegment(string spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        return NextRelativeSegment(spec, from: 0).Start >= 0;
    }

    // The (start, end) range - end exclusive - of the first segment at or after
    // `from` that is exactly `.` or `..`, or (-1, -1) when there is none. The
    // same segment split Agree and HasRelativeSegment judge by: '/' always,
    // '\' on Windows only (#841).
    private static (int Start, int End) NextRelativeSegment(string spec, int from)
    {
        int start = from;
        while (start < spec.Length)
        {
            int end = start;
            while (end < spec.Length && !IsSegmentSeparator(spec[end]))
            {
                end++;
            }

            if (IsRelativeSegment(spec, start, end))
            {
                return (start, end);
            }

            start = end + 1;
        }

        return (-1, -1);
    }

    private static bool IsSegmentSeparator(char c)
        => c is '/' || (OperatingSystem.IsWindows() && c is '\\');

    // The segment raw[start..end) is exactly `.` or `..`.
    private static bool IsRelativeSegment(string raw, int start, int end)
        => raw.AsSpan(start, end - start) is "." or "..";

    // #867: the kernel applies a `.`/`..` segment to the RESOLVED directory
    // before it, while the lexical collapse applies it to the spelled one. They
    // agree - so collapsing is safe - only when the prefix is an existing
    // directory that resolves (PathHelper.ResolveFinal, the kernel's walk) to
    // its lexical full path; a link anywhere before the segment, or an
    // unresolvable prefix, disagrees (fail closed). Unresolvable includes not
    // existing: ResolveFinal of a missing path returns its lexical form
    // (nothing on the walk exists to disagree), so Directory.Exists is
    // required too - a missing prefix, or one that names a file, keeps the raw
    // spelling. An empty prefix agrees: before the segment there is only the
    // gate's current directory (a relative raw path with no
    // MSBuildProjectDirectory), and getcwd is already the physical path, so
    // the lexical and the kernel walk start at the same place. So does a root
    // prefix (`/`, a drive root `C:/`, a UNC share root),
    // tested before the trailing-separator trim: a root has no link to follow,
    // while the trimmed `C:` would name the current directory on that drive.
    // A Windows drive-relative spelling (`C:..\x`, `C:x\..`) is not split
    // into a relative segment here and not joined to the project directory;
    // Win32 collapses it lexically too, so the two still agree.
    // The comparison is PathHelper's OS path comparison (ordinal on Unix).
    private static bool PrefixAgreesWithKernel(string prefixBefore)
    {
        string prefix = PathHelper.FoldSeparatorsOnWindows(prefixBefore);
        if (prefix.Length is 0)
        {
            return true;
        }

        string root = PathHelper.FoldSeparatorsOnWindows(Path.GetPathRoot(prefix) ?? string.Empty);
        if (string.Equals(root, prefix, PathComparison))
        {
            return true;
        }

        prefix = prefix.TrimEnd('/');
        if (prefix.Length is 0)
        {
            return true;
        }

        return Directory.Exists(prefix)
            && PathHelper.ResolveFinal(prefix) is { Length: > 0 } resolved
            && string.Equals(resolved, PathHelper.NormalizeAbsolute(prefix), PathComparison);
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
