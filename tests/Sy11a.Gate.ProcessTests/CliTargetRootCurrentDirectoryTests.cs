using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// <see cref="CliTargetRoot"/> with a deleted current directory (#927): reading the working directory throws, and the
/// target resolution turns that into a refusal on stderr, not a crash. The tests change the current directory of the
/// process and put it back.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class CliTargetRootCurrentDirectoryTests : IDisposable
{
    private const string Tool = "sy11a-fake";

    private readonly ProcessStateScope _state = new();

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-clitarget-").FullName);

    // Failing probe: the refusal comes before git is asked.
    private static readonly Func<string, GitProbeResult> _noProbe = start => throw new InvalidOperationException($"the git probe must not run for '{start}'");

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    // Makes a new directory the current directory of the process and deletes it, so the process stands in a removed directory.
    private void DeleteTheCurrentDirectory()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows cannot delete the current directory of a process");
        string doomed = Path.Combine(_base, "doomed");
        _ = Directory.CreateDirectory(doomed);
        Directory.SetCurrentDirectory(doomed);
        Directory.Delete(doomed);
    }

    [Fact]
    public async Task ResolveTargetFullPath_WithANullTargetAndADeletedCurrentDirectory_RefusesAsync()
    {
        DeleteTheCurrentDirectory();
        await using StringWriter error = new();

        string? full = await CliTargetRoot.ResolveTargetFullPathAsync(target: null, Tool, error);

        Assert.Null(full);
        Assert.Equal($"{Tool}: target not found: the current directory (the current directory no longer exists){Environment.NewLine}", error.ToString());
    }

    [Fact]
    public async Task ResolveTargetFullPath_WithARelativeTargetAndADeletedCurrentDirectory_RefusesAsync()
    {
        DeleteTheCurrentDirectory();
        await using StringWriter error = new();

        string? full = await CliTargetRoot.ResolveTargetFullPathAsync("App.slnx", Tool, error);

        Assert.Null(full);
        Assert.Equal($"{Tool}: target not found: App.slnx (the current directory no longer exists){Environment.NewLine}", error.ToString());
    }

    [Fact]
    public async Task ResolveTargetFullPath_WithAnAbsoluteExistingTargetAndADeletedCurrentDirectory_StillResolvesAsync()
    {
        string solution = Path.Combine(_base, "App.slnx");
        await File.WriteAllTextAsync(solution, "<Solution />", Token);
        DeleteTheCurrentDirectory();
        await using StringWriter error = new();

        string? full = await CliTargetRoot.ResolveTargetFullPathAsync(solution, Tool, error);

        Assert.Equal(solution, full);
        Assert.Equal(string.Empty, error.ToString());
    }

    [Fact]
    public async Task Resolve_WithANullTargetAndADeletedCurrentDirectory_RefusesWithoutAskingGitAsync()
    {
        DeleteTheCurrentDirectory();
        await using StringWriter error = new();

        (string TargetFullPath, string RepositoryRoot)? resolved = await CliTargetRoot.ResolveAsync(target: null, Tool, error, _noProbe);

        Assert.Null(resolved);
        Assert.Equal($"{Tool}: target not found: the current directory (the current directory no longer exists){Environment.NewLine}", error.ToString());
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;
}
