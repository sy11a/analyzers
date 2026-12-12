using System.Globalization;
using Sy11a.Docs.Repository;
using Sy11a.Gate;

namespace Sy11a.Docs.Rules;

// SYD0016, the drift between the two start sets (case 0009 R-083).
//
// The two harnesses load different sets: Claude Code follows the `@`
// closure of the entry file and loads the rules of `.claude/` that no
// `paths:` frontmatter scopes, opencode reads its entry file of the root
// (R-040) and the files the `instructions` of `opencode.json` name. The
// files that only one of the two sets holds are the drift.
//
// The drift is an advisory signal by default, and a SYD0016 finding when
// the repository sets `loadSetParity` to `block` (R-011, R-083). It is
// never both.
//
// The comparison is by the resolved path of the files: two names of one
// real file are one file of the drift.
//
// The root `CLAUDE.md` in the pointer form holds no instructions of its
// own: it names the `AGENTS.md` that opencode reads, and it is no drift
// (ruling of the review 2026-10-26).
internal static class LoadSetDriftRule
{
    // The rule of the drift between the two start sets.
    private const string RuleId = "SYD0016";

    // The kind of the advisory signal of the drift.
    private const string SignalKind = "load-set-drift";

    // The entry file of the root of the repository: in the pointer form
    // it is no file of the Claude side of the comparison.
    private const string RootClaudeFile = "CLAUDE.md";

    // The check of the drift: the findings of the drift when the
    // repository blocks it, and the advisory signals of the drift when it
    // does not.
    //
    // The drift is computed whether the repository tracks an
    // `opencode.json` or not: opencode loads the `AGENTS.md` of the root
    // without one (ruling of the review 2026-10-26).
    public static async Task<SessionSetResult> CheckAsync(
        RepositorySnapshot snapshot,
        StartSets sets,
        bool block,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(sets);

        Dictionary<string, int> claude = await SideAsync(snapshot, sets.Claude, ct).ConfigureAwait(false);
        Dictionary<string, int> opencode = await SideAsync(snapshot, sets.Opencode, ct).ConfigureAwait(false);

        await RemovePointerAsync(snapshot, claude, opencode, ct).ConfigureAwait(false);

        List<Finding> findings = [];
        List<AdvisorySignal> advisory = [];

        foreach (DriftEntry entry in LoadSetDrift.Compare(claude, opencode))
        {
            if (block)
            {
                // The repository blocks the drift: every file of it is a
                // finding, and no signal is reported.
                findings.Add(DocsFinding.Create(RuleId, entry.Path, 1, 0, Message(entry)));
                continue;
            }

            advisory.Add(Signal(entry));
        }

        return new SessionSetResult(findings, advisory);
    }

    // The files of one side of the comparison: the files of the set by
    // their resolved path.
    //
    // The set may hold a file under a linked name (#781): the drift
    // compares the real file, and the name is resolved here. A path that
    // resolves to no file keeps its name as a guard.
    private static async Task<Dictionary<string, int>> SideAsync(
        RepositorySnapshot snapshot,
        StartSet set,
        CancellationToken ct)
    {
        Dictionary<string, int> files = [with(StringComparer.Ordinal)];

        foreach ((string path, int bytes) in set.Files)
        {
            ResolvedFile resolved = await SymlinkResolver
                .ResolveAsync(snapshot, path, linkTexts: null, ct)
                .ConfigureAwait(false);

            string key = resolved.Path ?? path;

            // Two names of one real file are one file of the comparison:
            // the first name of the file keeps it.
            _ = files.TryAdd(key, bytes);
        }

        return files;
    }

    // The root `CLAUDE.md` in the pointer form is no file of the Claude
    // side: it holds no instructions of its own, and opencode reads the
    // `AGENTS.md` it points at (ruling of the review 2026-10-26).
    //
    // The pointer stays in the Claude side when opencode reads it as its
    // own entry file: the root holds no `AGENTS.md` that names a file,
    // and opencode falls back to the `CLAUDE.md` (R-040, R-083). The
    // file is then in both sets, and it is no file of the drift.
    private static async Task RemovePointerAsync(
        RepositorySnapshot snapshot,
        Dictionary<string, int> claude,
        Dictionary<string, int> opencode,
        CancellationToken ct)
    {
        if (!claude.ContainsKey(RootClaudeFile))
        {
            // The set of Claude Code holds no root `CLAUDE.md`.
            return;
        }

        if (opencode.ContainsKey(RootClaudeFile))
        {
            // The set of opencode holds the root `CLAUDE.md`: the file is
            // in both sets, and it is no file of the drift.
            return;
        }

        (_, string? text) = await ResolvedFiles
            .ReadTextAsync(snapshot, RootClaudeFile, ct)
            .ConfigureAwait(false);

        if (text is null || PointerForm.Classify(text, "@" + EntryFiles.AgentsMd) is not PointerText.Pointer)
        {
            // A `CLAUDE.md` with instructions of its own is a file of the
            // start set, and a file that is no text is no pointer.
            return;
        }

        _ = claude.Remove(RootClaudeFile);
    }

    // The message of a file of the drift: the path of it, the number of
    // its bytes and the set it is in.
    private static string Message(DriftEntry entry)
    {
        bool inClaude = entry.Side is DriftSide.ClaudeOnly;
        string harness = inClaude ? "Claude Code" : "opencode";
        string other = inClaude ? "opencode" : "Claude Code";

        return Sy11a.Gate.ShownText.Of(entry.Path)
            + " ("
            + entry.Bytes.ToString(CultureInfo.InvariantCulture)
            + " bytes) is in the "
            + harness
            + " start set and not in the "
            + other
            + " start set";
    }

    // The advisory signal of a file of the drift: the signal is about the
    // file and not about a line of it, so the line is 0 and the detail is
    // none.
    private static AdvisorySignal Signal(DriftEntry entry)
    {
        return new AdvisorySignal(
            Kind: SignalKind,
            Path: entry.Path,
            Line: 0,
            Message: Message(entry),
            Detail: null);
    }
}
