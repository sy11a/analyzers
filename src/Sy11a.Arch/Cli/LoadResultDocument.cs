namespace Sy11a.Arch.Cli;

// A document, additional document or analyzer config document (#1369 S2b):
// its path (an index into the path table) and its folders as the project
// shows them.
internal sealed record LoadResultDocument(int Path, IReadOnlyList<string> Folders);
