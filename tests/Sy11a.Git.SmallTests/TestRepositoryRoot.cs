namespace Sy11a.Git.SmallTests;

/// <summary>
/// The root of the repository the rules read git objects from. The small tests read no git object, so the root is a directory
/// no repository lives at: a read that ever reaches it fails closed, as the SYG-GIT problem, and never answers from the tree
/// the test happens to run in.
/// </summary>
internal static class TestRepositoryRoot
{
    public static string None { get; } = Path.Combine(Path.GetTempPath(), "sy11a-git-no-repository");
}
