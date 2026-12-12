using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #911: the shapes of the filter driver names <see cref="GitFilterDrivers.NeutralizingArgumentsAsync"/> reads from a
/// repository's config, and the exact list it answers: four settings per name (clean, smudge, process, required=false),
/// names ordinal-sorted and deduplicated, kept verbatim. Real git, no network; Unix only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitFilterDriverNamesTests : IDisposable
{
    private readonly GitHomeScope _scope = new("sy11a-filter-names-");

    private readonly string _base;

    public GitFilterDriverNamesTests() => _base = _scope.Base;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scope.Dispose();

    private static string[] Four(string name)
    {
        return
        [
            "filter." + name + ".clean=",
            "filter." + name + ".smudge=",
            "filter." + name + ".process=",
            "filter." + name + ".required=false",
        ];
    }

    private async Task<IReadOnlyList<string>> ReadAsync(string configText)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fixtures are Unix repositories");
        string repository = Directory.CreateDirectory(Path.Combine(_base, "repo")).FullName;
        _ = await HostileRepository.SetUpAsync(repository, Token, "init", "--quiet", "--initial-branch=main");
        await File.AppendAllTextAsync(FilterDriverFixture.ConfigFile(repository), configText, Token);
        return await GitFilterDrivers.NeutralizingArgumentsAsync(repository, gitDirectory: null, Token);
    }

    [Fact]
    public async Task NoFilterConfigIsTheEmptyListAsync()
        => Assert.Empty(await ReadAsync(string.Empty));

    [Fact]
    public async Task AnUnrelatedSectionIsTheEmptyListAsync()
        => Assert.Empty(await ReadAsync("[user]\n\tname = someone\n"));

    [Fact]
    public async Task TheEmptyNameIsKeptAsync()
        => Assert.Equal(Four(string.Empty), await ReadAsync("[filter \"\"]\n\tclean = x\n"), StringComparer.Ordinal);

    [Theory]
    [InlineData("a b", "a b")]
    [InlineData("q\\\"uote", "q\"uote")]
    [InlineData("back\\\\slash", "back\\slash")]
    [InlineData("dot.s.here", "dot.s.here")]
    [InlineData("MiXed", "MiXed")]
    public async Task ANameIsKeptVerbatimAsync(string inConfig, string expected)
        => Assert.Equal(Four(expected), await ReadAsync("[filter \"" + inConfig + "\"]\n\tclean = x\n"), StringComparer.Ordinal);

    [Fact]
    public async Task ABareFilterSectionNamesNoDriverAsync()
        => Assert.Empty(await ReadAsync("[filter]\n\tclean = x\n"));

    [Fact]
    public async Task TwoKeysOfOneDriverAreOneSetOfFourAsync()
    {
        Assert.Equal(
            Four("lfs"),
            await ReadAsync("[filter \"lfs\"]\n\tclean = x\n\tsmudge = y\n\trequired = true\n"),
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task TheSameNameInTwoSectionsIsOneSetOfFourAsync()
    {
        Assert.Equal(
            Four("lfs"),
            await ReadAsync("[filter \"lfs\"]\n\tclean = x\n[user]\n\tname = n\n[filter \"lfs\"]\n\tsmudge = y\n"),
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task TheNamesAreInOrdinalOrderWhateverTheConfigOrderAsync()
    {
        IReadOnlyList<string> settings = await ReadAsync(
            "[filter \"zeta\"]\n\tclean = x\n[filter \"alpha\"]\n\tclean = x\n[filter \"MiXed\"]\n\tclean = x\n[filter \"a b\"]\n\tclean = x\n");

        Assert.Equal([.. Four("MiXed"), .. Four("a b"), .. Four("alpha"), .. Four("zeta")], settings, StringComparer.Ordinal);
    }

    [Fact]
    public async Task AMalformedRepositoryConfigIsAnIoExceptionAsync()
        => _ = await Assert.ThrowsAsync<IOException>(async () => await ReadAsync("[filter \"x\"\n\tclean = x\n"));

    [Fact]
    public async Task AValueSpanningLinesCreatesNoNameAsync()
    {
        Assert.Equal(
            Four("real"),
            await ReadAsync("[filter \"real\"]\n\tclean = \"a\\nfilter.ghost.clean b\"\n"),
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task AValidNonAsciiUtf8NameRoundTripsAsync()
    {
        IReadOnlyList<string> settings = await ReadAsync("[filter \"\u00e9\"]\n\tclean = x\n");

        Assert.Equal(Four("\u00e9"), settings, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ANonAsciiUtf8NameIsNeutralizedAndNoProgramRunsAsync()
    {
        (string script, string marker) = await FilterDriverFixture.WriteScriptAsync(_base, Token);
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fixtures are Unix repositories");
        (string repository, _) = await HostileRepository.CreateCommittedAsync(_base, "accent", Token);
        await File.WriteAllTextAsync(Path.Combine(repository, ".gitattributes"), "* filter=\u00e9\n", Token);
        _ = await HostileRepository.SetUpAsync(repository, Token, "add", ".gitattributes");
        _ = await HostileRepository.SetUpAsync(repository, Token, "commit", "--quiet", "-m", "attributes");
        await File.AppendAllTextAsync(FilterDriverFixture.ConfigFile(repository), "[filter \"\u00e9\"]\n\tclean = " + script + "\n\tsmudge = " + script + "\n", Token);
        await FilterDriverFixture.DirtyTheTreeAsync(repository, Token);
        FixtureGitRun control = await HostileRepository.RunAsync(repository, ["diff", "--name-only", "HEAD"], Token);
        Assert.True(File.Exists(marker), "the fixture is not hostile: " + control.Describe());
        File.Delete(marker);

        IReadOnlyCollection<string> changed = await FilterDriverFixture.ChangedAsync(repository, "get", _base, Token);

        Assert.Contains("b.txt", changed, StringComparer.Ordinal);
        Assert.False(File.Exists(marker), "the gate's git ran the driver of the \u00e9 name");
    }
}
