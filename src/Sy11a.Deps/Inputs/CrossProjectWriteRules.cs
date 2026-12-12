namespace Sy11a.Deps.Inputs;

// The ALLOWLIST contract of the crossing task (issue #993, maintainer
// ruling 2026-10-30): a CROSSING TASK is any element inside a `Target`
// — any name, any case, any namespace prefix — that carries a
// `Projects` attribute, and it is clean only if ALL hold, else the one
// SYV-TFM refusal of the family (`CrossProjectWrites.ProblemOf`):
//   R-a `Projects` may be a `;` list whose EVERY entry resolves to a
//      tracked project, any entry failing refusing the write: an
//      entry is a literal path, or one `$(Name)` whose LAST
//      definition in MSBuild's evaluation order across the FLATTENED
//      EVALUATED FILE SET — every file the walk reads for the
//      project: the evaluated files, each flattened through the
//      imports the gate follows, the chain idiom and the literal
//      shapes spliced in place — the provable conditions spliced
//      plain, the rest of the evaluated walk's wider admission
//      spliced with their top-level definitions CONDITIONED (review
//      1059, G3) — an import neither recognizer answers refusing the
//      lookup whole (review 1059, D2), the props chain
//      and its splices, the project and its splices — plus every
//      `Directory.Build.rsp` `-p:`/`/p:`/`-property:` switch value —
//      is ONE unconditioned TOP-LEVEL literal, whose own value
//      splits on `;` the same way and contributes literal entries of
//      its own (one expansion: a value that is no literal text, a
//      nested reference included, refuses — the
//      `$(MSBuildThisFileDirectory)` token a piece is exactly or
//      begins with is no nested reference: it anchors that piece to
//      the DEFINING file, the file the definition was read from, and
//      resolves there). The order the last definition is read by is
//      MSBuild's own (ruling 3, review 1059 D1): the
//      `Directory.Build.props` chain and its imports FIRST, each
//      import spliced in its own position, the evaluated props-side
//      files — the project's own `obj` extension props first
//      (Microsoft.Common.props:74), `Directory.Packages.props` after
//      them (NuGet.props imports it at :127), the imports
//      `Microsoft.Common.props` makes after the chain and before the
//      body — beside them, the project body (in document order, its
//      imports in place) between them and the `.targets` side, the
//      `.targets` side LAST — the project's own `obj` extension
//      targets first (Microsoft.Common.targets:42), the nearest
//      `Directory.Build.targets` after them, for MSBuild imports it
//      LAST (:60) and it and what it imports win the evaluation; no
//      "chain before project" modeled for them. A
//      CONDITIONED definition after the last unconditioned one
//      refuses (its value is unknown to a static reader); an earlier
//      conditioned definition a later plain one overrides is dead
//      and does not count. A name defined NOWHERE in that set
//      REFUSES: the old "inert because this document does not define
//      it" path is gone, and with it the reserved-name and
//      environment-name lists — the fail-closed default answers
//      every name the set does not answer. A name any file of the
//      set defines under a `Target` — an in-target `PropertyGroup`
//      or a task `Output PropertyName=` — refuses whatever its order
//      (it changes the value at execution time, after the
//      evaluation), a name any file of the set whose side the
//      ranking does not place — today the project's `.user` file —
//      defines refuses with it (ranking it first or last could both
//      hide a later real definition behind an earlier one), and no
//      `@(` or `%(` sits anywhere in `Projects`.
//   R-b no `TargetAndPropertyListSeparators` attribute on the task,
//      no parameter claimed under two spellings (review r40, M4), no
//      `%XX` escape anywhere in the raw text of `Projects`,
//      `Properties`, `RemoveProperties`, `AdditionalProperties`, and
//      no expansion token — `$(`, `@(`, `%(` — anywhere in the raw
//      text of the FOUR SETTING LISTS (review 1059, A: MSBuild
//      expands a value before it splits the list on `;`, so
//      `Configuration=$(X)` with `X=Release;TargetFramework=net45`
//      writes a framework pair the raw text does not spell); an R-d
//      metadata value is scanned the same way.
//   R-c every name the four lists carry is allowlisted by its own
//      parameter kind (case-insensitive, trimmed): the pair lists
//      `Properties` / `AdditionalProperties` keep the STRICT
//      `{Configuration, Platform}` list, while the name lists
//      `RemoveProperties` / `GlobalPropertiesToRemove` admit the same
//      two BESIDE the two framework spellings — the SINGULAR
//      spelling's removal there is a CLEAN REMOVAL, the inner build's
//      global `TargetFramework` stripped and the child left the build
//      the static reader reads (ruling 1059 F, G1), while the
//      plural's removal is an allowed name that satisfies no arm of
//      its own — and MSBuild's solution-build globals
//      `{BuildingSolutionFile, CurrentSolutionConfigurationContents,
//      SolutionDir, SolutionPath, SolutionName, SolutionFileName,
//      SolutionExt}`, whose removal moves the child build closer to
//      the static reader. A framework spelling in a PAIR list is
//      still the EQUAL-MONIKER exemption's first: the value of the
//      last framework pair of `Properties` must equal the target
//      project's own declared moniker, the one carve-out of today's
//      machinery that survives. Any OTHER name refuses, and ALL names
//      must hold: a framework pair beside a non-allowlisted name
//      refuses.
// A write that names NO framework and no name outside the allowlist
// is clean only when it REMOVES the singular `TargetFramework` — the
// clean removal of R-c, the inner build's own global — or when the
// carrying project declares through the singular alone; otherwise it
// refuses (ruling 1059 F, G2): a project that declares through
// `TargetFrameworks` is a cross-targeting build at ANY count, one
// included — `Sdk.targets` sets `IsCrossTargetingBuild` on a
// non-empty plural with an empty singular, and the cross-targeting
// dispatch runs every entry with the global `TargetFramework` — so
// its inner builds each carry a global `TargetFramework` the write
// would pass through untouched, and the child is built and restored
// under it. A shared file's write is
// asked once per project the file serves, each project's walk naming
// itself the carrying one, so a plural carrier refuses the write in
// every file it shares. Past that arm the write
// is judged by R-a alone: its `Projects` list must still name tracked
// projects, but nothing of the child's evaluation is written, so
// there is no moniker to equal. A literal entry of the list names the target
// against the project the build is on — MSBuild resolving an item spec
// against the current project — while an entry the
// `$(MSBuildThisFileDirectory)` token anchors keeps the directory of
// the file the entry's text is written in: the writing file for a raw
// entry, the DEFINING file for a piece a `$(Name)` expansion
// contributed, the token binding where its value was defined — and a
// `$(Name)` entry's winning definition the same. A target whose own files the
// gate cannot read, or whose own crossing tasks the contract does not
// clear, answers no declaration and every framework write naming it
// refuses with it (fail closed).
// The residual boundary, named: the response files of ANCESTOR
// directories are all read while MSBuild imports only the NEAREST
// `Directory.Build.rsp` — over-refusing, never under, for a switch
// name refuses the set wherever it sits; the `.targets` side has no
// such over-read (review r45, m1): the walk reads the NEAREST
// ancestor's `Directory.Build.targets` alone, the only one MSBuild
// imports, and a farther ancestor's definitions are in the evaluation
// only through the nearest's own chain-up import; the imports of the
// set the gate follows are followed SIDE BY SIDE, and the sides
// differ (review 1059 delta, H1): on the evaluated files and the
// props chain the chain idiom and the literal shapes join the name
// lookup's set IN PLACE — the provable conditions spliced plain, and
// a CONDITIONED literal the flatten cannot prove spliced too (review
// 1059, G3), its top-level definitions riding in CONDITIONED so the
// ruling-3 rule decides each of them — dead before the last plain
// definition of its name, a refusal after it — and its in-Target
// definitions and task `Output`s joining the under-`Target` set,
// which refuses — while on the project body the chain idiom is
// followed by NOBODY (`PropsChain.FlattenedOfAsync` follows literals
// alone) and REFUSES THE LOOKUP WHOLE: the recognizer-answered idiom
// is that side's unread survivor (`UnreadSurvivorOf`), for the
// project's props chain is the chain walk's own read; an import
// NEITHER recognizer answers surviving any side refuses the lookup
// whole too, for a name behind an unread import fails closed rather
// than reading as one defined nowhere (review 1059, D2); the
// condition the recognizers judge of an import is the import's own
// fold (`MsBuildImport`): the element's `Condition` and each enclosing
// `ImportGroup`'s `Condition` joined — one part standing alone, two or
// more parenthesized each with `and` — with each part judged alone and
// the recognizers judging the folded text by its shape: the provable
// admission takes a lone `Exists` text only, so the condition under a
// conditioned `ImportGroup` is a conjunction — never provable — ONLY
// when both the import's own `Condition` and its `ImportGroup`'s are
// set; with just one of them, that one text is judged alone (a lone
// group text of exactly `Exists('<project>')` IS provable). A `Choose`
// ancestry is no import place at all but the invalid place the walks
// refuse; and the
// provable-condition admission is the ONE same-file `Exists` test
// (review r50 delta, M1: r50's M1 refuted — a relative `Exists` in an
// import's own condition resolves against the IMPORTING FILE's own
// directory, the base the `Import Project` value resolves against
// too, so the two name one file wherever the importing file sits —
// only a PROPERTY's own condition resolves against the project's
// directory), so an import whose `Condition` is exactly `Exists('<the
// path the Project value names>')` is provable on every base, and
// every other conditioned literal rides the conditioned splice or
// stands refused; the lookup
// reads
// the set the gate flattens alone, so a name one of the SDK's own
// imported `.targets` also defines after the body keeps the model's
// value — harmless today, for no SDK property is a project path, and
// named here as the boundary it is; and everything beyond the
// tree the gate reads — the machine's environment, the global
// properties a command line passes — stays outside, answered by the
// fail-closed default above, as the gate never reads the machine.
// R-f's own boundary stands beside them (ruling 2): a `UsingTask`
// with a `TaskFactory` is refused when its body — the element's
// whole text, the `<Code>` included — names one of the escape tokens
// `BuildProjectFile`, `BuildProjectFilesInParallel`, `TargetFramework`
// or `TargetFrameworks`, the shapes a cross-project build spells, and
// when a `<Code>` under it carries a `Source` attribute — the body
// then lives in the external file the attribute names, where the scan
// sees nothing, so the element refuses on sight (review 1059, minor);
// every OTHER inline task, a custom task registered from an assembly,
// and an `Exec` whose raw `Command` neither names a build token nor
// carries an expansion token (`$(`, `@(`, `%(` — a carrying one
// refuses, for MSBuild expands it before the process runs and the
// executed command, the one that names the build, is not the text the
// gate reads), run code whose doing the gate's texts do not spell —
// a stated boundary of a static reader, which stops at the files it
// reads, the `Exec` token list a TRIPWIRE and not a guarantee: a
// command can name a build in a spelling the list misses — a doubled
// blank, a colon switch, `dotnet publish` — and the boundary stands.
// The two
// allowlists of R-c are per parameter kind, both named: the pair
// lists keep the strict `{Configuration, Platform}`, the name lists
// admit the two framework spellings beside the seven solution-build
// globals, the singular spelling's removal the one clean removal
// (G1).
// One instance rides each run's blob reads (`HeadBlobs`), caching the
// set and the declarations once per project and the chain flatten once
// per props file, created on the first write a walk meets.
internal sealed class CrossProjectWriteRules(HeadTree tree, HeadProjects.HeadBlobs blobs)
{
    // The pair-list allowlist (R-c): the only property names the
    // setting lists — `Properties`, `AdditionalProperties` — may
    // carry beside the two framework spellings. MSBuild property
    // names are case-insensitive, and so is the match, after the
    // trim.
    private static readonly string[] _allowlist = ["Configuration", "Platform"];

    // The name-list allowlist (R-c): the same two beside the two
    // framework spellings — their removal in the name lists
    // `RemoveProperties` / `GlobalPropertiesToRemove` is a CLEAN
    // REMOVAL (ruling 1059 F), the inner build's global
    // `TargetFramework` stripped and the child left the build the
    // static reader reads — and MSBuild's solution-build globals, the
    // names a solution build passes in that the name lists may strip,
    // each removal moving the child build closer to the static
    // reader. One allowlist per parameter kind; the match is the same
    // case-insensitive trim.
    private static readonly string[] _removalAllowlist =
    [
        "Configuration",
        "Platform",
        "TargetFramework",
        "TargetFrameworks",
        "BuildingSolutionFile",
        "CurrentSolutionConfigurationContents",
        "SolutionDir",
        "SolutionPath",
        "SolutionName",
        "SolutionFileName",
        "SolutionExt",
    ];

    // Every tracked project of the head, the paths the gate reads
    // declarations for: a write that names anything else — a blob that
    // is no project, a path the tree does not carry — has no
    // declaration to equal, and refuses.
    private readonly HashSet<string> _projects = new(tree.Projects(), StringComparer.Ordinal);

    // The declared monikers of one target project, cached for the
    // whole run: the list when the declaration was read whole, null
    // when it was refused — the unknown the equality fails closed on.
    private readonly Dictionary<string, IReadOnlyList<string>?> _declared = [with(StringComparer.Ordinal)];

    // The declarations currently being read (the cycle belt): a target
    // whose declaration walk re-enters itself — A writing B, B writing
    // A — answers null to the inner ask, fail closed, for no honest
    // tree's declaration depends on itself.
    private readonly HashSet<string> _declaring = [with(StringComparer.Ordinal)];

    // The flattened evaluated file set of one project (R-a), cached
    // for the whole run: every document the set spans and every name
    // its response files' property switches set, or the refusal that
    // left it unread — the unknown a `$(Name)` entry fails closed on.
    private readonly Dictionary<string, ProjectSet> _sets = [with(StringComparer.Ordinal)];

    // The flattened props chain of one props file, cached for the
    // whole run: one flatten serves every project the file stands
    // above (review r42, N2), read once however many projects' sets
    // need it.
    private readonly Dictionary<string, MsBuildDocument?> _chains = [with(StringComparer.Ordinal)];

    // The flattened evaluated XML files of the sets, cached for the
    // whole run by path: a file several projects' sets span is read
    // and flattened once, its refusal cached the same way. The
    // flatten is the file's own — its imports resolve against the
    // file's own directory — so one cached flatten serves every
    // project.
    private readonly Dictionary<string, MsBuildDocument?> _documents = [with(StringComparer.Ordinal)];

    // The names the response files' property switches set, cached for
    // the whole run by path: null when a switch will not parse — the
    // unknown the set fails closed on.
    private readonly Dictionary<string, string[]?> _switches = [with(StringComparer.Ordinal)];

    // Whether one carrying project declares through the singular
    // `TargetFramework`, cached for the whole run beside the
    // declarations: the answer is read from the project's own two
    // flattened documents through the resolver with every crossing
    // write exempted — the answer is the declaration text's own, not
    // its writes', and reading it never re-enters the project's own
    // declaration walk — and null when any refusal stands, the
    // unknown the arm fails closed on.
    private readonly Dictionary<string, bool?> _carriers = [with(StringComparer.Ordinal)];

    // Whether one write stays clean: every arm of the contract must
    // hold — R-b's shapes, R-c's names, R-a's entries — and where a
    // name of the pair lists is one of the two framework spellings,
    // the equal-moniker exemption besides: every entry of the
    // `Projects` list must name a tracked project that declares the
    // written moniker. A write without a `Projects` value, or with an
    // empty entry, names nothing to judge and refuses. The
    // framework-silent arm (ruling 1059 F) stands between the names
    // and the entries: a write that names no framework anywhere is
    // clean only when it removes the singular `TargetFramework` or
    // when the carrying project declares through the singular (G2).
    public async Task<bool> ExemptsAsync(string project, MsBuildCrossProjectWrite write, CancellationToken ct)
    {
        if (write.Projects is not { } projects || !ShapesClean(write) || !ListsClean(write, out bool namesFramework))
        {
            return false;
        }

        string? written = namesFramework ? write.Moniker?.Trim() : null;
        if (namesFramework && string.IsNullOrEmpty(written))
        {
            return false;
        }

        if (!namesFramework
            && !RemovesFramework(write)
            && !await DeclaresSingularAsync(project, ct).ConfigureAwait(false))
        {
            return false;
        }

        ProjectSet set = await SetOfAsync(project, ct).ConfigureAwait(false);
        return await EntriesCleanAsync(set, project, write, projects, written, ct).ConfigureAwait(false);
    }

    // Whether one of the two name lists removes the SINGULAR
    // `TargetFramework` (ruling 1059 F, the clean removal, review
    // 1059 G1): the inner build's global is the singular spelling, and
    // only its removal in `RemoveProperties` or
    // `GlobalPropertiesToRemove` strips it, moving the child build
    // closer to the static reader the way the solution globals'
    // removal does. `TargetFrameworks` stays on the name-list
    // allowlist (R-c) but satisfies no arm of its own: removing it
    // leaves the inner build's global in place.
    private static bool RemovesFramework(MsBuildCrossProjectWrite write)
        => NamesSingularFramework(write.RemoveProperties) || NamesSingularFramework(write.GlobalPropertiesToRemove);

    // Whether a name list's segments name the singular spelling, read
    // the way the build reads the list: `;`-separated names, trimmed,
    // matched ignoring case.
    private static bool NamesSingularFramework(string? list)
    {
        if (list is null)
        {
            return false;
        }

        foreach (string segment in list.Split(';'))
        {
            if (string.Equals(segment.Trim(), "TargetFramework", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // Whether the carrying project declares through the singular
    // `TargetFramework` (ruling 1059 F, review 1059 G2): the inner
    // builds of a project that declares through `TargetFrameworks` —
    // at any count, one included — each run with a global
    // `TargetFramework` a framework-silent write passes through
    // untouched, so only a singular carrier is clean for one. A
    // shared file's write is asked once per project the file serves —
    // each project's walk names itself the carrying one — so a plural
    // carrier refuses the write in every file it shares.
    private async Task<bool> DeclaresSingularAsync(string project, CancellationToken ct)
    {
        if (_carriers.TryGetValue(project, out bool? cached))
        {
            return cached is true;
        }

        bool? singular = await SingularCarrierAsync(project, ct).ConfigureAwait(false);
        _carriers[project] = singular;
        return singular is true;
    }

    private async Task<bool?> SingularCarrierAsync(string project, CancellationToken ct)
    {
        HeadProjects.BlobText text = await blobs.ReadAsync(project, ct).ConfigureAwait(false);
        if (text.Text is not { } body)
        {
            return null;
        }

        try
        {
            (MsBuildDocument? props, MsBuildDocument? document, bool refused) = await DocumentsOfAsync(project, body, new PropsChain.Walk(), ct).ConfigureAwait(false);
            if (refused || document is null)
            {
                return null;
            }

            // A refused resolution is no answer either: a project that
            // declares nothing, or whose declaration the two-file read
            // refuses for any other reason, is no singular carrier —
            // the arm fails closed on the unknown. The element's own
            // `Name` tells the two spellings apart, so with a clean
            // resolution the plural's absence on BOTH sides is the
            // singular carrier's answer. That check is narrower than
            // MSBuild's own singular/plural decision: a project whose
            // props declare the plural and whose body declares the
            // singular evaluates as a singular carrier, and this arm
            // refuses it — a fail-closed over-refusal the arm accepts,
            // not a resolver refusal.
            ProjectFrameworksResult frameworks = ProjectFrameworks.Resolve(project, document, props, static _ => true);
            return !frameworks.IsRefused
                && !DeclaresThroughPlural(props)
                && !DeclaresThroughPlural(document);
        }
        catch (TfmUnreadableException)
        {
            return null;
        }
    }

    // Whether the evaluated declarations of one side carry the plural
    // name.
    private static bool DeclaresThroughPlural(MsBuildDocument? file)
    {
        return file?.TargetFrameworks.Any(static framework
            => string.Equals(framework.Name, "TargetFrameworks", StringComparison.OrdinalIgnoreCase)) is true;
    }

    // R-a's entries, every one asked: each must be the literal rest of
    // a tracked project or the exact single reference `$(Name)` the
    // set resolves — an empty entry, an `@(` or `%(` anywhere, an
    // unresolvable shape refuses — and where the write names a
    // framework, each target must declare the written moniker. A
    // `$(Name)` whose definition's value is literal splits on `;` the
    // same way the raw list does, and every entry the expansion
    // contributes takes the same literal check below — with the
    // definition's own file as the anchored base, the token binding
    // where the value was defined; a raw entry's text is written in
    // the write's own file, so that file is its anchored base.
    private async Task<bool> EntriesCleanAsync(ProjectSet set, string project, MsBuildCrossProjectWrite write, string projects, string? written, CancellationToken ct)
    {
        bool named = false;
        foreach (string raw in projects.Split(';'))
        {
            if (ReferencedName(raw.Trim()) is { } name)
            {
                // The one expansion R-a admits: the definition's own
                // value splits on `;` and its entries take the same
                // literal check below, but an entry of the expansion
                // never re-enters the name lookup — a value that is
                // no literal text, a nested reference included,
                // refuses there. The pieces ride with the definition's
                // file: the anchored token of a piece means the
                // DEFINING file's own directory, not the writing
                // file's.
                if (ExpansionOf(set, name) is not { } definition)
                {
                    return false;
                }

                foreach (string piece in definition.Value.Split(';'))
                {
                    if (!await EntryCleanAsync(project, definition.Path, piece, written, ct).ConfigureAwait(false))
                    {
                        return false;
                    }
                }

                named = true;
                continue;
            }

            if (!await EntryCleanAsync(project, write.Path, raw, written, ct).ConfigureAwait(false))
            {
                return false;
            }

            named = true;
        }

        return named;
    }

    // One entry of the list, the raw text's or one a `$(Name)`
    // expansion contributed, checked whole: trimmed, non-empty, free
    // of the two tokens, free of the `%XX` escapes — the raw text's
    // escape check (R-b) never sees a PIECE an admitted `$(Name)`
    // expansion contributed, and MSBuild unescapes an item spec, so
    // the piece passes the same scan the raw text passes (review
    // 1059, B) — resolved to a tracked project — and where the write
    // names a framework, that project must declare the written
    // moniker. `defining` is the file the entry's text is written in —
    // the write's own file for a raw entry, the definition's file for
    // an expansion's piece — and an entry the
    // `$(MSBuildThisFileDirectory)` token anchors resolves against it,
    // the token's own semantics; a `$(` anywhere else in the value is
    // a nested reference and refuses through `TargetRest`. The
    // expansion's entries arrive here and nowhere else, so a nested
    // reference never re-enters the name lookup: the value must be
    // literal (R-a).
    private async Task<bool> EntryCleanAsync(string project, string defining, string entry, string? written, CancellationToken ct)
    {
        string clean = entry.Trim();
        if (clean.Length is 0)
        {
            // MSBuild drops the empty entries of the list —
            // `Projects="a.csproj;"` builds one project — while
            // the gate refuses on them; the over-refusal is safe,
            // for an entry the gate cannot name is an entry whose
            // target it cannot ask the equality for (review r40,
            // nit).
            return false;
        }

        if (clean.Contains("@(", StringComparison.Ordinal)
            || clean.Contains("%(", StringComparison.Ordinal)
            || CarriesEscape(clean))
        {
            return false;
        }

        if (TargetOf(project, defining, clean) is not { } target)
        {
            return false;
        }

        return written is null || await DeclaresAsync(target, written, ct).ConfigureAwait(false);
    }

    // Whether one target declares the written moniker: a target whose
    // own files the gate cannot read — or whose own crossing tasks the
    // contract does not clear — answers no declaration and fails
    // closed.
    private async Task<bool> DeclaresAsync(string target, string written, CancellationToken ct)
    {
        IReadOnlyList<string>? declared = await DeclaredAsync(target, ct).ConfigureAwait(false);
        return declared?.Contains(written, StringComparer.Ordinal) is true;
    }

    // R-b, beside the one r40 fix that folds into it: no
    // `TargetAndPropertyListSeparators` attribute — the task would
    // parse the lists on separators the gate does not read — no
    // parameter claimed under two spellings, whose binding MSBuild
    // does not establish (review r40, M4) — and no `%XX` escape
    // anywhere in the raw text of `Projects`, `Properties`,
    // `RemoveProperties`, `AdditionalProperties`, which MSBuild
    // unescapes before the task parses the list (review r40, M2's
    // family): each may name what the raw text does not.
    private static bool ShapesClean(MsBuildCrossProjectWrite write)
    {
        return !write.Separators
            && !write.DuplicateParameters
            && !CarriesEscape(write.Projects)
            && !CarriesEscape(write.Properties)
            && !CarriesEscape(write.RemoveProperties)
            && !CarriesEscape(write.AdditionalProperties);
    }

    // Whether one `%` starts two hexadecimal digits — the escape shape
    // MSBuild's `%XX` unescaping reads, wherever it sits in the text.
    internal static bool CarriesEscape(string? text)
    {
        if (text is null)
        {
            return false;
        }

        for (int at = 0; at + 2 < text.Length; at++)
        {
            if (text[at] is '%'
                && Uri.IsHexDigit(text[at + 1])
                && Uri.IsHexDigit(text[at + 2]))
            {
                return true;
            }
        }

        return false;
    }

    // R-c: every name the four lists carry must be on its parameter
    // kind's allowlist — the pair lists the strict
    // `{Configuration, Platform}`, the name lists the same beside the
    // two framework spellings as a clean removal and the
    // solution-build globals — or be one of the two framework
    // spellings in a PAIR list, which the caller hands to the
    // equal-moniker arm — and any other name refuses, an unreadable
    // shape included, for a token the gate cannot read is not on the
    // allowlist either. Before the names, each list's RAW TEXT must
    // carry no expansion token — `$(`, `@(`, `%(` (review 1059, A):
    // MSBuild expands the values before it splits the list on `;`, so
    // a value that carries `;` adds pairs the raw text does not spell,
    // and the name-before-`=` check below would never see them. The
    // pair lists are read the way the
    // build reads `Properties` — the name before the first `=`, or the
    // whole segment when there is none, the shape the build errors on,
    // so it fails closed into the name it carries — and the name lists
    // the same way without the pair; the empty segments name nothing
    // and are skipped.
    private static bool ListsClean(MsBuildCrossProjectWrite write, out bool namesFramework)
    {
        namesFramework = false;
        foreach ((string? list, bool pairs) in new (string?, bool)[]
        {
            (write.Properties, true),
            (write.AdditionalProperties, true),
            (write.RemoveProperties, false),
            (write.GlobalPropertiesToRemove, false),
        })
        {
            if (list is null)
            {
                continue;
            }

            if (CarriesExpansion(list))
            {
                return false;
            }

            foreach (string segment in list.Split(';'))
            {
                int equals = pairs ? segment.IndexOf('=', StringComparison.Ordinal) : -1;
                string name = (equals >= 0 ? segment[..equals] : segment).Trim();
                if (name.Length is 0)
                {
                    continue;
                }

                if (pairs && IsFrameworkName(name))
                {
                    namesFramework = true;
                }
                else if (!IsAllowlisted(name, pairs ? _allowlist : _removalAllowlist))
                {
                    return false;
                }
            }
        }

        return true;
    }

    // Whether one setting list's raw text carries an expansion token —
    // `$(`, `@(` or `%(` — anywhere (review 1059, A): MSBuild expands
    // the tokens before the task parses the list, so the executed
    // list is not the text the gate reads.
    private static bool CarriesExpansion(string list)
    {
        return list.Contains("$(", StringComparison.Ordinal)
            || list.Contains("@(", StringComparison.Ordinal)
            || list.Contains("%(", StringComparison.Ordinal);
    }

    private static bool IsFrameworkName(string name)
    {
        return string.Equals(name, "TargetFramework", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "TargetFrameworks", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAllowlisted(string name, string[] allowlist)
    {
        foreach (string allowed in allowlist)
        {
            if (string.Equals(allowed, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // The target one literal entry of the `Projects` list names, or
    // null when the entry refuses (R-a): every spelling must be the
    // literal rest of a tracked project itself, named against the
    // project the build is on (or the file the entry's text is written
    // in — the writing file for a raw entry, the DEFINING file for a
    // piece a `$(Name)` expansion contributed — for an entry the
    // `$(MSBuildThisFileDirectory)` token anchors). The references are
    // expanded once in `EntriesCleanAsync` and arrive here as
    // literals, so a `$(` still in an entry — any reference other than
    // the anchored token that starts the value — refuses through
    // `TargetRest`.
    private string? TargetOf(string project, string defining, string entry)
    {
        // The literal entry's own base: MSBuild resolves an item spec
        // against the project the build is on, so a bare relative entry
        // names a target there and not one the file the task call sits
        // in would name; an entry the `$(MSBuildThisFileDirectory)`
        // token anchors keeps the directory of the file the entry's
        // text was written in — the definition's own file for an
        // expansion's piece, the token binding where its value was
        // defined — the token's own literal semantics.
        string basePath = LiteralImport.AnchorsToDefiningFile(entry) ? defining : project;
        return LiteralImport.TargetRest(entry) is { } rest ? TargetOf(basePath, rest) : null;
    }

    // The name of the exact single reference `$(Name)`, or null when
    // the entry is any other shape: `$(` ... `)` around one plain name
    // — the characters a property name is built of, nothing richer, no
    // function and no nesting — the only reference whose value the set
    // may define literally.
    private static string? ReferencedName(string entry)
    {
        if (entry.Length <= 3
            || !entry.StartsWith("$(", StringComparison.Ordinal)
            || entry[^1] is not ')')
        {
            return null;
        }

        string name = entry[2..^1];
        foreach (char character in name)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('_' or '.' or '-'))
            {
                return null;
            }
        }

        return name;
    }

    // The definition a `$(Name)` reference expands to (R-a, ruling 3):
    // the name's LAST definition in MSBuild's evaluation order across
    // the whole set must be one unconditioned top-level literal — a
    // name no response-file switch sets, a name no file of the set
    // defines under a `Target` (an in-target group or a task
    // `Output PropertyName=`: it changes the value at execution time,
    // after the evaluation, whatever its order), a name no file of an
    // unranked side defines, and a last definition that carries no
    // `Condition`. The last one is ranked by the three tiers — the
    // props side first, the project body between it and the `.targets`
    // side, the `.targets` side last — the documents of one side held
    // in their real order within the side, the definitions of one
    // document in their own order. A conditioned definition before
    // the winner is dead — a later plain one overrides it — and a
    // conditioned one after the last unconditioned definition IS the
    // winner, refused: its value is unknown to a static reader. Null
    // when the lookup refuses: a name defined nowhere in the set
    // included — the fail-closed default of the ruling, which
    // replaced the inert bucket and the reserved-name lists alike.
    // The value is not read as references here: the expansion is the
    // one R-a admits — the caller splits the value on `;` the same
    // way the raw list splits, the definition's file riding beside it
    // as the anchored base of its pieces — and a piece that is no
    // literal text refuses in the entry check.
    private static MsBuildProperty? ExpansionOf(ProjectSet set, string name)
    {
        if (set.Refused || set.SwitchNames.Contains(name))
        {
            return null;
        }

        MsBuildProperty? winner = null;
        int winnerSide = -1;
        bool underTarget = false;
        for (int at = 0; at < set.Documents.Count; at++)
        {
            SetDocument entry = set.Documents[at];
            foreach (MsBuildProperty property in entry.Document.Properties)
            {
                // MSBuild property names are case-insensitive.
                if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (entry.Side is SetSide.Unranked)
                {
                    // A file whose evaluation side the ranking does
                    // not place: a definition of the name in it
                    // refuses, wherever the rest of the set defines
                    // one — the side it really evaluates on decides
                    // the value, and the model does not know it.
                    return null;
                }

                if ((int)entry.Side < winnerSide)
                {
                    // An earlier tier's definition beside a later
                    // tier's winner: dead whatever its condition, for
                    // the later evaluation overwrites it — the
                    // last-definition rule.
                    continue;
                }

                winner = property;
                winnerSide = (int)entry.Side;
            }

            foreach (MsBuildProperty property in entry.Document.TargetProperties)
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    underTarget = true;
                }
            }
        }

        if (underTarget || winner is not { } winning || winning.Conditioned)
        {
            return null;
        }

        return winning;
    }

    // Whether one named rest resolves to a tracked project of the
    // head: the walk's resolver answers, `HeadTree.ResolvedBlobOf`.
    private string? TargetOf(string basePath, string rest)
        => tree.ResolvedBlobOf(rest, basePath) is { } target && _projects.Contains(target) ? target : null;

    // The flattened evaluated file set of one project (R-a), read once
    // per run: the props chain flattened, the project's own file
    // flattened, every evaluated XML file flattened through the
    // imports the gate follows — the same blob texts the walks already
    // read, cached beside them — and every response file's
    // property-switch names. A read that refuses anywhere
    // leaves the set refused: the name lookup then has nothing to
    // answer and every `$(Name)` entry fails closed into the refusal.
    private async Task<ProjectSet> SetOfAsync(string project, CancellationToken ct)
    {
        if (_sets.TryGetValue(project, out ProjectSet cached))
        {
            return cached;
        }

        ProjectSet set = await ReadSetAsync(project, ct).ConfigureAwait(false);
        _sets[project] = set;
        return set;
    }

    private async Task<ProjectSet> ReadSetAsync(string project, CancellationToken ct)
    {
        List<SetDocument> documents = [];
        HashSet<string> switchNames = [with(StringComparer.OrdinalIgnoreCase)];
        bool refused = false;
        PropsChain.Walk walk = new();
        if (tree.NearestProps(project) is { } propsPath)
        {
            if (await ChainOfAsync(propsPath, ct).ConfigureAwait(false) is { } chain)
            {
                refused |= UnreadSurvivorOf(chain, chainsFollowed: true) is not null;
                documents.Add(new SetDocument(chain, SetSide.Props));
            }
            else
            {
                refused = true;
            }
        }

        (MsBuildDocument? flattened, bool projectRefused) = await ProjectFlattenedAsync(project, walk, ct).ConfigureAwait(false);
        if (flattened is { } document)
        {
            // The project's own flatten does not follow chains
            // (`PropsChain.FlattenedOfAsync`), so its chain idiom import is
            // no exemption but the unread import itself (review 1059
            // delta, H1).
            refused |= UnreadSurvivorOf(document, chainsFollowed: false) is not null;
            documents.Add(new SetDocument(document, SetSide.Project));
        }

        refused |= projectRefused;
        refused |= !await AddEvaluatedFilesAsync(documents, switchNames, project, ct).ConfigureAwait(false);
        return new ProjectSet(documents, switchNames, refused);
    }

    // The one import of a flattened set document that the flatten left
    // standing and that the lookup cannot see behind: an unrecognized
    // shape, an import whose condition neither recognizer admits —
    // and, where the flatten did not follow chains, the chain idiom
    // too (review 1059 delta, H1). The exemption of the chain idiom
    // assumes the side that follows chains consumed it: the props
    // chain and the evaluated files are read through
    // `PropsChain.FlattenedAsync`, which follows their chain imports, but
    // the project's own file is flattened by `PropsChain.FlattenedOfAsync`
    // with its chain import left standing — on that side the chain
    // import is exactly the surviving-unread import, the name behind
    // it one the build reads and the lookup does not. A surviving
    // import is an unread import: the set refuses the lookup whole
    // rather than answer a name from an evaluation it reads only in
    // part (review 1059, D2 and G3), on every side the set spans.
    private static MsBuildImport? UnreadSurvivorOf(MsBuildDocument document, bool chainsFollowed)
    {
        return document.Imports.FirstOrDefault(import
            => LiteralImport.RestOf(import) is null
                && (!chainsFollowed || ChainImport.NameOf(import) is null));
    }

    // The project's own file, flattened for the set with the lookup
    // splice (review 1059, G3 — the conditioned literals the flatten
    // cannot prove join with their top-level definitions conditioned):
    // null and refused when the blob read or the flatten would not
    // complete.
    private async Task<(MsBuildDocument? Document, bool Refused)> ProjectFlattenedAsync(string project, PropsChain.Walk walk, CancellationToken ct)
    {
        HeadProjects.BlobText text = await blobs.ReadAsync(project, ct).ConfigureAwait(false);
        if (text.Text is not { } body)
        {
            return (null, true);
        }

        try
        {
            PropsChainResult flattened = await PropsChain.FlattenedOfAsync(tree, blobs, project, body, walk, new PropsChain.ImportPath(), chainsFollowed: false, lookup: true, ct).ConfigureAwait(false);
            return flattened.Problem is null && flattened.Document is { } document
                ? (document, false)
                : (null, true);
        }
        catch (TfmUnreadableException)
        {
            return (null, true);
        }
    }

    // The evaluated files of the project into the set, each beside the
    // evaluation side its file name places it on (`SideOf` below):
    // every XML one flattened through the imports the gate follows
    // (`DocumentOfAsync` below), every response file's switch names
    // taken. False when a read refused anywhere — the unknown the set
    // fails closed on.
    private async Task<bool> AddEvaluatedFilesAsync(List<SetDocument> documents, HashSet<string> switchNames, string project, CancellationToken ct)
    {
        bool refused = false;
        foreach (string file in tree.EvaluatedFiles(project))
        {
            if (HeadProjects.IsResponseFile(file))
            {
                if (await SwitchNamesOfAsync(file, ct).ConfigureAwait(false) is { } names)
                {
                    switchNames.UnionWith(names);
                }
                else
                {
                    refused = true;
                }
            }
            else if (await DocumentOfAsync(file, ct).ConfigureAwait(false) is { } document)
            {
                documents.Add(new SetDocument(document, SideOf(project, file)));
                // The flatten spliced the imports the gate follows —
                // the provable literals plain, and in the lookup a
                // conditioned literal the flatten cannot prove with
                // its top-level definitions conditioned and its
                // in-Target text in the under-`Target` set (review
                // 1059, G3); an import that survived it and that
                // NEITHER recognizer answers — an unrecognized shape —
                // is an import the lookup cannot see behind, and the
                // set refuses the lookup whole rather than answer a
                // name from an evaluation it reads only in part
                // (review 1059, D2).
                refused |= UnreadSurvivorOf(document, chainsFollowed: true) is not null;
            }
            else
            {
                refused = true;
            }
        }

        return !refused;
    }

    // The evaluation side one evaluated file stands on (ruling 3,
    // review 1059 D1): the `Directory.Packages.props` and the
    // project's own `obj` extension props — the imports
    // `Microsoft.Common.props` makes after the `Directory.Build.props`
    // chain and before the body, the obj props at :74 and the packages
    // file after them (NuGet.props:127) — rank `Props`, and the
    // project's own `obj` extension targets and the nearest ancestor's
    // `Directory.Build.targets` — which MSBuild evaluates after the
    // body, the obj targets at Microsoft.Common.targets:42 and the
    // nearest targets LAST at :60 — rank `Targets`. The extension
    // files are
    // recognized by the shapes the walk itself reads them by
    // (`HeadTree.ExtensionFiles`): directly under the project's own
    // `obj/` directory, the project's own file name, a dot, and one of
    // the two suffixes. Any other evaluated file — today the project's
    // `.user` file, whose import the model above does not place — is
    // `Unranked`: the name lookup refuses on it (the `SetSide`
    // comment).
    private static SetSide SideOf(string project, string file)
    {
        string name = HeadTree.FileName(file);
        if (name.Equals("Directory.Build.targets", StringComparison.OrdinalIgnoreCase))
        {
            return SetSide.Targets;
        }

        if (name.Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase))
        {
            return SetSide.Props;
        }

        string projectDirectory = HeadTree.DirectoryOf(project);
        string objDirectory = projectDirectory.Length is 0 ? "obj" : projectDirectory + "/obj";
        if (HeadTree.DirectoryOf(file) == objDirectory
            && name.StartsWith(HeadTree.FileName(project) + ".", StringComparison.OrdinalIgnoreCase))
        {
            if (name.EndsWith(".props", StringComparison.OrdinalIgnoreCase))
            {
                return SetSide.Props;
            }

            if (name.EndsWith(".targets", StringComparison.OrdinalIgnoreCase))
            {
                return SetSide.Targets;
            }
        }

        return SetSide.Unranked;
    }

    // The flattened props chain of one props file, read once per run
    // with the lookup splice (review 1059, G3 — the conditioned
    // literals the flatten cannot prove join with their top-level
    // definitions conditioned): null when the read was refused, the
    // unknown the set fails closed on.
    private async Task<MsBuildDocument?> ChainOfAsync(string propsPath, CancellationToken ct)
    {
        if (_chains.TryGetValue(propsPath, out MsBuildDocument? cached))
        {
            return cached;
        }

        MsBuildDocument? chain = null;
        try
        {
            // One flatten for every project the file stands above
            // (review r42, N2): the flatten serves no one project, so
            // no project's directory is in hand — and none is needed,
            // for a relative `Exists` of an import's condition resolves
            // against the importing file's own directory, the base the
            // `Import Project` value resolves against too (review r50
            // delta, M1: refuted — only a PROPERTY's own condition
            // resolves against the project's directory). The
            // same-file admission is therefore provable here on any
            // base.
            PropsChainResult read = await PropsChain.FlattenedAsync(tree, blobs, propsPath, new PropsChain.Walk(), new PropsChain.ImportPath(), lookup: true, ct).ConfigureAwait(false);
            if (read.Problem is null && read.Document is { } document)
            {
                chain = document;
            }
        }
        catch (TfmUnreadableException)
        {
            chain = null;
        }

        _chains[propsPath] = chain;
        return chain;
    }

    // One evaluated XML file of the sets, flattened once per run
    // (review 1059, D2 and G3): the imports the gate follows — the
    // chain idiom, the literal shapes the props read splices, and in
    // the lookup the conditioned literals the flatten cannot prove,
    // spliced with their top-level definitions conditioned and their
    // in-Target text in the under-`Target` set — are read, flattened
    // and spliced IN PLACE, so a name an import redefines later joins
    // the lookup the way MSBuild evaluates it, and the lookup's rule
    // decides the conditioned splice's definitions: dead before the
    // last plain definition, a refusal after it. The flatten's own
    // refusals — a chain no directory above answers, an untracked
    // literal without its condition, a cycle, a cap — leave null, and
    // the set is refused the same way an unread file's is; an import
    // that survives the flatten and that neither recognizer answers
    // is the set's own refusal (`AddEvaluatedFilesAsync`).
    // Null when the blob read or the
    // flatten was refused.
    private async Task<MsBuildDocument?> DocumentOfAsync(string file, CancellationToken ct)
    {
        if (_documents.TryGetValue(file, out MsBuildDocument? cached))
        {
            return cached;
        }

        MsBuildDocument? document = null;
        try
        {
            // One flatten per file for every project whose set spans
            // it: the flatten serves no one project, so no project's
            // directory is in hand — and none is needed, for a relative
            // `Exists` of an import's condition resolves against the
            // importing file's own directory, the base the `Import
            // Project` value resolves against too (review r50 delta,
            // M1: refuted — only a PROPERTY's own condition resolves
            // against the project's directory). The same-file admission
            // is therefore provable here on any base.
            PropsChainResult flattened = await PropsChain.FlattenedAsync(tree, blobs, file, new PropsChain.Walk(), new PropsChain.ImportPath(), lookup: true, ct).ConfigureAwait(false);
            if (flattened.Problem is null && flattened.Document is { } read)
            {
                document = read;
            }
        }
        catch (TfmUnreadableException)
        {
            document = null;
        }

        _documents[file] = document;
        return document;
    }

    // The names one response file's property switches set, read once
    // per run: null when a switch will not parse — a shape whose names
    // the gate cannot read, and the set fails closed on.
    private async Task<string[]?> SwitchNamesOfAsync(string file, CancellationToken ct)
    {
        if (_switches.TryGetValue(file, out string[]? cached))
        {
            return cached;
        }

        string[]? names = null;
        if (await blobs.ReadAsync(file, ct).ConfigureAwait(false) is { Text: { } body })
        {
            names = HeadProjects.SwitchPropertyNamesOf(body);
        }

        _switches[file] = names;
        return names;
    }

    // The declared monikers of one target, read once per run: the
    // project's own two-file read — its text, its props chain, its
    // resolution — with its own crossing tasks judged by this same
    // contract first, so a target whose own files carry a refusing
    // write, or any other refusal, answers null and every framework
    // write naming it refuses with it (fail closed).
    private async Task<IReadOnlyList<string>?> DeclaredAsync(string project, CancellationToken ct)
    {
        if (_declared.TryGetValue(project, out IReadOnlyList<string>? cached))
        {
            return cached;
        }

        if (!_declaring.Add(project))
        {
            // A cycle of declarations: no honest tree's declaration
            // depends on itself, and the gate refuses the guess.
            return null;
        }

        try
        {
            IReadOnlyList<string>? declared = await ReadDeclarationAsync(project, ct).ConfigureAwait(false);
            _declared[project] = declared;
            return declared;
        }
        finally
        {
            _ = _declaring.Remove(project);
        }
    }

    private async Task<IReadOnlyList<string>?> ReadDeclarationAsync(string project, CancellationToken ct)
    {
        HeadProjects.BlobText text = await blobs.ReadAsync(project, ct).ConfigureAwait(false);
        if (text.Text is not { } body)
        {
            return null;
        }

        try
        {
            (MsBuildDocument? props, MsBuildDocument? document, bool refused) = await DocumentsOfAsync(project, body, new PropsChain.Walk(), ct).ConfigureAwait(false);
            if (refused || document is null)
            {
                return null;
            }

            // The target's own crossing tasks are judged by the same
            // contract before its declaration is answered for: the
            // ones it clears are handed to the resolver as its exempt
            // set, the first it does not refuse the declaration on.
            HashSet<MsBuildCrossProjectWrite> cleared = [];
            foreach (MsBuildCrossProjectWrite write in Writes(props, document))
            {
                if (await ExemptsAsync(project, write, ct).ConfigureAwait(false))
                {
                    cleared.Add(write);
                    continue;
                }

                return null;
            }

            ProjectFrameworksResult frameworks = ProjectFrameworks.Resolve(project, document, props, write => cleared.Contains(write));
            return frameworks.IsRefused ? null : [.. frameworks.Frameworks.Select(static framework => framework.Moniker)];
        }
        catch (TfmUnreadableException)
        {
            // XML that will not read is the declaration's own refusal,
            // carried as the unknown the equality fails closed on.
            return null;
        }
    }

    // The two flattens of one project's own read — the props chain
    // and the project's own file, one walk state, in MSBuild's
    // evaluation order: the refused flag carries a read that would
    // not complete, the pair beside it nothing the caller may use.
    // The declaration reads take the narrow flatten — no lookup
    // splice (review 1059, G3): the resolver refuses a conditioned
    // literal import as it always did.
    private async Task<(MsBuildDocument? Props, MsBuildDocument? Project, bool Refused)> DocumentsOfAsync(
        string project,
        string body,
        PropsChain.Walk walk,
        CancellationToken ct)
    {
        MsBuildDocument? props = null;
        if (tree.NearestProps(project) is { } propsPath)
        {
            PropsChainResult chain = await PropsChain.FlattenedAsync(tree, blobs, propsPath, walk, new PropsChain.ImportPath(), lookup: false, ct).ConfigureAwait(false);
            if (chain.Problem is not null)
            {
                return (null, null, Refused: true);
            }

            props = chain.Document;
        }

        PropsChainResult flattened = await PropsChain.FlattenedOfAsync(tree, blobs, project, body, walk, new PropsChain.ImportPath(), chainsFollowed: false, lookup: false, ct).ConfigureAwait(false);
        return flattened.Problem is null && flattened.Document is { } document
            ? (props, document, Refused: false)
            : (null, null, Refused: true);
    }

    // The crossing tasks of the two documents in MSBuild's evaluation
    // order — the props chain's first, the project's last.
    private static IEnumerable<MsBuildCrossProjectWrite> Writes(MsBuildDocument? props, MsBuildDocument project)
    {
        if (props is not null)
        {
            foreach (MsBuildCrossProjectWrite write in props.CrossProjectWrites)
            {
                yield return write;
            }
        }

        foreach (MsBuildCrossProjectWrite write in project.CrossProjectWrites)
        {
            yield return write;
        }
    }

    // The flattened evaluated file set of one project (R-a): the
    // documents the name lookup spans beside the evaluation side each
    // stands on, the names the response files' property switches set —
    // a global property beats every definition the files make, so a
    // name one sets is never the set's one literal — and whether a
    // read refused anywhere, the unknown a `$(Name)` entry fails
    // closed on.
    private readonly record struct ProjectSet(
        IReadOnlyList<SetDocument> Documents,
        IReadOnlySet<string> SwitchNames,
        bool Refused);

    // One document of the set beside the evaluation side it stands on
    // (ruling 3): the side ranks the definitions against each other —
    // the props side first, the project body between it and the
    // `.targets` side, the `.targets` side last — and a document of an
    // unranked side refuses any definition of the looked-up name
    // instead of ranking one. The documents of one side stand in the
    // list in their real order within the side (review 1059, D1): the
    // chain's flatten before the evaluated props-side files, the
    // evaluated extension props before `Directory.Packages.props`, the
    // evaluated extension targets before the nearest ancestor's
    // `Directory.Build.targets` — MSBuild imports it last, so it and
    // what it imports win — both in the walk's own order.
    private readonly record struct SetDocument(MsBuildDocument Document, SetSide Side);

    // The evaluation side one set document stands on (ruling 3): the
    // order MSBuild evaluates the definitions in is three tiers — the
    // props side (the `Directory.Build.props` chain and its imports,
    // each in import position; the project's own `obj` extension props
    // first beside the evaluated `Directory.Packages.props`, the
    // imports `Microsoft.Common.props` makes after the chain and
    // before the body), the project body (in document order, its
    // imports in
    // place), and the `.targets` side (the project's own `obj`
    // extension targets first beside the nearest ancestor's
    // `Directory.Build.targets`, which
    // MSBuild evaluates after the body and imports last — no "chain
    // before project" is modeled for them) — and the side decides
    // which definition is the last one standing. A document whose
    // side this shape does not name — today the project's `.user`
    // file, whose import the model does not place — is `Unranked`:
    // ranking it first or last could both hide a later real
    // definition behind an earlier one, so any definition of the
    // looked-up name it carries refuses (fail closed), never
    // under-reporting.
    private enum SetSide
    {
        Props,
        Project,
        Targets,
        Unranked,
    }
}
