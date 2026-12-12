using Sy11a.Docs.Repository;

namespace Sy11a.Docs.Rules;

// The sources of the link rule (case 0009 R-035): the files whose links
// the rule reads.
//
// The sources are the AI items of the collections the rule checks: the
// entry files, the rules, the agents, the commands, the notes of the
// lean-worker, the knowledge, the decisions, the cases, the plans of the
// cases and the handoffs, and the Markdown files of the skills. The files
// of the `@` closure of an entry file are sources too: the harness loads
// them with the entry file, and a dead link in one of them sends the
// agent to a file that is not there.
//
// The paths come from the inventory of the AI items, so a linked path of
// #781 is a source as well: the harness reads that file under its linked
// name.
//
// The list holds every path once, in the ordinal order of the path.
internal static class LinkSources
{
    // The sources of the run: the paths of the AI items the rule checks
    // and the files of the `@` closure of every entry file.
    public static async Task<IReadOnlyList<string>> CollectAsync(
        ImportClosures closures,
        IReadOnlyDictionary<string, AiCollection> inventory,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(closures);
        ArgumentNullException.ThrowIfNull(inventory);

        SortedSet<string> sources = [with(StringComparer.Ordinal)];

        foreach ((string path, AiCollection collection) in inventory)
        {
            if (!IsSource(collection, path))
            {
                continue;
            }

            _ = sources.Add(path);

            // A `CONTEXT.md` carries no closure: opencode has no import
            // syntax, so no file is loaded with it (ruling of the
            // review 2026-10-28, #949).
            if (collection is not AiCollection.EntryFile
                || RepositoryPaths.FileName(path) is EntryFiles.ContextMd)
            {
                continue;
            }

            // The closure of the entry file: the files the harness loads
            // with it are sources too.
            ImportClosureResult closure = await closures.ForAsync(path, ct).ConfigureAwait(false);

            foreach (string file in closure.Files)
            {
                _ = sources.Add(file);
            }
        }

        return [.. sources];
    }

    // True when the path is a source of the rule: the collections the rule
    // reads, and the Markdown files of the skills.
    private static bool IsSource(AiCollection collection, string path)
    {
        return collection switch
        {
            AiCollection.EntryFile
            or AiCollection.Rule
            or AiCollection.Agent
            or AiCollection.Command
            or AiCollection.LeanWorkerNote
            or AiCollection.Knowledge
            or AiCollection.Decision
            or AiCollection.Case
            or AiCollection.CasePlan
            or AiCollection.Handoff => true,

            // A skill holds files of its own, and only its Markdown files
            // are read by the rule.
            AiCollection.Skill => path.EndsWith(".md", StringComparison.Ordinal),

            _ => false,
        };
    }
}
