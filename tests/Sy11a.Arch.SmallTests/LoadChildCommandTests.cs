using Sy11a.Arch.Cli;
using Sy11a.Arch.Cli.Load.Child;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The hidden <c>__load</c> subcommand in this process (#1369 S2b, plan section 1.1), on the paths that end before MSBuild is
/// registered: a command line of any other shape is the usage exit 64 with one line on stderr; the request is read first; and a
/// load the child refuses before the workspace opens - no directory of the load exists, the solution cannot be read - writes the
/// Failed result into the first target's file and exits 2, which the parent's reader takes back as the child's failure. The
/// child's own process runs the plain tool, which coverage does not see; these rows run the same code in the test host. The
/// console is process wide, so the class shares the entry-point collection.
/// </summary>
[Collection(ProgramMainConsoleSerial.Name)]
public sealed class LoadChildCommandTests : IDisposable
{
    private const string Nonce = "00112233445566778899AABBCCDDEEFF";

    private const string Usage = "sy11a-arch: __load takes --request <file> only; it is the sandboxed load child, started by the tool itself (#1369)";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Run => Directory.CreateDirectory(_temp.Combine("run")).FullName;

    // Anything but `__load --request <absolute file>`, with the node-reuse switch BuildProcess appends as the only allowed
    // extra, is the usage exit: a missing or relative value, another option or subcommand, a swapped order, any other last
    // argument. Nothing is read or written.
    [Theory]
    [InlineData("")]
    [InlineData("__load")]
    [InlineData("__load --request")]
    [InlineData("__load --request load-request.json")]
    [InlineData("__load --input /tmp/load-request.json")]
    [InlineData("load --request /tmp/load-request.json")]
    [InlineData("__load /tmp/load-request.json --request")]
    [InlineData("__load --request /tmp/load-request.json --extra")]
    [InlineData("__load --request /tmp/load-request.json -nodeReuse:true")]
    [InlineData("__load --request /tmp/load-request.json -nodeReuse:false -nodeReuse:false")]
    public async Task ACommandLineOfAnotherShape_IsTheUsageExitWithOneLineAsync(string commandLine)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the rows' request path is a Unix absolute path");
        using ConsoleCapture console = new();

        int exit = await LoadChildCommand.RunAsync(commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries), Token);

        Assert.Equal(LoadChildProtocol.UsageExit, exit);
        Assert.Equal(Usage, console.Error.TrimEnd('\r', '\n'));
        Assert.Empty(console.Output);
    }

    // The request is the first thing the child reads: a request file that is not there stops the child with no result (the
    // parent refuses the missing answer as SY-SANDBOX).
    [Fact]
    public async Task AMissingRequest_StopsTheChildBeforeAnythingIsLoadedAsync()
    {
        string request = Path.Combine(Run, "load-request.json");

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await LoadChildCommand.RunAsync([LoadChildProtocol.Subcommand, LoadChildProtocol.RequestOption, request], Token));

        Assert.Equal($"the load request {request} is missing, a link or larger than 4194304 bytes (#1369)", refused.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Run));
    }

    // A target whose directory does not exist leaves the SDK query nothing to ask: the child writes the Failed result (SY-LOAD)
    // into the first target's file and exits 2 - also with the node-reuse switch as the last argument - and the parent's reader
    // takes it back as the child's failure. No MSBuild is registered on this path.
    [Fact]
    public async Task ALoadOfNoExistingDirectory_WritesTheFailedResultAndExitsTwoAsync()
    {
        string entry = _temp.Combine("gone", "App", "App.csproj");
        (string request, string result) = Request(entry);
        using ConsoleCapture console = new();

        int exit = await LoadChildCommand.RunAsync([LoadChildProtocol.Subcommand, LoadChildProtocol.RequestOption, request, LoadChildProtocol.NodeReuseSwitch], Token);

        Assert.Equal(LoadChildProtocol.FailedExit, exit);
        Assert.Empty(console.Error);
        LoadOutcome.Failed failure = ChildFailure(result, exit);
        Assert.Equal(LoadOutcome.LoadRuleId, failure.RuleId);
        Assert.Equal("the load names no directory that exists (#1369)", failure.Reason);
    }

    // A solution the parser cannot read (SolutionProjectFiles) ends the directory query with SY-LOAD: the Failed result names
    // the solution, exit 2.
    [Fact]
    public async Task ASolutionThatCannotBeRead_WritesTheFailedResultAndExitsTwoAsync()
    {
        string entry = _temp.WriteFile("repo/Broken.sln", "this is not a solution file\n");
        (string request, string result) = Request(entry);

        int exit = await LoadChildCommand.RunAsync([LoadChildProtocol.Subcommand, LoadChildProtocol.RequestOption, request], Token);

        Assert.Equal(LoadChildProtocol.FailedExit, exit);
        LoadOutcome.Failed failure = ChildFailure(result, exit);
        Assert.Equal(LoadOutcome.LoadRuleId, failure.RuleId);
        Assert.StartsWith($"could not read the solution {entry}: ", failure.Reason, StringComparison.Ordinal);
    }

    // A request for `entry` whose one result file lies in the run directory.
    private (string Request, string Result) Request(string entry)
    {
        string run = Run;
        string result = Path.Combine(run, "load-result-0.json");
        string request = Path.Combine(run, "load-request.json");
        LoadRequestFile.Write(new LoadRequest(LoadRequest.CurrentSchema, GlobalProperties: null, [new LoadRequestTarget(entry, result, Nonce)]), request);
        return (request, result);
    }

    // The child's answer as the parent reads it: a Failed result under exit 2 is the child's failure.
    private LoadOutcome.Failed ChildFailure(string result, int exit)
    {
        string repository = Directory.CreateDirectory(_temp.Combine("repo")).FullName;
        LoadResultRoots roots = new(repository, [Directory.CreateDirectory(_temp.Combine("packages")).FullName], Directory.CreateDirectory(_temp.Combine("dotnet")).FullName);
        LoadResultReadOutcome read = LoadResultReader.Read(new LoadResultReadRequest(result, Run, Nonce, exit, roots, []));
        return Assert.IsType<LoadResultReadOutcome.Refused>(read).Failure;
    }
}
