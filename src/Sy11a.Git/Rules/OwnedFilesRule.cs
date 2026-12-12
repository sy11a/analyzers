using System.Globalization;
using System.Text.Json;
using Sy11a.Gate;
using Sy11a.Git.Inputs;
using Sy11a.Git.Settings;

namespace Sy11a.Git.Rules;

// SYG0109: a file a tool writes edited by hand (case 0010 R-062).
//
// Two tools write files of a repository. release-please writes the
// changelog, the release manifest, the versions it bumps, the whole of
// an extra file of another type and the annotated lines of a generic
// extra file; the legislator writes the files its
// `docs/ai/manifest.json` lists in `ownedFiles`. A hand edit of one of
// them is written over by the next run of the tool, or makes the next
// release wrong.
//
// The two parts of the rule are apart (case 0010 R-062, spec C-7). The
// release-please part runs when the head has a release-please config
// (`git.releasePlease`) or the base had one; the legislator part runs
// always: a repository may have a legislator manifest and no
// release-please config at all.
//
// A change that raises the version of the legislator is a legislator
// upgrade, and the legislator writes the files it owns in that change:
// the hits are then the signal 'legislator-upgrade', not findings. A
// change that installs the legislator (the base has no manifest and the
// head has one) is the same: nothing was owned before it, so the files
// it touches are a signal and not findings (case 0010 R-062, spec C-8).
//
// The rule is bot-exempt (R-012): a release-please or dependabot PR is
// written by the bot.
internal sealed class OwnedFilesRule : IGitRule
{
    private const string RuleId = "SYG0109";
    private const string OwnedProblemId = "SYG-OWNED";

    // The manifest of the legislator: the file it writes, and the file
    // that names the files it owns.
    private const string LegislatorManifestPath = "docs/ai/manifest.json";

    // The kind of the signal of a legislator upgrade.
    private const string LegislatorUpgradeKind = "legislator-upgrade";

    // The tail of the problem of a base that does not parse: such a base
    // ends every pull request, this one too, and only an operator merge
    // can fix it.
    private const string BaseDoesNotParse = " A base that does not parse fails every pull request, this one too: the fix needs an operator merge.";

    private static readonly string[] _configPaths =
    [
        GitSettings.ReleasePleaseConfigPath,
        GitSettings.ReleasePleaseRootConfigPath,
    ];

    public RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "a generated or owned file edited by hand",
        FullDescription: null,
        HelpUri: null,
        Why: "#40 reverted release 0.3.0 by hand in CHANGELOG.md, the manifest and two <Version> lines: a hand edit of what release-please writes diverges from what it computes, and the next release PR conflicts or writes a wrong version; the legislator's owned files are rewritten by its next upgrade",
        Do: "restore the file from the base in a new commit",
        Not: "do not edit it again by hand to match");

    public RuleInputs Needs => RuleInputs.Diff;

    public async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
    {
        IGitReader? git = context.Git;
        if (git is null || context.Change.ChangedPaths.Count is 0)
        {
            return RuleOutcome.Clean;
        }

        if (Dialects.IsBotExempt(context.Change.Branch, context.Change.PullRequest?.Title))
        {
            return RuleOutcome.Clean;
        }

        // A git that cannot answer is a failure of the tool (SYG-GIT),
        // not a crash of the run (R-011): the problem ends the run (exit
        // 2) and the report says what could not be read. The id is the
        // one the check command gives the same failure.
        //
        // The failure of the reader is one type (GitReadException): the
        // rule knows the reader of the repository and nothing of the
        // shared library it reads with.
        try
        {
            return await CheckWithGitAsync(git, context, ct).ConfigureAwait(false);
        }
        catch (GitReadException error)
        {
            return RuleOutcome.GitProblem(RuleId, error);
        }
    }

    // The check of the rule, with the reader of the repository at hand:
    // the body of the check, which needs git to read the files the tools
    // own.
    //
    // The git it reads with may fail, and the failure is caught by the
    // caller, which turns it into a problem of the run (R-011).
    private static async Task<RuleOutcome> CheckWithGitAsync(
        IGitReader git,
        RunContext context,
        CancellationToken ct)
    {
        List<Finding> findings = [];
        HashSet<string> reported = [with(StringComparer.Ordinal)];

        // The release-please part runs where the head has a release-please
        // config or the base had one, so a change that deletes the
        // config does not escape (case 0010 R-062, spec C-7).
        IReadOnlyDictionary<string, string?> baseConfigs = await ReadConfigsAsync(git, context.Change.BaseSha, ct).ConfigureAwait(false);
        bool hasBaseConfig = baseConfigs.Values.Any(static text => text is not null);
        if (context.ReleasePlease || hasBaseConfig)
        {
            string? problem = await ReleasePleaseAsync(git, context, baseConfigs, findings, reported, ct).ConfigureAwait(false);
            if (problem is not null)
            {
                return RuleOutcome.ProblemOf(OwnedProblemId, problem);
            }
        }

        LegislatorOutcome legislator = await LegislatorAsync(git, context, reported, ct).ConfigureAwait(false);
        if (legislator.Problem is not null)
        {
            return RuleOutcome.ProblemOf(OwnedProblemId, legislator.Problem);
        }

        findings.AddRange(legislator.Findings);
        return new RuleOutcome(findings, legislator.Advisory, GitHubUnavailable: null);
    }

    // The release-please part: the files release-please writes are
    // findings when a change outside a release-please PR edits them.
    //
    // The paths the findings name are remembered: a file that both tools
    // write is one finding, the one of release-please.
    private static async Task<string?> ReleasePleaseAsync(
        IGitReader git,
        RunContext context,
        IReadOnlyDictionary<string, string?> baseConfigs,
        List<Finding> findings,
        HashSet<string> reported,
        CancellationToken ct)
    {
        OwnedPaths owned;
        try
        {
            owned = await OwnedPathsAsync(git, context, baseConfigs, ct).ConfigureAwait(false);
        }
        catch (JsonException error)
        {
            return error.Message;
        }

        try
        {
            await ReleasePleaseFindingsAsync(git, context, owned, findings, reported, ct).ConfigureAwait(false);
        }
        catch (FormatException error)
        {
            return error.Message;
        }

        return null;
    }

    private static async Task<OwnedPaths> OwnedPathsAsync(
        IGitReader git,
        RunContext context,
        IReadOnlyDictionary<string, string?> baseConfigs,
        CancellationToken ct)
    {
        OwnedPaths owned = new();
        owned.Add(OwnedFiles.ReleasePleasePaths(configJson: null));
        AddConfigPaths(baseConfigs, "base", owned);
        IReadOnlyDictionary<string, string?> headConfigs = await ReadConfigsAsync(git, context.Change.HeadSha, ct).ConfigureAwait(false);
        AddConfigPaths(headConfigs, "head", owned);
        return owned;
    }

    private static async Task<IReadOnlyDictionary<string, string?>> ReadConfigsAsync(
        IGitReader git,
        string sha,
        CancellationToken ct)
    {
        Dictionary<string, string?> configs = [with(StringComparer.Ordinal)];
        foreach (string configPath in _configPaths)
        {
            configs[configPath] = await git.ReadFileAtAsync(sha, configPath, ct).ConfigureAwait(false);
        }

        return configs;
    }

    private static void AddConfigPaths(
        IReadOnlyDictionary<string, string?> configs,
        string revision,
        OwnedPaths owned)
    {
        foreach (string configPath in _configPaths)
        {
            if (!configs.TryGetValue(configPath, out string? text) || text is null)
            {
                continue;
            }

            try
            {
                owned.Add(OwnedFiles.ReleasePleasePaths(text));
            }
            catch (JsonException error)
            {
                // A base that does not parse ends every pull request, so
                // the problem says how it is fixed.
                string tail = revision is "base" ? BaseDoesNotParse : string.Empty;
                throw new JsonException(
                    $"the release-please config '{configPath}' at the {revision} revision cannot be read: {error.Message}{tail}",
                    error);
            }
        }
    }

    private static async Task ReleasePleaseFindingsAsync(
        IGitReader git,
        RunContext context,
        OwnedPaths owned,
        List<Finding> findings,
        HashSet<string> reported,
        CancellationToken ct)
    {
        foreach (ChangedPath change in context.Change.ChangedPaths)
        {
            if (owned.IsWholeFile(change.Path))
            {
                findings.Add(Finding(
                    change,
                    context.Change.BaseSha,
                    $"{change.Path} is written by release-please; a change outside a release-please PR edits it by hand"));
                reported.Add(change.Path);
                continue;
            }

            if (owned.IsGenericFile(change.Path))
            {
                await GenericFindingAsync(git, context, change, findings, reported, ct).ConfigureAwait(false);
                continue;
            }

            if (!IsVersionFile(change.Path))
            {
                continue;
            }

            (string Base, string Head)? pair = await ReadChangedPairAsync(git, context, change.Path, ct).ConfigureAwait(false);
            if (pair is null || !VersionChanged(pair.Value.Base, pair.Value.Head))
            {
                continue;
            }

            findings.Add(Finding(
                change,
                context.Change.BaseSha,
                $"{change.Path} changes a <Version> element release-please owns"));
            reported.Add(change.Path);
        }
    }

    // The finding of a generic extra file: the lines release-please
    // writes in it change (case 0010 R-062, spec C-9).
    //
    // A generic extra file is owned on its annotated lines, so a change
    // of another line of it is no hand edit: as a whole file it made
    // every dependency edit of the csproj files a finding.
    //
    // A generic extra file that is an MSBuild file (a csproj, a props
    // or a targets) owns its `<Version>` elements as well: an unmarked
    // `<Version>` in it is a hand edit of a version release-please
    // owns (case 0010 R-062). One check that hits is one finding for
    // the path.
    private static async Task GenericFindingAsync(
        IGitReader git,
        RunContext context,
        ChangedPath change,
        List<Finding> findings,
        HashSet<string> reported,
        CancellationToken ct)
    {
        List<string> reasons = [];

        (string Base, string Head)? pair = await ReadChangedPairAsync(git, context, change.Path, ct).ConfigureAwait(false);
        if (pair is null)
        {
            return;
        }

        (string baseText, string headText) = pair.Value;

        if (AnnotatedChanged(change.Path, baseText, headText))
        {
            reasons.Add("a line release-please writes (x-release-please annotation)");
        }

        if (IsVersionFile(change.Path) && VersionChanged(baseText, headText))
        {
            reasons.Add("a <Version> element release-please owns");
        }

        if (reasons.Count is 0)
        {
            return;
        }

        findings.Add(Finding(
            change,
            context.Change.BaseSha,
            $"{change.Path} changes {string.Join(" and ", reasons)}"));
        reported.Add(change.Path);
    }

    // The text of a file at the base and at the head, when the file is
    // at both revisions.
    //
    // The file must be at both revisions: a file new at the head brings
    // its first version by hand (as a new packable project must) and a
    // file deleted at the head writes nothing. Neither is a change of a
    // line the tools own, so the pair is null.
    private static async Task<(string Base, string Head)?> ReadChangedPairAsync(
        IGitReader git,
        RunContext context,
        string path,
        CancellationToken ct)
    {
        string? baseText = await git.ReadFileAtAsync(context.Change.BaseSha, path, ct).ConfigureAwait(false);
        if (baseText is null)
        {
            return null;
        }

        string? headText = await git.ReadFileAtAsync(context.Change.HeadSha, path, ct).ConfigureAwait(false);
        if (headText is null)
        {
            return null;
        }

        return (baseText, headText);
    }

    // Whether the lines release-please writes in a generic extra file
    // change: the annotated lines of the base and of the head differ.
    //
    // An unbalanced base compares as it is: its region is the list of
    // its marker lines, which no balanced head equals, so the rule
    // fails closed. An unbalanced head is a problem that ends the run.
    private static bool AnnotatedChanged(string path, string baseText, string headText)
    {
        IReadOnlyList<string> baseRegion;
        try
        {
            baseRegion = OwnedFiles.AnnotatedRegion(baseText);
        }
        catch (FormatException)
        {
            baseRegion = OwnedFiles.MarkerLines(baseText);
        }

        IReadOnlyList<string> headRegion;
        try
        {
            headRegion = OwnedFiles.AnnotatedRegion(headText);
        }
        catch (FormatException error)
        {
            throw new FormatException($"the annotations of '{path}' at the head cannot be read: {error.Message}", error);
        }

        return !baseRegion.SequenceEqual(headRegion, StringComparer.Ordinal);
    }

    // The legislator part: the files the legislator owns are findings
    // when a change outside a legislator upgrade edits them.
    //
    // The owned set is the union of the files of the base and the files
    // of the head: a change that drops a file from the manifest edits it
    // by hand all the same, and the rule fails closed (exit 2) (case
    // 0010 R-062, spec C-7).
    private static async Task<LegislatorOutcome> LegislatorAsync(
        IGitReader git,
        RunContext context,
        HashSet<string> reported,
        CancellationToken ct)
    {
        string? baseText = await git.ReadFileAtAsync(context.Change.BaseSha, LegislatorManifestPath, ct).ConfigureAwait(false);
        string? headText = await git.ReadFileAtAsync(context.Change.HeadSha, LegislatorManifestPath, ct).ConfigureAwait(false);

        OwnedFiles.LegislatorManifest baseManifest;
        try
        {
            baseManifest = OwnedFiles.Manifest(baseText);
        }
        catch (JsonException error)
        {
            // A base that does not parse ends every pull request, so the
            // problem says how it is fixed.
            return LegislatorOutcome.Failed(
                $"the legislator manifest '{LegislatorManifestPath}' at the base revision cannot be read: {error.Message}{BaseDoesNotParse}");
        }

        OwnedFiles.LegislatorManifest headManifest;
        try
        {
            headManifest = OwnedFiles.Manifest(headText);
        }
        catch (JsonException error)
        {
            return LegislatorOutcome.Failed(
                $"the legislator manifest '{LegislatorManifestPath}' at the head revision cannot be read: {error.Message}");
        }

        List<ChangedPath> hits = Hits(context, baseManifest, headManifest, reported);
        if (hits.Count is 0)
        {
            return LegislatorOutcome.None;
        }

        // A first install: the base has no manifest and the head has
        // one. Nothing was owned before the change, so the files it
        // touches are the files the legislator brings with it, and not
        // a hand edit (case 0010 R-062, spec C-8).
        if (baseText is null)
        {
            return InstallOutcome(headManifest.Version, hits);
        }

        return OwnedOutcome(baseManifest, headManifest, hits, context.Change.BaseSha);
    }

    // The outcome of a change that edits the files the legislator owns
    // without installing or upgrading it.
    //
    // A head that names no version is no upgrade: the manifest lost
    // its version or is gone, and the change edits the files the
    // legislator owns by hand. A base that names no version is no
    // upgrade either: the manifest was there before, and the change
    // edits the files it owns by hand. A version that does not parse
    // is no answer at all, and the run ends with a problem that fails closed (exit 2).
    private static LegislatorOutcome OwnedOutcome(
        OwnedFiles.LegislatorManifest baseManifest,
        OwnedFiles.LegislatorManifest headManifest,
        List<ChangedPath> hits,
        string baseSha)
    {
        bool? raise = headManifest.Version is null
            ? false
            : OwnedFiles.IsVersionRaise(baseManifest.Version, headManifest.Version);

        if (raise is null)
        {
            return LegislatorOutcome.Failed(VersionProblem(baseManifest.Version, headManifest.Version));
        }

        if (raise.Value)
        {
            return LegislatorOutcome.Signal(LegislatorSignal(
                $"a legislator upgrade to {headManifest.Version} changes {hits.Count.ToString(CultureInfo.InvariantCulture)} owned file(s)",
                hits));
        }

        List<Finding> findings = [];
        foreach (ChangedPath change in hits)
        {
            findings.Add(Finding(
                change,
                baseSha,
                $"{change.Path} is owned by the legislator ({LegislatorManifestPath} ownedFiles); a change outside a legislator upgrade edits it by hand"));
        }

        return new LegislatorOutcome(findings, [], Problem: null);
    }

    // The changed paths the legislator owns: the paths of the owned set
    // that the change touches, and that no release-please finding names
    // already.
    private static List<ChangedPath> Hits(
        RunContext context,
        OwnedFiles.LegislatorManifest baseManifest,
        OwnedFiles.LegislatorManifest headManifest,
        HashSet<string> reported)
    {
        HashSet<string> owned = new(baseManifest.OwnedFiles, StringComparer.Ordinal);
        foreach (string path in headManifest.OwnedFiles)
        {
            owned.Add(path);
        }

        List<ChangedPath> hits = [];
        foreach (ChangedPath change in context.Change.ChangedPaths)
        {
            if (owned.Contains(change.Path) && !reported.Contains(change.Path))
            {
                hits.Add(change);
            }
        }

        return hits;
    }

    // The signal of a legislator upgrade or install: the change raises
    // the version of the legislator or brings it, and edits the files
    // it owns. The message says which of the two it is.
    private static AdvisorySignal LegislatorSignal(string message, List<ChangedPath> hits)
    {
        string paths = string.Join(", ", hits.Select(static change => change.Path));
        return new AdvisorySignal(
            Kind: LegislatorUpgradeKind,
            Path: LegislatorManifestPath,
            Line: 0,
            Message: message,
            Detail: paths);
    }

    // The outcome of a legislator install: the manifest of the head
    // names the version the legislator is installed at, and the files
    // the change touches are a signal and not findings.
    //
    // A manifest that names no version, or one that names a version
    // that does not parse, is no answer at all: the run ends with a
    // problem that fails closed (exit 2).
    private static LegislatorOutcome InstallOutcome(string? version, List<ChangedPath> hits)
    {
        if (version is null)
        {
            return LegislatorOutcome.Failed(
                $"the legislator manifest '{LegislatorManifestPath}' at the head names no version; a legislator install needs one");
        }

        if (!OwnedFiles.IsVersion(version))
        {
            return LegislatorOutcome.Failed($"the legislator version '{version}' at the head does not parse as a version");
        }

        return LegislatorOutcome.Signal(LegislatorSignal(
            $"a legislator install at {version} adds {hits.Count.ToString(CultureInfo.InvariantCulture)} owned file(s)",
            hits));
    }

    // The message of the problem of a version that does not parse: the
    // text of the version, and the revision it stands in.
    private static string VersionProblem(string? baseVersion, string? headVersion)
    {
        if (headVersion is not null && !OwnedFiles.IsVersion(headVersion))
        {
            return $"the legislator version '{headVersion}' at the head does not parse as a version";
        }

        if (baseVersion is not null && !OwnedFiles.IsVersion(baseVersion))
        {
            // A base that does not parse ends every pull request, so the
            // problem says how it is fixed.
            return $"the legislator version '{baseVersion}' at the base does not parse as a version{BaseDoesNotParse}";
        }

        return "the legislator version does not parse as a version";
    }

    // Whether the file changes a `<Version>` element: the `<Version>`
    // elements of the base and of the head differ.
    private static bool VersionChanged(string baseText, string headText)
    {
        IReadOnlyList<string> baseValues = OwnedFiles.VersionValues(baseText);
        IReadOnlyList<string> headValues = OwnedFiles.VersionValues(headText);
        return !baseValues.SequenceEqual(headValues, StringComparer.Ordinal);
    }

    private static bool IsVersionFile(string path)
    {
        return path.EndsWith(".csproj", StringComparison.Ordinal)
            || path.EndsWith(".props", StringComparison.Ordinal)
            || path.EndsWith(".targets", StringComparison.Ordinal);
    }

    private static Finding Finding(ChangedPath change, string baseSha, string message)
    {
        string quotedPath = ShellQuote.Quote(change.Path);
        string restore = change.Status is 'A'
            ? $"git rm {quotedPath}"
            : $"git checkout {baseSha} -- {quotedPath}";
        string commit = ShellQuote.Quote($"chore: restore {change.Path}");
        return PathFinding.Create(RuleId, change.Path, message, $"{restore} && git commit -m {commit}");
    }

    // The paths release-please owns, split by how it owns them: a whole
    // file is written whole, a generic extra file on its annotated
    // lines only (case 0010 R-062, spec C-9). A glob is a pattern: it
    // owns the files it names.
    private sealed class OwnedPaths
    {
        private readonly HashSet<string> _wholeFiles = [with(StringComparer.Ordinal)];
        private readonly HashSet<string> _genericFiles = [with(StringComparer.Ordinal)];
        private readonly List<string> _wholeGlobs = [];
        private readonly List<string> _genericGlobs = [];

        public void Add(OwnedFiles.ReleasePleaseOwned owned)
        {
            foreach (string path in owned.WholeFiles)
            {
                _wholeFiles.Add(path);
            }

            foreach (string path in owned.GenericFiles)
            {
                _genericFiles.Add(path);
            }

            _wholeGlobs.AddRange(owned.WholeGlobs);
            _genericGlobs.AddRange(owned.GenericGlobs);
        }

        // Whether release-please writes the path whole: it is a whole
        // file, or a glob names it.
        public bool IsWholeFile(string path)
            => _wholeFiles.Contains(path) || Matches(_wholeGlobs, path);

        // Whether release-please writes the path on its annotated lines
        // only: it is a generic file, or a glob names it.
        public bool IsGenericFile(string path)
            => _genericFiles.Contains(path) || Matches(_genericGlobs, path);

        private static bool Matches(List<string> globs, string path)
        {
            foreach (string glob in globs)
            {
                if (PathGlob.IsMatch(glob, path))
                {
                    return true;
                }
            }

            return false;
        }
    }

    // The outcome of the legislator part: the findings, the signals and
    // the problem that ends the run.
    private readonly record struct LegislatorOutcome(
        IReadOnlyList<Finding> Findings,
        IReadOnlyList<AdvisorySignal> Advisory,
        string? Problem)
    {
        // The outcome of a legislator part that found nothing.
        public static LegislatorOutcome None => new([], [], Problem: null);

        // The outcome of a legislator part that could not answer: the
        // problem ends the run and fails closed (exit 2).
        public static LegislatorOutcome Failed(string message) => new([], [], message);

        // The outcome of a legislator upgrade: the hits are a signal.
        public static LegislatorOutcome Signal(AdvisorySignal signal) => new([], [signal], Problem: null);
    }
}
