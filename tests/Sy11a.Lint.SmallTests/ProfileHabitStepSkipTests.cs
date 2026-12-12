using Sy11a.Gate.Affected;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.SmallTests;

// Case 0006 R-044 (step 4 S4): the files the habit step skips without asking git. The root is a plain temporary
// directory, not a repository, and the base SHA names nothing: a step that reached `git cat-file blob` would throw
// AffectedException, so an empty result proves the skip came before the base read.
public sealed class ProfileHabitStepSkipTests : IDisposable
{
    private const string NoSuchSha = "0123456789abcdef0123456789abcdef01234567";

    private const string Source = "class C { void M() { var a = \"x\"; var b = \"y\"; } }\n";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-habit-skip-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task AnEmptyChange_GivesNoWarningsAndDropsNothingAsync()
    {
        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, Change([with(StringComparer.Ordinal)]), TestContext.Current.CancellationToken);

        Assert.Empty(habits.Warnings);
        Assert.False(habits.Drops("IDE0008", "App/x.cs", 1, 1, 1, 1));
    }

    [Theory]
    [InlineData("App/x.txt")]
    [InlineData("App/x.csproj")]
    [InlineData("App/x.cshtml")]
    public async Task ANonCSharpFile_IsSkippedAsync(string path)
    {
        _ = Write(path, Source);

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, Change(Files(path, Edited())), TestContext.Current.CancellationToken);

        Assert.Empty(habits.Warnings);
        Assert.False(habits.Drops("IDE0008", path, 1, 1, 1, 1));
    }

    [Fact]
    public async Task ANewFile_IsSkipped_AndFollowsTheHouseAsync()
    {
        _ = Write("App/x.cs", Source);

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, Change(Files("App/x.cs", new ChangedFileLines(WholeFile: true, []))), TestContext.Current.CancellationToken);

        Assert.Empty(habits.Warnings);
        Assert.False(habits.Drops("IDE0008", "App/x.cs", 1, 1, 1, 1));
    }

    [Fact]
    public async Task ADeletedFile_IsSkipped_WithoutReadingTheBaseAsync()
    {
        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, Change(Files("App/gone.cs", new ChangedFileLines(WholeFile: false, []) { Deletions = [3] })), TestContext.Current.CancellationToken);

        Assert.Empty(habits.Warnings);
    }

    [Fact]
    public async Task AHeadFileOverOneMebibyte_IsSkipped_WithoutReadingTheBaseAsync()
    {
        _ = Write("App/big.cs", Source + new string(' ', 1024 * 1024));

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, Change(Files("App/big.cs", Edited())), TestContext.Current.CancellationToken);

        Assert.Empty(habits.Warnings);
    }

    // `App/../App/x.cs` resolves to a file that exists under the root: only the segment check skips it.
    [Theory]
    [InlineData("App/../App/x.cs")]
    [InlineData("./App/x.cs")]
    [InlineData("App/./x.cs")]
    [InlineData("../x.cs")]
    public async Task APathWithARelativeSegment_IsSkippedAsync(string path)
    {
        _ = Write("App/x.cs", Source);

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, Change(Files(path, Edited())), TestContext.Current.CancellationToken);

        Assert.Empty(habits.Warnings);
    }

    // #841: a segment with a backslash in its name is still a relative segment when '/' splits it out; the file exists under the root.
    [Fact]
    public async Task OnUnix_ARelativeSegmentNextToABackslashInTheName_IsSkippedAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        _ = Write("App/x\\y.cs", Source);

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, Change(Files("App/../App/x\\y.cs", Edited())), TestContext.Current.CancellationToken);

        Assert.Empty(habits.Warnings);
    }

    [Fact]
    public async Task AnAbsolutePathOutsideTheRoot_IsSkippedAsync()
    {
        string outside = Directory.CreateTempSubdirectory("sy11a-habit-outside-").FullName;
        try
        {
            string file = Path.Combine(outside, "x.cs");
            await File.WriteAllTextAsync(file, Source, TestContext.Current.CancellationToken);

            ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, Change(Files(file.Replace('\\', '/'), Edited())), TestContext.Current.CancellationToken);

            Assert.Empty(habits.Warnings);
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public async Task AHeadSymlink_IsSkipped_WithoutReadingTheBaseAsync()
    {
        string target = Write("App/real.txt", Source);
        _ = File.CreateSymbolicLink(Path.Combine(_root, "App", "link.cs"), target);

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, Change(Files("App/link.cs", Edited())), TestContext.Current.CancellationToken);

        Assert.Empty(habits.Warnings);
    }

    // #575 item 6: the file itself is a plain file, but its parent directory is a symlink that leads outside the root.
    [Fact]
    public async Task AFileBehindASymlinkedParentDirectory_IsSkipped_WithoutReadingTheBaseAsync()
    {
        string outside = Directory.CreateTempSubdirectory("sy11a-habit-linked-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(outside, "x.cs"), Source, TestContext.Current.CancellationToken);
            _ = Directory.CreateSymbolicLink(Path.Combine(_root, "Linked"), outside);

            ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, Change(Files("Linked/x.cs", Edited())), TestContext.Current.CancellationToken);

            Assert.Empty(habits.Warnings);
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public async Task ADirectoryNamedLikeACSharpFile_IsSkippedAsync()
    {
        _ = Directory.CreateDirectory(Path.Combine(_root, "App", "dir.cs"));

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, Change(Files("App/dir.cs", Edited())), TestContext.Current.CancellationToken);

        Assert.Empty(habits.Warnings);
    }

    [Fact]
    public async Task ACancelledToken_ThrowsAsync()
    {
        _ = Write("App/x.cs", Source);
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await ProfileHabitStep.JudgeAsync(_root, Change(Files("App/x.cs", Edited())), cts.Token));
    }

    [Fact]
    public async Task NullArguments_ThrowAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await ProfileHabitStep.JudgeAsync(null!, Change(Files("a.cs", Edited())), ct));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await ProfileHabitStep.JudgeAsync(_root, null!, ct));
    }

    private static ChangedFileLines Edited() => new(WholeFile: false, [new ChangedLineRange(1, 1)]);

    private static Dictionary<string, ChangedFileLines> Files(string path, ChangedFileLines lines)
        => new(StringComparer.Ordinal) { [path] = lines };

    private static WorkingTreeChange Change(Dictionary<string, ChangedFileLines> files)
        => new("master", NoSuchSha, new ChangedLines(files, NoRepositoryRoot.Value));

    private string Write(string relativePath, string content)
    {
        string full = Path.Combine(_root, relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }
}
