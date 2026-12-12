using System.Globalization;
using System.Text;
using Sy11a.Docs.Markdown;
using Sy11a.Docs.Repository;
using Sy11a.Gate;

namespace Sy11a.Docs.Rules;

// SYD0003, the size of the session start set (case 0009 R-040).
//
// The set of Claude Code is the entry file of the root of the repository
// with the closure of its `@` imports (R-030), the `.claude/CLAUDE.md` of
// the root with the closure of its imports, and every rule of `.claude/`
// that no `paths:` frontmatter scopes. The set of opencode is the entry
// file of the root and every file the `instructions` of `opencode.json`
// match: opencode reads no import and no unscoped rule.
//
// A tracked `MEMORY.md` is no part of a start set: the harness reads its
// memory from the machine and not from the repository. Such a file counts
// only when an import or a rule loads it.
//
// A file of a set is counted as the harness loads it: Claude Code 2.1.311
// loads one real file once, under its first name in its load order, and
// opencode v1.19.4 counts one real file once per name (rulings of the
// maintainer 2026-10-26 and 2026-10-27, #900 and #947).
//
// A set that is over the budget of its harness is one finding, on the
// entry file of the set. The size of a file is the number of its bytes,
// as the repository holds them (R-040): a byte order mark and bytes
// that are no UTF-8 count as they are.
internal static class StartSetRule
{
    // The rule of the size of the start set.
    private const string RuleId = "SYD0003";

    // The config of opencode: the file the finding of the opencode set
    // names when the set has no entry file.
    private const string OpencodeConfig = "opencode.json";

    // The `CLAUDE.md` of the `.claude/` directory of the root: Claude
    // Code reads it as the project file of the root, and loads it with
    // the closure of its imports (R-040).
    private const string ClaudeProjectFile = ".claude/CLAUDE.md";

    // The bytes a token weighs in the estimate of the report (R-040):
    // 0.38 Claude tokens per byte, from the T2 measurement.
    private const double BytesPerToken = 0.38;

    // The number of the largest files a finding names.
    private const int LargestFiles = 3;

    // The build of the two start sets: the set of Claude Code and the set
    // of opencode, with the rules that a `paths:` frontmatter scopes out
    // of the set of Claude Code.
    //
    // The sets are built once and read by every check that needs them.
    public static async Task<StartSets> BuildAsync(
        RepositorySnapshot snapshot,
        ImportClosures closures,
        IReadOnlyDictionary<string, AiCollection> inventory,
        InstructionsResult instructions,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(closures);
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(instructions);

        List<string> scoped = [];

        StartSet claude = await ClaudeSetAsync(snapshot, closures, inventory, scoped, ct).ConfigureAwait(false);
        StartSet opencode = await OpencodeSetAsync(snapshot, instructions, ct).ConfigureAwait(false);

        // The scoped rules come in the ordinal order of their path, so the
        // report of a run does not depend on the order of the index.
        scoped.Sort(StringComparer.Ordinal);

        return new StartSets(claude, opencode, scoped);
    }

    // The check of the two start sets: the findings of the sets that are
    // over the budget of their harness.
    //
    // The budgets are the settings `sessionBudgetBytes.claude` and
    // `sessionBudgetBytes.opencode` (R-011).
    public static IReadOnlyList<Finding> Check(StartSets sets, int claudeBudget, int opencodeBudget)
    {
        ArgumentNullException.ThrowIfNull(sets);

        List<Finding> findings = [];

        Finding? claudeFinding = OverBudget(sets.Claude, "Claude Code", claudeBudget);
        if (claudeFinding is not null)
        {
            findings.Add(claudeFinding);
        }

        Finding? opencodeFinding = OverBudget(sets.Opencode, "opencode", opencodeBudget);
        if (opencodeFinding is not null)
        {
            findings.Add(opencodeFinding);
        }

        return findings;
    }

    // The set of Claude Code: the entry file of the root with the closure
    // of its imports, the `.claude/CLAUDE.md` of the root with the closure
    // of its imports, and the unscoped rules (R-040, ruling of the
    // maintainer 2026-10-24).
    //
    // A tracked `MEMORY.md` is no part of the set: the harness reads its
    // memory from the machine and not from the repository. Such a file
    // counts only when an import or a rule loads it.
    //
    // The findings of the closures are SYD0005's: this rule counts the
    // files a closure loads, and says nothing about the imports that do
    // not resolve.
    private static async Task<StartSet> ClaudeSetAsync(
        RepositorySnapshot snapshot,
        ImportClosures closures,
        IReadOnlyDictionary<string, AiCollection> inventory,
        List<string> scoped,
        CancellationToken ct)
    {
        // The real files the set holds already: Claude Code loads one
        // real file once, under its first name in its load order (ruling
        // of the maintainer 2026-10-27, #947).
        HashSet<string> counted = [with(StringComparer.Ordinal)];

        // The adder of the closures of the Claude set: it holds the
        // snapshot, the closures and the files counted already, and the
        // two steps that add a closure share it.
        Func<Dictionary<string, int>, string, CancellationToken, Task> addClosure = ClosureAdder(snapshot, closures, counted);

        // The entry file of the root is the start of the set: Claude Code
        // loads it with the closure of its imports.
        (string? entry, Dictionary<string, int> files) = await StartAsync(
            EntryFiles.ClaudeEntry(snapshot, string.Empty),
            addClosure,
            ct).ConfigureAwait(false);

        // The `.claude/CLAUDE.md` of the root is an entry file of its own:
        // the harness loads it and the files its imports lead to. The load
        // order of Claude Code 2.1.311 is the entry closure, then this
        // file, then the rules, and one real file is loaded once, under
        // the first name of that order (ruling of the maintainer
        // 2026-10-27, #947).
        bool hasProjectFile = EntryFiles.IsFile(snapshot, ClaudeProjectFile);
        if (hasProjectFile)
        {
            await addClosure(files, ClaudeProjectFile, ct).ConfigureAwait(false);
        }

        await AddRulesAsync(snapshot, inventory, files, counted, scoped, ct).ConfigureAwait(false);

        // The set has no entry file: the finding names the project file
        // of the root, when the index holds it, and not the first rule
        // of `.claude/` that the ordinal order puts first.
        return new StartSet(entry, hasProjectFile ? ClaudeProjectFile : null, files);
    }

    // The files of the closure of an entry file of the Claude set,
    // counted in the set under the name the harness loads them by.
    //
    // The adder holds the snapshot, the closures of the repository and
    // the real files the set holds already: the entry closure and the
    // closure of the project file of the root are added through it, and
    // both count a real file once.
    //
    // The adder is the action itself: an action that only awaits a method
    // of its own would be an async state machine with nothing to do, and
    // the gate reads a method group as no action at all.
    private static Func<Dictionary<string, int>, string, CancellationToken, Task> ClosureAdder(
        RepositorySnapshot snapshot,
        ImportClosures closures,
        HashSet<string> counted)
    {
        return async (set, path, token) =>
        {
            // The closure holds the regular files the harness loads: the
            // entry file itself, or the file its link points at. The entry
            // is therefore not added a second time.
            ImportClosureResult closure = await closures.ForAsync(path, token).ConfigureAwait(false);

            // The closure holds the name each of its files is loaded by: the
            // linked name of a file below a directory link (#781), and the
            // path of the file itself in every other case. Claude Code
            // 2.1.311 loads one real file once, under its first name in its
            // load order (ruling of the maintainer 2026-10-27, #947), so a
            // file that the closures reach both is counted once.
            //
            // The closure resolved the file of every name already: the file
            // of a name is the real path of it, and the add resolves it no
            // second time.
            for (int i = 0; i < closure.Names.Count; i++)
            {
                await AddOnceAsync(snapshot, set, counted, closure.Names[i], closure.Files[i], token).ConfigureAwait(false);
            }
        };
    }

    // The rules of `.claude/` that no `paths:` frontmatter scopes: they
    // are loaded at the start of every session. The rules that a
    // `paths:` frontmatter scopes go into `scoped`.
    private static async Task AddRulesAsync(
        RepositorySnapshot snapshot,
        IReadOnlyDictionary<string, AiCollection> inventory,
        Dictionary<string, int> files,
        HashSet<string> counted,
        List<string> scoped,
        CancellationToken ct)
    {
        foreach ((string path, AiCollection collection) in inventory)
        {
            // The classifier checks entry names before harness paths, so a
            // `CLAUDE.md` or `AGENTS.md` under `.claude/rules/` is an entry
            // file. Claude Code still loads every Markdown rule there (R-040).
            bool isRule = collection is AiCollection.Rule
                || (path.StartsWith(".claude/rules/", StringComparison.Ordinal)
                    && path.EndsWith(".md", StringComparison.Ordinal));
            if (!isRule)
            {
                continue;
            }

            if (await IsScopedAsync(snapshot, path, ct).ConfigureAwait(false))
            {
                // A rule with a `paths:` frontmatter is loaded on demand,
                // when a file of its paths is read: it is no part of the
                // start of a session.
                scoped.Add(path);
                continue;
            }

            // A rule is named by its real path: Claude Code reaches a
            // rule through a link under the real path of it (ruling of
            // the maintainer 2026-10-27, #947).
            string? real = await ResolveFileAsync(snapshot, path, ct).ConfigureAwait(false);
            if (real is null)
            {
                // A rule that points at no file of the repository adds
                // nothing to the set.
                continue;
            }

            await AddOnceAsync(snapshot, files, counted, name: real, real: real, ct).ConfigureAwait(false);
        }
    }

    // The set of opencode: the entry file of the root and every file the
    // `instructions` of `opencode.json` match. opencode reads no `@`
    // import and no rule of `.claude/`.
    private static async Task<StartSet> OpencodeSetAsync(
        RepositorySnapshot snapshot,
        InstructionsResult instructions,
        CancellationToken ct)
    {
        // The entry file of the root is the start of the set: opencode
        // loads the file itself, and reads no import of it.
        string? entryFile = await EntryFiles
            .OpencodeEntryAsync(snapshot, string.Empty, ct)
            .ConfigureAwait(false);

        (string? entry, Dictionary<string, int> files) = await StartAsync(
            entryFile,
            FileAdder(snapshot),
            ct).ConfigureAwait(false);

        // The files the `instructions` name are the set under the names
        // opencode loads them by: the name of a match and the file of the
        // index it resolves to. One real file under two names counts once
        // per name (opencode v1.19.4 dedupes by lexical path, #947
        // facts).
        for (int i = 0; i < instructions.Files.Count; i++)
        {
            await AddNamedAsync(snapshot, files, instructions.Files[i], instructions.Reals[i], ct).ConfigureAwait(false);
        }

        return new StartSet(entry, OpencodeConfig, files);
    }

    // The start of a set: the files of the set, and the entry file the
    // set was loaded from.
    //
    // The entry file is added to the set by `add`, because the two
    // harnesses load it differently: Claude Code loads the entry with
    // the closure of its imports, and opencode loads the file itself. A
    // set with no entry file holds no file through this step.
    private static async Task<(string? Entry, Dictionary<string, int> Files)> StartAsync(
        string? entry,
        Func<Dictionary<string, int>, string, CancellationToken, Task> add,
        CancellationToken ct)
    {
        Dictionary<string, int> files = [with(StringComparer.Ordinal)];

        if (entry is not null)
        {
            await add(files, entry, ct).ConfigureAwait(false);
        }

        return (entry, files);
    }

    // The size of a file of the opencode set: the number of its bytes, as
    // the repository holds them (R-040): a byte order mark and bytes
    // that are no UTF-8 count as they are.
    //
    // The path is the name the harness loads the file by, and the file
    // is counted under that name: a linked path of #781 is counted under
    // the linked path, and every other path under the file its links
    // point at, as today: a repository with no directory link gives
    // byte-identical reports.
    //
    // The set of opencode counts one real file the harness loads under
    // two names once per name (ruling of the maintainer 2026-10-26,
    // #900): opencode v1.19.4 dedupes its instructions by the lexical
    // path. The set of Claude Code counts such a file once (ruling of
    // the maintainer 2026-10-27, #947).
    //
    // A file the set reaches twice under one name (the entry file and an
    // instruction) is counted once.
    //
    // The adder holds the snapshot of the repository: it reads the files
    // of the set through it.
    //
    // The adder is the action itself: an action that only awaits a method
    // of its own would be an async state machine with nothing to do, and
    // the gate reads a method group as no action at all.
    private static Func<Dictionary<string, int>, string, CancellationToken, Task> FileAdder(
        RepositorySnapshot snapshot)
    {
        return async (files, path, token) =>
        {
            string? real = await ResolveFileAsync(snapshot, path, token).ConfigureAwait(false);
            if (real is null)
            {
                // A gitlink, a dangling link and a link that leaves the
                // repository add nothing to the set.
                return;
            }

            int? size = await SizeOfAsync(snapshot, real, token).ConfigureAwait(false);
            if (size is null)
            {
                // The path holds no file to read: it adds nothing to the set.
                return;
            }

            _ = files.TryAdd(snapshot.Linked.TryGetReal(path, out _) ? path : real, size.Value);
        };
    }

    // The file of the Claude set, counted once: the file is added under
    // the name the harness loads it by, and its real path joins the real
    // files the set holds already.
    //
    // Claude Code 2.1.311 loads one real file once per session, under
    // the first name in its load order (ruling of the maintainer
    // 2026-10-27, #947): a real file that the set reaches under two
    // names is counted once, under the name it comes first by.
    //
    // The real path is the path of the file the harness reads: the
    // closure resolved the file of every name already, and a rule
    // resolves its own path before it is added. The bytes of the file
    // are read only when the file is added, so a real file the set
    // reaches under several names is read once.
    private static async Task AddOnceAsync(
        RepositorySnapshot snapshot,
        Dictionary<string, int> files,
        HashSet<string> counted,
        string name,
        string real,
        CancellationToken ct)
    {
        if (counted.Contains(real))
        {
            // The real file is in the set already: Claude Code loads it
            // once, under its first name in its load order.
            return;
        }

        int? size = await SizeOfAsync(snapshot, real, ct).ConfigureAwait(false);
        if (size is null)
        {
            // The path holds no file to read: it adds nothing to the set.
            return;
        }

        _ = counted.Add(real);
        _ = files.TryAdd(name, size.Value);
    }

    // The size of a file of the set: the number of its bytes, as the
    // repository holds them (R-040): a byte order mark and bytes that
    // are no UTF-8 count as they are.
    //
    // The path is the resolved path of the regular file, and the answer
    // is null when the path holds no file to read. Such a path adds
    // nothing to the set.
    private static async Task<int?> SizeOfAsync(
        RepositorySnapshot snapshot,
        string real,
        CancellationToken ct)
    {
        if (!snapshot.TryGetEntry(real, out IndexEntry? entry))
        {
            return null;
        }

        ReadOnlyMemory<byte> bytes = await snapshot.ReadBytesAsync(entry, ct).ConfigureAwait(false);
        return bytes.Length;
    }

    // A file of the set under the name the harness loads it by: the name
    // is the name the match of an `instructions` entry has, and the file
    // is the file of the index the name resolves to.
    //
    // The bytes are the bytes of that file: the harness reads the file
    // the name stands for. A file the set reaches twice under one name is
    // counted once.
    private static async Task AddNamedAsync(
        RepositorySnapshot snapshot,
        Dictionary<string, int> files,
        string name,
        string real,
        CancellationToken ct)
    {
        if (!snapshot.TryGetEntry(real, out IndexEntry? entry))
        {
            // The file is no file of the index: it adds nothing to the
            // set.
            return;
        }

        ReadOnlyMemory<byte> bytes = await snapshot.ReadBytesAsync(entry, ct).ConfigureAwait(false);
        _ = files.TryAdd(name, bytes.Length);
    }

    // The path of the regular file to read for a path of the set: the
    // path itself for a regular file, and the file the links of the path
    // point at for a symlink.
    //
    // Null when the path holds no file to read: a gitlink is a directory
    // of another repository, a dangling link points at no file of the
    // repository, and a link that leaves the repository points outside
    // of it. Such a path adds nothing to the set.
    private static async Task<string?> ResolveFileAsync(
        RepositorySnapshot snapshot,
        string path,
        CancellationToken ct)
    {
        ResolvedFile resolved = await SymlinkResolver.ResolveAsync(snapshot, path, linkTexts: null, ct).ConfigureAwait(false);
        return resolved.Path;
    }

    // True when the file is a rule of `.claude/` that a `paths:`
    // frontmatter scopes: such a rule is loaded on demand, and not at the
    // start of a session.
    //
    // A rule that is a symlink is judged by the file it points at: the
    // harness reads the target of the link.
    //
    // The key is a line of the YAML of the frontmatter that starts with
    // `paths:` at the start of the line: a key that lies under another one
    // is no key of the rule.
    private static async Task<bool> IsScopedAsync(RepositorySnapshot snapshot, string path, CancellationToken ct)
    {
        (_, string? text) = await ResolvedFiles
            .ReadTextAsync(snapshot, path, ct)
            .ConfigureAwait(false);

        if (text is null)
        {
            // A rule that points at no file of the repository is no scoped
            // rule.
            return false;
        }

        Frontmatter? frontmatter = FrontmatterSplitter.Split(text).Frontmatter;
        if (frontmatter is null)
        {
            // A file with no frontmatter is no scoped rule.
            return false;
        }

        foreach (string line in frontmatter.Yaml.Split('\n'))
        {
            if (line.StartsWith("paths:", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // The finding of a set that is over its budget, or null when the set
    // is within it.
    //
    // The finding is on the entry file of the set: the fallback of the set
    // when it has no entry file (the config of opencode, or the
    // `.claude/CLAUDE.md` of the root), and the first file of the set
    // otherwise.
    //
    // The sizes are the bytes of the files of the set, and a set may hold
    // more of them than an `int` counts, so the sum is a `long` (#894).
    private static Finding? OverBudget(StartSet set, string harness, int budget)
    {
        long total = 0;
        foreach (int size in set.Files.Values)
        {
            total += size;
        }

        if (total <= budget)
        {
            return null;
        }

        return DocsFinding.Create(RuleId, PathOf(set), 1, 0, Message(harness, total, budget, set.Files));
    }

    // The path of the finding of a set: the entry file of the set, the
    // fallback of the set when it has no entry file, and the first file
    // of the set otherwise.
    //
    // The fallback of the Claude set is the `.claude/CLAUDE.md` of the
    // root, when the index holds it. The config of opencode needs no
    // check: the files of the opencode set come from its entry file or
    // from the `instructions` of the config, and these need a tracked
    // config. A set that holds files and no entry file therefore tracks
    // its config.
    //
    // The set holds a file: a set with no file weighs no bytes and is
    // over no budget, so the path is never asked of it.
    private static string PathOf(StartSet set)
    {
        if (set.Entry is not null)
        {
            return set.Entry;
        }

        if (set.Fallback is not null)
        {
            return set.Fallback;
        }

        // The first file of the set, in the ordinal order of the path.
        return set.Files.Keys.Order(StringComparer.Ordinal).First();
    }

    // The message of the finding: the size of the set, the estimate of its
    // tokens, the budget it passes and the largest files of the set.
    //
    // The estimate is 0.38 Claude tokens per byte (R-040), and the
    // largest files are the three biggest, the path of the file breaking
    // a tie.
    private static string Message(string harness, long total, int budget, IReadOnlyDictionary<string, int> files)
    {
        int tokens = (int)Math.Round(total * BytesPerToken, MidpointRounding.AwayFromZero);

        StringBuilder message = new();
        message.Append("the ").Append(harness).Append(" start set is ")
            .Append(total.ToString(CultureInfo.InvariantCulture))
            .Append(" bytes (about ").Append(tokens.ToString(CultureInfo.InvariantCulture))
            .Append(" tokens), over the budget of ").Append(budget.ToString(CultureInfo.InvariantCulture))
            .Append(" bytes; largest: ")
            .AppendJoin(
                ", ",
                files.OrderByDescending(static f => f.Value)
                    .ThenBy(static f => f.Key, StringComparer.Ordinal)
                    .Take(LargestFiles)
                    .Select(static f => Sy11a.Gate.ShownText.Of(f.Key) + " (" + f.Value.ToString(CultureInfo.InvariantCulture) + ")"));

        return message.ToString();
    }
}
