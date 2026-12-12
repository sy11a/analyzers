namespace Sy11a.Docs.Rules;

// A start set: the files it holds with their sizes, the entry file it
// was loaded from and the file its finding names when it has no entry
// file.
internal sealed record StartSet(string? Entry, string? Fallback, IReadOnlyDictionary<string, int> Files);
