using System.Text;
using Sy11a.Gate.Affected;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #911: the repository names a filter driver whose name is the byte 0xFF, which is not UTF-8. A lenient decoder would hand
/// the name back as U+FFFD and the gate would defuse a driver the config never named, so the read decodes strictly and fails
/// closed. The controls show the plain git runs the driver, and that a pair built from the U+FFFD form leaves it running (the
/// old fail-open). Then each entry point of <see cref="GitChanges"/> throws <see cref="AffectedException"/>,
/// <see cref="GitFilterDrivers.NeutralizingArgumentsAsync"/> throws <see cref="IOException"/> that says the config is not
/// valid UTF-8, and the Catalog archive does the same in its own test. Real git, no network; Unix only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitFilterDriverUtf8AttackTests : IDisposable
{
    private readonly GitHomeScope _scope = new("sy11a-filter-utf8-");

    private readonly string _base;

    public GitFilterDriverUtf8AttackTests() => _base = _scope.Base;

    public static TheoryData<string> EntryNames => [.. FilterDriverFixture.Entries];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scope.Dispose();

    private async Task<(string Repository, string Marker)> CreateAsync()
    {
        (string repository, _) = await HostileRepository.CreateCommittedAsync(_base, "utf8", Token);
        (string script, string marker) = await FilterDriverFixture.WriteScriptAsync(_base, Token);
        await File.WriteAllBytesAsync(Path.Combine(repository, ".gitattributes"), [.. "* filter="u8.ToArray(), 0xFF, (byte)'\n'], Token);
        _ = await HostileRepository.SetUpAsync(repository, Token, "add", ".gitattributes");
        _ = await HostileRepository.SetUpAsync(repository, Token, "commit", "--quiet", "-m", "attributes");

        byte[] section = [.. "[filter \""u8.ToArray(), 0xFF, .. Encoding.UTF8.GetBytes("\"]\n\tclean = " + script + "\n\tsmudge = " + script + "\n")];
        await File.AppendAllBytesAsync(Path.Combine(repository, ".git", "config"), section, Token);
        await FilterDriverFixture.DirtyTheTreeAsync(repository, Token);
        return (repository, marker);
    }

    [Fact]
    public async Task Control_APlainDiffRunsTheDriverOfTheNonUtf8NameAsync()
    {
        (string repository, string marker) = await CreateAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["diff", "--name-only", "HEAD"], Token);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task Control_APairBuiltFromTheReplacementCharacterLeavesTheDriverRunningAsync()
    {
        (string repository, string marker) = await CreateAsync();
        const string name = "�";

        FixtureGitRun run = await HostileRepository.RunAsync(
            repository,
            [
                "-c", "filter." + name + ".clean=",
                "-c", "filter." + name + ".smudge=",
                "-c", "filter." + name + ".process=",
                "-c", "filter." + name + ".required=false",
                "diff", "--name-only", "HEAD",
            ],
            Token);

        Assert.True(File.Exists(marker), "the U+FFFD pair defused the driver: " + run.Describe());
    }

    [Theory]
    [MemberData(nameof(EntryNames))]
    public async Task EveryEntryPointFailsTheReadWithoutRunningTheDriverAsync(string entry)
    {
        (string repository, string marker) = await CreateAsync();

        _ = await Assert.ThrowsAsync<AffectedException>(async () => await FilterDriverFixture.ChangedAsync(repository, entry, _base, Token));

        Assert.False(File.Exists(marker), "the gate's git ran the driver of the non-UTF-8 name (" + entry + ")");
    }

    [Fact]
    public async Task NeutralizingArgumentsSayTheConfigIsNotValidUtf8Async()
    {
        (string repository, string marker) = await CreateAsync();

        IOException error = await Assert.ThrowsAsync<IOException>(
            async () => await GitFilterDrivers.NeutralizingArgumentsAsync(repository, gitDirectory: null, Token));

        Assert.Contains("not valid UTF-8", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(marker));
    }

    // The 0xFF name first, then more output than a pipe holds: a read that stops at the bad bytes must not leave git blocked on
    // a full pipe. The 30 s source fails the test on a hang instead of hanging it.
    [Fact]
    public async Task AFailedDecodeWithMoreThanAPipeOfFurtherEntriesStillEndsAsync()
    {
        (string repository, _) = await CreateAsync();
        StringBuilder drivers = new();
        for (int i = 0; i < 3000; i++)
        {
            _ = drivers.Append("[filter \"driver-").Append(i).Append("\"]\n\tclean = true\n");
        }

        await File.AppendAllTextAsync(Path.Combine(repository, ".git", "config"), drivers.ToString(), Token);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        IOException error = await Assert.ThrowsAsync<IOException>(
            async () => await GitFilterDrivers.NeutralizingArgumentsAsync(repository, gitDirectory: null, timeout.Token));

        Assert.Contains("not valid UTF-8", error.Message, StringComparison.Ordinal);
    }
}
