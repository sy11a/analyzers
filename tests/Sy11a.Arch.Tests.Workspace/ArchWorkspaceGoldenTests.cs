using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>pack</c>, <c>pack --diff</c>, <c>rules</c>, <c>similar</c> and <c>refs</c> WITHOUT <c>--workspace</c> print exactly what they printed before the option existed (0006 R-050):
/// the exit code and the standard output equal the golden files under <c>Golden/Workspace</c>. The goldens are captured by running this class with
/// CTXC_UPDATE_GOLDEN=1; must equal the output of origin/master. Only the base commit's twelve-character sha in the <c>pack --diff</c> header is not
/// deterministic and becomes <c>&lt;sha&gt;</c>, the fixture's temporary repository path, should it appear in the output, becomes <c>&lt;repo&gt;</c>,
/// and the tool's own package version (the one the header prints) becomes <c>&lt;version&gt;</c>, so that a release does not change the goldens;
/// nothing else is normalised. The commands run through the command tree, never through <c>PackOutput</c>.
/// </summary>
[Collection(EnvironmentCollection.Name)]
public sealed class ArchWorkspaceGoldenTests
{
    private const string UpdateVariable = "CTXC_UPDATE_GOLDEN";

    private const string ProjectFile = "Sy11a.Arch.Tests.csproj";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("pack")]
    [InlineData("pack-diff")]
    [InlineData("rules")]
    [InlineData("similar")]
    [InlineData("refs")]
    public async Task WithoutAWorkspaceTheOutputEqualsTheGoldenFileAsync(string name)
    {
        using WorkspaceScenario scenario = await WorkspaceScenario.CreateAsync(WorkspaceScenario.Manifest, workspaceManifest: null, Token);

        CommandRun run = await WorkspaceRunner.RunAsync(Token, Arguments(name, scenario));

        string baseSha = (await scenario.Fixture.GitOutputAsync(Token, "rev-parse", "base"))[..12];
        string actual = "exit " + run.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n"
            + run.Output.Replace(baseSha, "<sha>", StringComparison.Ordinal)
                .Replace(scenario.Repository, "<repo>", StringComparison.Ordinal)
                .Replace(EmbeddedPackageVersion.PackageVersion, "<version>", StringComparison.Ordinal);
        Assert.True(run.ExitCode is 0, run.Describe());
        string header = actual.Split('\n')[1];
        Assert.StartsWith("<!-- sy11a-arch pack ", header, StringComparison.Ordinal);
        Assert.DoesNotContain(" | profile", header, StringComparison.Ordinal);
        if (name is "pack-diff")
        {
            Assert.Contains(" | diff base <sha> | semantic: not built -->", header, StringComparison.Ordinal);
        }

        if (name is "pack")
        {
            // The scenario really has a metric_debt item and metrics over the watch line, so that the golden covers what profile mode changes.
            Assert.Contains("## Debt\n- Core -> [L:Legacy] [migration] debt\n- M:Shop.Core.Hub.Use(System.Boolean) (App): cc=40\n## Metrics\n", actual, StringComparison.Ordinal);
            Assert.Contains(" maintainability_index ", actual, StringComparison.Ordinal);
            Assert.Contains(" class_coupling ", actual, StringComparison.Ordinal);
            Assert.Contains(" depth_of_inheritance ", actual, StringComparison.Ordinal);
            Assert.DoesNotContain("report only", actual, StringComparison.Ordinal);
        }

        if (Environment.GetEnvironmentVariable(UpdateVariable) is "1")
        {
            string directory = Path.Combine(SourceDirectory(), "Golden", "Workspace");
            _ = Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, name + ".txt"), actual, Token);
            return;
        }

        string golden = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Golden", "Workspace", name + ".txt"), Token);
        Assert.Equal(golden, actual);
    }

    private static string[] Arguments(string name, WorkspaceScenario scenario)
    {
        return name switch
        {
            "pack" => ["pack", scenario.CodePath, "--target", scenario.Solution],
            "pack-diff" => ["pack", "--diff", "--base", "base", "--target", scenario.Solution],
            "rules" => ["rules", "Shop.Core", "--target", scenario.Solution],
            "similar" => ["similar", scenario.CodePath, "--target", scenario.Solution],
            "refs" => ["refs", "Shop.Core.Level1", "--target", scenario.Solution],
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "unknown command"),
        };
    }

    // The source directory of this project, found from the output directory, so that the goldens are written to the source tree and not to bin.
    private static string SourceDirectory()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, ProjectFile)))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException(ProjectFile + " not found above " + AppContext.BaseDirectory);
    }
}
