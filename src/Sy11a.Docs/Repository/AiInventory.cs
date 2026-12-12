namespace Sy11a.Docs.Repository;

// The inventory of the AI items of a repository (case 0009 R-035): the
// tracked files the classifier names, with the collection each of them
// belongs to. A tracked file that is not an AI item is not in the
// inventory, and the gate never reads it.
//
// The linked paths of #781 are items too, under the name the harness
// loads them by (the linked path): a repository with no directory link
// holds none, and its inventory is exactly the one of today.
internal static class AiInventory
{
    // The inventory of the snapshot: every tracked path and every linked
    // path whose collection is not None, sorted by path with an ordinal
    // comparison, so that the rules and the report read the items in the
    // same order on every system.
    //
    // The names of opencode are the names it looks for, in the order it
    // looks for them: they tell the inventory which `CONTEXT.md` the
    // harness loads, and a `CONTEXT.md` that no harness loads is no item
    // of the inventory (ruling of the review 2026-10-28, #949).
    public static async Task<IReadOnlyDictionary<string, AiCollection>> BuildAsync(
        RepositorySnapshot snapshot,
        string? knowledgeRoot,
        IReadOnlyList<string> opencodeNames,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(opencodeNames);

        SortedDictionary<string, AiCollection> items = [with(StringComparer.Ordinal)];

        // The skills are named by the `SKILL.md` they hold, and a skill
        // lies below a directory link as much as anywhere else: the
        // directories are read from the tracked paths and the linked
        // paths together.
        IReadOnlySet<string> skillDirectories = AiItemClassifier.SkillDirectories(Paths(snapshot.Entries).Concat(snapshot.Linked.Files));

        foreach (IndexEntry entry in snapshot.Entries)
        {
            // A gitlink (mode 160000) is a submodule: the directory of
            // another repository, not a file of this one. The files of the
            // submodule are not tracked here, so a gitlink is not an AI
            // item.
            if (entry.IsSubmodule)
            {
                continue;
            }

            AiCollection collection = AiItemClassifier.Classify(entry.Path, knowledgeRoot, skillDirectories);
            if (collection is not AiCollection.None)
            {
                items[entry.Path] = collection;
            }
        }

        foreach (string linked in snapshot.Linked.Files)
        {
            // The harness loads the file under the linked path, and
            // SYD0003 counts what the harness reads: the item is keyed by
            // that name. A linked path the index holds as an entry of its
            // own is not listed here (the index wins), so the two loops
            // name no path twice.
            AiCollection collection = AiItemClassifier.Classify(linked, knowledgeRoot, skillDirectories);
            if (collection is not AiCollection.None)
            {
                items[linked] = collection;
            }
        }

        await DropShadowedContextFilesAsync(snapshot, items, opencodeNames, ct).ConfigureAwait(false);

        return items;
    }

    // The pass that drops the `CONTEXT.md` that opencode does not load: the
    // files of a directory whose `AGENTS.md` or `CLAUDE.md` names a file.
    //
    // The names before the `CONTEXT.md` in the order opencode looks for
    // them are the names that shadow it: the earlier name wins, so
    // opencode reads that one and no harness reads the `CONTEXT.md`.
    //
    // The third name of opencode is an item only where opencode loads
    // it: a `CONTEXT.md` of a directory whose `AGENTS.md` or `CLAUDE.md`
    // names a file is loaded by no harness — the earlier name wins —
    // and it is no item of the inventory (ruling of the maintainer,
    // 2026-10-28, #949). The check walks the names before the
    // `CONTEXT.md` in the order opencode looks for them, and the name is
    // a constant of this layer: #944 drops it together with the
    // classifier case, this pass, the branch of SYD0001 and the case of
    // the link rule.
    //
    // An earlier name shadows the `CONTEXT.md` only when it NAMES a
    // file: a dangling link names no file, and opencode counts it as
    // missing (#906), so while no other name of the level names a file,
    // the `CONTEXT.md` behind it stays an item of the inventory, for
    // opencode loads it (ruling of the review 2026-10-28, #949).
    private static async Task DropShadowedContextFilesAsync(
        RepositorySnapshot snapshot,
        SortedDictionary<string, AiCollection> items,
        IReadOnlyList<string> opencodeNames,
        CancellationToken ct)
    {
        List<string> shadowed = [];
        foreach ((string path, AiCollection collection) in items)
        {
            if (collection is not AiCollection.EntryFile
                || RepositoryPaths.FileName(path) is not EntryNames.ContextMd)
            {
                continue;
            }

            string directory = RepositoryPaths.DirectoryOf(path);
            bool isShadowed = false;
            foreach (string name in opencodeNames)
            {
                if (name is EntryNames.ContextMd)
                {
                    break;
                }

                string pathOfName = RepositoryPaths.PathIn(directory, name);
                if (await NamesFileAsync(snapshot, pathOfName, ct).ConfigureAwait(false))
                {
                    isShadowed = true;
                    break;
                }
            }

            if (isShadowed)
            {
                // The items are removed below the walk: the dictionary is
                // read while it is walked.
                shadowed.Add(path);
            }
        }

        foreach (string path in shadowed)
        {
            _ = items.Remove(path);
        }
    }

    // True when the path names a file of the repository: the resolver
    // follows the links of the path and answers with the file at its end.
    // A regular file names itself, a gitlink names no file of this
    // repository, and a dangling link names none either.
    //
    // A path below a directory link of #781 resolves through the link to
    // the file it names, so the one call answers the linked paths too.
    private static async Task<bool> NamesFileAsync(RepositorySnapshot snapshot, string path, CancellationToken ct)
    {
        ResolvedFile resolved = await SymlinkResolver.ResolveAsync(snapshot, path, linkTexts: null, ct).ConfigureAwait(false);
        return resolved.Failure is SymlinkFailure.None;
    }

    // The paths of the entries: the classifier reads the tracked paths of
    // the repository, not its entries. A gitlink is left out: it is the
    // directory of another repository, and it holds no tracked file of
    // this repository.
    private static IEnumerable<string> Paths(IReadOnlyList<IndexEntry> entries)
    {
        foreach (IndexEntry entry in entries)
        {
            if (entry.IsSubmodule)
            {
                continue;
            }

            yield return entry.Path;
        }
    }
}
