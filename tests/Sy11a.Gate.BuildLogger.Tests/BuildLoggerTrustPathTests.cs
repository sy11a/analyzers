using System.Collections;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger.Tests;

// #923: with `;hashInputs` the live logger records the build-time link answers (TrustPathAgreement per Csc task,
// MsBuildBinPathAgrees per project) and hashes the file the raw joined path opens. Pinned through the logger's record,
// on a real tree of directories and links.
public sealed class BuildLoggerTrustPathTests : IDisposable
{
    private const string CodeAnalysisDll = "/sdk/Roslyn/bincore/Microsoft.Build.Tasks.CodeAnalysis.dll";
    private const string HashInputs = ";hashInputs";

    private readonly LinkedTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private static string Sha256(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private string ProjectFile => _tree.At("App/App.csproj");

    private BuildEventContext StartCsc(LoggerHarness harness, string parameter, params string[] specs)
    {
        BuildEventContext context = MsBuildEvents.Context(projectContextId: 1);
        harness.Raise(MsBuildEvents.ProjectStarted(ProjectFile, ("TargetFramework", "net10.0")), context);
        harness.Raise(MsBuildEvents.TargetStarted("CoreCompile"), context);
        harness.Raise(MsBuildEvents.TaskStarted("Csc", CodeAnalysisDll), context);
        harness.Raise(MsBuildEvents.TaskInput(parameter, specs.Select(static s => (object)new FakeTaskItem(s)).ToList()), context);
        return context;
    }

    private static BuildEvidenceTask FinishAndReadTask(LoggerHarness harness, BuildEventContext context)
    {
        harness.Raise(MsBuildEvents.TaskFinished("Csc"), context);
        return Assert.Single(Assert.Single(harness.ShutdownAndRead().Projects).Tasks);
    }

    // <root>/App/link -> <root>/real/sub, so `link/..` is <root>/real, not <root>/App.
    private void LinkedProject()
    {
        _ = _tree.Dir("real/sub");
        _ = _tree.Link("App/link", _tree.At("real/sub"));
        _ = _tree.Dir("App/plain");
    }

    [Theory]
    [InlineData("Analyzers")]
    [InlineData("AdditionalFiles")]
    [InlineData("AnalyzerConfigFiles")]
    public void OnUnix_TheThreeTrustParameters_RecordTheJoinedAnswerPerDotSpec_AndNothingForOtherSpecs(string parameter)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");
        LinkedProject();
        using LoggerHarness harness = new(HashInputs);
        BuildEventContext context = StartCsc(harness, parameter, "link/../x.dll", "plain/../x.dll", "plain/x.dll");

        IReadOnlyDictionary<string, bool>? answers = FinishAndReadTask(harness, context).TrustPathAgreement;

        Assert.NotNull(answers);
        Assert.Equal(2, answers.Count);
        Assert.False(answers["link/../x.dll"]);
        Assert.True(answers["plain/../x.dll"]);
    }

    [Theory]
    [InlineData("Sources")]
    [InlineData("References")]
    [InlineData("EmbeddedFiles")]
    public void OnUnix_OtherCscParameters_RecordNoAnswer(string parameter)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");
        LinkedProject();
        using LoggerHarness harness = new(HashInputs);
        BuildEventContext context = StartCsc(harness, parameter, "plain/../x.dll");

        Assert.Null(FinishAndReadTask(harness, context).TrustPathAgreement);
    }

    [Fact]
    public void OnUnix_WithoutHashInputs_TheRecordHasNoTrustPathAgreementKey()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");
        LinkedProject();
        using LoggerHarness harness = new();
        BuildEventContext context = StartCsc(harness, "Analyzers", "plain/../x.dll");

        Assert.Null(FinishAndReadTask(harness, context).TrustPathAgreement);
        Assert.DoesNotContain("trustPathAgreement", File.ReadAllText(harness.RecordPath), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OnUnix_ALinkSwappedBetweenTheInputsAndTaskFinished_IsRecordedFalse_AnUnchangedAnswerStays()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");
        LinkedProject();
        _ = _tree.Dir("App/swapped");
        using LoggerHarness harness = new(HashInputs);
        BuildEventContext context = StartCsc(harness, "Analyzers", "swapped/../a.dll", "plain/../b.dll");

        _tree.ReplaceWithLink("App/swapped", _tree.At("real/sub"));
        IReadOnlyDictionary<string, bool>? answers = FinishAndReadTask(harness, context).TrustPathAgreement;

        Assert.NotNull(answers);
        Assert.False(answers["swapped/../a.dll"]);
        Assert.True(answers["plain/../b.dll"]);
    }

    [Fact]
    public void OnUnix_ALinkSwappedAfterTaskFinished_DoesNotChangeTheRecordedAnswer()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");
        LinkedProject();
        using LoggerHarness harness = new(HashInputs);
        BuildEventContext context = StartCsc(harness, "Analyzers", "plain/../b.dll");
        harness.Raise(MsBuildEvents.TaskFinished("Csc"), context);

        _tree.ReplaceWithLink("App/plain", _tree.At("real/sub"));

        Assert.True(Assert.Single(Assert.Single(harness.ShutdownAndRead().Projects).Tasks).TrustPathAgreement!["plain/../b.dll"]);
    }

    // Platform fact, pinned both ways: .NET collapses `..` lexically before it opens a path (and csc does the same), so the
    // hash of `link/../x.txt` is the hash of the lexical file App/x.txt, never of the link target's real/x.txt. If a future
    // .NET/csc follows the link before `..`, this goes red and the ruling (spec 0001 R-027, #959) must be revisited.
    [Fact]
    public void OnUnix_ALinkBeforeTheDotDot_HashesTheLexicalFileDotNetOpens_NotTheLinkTarget()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");
        LinkedProject();
        _ = _tree.WriteFile("App/x.txt", "lexical");
        _ = _tree.WriteFile("real/x.txt", "link-target");
        using LoggerHarness harness = new(HashInputs);
        BuildEventContext context = StartCsc(harness, "AdditionalFiles", "link/../x.txt");

        IReadOnlyDictionary<string, string>? hashes = FinishAndReadTask(harness, context).InputFileHashes;

        KeyValuePair<string, string> entry = Assert.Single(hashes!);
        Assert.Equal("link/../x.txt", entry.Key);
        Assert.Equal(Sha256("lexical"), entry.Value);
        Assert.NotEqual(Sha256("link-target"), entry.Value, StringComparer.Ordinal);
    }

    [Fact]
    public void OnUnix_NoLinkBeforeTheDotDot_HashesTheCollapsedFile()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");
        LinkedProject();
        _ = _tree.WriteFile("App/y.txt", "collapsed");
        using LoggerHarness harness = new(HashInputs);
        BuildEventContext context = StartCsc(harness, "AdditionalFiles", "plain/../y.txt");

        Assert.Equal(Sha256("collapsed"), FinishAndReadTask(harness, context).InputFileHashes!["plain/../y.txt"]);
    }

    // Recheck reads the same (lexical) file the hash read: changing it makes the hash unstable, changing the link target does not.
    [Fact]
    public void OnUnix_Recheck_ReadsTheSameLexicalFileAsTheHash()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");
        LinkedProject();
        string lexical = _tree.WriteFile("App/x.txt", "lexical");
        _ = _tree.WriteFile("real/x.txt", "link-target");
        _ = _tree.WriteFile("App/z.txt", "lexical");
        string targetOther = _tree.WriteFile("real/z.txt", "link-target");
        using LoggerHarness harness = new(HashInputs);
        BuildEventContext context = StartCsc(harness, "AdditionalFiles", "link/../x.txt", "link/../z.txt");

        File.WriteAllText(lexical, "changed lexical");
        File.WriteAllText(targetOther, "changed link target");
        IReadOnlyDictionary<string, string>? hashes = FinishAndReadTask(harness, context).InputFileHashes;

        Assert.NotNull(hashes);
        Assert.Equal("unstable", hashes["link/../x.txt"]);
        Assert.Equal(Sha256("lexical"), hashes["link/../z.txt"]);
    }

    private BuildEvidenceProject EvaluateAndRead(LoggerHarness harness, params (string Name, string Value)[] properties)
    {
        BuildEventContext context = MsBuildEvents.Context(projectContextId: 1);
        harness.Raise(MsBuildEvents.ProjectStarted(ProjectFile, ("TargetFramework", "net10.0")), context);
        object[] entries = [.. properties.Select(static p => (object)new DictionaryEntry(p.Name, p.Value))];
        harness.Raise(MsBuildEvents.EvaluationFinished(entries, items: null), context);
        return Assert.Single(harness.ShutdownAndRead().Projects);
    }

    // The answer is judged on the absolute spelling, or on a relative one joined with the evaluated project directory.
    [Theory]
    [InlineData(false, "plain", true)]
    [InlineData(false, "link", false)]
    [InlineData(true, "plain", true)]
    [InlineData(true, "link", false)]
    public void OnUnix_MsBuildBinPath_IsJudgedOnItsAbsoluteOrProjectJoinedSpelling(bool relative, string prefix, bool agrees)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");
        LinkedProject();
        using LoggerHarness harness = new(HashInputs);
        (string, string)[] properties = relative
            ? [("MSBuildBinPath", prefix + "/../sdk"), ("MSBuildProjectDirectory", _tree.At("App"))]
            : [("MSBuildBinPath", _tree.At("App/" + prefix + "/../dotnet/sdk"))];

        Assert.Equal(agrees, EvaluateAndRead(harness, properties).MsBuildBinPathAgrees);
    }

    [Fact]
    public void ARelativeMsBuildBinPath_WithNoProjectDirectory_IsRecordedFalse()
    {
        using LoggerHarness harness = new(HashInputs);

        BuildEvidenceProject project = EvaluateAndRead(harness, ("MSBuildBinPath", "../sdk"));

        Assert.False(project.MsBuildBinPathAgrees);
    }

    [Fact]
    public void WithoutAMsBuildBinPathOrWithoutHashInputs_NoAnswerIsRecorded()
    {
        using LoggerHarness absent = new(HashInputs);
        using LoggerHarness off = new();

        Assert.Null(EvaluateAndRead(absent, ("MSBuildProjectDirectory", "/work/App")).MsBuildBinPathAgrees);
        Assert.Null(EvaluateAndRead(off, ("MSBuildBinPath", "/sdk/bin"), ("MSBuildProjectDirectory", "/work/App")).MsBuildBinPathAgrees);
        Assert.DoesNotContain("msBuildBinPathAgrees", File.ReadAllText(off.RecordPath), StringComparison.OrdinalIgnoreCase);
    }
}
