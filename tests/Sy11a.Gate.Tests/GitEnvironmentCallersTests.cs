namespace Sy11a.Gate.Tests;

/// <summary>
/// The one git that may fetch (#893): <c>GitEnvironment.ApplyAllowingFetch</c>, the environment without
/// <c>-c protocol.allow=never</c>, is named by no production source but its definition and the bounded runner, which takes
/// it for a run whose typed transport is <c>GitTransport.FetchAllowed</c> (N13 slice C). That transport is named by no
/// production source but the runner, Catalog's corpus fetch and Deps' scan ref resolution (the bounded https-only
/// <c>ls-remote --symref</c> that names the remote's own object id, R-063 as amended, #1029; ruled legitimate
/// 2026-10-29), and the fetch names it once. A further caller would be a git of the gate that can reach a transport.
/// </summary>
public sealed class GitEnvironmentCallersTests
{
    private const string Name = "ApplyAllowingFetch";

    private const string Transport = "GitTransport.FetchAllowed";

    private static readonly string _src = Path.Combine(Sy11a.Lint.Tests.RepositoryRoot.Find(), "src");

    private static string Relative(string path) => Path.GetRelativePath(_src, path).Replace('\\', '/');

    // Every production source, without the build output below a project.
    private static IEnumerable<string> ProductionSources()
    {
        return Directory.EnumerateFiles(_src, "*.cs", SearchOption.AllDirectories)
            .Where(path => !Relative(path).Split('/').Any(part => part is "bin" or "obj"));
    }

    private static string[] Naming(string word)
    {
        return [.. ProductionSources()
            .Where(path => File.ReadAllText(path).Contains(word, StringComparison.Ordinal))
            .Select(path => Relative(path))
            .Order(StringComparer.Ordinal),];
    }

    [Fact]
    public void ItsDefinitionAndTheBoundedRunnerAloneNameIt()
    {
        Assert.Equal(
            ["Sy11a.Gate/GitProcess/BoundedGit.cs", "Sy11a.Gate/GitProcess/GitEnvironment.cs"],
            Naming(Name),
            StringComparer.Ordinal);
    }

    [Fact]
    public void TheRunnerTheCorpusFetchAndTheScanRefAloneNameTheFetchTransport()
    {
        Assert.Equal(
            ["Sy11a.Catalog/Cli/CorpusRevision.cs", "Sy11a.Deps/Inputs/GitRunner.cs", "Sy11a.Gate/GitProcess/BoundedGit.cs"],
            Naming(Transport),
            StringComparer.Ordinal);
    }

    [Fact]
    public void TheCorpusFetchNamesTheFetchTransportOnce()
    {
        string source = File.ReadAllText(Path.Combine(_src, "Sy11a.Catalog", "Cli", "CorpusRevision.cs"));

        int calls = source.Split(Transport, StringSplitOptions.None).Length - 1;

        Assert.Equal(1, calls);
    }

    [Fact]
    public void TheBoundedRunnerCallsItOnce()
    {
        string source = File.ReadAllText(Path.Combine(_src, "Sy11a.Gate", "GitProcess", "BoundedGit.cs"));

        int calls = source.Split("GitEnvironment." + Name + "(", StringSplitOptions.None).Length - 1;

        Assert.Equal(1, calls);
    }

    [Fact]
    public void TheScanSeesTheProductionSources()
        => Assert.Contains("Sy11a.Gate/GitProcess/GitEnvironment.cs", ProductionSources().Select(path => Relative(path)), StringComparer.Ordinal);
}
