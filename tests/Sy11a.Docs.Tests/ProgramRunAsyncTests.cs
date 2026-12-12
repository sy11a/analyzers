using System.CommandLine;
using System.Reflection;

namespace Sy11a.Docs.Tests;

/// <summary>
/// <c>Program.RunAsync</c> in this process, so that coverage sees the exit code mapping of the command line (case 0009 slice 4):
/// a command line that does not parse exits 2, the code of a run that could not check, never System.CommandLine's default 1.
/// The installed tool proves the same end to end in <see cref="PackedDocsToolTests"/>.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class ProgramRunAsyncTests
{
    // Stands for the root of the fixture repository in the arguments of a run.
    private const string RootToken = "{root}";

    private static readonly string[] _unknownSubcommand = ["bogus"];

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] arguments)
    {
        await using StringWriter output = new();
        await using StringWriter error = new();
        InvocationConfiguration configuration = new() { Output = output, Error = error, EnableDefaultExceptionHandler = false };
        // The check writes through Console, so the console is captured as well.
        using ConsoleCapture capture = new();

        int exitCode = await Program.RunAsync(arguments, configuration, TestContext.Current.CancellationToken);

        return (exitCode, output + capture.Output, error + capture.Error);
    }

    // Runs the command line in a clean repository (RootToken is its root), asserts the exit code and returns what the run printed.
    private static async Task<(string Output, string Error)> InCleanRepositoryAsync(int expectedExit, params string[] arguments)
    {
        using GitFixture fixture = await GitFixture.CreateWithClaudePointerAsync();

        (int exitCode, string output, string error) = await RunAsync([.. arguments.Select(a => string.Equals(a, RootToken, StringComparison.Ordinal) ? fixture.Root : a)]);

        Assert.True(exitCode == expectedExit, error + output);
        return (output, error);
    }

    // System.CommandLine reads an unknown option of check as its root argument; the check action turns an option-shaped repo-root into exit 2 (#725).
    [Fact]
    public async Task ATooManyArgumentsOfCheckExitsTwoAndNamesTheExtraOneAsync()
    {
        (_, string error) = await InCleanRepositoryAsync(2, "check", "--full", RootToken, "extra");

        Assert.Contains("extra", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("check", "--full", "--bogus")]
    [InlineData("check", "--bogus")]
    public async Task AnUnknownOptionOfCheckExitsTwoAndNamesItAsync(params string[] arguments)
    {
        (int exitCode, string output, string error) = await RunAsync(arguments);

        Assert.True(exitCode is 2, error + output);
        Assert.Contains("unknown option '--bogus'", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APathThatStartsWithADashAndIsWrittenWithDotSlashIsNoParseErrorAsync()
    {
        (_, string output, string error) = await RunAsync("check", "--full", "./-x");

        Assert.DoesNotContain("unknown option", error + output, StringComparison.Ordinal);
    }

    // The bare '--' ends the options (#836): the check runs with the token behind it as the repo-root argument and fails the way a
    // missing repository fails, with SY-GIT — not with the option-shaped refusal of #725.
    [Fact]
    public async Task ARepoRootBehindTheEscapeIsCheckedAndFailsAsAMissingRepositoryAsync()
    {
        (int exitCode, string output, string error) = await RunAsync("check", "--full", "--", "-x");

        Assert.True(exitCode is 2, error + output);
        Assert.StartsWith("sy11a-docs: could not check", output, StringComparison.Ordinal);
        Assert.EndsWith("sarif: none (the root of the repository is unknown)", output.TrimEnd('\r', '\n'), StringComparison.Ordinal);
        Assert.Contains("sy11a-docs: SY-GIT: ", error, StringComparison.Ordinal);
        Assert.DoesNotContain("unknown option", error + output, StringComparison.Ordinal);
        Assert.True((error + output).Contains("-x", StringComparison.Ordinal), error + output);
    }

    // Without the escape the refusal of #725 stands: the message names the option and says how the path is written.
    [Fact]
    public async Task AnOptionShapedRepoRootWithoutTheEscapeIsStillRefusedAsync()
    {
        (int exitCode, string output, string error) = await RunAsync("check", "--full", "-x");

        Assert.True(exitCode is 2, error + output);
        Assert.Contains("unknown option '-x' (a path that starts with '-' is written ./-x)", error, StringComparison.Ordinal);
    }

    // The escape washes no token that stood before it: the first '-x' is the argument the parser read, and the refusal stands (#836).
    [Fact]
    public async Task ARepoRootBeforeTheEscapeKeepsTheRefusalAsync()
    {
        (int exitCode, string output, string error) = await RunAsync("check", "--full", "-x", "--");

        Assert.True(exitCode is 2, error + output);
        Assert.Contains("unknown option '-x'", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnknownSubcommandExitsTwoAsync()
    {
        (_, string error) = await InCleanRepositoryAsync(2, "bogus", RootToken);

        Assert.Contains("bogus", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AValidCheckFullOfACleanRepositoryExitsZeroAsync()
    {
        (string output, _) = await InCleanRepositoryAsync(0, "check", "--full", RootToken);

        Assert.StartsWith("sy11a-docs: clean", output, StringComparison.Ordinal);
    }

    // The private entry point, the way the installed tool starts: the console is the process's own, so it is redirected here.
    [Fact]
    public async Task TheEntryPointExitsTwoForAnUnknownSubcommandAsync()
    {
        MethodInfo main = typeof(Program).GetMethod("Main", BindingFlags.NonPublic | BindingFlags.Static)!;
        using ConsoleCapture capture = new();

        int exitCode = await (Task<int>)main.Invoke(null, [_unknownSubcommand])!;

        Assert.True(exitCode is 2, capture.Error + capture.Output);
    }
}
