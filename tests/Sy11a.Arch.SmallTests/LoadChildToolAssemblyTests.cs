using Sy11a.Arch.Cli;
using Sy11a.Gate;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// PR #1427: <see cref="LoadChildProcess.UseToolAssembly"/> is the test seam of the tool assembly the load child runs. Its
/// directory is the one the load sandbox binds read-only, so the sandbox plan's refusal of that directory shows which assembly a
/// run would start, before any child starts: the repository is this test host's own output directory, which holds the default
/// assembly (refused as covering the repository), and every scope names a directory that does not exist (refused as not a
/// directory).
/// </summary>
public sealed class LoadChildToolAssemblyTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string DefaultToolDirectory => Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(typeof(LoadChildProtocol).Assembly.Location)!);

    private string MissingTool(string name) => _temp.Combine("tools-" + name, "Sy11a.Arch.dll");

    private static string DirectoryOf(string toolAssembly) => Path.GetDirectoryName(toolAssembly)!;

    [Fact]
    public async Task WithNoScope_TheChildRunsTheToolsOwnAssemblyAsync()
        => AssertRefused(DefaultToolDirectory, await RefusalAsync());

    [Fact]
    public async Task InsideAScope_TheChildRunsTheGivenAssembly_AndAfterDisposeTheDefaultAgainAsync()
    {
        string tool = MissingTool("a");
        using (LoadChildProcess.UseToolAssembly(tool))
        {
            AssertRefused(DirectoryOf(tool), await RefusalAsync());
        }

        AssertRefused(DefaultToolDirectory, await RefusalAsync());
    }

    [Fact]
    public async Task NestedScopes_RestoreTheEnclosingScopeInOrderAsync()
    {
        string outer = MissingTool("outer");
        string inner = MissingTool("inner");
        using IDisposable outerScope = LoadChildProcess.UseToolAssembly(outer);
        using (LoadChildProcess.UseToolAssembly(inner))
        {
            AssertRefused(DirectoryOf(inner), await RefusalAsync());
        }

        AssertRefused(DirectoryOf(outer), await RefusalAsync());
    }

    [Fact]
    public async Task AnOutOfOrderOrSecondDispose_LeavesTheCurrentScopeAsync()
    {
        string outer = MissingTool("outer");
        string inner = MissingTool("inner");
        IDisposable outerScope = LoadChildProcess.UseToolAssembly(outer);
        IDisposable innerScope = LoadChildProcess.UseToolAssembly(inner);

        outerScope.Dispose();
        AssertRefused(DirectoryOf(inner), await RefusalAsync());

        innerScope.Dispose();
        AssertRefused(DirectoryOf(outer), await RefusalAsync());

        innerScope.Dispose();
        AssertRefused(DirectoryOf(outer), await RefusalAsync());
    }

    [Fact]
    public void AnEmptyPath_IsRefused()
        => Assert.Throws<ArgumentException>(static () => LoadChildProcess.UseToolAssembly(string.Empty));

    // The plan refused the tool directory `directory`: the default one as covering the repository, a scope's as missing.
    private static void AssertRefused(string directory, string reason)
    {
        Assert.StartsWith("the load sandbox cannot run the workspace load: the tool directory ", reason, StringComparison.Ordinal);
        Assert.Contains(directory, reason, StringComparison.Ordinal);
    }

    // A sandboxed load (a bwrap path, never started: the plan refuses the tool directory first) of a repository that is this test
    // host's output directory; the refusal's reason, with no child started and nothing written to the run directory.
    private async Task<string> RefusalAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux's (decision 0009)");
        string repository = AppContext.BaseDirectory;
        string run = Directory.CreateDirectory(_temp.Combine("run")).FullName;
        ToolPackages packages = new(_temp.Combine("run-packages"), _temp.Combine("host-packages"));
        LoadChildInvocation invocation = new([Path.Combine(repository, "App.csproj")], repository, repository, GlobalProperties: null, BubblewrapPath: "/usr/bin/bwrap", packages, Workspace: null);

        LoadOutcome.Failed failure = await LoadChildRefusal.RefusedAsync(invocation, run, Token);
        return failure.Reason;
    }
}
