using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The embedded policy closure (R-023): the line format the build target writes and the file the lint really embeds.
/// </summary>
public sealed class PolicyClosureTests(PackedPolicy policy)
{
    private const string GeneratedPropsKey = "file sy11a.analyzers buildTransitive/Sy11a.Analyzers.Generated.props";
    private const string GeneratedPropsLine = $"{GeneratedPropsKey} {HashA}";

    private const string HashA = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string HashB = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";

    private const string SyVersion = "1.0.0";
    private const string NotThePinnedVersion = "2.0.0";

    // The ILLink analyzers SDK 11.0.100 selects for net11.0 targets (#1317), trusted by location; the same version string
    // as an unrelated central pin. Beside the ILLink id SYT0010 reads it as ILLink's version (#1322), so the trusted-pair
    // table spells it; the version list below has no id in reach, hence named. The file must not name that other pin's
    // package: a file that names it is about it, and both spellings would be findings again.
    private const string ILLinkNet11Version = "11.0.0";

    private static readonly string[] _fiveIds =
    [
        "sy11a.analyzers",
        "meziantou.analyzer",
        "microsoft.visualstudio.threading.analyzers",
        "roslynator.analyzers",
        "microsoft.codeanalysis.bannedapianalyzers",
    ];

    private static PolicyClosure Parse(string text, string expectedSy11aVersion = SyVersion)
    {
        using StringReader reader = new(text);
        return PolicyClosure.Parse(reader, expectedSy11aVersion)!;
    }

    // The five package lines (sy11a.analyzers at SyVersion) and one dll line each, then the lines under test.
    internal static string ValidClosure(IEnumerable<string>? omitPackageLines = null, params string[] extraLines)
    {
        string[] omit = [.. omitPackageLines ?? []];
        IEnumerable<string> packages = _fiveIds
            .Where(id => !omit.Contains(id, StringComparer.Ordinal))
            .Select(id => $"package {id} {(id is "sy11a.analyzers" ? SyVersion : "2.0.0")}");
        IEnumerable<string> dlls = _fiveIds.Select(id => $"dll {id} analyzers/dotnet/cs/{id}.dll {HashA}");
        return string.Join('\n', [.. packages, .. dlls, GeneratedPropsLine, .. extraLines]) + "\n";
    }

    private static string Valid(params string[] extraLines) => ValidClosure(omitPackageLines: null, extraLines);

    private static PolicyClosure Embedded()
    {
        PolicyClosure? closure = PolicyClosure.ReadFromAssembly(typeof(PolicyClosure).Assembly);
        return closure ?? throw Xunit.Sdk.FailException.ForFailure("Sy11a.Lint.dll has no embedded resource Sy11a.Lint.policy-closure.txt; every profile run would end in SY-MANIFEST.");
    }

    private static string ParseFailure(string text)
    {
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => Parse(text));
        return ex.Message;
    }

    // #600: a test's restore must never be the first extraction of a closure package in the shared folder.
    [Fact]
    public void EmbeddedClosure_EveryPackageAndTrustedPairIsPreInstalledInTheSharedFolder()
    {
        PolicyClosure closure = Embedded();

        Assert.True(closure.TrustedPackages.Count >= 15, $"the embedded closure has {closure.TrustedPackages.Count} trusted pairs, expected 15 or more");
        foreach (PolicyPackage pair in closure.Packages.Concat(closure.TrustedPackages))
        {
            string directory = Path.Combine(policy.PackagesDirectory, pair.Id.ToLowerInvariant(), pair.Version.ToLowerInvariant());
            Assert.True(
                Directory.Exists(directory) && File.Exists(Path.Combine(directory, ".nupkg.metadata")),
                $"the closure package {pair.Id} {pair.Version} is missing or half-extracted in {directory}");
        }
    }

    [Fact]
    public void ValidFile_GivesThePackagesAndTheHashesByKey()
    {
        string text = Valid($"file roslynator.analyzers buildTransitive/Beta.props {HashB}");

        PolicyClosure closure = Parse(text);

        Assert.Equal(
            [
                new PolicyPackage("sy11a.analyzers", SyVersion),
                new PolicyPackage("meziantou.analyzer", NotThePinnedVersion),
                new PolicyPackage("microsoft.visualstudio.threading.analyzers", NotThePinnedVersion),
                new PolicyPackage("roslynator.analyzers", NotThePinnedVersion),
                new PolicyPackage("microsoft.codeanalysis.bannedapianalyzers", NotThePinnedVersion),
            ],
            closure.Packages);
        Assert.Equal(7, closure.ExpectedHashes.Count);
        Assert.Equal(HashA, closure.ExpectedHashes["dll meziantou.analyzer analyzers/dotnet/cs/meziantou.analyzer.dll"], StringComparer.Ordinal);
        Assert.Equal(HashB, closure.ExpectedHashes["file roslynator.analyzers buildTransitive/Beta.props"], StringComparer.Ordinal);
    }

    [Fact]
    public void SamePathUnderDifferentTagsOrIds_IsNotADuplicate()
    {
        string text = Valid(
            $"dll meziantou.analyzer analyzers/X.dll {HashA}",
            $"file meziantou.analyzer analyzers/X.dll {HashA}",
            $"dll roslynator.analyzers analyzers/X.dll {HashA}");

        Assert.Equal(6 + 3, Parse(text).ExpectedHashes.Count);
    }

    [Theory]
    [InlineData("0123")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdeg")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0")]
    public void HashThatIsNotSixtyFourHexCharacters_IsRejectedWithTheLineNumber(string hash)
    {
        string message = ParseFailure($"package a 1.0.0\ndll a analyzers/A.dll {hash}\n");

        Assert.Contains("policy-closure.txt:2", message, StringComparison.Ordinal);
        Assert.Contains("64 lowercase hex", message, StringComparison.Ordinal);
    }

    [Fact]
    public void UpperCaseHash_IsAcceptedAndLowerCased()
    {
        PolicyClosure closure = Parse(Valid($"dll meziantou.analyzer analyzers/A.dll {HashA.ToUpperInvariant()}"));

        Assert.Equal(HashA, closure.ExpectedHashes["dll meziantou.analyzer analyzers/A.dll"], StringComparer.Ordinal);
    }

    [Fact]
    public void DuplicateKey_IsRejected()
    {
        string message = ParseFailure($"dll a analyzers/A.dll {HashA}\ndll a analyzers/A.dll {HashB}\n");

        Assert.Contains("duplicate key", message, StringComparison.Ordinal);
        Assert.Contains("policy-closure.txt:2", message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateAfterSlashNormalisation_IsRejected()
    {
        string message = ParseFailure($"dll a analyzers/A.dll {HashA}\ndll a analyzers\\A.dll {HashB}\n");

        Assert.Contains("duplicate key", message, StringComparison.Ordinal);
    }

    [Fact]
    public void KeysThatDifferOnlyInCase_AreDistinct()
    {
        PolicyClosure closure = Parse(Valid($"dll meziantou.analyzer analyzers/A.dll {HashA}", $"dll meziantou.analyzer analyzers/a.dll {HashB}"));

        Assert.Equal(6 + 2, closure.ExpectedHashes.Count);
        Assert.Equal(HashA, closure.ExpectedHashes["dll meziantou.analyzer analyzers/A.dll"], StringComparer.Ordinal);
        Assert.Equal(HashB, closure.ExpectedHashes["dll meziantou.analyzer analyzers/a.dll"], StringComparer.Ordinal);
    }

    [Fact]
    public void UnknownTag_IsRejected()
    {
        string message = ParseFailure($"bogus a analyzers/A.dll {HashA}\n");

        Assert.Contains("unknown tag 'bogus'", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("dll a analyzers/A.dll")]
    [InlineData("dll a")]
    [InlineData("dll")]
    public void WrongFieldCount_IsRejected(string line)
    {
        string message = ParseFailure(line + "\n");

        Assert.Contains("four space-separated fields", message, StringComparison.Ordinal);
    }

    [Fact]
    public void FiveFields_AreRejected() => _ = ParseFailure($"dll a analyzers/A.dll {HashA} extra\n");

    [Theory]
    [InlineData("package a")]
    [InlineData("package  1.0.0")]
    public void MalformedPackageLine_IsRejected(string line)
    {
        string message = ParseFailure(line + "\n");

        Assert.Contains("package line must be", message, StringComparison.Ordinal);
    }

    [Fact]
    public void BackslashesInThePath_BecomeSlashes()
    {
        PolicyClosure closure = Parse(Valid($"dll meziantou.analyzer analyzers\\dotnet\\cs\\A.dll {HashA}"));

        Assert.Contains("dll meziantou.analyzer analyzers/dotnet/cs/A.dll", closure.ExpectedHashes.Keys, StringComparer.Ordinal);
    }

    // The message of an end-of-file invariant failure carries no line number.
    private static string InvariantFailure(string text, string reason)
    {
        string message = ParseFailure(text);
        Assert.Equal($"sy11a-lint: policy-closure.txt: {reason}", message, StringComparer.Ordinal);
        return message;
    }

    [Fact]
    public void EmptyInput_IsRejectedForTheFirstMissingPackage()
        => _ = InvariantFailure(string.Empty, "missing package id 'sy11a.analyzers'");

    [Theory]
    [InlineData("sy11a.analyzers")]
    [InlineData("meziantou.analyzer")]
    [InlineData("microsoft.visualstudio.threading.analyzers")]
    [InlineData("roslynator.analyzers")]
    [InlineData("microsoft.codeanalysis.bannedapianalyzers")]
    public void MissingPackageId_IsRejected(string id)
    {
        // The id keeps its dll line, so only the package line is missing.
        string text = ValidClosure([id]);

        string message = ParseFailure(text);

        Assert.Equal($"sy11a-lint: policy-closure.txt: missing package id '{id}'", message, StringComparer.Ordinal);
    }

    [Fact]
    public void UnexpectedSixthPackageId_IsRejected()
    {
        string text = ValidClosure(omitPackageLines: null, "package extra.analyzer 1.0.0", $"dll extra.analyzer analyzers/E.dll {HashA}");

        _ = InvariantFailure(text, "unexpected package id 'extra.analyzer'");
    }

    [Fact]
    public void DuplicatePackageLine_IsRejected()
        => _ = InvariantFailure(ValidClosure(omitPackageLines: null, "package meziantou.analyzer 2.0.0"), "duplicate package id 'meziantou.analyzer'");

    [Fact]
    public void PackageWithOnlyFileLines_IsRejected()
    {
        string text = string.Join(
            '\n',
            ValidClosure().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith("dll roslynator.analyzers ", StringComparison.Ordinal)))
            + $"\nfile roslynator.analyzers buildTransitive/R.props {HashA}\n";

        _ = InvariantFailure(text, "package 'roslynator.analyzers' has no 'dll' entry");
    }

    [Fact]
    public void DllLineForAnIdWithNoPackageLine_IsRejected()
        => _ = InvariantFailure(ValidClosure(omitPackageLines: null, $"dll ghost.analyzer analyzers/G.dll {HashA}"), "'dll'/'file' line names id 'ghost.analyzer' which has no package line");

    [Fact]
    public void FileLineForAnIdWithNoPackageLine_IsRejected()
        => _ = InvariantFailure(ValidClosure(omitPackageLines: null, $"file ghost.analyzer buildTransitive/G.props {HashA}"), "'dll'/'file' line names id 'ghost.analyzer' which has no package line");

    [Fact]
    public void Sy11aVersionThatDiffersFromTheExpectedOne_IsRejectedNamingBothVersions()
    {
        string message = ParseFailureExpecting(Valid(), "9.9.9");

        Assert.Equal(
            $"sy11a-lint: policy-closure.txt: sy11a.analyzers version '{SyVersion}' does not match the embedded Sy11aPackageVersion '9.9.9'",
            message,
            StringComparer.Ordinal);
    }

    private static string ParseFailureExpecting(string text, string expectedVersion)
        => Assert.Throws<InvalidOperationException>(() => Parse(text, expectedVersion)).Message;

    [Fact]
    public void EmbeddedClosure_PassesTheInvariants()
    {
        PolicyClosure closure = Embedded();

        Assert.Equal(_fiveIds.Order(StringComparer.Ordinal), closure.Packages.Select(p => p.Id).Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void GeneratedPropsEntryMissing_IsRejected()
    {
        string text = ValidClosure().Replace(GeneratedPropsLine + "\n", string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain(GeneratedPropsKey, text, StringComparison.Ordinal);

        _ = InvariantFailure(text, $"missing the generated props entry '{GeneratedPropsKey}'");
    }

    // The msbuild tag (#472, decision 0009): a file under a package's build*/ folder. It is hashed and stored under its key but
    // is otherwise inert: it counts neither as the package's dll entry nor as a reference to a package line.
    [Fact]
    public void MsbuildLine_IsStoredUnderItsKeyAndIsOtherwiseInert()
    {
        PolicyClosure closure = Parse(Valid(
            $"msbuild meziantou.analyzer build/Meziantou.Analyzer.props {HashB}",
            $"msbuild meziantou.analyzer buildMultiTargeting/Meziantou.Analyzer.props {HashB}",
            $"msbuild meziantou.analyzer buildTransitive/AdditionalFiles/list.txt {HashB}"));

        Assert.Equal(6 + 3, closure.ExpectedHashes.Count);
        Assert.Equal(HashB, closure.ExpectedHashes["msbuild meziantou.analyzer build/Meziantou.Analyzer.props"], StringComparer.Ordinal);
        Assert.Equal(HashB, closure.ExpectedHashes["msbuild meziantou.analyzer buildTransitive/AdditionalFiles/list.txt"], StringComparer.Ordinal);
        Assert.Equal(5, closure.Packages.Count);
        Assert.Empty(closure.TrustedPackages);
    }

    [Fact]
    public void MsbuildLine_IsNotADllEntry()
    {
        string text = string.Join(
            '\n',
            ValidClosure().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith("dll roslynator.analyzers ", StringComparison.Ordinal)))
            + $"\nmsbuild roslynator.analyzers build/R.props {HashA}\n";

        _ = InvariantFailure(text, "package 'roslynator.analyzers' has no 'dll' entry");
    }

    // An msbuild line is not a reference to a package line, unlike a dll or file line (those name an id with no package line).
    [Fact]
    public void MsbuildLineForAnIdWithNoPackageLine_IsAccepted()
    {
        PolicyClosure closure = Parse(Valid($"msbuild ghost.analyzer build/G.props {HashA}"));

        Assert.Contains("msbuild ghost.analyzer build/G.props", closure.ExpectedHashes.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void MsbuildUpperCaseHashAndBackslashes_AreNormalisedLikeTheOtherTags()
    {
        PolicyClosure closure = Parse(Valid($"msbuild meziantou.analyzer buildMultiTargeting\\A.props {HashA.ToUpperInvariant()}"));

        Assert.Equal(HashA, closure.ExpectedHashes["msbuild meziantou.analyzer buildMultiTargeting/A.props"], StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("build/A.props")]
    [InlineData("buildTransitive/A.props")]
    [InlineData("buildMultiTargeting/A.props")]
    [InlineData("buildCrossTargeting/A.props")]
    [InlineData("buildTransitive/AdditionalFiles/deep/A.txt")]
    [InlineData("BuildTransitive/A.props")]
    [InlineData("buildFoo/A.props")]
    public void MsbuildPathUnderABuildFolder_IsAccepted(string path)
    {
        PolicyClosure closure = Parse(Valid($"msbuild meziantou.analyzer {path} {HashA}"));

        Assert.Contains($"msbuild meziantou.analyzer {path}", closure.ExpectedHashes.Keys, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("analyzers/dotnet/cs/A.dll")]
    [InlineData("A.props")]
    [InlineData("build")]
    [InlineData("builds")]
    [InlineData("tools/build/A.props")]
    [InlineData("xbuild/A.props")]
    [InlineData("content/A.props")]
    public void MsbuildPathNotUnderABuildFolder_IsRejectedWithTheLineNumber(string path)
    {
        string message = ParseFailure(Valid($"msbuild meziantou.analyzer {path} {HashA}"));

        int lineNumber = (_fiveIds.Length * 2) + 2;
        Assert.Contains($"policy-closure.txt:{lineNumber.ToString(CultureInfo.InvariantCulture)}", message, StringComparison.Ordinal);
        Assert.Contains($"msbuild path '{path}' must lie under a build*/ folder", message, StringComparison.Ordinal);
    }

    [Fact]
    public void SamePathUnderMsbuildAndFileTags_IsNotADuplicate()
    {
        PolicyClosure closure = Parse(Valid(
            $"msbuild sy11a.analyzers buildTransitive/X.props {HashA}",
            $"file sy11a.analyzers buildTransitive/X.props {HashB}"));

        Assert.Equal(6 + 2, closure.ExpectedHashes.Count);
    }

    [Fact]
    public void DuplicateMsbuildKey_IsRejected()
    {
        string message = ParseFailure(Valid($"msbuild meziantou.analyzer build/A.props {HashA}", $"msbuild meziantou.analyzer build/A.props {HashB}"));

        Assert.Contains("duplicate key 'msbuild meziantou.analyzer build/A.props'", message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownTag_NamesTheThreeKnownTags()
    {
        string message = ParseFailure($"bogus a analyzers/A.dll {HashA}\n");

        Assert.Contains("(expected 'dll', 'file' or 'msbuild')", message, StringComparison.Ordinal);
    }

    // Scope 2 (#472): "trusted <id> <version>" lines and the file lines under the trusted key "<id>/<version>".
    private static string TrustedXunit(string version) =>
        $"trusted xunit.analyzers {version}\ndll xunit.analyzers/{version} analyzers/dotnet/cs/xunit.analyzers.dll {HashA}";

    [Fact]
    public void TrustedPair_IsParsedAndItsFilesAreStoredUnderTheTrustedKey()
    {
        PolicyClosure closure = Parse(Valid(TrustedXunit("2.0.0"), $"msbuild xunit.analyzers/2.0.0 buildTransitive/x.props {HashB}"));

        Assert.Equal([new PolicyPackage("xunit.analyzers", "2.0.0")], closure.TrustedPackages);
        Assert.Equal(5, closure.Packages.Count);
        Assert.Equal(HashA, closure.ExpectedHashes["dll xunit.analyzers/2.0.0 analyzers/dotnet/cs/xunit.analyzers.dll"], StringComparer.Ordinal);
        Assert.Equal(HashB, closure.ExpectedHashes["msbuild xunit.analyzers/2.0.0 buildTransitive/x.props"], StringComparer.Ordinal);
    }

    [Fact]
    public void ClosureWithoutTrustedLines_HasNoTrustedPackages() =>
        Assert.Empty(Parse(Valid()).TrustedPackages);

    [Fact]
    public void TwoVersionsOfOneTrustedId_AreBothAccepted()
    {
        PolicyClosure closure = Parse(Valid(TrustedXunit("2.0.0"), TrustedXunit("2.1.0")));

        Assert.Equal(
            [new PolicyPackage("xunit.analyzers", "2.0.0"), new PolicyPackage("xunit.analyzers", "2.1.0")],
            closure.TrustedPackages);
        Assert.Contains("dll xunit.analyzers/2.1.0 analyzers/dotnet/cs/xunit.analyzers.dll", closure.ExpectedHashes.Keys, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("trusted a")]
    [InlineData("trusted  1.0.0")]
    [InlineData("trusted a ")]
    public void MalformedTrustedLine_IsRejectedWithTheLineNumber(string line)
    {
        string message = ParseFailure(line + "\n");

        Assert.Contains("policy-closure.txt:1", message, StringComparison.Ordinal);
        Assert.Contains("trusted line must be 'trusted <id> <version>'", message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateTrustedPair_IsRejected() =>
        _ = InvariantFailure(Valid(TrustedXunit("2.0.0"), "trusted xunit.analyzers 2.0.0"), "duplicate trusted package 'xunit.analyzers 2.0.0'");

    [Theory]
    [InlineData("sy11a.analyzers")]
    [InlineData("meziantou.analyzer")]
    [InlineData("microsoft.visualstudio.threading.analyzers")]
    [InlineData("roslynator.analyzers")]
    [InlineData("microsoft.codeanalysis.bannedapianalyzers")]
    public void TrustedLineForAPolicyId_IsRejected(string id)
    {
        _ = InvariantFailure(
            Valid($"trusted {id} 9.9.9", $"dll {id}/9.9.9 analyzers/dotnet/cs/X.dll {HashA}"),
            $"trusted package '{id}' is a policy package");
    }

    [Fact]
    public void TrustedKeyWithoutATrustedLine_IsRejected()
    {
        _ = InvariantFailure(
            Valid(TrustedXunit("2.0.0"), $"dll xunit.analyzers/2.1.0 analyzers/dotnet/cs/xunit.analyzers.dll {HashA}"),
            "trusted key 'xunit.analyzers/2.1.0' has no trusted line");
    }

    [Fact]
    public void MsbuildLineUnderAnOrphanTrustedKey_IsRejected()
    {
        _ = InvariantFailure(
            Valid(TrustedXunit("2.0.0"), $"msbuild ghost.core/1.0.0 build/g.props {HashA}"),
            "trusted key 'ghost.core/1.0.0' has no trusted line");
    }

    [Fact]
    public void TrustedPairWithoutADllLine_IsRejected()
    {
        _ = InvariantFailure(
            Valid("trusted xunit.analyzers 2.0.0"),
            "trusted package 'xunit.analyzers 2.0.0' has no 'dll' entry");
    }

    [Fact]
    public void TrustedPairWithOnlyAnMsbuildLine_IsRejected()
    {
        _ = InvariantFailure(
            Valid("trusted xunit.analyzers 2.0.0", $"msbuild xunit.analyzers/2.0.0 buildTransitive/x.props {HashA}"),
            "trusted package 'xunit.analyzers 2.0.0' has no 'dll' entry");
    }

    // A dll line of another version does not stand in for the pair's own.
    [Fact]
    public void TrustedPairWhoseDllLineIsForAnotherVersion_IsRejected()
    {
        _ = InvariantFailure(
            Valid(TrustedXunit("2.0.0"), "trusted xunit.analyzers 2.1.0"),
            "trusted package 'xunit.analyzers 2.1.0' has no 'dll' entry");
    }

    [Fact]
    public void FileLineUnderATrustedKey_IsRejectedWithTheLineNumber()
    {
        string message = ParseFailure(Valid(TrustedXunit("2.0.0"), $"file xunit.analyzers/2.0.0 buildTransitive/x.props {HashA}"));

        int lineNumber = (_fiveIds.Length * 2) + 4;
        Assert.Contains($"policy-closure.txt:{lineNumber.ToString(CultureInfo.InvariantCulture)}", message, StringComparison.Ordinal);
        Assert.Contains("a trusted key 'xunit.analyzers/2.0.0' allows only 'dll' or 'msbuild' lines", message, StringComparison.Ordinal);
    }

    // The trusted key does not count as a policy package reference: a trusted dll line never needs a "package" line.
    [Fact]
    public void TrustedDllLine_NeedsNoPackageLine() =>
        _ = Assert.Single(Parse(Valid(TrustedXunit("2.0.0"))).TrustedPackages);

    [Fact]
    public void RealEmbeddedResource_HasTheSixteenTrustedPairsEachWithADllLine()
    {
        PolicyClosure closure = Embedded();

        Assert.Equal(
            [
                ("awssdk.bedrockruntime", "4.0.100.5"),
                ("awssdk.s3", "4.0.25.3"),
                ("humanizer.core", "3.0.10"),
                ("microsoft.codeanalysis.analyzers", "3.11.0"),
                ("microsoft.codeanalysis.analyzers", "3.3.4"),
                ("microsoft.net.illink.tasks", "10.0.12"),
                ("microsoft.net.illink.tasks", "10.0.13"),
                ("microsoft.net.illink.tasks", "10.0.15"),
                ("microsoft.net.illink.tasks", "11.0.0"),
                ("microsoft.net.illink.tasks", "8.0.26"),
                ("microsoft.net.illink.tasks", "8.0.34"),
                ("modelcontextprotocol.core", "2.1.0"),
                ("modelcontextprotocol.core", "2.4.1"),
                ("opencvsharp4", "4.13.0.20260627"),
                ("xunit.analyzers", "2.2.0"),
                ("xunit.analyzers", "2.3.0"),
            ],
            closure.TrustedPackages.Select(p => (p.Id, p.Version)).OrderBy(p => p.Id, StringComparer.Ordinal).ThenBy(p => p.Version, StringComparer.Ordinal));
        foreach (PolicyPackage trusted in closure.TrustedPackages)
        {
            Assert.Contains(closure.ExpectedHashes.Keys, key => key.StartsWith($"dll {trusted.Id}/{trusted.Version} analyzers/", StringComparison.Ordinal));
        }

        Assert.DoesNotContain(closure.ExpectedHashes.Keys, key => key.StartsWith("file ", StringComparison.Ordinal) && key.Split(' ')[1].Contains('/', StringComparison.Ordinal));
        Assert.Contains("dll xunit.analyzers/2.2.0 analyzers/dotnet/cs/xunit.analyzers.fixes.dll", closure.ExpectedHashes.Keys, StringComparer.Ordinal);
        Assert.Contains("dll xunit.analyzers/2.3.0 analyzers/dotnet/cs/xunit.analyzers.fixes.dll", closure.ExpectedHashes.Keys, StringComparer.Ordinal);
        Assert.Contains("dll modelcontextprotocol.core/2.1.0 analyzers/dotnet/cs/ModelContextProtocol.Analyzers.dll", closure.ExpectedHashes.Keys, StringComparer.Ordinal);
        Assert.Contains("dll modelcontextprotocol.core/2.4.1 analyzers/dotnet/cs/ModelContextProtocol.Analyzers.dll", closure.ExpectedHashes.Keys, StringComparer.Ordinal);

        // #1280: xunit.analyzers 2.0.0 and 2.1.0 left the trusted set; no hash line of theirs may remain.
        Assert.DoesNotContain(closure.ExpectedHashes.Keys, key => key.Contains(" xunit.analyzers/2.0.0 ", StringComparison.Ordinal) || key.Contains(" xunit.analyzers/2.1.0 ", StringComparison.Ordinal));

        foreach (string version in new[] { "8.0.26", "8.0.34", "10.0.12", "10.0.13", "10.0.15", ILLinkNet11Version })
        {
            Assert.Contains($"dll microsoft.net.illink.tasks/{version} analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll", closure.ExpectedHashes.Keys, StringComparer.Ordinal);
            Assert.Contains($"dll microsoft.net.illink.tasks/{version} analyzers/dotnet/cs/ILLink.CodeFixProvider.dll", closure.ExpectedHashes.Keys, StringComparer.Ordinal);
        }

        foreach (string dll in new[] { "AWSSDK.S3.CodeAnalysis.dll", "SharedAnalysisCode.dll" })
        {
            Assert.Contains($"dll awssdk.s3/4.0.25.3 analyzers/dotnet/cs/{dll}", closure.ExpectedHashes.Keys, StringComparer.Ordinal);
        }

        foreach (string dll in new[] { "AWSSDK.BedrockRuntime.CodeAnalysis.dll", "SharedAnalysisCode.dll" })
        {
            Assert.Contains($"dll awssdk.bedrockruntime/4.0.100.5 analyzers/dotnet/cs/{dll}", closure.ExpectedHashes.Keys, StringComparer.Ordinal);
        }

        Assert.Contains("dll opencvsharp4/4.13.0.20260627 analyzers/dotnet/cs/OpenCvSharp.Analyzers.dll", closure.ExpectedHashes.Keys, StringComparer.Ordinal);
    }

    // The shape table of PackageLocation (the exact-version entries) and the embedded closure's trusted list are two copies of the
    // same fact: a version added to the table but not hashed here would pass the location trust and end in a mismatch-free gate.
    [Fact]
    public void RealEmbeddedResource_TrustedPairsAreExactlyThePinnedAnalyzerPackagesOfPackageLocationBesidesThePolicyOnes()
    {
        string[] policyIds = [.. _fiveIds];
        (string, string)[] pinned =
        [
            .. PackageLocation.PinnedAnalyzerPackages
                .Where(p => !policyIds.Contains(p.Id, StringComparer.OrdinalIgnoreCase))
                .Select(p => (Id: p.Id.ToLowerInvariant(), p.Version))
                .OrderBy(p => p.Id, StringComparer.Ordinal)
                .ThenBy(p => p.Version, StringComparer.Ordinal),
        ];

        (string, string)[] trusted = [.. Embedded().TrustedPackages.Select(p => (p.Id, p.Version)).OrderBy(p => p.Id, StringComparer.Ordinal).ThenBy(p => p.Version, StringComparer.Ordinal)];

        Assert.NotEmpty(pinned);
        Assert.Equal(pinned, trusted);
    }

    // The four exact-version policy packages of the table are the closure's packages at the closure's versions.
    [Fact]
    public void RealEmbeddedResource_PolicyPackagesAreInThePinnedAnalyzerPackagesOfPackageLocationAtTheSameVersion()
    {
        PolicyClosure closure = Embedded();

        foreach (PolicyPackage package in closure.Packages.Where(p => p.Id is not "sy11a.analyzers"))
        {
            Assert.Contains(PackageLocation.PinnedAnalyzerPackages, p => string.Equals(p.Id, package.Id, StringComparison.OrdinalIgnoreCase) && p.Version == package.Version);
        }
    }

    // #1351: profile mode trusts the MAS suppressors only at the pinned version, so the closure must inject exactly that one.
    [Fact]
    public void RealEmbeddedResource_MeziantouIsAtTheVersionTheMasSuppressorsTrust()
    {
        PolicyPackage meziantou = Assert.Single(Embedded().Packages, p => p.Id is PackageLocation.MeziantouAnalyzerPackageId);

        Assert.Equal(PackageLocation.MeziantouAnalyzerVersion, meziantou.Version);
    }

    [Fact]
    public void RealEmbeddedResource_MsbuildKeysOfTheThirdPartyPackagesAreTheirBuildFiles()
    {
        PolicyClosure closure = Embedded();

        string[] Msbuild(string id) =>
            [.. closure.ExpectedHashes.Keys.Where(k => k.StartsWith($"msbuild {id} ", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

        Assert.Equal(
            [
                "msbuild meziantou.analyzer build/Meziantou.Analyzer.props",
                "msbuild meziantou.analyzer buildMultiTargeting/Meziantou.Analyzer.props",
                "msbuild meziantou.analyzer buildTransitive/Meziantou.Analyzer.props",
            ],
            Msbuild("meziantou.analyzer"),
            StringComparer.Ordinal);
        Assert.Equal(
            [
                "msbuild microsoft.visualstudio.threading.analyzers buildTransitive/AdditionalFiles/vs-threading.LegacyThreadSwitchingMembers.txt",
                "msbuild microsoft.visualstudio.threading.analyzers buildTransitive/AdditionalFiles/vs-threading.MainThreadAssertingMethods.txt",
                "msbuild microsoft.visualstudio.threading.analyzers buildTransitive/AdditionalFiles/vs-threading.MainThreadSwitchingMethods.txt",
                "msbuild microsoft.visualstudio.threading.analyzers buildTransitive/AdditionalFiles/vs-threading.MembersRequiringMainThread.txt",
                "msbuild microsoft.visualstudio.threading.analyzers buildTransitive/AdditionalFiles/vs-threading.SyncMethodsToExcludeFromVSTHRD103.frameworks.txt",
                "msbuild microsoft.visualstudio.threading.analyzers buildTransitive/Microsoft.VisualStudio.Threading.Analyzers.targets",
            ],
            Msbuild("microsoft.visualstudio.threading.analyzers"),
            StringComparer.Ordinal);
        Assert.Equal(
            [
                "msbuild microsoft.codeanalysis.bannedapianalyzers buildTransitive/Microsoft.CodeAnalysis.BannedApiAnalyzers.props",
                "msbuild microsoft.codeanalysis.bannedapianalyzers buildTransitive/Microsoft.CodeAnalysis.BannedApiAnalyzers.targets",
            ],
            Msbuild("microsoft.codeanalysis.bannedapianalyzers"),
            StringComparer.Ordinal);
    }

    // The files of Sy11a.Analyzers' own build/ folder, as packed: the same comparison as for buildTransitive/, under the msbuild tag.
    [Fact]
    public void RealEmbeddedResource_BuildKeysOfThePolicyPackageAreExactlyThePackedSet()
    {
        const string buildPrefix = "build/";
        const string keyPrefix = "msbuild sy11a.analyzers ";
        string package = Assert.Single(Directory.GetFiles(policy.FeedDirectory, "Sy11a.Analyzers.*.nupkg"));
        string[] packed;
        using (ZipArchive archive = ZipFile.OpenRead(package))
        {
            packed =
            [
                .. archive.Entries
                    .Select(entry => entry.FullName)
                    .Where(name => name.StartsWith(buildPrefix, StringComparison.Ordinal) && !name.EndsWith('/', StringComparison.Ordinal))
                    .Select(name => keyPrefix + name)
                    .Order(StringComparer.Ordinal),
            ];
        }

        Assert.NotEmpty(packed);

        string[] keys = [.. Embedded().ExpectedHashes.Keys.Where(k => k.StartsWith(keyPrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

        Assert.Equal(packed, keys, StringComparer.Ordinal);
        Assert.Equal(
            ["msbuild sy11a.analyzers build/Sy11a.Analyzers.props", "msbuild sy11a.analyzers build/Sy11a.Analyzers.targets"],
            keys,
            StringComparer.Ordinal);
    }

    [Fact]
    public void RealEmbeddedResource_BuildTransitiveKeysAreExactlyThePackedSet()
    {
        const string buildTransitivePrefix = "buildTransitive/";
        const string keyPrefix = "file sy11a.analyzers ";
        string package = Assert.Single(Directory.GetFiles(policy.FeedDirectory, "Sy11a.Analyzers.*.nupkg"));
        string[] packed;
        using (ZipArchive archive = ZipFile.OpenRead(package))
        {
            packed =
            [
                .. archive.Entries
                    .Select(entry => entry.FullName)
                    .Where(name => name.StartsWith(buildTransitivePrefix, StringComparison.Ordinal) && !name.EndsWith('/', StringComparison.Ordinal))
                    .Select(name => keyPrefix + name)
                    .Order(StringComparer.Ordinal),
            ];
        }

        Assert.NotEmpty(packed);

        PolicyClosure closure = Embedded();
        string[] keys = [.. closure.ExpectedHashes.Keys.Where(k => k.StartsWith(keyPrefix + buildTransitivePrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

        Assert.Equal(packed, keys, StringComparer.Ordinal);
        Assert.DoesNotContain(closure.ExpectedHashes.Keys, k => k.StartsWith("file ", StringComparison.Ordinal) && !k.StartsWith(keyPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public void RealEmbeddedResource_HasTheFivePackagesAndTheirFiles()
    {
        PolicyClosure closure = Embedded();

        string[] ids = [.. closure.Packages.Select(p => p.Id).Order(StringComparer.Ordinal)];
        Assert.Equal(
            [
                "meziantou.analyzer",
                "microsoft.codeanalysis.bannedapianalyzers",
                "microsoft.visualstudio.threading.analyzers",
                "roslynator.analyzers",
                "sy11a.analyzers",
            ],
            ids,
            StringComparer.Ordinal);
        Assert.All(closure.Packages, p => Assert.False(string.IsNullOrEmpty(p.Version), p.Id));
        foreach (PolicyPackage package in closure.Packages)
        {
            Assert.Contains(closure.ExpectedHashes.Keys, key => key.StartsWith($"dll {package.Id} analyzers/", StringComparison.Ordinal));
        }

        Assert.All(closure.ExpectedHashes.Values, hash => Assert.Matches("^[0-9a-f]{64}$", hash));
    }

    [Fact]
    public void RealEmbeddedResource_HasTheElevenBuildTransitiveFilesOfThePolicyPackage()
    {
        PolicyClosure closure = Embedded();

        string[] files = [.. closure.ExpectedHashes.Keys.Where(key => key.StartsWith("file ", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

        Assert.Equal(
            [
                "file sy11a.analyzers buildTransitive/BannedSymbols.Production.txt",
                "file sy11a.analyzers buildTransitive/BannedSymbols.Sy11a.TestProjects.txt",
                "file sy11a.analyzers buildTransitive/BannedSymbols.Sy11a.TierMedium.txt",
                "file sy11a.analyzers buildTransitive/BannedSymbols.Sy11a.TierSmall.txt",
                "file sy11a.analyzers buildTransitive/Sy11a.Analyzers.Generated.props",
                "file sy11a.analyzers buildTransitive/Sy11a.Analyzers.Tasks.dll",
                "file sy11a.analyzers buildTransitive/Sy11a.Analyzers.TestProjects.globalconfig",
                "file sy11a.analyzers buildTransitive/Sy11a.Analyzers.globalconfig",
                "file sy11a.analyzers buildTransitive/Sy11a.Analyzers.props",
                "file sy11a.analyzers buildTransitive/Sy11a.Analyzers.targets",
                "file sy11a.analyzers buildTransitive/Sy11a.Metrics.dll",
            ],
            files,
            StringComparer.Ordinal);
    }

    [Fact]
    public void RealEmbeddedResource_PinsTheThirdPartyVersionsOfDirectoryPackagesProps()
    {
        PolicyClosure closure = Embedded();
        string props = File.ReadAllText(Path.Combine(ToolHarness.FindRepositoryRoot(), "Directory.Packages.props"));

        foreach ((string closureId, string propsId) in new[]
        {
            ("meziantou.analyzer", "Meziantou.Analyzer"),
            ("microsoft.visualstudio.threading.analyzers", "Microsoft.VisualStudio.Threading.Analyzers"),
            ("roslynator.analyzers", "Roslynator.Analyzers"),
            ("microsoft.codeanalysis.bannedapianalyzers", "Microsoft.CodeAnalysis.BannedApiAnalyzers"),
        })
        {
            Match pin = Regex.Match(props, $"""Include="{Regex.Escape(propsId)}"[^>]*?Version="\[([^\]]+)\]""", RegexOptions.None, TimeSpan.FromSeconds(5));
            Assert.True(pin.Success, propsId);
            Assert.Equal(pin.Groups[1].Value, closure.Packages.Single(p => p.Id == closureId).Version, StringComparer.Ordinal);
        }
    }
}
