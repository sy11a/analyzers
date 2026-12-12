using System.Globalization;
using System.Text.RegularExpressions;
using Sy11a.Docs.Markdown;
using Sy11a.Docs.Repository;
using Sy11a.Gate;

namespace Sy11a.Docs.Rules;

// SYD0005, the `@` imports (case 0009 R-030).
//
// The closure of an entry file is the file itself and every file its `@`
// imports lead to, and the gate judges the closure the way Claude Code
// loads it. An import names a path relative to the file that holds it,
// and the path must be a tracked file of the repository within four hops
// of the entry file. An import that names no file, an import that points
// out of the repository and an import that lies too far from the entry
// file are findings: the instructions the import stood for never reach
// the session.
//
// The hop of the entry file is 0, and the hop of an import is one more
// than the hop of the file that holds it. A symlink is no hop at all: the
// file a link points at is loaded in the place of the link, and a pointer
// `CLAUDE.md` with the line `@AGENTS.md` is one hop, as the spec says.
// A link is resolved before the file it names is queued, so the queue of
// the closure holds regular files only.
//
// A cycle is no finding: a file that is loaded already is not loaded
// again, so every file of the closure is loaded once (R-030). A file
// that lies at a lower hop is no finding either: the closure holds the
// file already, and the import adds no hop to it.
//
// The closure holds the name each of its files is loaded by beside the
// files themselves: the linked name of a file below a directory link
// (#781), and the path of the file itself in every other case. The file
// is the file the harness reads, and the name is the name it counts the
// file under, so one file the harness loads under one name is counted
// once (#900).
internal static class ImportClosure
{
    // The rule of the `@` imports.
    private const string RuleId = "SYD0005";

    // The hops Claude Code follows from the entry file: the file of the
    // fourth hop is the last one it loads.
    private const int MaxHops = 4;

    // The closure of the entry file: the regular files it loads, the
    // entry file first, the name each of them is loaded by, the findings
    // of the imports that do not resolve, and the finding of an entry
    // link that points at no file.
    //
    // The closure is walked breadth-first from the entry file (hop 0), so
    // the files come out in the order of their distance from it. The
    // queue holds regular files only: a link is resolved before the file
    // it names is queued, and a gitlink is no file of the repository.
    public static async Task<ImportClosureResult> ResolveAsync(
        RepositorySnapshot snapshot,
        string entryPath,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(entryPath);

        List<Finding> findings = [];

        // The regular files of the closure, and the name each of them is
        // loaded by, in the order of the files.
        List<string> files = [];
        List<string> names = [];

        // The hop at which each file of the closure was queued: the entry
        // file at 0, and the name it is loaded by. A file that the
        // closure holds already is not queued again: a cycle is no
        // finding (R-030).
        Dictionary<string, Queued> queued = [with(StringComparer.Ordinal)];

        // The entry file may be a link: it is resolved once, and the file
        // it points at is the entry of the closure.
        (string? start, Finding? entryFinding) = await ResolveEntryAsync(snapshot, entryPath, ct).ConfigureAwait(false);
        if (start is null)
        {
            // The entry file names no file of the repository: the closure
            // is empty, and the finding of a link that points at no file
            // is on the result.
            //
            // The result is shared by the rules of the run, so its lists
            // are copies: no rule can change the closure of another.
            return new ImportClosureResult([.. files], [.. names], [.. findings], entryFinding);
        }

        await WalkAsync(snapshot, entryPath, start, files, names, queued, findings, ct).ConfigureAwait(false);

        return new ImportClosureResult([.. files], [.. names], [.. findings], EntryFinding: null);
    }

    // The walk of the closure: the files it loads and the name each of
    // them is loaded by, breadth-first from the entry file (hop 0).
    //
    // The queue holds regular files only: a link is resolved before the
    // file it names is queued, and a gitlink is no file of the
    // repository.
    private static async Task WalkAsync(
        RepositorySnapshot snapshot,
        string entryPath,
        string start,
        List<string> files,
        List<string> names,
        Dictionary<string, Queued> queued,
        List<Finding> findings,
        CancellationToken ct)
    {
        // The entry file is loaded under the name the harness knows it
        // by: the linked name of a linked path of #781, and the path of
        // the file itself in every other case.
        queued[start] = new Queued(0, Name(snapshot, entryPath, start));

        Queue<string> queue = new();
        queue.Enqueue(start);

        while (queue.Count > 0)
        {
            string path = queue.Dequeue();

            if (!snapshot.TryGetEntry(path, out IndexEntry? entry) || !entry.IsRegular)
            {
                // The queue holds regular files only, and a gitlink is no
                // file of this repository.
                continue;
            }

            // The file is a regular file, so its text is loaded.
            files.Add(path);
            names.Add(queued[path].Name);
            await ProcessFileAsync(snapshot, entry, path, entryPath, queued, queue, findings, ct).ConfigureAwait(false);
        }
    }

    // The entry file of the closure: the file the entry path names, the
    // file the link of the entry path points at, or the file a linked
    // entry path names. The path is null when the entry names no file of
    // the repository. The finding is the finding of a link that points
    // at no file, and null otherwise.
    private static async Task<(string? Path, Finding? Finding)> ResolveEntryAsync(
        RepositorySnapshot snapshot,
        string entryPath,
        CancellationToken ct)
    {
        if (!snapshot.TryGetEntry(entryPath, out IndexEntry? entry))
        {
            if (!snapshot.Linked.TryGetReal(entryPath, out _))
            {
                // The index holds no file at the path, and the path
                // names no file below a directory link either: there is
                // nothing to load.
                return (null, null);
            }

            // The entry path is a linked path of #781: the file it names
            // lies below a directory link (the `.claude/CLAUDE.md` of
            // `.claude -> shared/claude`), and the branch below resolves
            // it the way it resolves a symlink.
        }
        else if (!entry.IsSymlink)
        {
            // A regular file is the entry of the closure itself.
            return (entryPath, null);
        }

        // The entry file is a link or a linked path: the file it points
        // at is the entry of the closure, and a link that points at no
        // file of the repository is a finding on the entry file.
        ResolvedFile resolved = await SymlinkResolver.ResolveAsync(snapshot, entryPath, linkTexts: null, ct).ConfigureAwait(false);
        if (resolved.Path is null)
        {
            return (null, DocsFinding.Create(RuleId, entryPath, 1, 0, SymlinkMessage.Of(resolved)));
        }

        return (resolved.Path, null);
    }

    // The text of the regular file is read, and every `@` import it holds
    // is resolved: the target of an import that resolves is queued one hop
    // further than the file that holds it, and an import that does not
    // resolve is a finding.
    private static async Task ProcessFileAsync(
        RepositorySnapshot snapshot,
        IndexEntry entry,
        string path,
        string entryPath,
        Dictionary<string, Queued> queued,
        Queue<string> queue,
        List<Finding> findings,
        CancellationToken ct)
    {
        string text = await snapshot.ReadTextAsync(entry, ct).ConfigureAwait(false);
        IReadOnlyList<MarkdownImport> imports;
        try
        {
            imports = MarkdownReader.ReadImports(FrontmatterSplitter.Split(text));
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw new PatternException(
                "the @ imports of '" + Sy11a.Gate.ShownText.Of(path) + "' could not be read: " + Sy11a.Gate.ShownText.Clean(ex.Message),
                ex);
        }

        foreach (MarkdownImport import in imports)
        {
            (Finding? finding, string file, string name) = await ResolveImportAsync(snapshot, path, entryPath, queued, import, ct).ConfigureAwait(false);
            if (finding is not null)
            {
                findings.Add(finding);
                continue;
            }

            if (file.Length is 0)
            {
                // The file is loaded already: a cycle is no finding.
                continue;
            }

            queued[file] = new Queued(queued[path].Hop + 1, name);
            queue.Enqueue(file);
        }
    }

    // The target of an import, resolved against the directory of the file
    // that holds it, the name the harness loads the target by, and the
    // finding of the import that does not resolve.
    //
    // The file and the name are empty when the import does not resolve or
    // when the file it names is loaded already.
    private static async Task<(Finding? Finding, string File, string Name)> ResolveImportAsync(
        RepositorySnapshot snapshot,
        string path,
        string entryPath,
        Dictionary<string, Queued> queued,
        MarkdownImport import,
        CancellationToken ct)
    {
        string? resolved = RepositoryPaths.Resolve(RepositoryPaths.DirectoryOf(path), import.Path);
        if (resolved is null)
        {
            return (DocsFinding.Create(RuleId, path, import.Line, import.Column, "@" + Sy11a.Gate.ShownText.Of(import.Path) + " leaves the repository"), string.Empty, string.Empty);
        }

        // A path below a link to a directory is no file of the index: the
        // resolver follows the link and names the file at its end.
        if (!EntryFiles.IsFile(snapshot, resolved) && SymlinkResolver.LinkedDirectory(snapshot, resolved) is null)
        {
            return (DocsFinding.Create(RuleId, path, import.Line, import.Column, "@" + Sy11a.Gate.ShownText.Of(import.Path) + " does not resolve to a tracked file"), string.Empty, string.Empty);
        }

        // A link is no hop of its own: the file it points at is loaded in
        // the place of the link, at the hop of the import.
        ResolvedFile link = await SymlinkResolver.ResolveAsync(snapshot, resolved, linkTexts: null, ct).ConfigureAwait(false);
        string? target = link.Path;
        if (target is null)
        {
            // The link points at no file of the repository: the finding is
            // on the import, and it says why the target does not resolve.
            return (DocsFinding.Create(RuleId, path, import.Line, import.Column, SymlinkMessage.Of(link)), string.Empty, string.Empty);
        }

        if (queued.ContainsKey(target))
        {
            // The file is loaded already: a cycle is no finding, and the
            // file is not loaded a second time.
            return (null, string.Empty, string.Empty);
        }

        int targetHop = queued[path].Hop + 1;
        if (targetHop > MaxHops)
        {
            return (
                DocsFinding.Create(
                    RuleId,
                    path,
                    import.Line,
                    import.Column,
                    string.Create(CultureInfo.InvariantCulture, $"@{Sy11a.Gate.ShownText.Of(import.Path)} is {targetHop} hops from {Sy11a.Gate.ShownText.Of(entryPath)}; Claude Code follows {MaxHops}")),
                string.Empty,
                string.Empty);
        }

        return (null, target, Name(snapshot, resolved, target));
    }

    // The name the harness loads a file of the closure by: the linked
    // name of a path below a directory link (#781), and the path of the
    // file itself in every other case.
    //
    // The name of an import is the path the import spells, and the name
    // of the entry file is the path the entry spells: the harness loads
    // a file under the name it spells it by.
    private static string Name(RepositorySnapshot snapshot, string path, string file)
        => snapshot.Linked.TryGetReal(path, out _) ? path : file;

    // A file of the closure that is queued: the hop at which it was
    // queued, and the name the harness loads it by.
    private sealed record Queued(int Hop, string Name);
}
