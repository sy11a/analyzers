using System.Text.Json;

namespace Sy11a.Arch.Tests;

/// <summary>
/// #1372: <c>sy11a-arch check --affected</c> leaves the untracked files under its own artifacts root
/// (<c>artifacts/sy11a-arch/</c>, the default report of an earlier run among them) out of <c>sy11a.changedFiles</c>; a tracked
/// file there and every other tool's artifacts still count. #1368 C3: the arch has no empty change set short-circuit (#1403),
/// so an empty change set still loads the workspace and its report still carries the whole-solution pass (the SYA1003
/// namespace cycle of the fixture). Since #1405 that error-level cycle makes every one of these nothing-affected runs exit 1,
/// as <c>--full</c> does; these rows check that exit only as the sign the run finished, and
/// <see cref="CheckNothingAffectedTests"/> pins the empty change set's status, its exit and the cycle itself. The fixture is <see cref="CheckFixtures.SplitNamespaceRepositoryAsync"/> with
/// <c>artifacts/</c> taken out of its <c>.gitignore</c>, so the artifacts are untracked files git reports.
/// </summary>
public sealed class CheckAffectedArtifactsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string SarifOf(TempDirectory directory) => directory.Combine("artifacts", "sy11a-arch", "check.sarif");

    // The fixture repository with artifacts/ no longer ignored, committed; returns the solution.
    private static async Task<string> RepositoryAsync(TempDirectory directory)
    {
        string solution = await CheckFixtures.SplitNamespaceRepositoryAsync(directory, Token);
        _ = directory.WriteFile(".gitignore", "bin/\nobj/\n");
        await ReportFixtures.CommitAllAsync(directory, "artifacts are not ignored", Token);
        return solution;
    }

    // A full run writes the default report (artifacts/sy11a-arch/check.sarif, untracked) and an earlier run left a file under
    // the root: the affected run against HEAD has no changed file. It exits 1 on the fixture's cycle (#1405).
    [Fact]
    public async Task Check_TheArchsOwnUntrackedOutputIsNotAChangeAsync()
    {
        using TempDirectory directory = new();
        string solution = await RepositoryAsync(directory);
        _ = directory.WriteFile("artifacts/sy11a-arch/run/clones.json", "{}");
        CommandRun full = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution);
        Assert.True(full.ExitCode is 1, full.Describe());
        Assert.True(File.Exists(SarifOf(directory)), full.Describe());

        CommandRun affected = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "HEAD", solution);

        Assert.True(affected.ExitCode is 1, affected.Describe());
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(SarifOf(directory), Token));
        Assert.Empty(ChangedFilesOf(document));
    }

    // A tracked file under artifacts/sy11a-arch/ is the repository's own, and the other tools' roots and the files right under
    // artifacts/ are not the arch's: all of them count; only the arch's own untracked file is left out. None of them is in a
    // project, so the run is still nothing-affected and exits 1 on the fixture's SYA1003 cycle (#1405).
    [Fact]
    public async Task Check_ATrackedFileThereAndOtherToolsArtifactsStillCountAsync()
    {
        // The report goes outside the repository, under the temp directory's own parent.
        using TempDirectory directory = new("wrap");
        string solution = await RepositoryAsync(directory);
        _ = directory.WriteFile("artifacts/sy11a-arch/baseline.json", "{}");
        await ReportFixtures.CommitAllAsync(directory, "tracked artifact", Token);
        _ = directory.WriteFile("artifacts/sy11a-arch/baseline.json", "{ \"changed\": true }");
        _ = directory.WriteFile("artifacts/sy11a-arch/run/clones.json", "{}");
        _ = directory.WriteFile("artifacts/sy11a-lint/check.sarif", "{}");
        _ = directory.WriteFile("artifacts/sy11a-test/run/Lib.Tests/coverage.cobertura.0a1b.xml", "<coverage />");
        _ = directory.WriteFile("artifacts/other.txt", "o");
        string output = Path.Combine(Path.GetDirectoryName(directory.Path)!, "out", "check.sarif");

        CommandRun affected = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "HEAD", "--output", output, solution);

        Assert.True(affected.ExitCode is 1, affected.Describe());
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(output, Token));
        Assert.Equal(
            [
                "artifacts/other.txt",
                "artifacts/sy11a-arch/baseline.json",
                "artifacts/sy11a-lint/check.sarif",
                "artifacts/sy11a-test/run/Lib.Tests/coverage.cobertura.0a1b.xml",
            ],
            ChangedFilesOf(document),
            StringComparer.Ordinal);
    }

    // No short-circuit: a clean tree against HEAD (an empty change set) still loads the workspace: its phase line is
    // there and the short-circuit's is not.
    [Fact]
    public async Task Check_AnEmptyChangeSetStillLoadsTheWorkspaceAsync()
    {
        using TempDirectory directory = new();
        string solution = await RepositoryAsync(directory);
        Dictionary<string, string> phaseTimings = new(StringComparer.Ordinal) { ["SY11A_PHASE_TIMINGS"] = "1" };

        CommandRun affected = await CommandRunner.RunAsync(
            "dotnet", [ArchTool.ToolPath, "check", "--affected", "--base", "HEAD", solution], directory.Path, phaseTimings, Token);

        Assert.True(affected.ExitCode is 1, affected.Describe());
        Assert.Contains("phase: workspace ", affected.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("phase: short-circuit-empty-change-set", affected.Error, StringComparison.Ordinal);
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(SarifOf(directory), Token));
        Assert.Empty(ChangedFilesOf(document));
    }

    private static JsonElement PropertiesOf(JsonDocument document)
        => document.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0].GetProperty("properties");

    private static string?[] ChangedFilesOf(JsonDocument document)
        => [.. PropertiesOf(document).GetProperty("sy11a.changedFiles").EnumerateArray().Select(e => e.GetString())];
}
