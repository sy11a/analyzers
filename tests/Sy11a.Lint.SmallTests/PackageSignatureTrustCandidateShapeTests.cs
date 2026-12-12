using System.Runtime.Versioning;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The candidate shape of <see cref="PackageSignatureTrust.TryGetCandidate"/>: only
/// <c>&lt;id&gt;/&lt;plain version&gt;/analyzers/dotnet/[roslynX.Y/]cs/&lt;file&gt;.dll</c> under the packages root is a candidate.
/// </summary>
public sealed class PackageSignatureTrustCandidateShapeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-sigshape-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Repository => Path.Combine(_root, "repo");

    private string PackagesRoot => Path.Combine(_root, "packages");

    private TrustRoots Trust => new(PackagesRoot, Path.Combine(_root, "dotnet"), "10.0.0", Repository);

    private string Place(string relative)
    {
        string path = Path.Combine(PackagesRoot, relative);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }

    [Theory]
    [InlineData("some.package/1.0.0/analyzers/dotnet/cs/A.dll")]
    [InlineData("some.package/1.0.0-beta.1/analyzers/dotnet/cs/A.dll")]
    [InlineData("some.package/1.0.0/ANALYZERS/Dotnet/CS/A.DLL")]
    [InlineData("some.package/1.0.0/analyzers/dotnet/roslyn4.7/cs/A.dll")]
    [InlineData("some.package/1.0.0/analyzers/dotnet/Roslyn4.14/CS/A.dll")]
    public void TryGetCandidate_ADllInTheExactShape_IsACandidateWithItsPackageAndEntry(string relative)
    {
        string dll = Place(relative);

        bool found = PackageSignatureTrust.TryGetCandidate(Trust, dll, out PackageSignatureTrust.Candidate? candidate);

        Assert.True(found);
        Assert.NotNull(candidate);
        Assert.Equal("some.package", candidate.Id);
        Assert.Equal(relative.Split('/')[1], candidate.Version);
        Assert.Equal(string.Join('/', relative.Split('/')[2..]), candidate.ZipEntryPath);
    }

    [Theory]
    [InlineData("some.package/1.0.0/analyzers/dotnet/A.dll")]
    [InlineData("some.package/1.0.0/analyzers/dotnet/cs/sub/roslyn4.7/A.dll")]
    [InlineData("some.package/1.0.0/analyzers/dotnet/roslyn4.7/cs/deeper/A.dll")]
    [InlineData("some.package/A.dll")]
    public void TryGetCandidate_ADllAtAnotherDepth_IsNoCandidate(string relative)
    {
        Assert.False(PackageSignatureTrust.TryGetCandidate(Trust, Place(relative), out PackageSignatureTrust.Candidate? candidate));
        Assert.Null(candidate);
    }

    [Theory]
    [InlineData("some.package/1.0.0/analyzers/dotnet/vb/A.dll")]
    [InlineData("some.package/1.0.0/analyzers/dotnet/fs/A.dll")]
    [InlineData("some.package/1.0.0/analyzers/dotnet/roslyn4.7/vb/A.dll")]
    [InlineData("some.package/1.0.0/analyzers/dotnet/cs/roslyn4.7/A.dll")]
    [InlineData("some.package/1.0.0/tools/dotnet/cs/A.dll")]
    [InlineData("some.package/1.0.0/analyzers/other/cs/A.dll")]
    [InlineData("some.package/1.0.0/analyzers/dotnet/roslyn4.7/cs/A.dll/B.dll")]
    public void TryGetCandidate_AnotherFolderLayout_IsNoCandidate(string relative) =>
        Assert.False(PackageSignatureTrust.TryGetCandidate(Trust, Place(relative), out _));

    [Theory]
    [InlineData("some.package/v1/analyzers/dotnet/cs/A.dll")]
    [InlineData("some.package/1.0/analyzers/dotnet/cs/A.dll")]
    [InlineData("some.package/latest/analyzers/dotnet/cs/A.dll")]
    [InlineData("some.package/1.0.0/analyzers/dotnet/roslynX/cs/A.dll")]
    [InlineData("some.package/1.0.0/analyzers/dotnet/net8.0/cs/A.dll")]
    public void TryGetCandidate_ANonPlainVersionOrANonRoslynBand_IsNoCandidate(string relative) =>
        Assert.False(PackageSignatureTrust.TryGetCandidate(Trust, Place(relative), out _));

    [Theory]
    [InlineData("some.package/1.0.0/analyzers/dotnet/cs/A.txt")]
    [InlineData("some.package/1.0.0/analyzers/dotnet/cs/A")]
    [InlineData("some.package/1.0.0/analyzers/dotnet/cs/A.dll.config")]
    [InlineData("some.package/1.0.0/analyzers/dotnet/cs/A.resources.dll")]
    [InlineData("some.package/1.0.0/analyzers/dotnet/roslyn4.7/cs/A.RESOURCES.DLL")]
    public void TryGetCandidate_ASatelliteOrANonDllFile_IsNoCandidate(string relative) =>
        Assert.False(PackageSignatureTrust.TryGetCandidate(Trust, Place(relative), out _));

    [Fact]
    public void TryGetCandidate_ThePackagesRootItself_IsNoCandidate()
    {
        _ = Directory.CreateDirectory(PackagesRoot);

        Assert.False(PackageSignatureTrust.TryGetCandidate(Trust, PackagesRoot, out _));
    }

    [Fact]
    public void TryGetCandidate_ADllOutsideThePackagesRoot_IsNoCandidate()
    {
        string outside = Path.Combine(_root, "elsewhere", "some.package", "1.0.0", "analyzers", "dotnet", "cs", "A.dll");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(outside)!);
        File.WriteAllText(outside, "x");

        Assert.False(PackageSignatureTrust.TryGetCandidate(Trust, outside, out _));
    }

    [Fact]
    public void TryGetCandidate_TrustRootsThatAreNotValid_AreNeverACandidate()
    {
        string dll = Place("some.package/1.0.0/analyzers/dotnet/cs/A.dll");
        TrustRoots invalid = new(string.Empty, string.Empty, sdkVersion: null);

        Assert.False(PackageSignatureTrust.TryGetCandidate(invalid, dll, out _));
    }

    // #841: on Unix a backslash is part of a name, so `some.package\1.0.0\...` is one file name in the packages root, never the layout.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void TryGetCandidate_OnUnixABackslashSpelledLayout_IsNoCandidate()
    {
        string dll = Place("some.package\\1.0.0\\analyzers\\dotnet\\cs\\A.dll");

        Assert.False(PackageSignatureTrust.TryGetCandidate(Trust, dll, out _));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void TryGetCandidate_OnUnixABackslashInsideAFolderName_IsNoCandidate()
    {
        string dll = Place("some.package/1.0.0/analyzers/dotnet/c\\s/A.dll");

        Assert.False(PackageSignatureTrust.TryGetCandidate(Trust, dll, out _));
    }

    [Fact]
    public void TryGetCandidate_ADotDotSegment_IsNoCandidate()
    {
        string dll = Place("some.package/1.0.0/analyzers/dotnet/cs/A.dll");
        string spelled = Path.Combine(PackagesRoot, "some.package", "1.0.0", "analyzers", "dotnet", "roslyn4.7", "..", "cs", "A.dll");

        Assert.True(PackageSignatureTrust.TryGetCandidate(Trust, dll, out _), "control: the plain spelling is a candidate");
        Assert.False(PackageSignatureTrust.TryGetCandidate(Trust, spelled, out _));
    }
}
