using System.Runtime.Versioning;
using Sy11a.Lint.Cli;

namespace Sy11a.Lint.Tests;

public sealed class MutateSummaryWriterTests : IAsyncLifetime
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-mutate-").FullName;
    private string _head = string.Empty;

    public async ValueTask InitializeAsync()
    {
        await Git.InitAsync(_root);
        await File.WriteAllTextAsync(Path.Combine(_root, "a.txt"), "a", TestContext.Current.CancellationToken);
        _ = await Git.RunAsync(_root, "add", "-A");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "initial");
        _head = await Git.RunAsync(_root, "rev-parse", "HEAD");
    }

    public ValueTask DisposeAsync()
    {
        foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
        return ValueTask.CompletedTask;
    }

    // The path of mutate.json under the root, its directory created.
    private string MutateJsonPath()
    {
        string path = Path.Combine(_root, "artifacts", "sy11a-test", "mutate.json");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    private static string[] Lines(string text) => text.TrimEnd().Split('\n', StringSplitOptions.TrimEntries);

    [Fact]
    public async Task RenderAsync_NoFile_IsEmptyAsync()
    {
        string text = await MutateSummaryWriter.RenderAsync(_root, TestContext.Current.CancellationToken);

        Assert.Equal(string.Empty, text);
    }

    [Fact]
    public async Task RenderAsync_FreshFile_IsTheFullSectionAsync()
    {
        await File.WriteAllTextAsync(MutateJsonPath(), $$"""
            {
              "head": "{{_head}}", "base": null, "baseRef": null,
              "survivors": [ { "file": "src/A.cs", "startLine": 10, "mutator": "Arithmetic", "methodComplexity": 7 } ],
              "counts": { "survivedMutants": 1, "survivedLines": 1, "droppedByCap": 0, "noFastTest": 0 },
              "runs": [ { "productionProject": "src/A/A.csproj", "tier": "small", "mutants": 42, "score": 0.8333 } ]
            }
            """, TestContext.Current.CancellationToken);

        string text = await MutateSummaryWriter.RenderAsync(_root, TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                "## Mutation testing (report only)",
                $"From sy11a-test mutate on {_head[..12]}, no base.",
                "Survivors listed: 1. Survived mutants: 1 on 1 lines; dropped by the cap: 0; no fast test reaches: 0.",
                "| Production project | Tier | Mutants | Tested | Score |",
                "|---|---|---|---|---|",
                "| src/A/A.csproj | small | 42 | n/a | 83.3% |",
                "Top survivors:",
                "- src/A.cs:10 Arithmetic (CC 7)",
                "Details: artifacts/sy11a-test/mutate.json.",
            ],
            Lines(text));
    }

    [Fact]
    public async Task RenderAsync_StaleHead_IsTheStaleLineAsync()
    {
        await File.WriteAllTextAsync(MutateJsonPath(), """{ "head": "aaaaaaaaaaaabbbbbbbbbbbbbbbbbbbbbbbbbbbb" }""", TestContext.Current.CancellationToken);

        string text = await MutateSummaryWriter.RenderAsync(_root, TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                "## Mutation testing (report only)",
                $"Stale: from aaaaaaaaaaaa, not the current HEAD {_head[..12]}; run sy11a-test mutate again.",
            ],
            Lines(text));
    }

    [Fact]
    public async Task RenderAsync_UnparseableFile_IsTheUnreadableLineAsync()
    {
        await File.WriteAllTextAsync(MutateJsonPath(), "not json", TestContext.Current.CancellationToken);

        string text = await MutateSummaryWriter.RenderAsync(_root, TestContext.Current.CancellationToken);

        string[] lines = Lines(text);
        Assert.Equal(2, lines.Length);
        Assert.Equal("## Mutation testing (report only)", lines[0]);
        Assert.StartsWith("artifacts/sy11a-test/mutate.json is not readable: ", lines[1], StringComparison.Ordinal);
        Assert.EndsWith(".", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task RenderAsync_FileThatCannotBeRead_IsTheUnreadableLineAsync()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "File permissions do not stop this user from reading.");
        await File.WriteAllTextAsync(MutateJsonPath(), "{}", TestContext.Current.CancellationToken);
        string path = Path.Combine(_root, "artifacts", "sy11a-test", "mutate.json");
        File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            string text = await MutateSummaryWriter.RenderAsync(_root, TestContext.Current.CancellationToken);

            string[] lines = Lines(text);
            Assert.Equal(2, lines.Length);
            Assert.Equal("## Mutation testing (report only)", lines[0]);
            Assert.StartsWith("artifacts/sy11a-test/mutate.json is not readable: ", lines[1], StringComparison.Ordinal);
            Assert.Contains("Access to the path", lines[1], StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public async Task RenderAsync_FileWithoutHead_IsTheUnreadableLineAsync()
    {
        await File.WriteAllTextAsync(MutateJsonPath(), "{}", TestContext.Current.CancellationToken);

        string text = await MutateSummaryWriter.RenderAsync(_root, TestContext.Current.CancellationToken);

        Assert.Equal("artifacts/sy11a-test/mutate.json is not readable: missing or empty `head`.", Lines(text)[1]);
    }

    [Fact]
    public async Task RenderAsync_NotAGitRepository_IsStaleWithUnknownHeadAsync()
    {
        string plain = Directory.CreateTempSubdirectory("sy11a-mutate-plain-").FullName;
        try
        {
            string dir = Path.Combine(plain, "artifacts", "sy11a-test");
            _ = Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(Path.Combine(dir, "mutate.json"), """{ "head": "aaaaaaaaaaaabbbb" }""", TestContext.Current.CancellationToken);

            string text = await MutateSummaryWriter.RenderAsync(plain, TestContext.Current.CancellationToken);

            Assert.Equal(
                "Stale: from aaaaaaaaaaaa, not the current HEAD (unknown); run sy11a-test mutate again.",
                Lines(text)[1]);
        }
        finally
        {
            Directory.Delete(plain, recursive: true);
        }
    }
}
