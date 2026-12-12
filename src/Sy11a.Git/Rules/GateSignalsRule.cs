using System.Globalization;
using System.Text.Json;
using Sy11a.Gate;
using Sy11a.Gate.Settings;
using Sy11a.Git.Inputs;
using Sy11a.Git.Settings;

namespace Sy11a.Git.Rules;

// SYG0106: a diff that makes the gate stricter, typed other than `feat`
// (case 0010 R-052, spec C-6).
//
// A rule added to the catalog, a default severity or decision raised in
// the catalog, a severity raised in a globalconfig, an exemption dropped
// from one and a rule that moves from advisory to blocking in the
// rule-kinds file make the gate stricter, and a stricter gate is a
// feature: the type of such a change is `feat` (G5; decision 0003). A
// loosening, such as switching a rule off, is a `fix`.
//
// The rule needs the text of the pull request (the title is in it) and the
// diff (the paths it changes). The signals live in the files the repository
// names in `git.gateSignals`: the catalog of the rules, the globalconfigs
// that hold the severities and the rule-kinds file that holds the effect of
// every rule. The rule reads each of them at the base and at the head of
// the change and compares the two.
//
// The files the rule reads are the ones the head names and the ones the
// base named: a pull request that drops a file from the settings and
// tightens that file in the same change is a stricter gate all the same,
// and it must not pass as a fix (#764, R-052).
//
// SYG0106 is not bot-exempt: R-012 names only the naming, attribution and
// generated-file rules. A dependency update that makes the gate stricter is
// typed `feat(deps)`.
internal sealed class GateSignalsRule : IGitRule
{
    private const string RuleId = "SYG0106";

    // The type of a change that makes the gate stricter (R-052).
    private const string FeatType = "feat";

    // The id of the problem of a signal file the gate cannot read: the
    // problem ends the run (exit 2), as a parse that failed ends it
    // (R-011). The catalog and the rule-kinds file are read the same way,
    // so they share the one id.
    private const string CatalogProblemId = "SYG-CATALOG";

    // The id of the problem of a gateSignals path that is not a file at
    // the head: the problem ends the run (exit 2), as a parse that failed
    // ends it (R-011).
    //
    // The id is `SYG-SETTINGS` and not the `SY-SETTINGS` of the loader:
    // the loader checks the settings file against the view of the
    // repository it reads, and this rule checks the paths the settings
    // name against the head revision of the change. The two problems are
    // not the same one.
    private const string SettingsProblemId = "SYG-SETTINGS";

    // The id of the problem of a git that cannot answer: the problem
    // ends the run (exit 2), as a parse that failed ends it (R-011).
    //
    // The id is the one the check command gives a git that failed
    // (SYG-GIT): a git that cannot read the repository is the same
    // failure of the tool, wherever it shows up.
    private const string GitProblemId = "SYG-GIT";

    // The most signals the message of a finding names: the rest is a
    // count.
    private const int MaxNamedSignals = 5;

    // The effects of a rule-kinds file the gate cannot read: none, as
    // the problem of the file ends the run (R-011).
    private static readonly IReadOnlyDictionary<string, RuleEffect> _noEffects =
        new Dictionary<string, RuleEffect>(StringComparer.Ordinal);

    public RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "a stricter gate not typed feat",
        FullDescription: null,
        HelpUri: null,
        Why: "a rule added to the catalog, a raised catalog or globalconfig severity, a dropped exemption or a rule that moves from warn to block makes the gate stricter, and a stricter gate is a feature (case 0010 G5, decision 0003): #606 typed fail-closed hardening fix",
        Do: "type it feat",
        Not: "do not split the stricter rule into a fix and a later feat");

    public RuleInputs Needs => RuleInputs.PullRequestText | RuleInputs.Diff;

    public async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
    {
        Dialects.ConventionalTitleParts? parts = TypeRules.Parts(context);
        IReadOnlyList<ChangedPath> changed = context.Change.ChangedPaths;

        // A change typed `feat` is the type a stricter gate takes, so the
        // rule has nothing to say (R-052).
        if (parts is { Type: FeatType })
        {
            return RuleOutcome.Clean;
        }

        IGitReader? git = context.Git;
        if (git is null)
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
            return await CheckWithGitAsync(git, context, parts, changed, ct).ConfigureAwait(false);
        }
        catch (GitReadException error)
        {
            return GitProblemOutcome(error);
        }
    }

    // The check of the rule, with the reader of the repository at hand:
    // the body of the check, which needs git to read the signals of a
    // stricter gate (R-052).
    //
    // The git it reads with may fail, and the failure is caught by the
    // caller, which turns it into a problem of the run (R-011).
    private static async Task<RuleOutcome> CheckWithGitAsync(
        IGitReader git,
        RunContext context,
        Dialects.ConventionalTitleParts? parts,
        IReadOnlyList<ChangedPath> changed,
        CancellationToken ct)
    {
        // The files the rule checks are the ones the head names and the
        // ones the base named. A pull request that drops a file from
        // `git.gateSignals` and tightens that file in the same change must
        // not pass as a fix (#764, R-052).
        SignalFiles head = FilesOf(context.Settings);
        BaseFiles baseFiles = await BaseFilesOfAsync(context, ct).ConfigureAwait(false);
        if (baseFiles.Problem is { } baseProblem)
        {
            return GitProblemOutcome(baseProblem);
        }

        SignalFiles baseSignals = baseFiles.Files;
        if (head.IsEmpty && baseSignals.IsEmpty)
        {
            return RuleOutcome.Clean;
        }

        SignalTexts texts = await SignalTextsAsync(git, context, ct).ConfigureAwait(false);

        string? settingsProblem = SignalFilePairing.SettingsProblem(head, changed, texts);
        if (settingsProblem is not null)
        {
            return RuleOutcome.ProblemOf(SettingsProblemId, settingsProblem);
        }

        if (parts is null || changed.Count is 0)
        {
            return RuleOutcome.Clean;
        }

        List<string> signals = [];
        string? problem = await CollectSignalsAsync(
            texts,
            head,
            baseSignals,
            changed,
            signals,
            ct).ConfigureAwait(false);
        if (problem is not null)
        {
            return RuleOutcome.ProblemOf(CatalogProblemId, problem);
        }

        if (signals.Count is 0)
        {
            return RuleOutcome.Clean;
        }

        return FindingOutcome(context, parts, signals);
    }

    // The texts of the signal files, read once per run: the paths the
    // head holds are listed once, and every text is read once and kept.
    private static async Task<SignalTexts> SignalTextsAsync(
        IGitReader git,
        RunContext context,
        CancellationToken ct)
    {
        IReadOnlyList<string> headFiles = await git.ListFilesAtAsync(context.Change.HeadSha, ct).ConfigureAwait(false);

        // The paths the head holds: a path that is gone at the head is
        // not read (#780).
        HashSet<string> headPaths = new(headFiles, StringComparer.Ordinal);

        return new SignalTexts(git, context.Change.BaseSha, context.Change.HeadSha, headPaths);
    }

    // The files the settings name in `git.gateSignals`: the catalog of
    // the rules, the globalconfigs that hold the severities and the
    // rule-kinds file that holds the effect of every rule. The paths are
    // the ones of the repository, without the root prefix a settings path
    // may carry (`./x` and `/x` name `x`).
    //
    // The settings of the head and the settings of the base are read the
    // same way, so the files of the base are the files the base named
    // (#764, R-052).
    private static SignalFiles FilesOf(GateSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string? catalog = settings.GetPath(GitSettings.GateSignalsCatalogKey);
        IReadOnlyList<string> globalConfigs = settings.GetStrings(GitSettings.GateSignalsGlobalConfigKey);
        List<string> configs = [];
        foreach (string globalConfig in globalConfigs)
        {
            configs.Add(PathGlob.FromRoot(globalConfig));
        }

        List<string> catalogs = [];
        if (catalog is not null)
        {
            catalogs.Add(PathGlob.FromRoot(catalog));
        }

        string? ruleKinds = settings.GetPath(GitSettings.GateSignalsRuleKindsKey);
        List<string> ruleKindFiles = [];
        if (ruleKinds is not null)
        {
            ruleKindFiles.Add(PathGlob.FromRoot(ruleKinds));
        }

        return new SignalFiles(catalogs, configs, ruleKindFiles);
    }

    // The files the base names in `git.gateSignals`: the settings of the
    // base revision, read through the shared view of that revision. The
    // base's tree is listed once and the settings file is read from that
    // listing.
    //
    // When `SettingsFile.FileName` is not among the changed paths, the
    // base's `gateSignals` list is the head's. The base then names no file
    // that the head does not name, so this returns `SignalFiles.None`
    // without reading git.
    //
    // The base is not the change under review: a base that holds no
    // settings file, and a settings file that does not load, name no file
    // at all, and the rule then reads the files of the head alone (#764).
    //
    // A git that cannot read the base is the problem of the run (SYG-GIT),
    // as it was when the view of the base read it itself.
    private static async Task<BaseFiles> BaseFilesOfAsync(
        RunContext context,
        CancellationToken ct)
    {
        if (!context.Change.ChangedPaths.Any(static change => change.Path == SettingsFile.FileName))
        {
            return BaseFiles.None;
        }

        HeadTreeSettingsResult read = await HeadTreeSettingsRepository
            .ReadAsync(context.RepositoryRoot, context.Change.BaseSha, ct)
            .ConfigureAwait(false);
        if (read.HasProblem)
        {
            return BaseFiles.Failed(read.Problem);
        }

        SettingsLoadResult load = SettingsLoader.Load(read.Repository, GitSettings.Section);
        if (load.Settings is not { } settings)
        {
            return BaseFiles.None;
        }

        return BaseFiles.Read(FilesOf(settings));
    }

    // The signals of the diff: the rules the catalog adds, the severities
    // the catalog raises, the rules that move from advisory to blocking in
    // the rule-kinds file and the severities the globalconfigs raise. The
    // problem is the message of a signal file the gate cannot read, and
    // null when there is none.
    //
    // The files are the ones of the head and the ones of the base: a file
    // the head does not name any more is read like any other, and its
    // exemptions count as dropped when the head deleted it (#764, R-052).
    // A file the two revisions name at different paths is read as one
    // file, at its base path and at its head path (#764, R-052).
    private static async Task<string?> CollectSignalsAsync(
        SignalTexts texts,
        SignalFiles head,
        SignalFiles baseFiles,
        IReadOnlyList<ChangedPath> changed,
        List<string> signals,
        CancellationToken ct)
    {
        // The signals of the catalog: the rules the head adds, and the
        // default severities and decisions it raises for rules the base
        // holds (R-052, spec C-6). The pair names the base path and the
        // head path of the catalog, so a renamed catalog is compared as
        // one file (#764, R-052). A catalog that is not there at a
        // revision holds no rules there, and a catalog the gate cannot
        // read ends the run (R-011).
        string? catalogProblem = await CollectPairedSignalsAsync(
            texts,
            head.Catalogs,
            baseFiles.Catalogs,
            changed,
            signals,
            static (text, path, revision) => ParseCatalogRules(text, path, revision),
            static (baseRules, headRules) => CatalogSignals.CatalogRuleSignals(baseRules, headRules),
            ct).ConfigureAwait(false);
        if (catalogProblem is not null)
        {
            return catalogProblem;
        }

        // The rule-kinds file: a rule that blocks at the head and only
        // warned at the base makes the gate stricter (R-052, spec C-6).
        // Each revision is parsed on its own, so that the problem names
        // the revision the gate cannot read: the base is parsed before
        // the head, and a base the gate cannot read is the one the
        // problem names (R-011).
        string? ruleKindsProblem = await CollectPairedSignalsAsync(
            texts,
            head.RuleKinds,
            baseFiles.RuleKinds,
            changed,
            signals,
            static (text, path, revision) => ParseRuleEffects(text, path, revision),
            static (baseEffects, headEffects) => RuleKindsSignals.Compare(baseEffects, headEffects),
            ct).ConfigureAwait(false);
        if (ruleKindsProblem is not null)
        {
            return ruleKindsProblem;
        }

        await CollectGlobalConfigSignalsAsync(
            texts,
            head,
            baseFiles,
            changed,
            signals,
            ct).ConfigureAwait(false);

        return null;
    }

    // The signals of the files of one kind: the files of the head are
    // paired with the files of the base (SignalFilePairing), and every
    // pair is compared by the parse and the compare the caller passes.
    // The first problem ends the walk, and otherwise the signals of the
    // files are added in the order of the files (R-052).
    private static async Task<string?> CollectPairedSignalsAsync<T>(
        SignalTexts texts,
        IReadOnlyList<string> headPaths,
        IReadOnlyList<string> basePaths,
        IReadOnlyList<ChangedPath> changed,
        List<string> signals,
        Func<string?, string, string, (T Value, string? Problem)> parse,
        Func<T, T, IReadOnlyList<string>> compare,
        CancellationToken ct)
    {
        IReadOnlyList<SignalFile> files = await SignalFilePairing.CheckedFilesAsync(
            texts,
            headPaths,
            basePaths,
            changed,
            ct).ConfigureAwait(false);
        foreach (SignalFile file in files)
        {
            (IReadOnlyList<string> fileSignals, string? problem) =
                await ComparePairAsync(texts, file, parse, compare, ct).ConfigureAwait(false);
            if (problem is not null)
            {
                return problem;
            }

            signals.AddRange(fileSignals);
        }

        return null;
    }

    // The signals of the globalconfigs: the severities they raise and
    // the exemptions they drop.
    //
    // The keys the signals name are collected in one set, so that a key
    // is one signal over all the configured globalconfigs: the first
    // file of the configured order names it (R-052).
    //
    // Whether every rule is at error comes from `EveryRuleIsErrorAsync`.
    //
    // The texts of the globalconfigs at the head and at the base come
    // from the texts of the run.
    private static async Task CollectGlobalConfigSignalsAsync(
        SignalTexts texts,
        SignalFiles head,
        SignalFiles baseFiles,
        IReadOnlyList<ChangedPath> changed,
        List<string> signals,
        CancellationToken ct)
    {
        HashSet<string> reported = [with(StringComparer.OrdinalIgnoreCase)];

        bool everyRuleIsError = await EveryRuleIsErrorAsync(
            texts,
            head.GlobalConfigs,
            baseFiles.GlobalConfigs,
            ct).ConfigureAwait(false);

        IReadOnlyList<SignalFile> globalConfigs = await SignalFilePairing.CheckedFilesAsync(
            texts,
            head.GlobalConfigs,
            baseFiles.GlobalConfigs,
            changed,
            ct).ConfigureAwait(false);
        foreach (SignalFile globalConfig in globalConfigs)
        {
            signals.AddRange(await GlobalConfigSignalsAsync(
                texts,
                globalConfig,
                reported,
                everyRuleIsError,
                ct).ConfigureAwait(false));
        }
    }

    // Whether the head gives every rule the severity `error`: the key
    // `dotnet_analyzer_diagnostic.severity` is at `error` in one of the
    // globalconfigs of the head. A file that holds no such key says
    // nothing, and a file that is gone at the head says nothing either
    // (R-052).
    //
    // The gate fails closed: Roslyn does not let a later globalconfig
    // win. Two globalconfigs at the same `global_level` that set the
    // same key conflict, and the precedence comes from `global_level`,
    // which the gate does not read and cannot resolve. The gate
    // therefore takes the strictest severity it sees: when any
    // globalconfig of the head sets the key at `error`, every rule runs
    // at `error`. A looser reading would let a gate pass that Roslyn
    // blocks, and a gate that lets that pass is the one failure the
    // gate must not make (R-052).
    //
    // The key is read over the globalconfigs the head configures and
    // over the ones the base configured: a file the head settings drop
    // from `gateSignals` but keep in the tree is still in the build, and
    // the severity it holds is the severity of every rule (#780). Each
    // of those paths that the head holds is read at the head; a path that
    // is gone at the head is not read and says nothing (#780).
    private static async Task<bool> EveryRuleIsErrorAsync(
        SignalTexts texts,
        IReadOnlyList<string> globalConfigs,
        IReadOnlyList<string> baseGlobalConfigs,
        CancellationToken ct)
    {
        foreach (string globalConfig in globalConfigs.Concat(baseGlobalConfigs))
        {
            // A path that is gone at the head is not read: the file is
            // not there, and it says nothing (#780).
            if (!texts.HeadHas(globalConfig))
            {
                continue;
            }

            string? text = await texts.TextAsync(SignalSide.Head, globalConfig, ct).ConfigureAwait(false);
            if (text is null)
            {
                continue;
            }

            string? severity = GateSignals.EveryRuleSeverity(GateSignals.Severities(text));
            if (severity is null)
            {
                continue;
            }

            if (GateSignals.Rank(severity) == GateSignals.ErrorRank)
            {
                // The key at `error` in any globalconfig of the head is
                // an error for every rule.
                return true;
            }
        }

        return false;
    }

    // The effects of a rule-kinds file at one revision, or the problem of
    // a file the gate cannot read: a text that is no JSON and a text
    // whose entries the reader refuses are the same problem (R-011). A
    // file that is not there at that revision holds no entries.
    //
    // The reader of the rule-kinds file turns every refusal into an
    // InvalidDataException, the JSON error included, so that is the one
    // failure the rule catches.
    private static (IReadOnlyDictionary<string, RuleEffect> Effects, string? Problem) ParseRuleEffects(
        string? text,
        string path,
        string revision)
    {
        return ParseRevision<IReadOnlyDictionary<string, RuleEffect>, InvalidDataException>(
            text,
            path,
            revision,
            static file => RuleKindsSignals.EffectsOf(file),
            _noEffects,
            static (file, at, error) => RuleKindsProblem(file, at, error));
    }

    // The value of a text at one revision, or the problem of a file the
    // gate cannot read: the reader refuses a text that is no JSON, or one
    // whose entries it refuses, and the refusal is the problem (R-011). A
    // file that is not there at that revision holds no entries.
    //
    // The catalog and the rule-kinds file are read the same way, so they
    // share this shape: each reader refuses in its own exception type,
    // and the problem names the path and the revision.
    private static (T Value, string? Problem) ParseRevision<T, TError>(
        string? text,
        string path,
        string revision,
        Func<string, T> parse,
        T empty,
        Func<string, string, TError, string> problem)
        where TError : Exception
    {
        if (text is null)
        {
            return (empty, null);
        }

        try
        {
            return (parse(text), null);
        }
        catch (TError error)
        {
            return (empty, problem(path, revision, error));
        }
    }

    // The finding of a stricter gate under a type that is no `feat`: the
    // signals the diff makes, and the title with the type `feat` (R-052).
    private static RuleOutcome FindingOutcome(
        RunContext context,
        Dialects.ConventionalTitleParts parts,
        IReadOnlyList<string> signals)
    {
        PullRequestText pullRequest = context.Change.PullRequest!;
        string message =
            $"the title is typed {parts.Type} but the diff makes the gate stricter: {Signals(signals)}; the type is {FeatType}";
        Finding finding = MessageFinding.Title(
            RuleId,
            pullRequest,
            message,
            Dialects.WithType(parts, FeatType));

        return new RuleOutcome([finding], [], GitHubUnavailable: null);
    }

    // The signals of a file the gate reads at the base and at the head
    // and compares: the parse of a revision and the comparison of the two
    // are the steps that differ between the catalog and the rule-kinds
    // file. The base is parsed before the head, so that the problem names
    // the revision the gate cannot read (R-011).
    private static async Task<(IReadOnlyList<string> Signals, string? Problem)> ComparePairAsync<T>(
        SignalTexts texts,
        SignalFile file,
        Func<string?, string, string, (T Value, string? Problem)> parse,
        Func<T, T, IReadOnlyList<string>> compare,
        CancellationToken ct)
    {
        (string? baseText, string? headText) = await ReadBothAsync(texts, file, ct).ConfigureAwait(false);

        (T baseValue, string? baseProblem) = parse(baseText, file.BasePath ?? file.HeadPath, "base");
        if (baseProblem is not null)
        {
            return ([], baseProblem);
        }

        (T headValue, string? headProblem) = parse(headText, file.HeadPath, "head");
        if (headProblem is not null)
        {
            return ([], headProblem);
        }

        return (compare(baseValue, headValue), null);
    }

    // The texts of a file at the base and at the head of the change.
    // The pair names the path at each revision. A null base path means
    // that the base of the file is unknown, and the revision holds no
    // text for it (#764, R-052).
    private static async Task<(string? Base, string? Head)> ReadBothAsync(
        SignalTexts texts,
        SignalFile file,
        CancellationToken ct)
    {
        string? baseText = file.BasePath is { } basePath
            ? await texts.TextAsync(SignalSide.Base, basePath, ct).ConfigureAwait(false)
            : null;
        string? headText = await texts.TextAsync(SignalSide.Head, file.HeadPath, ct).ConfigureAwait(false);
        return (baseText, headText);
    }

    // The rules of the catalog at one revision, or the problem of a
    // catalog the gate cannot read: a text that is no JSON, or a JSON
    // with no `rules` array (R-011).
    private static (IReadOnlyList<GateSignals.CatalogRule> Rules, string? Problem) ParseCatalogRules(
        string? text,
        string path,
        string revision)
    {
        return ParseRevision<IReadOnlyList<GateSignals.CatalogRule>, JsonException>(
            text,
            path,
            revision,
            static file => GateSignals.CatalogRules(file),
            [],
            static (file, at, error) => CatalogProblem(file, at, error));
    }

    // The signals of a globalconfig: the texts of the file at the base
    // and at the head, read and compared. The pair names the base path
    // and the head path of the globalconfig, so a renamed globalconfig
    // is compared as one file (#764, R-052).
    //
    // The head and base texts come from the texts of the run.
    private static async Task<IReadOnlyList<string>> GlobalConfigSignalsAsync(
        SignalTexts texts,
        SignalFile file,
        HashSet<string> reported,
        bool everyRuleIsError,
        CancellationToken ct)
    {
        (string? baseText, string? headText) = await ReadBothAsync(texts, file, ct).ConfigureAwait(false);
        return GlobalConfigSignals.Compare(baseText, headText, reported, everyRuleIsError);
    }

    // The signals the message names: at most five of them, and the count
    // of the rest.
    private static string Signals(IReadOnlyList<string> signals)
    {
        int named = Math.Min(signals.Count, MaxNamedSignals);
        string list = string.Join(", ", signals.Take(named));
        if (signals.Count <= named)
        {
            return list;
        }

        int more = signals.Count - named;
        return list + " and " + more.ToString(CultureInfo.InvariantCulture) + " more";
    }

    // The problem of a catalog the gate cannot read: the path, the
    // revision and what the reader says. A catalog that is no JSON and a
    // catalog with no `rules` array are the same problem (R-011).
    private static string CatalogProblem(string path, string revision, JsonException error)
        => $"the gate catalog '{path}' is not valid JSON at the {revision} revision: {error.Message}";

    // The problem of a rule-kinds file the gate cannot read: the path, the
    // revision and what the reader says. A file that is no JSON and a file
    // whose entries the reader refuses are the same problem (R-011).
    private static string RuleKindsProblem(string path, string revision, InvalidDataException error)
        => $"the rule kinds file '{path}' cannot be read at the {revision} revision: {error.Message}";

    // The outcome of a rule whose git could not answer: the problem ends
    // the run (exit 2), as a parse that failed ends it (R-011). The
    // message names the rule and what the git said.
    private static RuleOutcome GitProblemOutcome(GitReadException error)
        => GitProblemOutcome(error.Message);

    // The same outcome, for a failure that crossed the boundary as data:
    // the message of the problem the reader gave.
    private static RuleOutcome GitProblemOutcome(string problem)
        => RuleOutcome.ProblemOf(GitProblemId, $"SYG0106 could not read the repository: {problem}");

    // The files the base names, or the problem that withheld them: the
    // settings of the base could not be read, so the rule could not
    // answer what the base named.
    private sealed record BaseFiles(SignalFiles Files, string? Problem)
    {
        // The base names no file: its settings were read and name none.
        public static BaseFiles None => new(SignalFiles.None, Problem: null);

        // The files the base names.
        public static BaseFiles Read(SignalFiles files) => new(files, Problem: null);

        // The files the base names could not be read: the problem says
        // what could not be read.
        public static BaseFiles Failed(string problem) => new(SignalFiles.None, problem);
    }
}
