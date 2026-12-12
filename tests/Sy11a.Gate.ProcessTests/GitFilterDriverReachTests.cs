using Sy11a.Gate.Affected;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #911, the other ways a driver reaches the gate's git: a driver defined only through <c>includeIf "onbranch:..."</c> or
/// <c>includeIf "gitdir:..."</c>; an old-style section <c>[filter.EVIL]</c> that git reads back as <c>filter.evil</c>; and a
/// submodule whose own config and attributes name a filter (kept away from the gate's git by <c>--ignore-submodules=dirty</c>,
/// not by the neutralizing list). Each row has a control that runs the driver with the plain git, then every entry point of
/// <see cref="GitChanges"/> leaves no marker and still reports the changed file. Real git, no network; Unix only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitFilterDriverReachTests : IDisposable
{
    private readonly GitHomeScope _scope = new("sy11a-filter-reach-");

    private readonly string _base;

    public GitFilterDriverReachTests() => _base = _scope.Base;

    public static TheoryData<string, string> EntryRows
    {
        get
        {
            TheoryData<string, string> data = [];
            foreach (string row in new[] { "includeif-onbranch", "includeif-gitdir", "old-style-section" })
            {
                foreach (string entry in FilterDriverFixture.Entries)
                {
                    data.Add(row, entry);
                }
            }

            return data;
        }
    }

    public static TheoryData<string> EntryNames => [.. FilterDriverFixture.Entries];

    public static TheoryData<string> RowNames => ["includeif-onbranch", "includeif-gitdir", "old-style-section"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scope.Dispose();

    private async Task<(string Repository, string Marker)> CreateAsync(string row)
    {
        (string repository, _) = await HostileRepository.CreateCommittedAsync(_base, "reach", Token);
        (string script, string marker) = await FilterDriverFixture.WriteScriptAsync(_base, Token);
        await FilterDriverFixture.NameDriverAsync(repository, FilterDriverFixture.Evil, infoAttributes: false, Token);
        string body = "\tclean = " + script + "\n\tsmudge = " + script + "\n";
        if (row is "old-style-section")
        {
            await File.AppendAllTextAsync(FilterDriverFixture.ConfigFile(repository), "[filter.EVIL]\n" + body, Token);
        }
        else
        {
            string extra = Path.Combine(_base, "extra.gitconfig");
            await File.WriteAllTextAsync(extra, "[filter \"evil\"]\n" + body, Token);
            string condition = row is "includeif-onbranch" ? "onbranch:main" : "gitdir:" + repository + "/";
            await File.AppendAllTextAsync(FilterDriverFixture.ConfigFile(repository), "[includeIf \"" + condition + "\"]\n\tpath = " + extra + "\n", Token);
        }

        await FilterDriverFixture.DirtyTheTreeAsync(repository, Token);
        return (repository, marker);
    }

    [Theory]
    [MemberData(nameof(RowNames))]
    public async Task Control_APlainDiffRunsTheDriverAsync(string row)
    {
        (string repository, string marker) = await CreateAsync(row);

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["diff", "--name-only", "HEAD"], Token);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Theory]
    [MemberData(nameof(EntryRows))]
    public async Task NoEntryPointRunsTheDriverAndTheChangedFileIsStillReportedAsync(string row, string entry)
    {
        (string repository, string marker) = await CreateAsync(row);

        IReadOnlyCollection<string> changed = await FilterDriverFixture.ChangedAsync(repository, entry, _base, Token);

        Assert.False(File.Exists(marker), "the gate's git ran the driver (" + row + ", " + entry + ")");
        Assert.Contains("b.txt", changed, StringComparer.Ordinal);
        Assert.DoesNotContain("a.txt", changed, StringComparer.Ordinal);
    }

    // The submodule: its own config defines the filter and its own .git/info/attributes uses it; the parent says
    // submodule.sub.ignore=none, which beats every config default, so only the --ignore-submodules=dirty flag keeps the
    // parent's diff out of the submodule's work tree.
    private async Task<(string Parent, string Marker)> CreateSubmoduleAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fixtures are Unix repositories");
        string source = Directory.CreateDirectory(Path.Combine(_base, "sub-source")).FullName;
        _ = await HostileRepository.SetUpAsync(source, Token, "init", "--quiet", "--initial-branch=main");
        await File.WriteAllTextAsync(Path.Combine(source, "s.txt"), "s\n", Token);
        _ = await HostileRepository.SetUpAsync(source, Token, "add", "s.txt");
        _ = await HostileRepository.SetUpAsync(source, Token, "commit", "--quiet", "-m", "s");

        (string parent, _) = await HostileRepository.CreateCommittedAsync(_base, "parent", Token);
        _ = await HostileRepository.SetUpAsync(parent, Token, "-c", "protocol.file.allow=always", "submodule", "add", "--quiet", source, "sub");
        _ = await HostileRepository.SetUpAsync(parent, Token, "commit", "--quiet", "-m", "with sub");

        string submodule = Path.Combine(parent, "sub");
        (string script, string marker) = await FilterDriverFixture.WriteScriptAsync(_base, Token);
        string subGitDirectory = await HostileRepository.SetUpAsync(submodule, Token, "rev-parse", "--absolute-git-dir");
        _ = Directory.CreateDirectory(Path.Combine(subGitDirectory, "info"));
        await File.WriteAllTextAsync(Path.Combine(subGitDirectory, "info", "attributes"), "* filter=evil\n", Token);
        _ = await HostileRepository.SetUpAsync(submodule, Token, "config", "filter.evil.clean", script);
        _ = await HostileRepository.SetUpAsync(submodule, Token, "config", "filter.evil.smudge", script);
        _ = await HostileRepository.SetUpAsync(parent, Token, "config", "submodule.sub.ignore", "none");
        await File.WriteAllTextAsync(Path.Combine(parent, "b.txt"), "b\nchanged\n", Token);
        HostileRepository.MakeStatDirty(submodule, "s.txt");
        return (parent, marker);
    }

    [Fact]
    public async Task Control_APlainDiffInTheSuperprojectRunsTheSubmodulesFilterAsync()
    {
        (string parent, string marker) = await CreateSubmoduleAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(parent, ["diff", "--name-only", "HEAD"], Token);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Theory]
    [MemberData(nameof(EntryNames))]
    public async Task IgnoreSubmodulesDirtyKeepsTheSubmodulesFilterFromRunningAtEveryEntryPointAsync(string entry)
    {
        (string parent, string marker) = await CreateSubmoduleAsync();

        IReadOnlyCollection<string> changed = await FilterDriverFixture.ChangedAsync(parent, entry, _base, Token);

        Assert.False(File.Exists(marker), "the gate's git ran the submodule's filter (" + entry + ")");
        Assert.Contains("b.txt", changed, StringComparer.Ordinal);
    }
}
