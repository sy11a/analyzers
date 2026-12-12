namespace Sy11a.Gate;

// The words a read-only root's refusal names: the root ("the trusted
// dotnet's directory") and what its read-only bind keeps ("the SDK").
internal sealed record ReadOnlyRootWords(string Root, string Kept);
