using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class ResolveGraphTargetTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("App.csproj")]
    [InlineData("App.slnx")]
    [InlineData("App.SLNX")]
    public void ResolveGraphTarget_EntryFile_IsReturnedAsIs(string name)
    {
        string file = _temp.WriteFile(name, "<Project />");

        Assert.Equal(file, CommonSteps.ResolveGraphTarget(file));
    }

    [Fact]
    public void ResolveGraphTarget_NonEntryFile_Throws()
    {
        string file = _temp.WriteFile("notes.txt", "text");

        _ = Assert.Throws<AffectedException>(() => CommonSteps.ResolveGraphTarget(file));
    }

    [Fact]
    public void ResolveGraphTarget_DirectoryWithOneEntryFile_ReturnsIt()
    {
        string entry = _temp.WriteFile("App.slnx", "<Solution />");
        _ = _temp.WriteFile("README.md", "readme");

        Assert.Equal(entry, CommonSteps.ResolveGraphTarget(_temp.Path));
    }

    [Fact]
    public void ResolveGraphTarget_DirectoryWithoutEntryFiles_Throws()
    {
        _ = _temp.WriteFile("README.md", "readme");

        _ = Assert.Throws<AffectedException>(() => CommonSteps.ResolveGraphTarget(_temp.Path));
    }

    [Fact]
    public void ResolveGraphTarget_DirectoryWithTwoEntryFiles_Throws()
    {
        _ = _temp.WriteFile("a.sln", string.Empty);
        _ = _temp.WriteFile("b.csproj", "<Project />");

        AffectedException exception = Assert.Throws<AffectedException>(() => CommonSteps.ResolveGraphTarget(_temp.Path));

        Assert.EndsWith("found: a.sln, b.csproj", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveGraphTarget_EntryFileInSubdirectory_IsNotConsidered()
    {
        _ = _temp.WriteFile(Path.Combine("sub", "Lib.csproj"), "<Project />");

        _ = Assert.Throws<AffectedException>(() => CommonSteps.ResolveGraphTarget(_temp.Path));

        string top = _temp.WriteFile("App.slnx", "<Solution />");

        Assert.Equal(top, CommonSteps.ResolveGraphTarget(_temp.Path));
    }
}
