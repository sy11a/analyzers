using System.Security.Cryptography;
using System.Text;
using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger.Tests;

// Issue #478: with `;hashInputs` after the record path, the live logger hashes the files a Csc task receives as
// AdditionalFiles and AnalyzerConfigFiles when the inputs are logged, re-checks them when the task finishes, and writes
// spec -> SHA-256 into the record's InputFileHashes. CompileInputHashes is internal to the logger, so its behaviour is
// pinned here through the logger's record.
public sealed class BuildLoggerInputHashTests
{
    private const string CodeAnalysisDll = "/sdk/Roslyn/bincore/Microsoft.Build.Tasks.CodeAnalysis.dll";
    private const string HashInputs = ";hashInputs";

    private static string Sha256(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static string ProjectFile(LoggerHarness harness) => Path.Combine(harness.Directory, "App", "App.csproj");

    // Starts a project whose file lies in the harness directory, so a relative item spec resolves under it.
    private static BuildEventContext StartTask(LoggerHarness harness, string taskName, string assemblyLocation = CodeAnalysisDll)
    {
        BuildEventContext context = MsBuildEvents.Context(projectContextId: 1);
        harness.Raise(MsBuildEvents.ProjectStarted(ProjectFile(harness), ("TargetFramework", "net10.0")), context);
        harness.Raise(MsBuildEvents.TargetStarted("CoreCompile"), context);
        harness.Raise(MsBuildEvents.TaskStarted(taskName, assemblyLocation), context);
        return context;
    }

    private static string WriteFile(LoggerHarness harness, string relative, string content)
    {
        string path = Path.Combine(harness.Directory, relative);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static void Input(LoggerHarness harness, BuildEventContext context, string parameter, params string[] specs)
        => harness.Raise(MsBuildEvents.TaskInput(parameter, specs.Select(static s => (object)new FakeTaskItem(s)).ToList()), context);

    private static BuildEvidenceTask OnlyTask(LoggerHarness harness)
        => Assert.Single(Assert.Single(harness.ShutdownAndRead().Projects).Tasks);

    // Starts a Csc task and logs `specs` as its `parameter` input.
    private static BuildEventContext StartCsc(LoggerHarness harness, string parameter, params string[] specs)
    {
        BuildEventContext context = StartTask(harness, "Csc");
        Input(harness, context, parameter, specs);
        return context;
    }

    // Writes one file under the harness directory and starts a Csc task that receives it as AdditionalFiles.
    private static (string File, BuildEventContext Context) StartCscWithAdditionalFile(LoggerHarness harness, string relative, string content)
    {
        string file = WriteFile(harness, relative, content);
        return (file, StartCsc(harness, "AdditionalFiles", file));
    }

    private static void FinishCsc(LoggerHarness harness, BuildEventContext context)
        => harness.Raise(MsBuildEvents.TaskFinished("Csc"), context);

    // Finishes the Csc task and returns the hashes of the only task in the record.
    private static IReadOnlyDictionary<string, string>? FinishCscAndReadHashes(LoggerHarness harness, BuildEventContext context)
    {
        FinishCsc(harness, context);
        return OnlyTask(harness).InputFileHashes;
    }

    // Finishes the Csc task and asserts that the record has no InputFileHashes key and the task no hashes.
    private static void FinishCscAndAssertNoHashesKey(LoggerHarness harness, BuildEventContext context)
    {
        FinishCsc(harness, context);
        harness.Logger.Shutdown();

        Assert.DoesNotContain("inputFileHashes", File.ReadAllText(harness.RecordPath), StringComparison.OrdinalIgnoreCase);
        Assert.Null(Assert.Single(Assert.Single(harness.ReadRecord().Projects).Tasks).InputFileHashes);
    }

    private static string CreateSparseFile(LoggerHarness harness, string name, long length)
    {
        string path = Path.Combine(harness.Directory, name);
        using FileStream stream = File.Create(path);
        // Sparse: the length is set without writing the bytes.
        stream.SetLength(length);
        return path;
    }

    [Fact]
    public void WithHashInputs_ACscAdditionalFile_GetsItsSha256InTheRecord()
    {
        using LoggerHarness harness = new(HashInputs);
        (string file, BuildEventContext context) = StartCscWithAdditionalFile(harness, "house-rules/BannedSymbols.txt", "T:System.Console;no console\n");

        FinishCsc(harness, context);
        BuildEvidenceTask task = OnlyTask(harness);

        Assert.NotNull(task.InputFileHashes);
        KeyValuePair<string, string> entry = Assert.Single(task.InputFileHashes);
        Assert.Equal(file, entry.Key);
        Assert.Equal(Sha256("T:System.Console;no console\n"), entry.Value);
        Assert.Equal(file, Assert.Single(Assert.Single(task.Inputs).Items).Spec);
    }

    [Fact]
    public void WithHashInputs_AnAnalyzerConfigFile_IsHashedToo()
    {
        using LoggerHarness harness = new(HashInputs);
        string file = WriteFile(harness, ".editorconfig", "root = true\n");
        BuildEventContext context = StartCsc(harness, "AnalyzerConfigFiles", file);

        Assert.Equal(Sha256("root = true\n"), FinishCscAndReadHashes(harness, context)![file]);
    }

    [Fact]
    public void ARelativeSpec_IsResolvedUnderTheProjectDirectory_AndKeyedByTheSpecAsLogged()
    {
        using LoggerHarness harness = new(HashInputs);
        _ = WriteFile(harness, "App/extra/list.txt", "listed\n");
        BuildEventContext context = StartCsc(harness, "AdditionalFiles", "extra/list.txt");

        KeyValuePair<string, string> entry = Assert.Single(FinishCscAndReadHashes(harness, context)!);
        Assert.Equal(("extra/list.txt", Sha256("listed\n")), (entry.Key, entry.Value));
    }

    [Fact]
    public void TheTaskNameIsMatchedWithoutRegardToCase()
    {
        using LoggerHarness harness = new(HashInputs);
        string file = WriteFile(harness, "a.txt", "a");
        BuildEventContext context = StartTask(harness, "csc");
        Input(harness, context, "AdditionalFiles", file);

        Assert.Equal(Sha256("a"), OnlyTask(harness).InputFileHashes![file]);
    }

    [Fact]
    public void WithoutHashInputs_TheRecordHasNoInputFileHashesKey()
    {
        using LoggerHarness harness = new();
        (_, BuildEventContext context) = StartCscWithAdditionalFile(harness, "a.txt", "a");

        FinishCscAndAssertNoHashesKey(harness, context);
    }

    [Fact]
    public void OtherCscParameters_AreNotHashed_AndNoEntriesMeansNoKey()
    {
        using LoggerHarness harness = new(HashInputs);
        string file = WriteFile(harness, "A.cs", "class A {}");
        BuildEventContext context = StartTask(harness, "Csc");

        foreach (string parameter in new[] { "Sources", "References", "Analyzers", "EmbeddedFiles", "additionalfiles" })
        {
            Input(harness, context, parameter, file);
        }

        FinishCscAndAssertNoHashesKey(harness, context);
    }

    [Fact]
    public void ANonCscTask_IsNotHashed()
    {
        using LoggerHarness harness = new(HashInputs);
        string file = WriteFile(harness, "a.txt", "a");
        BuildEventContext context = StartTask(harness, "GenerateMSBuildEditorConfigFileCore", "/sdk/Other.dll");

        Input(harness, context, "FileName", file);
        Input(harness, context, "AdditionalFiles", file);
        harness.Raise(MsBuildEvents.TaskFinished("GenerateMSBuildEditorConfigFileCore"), context);

        Assert.Null(OnlyTask(harness).InputFileHashes);
    }

    [Fact]
    public void EmptyMissingAndInvalidSpecs_GetNoEntry()
    {
        using LoggerHarness harness = new(HashInputs);
        string present = WriteFile(harness, "present.txt", "p");
        BuildEventContext context = StartCsc(harness, "AdditionalFiles", string.Empty, Path.Combine(harness.Directory, "missing.txt"), "bad\0name.txt", present);

        KeyValuePair<string, string> entry = Assert.Single(FinishCscAndReadHashes(harness, context)!);
        Assert.Equal((present, Sha256("p")), (entry.Key, entry.Value));
    }

    [Fact]
    public void ADirectorySpec_GetsNoEntry()
    {
        using LoggerHarness harness = new(HashInputs);
        string directory = Path.Combine(harness.Directory, "dir");
        _ = Directory.CreateDirectory(directory);
        _ = StartCsc(harness, "AdditionalFiles", directory);

        Assert.Null(OnlyTask(harness).InputFileHashes);
    }

    [Fact]
    public void AFileOverTheSizeCap_GetsNoEntry()
    {
        using LoggerHarness harness = new(HashInputs);
        string large = CreateSparseFile(harness, "large.txt", (16L * 1024 * 1024) + 1);
        _ = StartCsc(harness, "AdditionalFiles", large);

        Assert.Null(OnlyTask(harness).InputFileHashes);
    }

    [Fact]
    public void AFileOfExactlyTheSizeCap_IsHashed()
    {
        using LoggerHarness harness = new(HashInputs);
        string atCap = CreateSparseFile(harness, "cap.txt", 16L * 1024 * 1024);
        _ = StartCsc(harness, "AdditionalFiles", atCap);

        string expected = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(atCap))).ToLowerInvariant();
        Assert.Equal(expected, OnlyTask(harness).InputFileHashes![atCap]);
    }

    [Fact]
    public void AFileChangedBeforeTheTaskFinished_IsUnstable_AndAnUnchangedOneKeepsItsHash()
    {
        using LoggerHarness harness = new(HashInputs);
        string changed = WriteFile(harness, "changed.txt", "before");
        string deleted = WriteFile(harness, "deleted.txt", "gone soon");
        string unchanged = WriteFile(harness, "unchanged.txt", "same");
        BuildEventContext context = StartCsc(harness, "AdditionalFiles", changed, deleted, unchanged);

        File.WriteAllText(changed, "after");
        File.Delete(deleted);
        IReadOnlyDictionary<string, string> hashes = FinishCscAndReadHashes(harness, context)!;

        Assert.Equal("unstable", hashes[changed]);
        Assert.Equal("unstable", hashes[deleted]);
        Assert.Equal(Sha256("same"), hashes[unchanged]);
    }

    // A swap restored after the inputs were logged: the validated bytes are back at TaskFinished, but the compiler may
    // have read the swapped ones, so the file is unstable rather than carrying either hash.
    [Fact]
    public void ValidatedBytesRestoredAfterTheInputsWereLogged_AreUnstable()
    {
        using LoggerHarness harness = new(HashInputs);
        (string file, BuildEventContext context) = StartCscWithAdditionalFile(harness, "BannedSymbols.txt", "// nothing is banned\n");

        File.WriteAllText(file, "T:System.Console;no console\n");

        Assert.Equal("unstable", FinishCscAndReadHashes(harness, context)![file]);
    }

    [Fact]
    public void AFileChangedAfterTheTaskFinished_KeepsItsInputTimeHash()
    {
        using LoggerHarness harness = new(HashInputs);
        (string file, BuildEventContext context) = StartCscWithAdditionalFile(harness, "a.txt", "before");
        FinishCsc(harness, context);

        File.WriteAllText(file, "after");

        Assert.Equal(Sha256("before"), OnlyTask(harness).InputFileHashes![file]);
    }

    [Fact]
    public void EachCscTask_HashesAndRechecksItsOwnInputs()
    {
        using LoggerHarness harness = new(HashInputs);
        (string file, BuildEventContext context) = StartCscWithAdditionalFile(harness, "a.txt", "before");
        File.WriteAllText(file, "after");
        FinishCsc(harness, context);

        // A second Csc in another target of the same project context, logged after the first one finished.
        BuildEventContext second = MsBuildEvents.Context(projectContextId: 1, targetId: 2, taskId: 2);
        File.WriteAllText(file, "before");
        harness.Raise(MsBuildEvents.TargetStarted("CoreCompile"), second);
        harness.Raise(MsBuildEvents.TaskStarted("Csc", CodeAnalysisDll), second);
        Input(harness, second, "AdditionalFiles", file);
        FinishCsc(harness, second);
        BuildEvidenceProject project = Assert.Single(harness.ShutdownAndRead().Projects);

        Assert.Equal(2, project.Tasks.Count);
        Assert.Equal("unstable", project.Tasks[0].InputFileHashes![file]);
        Assert.Equal(Sha256("before"), project.Tasks[1].InputFileHashes![file]);
    }

    [Theory]
    [InlineData(";hashInputs", true)]
    [InlineData("; hashInputs ", true)]
    [InlineData(";other;hashInputs", true)]
    [InlineData("", false)]
    [InlineData(";other", false)]
    [InlineData(";HashInputs", false)]
    [InlineData(";hashInputsExtra", false)]
    public void TheHashInputsFlag_IsABareOrdinalWordAfterTheRecordPath(string flags, bool hashes)
    {
        using LoggerHarness harness = new(flags);
        (_, BuildEventContext context) = StartCscWithAdditionalFile(harness, "a.txt", "a");
        FinishCsc(harness, context);
        harness.Logger.Shutdown();

        // The record path is only the part before the first ';', whatever the flags.
        Assert.True(File.Exists(harness.RecordPath));
        Assert.Equal(hashes, Assert.Single(Assert.Single(harness.ReadRecord().Projects).Tasks).InputFileHashes is not null);
    }
}
