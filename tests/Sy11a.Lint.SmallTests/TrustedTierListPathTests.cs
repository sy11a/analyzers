using System.Security.Cryptography;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1221: <c>PackageLocation.IsTrustedTierListPath</c> trusts a banned-symbol list only when it is exactly
/// <c>&lt;recorded package dir&gt;/&lt;tier list name&gt;</c> in a trusted package dir, is the verified inject copy while the
/// inject holds packages, and its bytes (the compile-time hash first, else the disk) equal the audited hash. The rows run
/// in profile mode against a temp run laid out the way <c>InjectPackages</c> leaves it.
/// </summary>
public sealed class TrustedTierListPathTests : IDisposable
{
    private const string ListName = PackageLocation.ProductionListName;

    private readonly InjectLayout _layout = new();
    private readonly ResolvedPackage _package;
    private readonly string _directory;

    public TrustedTierListPathTests()
    {
        string[] buildTransitive = [.. InjectLayout.Sy11aBuildTransitive, "buildTransitive/" + ListName, "buildTransitive/" + ListName.ToUpperInvariant()];
        _package = _layout.AddPackage(InjectLayout.Sy11aId, InjectLayout.Sy11aVersion, InjectLayout.Sy11aAnalyzerDlls, buildTransitive);
        _directory = Path.Combine(_package.PackageDirectory, "buildTransitive");
    }

    private string ListPath => Path.Combine(_directory, ListName);

    public void Dispose() => _layout.Dispose();

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private bool IsTrusted(string path, string expectedHash, InjectPolicy? inject, CompiledProject? project = null, bool requireCompileTimeHash = false, TrustRoots? trust = null) =>
        PackageLocation.IsTrustedTierListPath(trust ?? _layout.Trust(), _layout.Repository, selfPolicy: false, project ?? InjectLayout.Project(_directory, InjectLayout.Sy11aVersion), path, expectedHash, requireCompileTimeHash, inject);

    [Fact]
    public void TheVerifiedInjectCopyWithTheAuditedHash_IsTrusted()
        => Assert.True(IsTrusted(ListPath, Hash(ListPath), _layout.Policy("unused", "unused")));

    [Theory]
    [InlineData("BannedSymbols.Sy11a.TierMedium.txt")]
    [InlineData("BannedSymbols.Sy11a.TierSmall.txt")]
    [InlineData("BannedSymbols.Sy11a.TestProjects.txt")]
    [InlineData("BannedSymbols.Production.txt")]
    public void EachOfTheFourListNamesInTheVerifiedCopy_IsTrusted(string name)
    {
        string directory = Path.Combine(_layout.Base, "isolated", name);
        ResolvedPackage lists = InjectLayout.Lay(directory, InjectLayout.Sy11aId, InjectLayout.Sy11aVersion, InjectLayout.Sy11aAnalyzerDlls, [.. InjectLayout.Sy11aBuildTransitive, "buildTransitive/" + name]);
        InjectPolicy inject = _layout.Policy("unused", "unused", [lists], tempRoot: directory);
        string buildTransitive = Path.Combine(lists.PackageDirectory, "buildTransitive");

        Assert.True(IsTrusted(Path.Combine(buildTransitive, name), Hash(Path.Combine(buildTransitive, name)), inject, InjectLayout.Project(buildTransitive, InjectLayout.Sy11aVersion)));
    }

    [Fact]
    public void ANullTrust_Throws()
        => _ = Assert.Throws<ArgumentNullException>(() => PackageLocation.IsTrustedTierListPath(null!, _layout.Repository, selfPolicy: false, InjectLayout.Project(_directory, recordedVersion: null), ListPath, expectedHash: "hash"));

    [Fact]
    public void ANullProject_Throws()
        => _ = Assert.Throws<ArgumentNullException>(() => PackageLocation.IsTrustedTierListPath(_layout.Trust(), _layout.Repository, selfPolicy: false, null!, ListPath, expectedHash: "hash"));

    [Fact]
    public void ANullPath_Throws()
        => _ = Assert.Throws<ArgumentNullException>(() => PackageLocation.IsTrustedTierListPath(_layout.Trust(), _layout.Repository, selfPolicy: false, InjectLayout.Project(_directory, recordedVersion: null), null!, expectedHash: "hash"));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void AnEmptyAuditedHash_IsNotTrusted(string? expectedHash)
        => Assert.False(IsTrusted(ListPath, expectedHash!, _layout.Policy("unused", "unused")));

    [Fact]
    public void APathWithADotSegment_IsNotTrusted()
    {
        string path = _directory + Path.DirectorySeparatorChar + "." + Path.DirectorySeparatorChar + ListName;

        Assert.False(IsTrusted(path, Hash(ListPath), _layout.Policy("unused", "unused")));
    }

    [Fact]
    public void AFileThatIsNotATierList_IsNotTrusted()
    {
        string path = Path.Combine(_directory, "Sy11a.Analyzers.props");

        Assert.False(IsTrusted(path, Hash(path), _layout.Policy("unused", "unused")));
    }

    [Fact]
    public void ATierListNameInAnotherCasing_IsNotTrusted()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(), "the file system folds the casing of a name");
        string path = Path.Combine(_directory, ListName.ToUpperInvariant());

        Assert.False(IsTrusted(path, Hash(path), _layout.Policy("unused", "unused")));
    }

    [Fact]
    public void AProjectThatRecordsNoPackageDir_IsNotTrusted()
    {
        CompiledProject project = new("App", "net10.0", Path.Combine(Path.GetTempPath(), "unused.sarif"));

        Assert.False(IsTrusted(ListPath, Hash(ListPath), _layout.Policy("unused", "unused"), project));
    }

    [Fact]
    public void AnUntrustedPackageDir_IsNotTrusted()
    {
        TrustRoots invalid = new(string.Empty, string.Empty, sdkVersion: null, _layout.Repository);

        Assert.False(IsTrusted(ListPath, Hash(ListPath), _layout.Policy("unused", "unused"), trust: invalid));
    }

    [Fact]
    public void TheInjectCopyWithoutAnInjectPolicy_IsNotTrusted()
        => Assert.False(IsTrusted(ListPath, Hash(ListPath), inject: null));

    [Fact]
    public void AListOutsideTheRecordedPackageDir_IsNotTrusted()
    {
        string elsewhere = Path.Combine(_layout.Base, "elsewhere");
        _ = Directory.CreateDirectory(elsewhere);
        string path = Path.Combine(elsewhere, ListName);
        File.WriteAllText(path, "list");

        Assert.False(IsTrusted(path, Hash(path), _layout.Policy("unused", "unused")));
    }

    [Fact]
    public void AListTheInjectDidNotVerify_IsNotTrusted()
    {
        InjectPolicy inject = _layout.Policy("unused", "unused");
        string added = Path.Combine(_directory, "BannedSymbols.Sy11a.TestProjects.txt");
        File.WriteAllText(added, "added after the snapshot");

        Assert.False(IsTrusted(added, Hash(added), inject));
    }

    [Fact]
    public void AListAlteredAfterTheSnapshot_IsNotTrusted()
    {
        InjectPolicy inject = _layout.Policy("unused", "unused");
        File.AppendAllText(ListPath, "changed");

        Assert.False(IsTrusted(ListPath, Hash(ListPath), inject));
    }

    [Fact]
    public void ABytesHashThatIsNotTheAuditedHash_IsNotTrusted()
        => Assert.False(IsTrusted(ListPath, new string('0', 64), _layout.Policy("unused", "unused")));

    [Fact]
    public void TheAuditedHashInAnotherCasing_IsTrusted()
        => Assert.True(IsTrusted(ListPath, Hash(ListPath).ToLowerInvariant(), _layout.Policy("unused", "unused")));

    [Fact]
    public void ACompileTimeHashEqualToTheAuditedHash_IsTrustedWithoutReadingTheDisk()
    {
        InjectPolicy inject = _layout.Policy("unused", "unused");
        CompiledProject project = InjectLayout.Project(_directory, InjectLayout.Sy11aVersion) with
        {
            InputFileHashes = new Dictionary<string, string>(StringComparer.Ordinal) { [ListPath] = "AUDITED" },
        };

        Assert.True(IsTrusted(ListPath, "audited", inject, project));
    }

    [Fact]
    public void ACompileTimeHashThatDiffersFromTheAuditedHash_IsNotTrustedWhateverTheDiskHolds()
    {
        InjectPolicy inject = _layout.Policy("unused", "unused");
        CompiledProject project = InjectLayout.Project(_directory, InjectLayout.Sy11aVersion) with
        {
            InputFileHashes = new Dictionary<string, string>(StringComparer.Ordinal) { [ListPath] = "other" },
        };

        Assert.False(IsTrusted(ListPath, Hash(ListPath), inject, project));
    }

    [Fact]
    public void ALiveLoggerThatRecordedNoHash_IsNotTrusted()
        => Assert.False(IsTrusted(ListPath, Hash(ListPath), _layout.Policy("unused", "unused"), requireCompileTimeHash: true));

    [Fact]
    public void ALiveLoggerThatRecordedTheAuditedHash_IsTrusted()
    {
        CompiledProject project = InjectLayout.Project(_directory, InjectLayout.Sy11aVersion) with
        {
            InputFileHashes = new Dictionary<string, string>(StringComparer.Ordinal) { [ListPath] = Hash(ListPath) },
        };

        Assert.True(IsTrusted(ListPath, Hash(ListPath), _layout.Policy("unused", "unused"), project, requireCompileTimeHash: true));
    }

    [Fact]
    public void AnInjectThatRequiresCompileTimeHashes_RefusesAListWhoseCompileTimeHashIsNotTheRecordedOne()
    {
        InjectPolicy inject = _layout.Policy("unused", "unused") with { RequireCompileTimeHashes = true };
        CompiledProject project = InjectLayout.Project(_directory, InjectLayout.Sy11aVersion) with
        {
            InputFileHashes = new Dictionary<string, string>(StringComparer.Ordinal) { [ListPath] = "not-the-recorded-hash" },
        };

        Assert.False(IsTrusted(ListPath, "not-the-recorded-hash", inject, project, requireCompileTimeHash: true));
    }

    [Fact]
    public void AnInjectThatRequiresCompileTimeHashes_TrustsAListTheCompilerReadWithTheRecordedBytes()
    {
        InjectPolicy inject = _layout.Policy("unused", "unused") with { RequireCompileTimeHashes = true };
        string recorded = Hash(ListPath);
        CompiledProject project = InjectLayout.Project(_directory, InjectLayout.Sy11aVersion) with
        {
            InputFileHashes = new Dictionary<string, string>(StringComparer.Ordinal) { [ListPath] = recorded },
        };

        Assert.True(IsTrusted(ListPath, recorded, inject, project, requireCompileTimeHash: true));
    }
}
