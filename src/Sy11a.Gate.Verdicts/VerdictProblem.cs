namespace Sy11a.Gate.Verdicts;

// One per-invocation failure `VerdictCompilations.BuildAsync` records (a
// Csc command line that did not parse, etc.) and that the lint turns into
// its own SY-EVIDENCE problems. Lint keeps the mapping one-to-one: the
// `Message` here is what becomes the ProfileProblem's message text so the
// profile report's wording matches today's byte-for-byte.
public sealed record VerdictProblem(string ProjectName, string TargetFramework, string Message);