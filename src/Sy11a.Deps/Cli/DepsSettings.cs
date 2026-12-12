using Sy11a.Deps.Inputs;
using Sy11a.Gate.Settings;

namespace Sy11a.Deps.Cli;

// The 'deps' section of the repository-owned settings file (case 0011,
// plan ruling "Excluded projects"). The section declares the keys the
// gate reads and their defaults; the shared loader reads the file
// against this declaration, so a typo is a problem of the file and not
// a value the gate ignores. The section lives with the command layer:
// architecture.yaml has no component of its own for it yet.
internal static class DepsSettings
{
    // The name of the section in the settings file.
    public const string SectionName = "deps";

    // The id of the problem a settings file with a problem ends the run
    // with (exit 2).
    public const string ProblemId = "SY-SETTINGS";

    // The keys of the section, as the file writes them. The one object
    // is whole: the file gives it whole or not at all, like Git's
    // object keys.
    public const string TfmKey = "tfm";
    public const string TfmExcludeProjectsKey = "tfm.excludeProjects";

    // The section, with the one key the ruling names: the path globs
    // that keep a tracked project out of SYV0022 — a project one of
    // them matches is not read, and the report lists it as a
    // not-checked line, so the setting never silences a project
    // quietly. The list grows from an empty default, so a repository
    // can tighten the gate's reach over its own fixtures and never
    // disable the rule (decision 0010).
    public static SettingsSection Section { get; } = new(
        SectionName,
        [new StringListSetting(TfmExcludeProjectsKey, "tfm exclude projects", entriesArePaths: false)],
        [TfmKey]);

    // The settings of the repository and the exclude globs the file
    // moved away from the empty default.
    //
    // The file is read through the shared loader against the view of
    // the head commit (`HeadTreeSettingsRepository`), and a file with a
    // problem ends the run (exit 2): a typo must never loosen a setting
    // silently (decision 0010). A repository without the file gets the
    // defaults — every tracked project is read.
    public static DepsSettingsLoad Load(ISettingsRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);

        SettingsLoadResult result = SettingsLoader.Load(repository, Section);
        return result.Settings is { } settings
            ? DepsSettingsLoad.Ok(settings, settings.GetStrings(TfmExcludeProjectsKey))
            : DepsSettingsLoad.Failed(SettingsProblems.Message(result.Errors));
    }

    // The settings of one head commit, the way both `check` and `scan`
    // read them: answered from the tree listing the run already made,
    // so the file that governs the run is the file of that commit
    // (decision 0010) — and a read or a file that refuses is the
    // settings' problem (SY-SETTINGS), on the loader's own words.
    public static async Task<DepsSettingsLoad> LoadHeadAsync(HeadCommit head, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(head);

        HeadTreeSettingsResult read = await HeadTreeSettingsRepository
            .ReadAsync(head.Root, head.Entries, ct)
            .ConfigureAwait(false);
        return read.HasProblem
            ? Failed("the settings of the head commit could not be read: " + read.Problem)
            : Load(read.Repository);
    }

    // The load that ended with a problem: the record's own factory
    // builds it. The caller uses it when the settings of the head
    // commit could not be read at all.
    public static DepsSettingsLoad Failed(string message) => DepsSettingsLoad.Failed(message);
}
