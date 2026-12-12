using Sy11a.Gate.Tests;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1369 S4-1a: <see cref="ToolRunDirectories.Delete"/>, the removal of a sandboxed step's per-run directory, moved into the
/// gate from the arch's RunDirectories so that sy11a-test removes its folders the same way. A directory and everything in it
/// is gone afterwards; a directory that is not there is no failure (a run that passed never fails on its cleanup); no
/// directory at all is a programming error. Vacuity: on the base commit <c>ToolRunDirectories</c> does not exist (the class
/// does not compile).
/// </summary>
public sealed class ToolRunDirectoriesTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    // #1369 S4-1a: a run directory with a nested tree is removed whole, and one that is already gone is no failure.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Delete_RemovesTheDirectory_AndAMissingOneIsNoFailure(bool exists)
    {
        string directory = _temp.Combine("run");
        if (exists)
        {
            _ = _temp.WriteFile(Path.Combine("run", "http-cache", "entry"), "cached");
        }

        ToolRunDirectories.Delete(new DirectoryInfo(directory));

        Assert.False(Directory.Exists(directory), "the run directory is still there");
    }

    // #1369 S4-1a: no directory is ArgumentNullException naming the parameter.
    [Fact]
    public void Delete_OfNoDirectory_ThrowsArgumentNullException()
    {
        ArgumentNullException refusal = Assert.Throws<ArgumentNullException>(() => ToolRunDirectories.Delete(runDirectory: null!));

        Assert.Equal("runDirectory", refusal.ParamName);
    }
}
