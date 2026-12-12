namespace Sy11a.Deps.Inputs;

// One `Exec` task call inside a `Target` whose `Command` names a
// build (issue #993, R-f of the review 2026-10-30) or
// carries an expansion token — `$(`, `@(`, `%(`, review r45, M1: the
// executed command is not the text the attribute carries, so an
// unreadable `Command` refuses without being read — a command
// that mentions `TargetFramework`, a framework switch (` -f `,
// `--framework`) or a build driver (`dotnet build`, `dotnet msbuild`,
// `msbuild`) may pass a `-p:` switch the gate never sees and build any
// project under any framework — arbitrary command line where the gate
// reads XML — so it is collected as its own stray kind for the walks
// to refuse wherever it sits. The record carries the raw `Command`
// text as written and the element's place in the file and in the
// evaluation order. A record, because the document is data with value
// equality, and the walks refuse the first of the list whole.
internal sealed record MsBuildExec(
    string Command,
    string Path,
    int Line,
    int Order);
