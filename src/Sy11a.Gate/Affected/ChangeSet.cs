namespace Sy11a.Gate.Affected;

public sealed record ChangeSet(string BaseRef, string BaseSha, IReadOnlyList<string> ChangedFiles);
