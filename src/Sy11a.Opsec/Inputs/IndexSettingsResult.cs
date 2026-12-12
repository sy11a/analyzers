using System.Diagnostics.CodeAnalysis;

namespace Sy11a.Opsec.Inputs;

// The answer of building the settings view of the index: the view, or the
// problem that withheld it - the settings file of the index could not be
// read, on the reader's own words. The refusal crosses the boundary as
// data, and the caller reports it as the settings problem of the run
// (SY-SETTINGS, exit 2), like HeadTreeSettingsResult.
internal sealed record IndexSettingsResult(string? Problem, IndexSettingsView? Repository)
{
    // The view that was not read: what could not be read and why.
    internal static IndexSettingsResult Refused(string problem) => new(problem, Repository: null);

    // The view that was read: the settings file of the index, or its
    // absence, and the paths the index tracks.
    internal static IndexSettingsResult Read(IndexSettingsView repository)
        => new(Problem: null, repository);

    // The mark of a refusal; a view that was read carries no problem.
    [MemberNotNullWhen(true, nameof(Problem))]
    [MemberNotNullWhen(false, nameof(Repository))]
    internal bool HasProblem => Problem is not null;
}
