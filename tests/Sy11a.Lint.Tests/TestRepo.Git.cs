using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The git part of <see cref="TestRepo"/>: it runs a real git, so it stays in the large tier and is not linked into the small one.
/// </summary>
internal sealed partial class TestRepo
{
    /// <summary>
    /// Makes <see cref="Root"/> a git repository, adds the files to the index and loads git's file list.
    /// </summary>
    public async Task TrackAsync(params string[] fullPaths)
    {
        if (!Directory.Exists(Path.Combine(Root, ".git")))
        {
            await Git.InitAsync(Root);
        }

        foreach (string path in fullPaths)
        {
            _ = await Git.RunAsync(Root, "add", "-f", "--", path);
        }

        Tracked = await TrackedFiles.LoadAsync(Root, TestContext.Current.CancellationToken);
    }
}
