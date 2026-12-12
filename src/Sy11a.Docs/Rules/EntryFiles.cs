using System.Diagnostics.CodeAnalysis;
using Sy11a.Docs.Repository;

namespace Sy11a.Docs.Rules;

// The entry files of a directory (case 0009 R-020, R-022).
//
// An entry file is the `CLAUDE.md` or the `AGENTS.md` of a directory, and
// the harness that loads it is the one that names it: Claude Code reads
// the `CLAUDE.md` and falls back to the `AGENTS.md`, opencode reads the
// `AGENTS.md` and falls back to the `CLAUDE.md`.
//
// The `CONTEXT.md` is an entry file of opencode alone: opencode looks for
// the `AGENTS.md`, then the `CLAUDE.md`, then the `CONTEXT.md`, and in
// that order (opencode v1.19.4, ruling of the review 2026-10-27,
// #906). No rule of Claude Code reads it.
//
// The file of a directory is a file of the git index, never of the disk:
// a regular file and a symlink are entry files, a gitlink is a directory
// of another repository and is no file of this one (R-022).
//
// The fallback of opencode counts a dangling link as missing for every
// one of the three names: opencode reads no file where a link points at
// none, so the next name of the three is the entry file of opencode
// (ruling of the review 2026-10-27, #906).
internal static class EntryFiles
{
    // The two names of an entry file of Claude Code. The comparison is
    // ordinal, so the same names hold on every system.
    internal const string ClaudeMd = "CLAUDE.md";
    internal const string AgentsMd = "AGENTS.md";

    // The third name of opencode: it is an entry file of opencode alone,
    // and no rule of Claude Code reads it (opencode v1.19.4, ruling of
    // the review 2026-10-27, #906).
    //
    // The name lives below the layer line, in the repository layer, and
    // this constant forwards it: the classifier of the AI items and the
    // inventory of them read the name there.
    internal const string ContextMd = EntryNames.ContextMd;

    // The second spelling of the project file of a directory: the
    // `CLAUDE.md` of its `.claude/` directory (issue #736). Claude Code
    // reads the file and falls back to no `AGENTS.md` beside it, and
    // Codex and opencode read no file of the spelling.
    internal const string ClaudeProjectName = ".claude/CLAUDE.md";

    // The target the project file of a directory pairs with: the
    // `AGENTS.md` of the directory above its `.claude/` directory, one
    // step up from the file itself.
    internal const string ProjectPairTarget = "../AGENTS.md";

    // The names of the entry files of opencode, in the order it looks
    // for them: the `AGENTS.md`, then the `CLAUDE.md`, then the
    // `CONTEXT.md` (opencode v1.19.4, ruling of the maintainer,
    // 2026-10-27, #906).
    //
    // The inventory of the AI items reads them too: the order lives in
    // one place, here. The name of the third one is a constant of the
    // repository layer, and #944 (opencode V2, the `AGENTS.md` alone)
    // drops it together with the classifier case, the pass of the
    // inventory that shadows it, the branch of SYD0001 that reads it and
    // the case of the link rule that reads it.
    internal static readonly string[] OpencodeNames = [AgentsMd, ClaudeMd, ContextMd];

    // The entry file of a directory, as Claude Code loads it: the
    // `CLAUDE.md` when the index holds it, and the `AGENTS.md` otherwise.
    // Null when the directory holds neither.
    public static string? ClaudeEntry(RepositorySnapshot snapshot, string directory)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(directory);

        string path = PathIn(directory, ClaudeMd);
        if (IsFile(snapshot, path))
        {
            return path;
        }

        path = PathIn(directory, AgentsMd);
        return IsFile(snapshot, path) ? path : null;
    }

    // The entry file of a directory, as opencode loads it: the first of
    // the `AGENTS.md`, the `CLAUDE.md` and the `CONTEXT.md` that names a
    // file of the repository. Null when the directory holds no such name.
    //
    // The order is the order of opencode v1.19.4: it looks for the
    // `AGENTS.md`, then the `CLAUDE.md`, then the `CONTEXT.md` (ruling
    // of the review 2026-10-27, #906).
    //
    // A dangling link counts as missing for every one of the three
    // names: the link names no file of the repository, and opencode
    // reads no file where a link points at none, so the next name of the
    // three is the entry file of opencode.
    public static async Task<string?> OpencodeEntryAsync(
        RepositorySnapshot snapshot,
        string directory,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(directory);

        foreach (string name in OpencodeNames)
        {
            string path = PathIn(directory, name);
            (bool namesFile, _) = await ResolveEntryAsync(snapshot, path, ct).ConfigureAwait(false);
            if (namesFile)
            {
                return path;
            }
        }

        return null;
    }

    // The resolution of an entry file of a directory: whether it names
    // a file of the repository, and the resolution itself.
    //
    // A symlink entry file names a file only when it resolves inside
    // the repository to a tracked regular file (ruling of the
    // review 2026-10-24, #743): a dangling link names no file, and
    // a harness reads no file where a link points at none.
    public static async Task<(bool NamesFile, ResolvedFile Resolved)> ResolveEntryAsync(
        RepositorySnapshot snapshot,
        string path,
        CancellationToken ct)
    {
        ResolvedFile resolved = await SymlinkResolver.ResolveAsync(snapshot, path, linkTexts: null, ct).ConfigureAwait(false);
        return (resolved.Failure is SymlinkFailure.None, resolved);
    }

    // A regular file or a symlink is an entry file; a gitlink and every
    // other mode are not (R-022).
    public static bool IsEntryFile([NotNullWhen(true)] IndexEntry? entry)
        => entry is not null && (entry.IsRegular || entry.IsSymlink);

    // True when the index holds a file at the path, and when the path is
    // a linked path of #781 that names a file of the index: a regular
    // file or a symlink. A gitlink is a directory of another repository,
    // and it is no file of this one.
    //
    // A linked path is the name the harness loads below a directory
    // link (the `.claude/CLAUDE.md` of `.claude -> shared/claude`): the
    // index holds the file at its real path, and the entry there says
    // whether it is a file.
    public static bool IsFile(RepositorySnapshot snapshot, string path)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(path);

        if (snapshot.TryGetEntry(path, out IndexEntry? entry))
        {
            return IsEntryFile(entry);
        }

        return snapshot.Linked.TryGetReal(path, out string? real)
            && snapshot.TryGetEntry(real, out IndexEntry? linked)
            && IsEntryFile(linked);
    }

    // The path of a file in a directory: the name at the root, and the
    // name below the directory otherwise.
    internal static string PathIn(string directory, string name)
        => RepositoryPaths.PathIn(directory, name);

    // The project file of a directory in its second spelling: the
    // `CLAUDE.md` of the `.claude/` directory of it.
    internal static string ProjectPathIn(string directory)
        => RepositoryPaths.PathIn(directory, ClaudeProjectName);

    // True when a path is the second spelling of the project file of a
    // directory: a `CLAUDE.md` directly under a `.claude` directory that
    // no other `.claude` segment lies above (issue #736). The
    // `CLAUDE.md` of `.claude/rules` and of `.claude/agents` is no
    // project file, and the `CLAUDE.md` of `a/.claude/.claude` is none
    // either.
    internal static bool IsProjectFile(string path)
    {
        string directory = RepositoryPaths.DirectoryOf(path);

        return RepositoryPaths.FileName(path) is ClaudeMd
            && RepositoryPaths.FileName(directory) is ".claude"
            && !RepositoryPaths.HasSegment(RepositoryPaths.DirectoryOf(directory), ".claude");
    }
}
