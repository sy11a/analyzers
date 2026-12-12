namespace Sy11a.Lint.EndToEndTests;

// The mutation summary of `sy11a-test mutate`, printed between the Markdown report and the sarif line.
public sealed partial class CheckEndToEndTests
{
    [Fact]
    public async Task FreshMutateJson_IsPrintedBetweenTheReportAndTheSarifLineAsync()
    {
        _repo.CopyFixture("Clean", "Clean");
        await Git.InitAsync(_repo.Root);
        _ = await Git.RunAsync(_repo.Root, "add", "-A");
        _ = await Git.RunAsync(_repo.Root, "commit", "-q", "-m", "fixture");
        string head = await Git.RunAsync(_repo.Root, "rev-parse", "HEAD");
        _repo.WriteFile(
            Path.Combine("artifacts", "sy11a-test", "mutate.json"),
            $$"""{ "head": "{{head}}", "base": null, "baseRef": null, "survivors": [], "counts": {}, "runs": [] }""");

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(0);
        string[] lines = run.Stdout.TrimEnd().Split('\n', StringSplitOptions.TrimEntries);
        int heading = Array.IndexOf(lines, "## Mutation testing (report only)");
        int details = Array.IndexOf(lines, "Details: artifacts/sy11a-test/mutate.json.");
        Assert.True(heading > 0, run.Describe());
        Assert.StartsWith("sy11a-lint: clean", lines[0], StringComparison.Ordinal);
        Assert.Equal($"From sy11a-test mutate on {head[..12]}, no base.", lines[heading + 1]);
        Assert.True(details > heading, run.Describe());
        Assert.Equal("sarif: " + run.SarifPath, lines[^1]);
        Assert.Equal(lines.Length - 2, details);
    }
}
