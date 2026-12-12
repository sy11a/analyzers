using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Cli;

// Turns a jscpd clone list into SYA1201 findings, the report-only Type 3 advisory list,
// and the --full Type 1/2 clone list (spec R-040, R-040a, R-041, R-042, S-3). One
// finding per unordered Type 1/2 clone: a clone with `isNew: true` of kind
// `exact`/`renamed` becomes a finding when at least one side touches changed lines
// (R-040, S-3), unless every touching side has fewer than `JscpdPolicy.MinTokens`
// tokens outside declaration-only syntax (R-040a, #710; the parameter list of a
// primary constructor, attributes, auto-properties, expression-bodied properties with
// a data body, method headers, and table rows of literals and object creations are not
// logic — see `DeclarationOnlySyntax`). A clone inside one
// file is still a clone: same-path clones are not exempted. When exactly one side
// touches, the finding sits on that side and the message names the other side. When
// both sides touch, the finding sits on jscpd's firstFile after the deterministic
// sort. Type 3 advisory clones are returned for the report-only section; they never
// fail the gate. A skipped clone is still listed in the `--full` report
// (`CollectFullList`) and the `--full` clone list is untouched by the carve-out.
//
// All paths are normalised with `RepoRelative`: jscpd runs with cwd = repository root and
// reports names relative to it, but the gate's process cwd may not be the repo root, so
// names are resolved against the repo root first then trimmed to the same `/`-delimited
// form `ChangedLines` keys on (R-060, S-3). `ChangedLines.Touches` therefore receives
// the same form it stores under.
internal static class ClonePass
{
    public const string RuleId = "SYA1201";

    // The kind-to-display mapping for gate findings (Type 1/2). jscpd's `exact` is Type 1
    // and `renamed` is Type 2 (jscpd with `--ignore-identifiers --ignore-literals`); the
    // mapping is consumed by the SYA1201 message and the `--full` Kind column. The Type 3
    // advisory list keeps jscpd's `similar`/`gap` strings, so the display mapping is for
    // gate kinds only.
    private static readonly Dictionary<string, string> _gateKindDisplay = new(StringComparer.Ordinal)
    {
        ["exact"] = "Type 1",
        ["renamed"] = "Type 2",
    };

    public static string DisplayGateKind(string kind)
        => _gateKindDisplay.TryGetValue(kind, out string? display) ? display : kind;

    private static readonly HashSet<string> _gateKinds =
    [
        with(StringComparer.Ordinal),
        "exact",
        "renamed",
    ];

    private static readonly HashSet<string> _advisoryKinds =
    [
        with(StringComparer.Ordinal),
        "similar",
        "gap",
    ];

    // SYA1201 (--affected only). One finding per unordered Type 1/2 clone. A clone with
    // `isNew: true` of kind `exact`/`renamed` becomes a finding when at least one side
    // touches a changed-line range (R-040, S-3), unless every touching side has fewer
    // than `JscpdPolicy.MinTokens` tokens outside declaration-only syntax (R-040a,
    // #710; see `DeclarationOnlySyntax` for the regions). When exactly one side touches,
    // the finding sits on that side and the message names the other side. When both
    // sides touch, the finding sits on jscpd's firstFile after the deterministic sort. A
    // copy inside one file is still a copy: same-path clones are not exempted. A clone
    // that is skipped is still listed in the `--full` report and still keeps its `seen`
    // slot in the dedup set so a second `duplicates` entry for the same unordered pair
    // is not re-evaluated.
    //
    // jscpd may report the same pair as (A,B) and as (B,A); both are deduped to one
    // finding. The clones are sorted by both sides' (path, start, end) ordinal first so
    // the SARIF does not depend on jscpd's `duplicates` array order (S-3, item 17).
    public static IReadOnlyList<Finding> EmitFindings(
        JscpdReport report,
        ChangedLines changedLines,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<JscpdClone> duplicates = GateDuplicates(report, changedLines, repositoryRoot);

        // The per-run tree cache for the below-the-minimum check. The carve-out reads and
        // parses each unique path once per `EmitFindings` call, so a clone whose two
        // sides are the same file parses that file once, and the same code clone has its
        // token set visited once. A `null` value means the file could not be read or was
        // not a `.cs` file — both are treated as "not below the minimum".
        Dictionary<string, SyntaxTree?> trees = [with(_syntaxTreePathComparer)];

        List<Finding> findings = [];
        HashSet<UnorderedPairKey> seen = [];
        JscpdClone[] ordered = SortClones(duplicates);
        foreach (JscpdClone clone in ordered)
        {
            // `IsGateCandidate` enforces `isNew: true` on top of `TryAcceptClone`'s kind +
            // touched-side checks; the two are intentionally separate so `EmitAdvisory`
            // and `CollectFullList` can ignore `isNew` without a parallel helper.
            if (!IsGateCandidate(clone) ||
                !TryAcceptClone(clone, changedLines, _gateKinds, requireTouches: true, repositoryRoot, out SideView? side))
            {
                continue;
            }

            SideView view = side!;
            if (!seen.Add(UnorderedPairKey.Of(view.First, view.Second)))
            {
                continue;
            }

            if (AllTouchingSidesAreBelowMinimum(view, repositoryRoot, trees, cancellationToken))
            {
                continue;
            }

            findings.Add(BuildFinding(view, clone));
        }

        return findings;
    }

    // Pick the side the finding sits on (R-040, S-3). When the first side does not touch
    // a changed-line range, the finding sits on the second side. Otherwise (the second
    // side touches, or both sides touch) the finding sits on the first side — same-path
    // clones are not exempted, so this also covers the case of a copy inside a single
    // file (the anchor is the first side, the message names the second side).
    private static (JscpdFileSide Anchor, JscpdFileSide Other, string AnchorRelative, string OtherRelative) ResolveAnchor(SideView view)
    {
        if (!view.FirstTouches)
        {
            return (view.Second, view.First, view.SecondRelative, view.FirstRelative);
        }

        return (view.First, view.Second, view.FirstRelative, view.SecondRelative);
    }

    // jscpd's `duplicates` array is in jscpd's order. The SARIF must not depend on it
    // (item 17): sort by both sides' (path, start, end) ordinal so the iteration is
    // stable. (A,B) and (B,A) sort to distinct positions and the dedupe in `EmitFindings`
    // collapses them.
    private static JscpdClone[] SortClones(IReadOnlyList<JscpdClone> clones)
    {
        JscpdClone[] copy = [.. clones];
        Array.Sort(copy, static (left, right) => CompareCloneKeys(CloneKey(left), CloneKey(right)));
        return copy;
    }

    private static (string PathA, int StartA, int EndA, string PathB, int StartB, int EndB) CloneKey(JscpdClone c)
    {
        return (c.FirstFile?.Name ?? string.Empty, c.FirstFile?.Start ?? 0, c.FirstFile?.End ?? 0,
            c.SecondFile?.Name ?? string.Empty, c.SecondFile?.Start ?? 0, c.SecondFile?.End ?? 0);
    }

    // Tuple's default CompareTo uses Comparer<T>.Default for each component, which is
    // ordinal for ints and (on .NET 10) ordinal for strings as well; the six-element
    // tuple is the sort key, so the comparator is a one-liner.
    private static int CompareCloneKeys(
        (string PathA, int StartA, int EndA, string PathB, int StartB, int EndB) left,
        (string PathA, int StartA, int EndA, string PathB, int StartB, int EndB) right)
        => left.CompareTo(right);

    // The advisory list: Type 3 clones that touch changed lines. Listed with both sides,
    // for the Opus review prompt (R-042). Never becomes a finding.
    public static IReadOnlyList<CloneRow> EmitAdvisory(
        JscpdReport report,
        ChangedLines changedLines,
        string repositoryRoot)
    {
        IReadOnlyList<JscpdClone> duplicates = GateDuplicates(report, changedLines, repositoryRoot);

        List<CloneRow> result = [];
        foreach (JscpdClone clone in duplicates)
        {
            if (!TryAcceptClone(clone, changedLines, _advisoryKinds, requireTouches: true, repositoryRoot, out SideView? side))
            {
                continue;
            }

            result.Add(ToRow(clone, side!));
        }

        return result;
    }

    // The --full report list: every Type 1/2 clone, regardless of `isNew`. Sorted by tokens
    // descending, the first `JscpdPolicy.ReportedCloneLimit` shown, with a footer for the
    // overflow. No SYA1201 finding.
    public static IReadOnlyList<CloneRow> CollectFullList(JscpdReport report, string repositoryRoot)
    {
        IReadOnlyList<JscpdClone> duplicates = FullDuplicates(report, repositoryRoot);

        List<CloneRow> result = [];
        foreach (JscpdClone clone in duplicates)
        {
            if (!TryAcceptClone(clone, changedLines: null, _gateKinds, requireTouches: false, repositoryRoot, out SideView? side))
            {
                continue;
            }

            result.Add(ToRow(clone, side!));
        }

        return [.. result
            .OrderByDescending(static c => c.Tokens)
            .ThenBy(static c => c.FirstRelative, StringComparer.Ordinal)
            .ThenBy(static c => c.FirstStart),];
    }

    // True when a clone side carries a usable line range: both `start` and `end`
    // are set, `start` is positive, and `end` is at least `start`. The same
    // semantics `JscpdFileSide.HasRange` used to expose; moved here so the DTO
    // stays member-free, like `JscpdClone`.
    private static bool HasRange(JscpdFileSide side)
        => side.Start is not null && side.End is not null && side.Start.Value > 0 && side.End.Value >= side.Start.Value;

    // The single shared helper: returns the two file sides, the two repo-relative paths,
    // and the per-side touch decisions (true when the side overlaps a changed-line range;
    // when changedLines is null the SYA1201/advisory callers never call with null, and the
    // --full caller does not read Touches). Three call sites — SYA1201 findings, the
    // advisory list, and the --full list — share this one shape so the "both sides have a
    // range / which side touches" check is not duplicated.
    private static bool TryBuildSideView(
        JscpdClone clone,
        ChangedLines? changedLines,
        string repositoryRoot,
        out SideView? view)
    {
        view = null;
        JscpdFileSide? first = clone.FirstFile;
        JscpdFileSide? second = clone.SecondFile;
        if (first is null || second is null || !HasRange(first) || !HasRange(second))
        {
            return false;
        }

        string firstRelative = RepoRelative(first.Name ?? string.Empty, repositoryRoot);
        string secondRelative = RepoRelative(second.Name ?? string.Empty, repositoryRoot);
        bool firstTouches = changedLines?.Touches(firstRelative, first.Start!.Value, first.End!.Value) is true;
        bool secondTouches = changedLines?.Touches(secondRelative, second.Start!.Value, second.End!.Value) is true;
        bool touches = firstTouches || secondTouches;

        view = new SideView(first, second, firstRelative, secondRelative, touches, firstTouches, secondTouches);
        return true;
    }

    // The shared front door for the two gate callers that need `changedLines` (`EmitFindings`,
    // `EmitAdvisory`). Validates the inputs and returns the duplicate list (possibly
    // empty) so the caller's first three lines do not duplicate the throw + null-check
    // pattern. `CollectFullList` uses the no-changedLines overload below because its
    // argument mix differs.
    private static IReadOnlyList<JscpdClone> GateDuplicates(
        JscpdReport report,
        ChangedLines changedLines,
        string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(changedLines);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        return report.Duplicates ?? [];
    }

    // The same front door for `CollectFullList` (the `--full` reporter, which has no
    // `changedLines`). Kept separate so the two callers do not share the validation block
    // when their argument lists differ.
    private static IReadOnlyList<JscpdClone> FullDuplicates(JscpdReport report, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        return report.Duplicates ?? [];
    }

    // True when this clone is a fresh Type 1/2 (R-040, S-3): `isNew: true` and the kind is
    // one the gate audits (exact / renamed). The SYA1201 caller alone cares about both
    // flags; the advisory and `--full` callers have their own predicate (`advisoryKinds`,
    // `gateKinds`).
    private static bool IsGateCandidate(JscpdClone clone)
        => clone.IsNew is true && _gateKinds.Contains(clone.Kind ?? string.Empty);

    // The clone-iteration filter shared by `EmitFindings`, `EmitAdvisory` and
    // `CollectFullList`: check the kind, build the side view, optionally require at
    // least one side to touch a changed-line range. Returns the view on success, sets
    // it to null on any failure.
    private static bool TryAcceptClone(
        JscpdClone clone,
        ChangedLines? changedLines,
        HashSet<string> kindFilter,
        bool requireTouches,
        string repositoryRoot,
        out SideView? view)
    {
        if (kindFilter.Contains(clone.Kind ?? string.Empty)
            && TryBuildSideView(clone, changedLines, repositoryRoot, out view)
            && (!requireTouches || view!.Touches))
        {
            return true;
        }

        view = null;
        return false;
    }

    // The one Finding shape: SYA1201 / "error" / duplicate-of-Other, anchored on whichever
    // side `ResolveAnchor` picks per the spec.
    private static Finding BuildFinding(SideView view, JscpdClone clone)
    {
        (JscpdFileSide Anchor, JscpdFileSide Other, string AnchorRelative, string OtherRelative) = ResolveAnchor(view);

        return new Finding(
            RuleId: RuleId,
            Level: "error",
            Message: BuildMessage(OtherRelative, Other.Start ?? 0, Other.End ?? 0, clone.Kind ?? string.Empty, clone.Tokens ?? 0),
            Path: AnchorRelative,
            StartLine: Anchor.Start ?? 0,
            StartColumn: 0,
            EndLine: Anchor.End ?? 0,
            EndColumn: 0,
            Projects: Array.Empty<string>(),
            TargetFrameworks: Array.Empty<string>());
    }

    // The shared row shape for the advisory and `--full` lists (R-042, R-040): kind,
    // tokens, lines, both side paths and line ranges. `DisplayGateKind` is applied at
    // render time on the `--full` list; the advisory list keeps the raw jscpd kind.
    private static CloneRow ToRow(JscpdClone clone, SideView view)
    {
        return new CloneRow(
            clone.Kind ?? string.Empty,
            clone.Tokens ?? 0,
            clone.Lines ?? 0,
            view.FirstRelative,
            view.First.Start ?? 0,
            view.First.End ?? 0,
            view.SecondRelative,
            view.Second.Start ?? 0,
            view.Second.End ?? 0);
    }

    private static string BuildMessage(string otherRelative, int otherStart, int otherEnd, string kind, int tokens)
    {
        string displayKind = DisplayGateKind(kind);
        return string.Create(CultureInfo.InvariantCulture, $"duplicate of {otherRelative}:{otherStart}-{otherEnd} ({tokens} tokens, {displayKind}); extract the shared code");
    }

    // The below-the-minimum check (spec R-040a, #710). True when every side whose line
    // range overlaps the change set has fewer than `JscpdPolicy.MinTokens` tokens
    // outside declaration-only syntax (see `DeclarationOnlySyntax`). The two sides are
    // checked independently: a clone where one side is below the minimum and the other
    // is not still fires. A side whose `startLoc`/`endLoc` is missing or out of range,
    // whose file cannot be parsed (non-`.cs`, read failure, parse error), or whose
    // span holds disabled code makes the clone "not below the minimum" so the finding
    // fires as today.
    //
    // The tree cache is passed in from `EmitFindings` so each unique path is parsed at
    // most once per `check`. The same-path case (a clone within one file) reads the
    // cached tree twice but parses it once.
    private static bool AllTouchingSidesAreBelowMinimum(
        SideView view,
        string repositoryRoot,
        Dictionary<string, SyntaxTree?> trees,
        CancellationToken cancellationToken)
    {
        if (view.FirstTouches
            && !SideIsBelowMinimum(view.FirstRelative, view.First, repositoryRoot, trees, cancellationToken))
        {
            return false;
        }

        if (view.SecondTouches
            && !SideIsBelowMinimum(view.SecondRelative, view.Second, repositoryRoot, trees, cancellationToken))
        {
            return false;
        }

        return true;
    }

    // True when jscpd's `start`/`startLoc` through `end`/`endLoc` span on this side has
    // fewer than `JscpdPolicy.MinTokens` tokens outside declaration-only syntax. The
    // span is `text.Lines[line - 1].Start + column` against the Roslyn `SourceText`, so
    // a BOM does not shift the offsets. A missing `startLoc`/`endLoc` (older jscpd) or a
    // line outside the file's range means "not below the minimum". A span that holds
    // disabled code — an inactive `#if`/`#else` region, whose text the parser keeps as
    // trivia rather than code — also means "not below the minimum": the gate cannot
    // tell how much logic such a span holds.
    private static bool SideIsBelowMinimum(
        string relativePath,
        JscpdFileSide side,
        string repositoryRoot,
        Dictionary<string, SyntaxTree?> trees,
        CancellationToken cancellationToken)
    {
        if (!relativePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        SyntaxTree? tree = GetOrParseTree(relativePath, repositoryRoot, trees, cancellationToken);
        if (tree is null)
        {
            return false;
        }

        if (!TryGetSpan(tree, side, cancellationToken, out TextSpan span))
        {
            return false;
        }

        if (DeclarationOnlySyntax.HasDisabledCode(tree, span, cancellationToken))
        {
            return false;
        }

        return DeclarationOnlySyntax.CountLogicTokens(tree, span, cancellationToken) < JscpdPolicy.MinTokens;
    }

    // The per-run cache: read once, parse once per relative path. The dictionary is
    // already keyed on the repo-relative `/` form (`RepoRelative` does the trimming)
    // so a path that only differs in case on Windows would still load twice — jscpd
    // runs on a case-sensitive repo root, so this is acceptable.
    //
    // The gate fails closed on a parse error: when the parsed tree carries a
    // diagnostic of severity `Error`, the `null` is cached and returned, so the side
    // fires exactly as it does for an unreadable file — a file that does not parse
    // has no trustworthy token count.
    private static SyntaxTree? GetOrParseTree(
        string relativePath,
        string repositoryRoot,
        Dictionary<string, SyntaxTree?> trees,
        CancellationToken cancellationToken)
    {
        if (trees.TryGetValue(relativePath, out SyntaxTree? cached))
        {
            return cached;
        }

        string absolutePath;
        try
        {
            absolutePath = Path.GetFullPath(relativePath, repositoryRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException or System.Security.SecurityException)
        {
            return trees[relativePath] = null;
        }

        string text;
        try
        {
            text = File.ReadAllText(absolutePath, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return trees[relativePath] = null;
        }

        SyntaxTree tree = CSharpSyntaxTree.ParseText(text, path: absolutePath, cancellationToken: cancellationToken);
        foreach (Diagnostic diagnostic in tree.GetDiagnostics(cancellationToken))
        {
            if (diagnostic.Severity is DiagnosticSeverity.Error)
            {
                return trees[relativePath] = null;
            }
        }

        trees[relativePath] = tree;
        return tree;
    }

    // Compute the `TextSpan` from jscpd's `startLoc`/`endLoc`. A line outside the
    // file, or an offset past the end of the text, means "not below the minimum";
    // the finding fires. A column past its line end only widens the span, which
    // errs toward a finding. The 1-based line and 0-based column map to a 0-based
    // `int` offset against `SourceText.Lines[line - 1].Start`, the same offset
    // Roslyn uses for `SyntaxToken.Span.Start`.
    private static bool TryGetSpan(SyntaxTree tree, JscpdFileSide side, CancellationToken cancellationToken, out TextSpan span)
    {
        span = default;
        JscpdLocation? start = side.StartLoc;
        JscpdLocation? end = side.EndLoc;
        if (start is null || end is null)
        {
            return false;
        }

        if (start.Line is null || start.Column is null || end.Line is null || end.Column is null)
        {
            return false;
        }

        int startLine = start.Line.Value;
        int startColumn = start.Column.Value;
        int endLine = end.Line.Value;
        int endColumn = end.Column.Value;
        if (startLine < 1 || endLine < startLine)
        {
            return false;
        }

        SourceText text = tree.GetText(cancellationToken);
        if (startLine > text.Lines.Count || endLine > text.Lines.Count)
        {
            return false;
        }

        int startOffset = text.Lines[startLine - 1].Start + startColumn;
        int endOffset = text.Lines[endLine - 1].Start + endColumn;
        if (startOffset < 0 || endOffset < startOffset || endOffset > text.Length)
        {
            return false;
        }

        span = TextSpan.FromBounds(startOffset, endOffset);
        return true;
    }

    // The tree cache uses the OS-default string comparer on the repo-relative form
    // `RepoRelative` produces. On Linux/macOS paths are case-sensitive, on Windows
    // case-insensitive — that mirrors `ChangedLines` keys, which also go through
    // `PathHelper.ToRepoRelative` and the OS-default comparison.
    private static readonly StringComparer _syntaxTreePathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    // jscpd runs with cwd = repository root and reports names relative to it (`src/A.cs`
    // or `./src/A.cs`). Resolve relative paths against the repository root first so a
    // consumer whose process cwd is not the repo root still gets the right absolute path,
    // then strip the root to land in the same `/`-delimited form `ChangedLines` keys on.
    private static string RepoRelative(string name, string repositoryRoot)
    {
        if (string.IsNullOrEmpty(name))
        {
            return name;
        }

        string absolute = Path.GetFullPath(name, repositoryRoot);
        return PathHelper.ToRepoRelative(absolute, repositoryRoot);
    }

    // The unordered pair key: (A,B) and (B,A) hash the same because the smaller side is
    // always first. Two clones that resolve to the same key are the same unordered pair.
    private readonly record struct UnorderedPairKey(string PathA, int StartA, int EndA, string PathB, int StartB, int EndB)
    {
        public static UnorderedPairKey Of(JscpdFileSide a, JscpdFileSide b)
        {
            int cmp = CompareSides(a, b);
            return cmp <= 0
                ? new UnorderedPairKey(a.Name ?? string.Empty, a.Start ?? 0, a.End ?? 0, b.Name ?? string.Empty, b.Start ?? 0, b.End ?? 0)
                : new UnorderedPairKey(b.Name ?? string.Empty, b.Start ?? 0, b.End ?? 0, a.Name ?? string.Empty, a.Start ?? 0, a.End ?? 0);
        }

        private static int CompareSides(JscpdFileSide a, JscpdFileSide b)
        {
            int byPath = string.CompareOrdinal(a.Name ?? string.Empty, b.Name ?? string.Empty);
            if (byPath is not 0)
            {
                return byPath;
            }

            int byStart = (a.Start ?? 0).CompareTo(b.Start ?? 0);
            if (byStart is not 0)
            {
                return byStart;
            }

            return (a.End ?? 0).CompareTo(b.End ?? 0);
        }
    }

    private sealed record SideView(JscpdFileSide First, JscpdFileSide Second, string FirstRelative, string SecondRelative, bool Touches, bool FirstTouches, bool SecondTouches);
}
