using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.Tests;

/// <summary>
/// <see cref="CliTargetRoot"/> (#881, #927): the one target-resolution step the CLI commands share. The git probe is a fake, so no git runs.
/// </summary>
public sealed class CliTargetRootTests
{
    private const string Tool = "sy11a-fake";

    // Failing probe: the refusal and the not-found cases come before git is asked.
    private static readonly Func<string, GitProbeResult> _noProbe = start => throw new InvalidOperationException($"the git probe must not run for '{start}'");

    // A repository root: a .git directory, and a solution file in it.
    private static string Repository(TempDirectory directory)
    {
        _ = Directory.CreateDirectory(directory.Combine(".git"));
        return directory.WriteFile("App.slnx", "<Solution />");
    }

    [Fact]
    public async Task ResolveTargetFullPath_WithANullTarget_IsTheCurrentDirectoryAsync()
    {
        await using StringWriter error = new();

        string? full = await CliTargetRoot.ResolveTargetFullPathAsync(target: null, Tool, error);

        Assert.Equal(Path.GetFullPath(Directory.GetCurrentDirectory()), full);
        Assert.Equal(string.Empty, error.ToString());
    }

    [Fact]
    public async Task ResolveTargetFullPath_WithAMissingTarget_WritesTargetNotFoundAndReturnsNullAsync()
    {
        using TempDirectory directory = new();
        string missing = directory.Combine("absent.slnx");
        await using StringWriter error = new();

        string? full = await CliTargetRoot.ResolveTargetFullPathAsync(missing, Tool, error);

        Assert.Null(full);
        Assert.Equal($"{Tool}: target not found: {missing}{Environment.NewLine}", error.ToString());
    }

    [Fact]
    public async Task ResolveTargetFullPath_WithARelativeMissingTarget_NamesTheTargetAsGivenAsync()
    {
        const string Missing = "sy11a-no-such-target-927.slnx";
        await using StringWriter error = new();

        string? full = await CliTargetRoot.ResolveTargetFullPathAsync(Missing, Tool, error);

        Assert.Null(full);
        Assert.Equal($"{Tool}: target not found: {Missing}{Environment.NewLine}", error.ToString());
    }

    [Fact]
    public async Task ResolveTargetFullPath_WithAnExistingFile_ReturnsItsFullPathAsync()
    {
        using TempDirectory directory = new();
        string solution = Repository(directory);
        await using StringWriter error = new();

        string? full = await CliTargetRoot.ResolveTargetFullPathAsync(solution, Tool, error);

        Assert.Equal(solution, full);
        Assert.Equal(string.Empty, error.ToString());
    }

    [Fact]
    public async Task ResolveOrReport_WithATargetThroughAFolderLink_WritesTheToolAndTheRefusalAndReturnsNullAsync()
    {
        using TempDirectory directory = new();
        string link = TargetLinkRepository.PlantFolderLink(directory.Path);
        string spelled = Path.Combine(link, "sub");
        string? refusal = RefusalOf(spelled);
        await using StringWriter error = new();

        string? root = await CliTargetRoot.ResolveOrReportAsync(spelled, Tool, error, _noProbe);

        Assert.Null(root);
        Assert.Equal($"{Tool}: {refusal}{Environment.NewLine}", error.ToString());
        TargetLinkRepository.AssertRefusalNames(Tool, error.ToString(), link, spelled);
    }

    [Fact]
    public async Task ResolveOrReport_WithAPlainTarget_ReturnsTheRootTheProbeAnswersAsync()
    {
        using TempDirectory directory = new();
        string solution = Repository(directory);
        List<string> probed = [];
        await using StringWriter error = new();

        string? root = await CliTargetRoot.ResolveOrReportAsync(solution, Tool, error, start =>
        {
            probed.Add(start);
            return GitProbeResult.Toplevel(directory.Path);
        });

        Assert.Equal(directory.Path, root);
        Assert.Equal([directory.Path], probed);
        Assert.Equal(string.Empty, error.ToString());
    }

    [Fact]
    public async Task ResolveOrReport_WithAProbeThatDisagreesWithTheSpelledRoot_WritesTheRefusalAndReturnsNullAsync()
    {
        using TempDirectory directory = new();
        string solution = Repository(directory);
        await using StringWriter error = new();

        string? root = await CliTargetRoot.ResolveOrReportAsync(solution, Tool, error, _ => GitProbeResult.Toplevel(Path.Combine(directory.Path, "elsewhere")));

        Assert.Null(root);
        Assert.StartsWith($"{Tool}: ", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("does not match its spelling", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveOrReport_WithARefusedProbe_WritesTheProbesRefusalAndReturnsNullAsync()
    {
        using TempDirectory directory = new();
        string solution = Repository(directory);
        await using StringWriter error = new();

        string? root = await CliTargetRoot.ResolveOrReportAsync(solution, Tool, error, _ => GitProbeResult.Refused("git is not trusted here"));

        Assert.Null(root);
        Assert.StartsWith($"{Tool}: ", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("git is not trusted here", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveOrReport_WithAProbeThatFindsNoRepository_KeepsTheSpelledRootAsync()
    {
        using TempDirectory directory = new();
        string solution = Repository(directory);
        await using StringWriter error = new();

        string? root = await CliTargetRoot.ResolveOrReportAsync(solution, Tool, error, _ => GitProbeResult.NoRepository());

        Assert.Equal(directory.Path, root);
        Assert.Equal(string.Empty, error.ToString());
    }

    [Fact]
    public async Task ResolveAsync_WithARefusedProbe_ReturnsNullAndNamesTheRefusalAsync()
    {
        using TempDirectory directory = new();
        string solution = Repository(directory);
        await using StringWriter error = new();

        (string TargetFullPath, string RepositoryRoot)? resolved = await CliTargetRoot.ResolveAsync(solution, Tool, error, _ => GitProbeResult.Refused("git timed out"));

        Assert.Null(resolved);
        Assert.Contains("git timed out", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_PassesTheProbeThroughToTheSharedResolver()
    {
        // The resolver asks the probe only when a real .git entry is on the spelled path, and refuses an answer that is
        // not the spelled root's real path: a probe that is ignored would give an Ok result here.
        using TempDirectory directory = new();
        string solution = Repository(directory);
        string elsewhere = Path.Combine(directory.Path, "elsewhere");
        List<string> helperProbed = [];
        List<string> resolverProbed = [];

        TargetRepositoryRootResult viaHelper = CliTargetRoot.Resolve(solution, start =>
        {
            helperProbed.Add(start);
            return GitProbeResult.Toplevel(elsewhere);
        });
        TargetRepositoryRootResult viaResolver = TargetRepositoryRoot.Resolve(solution, start =>
        {
            resolverProbed.Add(start);
            return GitProbeResult.Toplevel(elsewhere);
        });

        Assert.Equal([directory.Path], helperProbed);
        Assert.Equal(helperProbed, resolverProbed);
        Assert.False(viaHelper.TryResolve(out _, out string? helperRefusal));
        Assert.False(viaResolver.TryResolve(out _, out string? resolverRefusal));
        Assert.Equal(resolverRefusal, helperRefusal);
        Assert.Contains(elsewhere, helperRefusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveAsync_WithAMissingTarget_StopsBeforeTheProbeAsync()
    {
        using TempDirectory directory = new();
        string missing = directory.Combine("absent.slnx");
        await using StringWriter error = new();

        (string TargetFullPath, string RepositoryRoot)? resolved = await CliTargetRoot.ResolveAsync(missing, Tool, error, _noProbe);

        Assert.Null(resolved);
        Assert.Equal($"{Tool}: target not found: {missing}{Environment.NewLine}", error.ToString());
    }

    [Fact]
    public async Task ResolveAsync_WithATargetThroughAFolderLink_WritesTheRefusalAndReturnsNullAsync()
    {
        using TempDirectory directory = new();
        string link = TargetLinkRepository.PlantFolderLink(directory.Path);
        string spelled = Path.Combine(link, "sub");
        await using StringWriter error = new();

        (string TargetFullPath, string RepositoryRoot)? resolved = await CliTargetRoot.ResolveAsync(spelled, Tool, error, _noProbe);

        Assert.Null(resolved);
        TargetLinkRepository.AssertRefusalNames(Tool, error.ToString(), link, spelled);
    }

    [Fact]
    public async Task ResolveAsync_WithAPlainTarget_ReturnsTheFullPathAndTheProbedRootAsync()
    {
        using TempDirectory directory = new();
        string solution = Repository(directory);
        await using StringWriter error = new();

        (string TargetFullPath, string RepositoryRoot)? resolved = await CliTargetRoot.ResolveAsync(solution, Tool, error, _ => GitProbeResult.Toplevel(directory.Path));

        (string targetFullPath, string repositoryRoot) = Assert.NotNull(resolved);
        Assert.Equal(solution, targetFullPath);
        Assert.Equal(directory.Path, repositoryRoot);
        Assert.Equal(string.Empty, error.ToString());
    }

    private static string? RefusalOf(string target)
    {
        _ = CliTargetRoot.Resolve(target, _noProbe).TryResolve(out _, out string? refusal);
        return refusal;
    }
}
