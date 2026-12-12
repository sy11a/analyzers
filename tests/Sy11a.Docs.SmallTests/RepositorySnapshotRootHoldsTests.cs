using Sy11a.Docs.Repository;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The root-holds guard of the snapshot (#1005): whether the real path of the start directory lies at or below the real
/// path of the root git named — the ordinary answers (a start below the root, a start equal to it, a start outside it,
/// the case where the file system tells it apart) and the shapes the guard itself fails closed on: a path the system
/// refuses to name (an embedded NUL) and one too long for it to name (a resolution of null). The run pre-empts the last
/// two — git ran in the start directory and printed the root — so these rows drive them alone.
/// </summary>
public sealed class RepositorySnapshotRootHoldsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sy11a-docs-root-holds-" + Guid.NewGuid().ToString("N"));

    public RepositorySnapshotRootHoldsTests()
    {
        // The roads of the rows, on the disk: a repository with a guide below it and a second spelling of its docs
        // directory beside the one the start names, and a place outside the repository.
        _ = Directory.CreateDirectory(Path.Combine(_root, "repo", "guide"));
        _ = Directory.CreateDirectory(Path.Combine(_root, "repo", "docs"));
        _ = Directory.CreateDirectory(Path.Combine(_root, "repo", "Docs"));
        _ = Directory.CreateDirectory(Path.Combine(_root, "elsewhere"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // The ordinary answers: the start directory below the root, and the start directory the root itself.
    [Fact]
    public void AStartDirectoryBelowTheRootIsHeld()
        => Assert.True(RepositorySnapshot.RootHoldsStartDirectory(Path.Combine(_root, "repo", "guide"), Path.Combine(_root, "repo")));

    [Fact]
    public void AStartDirectoryEqualToTheRootIsHeld()
        => Assert.True(RepositorySnapshot.RootHoldsStartDirectory(Path.Combine(_root, "repo"), Path.Combine(_root, "repo")));

    // A start directory in another tree of the same holder: the root does not hold it.
    [Fact]
    public void AStartDirectoryOutsideTheRootIsNotHeld()
        => Assert.False(RepositorySnapshot.RootHoldsStartDirectory(Path.Combine(_root, "elsewhere"), Path.Combine(_root, "repo")));

    // The case counts only where the file system tells it apart: on Linux a root spelled `Docs` is another directory
    // than the real `docs` the start names, so it does not hold the start. Where the file system ignores the case the
    // two spellings name one directory, so the row runs only where the case counts.
    [Fact]
    public void ARootSpelledWithAnotherCaseThanTheStartDirectoryDoesNotHoldItWhereTheCaseCounts()
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(),
            "the file system ignores the case, so the other spelling is the same directory");
        Assert.False(RepositorySnapshot.RootHoldsStartDirectory(Path.Combine(_root, "repo", "docs"), Path.Combine(_root, "repo", "Docs")));
    }

    // A character no path may hold, in the start directory and in the root: the system refuses to name it, and the one
    // catch of the guard answers false. The run never hands the guard such a spelling — git cannot run in it and cannot
    // print it — so this row reaches the catch alone.
    [Fact]
    public void AStartDirectoryWithAnEmbeddedNulIsNotHeld()
        => Assert.False(RepositorySnapshot.RootHoldsStartDirectory(Path.Combine(_root, "repo") + "\0sub", Path.Combine(_root, "repo")));

    [Fact]
    public void ARootWithAnEmbeddedNulIsNotHeld()
        => Assert.False(RepositorySnapshot.RootHoldsStartDirectory(Path.Combine(_root, "repo", "guide"), Path.Combine(_root, "repo") + "\0root"));

    // A path over PATH_MAX made of short names: the walk of the resolution cannot name it either, so it resolves to
    // null and the answer fails closed — the arm the run pre-empts (git names a root it resolved itself), driven by
    // this row alone.
    [Fact]
    public void AStartTooLongForTheSystemToNameIsNotHeld()
    {
        string tooLong = Path.Combine(_root, "repo") + "/" + string.Concat(Enumerable.Repeat("d123/", 1_250));

        Assert.True(tooLong.Length > 4_096);
        Assert.False(RepositorySnapshot.RootHoldsStartDirectory(tooLong, Path.Combine(_root, "repo")));
    }

    // The empty spelling resolves to the empty path, not to a real one: the run pre-empts it (the empty root
    // LoadAsync refuses before the guard, and git cannot run in an empty start directory), and the folded answer of
    // the guard is false all the same.
    [Fact]
    public void AnEmptyStartIsNotHeld()
        => Assert.False(RepositorySnapshot.RootHoldsStartDirectory(string.Empty, Path.Combine(_root, "repo")));
}
