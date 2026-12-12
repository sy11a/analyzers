namespace Sy11a.Arch.Cli;

// A document of a validated load result (#1369 S2b): the checked path (as
// spelled; its resolution lies under the allowed roots and is a regular
// file) and its folders.
internal sealed record ValidatedDocument(string Path, IReadOnlyList<string> Folders);
