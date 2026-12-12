using System.Diagnostics.CodeAnalysis;
using Sy11a.Gate;
using Sy11a.Gate.Settings;

namespace Sy11a.Git.Settings;

// The outcome of reading the settings of a repository: either the settings
// of the 'git' section with the effective value of the releasePlease
// setting, or the problem that ended the reading. A file with a problem
// yields no settings at all (decision 0010), and settings never come with a
// problem: the two states are the only ones, and the constructor is private
// so that no caller can build a third.
internal sealed record GitSettingsLoad
{
    private GitSettingsLoad(GateSettings? settings, bool releasePlease, ToolProblem? problem)
    {
        Settings = settings;
        ReleasePlease = releasePlease;
        Problem = problem;
    }

    public GateSettings? Settings { get; }

    public bool ReleasePlease { get; }

    public ToolProblem? Problem { get; }

    // The load of a file that was read: the settings and the effective
    // value of the releasePlease setting.
    public static GitSettingsLoad Loaded(GateSettings settings, bool releasePlease)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new GitSettingsLoad(settings, releasePlease, problem: null);
    }

    // The load that ended with a problem: no settings and no release-please
    // value, because the run stops before either is used.
    public static GitSettingsLoad Failed(ToolProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        return new GitSettingsLoad(settings: null, releasePlease: false, problem);
    }

    // The one way to read the load: the settings when it succeeded, the
    // problem when it did not.
    public bool Succeeded([NotNullWhen(true)] out GateSettings? settings, [NotNullWhen(false)] out ToolProblem? problem)
    {
        settings = Settings;
        problem = Problem;
        return Settings is not null;
    }
}
