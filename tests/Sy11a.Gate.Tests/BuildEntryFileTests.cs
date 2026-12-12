using Sy11a.Gate.Affected;

namespace Sy11a.Gate.Tests;

public sealed class BuildEntryFileTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-entry-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("App.sln", true)]
    [InlineData("App.slnx", true)]
    [InlineData("App.slnf", true)]
    [InlineData("App.csproj", true)]
    [InlineData("App.fsproj", true)]
    [InlineData("App.CSPROJ", true)]
    [InlineData("App.SLNX", true)]
    [InlineData("proj", false)]
    [InlineData("App.", false)]
    [InlineData("notes.txt", false)]
    public void IsBuildEntry_DecidesByTheExtension(string name, bool expected)
        => Assert.Equal(expected, BuildEntryFile.IsBuildEntry(name));

    [Theory]
    [InlineData("App.sln")]
    [InlineData("App.slnx")]
    [InlineData("App.slnf")]
    [InlineData("App.csproj")]
    [InlineData("App.fsproj")]
    [InlineData("App.SLNX")]
    public void Resolve_EntryFile_IsReturnedAsIs(string name)
    {
        string file = Write(name);

        Assert.Equal(file, BuildEntryFile.Resolve(file));
    }

    [Fact]
    public void Resolve_NonEntryFile_Throws()
    {
        string file = Write("notes.txt");

        AffectedException exception = Assert.Throws<AffectedException>(() => BuildEntryFile.Resolve(file));

        Assert.Contains("is not a solution or project file", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_DirectoryWithOneEntry_ReturnsItsFullPath()
    {
        string entry = Write("App.slnx");
        _ = Write("README.md");

        Assert.Equal(entry, BuildEntryFile.Resolve(_root));
    }

    [Fact]
    public void Resolve_DirectoryWithoutEntries_ThrowsWithFoundNone()
    {
        _ = Write("README.md");

        AffectedException exception = Assert.Throws<AffectedException>(() => BuildEntryFile.Resolve(_root));

        Assert.Equal(
            $"the directory has no / several project or solution files; name one ({_root}); found: none",
            exception.Message);
    }

    [Fact]
    public void Resolve_DirectoryWithSeveralEntries_ListsTheNamesInOrdinalOrder()
    {
        _ = Write("b.slnx");
        _ = Write("A.sln");

        AffectedException exception = Assert.Throws<AffectedException>(() => BuildEntryFile.Resolve(_root));

        Assert.Equal(
            $"the directory has no / several project or solution files; name one ({_root}); found: A.sln, b.slnx",
            exception.Message);
    }

    [Fact]
    public void Resolve_EntryInSubdirectory_IsIgnored()
    {
        _ = Write(Path.Combine("sub", "Lib.csproj"));

        AffectedException exception = Assert.Throws<AffectedException>(() => BuildEntryFile.Resolve(_root));

        Assert.EndsWith("found: none", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_FileNamedProjWithoutADot_IsNotAnEntry()
    {
        _ = Write("proj");

        AffectedException exception = Assert.Throws<AffectedException>(() => BuildEntryFile.Resolve(_root));

        Assert.EndsWith("found: none", exception.Message, StringComparison.Ordinal);
    }

    private string Write(string relative)
    {
        string full = Path.Combine(_root, relative);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, string.Empty);
        return full;
    }
}
