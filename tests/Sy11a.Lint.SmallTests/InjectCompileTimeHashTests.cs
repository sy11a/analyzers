using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The inject's own config files count only when the compiler read the validated bytes (issue #478): in dotnet mode the live
/// logger's compile-time hash of the file must equal the hash the writer recorded; in msbuild mode there are no compile-time
/// hashes and the check passes. All paths are made up and nothing is read from disk.
/// </summary>
public sealed class InjectCompileTimeHashTests
{
    private const string ConfigFile = "/run/inject/demoted/Sy11a.Analyzers.globalconfig";
    private const string Recorded = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static InjectPolicy Policy(bool requireCompileTimeHashes)
    {
        InjectPolicy inject = new(
            [],
            "/run/sy11a.inject.globalconfig",
            Recorded,
            "/run",
            [],
            new Dictionary<string, string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal));
        return inject with { RequireCompileTimeHashes = requireCompileTimeHashes };
    }

    private static CompiledProject Project(params (string Path, string Hash)[] hashes)
    {
        CompiledProject project = new("App", "net10.0", "/run/app.sarif", "/repo/App/App.csproj");
        return project with { InputFileHashes = hashes.ToDictionary(h => h.Path, h => h.Hash, StringComparer.Ordinal) };
    }

    [Fact]
    public void MsBuildMode_PassesWithoutAnyCompileTimeHash() =>
        Assert.True(InjectCompileTimeHash.Matches(Project(), ConfigFile, Recorded, Policy(requireCompileTimeHashes: false)));

    [Fact]
    public void MsBuildMode_PassesEvenWithADifferentCompileTimeHash() =>
        Assert.True(InjectCompileTimeHash.Matches(Project((ConfigFile, new string('f', 64))), ConfigFile, Recorded, Policy(requireCompileTimeHashes: false)));

    [Fact]
    public void DotnetMode_AMatchingCompileTimeHash_Passes() =>
        Assert.True(InjectCompileTimeHash.Matches(Project((ConfigFile, Recorded)), ConfigFile, Recorded, Policy(requireCompileTimeHashes: true)));

    [Fact]
    public void DotnetMode_AMatchingCompileTimeHashInAnotherCase_Passes() =>
        Assert.True(InjectCompileTimeHash.Matches(Project((ConfigFile, Recorded.ToUpperInvariant())), ConfigFile, Recorded, Policy(requireCompileTimeHashes: true)));

    [Theory]
    [InlineData("fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210")]
    [InlineData("unstable")]
    [InlineData("")]
    public void DotnetMode_ACompileTimeHashThatIsNotTheRecordedOne_Fails(string compileTimeHash) =>
        Assert.False(InjectCompileTimeHash.Matches(Project((ConfigFile, compileTimeHash)), ConfigFile, Recorded, Policy(requireCompileTimeHashes: true)));

    [Fact]
    public void DotnetMode_NoEntryForTheFile_Fails() =>
        Assert.False(InjectCompileTimeHash.Matches(Project(("/run/other.globalconfig", Recorded)), ConfigFile, Recorded, Policy(requireCompileTimeHashes: true)));

    [Fact]
    public void DotnetMode_AnEmptyRecordedHash_Fails_EvenAgainstAnEmptyCompileTimeHash()
    {
        InjectPolicy inject = Policy(requireCompileTimeHashes: true);

        Assert.False(InjectCompileTimeHash.Matches(Project((ConfigFile, Recorded)), ConfigFile, string.Empty, inject));
        Assert.False(InjectCompileTimeHash.Matches(Project((ConfigFile, string.Empty)), ConfigFile, string.Empty, inject));
    }
}
