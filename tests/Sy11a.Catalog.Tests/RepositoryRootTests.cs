using Sy11a.Catalog.Cli;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Catalog.Tests;

/// <summary>
/// The catalog's repository root (#1219 item 5): a probe that refuses (no trusted git, a start failure, a timeout) fails
/// closed - null and the refusal on stderr, which the commands turn into exit 2 - instead of taking the current directory
/// as the root; a probe that finds no repository keeps that fallback. The console and the current directory are process wide.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class RepositoryRootTests
{
    private static async Task<(string? Root, string Error)> ResolveAsync(Func<string, GitProbeResult> probe)
    {
        TextWriter previous = Console.Error;
        await using StringWriter error = new();
        Console.SetError(error);
        try
        {
            string? root = await RepositoryRoot.ResolveAsync(probe);
            return (root, error.ToString());
        }
        finally
        {
            Console.SetError(previous);
        }
    }

    [Fact]
    public async Task ResolveAsync_WithARefusedProbe_ReturnsNullAndNamesTheRefusalOnStderrAsync()
    {
        (string? root, string error) = await ResolveAsync(_ => GitProbeResult.Refused("git is not trusted here"));

        Assert.Null(root);
        Assert.Contains("the repository root cannot be verified: git is not trusted here", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveAsync_WithAProbeThatFindsNoRepository_KeepsTheCurrentDirectoryAsync()
    {
        (string? root, string error) = await ResolveAsync(_ => GitProbeResult.NoRepository());

        Assert.Equal(Environment.CurrentDirectory, root);
        Assert.Equal(string.Empty, error);
    }

    [Fact]
    public async Task ResolveAsync_WithAToplevel_ReturnsItAsync()
    {
        string asked = string.Empty;

        (string? root, _) = await ResolveAsync(directory =>
        {
            asked = directory;
            return GitProbeResult.Toplevel("/the/repository");
        });

        Assert.Equal("/the/repository", root);
        Assert.Equal(Environment.CurrentDirectory, asked);
    }

    [Fact]
    public async Task ResolveAsync_WithAProbeThatAnswersNothing_ReturnsNullAndNamesTheMissingAnswerOnStderrAsync()
    {
        (string? root, string error) = await ResolveAsync(_ => null!);

        Assert.Null(root);
        Assert.Contains("the git probe gave no answer", error, StringComparison.Ordinal);
    }
}
