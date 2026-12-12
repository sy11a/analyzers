using System.IO.Compression;
using System.Text;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1340: <see cref="SignedNuspecIdentity.Matches"/> holds a verified nupkg to the id and version of its folder: the one
/// root-level nuspec, at most 1 MiB, parsed with DTDs prohibited, must have a <c>package</c> root whose metadata names
/// the same id (case-insensitive) and version (normalized). The nupkgs are zips built in a per-test temporary directory.
/// Every refusal row first shows its twin, differing only in the hardened aspect, matching: a false that is not the
/// hardening (a broken fixture, a wrong id) fails the twin.
/// </summary>
public sealed class SignedNuspecIdentityMatchesTests : IDisposable
{
    private const string Id = "Microsoft.CodeAnalysis.NetAnalyzers";
    private const string Version = "10.0.6";
    private const string NuspecName = Id + ".nuspec";
    private const int OneMiB = 1024 * 1024;

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void ANupkgWhoseNuspecNamesTheFolderIdAndVersion_Matches()
        => Assert.True(SignedNuspecIdentity.Matches(Nupkg("match", (NuspecName, Nuspec())), Id, Version));

    [Fact]
    public void AnIdThatDiffersOnlyInCase_Matches()
    {
        string nupkg = Nupkg("case", (NuspecName, Nuspec()));

        Assert.True(SignedNuspecIdentity.Matches(nupkg, Id.ToLowerInvariant(), Version));
        Assert.True(SignedNuspecIdentity.Matches(nupkg, Id.ToUpperInvariant(), Version));
    }

    [Fact]
    public void AFolderVersionWithAFourthPartOfZero_MatchesTheThreePartNuspecVersion()
        => Assert.True(SignedNuspecIdentity.Matches(Nupkg("fourth", (NuspecName, Nuspec())), Id, "10.0.6.0"));

    [Fact]
    public void AVersionThatDiffers_DoesNotMatch()
        => AssertMatchesTheFolderButNot(Nupkg("version", (NuspecName, Nuspec())), Id, "10.0.7");

    [Fact]
    public void AnIdThatDiffers_DoesNotMatch()
        => AssertMatchesTheFolderButNot(Nupkg("id", (NuspecName, Nuspec())), "Microsoft.CodeAnalysis.Analyzers", Version);

    [Fact]
    public void TwoRootNuspecs_DoNotMatch()
    {
        // The twin holds the second nuspec in a subfolder, where it is not a candidate.
        string twin = Nupkg("one-root", (NuspecName, Nuspec()), ("content/Other.nuspec", Nuspec()));
        string hardened = Nupkg("two-roots", (NuspecName, Nuspec()), ("Other.nuspec", Nuspec()));

        AssertTheTwinMatchesAndTheHardenedDoesNot(twin, hardened);
    }

    [Fact]
    public void ANuspecOnlyInASubfolder_DoesNotMatch()
    {
        string twin = Nupkg("at-root", (NuspecName, Nuspec()));
        string hardened = Nupkg("in-subfolder", ("content/" + NuspecName, Nuspec()));

        AssertTheTwinMatchesAndTheHardenedDoesNot(twin, hardened);
    }

    [Fact]
    public void ANupkgWithoutANuspec_DoesNotMatch()
    {
        const string Dll = "analyzers/dotnet/cs/Microsoft.CodeAnalysis.NetAnalyzers.dll";
        string twin = Nupkg("with-nuspec", (NuspecName, Nuspec()), (Dll, "MZ"));
        string hardened = Nupkg("without-nuspec", (Dll, "MZ"), (NuspecName + ".txt", Nuspec()));

        AssertTheTwinMatchesAndTheHardenedDoesNot(twin, hardened);
    }

    [Fact]
    public void ANuspecEntryOverOneMiB_DoesNotMatch()
    {
        // Both nuspecs are well-formed and name the same identity; only the padding comment differs in length, so the
        // twin sits just under the cap and the hardened one just over it.
        string under = Nuspec(padding: OneMiB - 4096);
        string over = Nuspec(padding: OneMiB + 1);
        Assert.True(Encoding.UTF8.GetByteCount(under) <= OneMiB);
        Assert.True(Encoding.UTF8.GetByteCount(over) > OneMiB);

        AssertTheTwinMatchesAndTheHardenedDoesNot(Nupkg("under-cap", (NuspecName, under)), Nupkg("over-cap", (NuspecName, over)));
    }

    // The nuspecs that differ from the default one only in the hardened aspect: a DOCTYPE (DTDs are prohibited), no id, no
    // version, a root other than `package`. Each row's twin is the default nuspec.
    public static TheoryData<string, string> NuspecsOfTheWrongShape()
    {
        return new()
        {
            { "doctype", Nuspec(doctype: "<!DOCTYPE package [ <!ENTITY pid \"" + Id + "\"> ]>") },
            { "without-id", Nuspec(id: null) },
            { "without-version", Nuspec(version: null) },
            { "other-root", Nuspec(root: "manifest") },
        };
    }

    [Theory]
    [MemberData(nameof(NuspecsOfTheWrongShape))]
    public void ANuspecOfTheWrongShape_DoesNotMatch(string name, string nuspec)
    {
        string twin = Nupkg("twin-" + name, (NuspecName, Nuspec()));
        string hardened = Nupkg(name, (NuspecName, nuspec));

        AssertTheTwinMatchesAndTheHardenedDoesNot(twin, hardened);
    }

    [Fact]
    public void AFileThatIsNotAZip_DoesNotMatch()
    {
        // The hardened file holds the very nuspec text the twin zips, unzipped.
        string twin = Nupkg("zipped", (NuspecName, Nuspec()));
        string hardened = _temp.WriteFile("plain/" + Id + "." + Version + ".nupkg", Nuspec());

        AssertTheTwinMatchesAndTheHardenedDoesNot(twin, hardened);
    }

    // The nupkg matches the folder's Id and Version, and not the other `id` `version`.
    private static void AssertMatchesTheFolderButNot(string nupkg, string id, string version)
    {
        Assert.True(SignedNuspecIdentity.Matches(nupkg, Id, Version));
        Assert.False(SignedNuspecIdentity.Matches(nupkg, id, version));
    }

    // The twin matches and the hardened nupkg does not, both held to the folder's Id and Version: the hardened row's false is
    // the hardening, not a broken fixture.
    private static void AssertTheTwinMatchesAndTheHardenedDoesNot(string twin, string hardened)
    {
        Assert.True(SignedNuspecIdentity.Matches(twin, Id, Version));
        Assert.False(SignedNuspecIdentity.Matches(hardened, Id, Version));
    }

    // A nuspec in the real schema's namespace; a null id or version leaves that element out, `padding` adds a comment of
    // that many characters, `doctype` goes before the root element.
    private static string Nuspec(
        string? id = Id,
        string? version = Version,
        string root = "package",
        string doctype = "",
        int padding = 0)
    {
        StringBuilder xml = new();
        _ = xml.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n").Append(doctype).Append('\n');
        _ = xml.Append('<').Append(root).Append(" xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\">\n");
        _ = xml.Append("  <metadata>\n");
        if (id is not null)
        {
            _ = xml.Append("    <id>").Append(id).Append("</id>\n");
        }

        if (version is not null)
        {
            _ = xml.Append("    <version>").Append(version).Append("</version>\n");
        }

        _ = xml.Append("    <authors>Microsoft</authors>\n  </metadata>\n");
        if (padding > 0)
        {
            _ = xml.Append("  <!--").Append('x', padding).Append("-->\n");
        }

        _ = xml.Append("</").Append(root).Append(">\n");
        return xml.ToString();
    }

    // A zip at <temp>/<name>/<id>.<version>.nupkg holding the entries (UTF-8 text, no BOM).
    private string Nupkg(string name, params (string Entry, string Text)[] entries)
    {
        string directory = _temp.Combine(name);
        _ = Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, Id + "." + Version + ".nupkg");
        using ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach ((string entry, string text) in entries)
        {
            using Stream stream = zip.CreateEntry(entry).Open();
            stream.Write(Encoding.UTF8.GetBytes(text));
        }

        return path;
    }
}
