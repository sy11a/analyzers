using System.Runtime.Versioning;
using Sy11a.Gate.Affected;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The argument lists <see cref="GitChanges"/> exposes for the git gate's own reader (#1219 item 5):
/// <c>CatFileBlobArguments</c>, <c>LsTreePathArguments</c> and <c>LsTreeFilesArguments</c> are the lists the reads run. A
/// fake <c>git</c> script records what it is started with, and each recorded call, behind the runner's own <c>-c</c> pairs,
/// is the exposed list. Unix only: the fake git is a shell script.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class GitChangesArgumentListTests : IDisposable
{
    private const char CallSeparator = '\u001e';

    private readonly ProcessStateScope _state = new("GIT_INDEX_FILE");

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-gitargs-").FullName);

    private readonly string _root;

    private readonly string _log;

    public GitChangesArgumentListTests()
    {
        string outside = Path.Combine(_base, "outside");
        _ = Directory.CreateDirectory(outside);
        Directory.SetCurrentDirectory(outside);
        _root = PlantedGit.CreateRepository(_base);
        _log = Path.Combine(_base, "calls.log");
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        RootOwnedSeam.Reset();
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    // The fake git logs one argument per line, a record separator after each call; a cat-file exits 1 (the read then asks
    // ls-tree), everything else answers nothing and exits 0.
    private void PlantRecordingGit()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fake git is a shell script");
        string body = "#!/bin/sh\nPATH=/usr/bin:/bin:/usr/sbin\nexport PATH\n"
            + "{ for a in \"$@\"; do printf '%s\\n' \"$a\"; done; printf '\\036'; } >> '" + _log + "'\n"
            + "case \" $* \" in *\" cat-file \"*) exit 1 ;; esac\nexit 0\n";
        _ = PlantedGit.Plant(Path.Combine(_base, "bin"), body);
        ProcessStateScope.SetPath(Path.Combine(_base, "bin"));
        RootOwnedSeam.Set();
    }

    // The calls the fake git received, each without the runner's leading -c pairs.
    private List<string[]> Calls()
    {
        List<string[]> calls = [];
        foreach (string call in File.ReadAllText(_log).Split(CallSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string[] lines = call.Split('\n');
            string[] arguments = lines[^1].Length is 0 ? lines[..^1] : lines;
            int start = 0;
            while (start + 1 < arguments.Length && arguments[start] is "-c")
            {
                start += 2;
            }

            calls.Add(arguments[start..]);
        }

        return calls;
    }

    [Fact]
    public void CatFileBlobArguments_IsTheBlobReadOfTheRevAndPath()
        => Assert.Equal(["cat-file", "blob", "abc123:src/a b.cs"], GitChanges.CatFileBlobArguments("abc123", "src/a b.cs"));

    [Fact]
    public void LsTreePathArguments_LeadsWithTheLiteralPathspecsGlobalOption()
    {
        Assert.Equal(
            ["--literal-pathspecs", "ls-tree", "--full-tree", "-z", "abc123", "--", "src/a*.cs"],
            GitChanges.LsTreePathArguments("abc123", "src/a*.cs"));
    }

    [Fact]
    public void LsTreeFilesArguments_ListsEveryTrackedPathNulSeparated()
        => Assert.Equal(["ls-tree", "-r", "--name-only", "-z", "abc123"], GitChanges.LsTreeFilesArguments("abc123"));

    [Fact]
    public async Task ReadAtAsync_RunsTheCatFileListAndThenTheLsTreeListAsync()
    {
        PlantRecordingGit();

        string? text = await GitChanges.ReadAtAsync(_root, "abc123", "src/a.cs", Token);

        Assert.Null(text);
        List<string[]> calls = Calls();
        Assert.Equal(2, calls.Count);
        Assert.Equal(GitChanges.CatFileBlobArguments("abc123", "src/a.cs"), calls[0]);
        Assert.Equal(GitChanges.LsTreePathArguments("abc123", "src/a.cs"), calls[1]);
    }

    [Fact]
    public async Task ListFilesAtAsync_RunsTheLsTreeFilesListAsync()
    {
        PlantRecordingGit();

        IReadOnlyList<string> paths = await GitChanges.ListFilesAtAsync(_root, "abc123", Token);

        Assert.Empty(paths);
        string[] call = Assert.Single(Calls());
        Assert.Equal(GitChanges.LsTreeFilesArguments("abc123"), call);
    }
}
