using System.Diagnostics.CodeAnalysis;

namespace Sy11a.Gate.Settings;

// The answer of reading the settings view of one commit: the view, or
// the problem that withheld it - the settings file of the commit could
// not be read, on the reader's own words. The refusal crosses the
// boundary as data, and the caller reports it as the settings problem
// of the run (SY-SETTINGS, exit 2).
public sealed record HeadTreeSettingsResult(string? Problem, HeadTreeSettingsRepository? Repository)
{
    // The view that was not read: what could not be read and why.
    public static HeadTreeSettingsResult Refused(string problem) => new(problem, Repository: null);

    // The view that was read: the settings file of the commit, or its
    // absence, and the paths the commit tracks.
    public static HeadTreeSettingsResult Read(HeadTreeSettingsRepository repository)
        => new(Problem: null, Repository: repository);

    // The mark of a refusal; a view that was read carries no problem.
    [MemberNotNullWhen(true, nameof(Problem))]
    [MemberNotNullWhen(false, nameof(Repository))]
    public bool HasProblem => Problem is not null;
}
