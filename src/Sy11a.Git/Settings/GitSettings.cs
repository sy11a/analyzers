using Sy11a.Gate;
using Sy11a.Gate.Settings;

namespace Sy11a.Git.Settings;

// The 'git' section of the repository-owned settings file (case 0010 R-020).
// The section declares the keys the gate reads, their defaults and the
// ceiling of the one number a repository may move. The shared loader reads
// the file against this declaration, so a typo is a problem of the file and
// not a value the gate ignores.
internal static class GitSettings
{
    // The name of the section in the settings file.
    public const string SectionName = "git";

    // The id of the problem a settings file with a problem ends the run
    // with (exit 2).
    public const string ProblemId = "SY-SETTINGS";

    // The keys of the section, as the file writes them. The two objects
    // are whole: the file gives them whole or not at all.
    public const string DialectKey = "dialect";
    public const string SquashOnlyKey = "squashOnly";
    public const string SplitCodeAndTextKey = "splitCodeAndText";
    public const string SplitCodeAndTextCodeKey = "splitCodeAndText.code";
    public const string SplitCodeAndTextTextKey = "splitCodeAndText.text";
    public const string LocalOnlyFilesKey = "localOnlyFiles";
    public const string GeneratedDirsKey = "generatedDirs";
    public const string ReleasePleaseKey = "releasePlease";
    public const string GateSignalsKey = "gateSignals";
    public const string GateSignalsCatalogKey = "gateSignals.catalog";
    public const string GateSignalsGlobalConfigKey = "gateSignals.globalconfig";
    public const string GateSignalsRuleKindsKey = "gateSignals.ruleKinds";
    public const string LargeBlobBytesKey = "largeBlobBytes";

    // The two files release-please reads its config from: the repository
    // has a release-please config when it holds one of them.
    public const string ReleasePleaseConfigPath = ".release-please/config.json";
    public const string ReleasePleaseRootConfigPath = "release-please-config.json";

    // The name of the conventional dialect (R-020): the grammar of R-030.
    public const string ConventionalDialect = "conventional";

    // The name of the backlog dialect (R-020): the grammar of R-031.
    public const string BacklogDialect = "backlog";

    // The section, with the keys the specification names. The order
    // is the order of the report: the deviations of a repository stand in
    // the order of the declaration. The labels are short and plain, because
    // the report header shows them.
    //
    // The rule-kinds file is an optional member of the gateSignals object:
    // a repository without a rule-kinds file still gives gateSignals whole
    // as { catalog, globalconfig } (spec C-6).
    public static SettingsSection Section { get; } = new(
        SectionName,
        [
            new ChoiceSetting(DialectKey, "dialect", [ConventionalDialect, BacklogDialect], ConventionalDialect),
            new BoolSetting(SquashOnlyKey, "squash only", defaultValue: false),
            new StringListSetting(SplitCodeAndTextCodeKey, "split code and text (code)", entriesArePaths: false),
            new StringListSetting(SplitCodeAndTextTextKey, "split code and text (text)", entriesArePaths: false),
            new StringListSetting(LocalOnlyFilesKey, "local only files", entriesArePaths: false),
            new StringListSetting(GeneratedDirsKey, "generated dirs", entriesArePaths: false),
            new BoolSetting(ReleasePleaseKey, "release please", defaultValue: null),
            new PathSetting(GateSignalsCatalogKey, "gate signals (catalog)", mustExist: true),
            new StringListSetting(GateSignalsGlobalConfigKey, "gate signals (globalconfig)", entriesArePaths: true),
            new PathSetting(GateSignalsRuleKindsKey, "gate signals (rule kinds)", mustExist: true),
            new IntSetting(LargeBlobBytesKey, "large blob", "bytes", defaultValue: 1_048_576, min: 262_144, max: 10_485_760),
        ],
        [SplitCodeAndTextKey, GateSignalsKey],
        [GateSignalsRuleKindsKey]);

    // The settings of the repository and the effective value of the
    // releasePlease setting.
    //
    // The file is read through the shared loader, and a file with a
    // problem ends the run (exit 2): a typo must never loosen a setting
    // silently (decision 0010). The releasePlease setting is auto when the
    // file does not name it: the repository has a release-please config or
    // it has none, and the gate reads that from the same view of the
    // repository (R-020).
    //
    // The view is the caller's: the gate reads the settings of the commit
    // under check, so the file that governs the check is the file of that
    // commit and not a file of the working tree (R-020).
    public static GitSettingsLoad Load(ISettingsRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);

        SettingsLoadResult result = SettingsLoader.Load(repository, Section);
        if (result.Settings is not { } settings)
        {
            return Failed(SettingsProblems.Message(result.Errors));
        }

        bool configExists = HasReleasePleaseConfig(repository);
        bool? given = settings.GetBool(ReleasePleaseKey);
        if (given is false && configExists)
        {
            return Failed(
                $"the repository holds a release-please config, so the setting 'git.{ReleasePleaseKey}' cannot be false (R-020).");
        }

        string? problem = ListProblem(repository, settings);
        return problem is null
            ? GitSettingsLoad.Loaded(settings, given ?? configExists)
            : Failed(problem);
    }

    // The problem of a list setting the file wrote that cannot work: the
    // code or the text list of splitCodeAndText that is empty (the rule
    // would call every path unclassified), and a gateSignals globalconfig
    // path that is not there at the head (the gate reads the signals of a
    // stricter gate from those files). Both name the key path (R-020).
    private static string? ListProblem(ISettingsRepository repository, GateSettings settings)
    {
        foreach (string key in new[] { SplitCodeAndTextCodeKey, SplitCodeAndTextTextKey })
        {
            if (settings.IsSet(key) && settings.GetStrings(key).Count is 0)
            {
                return $"the setting '{SectionName}.{key}' is an empty list; name at least one glob, or omit 'splitCodeAndText' (R-020).";
            }
        }

        foreach (string path in settings.GetStrings(GateSignalsGlobalConfigKey))
        {
            if (!repository.Exists(path))
            {
                return $"the setting '{SectionName}.{GateSignalsGlobalConfigKey}' names '{path}', which is not a file at the head revision (R-020).";
            }
        }

        return GeneratedDirsProblem(settings);
    }

    // The problem of a generatedDirs entry that is no directory name: the
    // set compares one part of a path with it, so an entry that is empty,
    // `.` or `..`, holds a separator, starts or ends with white space, or
    // holds a glob character would never match, or match what it does not
    // mean, and the rules would pass silently (R-020).
    private static string? GeneratedDirsProblem(GateSettings settings)
    {
        foreach (string name in settings.GetStrings(GeneratedDirsKey))
        {
            if (!IsDirectoryName(name))
            {
                return $"the setting '{SectionName}.{GeneratedDirsKey}' names '{name}', which is not a directory name (R-020).";
            }
        }

        return null;
    }

    // Whether the text is one plain directory name.
    private static bool IsDirectoryName(string name)
    {
        return name.Length > 0
            && name is not ("." or "..")
            && !char.IsWhiteSpace(name[0])
            && !char.IsWhiteSpace(name[^1])
            && name.IndexOfAny(['/', '\\', '*', '?', '[', ']', '{', '}', '!']) < 0;
    }

    // The repository has a release-please config when it holds one of the
    // two files release-please reads. The view of the repository answers,
    // so the gate asks the same question everywhere.
    private static bool HasReleasePleaseConfig(ISettingsRepository repository)
        => repository.Exists(ReleasePleaseConfigPath) || repository.Exists(ReleasePleaseRootConfigPath);

    // The load that ended with a problem: no settings and no release-please
    // value, because the run stops before either is used. The caller uses
    // it when the settings of the repository could not be read at all.
    public static GitSettingsLoad Failed(string message)
        => GitSettingsLoad.Failed(new ToolProblem(ProblemId, message));
}
