namespace Sy11a.Deps.Rules;

// One target framework of one project (case 0011 R-062): the
// project's path, the moniker exactly as the project file wrote it
// (`net8.0-windows` — the message quotes it back), and the file and
// line where the value was written, which is where the finding
// points: the place to move the project off the channel. A record,
// because the input is data with value equality.
internal sealed record TfmInput(string ProjectPath, string Moniker, string File, int Line);
