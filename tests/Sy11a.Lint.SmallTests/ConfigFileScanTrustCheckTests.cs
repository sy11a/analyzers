using System.Security.Cryptography;
using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

public sealed class ConfigFileScanTrustCheckTests : IDisposable
{
    private const string EmptySha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-scantrust-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string Sha(string content) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

    private string Write(string name, string content)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static CompiledProject Project(string[] files, params (string Path, string Hash)[] hashes)
    {
        return new("App", "net10.0", "app.sarif", "/repo/App/App.csproj")
        {
            ConfigFiles = files,
            InputFileHashes = hashes.ToDictionary(h => h.Path, h => h.Hash, StringComparer.Ordinal),
        };
    }

    [Fact]
    public void MatchingHashes_AreClean()
    {
        string file = Write(".editorconfig", "root = true");

        ToolProblem? problem = ConfigFileScanTrustCheck.Verify([Project([file], (file, Sha("root = true")))], requireCompileTimeHashes: true, new ConfigFileSnapshot());

        Assert.Null(problem);
    }

    [Fact]
    public void AnEmptyFileWithTheEmptyHash_IsClean()
    {
        string file = Write("empty.editorconfig", string.Empty);

        ToolProblem? problem = ConfigFileScanTrustCheck.Verify([Project([file], (file, EmptySha256))], requireCompileTimeHashes: true, new ConfigFileSnapshot());

        Assert.Null(problem);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMissingFile_IsATrustProblemNamingThePath(bool requireHashes)
    {
        string file = Path.Combine(_root, "gone.editorconfig");

        ToolProblem? problem = ConfigFileScanTrustCheck.Verify([Project([file], (file, Sha("x")))], requireHashes, new ConfigFileSnapshot());

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains(file, problem.Message, StringComparison.Ordinal);
        Assert.Contains("is missing or unreadable at scan time", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NoCompileTimeHashInHashMode_IsATrustProblem()
    {
        string file = Write(".editorconfig", "root = true");

        ToolProblem? problem = ConfigFileScanTrustCheck.Verify([Project([file])], requireCompileTimeHashes: true, new ConfigFileSnapshot());

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains(file, problem.Message, StringComparison.Ordinal);
        Assert.Contains("has no compile-time hash", problem.Message, StringComparison.Ordinal);
    }

    // #1283 minor 4: the project path and target framework the build reported are written out once in the SY-TRUST
    // message (CheckCommand writes it raw to stderr); 4514f939 quoted them raw.
    [Fact]
    public void AHostileProjectPathAndTargetFramework_AreNeutralisedOnce()
    {
        string file = Write(".editorconfig", "root = true");
        CompiledProject project = Project([file]) with { ProjectPath = "/repo/A" + HostileSpelling.Marks + "/App.csproj", TargetFramework = HostileSpelling.Framework };

        ToolProblem? problem = ConfigFileScanTrustCheck.Verify([project], requireCompileTimeHashes: true, new ConfigFileSnapshot());

        Assert.NotNull(problem);
        Assert.StartsWith(
            $"config files the compiler received could not be checked: '{file}' for /repo/A{HostileSpelling.MarksShown}/App.csproj ({HostileSpelling.FrameworkShown}): ",
            problem.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void NoCompileTimeHashInMsBuildMode_IsClean()
    {
        string file = Write(".editorconfig", "root = true");

        Assert.Null(ConfigFileScanTrustCheck.Verify([Project([file])], requireCompileTimeHashes: false, new ConfigFileSnapshot()));
    }

    [Fact]
    public void ChangedBytes_AreATrustProblemNamingBothHashes()
    {
        string file = Write(".editorconfig", "after");

        ToolProblem? problem = ConfigFileScanTrustCheck.Verify([Project([file], (file, Sha("before")))], requireCompileTimeHashes: true, new ConfigFileSnapshot());

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("changed after the compile", problem.Message, StringComparison.Ordinal);
        Assert.Contains(Sha("before"), problem.Message, StringComparison.Ordinal);
        Assert.Contains(Sha("after"), problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnstableCompileTimeHash_IsATrustProblem()
    {
        string file = Write(".editorconfig", "root = true");

        ToolProblem? problem = ConfigFileScanTrustCheck.Verify([Project([file], (file, "unstable"))], requireCompileTimeHashes: true, new ConfigFileSnapshot());

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("changed after the compile", problem.Message, StringComparison.Ordinal);
        Assert.Contains("unstable", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SeveralFailures_AreOneProblemListingAll()
    {
        string gone = Path.Combine(_root, "gone.editorconfig");
        string changed = Write("changed.editorconfig", "after");
        string good = Write("good.editorconfig", "same");

        ToolProblem? problem = ConfigFileScanTrustCheck.Verify(
            [Project([gone, changed, good], (gone, Sha("x")), (changed, Sha("before")), (good, Sha("same")))],
            requireCompileTimeHashes: true, new ConfigFileSnapshot());

        Assert.NotNull(problem);
        Assert.Contains(gone, problem.Message, StringComparison.Ordinal);
        Assert.Contains(changed, problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(good, problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailureReason_NoHashNow_IsMissingInBothModes(bool requireHashes)
    {
        string? reason = ConfigFileScanTrustCheck.FailureReason(nowHash: null, requireHashes, Hashes(("/r/.editorconfig", EmptySha256)), "/r/.editorconfig");

        Assert.Equal("is missing or unreadable at scan time", reason);
    }

    [Fact]
    public void FailureReason_MsBuildModeWithoutAnEntry_Passes() =>
        Assert.Null(ConfigFileScanTrustCheck.FailureReason(EmptySha256, requireCompileTimeHashes: false, Hashes(), "/r/.editorconfig"));

    [Fact]
    public void FailureReason_HashModeWithoutAnEntry_HasNoCompileTimeHash()
    {
        string? reason = ConfigFileScanTrustCheck.FailureReason(EmptySha256, requireCompileTimeHashes: true, Hashes(("/r/other", EmptySha256)), "/r/.editorconfig");

        Assert.Equal("has no compile-time hash", reason);
    }

    [Fact]
    public void FailureReason_SameHashInAnotherCase_Passes() =>
        Assert.Null(ConfigFileScanTrustCheck.FailureReason(EmptySha256, requireCompileTimeHashes: true, Hashes(("/r/.editorconfig", EmptySha256.ToUpperInvariant())), "/r/.editorconfig"));

    [Fact]
    public void FailureReason_DifferentHash_NamesBoth()
    {
        string now = Sha("x");

        string? reason = ConfigFileScanTrustCheck.FailureReason(now, requireCompileTimeHashes: true, Hashes(("/r/.editorconfig", "unstable")), "/r/.editorconfig");

        Assert.Equal($"changed after the compile (compile-time SHA-256 unstable, now {now})", reason);
    }

    private static Dictionary<string, string> Hashes(params (string Path, string Hash)[] hashes) =>
        hashes.ToDictionary(h => h.Path, h => h.Hash, StringComparer.Ordinal);
}
