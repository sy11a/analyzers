using System.Runtime.Versioning;
using Sy11a.Gate;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The shared runner passes the caller's arguments through unchanged and in order and adds <c>-nodeReuse:false</c> only when the
/// caller gave no node-reuse switch. The fake dotnet records its argv, one argument per line, so it is for Unix hosts.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class BuildProcessTests : IDisposable
{
    private readonly string _scratch = Directory.CreateTempSubdirectory("sy11a-buildprocess-").FullName;

    public void Dispose() => Directory.Delete(_scratch, recursive: true);

    private async Task<string[]> RecordedArgumentsAsync(params string[] arguments)
    {
        string dotnet = FakeDotnets.Install(_scratch, "for a in \"$@\"; do printf '%s\\n' \"$a\"; done > \"${0%/*}/argv.log\"\nexit 0");

        BuildProcessResult result = await BuildProcess.RunAsync(dotnet, arguments, _scratch, environment: null, sandbox: null, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        return await File.ReadAllLinesAsync(Path.Combine(_scratch, "argv.log"), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WithoutANodeReuseSwitch_NodeReuseFalseIsAppendedAtTheTailAsync()
    {
        string[] recorded = await RecordedArgumentsAsync("build", "App.csproj", "-nologo");

        Assert.Equal(["build", "App.csproj", "-nologo", "-nodeReuse:false"], recorded);
    }

    [Fact]
    public async Task WithoutAnyArguments_OnlyNodeReuseFalseIsPassedAsync() =>
        Assert.Equal(["-nodeReuse:false"], await RecordedArgumentsAsync());

    [Theory]
    [InlineData("-nodeReuse:true")]
    [InlineData("-nodeReuse:false")]
    [InlineData("-nr:true")]
    [InlineData("-nr:false")]
    [InlineData("/nodeReuse:true")]
    [InlineData("/nodeReuse:false")]
    [InlineData("/nr:true")]
    [InlineData("/nr:false")]
    [InlineData("-NODEREUSE:true")]
    [InlineData("-NodeReuse:False")]
    [InlineData("-NR:true")]
    [InlineData("/NODEREUSE:false")]
    [InlineData("/Nr:false")]
    public async Task WithANodeReuseSwitchInAnyFormAndCase_NothingIsAddedAsync(string switchArgument)
    {
        string[] arguments = ["build", "App.csproj", switchArgument, "-nologo"];

        string[] recorded = await RecordedArgumentsAsync(arguments);

        Assert.Equal(arguments, recorded);
    }

    [Fact]
    public async Task CallerArguments_KeepTheirOrderAndStayOneArgumentEachAsync()
    {
        string[] arguments = ["build", "-logger:Some.Logger,/a b/l.dll;/run/rec.json", "-p:A=1;2", "x \"q\" y", "--", "-"];

        string[] recorded = await RecordedArgumentsAsync(arguments);

        Assert.Equal([.. arguments, "-nodeReuse:false"], recorded);
    }

    [Fact]
    public async Task NodeReuseIsDisabledInTheEnvironmentAndCallerVariablesArePassedAsync()
    {
        string dotnet = FakeDotnets.Install(_scratch, "echo \"reuse=$MSBUILDDISABLENODEREUSE;inputs=$MSBUILDLOGTASKINPUTS\"\nexit 3");

        BuildProcessResult result = await BuildProcess.RunAsync(
            dotnet,
            ["build"],
            _scratch,
            [new("MSBUILDLOGTASKINPUTS", "1"), new("MSBUILDDISABLENODEREUSE", "0")],
            sandbox: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(3, result.ExitCode);
        Assert.Contains("reuse=1;inputs=1", result.Output, StringComparison.Ordinal);
    }

    // #972 / #1094, the unsandboxed direct child (BuildProcess.RunUnsandboxedAsync's full-path refusal): a dotnet that is not
    // fully qualified - a bare name the kernel's PATH search would resolve, or a relative path - is the could-not-start
    // result (exit 2, the message names the rule and the program), answered before any start info is built. The fake dotnet
    // is installed and would leave argv.log if it were started. Reverting the refusal sends the program to the shared
    // factory, whose ArgumentException escapes this runner's failure contract: the row errors instead of answering exit 2.
    [Theory]
    [InlineData("dotnet")]
    [InlineData("fake/dotnet")]
    [InlineData("./dotnet")]
    public async Task AnUnsandboxedBuild_WithADotnetThatIsNotFullyQualified_CouldNotStart_NamingTheRuleAsync(string program)
    {
        _ = FakeDotnets.Install(Path.Combine(_scratch, "fake"), "for a in \"$@\"; do printf '%s\\n' \"$a\"; done > \"${0%/*}/argv.log\"\nexit 0");

        BuildProcessResult result = await BuildProcess.RunAsync(program, ["build"], _scratch, environment: null, sandbox: null, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("could not start", result.Output, StringComparison.Ordinal);
        Assert.Contains("build program is not a fully qualified path", result.Output, StringComparison.Ordinal);
        Assert.Contains("#972", result.Output, StringComparison.Ordinal);
        Assert.Contains(program, result.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_scratch, "fake", "argv.log")), "the build started the dotnet");
    }

    // The control of the row above: the same fake dotnet by its full path starts, so the refusal is the rule and not a
    // runner that never starts anything.
    [Fact]
    public async Task AnUnsandboxedBuild_WithTheSameDotnetByItsFullPath_StartsAsync()
    {
        string dotnet = FakeDotnets.Install(Path.Combine(_scratch, "fake"), "for a in \"$@\"; do printf '%s\\n' \"$a\"; done > \"${0%/*}/argv.log\"\nexit 0");

        BuildProcessResult result = await BuildProcess.RunAsync(dotnet, ["build"], _scratch, environment: null, sandbox: null, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(Path.Combine(_scratch, "fake", "argv.log")), "the build did not start the dotnet");
    }

    [Fact]
    public async Task TheInProcNodeIsOffInTheEnvironmentAndACallerCannotTurnItOnAsync()
    {
        string dotnet = FakeDotnets.Install(_scratch, "echo \"noinproc=$MSBUILDNOINPROCNODE\"\nexit 3");

        BuildProcessResult result = await BuildProcess.RunAsync(
            dotnet,
            ["build"],
            _scratch,
            [new("MSBUILDNOINPROCNODE", "0")],
            sandbox: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(3, result.ExitCode);
        Assert.Contains("noinproc=1", result.Output, StringComparison.Ordinal);
    }
}
