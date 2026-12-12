namespace Sy11a.Test.Cli;

// The per-project R-061 inputs, #456
internal sealed record UntestedInputs(int OwnCompileCount, IReadOnlySet<string> CountedReferences);