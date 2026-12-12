using Sy11a.Gate.FileTree;
using Sy11a.Lint.Cli;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #499: the NuGet config chain the real dotnet reports for the affected selection under
/// <c>&lt;base&gt;/artifacts/sy11a-lint/&lt;run-id&gt;</c> equals the chain it reports for the target of a <c>--full</c> build, for
/// each target kind - including a project-level NuGet.config. Real file system under /tmp and the real dotnet; Linux only.
/// </summary>
public sealed class SelectionNuGetChainTests : IDisposable
{
    private const string Config = """
        <?xml version="1.0" encoding="utf-8"?>
        <configuration>
          <packageSources>
            <add key="NAME" value="https://example.invalid/NAME/index.json" />
          </packageSources>
        </configuration>
        """;

    private readonly string _root = Path.Combine("/tmp", "sy11a-selchain-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("repo/All.sln", "repo")]
    [InlineData("repo/All.slnx", "repo")]
    [InlineData("repo/filters/Some.slnf", "repo")]
    [InlineData("repo/src/App/App.csproj", "repo/src/App")]
    public async Task NuGetChainOfTheSelection_EqualsTheChainOfTheFullTargetAsync(string target, string fullStart)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The temp directory is /tmp, which only the Linux sandbox hides.");
        string dotnet = RealPackages.RealDotnet();
        string targetPath = await LayoutAsync(target);

        IReadOnlyList<string> full = await NuGetConfigBinds.ResolveAsync(dotnet, Path.Combine(_root, fullStart), TestContext.Current.CancellationToken);
        string baseDirectory = SelectionFile.ResolveBaseDirectory(targetPath);
        (string runDirectory, TreeWriteRefusal? refusal) = SelectionRunDirectory.Create(
            baseDirectory, Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, Path.Combine(_root, "repo"));
        Assert.Null(refusal);
        IReadOnlyList<string> selection = await NuGetConfigBinds.ResolveAsync(dotnet, runDirectory, TestContext.Current.CancellationToken);

        Assert.Equal(full, selection);
        Assert.Contains(selection, path => string.Equals(path, Path.Combine(_root, "NuGet.config"), StringComparison.Ordinal));
        Assert.Contains(selection, path => string.Equals(path, Path.Combine(_root, "repo", "NuGet.config"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task NuGetChainOfAProjectSelection_IncludesTheProjectLevelConfigAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The temp directory is /tmp, which only the Linux sandbox hides.");
        string dotnet = RealPackages.RealDotnet();
        string target = await LayoutAsync("repo/src/App/App.csproj");
        string projectConfig = Path.Combine(_root, "repo", "src", "App", "NuGet.config");

        (string runDirectory, TreeWriteRefusal? refusal) = SelectionRunDirectory.Create(
            SelectionFile.ResolveBaseDirectory(target), Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, Path.Combine(_root, "repo"));
        Assert.Null(refusal);
        IReadOnlyList<string> selection = await NuGetConfigBinds.ResolveAsync(dotnet, runDirectory, TestContext.Current.CancellationToken);

        Assert.Equal(projectConfig, selection[0]);
    }

    private static string ConfigFor(string name) => Config.Replace("NAME", name, StringComparison.Ordinal);

    private async Task<string> LayoutAsync(string target)
    {
        string repo = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        string app = Directory.CreateDirectory(Path.Combine(repo, "src", "App")).FullName;
        _ = Directory.CreateDirectory(Path.Combine(repo, "filters"));
        CancellationToken ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(Path.Combine(_root, "NuGet.config"), ConfigFor("wrapper"), ct);
        await File.WriteAllTextAsync(Path.Combine(repo, "NuGet.config"), ConfigFor("repo"), ct);
        await File.WriteAllTextAsync(Path.Combine(app, "NuGet.config"), ConfigFor("project"), ct);
        await File.WriteAllTextAsync(Path.Combine(repo, "filters", "Some.slnf"), """{ "solution": { "path": "../All.slnx", "projects": [] } }""", ct);
        return Path.Combine(_root, target);
    }
}
