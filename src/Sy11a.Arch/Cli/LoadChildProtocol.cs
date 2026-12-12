namespace Sy11a.Arch.Cli;

// The command line of the sandboxed load child (#1369 S2b, plan section
// 1.1): `<trusted dotnet> <tool dir>/Sy11a.Arch.dll __load --request
// <run>/load-request.json`, started by full path through BuildProcess,
// which appends its node-reuse switch to every dotnet child's arguments.
// The subcommand is hidden: Program dispatches it before the command line of
// the tool is parsed, so it is not a command a user is offered.
//
// The exit codes are the result's pairing (LoadResultReader): 0 with every
// target's Ok result written, 2 with the Failed result in the FIRST target's
// result file (a batch fails as one: the reason names the target). Any other
// exit, a missing result and an inconsistent pairing are SY-SANDBOX.
internal static class LoadChildProtocol
{
    public const string Subcommand = "__load";

    public const string RequestOption = "--request";

    // The switch BuildProcess appends; the child accepts it as the last
    // argument and nothing else.
    public const string NodeReuseSwitch = "-nodeReuse:false";

    public const int OkExit = 0;

    public const int FailedExit = 2;

    // A command line the child does not accept: neither 0 nor 2, so the
    // parent refuses it as SY-SANDBOX.
    public const int UsageExit = 64;
}
