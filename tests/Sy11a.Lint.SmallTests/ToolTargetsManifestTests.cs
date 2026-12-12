using System.Security.Cryptography;
using System.Text;
using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The hash gate for the two MSBuild targets files the tool ships (decision 0009, #472): the manifest text the build target
/// writes, the comparison with the file next to the assembly, and the manifest the real Sy11a.Lint.dll embeds.
/// </summary>
public sealed class ToolTargetsManifestTests : IDisposable
{
    private const string LintTargets = "sy11a-lint.targets";
    private const string InjectTargets = "sy11a.inject.targets";
    private const string LoggerDll = "Sy11a.Gate.BuildLogger.dll";
    private const string GateDll = "Sy11a.Gate.dll";
    private const string HashA = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string HashB = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-tool-targets-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static ToolTargetsManifest Parse(string text)
    {
        using StringReader reader = new(text);
        return ToolTargetsManifest.Parse(reader);
    }

    private static string ParseFailure(string text) =>
        Assert.Throws<InvalidOperationException>(() => Parse(text)).Message;

    private static string Hash(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private string Write(string name, string content)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void GoodFile_GivesTheLowerCaseHashPerFileName()
    {
        ToolTargetsManifest manifest = Parse($"{LintTargets} {HashA.ToUpperInvariant()}\n{InjectTargets} {HashB}\n");

        Assert.Equal(2, manifest.ExpectedHashes.Count);
        Assert.Equal(HashA, manifest.ExpectedHashes[LintTargets], StringComparer.Ordinal);
        Assert.Equal(HashB, manifest.ExpectedHashes[InjectTargets], StringComparer.Ordinal);
    }

    [Fact]
    public void BlankLines_AreSkipped()
    {
        ToolTargetsManifest manifest = Parse($"\n{LintTargets} {HashA}\n\n");

        _ = Assert.Single(manifest.ExpectedHashes);
    }

    [Fact]
    public void EmptyInput_GivesAnEmptyManifest() =>
        Assert.Empty(Parse(string.Empty).ExpectedHashes);

    [Theory]
    [InlineData("sy11a-lint.targets")]
    [InlineData("sy11a-lint.targets 0123 extra")]
    [InlineData("sy11a-lint.targets  0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData(" 0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("sy11a-lint.targets ")]
    public void WrongFieldCount_IsRejectedWithTheLineNumber(string line)
    {
        string message = ParseFailure($"{InjectTargets} {HashB}\n{line}\n");

        Assert.Contains("tool-targets.txt:2", message, StringComparison.Ordinal);
        Assert.Contains("two non-empty fields", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0123")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdeg")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde")]
    public void HashThatIsNotSixtyFourHexCharacters_IsRejectedWithTheLineNumber(string hash)
    {
        string message = ParseFailure($"{LintTargets} {hash}\n");

        Assert.Contains("tool-targets.txt:1", message, StringComparison.Ordinal);
        Assert.Contains($"hash '{hash}' is not 64 hex characters", message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateFileName_IsRejectedWithTheLineNumber()
    {
        string message = ParseFailure($"{LintTargets} {HashA}\n{LintTargets} {HashB}\n");

        Assert.Contains("tool-targets.txt:2", message, StringComparison.Ordinal);
        Assert.Contains($"duplicate file name '{LintTargets}'", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Verify_PassesForAFileWithTheRecordedBytes()
    {
        _ = Write(LintTargets, "<Project />");
        ToolTargetsManifest manifest = Parse($"{LintTargets} {Hash("<Project />")}\n");

        Assert.Null(manifest.Verify(_root, LintTargets));
    }

    [Fact]
    public void Verify_ChecksEachNamedFileAgainstItsOwnEntry()
    {
        _ = Write(LintTargets, "<Project />");
        _ = Write(InjectTargets, "<Project><Inject /></Project>");
        ToolTargetsManifest manifest = Parse($"{LintTargets} {Hash("<Project />")}\n{InjectTargets} {Hash("<Project><Inject /></Project>")}\n");

        Assert.Null(manifest.Verify(_root, LintTargets));
        Assert.Null(manifest.Verify(_root, InjectTargets));
    }

    [Theory]
    [InlineData("<Project><Evil /></Project>")]
    [InlineData("<Project />\n")]
    [InlineData("")]
    public void Verify_FileWithOtherBytes_IsATrustProblemNamingTheFile(string content)
    {
        string path = Write(LintTargets, content);
        ToolTargetsManifest manifest = Parse($"{LintTargets} {Hash("<Project />")}\n");

        ToolProblem problem = Assert.IsType<ToolProblem>(manifest.Verify(_root, LintTargets));

        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains(path, problem.Message, StringComparison.Ordinal);
        Assert.Contains("does not match the hash sy11a-lint was built with", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Verify_MissingFile_IsATrustProblemNamingTheFile()
    {
        ToolTargetsManifest manifest = Parse($"{LintTargets} {HashA}\n");

        ToolProblem problem = Assert.IsType<ToolProblem>(manifest.Verify(_root, LintTargets));

        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains(Path.Combine(_root, LintTargets), problem.Message, StringComparison.Ordinal);
        Assert.Contains("is missing", problem.Message, StringComparison.Ordinal);
    }

    // A directory in place of the file cannot be read, which is the same "missing" outcome.
    [Fact]
    public void Verify_DirectoryInPlaceOfTheFile_IsATrustProblem()
    {
        _ = Directory.CreateDirectory(Path.Combine(_root, LintTargets));
        ToolTargetsManifest manifest = Parse($"{LintTargets} {HashA}\n");

        ToolProblem problem = Assert.IsType<ToolProblem>(manifest.Verify(_root, LintTargets));

        Assert.Equal("SY-TRUST", problem.Id);
    }

    [Fact]
    public void Verify_FileWithNoEntry_IsAManifestProblemEvenWhenTheFileExists()
    {
        _ = Write(InjectTargets, "<Project />");
        ToolTargetsManifest manifest = Parse($"{LintTargets} {HashA}\n");

        ToolProblem problem = Assert.IsType<ToolProblem>(manifest.Verify(_root, InjectTargets));

        Assert.Equal("SY-MANIFEST", problem.Id);
        Assert.Contains($"no entry for {InjectTargets}", problem.Message, StringComparison.Ordinal);
    }

    // File names are matched exactly: a differently cased name is another file and has no entry.
    [Fact]
    public void Verify_FileNameInOtherCase_HasNoEntry()
    {
        ToolTargetsManifest manifest = Parse($"{LintTargets} {HashA}\n");

        ToolProblem problem = Assert.IsType<ToolProblem>(manifest.Verify(_root, "SY11A-LINT.TARGETS"));

        Assert.Equal("SY-MANIFEST", problem.Id);
    }

    // The manifest Sy11a.Lint.dll was really built with: the two targets files and, since #1369, the evidence logger the build
    // loads and the Sy11a.Gate.dll it loads from its own directory; each hash 64 lowercase hex.
    [Fact]
    public void RealEmbeddedResource_HasTheTwoTargetsFilesAndTheLoggerPair()
    {
        ToolTargetsManifest? manifest = ToolTargetsManifest.ReadFromAssembly(typeof(ToolTargetsManifest).Assembly);

        Assert.NotNull(manifest);
        Assert.Equal([LoggerDll, GateDll, LintTargets, InjectTargets], manifest.ExpectedHashes.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.All(manifest.ExpectedHashes.Values, hash => Assert.Matches("^[0-9a-f]{64}$", hash));
    }

    [Fact]
    public void ReadFromAnAssemblyWithoutTheResource_IsNull() =>
        Assert.Null(ToolTargetsManifest.ReadFromAssembly(typeof(ToolTargetsManifestTests).Assembly));

    // The files copied next to this test assembly are the build's own, so the embedded manifest accepts them.
    [Theory]
    [InlineData(LintTargets)]
    [InlineData(InjectTargets)]
    public void VerifyEmbedded_AcceptsTheTargetsFileTheBuildCopiedNextToTheAssembly(string name) =>
        Assert.Null(ToolTargetsManifest.VerifyEmbedded(AppContext.BaseDirectory, name));

    [Theory]
    [InlineData(LintTargets)]
    [InlineData(InjectTargets)]
    public void VerifyEmbedded_RefusesACopyWithOtherBytes(string name)
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, name), Path.Combine(_root, name));
        File.AppendAllText(Path.Combine(_root, name), "<!-- tampered -->\n");

        ToolProblem problem = Assert.IsType<ToolProblem>(ToolTargetsManifest.VerifyEmbedded(_root, name));

        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains(name, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifyEmbedded_RefusesAMissingFile()
    {
        ToolProblem problem = Assert.IsType<ToolProblem>(ToolTargetsManifest.VerifyEmbedded(_root, LintTargets));

        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("is missing", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifyEmbedded_RefusesAFileTheManifestDoesNotKnow()
    {
        _ = Write("other.targets", "<Project />");

        ToolProblem problem = Assert.IsType<ToolProblem>(ToolTargetsManifest.VerifyEmbedded(_root, "other.targets"));

        Assert.Equal("SY-MANIFEST", problem.Id);
    }
}
