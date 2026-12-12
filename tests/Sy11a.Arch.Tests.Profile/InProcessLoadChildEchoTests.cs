using System.Runtime.Versioning;
using Sy11a.Arch.Cli;
using Sy11a.Gate;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The parent's echo of the load child's output in this test process (#1369 S2b, #1368 C8): under the real load sandbox, with
/// the child started from the plain tool build, only the child's phase lines reach stderr (<see cref="LoadChildProcess"/>). The
/// row registers no MSBuild and leaves the current directory alone; it sets the phase switch and captures the console, both
/// process wide: the class runs in the non-parallel environment collection.
/// </summary>
[Collection(EnvironmentCollection.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class InProcessLoadChildEchoTests : IDisposable
{
    private const string Nonce = "00112233445566778899AABBCCDDEEFF";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // #1368 C8, #1369 review minor 2, in this process: with the phase switch on, the parent echoes the sandboxed child's own
    // phase lines and nothing else of its output - not the lines of a child that crashed on a missing request, whose
    // internal-error line and stack trace are longer than a phase line or not of its shape.
    [Fact]
    public async Task TheParent_EchoesOnlyTheChildsPhaseLinesAsync()
    {
        string repository = Directory.CreateDirectory(_temp.Combine("repo")).FullName;
        await RestoreSandboxHost.SkipUnlessSandboxAsync(repository);
        BubblewrapDecision decision = await BuildSandboxProbe.ResolveAvailableAsync(repository, Token);
        Assert.True(decision.TryGetPath(out string? bubblewrap, out string? why), why);
        ToolPackages packages = new(Directory.CreateDirectory(_temp.Combine("run-packages")).FullName, _temp.Combine("host-packages"));
        LoadChildInvocation invocation = new([_temp.Combine("repo", "gone", "App.csproj")], repository, repository, GlobalProperties: null, bubblewrap, packages, Workspace: null);
        string? switchBefore = Environment.GetEnvironmentVariable(PhaseTiming.SwitchVariable);
        Environment.SetEnvironmentVariable(PhaseTiming.SwitchVariable, "1");
        try
        {
            (LoadChildProcess.Ran answered, string answeredEcho) = await RunChildAsync(invocation, writeRequest: true);
            (LoadChildProcess.Ran crashed, string crashedEcho) = await RunChildAsync(invocation, writeRequest: false);

            Assert.True(answered.Failure is null, answered.Failure?.Reason);
            Assert.Equal(LoadChildProtocol.FailedExit, answered.Result!.ExitCode);
            string[] answeredLines = Lines(answeredEcho);
            Assert.Contains(answeredLines, static line => line.StartsWith("phase: " + LoadPhases.ChildMSBuild + " ", StringComparison.Ordinal));
            Assert.Contains(answeredLines, static line => line.StartsWith("phase: " + LoadPhases.ChildMain + " ", StringComparison.Ordinal));
            Assert.All(answeredLines, static line => Assert.StartsWith("phase: ", line, StringComparison.Ordinal));

            Assert.True(crashed.Failure is null, crashed.Failure?.Reason);
            Assert.Contains("sy11a-arch: internal error: System.InvalidOperationException: the load request ", crashed.Result!.Output, StringComparison.Ordinal);
            string[] crashedLines = Lines(crashedEcho);
            Assert.NotEmpty(crashedLines);
            Assert.All(crashedLines, static line => Assert.StartsWith("phase: ", line, StringComparison.Ordinal));
        }
        finally
        {
            Environment.SetEnvironmentVariable(PhaseTiming.SwitchVariable, switchBefore);
        }
    }

    private static string[] Lines(string text)
        => [.. text.Split('\n').Select(static line => line.TrimEnd('\r')).Where(static line => line.Length > 0)];

    // One sandboxed child from the plain tool build, in a run directory of its own, with the parent's stderr captured: with
    // `writeRequest` the request of the invocation's one target, else no request file at all.
    private static async Task<(LoadChildProcess.Ran Ran, string Echo)> RunChildAsync(LoadChildInvocation invocation, bool writeRequest)
    {
        DirectoryInfo run = ToolSandboxPlan.CreateRunDirectory("sy11a-arch-load-test-");
        try
        {
            string requestPath = Path.Combine(run.FullName, "load-request.json");
            if (writeRequest)
            {
                LoadRequestFile.Write(new LoadRequest(LoadRequest.CurrentSchema, GlobalProperties: null, [new LoadRequestTarget(invocation.EntryFiles[0], Path.Combine(run.FullName, "load-result-0.json"), Nonce)]), requestPath);
            }

            using IDisposable tool = LoadChildProcess.UseToolAssembly(ArchTool.ToolPath);
            using ConsoleCapture console = new();
            LoadChildProcess.Ran ran = await LoadChildProcess.RunAsync(invocation, run.FullName, requestPath, Token);
            return (ran, console.Error);
        }
        finally
        {
            ToolRunDirectories.Delete(run);
        }
    }
}
