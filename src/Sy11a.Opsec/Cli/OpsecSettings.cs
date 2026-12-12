using System.Globalization;
using Sy11a.Gate;
using Sy11a.Gate.Settings;
using Sy11a.Opsec.Inputs;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.Cli;

// The 'opsec' section of the repository-owned settings file (case 0013 R-030 to R-032),
// modelled on the 'git' section of the git gate and the 'deps' section of the deps gate:
// the section declares the keys the gate reads, and the shared loader reads the file
// against that declaration, so a typo is a problem of the file and not a value the gate
// ignores. The file is read through the view of the git index (IndexSettingsView) in both
// modes, so an untracked or ignored file of the working tree cannot change what the gate
// reads.
internal static class OpsecSettings
{
    // The name of the section in the settings file.
    public const string SectionName = "opsec";

    // The id of the problem a settings file with a problem ends the run with (R-031,
    // exit 2, strict reading per 0010).
    public const string ProblemId = "SY-SETTINGS";

    // The one key of v1 (R-030): the allowPaths entries.
    public const string AllowPathsKey = "allowPaths";

    // The rule ids an entry may name (R-031): only the shape rules SYO0002 and SYO0003.
    // SYO0001 - the protected list itself - can never be allowlisted (decision 0015), and
    // the message of an entry that tries says so.
    private const string ShapeRuleOne = "SYO0002";
    private const string ShapeRuleTwo = "SYO0003";
    private const string ListRule = "SYO0001";

    // The section, with the one key v1 holds. The list grows from an empty default, and
    // an entry never turns a finding off outright: it exempts the paths its glob matches
    // from the rules it lists and from nothing else - SYO0001 always runs (R-032,
    // decision 0015).
    public static SettingsSection Section { get; } = new(
        SectionName,
        [new AllowPathsSetting(AllowPathsKey, "allow paths")]);

    // The outcome of the load: the allowPaths entries the file gave, or the problem that
    // refused them - one of the two. A file with a problem yields no entries at all
    // (decision 0010), and the entries never come with a problem.
    internal sealed record Outcome(IReadOnlyList<SettingAllowPath>? Entries, ToolProblem? Problem);

    // The settings of the repository, read through the view of the index listing the run
    // already made (ScanLoad) and the run's one batched reader: a view that could not be
    // built is the settings' own problem, on the reader's own words.
    public static async Task<Outcome> LoadAsync(string repositoryRoot, IReadOnlyList<IndexEntry> index, BlobReader reader, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(reader);

        IndexSettingsResult view = await IndexSettingsView.CreateAsync(repositoryRoot, index, reader, ct).ConfigureAwait(false);
        return view.HasProblem
            ? Failed("the settings of the index could not be read: " + view.Problem)
            : Load(view.Repository);
    }

    // The settings of the repository through a view the caller holds: the shared loader
    // reads the section, and the rule ids the entries name are judged here, on the gate's
    // own table (R-031) - the reader holds the shape of an entry, and only the gate knows
    // its rules.
    public static Outcome Load(ISettingsRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);

        SettingsLoadResult result = SettingsLoader.Load(repository, Section);
        if (result.Settings is not { } settings)
        {
            return Failed(SettingsProblems.Message(result.Errors));
        }

        string? problem = RulesProblem(settings);
        return problem is null
            ? new Outcome(settings.GetAllowPaths(AllowPathsKey), Problem: null)
            : Failed(problem);
    }

    // The problem of the rule ids the entries name (R-031): `rules` may hold only SYO0002
    // and SYO0003. SYO0001, named in its own message, can never be allowlisted (decision
    // 0015); an unknown id is a typo that must never loosen the gate silently; and an
    // entry that names no rule at all exempts nothing, which is a mistake, not a choice.
    private static string? RulesProblem(GateSettings settings)
    {
        IReadOnlyList<SettingAllowPath> entries = settings.GetAllowPaths(AllowPathsKey);
        for (int i = 0; i < entries.Count; i++)
        {
            string name = SectionName + "." + AllowPathsKey + "[" + i.ToString(CultureInfo.InvariantCulture) + "].rules";
            SettingAllowPath entry = entries[i];
            if (entry.Rules.Count is 0)
            {
                return $"the setting '{name}' is empty; name at least one of {ShapeRuleOne}, {ShapeRuleTwo} (R-031).";
            }

            foreach (string rule in entry.Rules)
            {
                if (rule is ShapeRuleOne or ShapeRuleTwo)
                {
                    continue;
                }

                if (rule is ListRule)
                {
                    return $"the setting '{name}' names {ListRule}, which can never be allowlisted (decision 0015).";
                }

                return $"the setting '{name}' names '{rule}', which is no rule of the opsec gate; an entry may name {ShapeRuleOne} and {ShapeRuleTwo} only (R-031).";
            }
        }

        return null;
    }

    // The load that ended with a problem: no entries, and one problem whose message was
    // masked and neutralised when it was built - the words of the settings reader quote
    // the repository's own text (a glob, a rule id a file wrote), and no problem the run
    // carries may hold a protected fragment.
    private static Outcome Failed(string message)
        => new(Entries: null, new ToolProblem(ProblemId, ProtectedText.Detail(message)));
}
