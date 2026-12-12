using System.CommandLine;
using System.Globalization;
using Sy11a.Deps.Cli;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The writers of <c>mirror update</c> (#1229): the command reads the console's writers when its action runs, not when its
/// tree is built, and an action whose writer is not there is refused - when it is made with a null writer, and with exit 2
/// before anything is fetched when its writer source answers none. The rows redirect the console, which is process wide,
/// so they share the collection nothing runs beside.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class MirrorCommandConsoleTests
{
    private static readonly FixedTimeProvider _clock = new(new DateTimeOffset(2026, 10, 25, 12, 0, 0, TimeSpan.Zero));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string MirrorDirectory(TempRepository directory) => Path.Combine(directory.SideDirectory, "mirror");

    private static string[] LinesOf(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string SuccessLine(string id, string fixture)
    {
        byte[] data = MirrorFixtures.Read(fixture);
        return string.Create(CultureInfo.InvariantCulture, $"{id} {data.Length} bytes sha256 {MirrorFixtures.Sha256(data)}");
    }

    // Fails on 52bed11c (#1229): the command captured Console.Out when its tree was built, so a console redirected after
    // Build and before the run got none of the success lines. The writers are read when the action runs now.
    [Fact]
    public async Task The_mirror_command_writes_to_the_console_it_finds_when_it_runs_not_when_it_was_builtAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        using MirrorStub stub = MirrorStub.FullyServed();
        RootCommand root = [MirrorCommand.Build(_clock, MirrorFixtures.Options(MirrorDirectory(directory), stub))];
        ParseResult parsed = root.Parse(["mirror", "update"]);
        await using StringWriter output = new();
        await using StringWriter error = new();
        TextWriter previousOut = Console.Out;
        TextWriter previousError = Console.Error;
        int exitCode;
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            exitCode = await parsed.InvokeAsync(configuration: null, Token);
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
        }

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, error.ToString());
        Assert.Equal(
            [
                SuccessLine("dotnet-releases-index", "dotnet-releases-index.json"),
                SuccessLine("dotnet-releases-10.0", MirrorFixtures.ChannelsFile10),
                SuccessLine("dotnet-releases-9.0", MirrorFixtures.ChannelsFile9),
                SuccessLine("cisa-kev", "cisa-kev.json"),
            ],
            LinesOf(output.ToString()));
    }

    // Fails on 52bed11c (#1229): the null writer was taken as it was. A writer that is not there is a run that cannot
    // report, refused when the action is made.
    [Fact]
    public void The_action_made_with_a_null_output_writer_is_refused()
    {
        using MirrorStub stub = MirrorStub.FullyServed();
        using StringWriter error = new();

        ArgumentNullException ex = Assert.Throws<ArgumentNullException>(
            () => MirrorUpdate.Invocation<string>(MirrorFixtures.Options(Path.GetTempPath(), stub), _clock, null!, error));

        Assert.Equal("output", ex.ParamName);
    }

    // Fails to compile on 52bed11c (the writer-source overload is new, #1229). A writer source that answers no writer is a
    // run that cannot report: the action fails closed with exit 2 before anything is fetched.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_writer_source_that_answers_no_writer_exits_2_and_fetches_nothingAsync(bool outputMissing)
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        using MirrorStub stub = MirrorStub.FullyServed();
        await using StringWriter writer = new();
        Func<string, CancellationToken, Task<int>> update = MirrorUpdate.Invocation<string>(
            MirrorFixtures.Options(MirrorDirectory(directory), stub),
            _clock,
            () => outputMissing ? null! : writer,
            () => outputMissing ? writer : null!);

        int exitCode = await update(string.Empty, Token);

        Assert.Equal(2, exitCode);
        Assert.Empty(stub.Requests);
        Assert.Equal(string.Empty, writer.ToString());
    }
}
