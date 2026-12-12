using Sy11a.Gate;
using Sy11a.Gate.Settings;

namespace Sy11a.Deps.Cli;

// The outcome of reading the settings of a repository: the settings of
// the 'deps' section, the exclude globs effective for the run, and
// the problem that ended the reading, when one did. A file with a problem
// yields no settings at all (decision 0010). Only `Ok` and `Failed`
// build one, so exactly one of the settings and the problem is ever
// set: the caller answers for the problem before it reads the
// settings, and never the other way round.
internal sealed record DepsSettingsLoad
{
    private DepsSettingsLoad(GateSettings? settings, IReadOnlyList<string> excludeProjects, ToolProblem? problem)
    {
        Settings = settings;
        ExcludeProjects = excludeProjects;
        Problem = problem;
    }

    // The settings of the 'deps' section, or null when the reading
    // ended with a problem.
    public GateSettings? Settings { get; }

    // The exclude globs effective for the run.
    public IReadOnlyList<string> ExcludeProjects { get; }

    // The problem that ended the reading, or null when the settings
    // were read.
    public ToolProblem? Problem { get; }

    // The load that succeeded: the settings and the exclude globs the
    // file moved away from the empty default.
    public static DepsSettingsLoad Ok(GateSettings settings, IReadOnlyList<string> excludeProjects)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(excludeProjects);
        return new(settings, excludeProjects, problem: null);
    }

    // The load that ended with a problem: no settings and no globs,
    // because the run stops before either is used.
    public static DepsSettingsLoad Failed(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return new(settings: null, [], new ToolProblem(DepsSettings.ProblemId, message));
    }
}
