namespace Sy11a.Test;

// One candidate row of the vacuity check (#1120): a test method the change
// touched, in a small or medium test project that reaches a touched
// production project. Base is null for a new method; otherwise it is the
// method's declaration at the base commit, whose BodyHash differs from the
// head's. Path and Project are the head file and its project key.
internal sealed record VacuityRow(
    string Key,
    string Path,
    string Project,
    TestMethodDeclaration Head,
    TestMethodDeclaration? Base);
