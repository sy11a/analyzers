using System.Text;
using Sy11a.Gate;
using Sy11a.Gate.FileTree;

namespace Sy11a.Arch.Cli;

// The path table of a load result, checked entry by entry as the validator
// meets each use (#1369 S2b, plan section 1.3). Each check runs once per
// entry and use; the verdicts are cached.
//
// Every path is absolute, already normalized (GetFullPath(p) == p, no '.'
// or '..' segment, no backslash on Unix, no trailing separator) and clean
// (LoadResultText). A path a check reads or trusts is then resolved through
// links (PathHelper.ResolveFinal) and must lie under one of its scope's
// roots: a path spelled under a root whose resolution leaves it is a link
// escape, refused like any other outside path (SY-LOAD). A file the parent
// reads (a document, a metadata reference, a project file) must exist and
// be a regular file once resolved. The spelled path stays what Roslyn sees,
// so file paths in the report are those of the in-process load.
internal sealed class LoadResultPathTable
{
    private readonly LoadResultResolvedRoots _roots;
    private readonly bool[] _spelled;
    private readonly Dictionary<(int Index, LoadResultPathScope Scope, bool File), bool> _placed = [];

    public LoadResultPathTable(IReadOnlyList<string> paths, LoadResultResolvedRoots roots)
    {
        Paths = paths;
        _roots = roots;
        _spelled = new bool[paths.Count];
    }

    public IReadOnlyList<string> Paths { get; }

    // The path at `index`, checked for its spelling only: a path the parent
    // neither reads nor trusts (an output file, an evaluated item).
    public string Spelled(int index, string what)
    {
        if ((uint)index >= (uint)Paths.Count)
        {
            throw LoadResultRefusedException.Sandbox($"{what} names path {LoadResultText.Count(index)}, which the path table does not hold");
        }

        string path = Paths[index];
        if (_spelled[index])
        {
            return path;
        }

        RequireSpelling(path, what);
        _spelled[index] = true;
        return path;
    }

    // The path at `index`, spelled well and placed under the scope's roots;
    // `file`: it must also be a regular file.
    public string Placed(int index, string what, LoadResultPathScope scope, bool file)
    {
        string path = Spelled(index, what);
        if (_placed.ContainsKey((index, scope, file)))
        {
            return path;
        }

        string resolved = PathHelper.ResolveFinal(path)
            ?? throw LoadResultRefusedException.Load($"{what} {ShownText.Neutralise(path)} cannot be resolved ({PathHelper.UnresolvableReason})");
        IReadOnlyList<string> roots = _roots.For(scope);
        if (!roots.Any(root => PathHelper.IsUnder(resolved, root)))
        {
            throw LoadResultRefusedException.Load(OutsideReason(path, resolved, what, roots));
        }

        if (file && !IsRegularFile(resolved))
        {
            throw LoadResultRefusedException.Load($"{what} {ShownText.Neutralise(path)} is not a regular file");
        }

        _placed[(index, scope, file)] = true;
        return path;
    }

    private static void RequireSpelling(string? path, string what)
    {
        if (path is null)
        {
            throw LoadResultRefusedException.Sandbox($"{what} is a null path");
        }

        if (Encoding.UTF8.GetByteCount(path) > LoadResultBounds.MaxPathBytes)
        {
            throw LoadResultRefusedException.Sandbox($"{what} is longer than {LoadResultText.Count(LoadResultBounds.MaxPathBytes)} bytes");
        }

        LoadResultText.RequireClean(path, what);
        if (Path.IsPathFullyQualified(path)
            && !PathHelper.HasUntrustedSpelling(path)
            && !Path.EndsInDirectorySeparator(path)
            && string.Equals(Path.GetFullPath(path), path, StringComparison.Ordinal))
        {
            return;
        }

        throw LoadResultRefusedException.Load($"{what} {ShownText.Neutralise(path)} is not an absolute, normalized path");
    }

    private static string OutsideReason(string path, string resolved, string what, IReadOnlyList<string> roots)
    {
        string allowed = string.Join(", ", roots.Select(root => ShownText.Neutralise(root)));
        bool spelledInside = roots.Any(root => PathHelper.IsUnder(path, root));
        return spelledInside
            ? $"{what} {ShownText.Neutralise(path)} resolves through a link to {ShownText.Neutralise(resolved)}, outside the allowed roots ({allowed})"
            : $"{what} {ShownText.Neutralise(path)} lies outside the allowed roots ({allowed}); decision 0009, #1369 ruling Q2";
    }

    // Whether the resolved path is a regular file: on Linux by the file's
    // own kind (lstat; a FIFO or a device is not one), elsewhere by
    // existence and not being a directory.
    private static bool IsRegularFile(string resolved)
    {
        if (UnixStat.HostLimitation("the load result's file check") is not null)
        {
            return File.Exists(resolved);
        }

        return UnixStat.TryLStat(resolved) is { } facts && UnixStat.IsRegular(facts.Mode);
    }
}
