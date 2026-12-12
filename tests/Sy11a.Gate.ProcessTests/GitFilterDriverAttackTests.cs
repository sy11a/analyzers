using Sy11a.Gate.Affected;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #911: the repository under check names a filter driver (<c>* filter=evil</c> in <c>.gitattributes</c> or
/// <c>.git/info/attributes</c>) and defines its program in its config, so a git that hashes the work tree of a stat-dirty
/// file runs the program. Each row is shown hostile first by its control (a plain <c>git diff --name-only HEAD</c> leaves the
/// marker), then each work-tree read of <see cref="GitChanges"/> leaves none and still reports the changed file. Rows: clean
/// and smudge, a process filter, <c>required=true</c>, a driver defined only in an included file, a driver named only in
/// <c>.git/info/attributes</c>; and a driver name that holds <c>=</c>, which would turn the neutralizing <c>-c</c> pair into
/// the setting of another driver: every entry point refuses it. Real git, no network; Unix only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitFilterDriverAttackTests : IDisposable
{
    // The gate's git reads no user config file since #1446; an empty home keeps the plain git of the controls the same.
    private readonly GitHomeScope _scope = new("sy11a-filter-");

    private readonly string _base;

    public GitFilterDriverAttackTests() => _base = _scope.Base;

    private static readonly (string Kind, bool Info)[] _kinds =
    [
        ("clean-smudge", false),
        ("process", false),
        ("required", false),
        ("included", false),
        ("clean-smudge", true),
    ];

    private static readonly string[] _entries = FilterDriverFixture.Entries;

    public static TheoryData<string, bool> Rows
    {
        get
        {
            TheoryData<string, bool> data = [];
            foreach ((string kind, bool info) in _kinds)
            {
                data.Add(kind, info);
            }

            return data;
        }
    }

    public static TheoryData<string, bool, string> EntryRows
    {
        get
        {
            TheoryData<string, bool, string> data = [];
            foreach (string entry in _entries)
            {
                foreach ((string kind, bool info) in _kinds)
                {
                    data.Add(entry, info, kind);
                }
            }

            return data;
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scope.Dispose();

    private async Task<(string Repository, string Marker)> CreateAsync(string kind, bool infoAttributes)
    {
        (string repository, _) = await HostileRepository.CreateCommittedAsync(_base, "filtered", Token);
        (string script, string marker) = await FilterDriverFixture.WriteScriptAsync(_base, Token);
        await FilterDriverFixture.NameDriverAsync(repository, FilterDriverFixture.Evil, infoAttributes, Token);

        await DefineDriverAsync(repository, script, kind);
        await FilterDriverFixture.DirtyTheTreeAsync(repository, Token);
        return (repository, marker);
    }

    private async Task DefineDriverAsync(string repository, string script, string kind)
    {
        const string Key = "filter.evil.";
        if (kind is "process")
        {
            _ = await HostileRepository.SetUpAsync(repository, Token, "config", Key + "process", script);
            return;
        }

        if (kind is "included")
        {
            string extra = Path.Combine(_base, "extra.gitconfig");
            await File.WriteAllTextAsync(extra, "[filter \"evil\"]\n\tclean = " + script + "\n\tsmudge = " + script + "\n", Token);
            _ = await HostileRepository.SetUpAsync(repository, Token, "config", "include.path", extra);
            return;
        }

        if (kind is "required")
        {
            _ = await HostileRepository.SetUpAsync(repository, Token, "config", Key + "required", "true");
        }

        _ = await HostileRepository.SetUpAsync(repository, Token, "config", Key + "clean", script);
        _ = await HostileRepository.SetUpAsync(repository, Token, "config", Key + "smudge", script);
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public async Task Control_APlainDiffRunsTheFilterProgramOnAStatDirtyFileAsync(string kind, bool infoAttributes)
    {
        (string repository, string marker) = await CreateAsync(kind, infoAttributes);

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["diff", "--name-only", "HEAD"], Token);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Theory]
    [MemberData(nameof(EntryRows))]
    public async Task NoEntryPointRunsTheFilterProgramAndTheChangedFileIsStillReportedAsync(string entry, bool infoAttributes, string kind)
    {
        (string repository, string marker) = await CreateAsync(kind, infoAttributes);

        IReadOnlyCollection<string> changed = await FilterDriverFixture.ChangedAsync(repository, entry, _base, Token);

        Assert.False(File.Exists(marker), "the gate's git ran the filter program (" + entry + ")");
        Assert.Contains("b.txt", changed, StringComparer.Ordinal);
        Assert.DoesNotContain("a.txt", changed, StringComparer.Ordinal);
        Assert.Contains("u.txt", changed, StringComparer.Ordinal);
    }

    // The = attack: the name holds =, so `-c filter.<name>.clean=` would set the clean program of driver x to the rest of the
    // name. The value is a command that leaves the marker.

    private async Task<(string Repository, string Marker, string Name)> CreateEqualsAsync(bool plainEquals)
    {
        (string repository, _) = await HostileRepository.CreateCommittedAsync(_base, "equals", Token);
        string marker = Path.Combine(_base, "equals-ran");
        string name = plainEquals ? "a=b" : "x.clean=touch '" + marker + "' #";
        await FilterDriverFixture.NameDriverAsync(repository, plainEquals ? "a=b" : "x", infoAttributes: false, Token);
        await File.AppendAllTextAsync(FilterDriverFixture.ConfigFile(repository), "[filter \"" + name + "\"]\n\tclean = true\n", Token);
        await FilterDriverFixture.DirtyTheTreeAsync(repository, Token);
        return (repository, marker, name);
    }

    [Fact]
    public async Task Control_TheNaivePairOfAnEqualsNameSetsTheCleanProgramOfAnotherDriverAsync()
    {
        (string repository, string marker, string name) = await CreateEqualsAsync(plainEquals: false);

        FixtureGitRun run = await HostileRepository.RunAsync(
            repository, ["-c", "filter." + name + ".clean=", "diff", "--name-only", "HEAD"], Token);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Theory]
    [InlineData("lines", false)]
    [InlineData("temp-index", false)]
    [InlineData("pairing-moves", false)]
    [InlineData("get", false)]
    [InlineData("lines", true)]
    [InlineData("temp-index", true)]
    [InlineData("pairing-moves", true)]
    [InlineData("get", true)]
    public async Task AnEqualsInADriverNameFailsTheReadWithoutRunningAnythingAsync(string entry, bool plainEquals)
    {
        (string repository, string marker, string name) = await CreateEqualsAsync(plainEquals);

        AffectedException error = await Assert.ThrowsAsync<AffectedException>(async () => await FilterDriverFixture.ChangedAsync(repository, entry, _base, Token));

        Assert.Contains(name, error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(marker), "the gate's git ran the program of the = name (" + entry + ")");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NeutralizingArgumentsRefuseAnEqualsInADriverNameAsync(bool plainEquals)
    {
        (string repository, string marker, _) = await CreateEqualsAsync(plainEquals);

        _ = await Assert.ThrowsAsync<IOException>(
            async () => await GitFilterDrivers.NeutralizingArgumentsAsync(repository, gitDirectory: null, Token));

        Assert.False(File.Exists(marker));
    }

    // #1246 item 10, a regression pin (it passes on the base commit too): the filter-driver neutralizing read starts the
    // gate's git, and a git that is not root-owned is refused by the ownership check before anything starts - the seam off,
    // no marker of the planted git, and the refusal names "not root (uid 0)". The planted git is a user-owned script in a
    // user-owned directory that is the whole PATH.
    [Theory]
    [MemberData(nameof(FilterDriverFixture.EntryNames), MemberType = typeof(FilterDriverFixture))]
    public async Task AUserOwnedGitWithTheOwnershipSeamOff_IsRefusedByTheUidAndRunsNothingAsync(string entry)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the git owner check is Linux only");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "a root test user owns the plant as uid 0");
        SandboxProgramTrust.OwnershipRead = null;
        (string repository, _) = await CreateAsync("clean-smudge", infoAttributes: false);
        string planted = Path.Combine(_base, "planted-git-ran");
        string bin = Path.Combine(_base, "plant-bin");
        _ = await PlantedGit.PlantAsync(bin, PlantedGit.MarkerScript(planted), Token);
        ProcessStateScope.SetPath(bin);

        AffectedException error = await Assert.ThrowsAsync<AffectedException>(async () => await FilterDriverFixture.ChangedAsync(repository, entry, _base, Token));

        Assert.Contains("not root (uid 0)", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(planted), "the user-owned git ran (" + entry + ")");
    }
}
