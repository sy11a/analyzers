namespace Sy11a.Deps.Inputs;

// The declared target frameworks of one project, or the one SYV-TFM
// problem that withholds them (case 0011 R-001): the gate fails closed,
// so a project whose frameworks cannot be read whole is one problem
// naming the project and the value, never a framework guessed from what
// did parse.
internal sealed record ProjectFrameworksResult(
    IReadOnlyList<DeclaredFramework> Frameworks,
    string? Problem)
{
    public static ProjectFrameworksResult Declared(IReadOnlyList<DeclaredFramework> frameworks)
        => new(frameworks, Problem: null);

    public static ProjectFrameworksResult Refused(string problem)
        => new([], problem);

    public bool IsRefused => Problem is not null;
}
