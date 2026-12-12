using System.Globalization;
using System.Text.Json;
using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.Tests;

/// <summary>
/// <c>scan</c> end to end for slice 1.5 (0011 R-063, R-022, R-003): real git repositories under a root, read at their default
/// branch's remote ref without a checkout, the host compared once, one JSON document. The document is the amended contract
/// (R-063 as amended, PR #1020): every finding carries a stable key — <c>host#&lt;channel&gt;#&lt;kind&gt;#&lt;version&gt;</c> for
/// the platform, <c>&lt;remote&gt;#SYV0022#&lt;project&gt;#&lt;channel&gt;</c> for a repository's target frameworks — the refs the
/// scan read are their own members beside it, and the lines naming what the walk and the reads did not check are in it too.
/// The remote a repository is named by is its identity normalised (<c>RemoteIdentity</c>): no credential in it, and one spelling
/// for one remote — <c>example.invalid/app</c> for <c>https://example.invalid/app.git</c> and for
/// <c>git@example.invalid:app.git</c> alike. The mirror is the fixture mirror seeded at the run's clock (the R-022 shapes live in
/// <see cref="MirrorHostInProcessTests"/>), the platform is a listing of the test's, the fixture repositories are built with the
/// suite's git seams. No network leaves the machine: an <c>ssh</c> origin is refused by the https-only transport before anything
/// is dialed, and the one read that does go out asks the loopback server of <see cref="GitHttpServer"/> — the transport the gate
/// allows, on the machine's own address.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class ScanInProcessTests
{
    // Sixteen days before the end of support of 9.0 (2026-11-10): a net9.0 project advises, a net10.0 project is silent.
    private static readonly DateTimeOffset _clock = new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);

    // The two host advisories every scan carries (R-063 as amended, PR #1020): the root the run checked and the installations it
    // did not, and the signal of a runtime-only install. Each is a finding of its own, under its own key.
    private const string RootAdvisoryKey = "host#advisory#root";

    private const string RootAdvisoryRule = "host-root";

    private const string RuntimeOnlyAdvisoryKey = "host#advisory#runtime-only";

    private const string RuntimeOnlyAdvisoryRule = "host-sdk";

    // The identity of the remote the fixtures point at: the host and the path alone, the scheme and the `.git` suffix gone.
    private const string Remote = "example.invalid/app";

    // The not-checked line of a remote that did not answer the scan's one question: the object id it would have named for HEAD
    // is unknown, and the document says so. The words git said about the remote are the machine's wording, so they are trimmed
    // away before the lines are compared.
    private const string RemoteSilent = "the remote's own object id is unknown: origin did not answer ls-remote --symref origin HEAD";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Tf(string frameworks)
        => "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>" + frameworks + "</TargetFramework>\n  </PropertyGroup>\n</Project>\n";

    /// <summary>
    /// A project that declares no framework of its own: it takes the one its props chain carries.
    /// </summary>
    private static string Bare()
        => "<Project>\n  <PropertyGroup />\n</Project>\n";

    /// <summary>
    /// The run over a root, the fixture mirror fresh at the clock and the platform at the fixture mirror's latest patch of 10.0.
    /// </summary>
    private static DepsInvocation ScanRun(TempRepository directory, string root, params string[] extra)
        => ScanRunOn(directory, root, PlatformFixtures.AtLatest(), extra);

    private static DepsInvocation ScanRunOn(TempRepository directory, string root, PlatformListing platform, params string[] extra)
    {
        string mirror = Path.Combine(directory.SideDirectory, "mirror");
        MirrorFixtures.Seed(mirror, _clock);
        return new DepsInvocation(
            directory.WorkDirectory,
            new FixedTimeProvider(_clock),
            MirrorFixtures.ReadOnly(mirror),
            PlatformFixtures.Seam(platform),
            ["scan", "--root", root, .. extra]);
    }

    /// <summary>
    /// The scan over a root with the fixture mirror fetched at the given time: the document's sources carry that age.
    /// </summary>
    private static DepsInvocation ScanRunFetchedAt(TempRepository directory, string root, DateTimeOffset fetchedAt, params string[] extra)
    {
        string mirror = Path.Combine(directory.SideDirectory, "mirror");
        MirrorFixtures.Seed(mirror, fetchedAt);
        return new DepsInvocation(
            directory.WorkDirectory,
            new FixedTimeProvider(_clock),
            MirrorFixtures.ReadOnly(mirror),
            PlatformFixtures.Seam(PlatformFixtures.AtLatest()),
            ["scan", "--root", root, .. extra]);
    }

    private static JsonElement FindingsOf(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("findings").Clone();
    }

    /// <summary>
    /// The refs the scan read, each with its four members: the remote, the local tracking ref that was read, the object id that
    /// ref resolved to and the object id the remote's own answer named.
    /// </summary>
    private static JsonElement[] RefsOf(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement refs = document.RootElement.GetProperty("refs").Clone();
        return [.. refs.EnumerateArray()];
    }

    /// <summary>
    /// The lines naming what the walk and the reads did not check, in the order the run found them, with the remote's own words
    /// about a remote that did not answer trimmed away: what git says of a host that cannot be reached is the machine's wording,
    /// not the contract's.
    /// </summary>
    private static string[] NotCheckedOf(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement notChecked = document.RootElement.GetProperty("notChecked").Clone();
        return [.. notChecked.EnumerateArray().Select(line => TrimRemoteWords(line.GetString()!))];
    }

    /// <summary>
    /// One line of the document without the words git said about the remote it could not reach.
    /// </summary>
    private static string TrimRemoteWords(string line)
    {
        int marker = line.IndexOf(RemoteSilent, StringComparison.Ordinal);
        return marker < 0 ? line : line[..(marker + RemoteSilent.Length)];
    }

    private static string[] KeysOf(JsonElement findings)
        => [.. findings.EnumerateArray().Select(finding => finding.GetProperty("key").GetString()!)];

    private static string[] ErrorLines(DepsRun run)
        => run.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// The root advisory's message: the dotnet the run checked and the installations it did not.
    /// </summary>
    private static string RootAdvisoryMessage
        => $"checked the dotnet at {PlatformFixtures.Root}; other installations (~/.dotnet, DOTNET_ROOT elsewhere, other PATH entries) are not checked in M1";

    /// <summary>
    /// The runtime-only advisory's message: an install with no SDK, whose runtimes are checked all the same.
    /// </summary>
    private static string RuntimeOnlyAdvisoryMessage
        => $"no SDK installed at {PlatformFixtures.Root}: a runtime-only install; its runtimes are checked";

    /// <summary>
    /// One finding of the document, the one the key names.
    /// </summary>
    private static JsonElement FindingOf(JsonElement findings, string key)
        => Assert.Single(findings.EnumerateArray(), finding => string.Equals(finding.GetProperty("key").GetString(), key, StringComparison.Ordinal));

    // ---- the fixture repositories

    private static async Task<string> GitAsync(string directory, params string[] arguments)
        => (await GitCli.RunAsync(directory, Token, arguments)).Trim();

    /// <summary>
    /// A repository under <paramref name="parent"/> whose HEAD holds the files, on <c>main</c>.
    /// </summary>
    private static async Task<string> RepositoryAsync(string parent, string name, params (string Path, string Text)[] files)
    {
        string directory = Path.Combine(parent, name);
        _ = Directory.CreateDirectory(directory);
        _ = await GitAsync(directory, "init", "--quiet", "--initial-branch=main");
        foreach ((string path, string text) in files)
        {
            string full = Path.Combine(directory, path.Replace('/', Path.DirectorySeparatorChar));
            _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, text, Token);
        }

        _ = await GitAsync(directory, "add", "-A");
        _ = await GitAsync(directory, "commit", "--quiet", "-m", "initial");
        return directory;
    }

    /// <summary>
    /// Points the repository's <c>origin</c> at the url and plants the local <c>refs/remotes/origin/HEAD</c> symref at HEAD's
    /// commit, so the default branch's remote ref resolves locally. The remote is asked for its own answer in any case: the
    /// symref names the ref that is read, and the remote's answer is the object id beside it.
    /// </summary>
    private static async Task TrackAsync(string repository, string url)
    {
        _ = await GitAsync(repository, "remote", "add", "origin", url);
        await PlantOriginHeadAsync(repository);
    }

    /// <summary>
    /// The same planting without any origin remote: the repository is its own group, keyed by its absolute git dir.
    /// </summary>
    private static async Task PlantOriginHeadAsync(string repository)
    {
        _ = await GitAsync(repository, "update-ref", "refs/remotes/origin/main", "HEAD");
        _ = await GitAsync(repository, "symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
    }

    // ---- the document

    [Fact]
    public async Task A_clean_repository_answers_a_document_with_the_schema_the_sources_and_the_host_advisoryAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string repository = await RepositoryAsync(root, "app", ("src/app/app.csproj", Tf("net10.0")));
        await TrackAsync(repository, "https://example.invalid/app.git");

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        using JsonDocument document = JsonDocument.Parse(run.Output);
        JsonElement head = document.RootElement;
        Assert.Equal(1, head.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(_clock, DateTimeOffset.Parse(head.GetProperty("runTime").GetString()!, CultureInfo.InvariantCulture));
        Assert.Equal(PlatformFixtures.Root, head.GetProperty("hostRoot").GetString());
        JsonElement sources = head.GetProperty("sources");
        Assert.Equal(
            ["dotnet-releases-index", "dotnet-releases-10.0", "dotnet-releases-9.0", "cisa-kev"],
            sources.EnumerateArray().Select(source => source.GetProperty("name").GetString()),
            StringComparer.Ordinal);
        Assert.All(sources.EnumerateArray(), source =>
        {
            Assert.Equal(_clock, DateTimeOffset.Parse(source.GetProperty("fetchedAt").GetString()!, CultureInfo.InvariantCulture));
            Assert.Equal(0, source.GetProperty("ageHours").GetInt64());
        });

        // The host advisory is a finding of its own: the run checked one dotnet and says so.
        JsonElement findings = FindingsOf(run.Output);
        JsonElement advisory = Assert.Single(findings.EnumerateArray());
        Assert.Equal(RootAdvisoryKey, advisory.GetProperty("key").GetString());
        Assert.Equal(RootAdvisoryRule, advisory.GetProperty("rule").GetString());
        Assert.Equal("advisory", advisory.GetProperty("severity").GetString());
        Assert.Equal(RootAdvisoryMessage, advisory.GetProperty("message").GetString());
        Assert.Equal(["sy11a-deps: " + RootAdvisoryKey + ": " + RootAdvisoryMessage], ErrorLines(run));

        // The remote did not answer, so the id it would have named for HEAD is unknown, and the document says so.
        Assert.Equal([Remote + ": " + RemoteSilent], NotCheckedOf(run.Output));

        // The ref the scan read is in the document, with its four members; the remote answered nothing, so its id is null.
        JsonElement reference = Assert.Single(RefsOf(run.Output));
        Assert.Equal(Remote, reference.GetProperty("remote").GetString());
        Assert.Equal("refs/remotes/origin/main", reference.GetProperty("ref").GetString());
        Assert.Equal(await GitAsync(repository, "rev-parse", "HEAD"), reference.GetProperty("localObjectId").GetString());
        Assert.Equal(JsonValueKind.Null, reference.GetProperty("remoteObjectId").ValueKind);
    }

    [Fact]
    public async Task The_sources_of_the_document_carry_their_age_in_whole_hoursAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");

        DepsRun run = await InProcessDeps.RunAsync(ScanRunFetchedAt(directory, root, _clock.AddHours(-3)), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        using JsonDocument document = JsonDocument.Parse(run.Output);
        JsonElement sources = document.RootElement.GetProperty("sources");
        Assert.Equal(4, sources.GetArrayLength());
        Assert.All(sources.EnumerateArray(), source =>
        {
            Assert.Equal(_clock.AddHours(-3), DateTimeOffset.Parse(source.GetProperty("fetchedAt").GetString()!, CultureInfo.InvariantCulture));
            Assert.Equal(3, source.GetProperty("ageHours").GetInt64());
        });
    }

    [Fact]
    public async Task A_project_near_its_end_of_support_is_an_advisory_with_its_own_key_and_the_structured_fieldsAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string repository = await RepositoryAsync(root, "app", ("src/a/a.csproj", Tf("net9.0")));
        await TrackAsync(repository, "https://example.invalid/app.git");

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        JsonElement findings = FindingsOf(run.Output);
        // The key names the project the finding is about and the channel it was judged for.
        JsonElement finding = FindingOf(findings, Remote + "#SYV0022#src/a/a.csproj#9.0");
        Assert.Equal("SYV0022", finding.GetProperty("rule").GetString());
        Assert.Equal("advisory", finding.GetProperty("severity").GetString());
        Assert.Equal("src/a/a.csproj targets net9.0: channel 9.0 reaches end of support on 2026-11-10, 16 days left", finding.GetProperty("message").GetString());
        Assert.Equal("2026-11-10", finding.GetProperty("clockStart").GetString());
        Assert.Equal("2026-11-10", finding.GetProperty("deadline").GetString());
        Assert.Equal(16, finding.GetProperty("daysLeft").GetInt32());
        Assert.Equal(
            [
                "sy11a-deps: " + Remote + "#SYV0022#src/a/a.csproj#9.0: src/a/a.csproj targets net9.0: channel 9.0 reaches end of support on 2026-11-10, 16 days left",
                "sy11a-deps: " + RootAdvisoryKey + ": " + RootAdvisoryMessage,
            ],
            ErrorLines(run));
    }

    [Fact]
    public async Task A_channel_the_frozen_index_does_not_list_is_no_repository_finding_and_a_not_checked_lineAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string repository = await RepositoryAsync(root, "app", ("src/a/a.csproj", Tf("net8.0")));
        await TrackAsync(repository, "https://example.invalid/app.git");

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        // The host advisory is the only finding: the 8.0 channel is not dated, so no repository finding is made.
        Assert.Equal([RootAdvisoryKey], KeysOf(FindingsOf(run.Output)));
        // The line names the repository the not-checked thing belongs to, and then the reason.
        Assert.Equal(
            [
                Remote + ": " + RemoteSilent,
                Remote + ": src/a/a.csproj: net8.0: channel 8.0 is not in the mirror's release index (the mirror may be older than the framework)",
            ],
            NotCheckedOf(run.Output));
    }

    [Fact]
    public async Task The_findings_are_sorted_by_key_and_each_is_one_stderr_lineAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string repository = await RepositoryAsync(root, "app", ("a.csproj", Tf("net9.0")), ("b.csproj", Tf("net9.0")));
        await TrackAsync(repository, "https://example.invalid/app.git");

        DepsRun run = await InProcessDeps.RunAsync(ScanRunOn(directory, root, PlatformFixtures.Of(["10.0.6"], ["10.0.403"])), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        string[] keys = KeysOf(FindingsOf(run.Output));
        string[] sorted = [.. keys.Order(StringComparer.Ordinal)];
        Assert.Equal(sorted, keys);
        Assert.Equal(
            [
                Remote + "#SYV0022#a.csproj#9.0",
                Remote + "#SYV0022#b.csproj#9.0",
                "host#10.0#Microsoft.NETCore.App#10.0.6",
                RootAdvisoryKey,
            ],
            keys);
        Assert.Equal(keys.Length, ErrorLines(run).Length);
    }

    // ---- discovery

    [Fact]
    public async Task A_repository_nested_inside_a_found_repository_is_not_scanned_and_is_notedAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string outer = await RepositoryAsync(root, "app", ("src/app/app.csproj", Tf("net10.0")));
        await TrackAsync(outer, "https://example.invalid/app.git");
        // The inner repository would refuse the scan if it were walked into: it carries no origin and no symref.
        string inner = await RepositoryAsync(outer, "inner", ("inner.csproj", Tf("net9.0")));

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        // The host advisory is the only finding: the nested repository is not a group of its own.
        Assert.Equal([RootAdvisoryKey], KeysOf(FindingsOf(run.Output)));
        // The walk does not descend into a repository it found, and the document says so, naming the path first.
        Assert.Equal(
            [
                inner + ": a repository inside another repository's tree; the walk did not descend into it",
                Remote + ": " + RemoteSilent,
            ],
            NotCheckedOf(run.Output));
        // The nested repository is not a group of its own: no finding of the document is about it.
        Assert.DoesNotContain(
            FindingsOf(run.Output).EnumerateArray(),
            finding => finding.GetProperty("key").GetString()!.Contains(inner, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_repository_deeper_than_one_level_inside_another_is_not_notedAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string outer = await RepositoryAsync(root, "app", ("src/app/app.csproj", Tf("net10.0")));
        await TrackAsync(outer, "https://example.invalid/app.git");
        // The repository sits two levels below the found one: the look for nested repositories is one level deep, so this one
        // is neither scanned nor named (the accepted behaviour: a submodule or a vendored clone sits beside the tree's own
        // directories).
        string inner = await RepositoryAsync(Path.Combine(outer, "tools"), "inner", ("inner.csproj", Tf("net9.0")));

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal([RootAdvisoryKey], KeysOf(FindingsOf(run.Output)));
        Assert.Equal([Remote + ": " + RemoteSilent], NotCheckedOf(run.Output));
        Assert.DoesNotContain(inner, run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_directory_the_walk_may_not_read_is_noted_and_the_scan_goes_onAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "file modes do not deny the owner here (Windows or a privileged user)");
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string repository = await RepositoryAsync(root, "app", ("src/app/app.csproj", Tf("net10.0")));
        await TrackAsync(repository, "https://example.invalid/app.git");
        string locked = Path.Combine(root, "locked");
        _ = Directory.CreateDirectory(locked);
        SetMode(locked, UnixFileMode.None);
        try
        {
            DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

            Assert.True(run.ExitCode is 0, run.Describe());
            // The directory the machine forbids the walk to read is named, and the run goes on over the rest of the tree.
            Assert.Equal(
                [
                    locked + ": permission denied; the walk did not descend into it",
                    Remote + ": " + RemoteSilent,
                ],
                NotCheckedOf(run.Output));
            // The repository beside it was read: it is a ref of the document.
            JsonElement reference = Assert.Single(RefsOf(run.Output));
            Assert.Equal(Remote, reference.GetProperty("remote").GetString());
        }
        finally
        {
            SetMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>
    /// The mode of a path: a Unix concept, and a no-op on Windows.
    /// </summary>
    private static void SetMode(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.SetUnixFileMode(path, mode);
    }

    [Fact]
    public async Task A_repository_below_a_directory_the_walk_may_not_enter_is_noted_and_is_not_scannedAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "file modes do not deny the owner here (Windows or a privileged user)");
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        // The parent may be read but not entered: the walk cannot tell whether the path below it is a link, and it cannot read
        // the repository either — the path is not walked, and the document says so.
        string sealedParent = Path.Combine(root, "sealed");
        _ = Directory.CreateDirectory(sealedParent);
        string repository = await RepositoryAsync(sealedParent, "app", ("src/app/app.csproj", Tf("net9.0")));
        SetMode(sealedParent, UnixFileMode.UserRead);
        try
        {
            DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

            Assert.True(run.ExitCode is 0, run.Describe());
            // The path is not walked, and the document says so: the walk could not read it.
            Assert.Equal(
                [repository + ": permission denied; the walk did not descend into it"],
                NotCheckedOf(run.Output));
            // The repository was not read: no ref of it is in the document, and no finding is about it.
            Assert.Empty(RefsOf(run.Output));
            Assert.Equal([RootAdvisoryKey], KeysOf(FindingsOf(run.Output)));
        }
        finally
        {
            SetMode(sealedParent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task A_symbolically_linked_repository_is_not_followed_and_is_notedAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "symbolic links are planted with the Unix file API");
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        // The linked repository would refuse the scan if the link were followed: no origin, no symref.
        string real = await RepositoryAsync(directory.SideDirectory, "real", ("a.csproj", Tf("net10.0")));
        string link = Path.Combine(root, "link");
        _ = Directory.CreateSymbolicLink(link, real);

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal([RootAdvisoryKey], KeysOf(FindingsOf(run.Output)));
        Assert.Equal(
            [link + ": a symbolic link; the walk did not follow it"],
            NotCheckedOf(run.Output));
    }

    [Fact]
    public async Task A_bare_repository_is_found_and_scanned_at_its_remote_refAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string source = await RepositoryAsync(directory.SideDirectory, "source", ("src/a/a.csproj", Tf("net9.0")));
        string bare = Path.Combine(root, "app.git");
        _ = await GitAsync(root, "clone", "--quiet", "--bare", source, "app.git");
        await PlantOriginHeadAsync(bare);

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        // The bare clone's origin is the source's path, the group key of the one group the walk found: a path that names no
        // remote is its own identity.
        Assert.Equal([source + "#SYV0022#src/a/a.csproj#9.0", RootAdvisoryKey], KeysOf(FindingsOf(run.Output)));
        Assert.Equal([source + ": " + RemoteSilent], NotCheckedOf(run.Output));
    }

    [Fact]
    public async Task A_root_with_exactly_the_cap_of_repositories_walks_them_allAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = CapFixture(directory, RootRepositories.MaxRepositories);

        RootRepositoriesResult found = await RootRepositories.DiscoverAsync([root], Token);

        Assert.False(found.HasProblem);
        Assert.Equal(RootRepositories.MaxRepositories, found.Groups.Count);
        Assert.Equal(found.Groups.Count, found.Groups.Select(group => group.Key).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task The_repository_past_the_cap_refuses_with_the_count_and_the_capAsync()
    {
        Assert.Equal(256, RootRepositories.MaxRepositories);
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = CapFixture(directory, RootRepositories.MaxRepositories + 1);

        RootRepositoriesResult found = await RootRepositories.DiscoverAsync([root], Token);

        Assert.True(found.HasProblem);
        Assert.Equal("--root holds more than 256 repositories (at least 257); refusing to scan a tree that large", found.Problem);
        Assert.Empty(found.Groups);
    }

    [Fact]
    public async Task Scan_of_a_root_past_the_cap_exits_2_with_SYV_USAGE_and_writes_no_documentAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = CapFixture(directory, RootRepositories.MaxRepositories + 1);
        string output = Path.Combine(directory.SideDirectory, "scan.json");

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root, "--output", output), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SYV-USAGE: --root holds more than 256 repositories (at least 257); refusing to scan a tree that large"],
            ErrorLines(run));
        Assert.Empty(run.Output);
        Assert.False(File.Exists(output));
    }

    /// <summary>
    /// The smallest honest fixture of many repositories: directories that look like one (a <c>.git</c> entry each) — the walk
    /// judges the shape, and its git reads fail fast on an empty <c>.git</c>, which is the walk's own fallback path.
    /// </summary>
    private static string CapFixture(TempRepository directory, int repositories)
    {
        string root = directory.CreateSideDirectory("root");
        for (int i = 0; i < repositories; i++)
        {
            _ = Directory.CreateDirectory(Path.Combine(root, "r" + i.ToString("D3", CultureInfo.InvariantCulture), ".git"));
        }

        return root;
    }

    // ---- grouping

    [Fact]
    public async Task Two_checkouts_of_one_remote_are_one_group_scanned_through_the_firstAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string source = await RepositoryAsync(directory.SideDirectory, "source", ("src/a/a.csproj", Tf("net9.0")));
        _ = await GitAsync(root, "clone", "--quiet", source, "a-clone");
        _ = await GitAsync(root, "clone", "--quiet", source, "z-clone");
        string first = Path.Combine(root, "a-clone");
        string second = Path.Combine(root, "z-clone");
        await PlantOriginHeadAsync(first);
        // The second checkout's remote-tracking ref moves to a commit whose project is supported: if the scan read it, the
        // advisory would be gone — the group is read through the first checkout the walk met, and only through it.
        string project = Path.Combine(second, "src/a/a.csproj");
        await File.WriteAllTextAsync(project, Tf("net10.0"), Token);
        _ = await GitAsync(second, "add", "-A");
        _ = await GitAsync(second, "commit", "--quiet", "-m", "move to 10.0");
        _ = await GitAsync(second, "update-ref", "refs/remotes/origin/main", "HEAD");

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal([source + "#SYV0022#src/a/a.csproj#9.0", RootAdvisoryKey], KeysOf(FindingsOf(run.Output)));
        // The second checkout is not read, and the document names it, with the remote and the checkout it was read through.
        Assert.Equal(
            [
                second + ": another checkout of " + source + "; the remote was scanned through " + first,
                source + ": " + RemoteSilent,
            ],
            NotCheckedOf(run.Output));
    }

    [Fact]
    public async Task The_spellings_of_one_remote_are_one_group_scanned_through_the_firstAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        // Three checkouts of one remote, spelled three ways: the https url with the `.git` suffix, the same url without it and
        // the scp-like spelling of the same host and path. One remote is one remote: one group, one key, one read.
        string https = await RepositoryAsync(root, "a-https", ("src/a/a.csproj", Tf("net9.0")));
        await TrackAsync(https, "https://example.invalid/app.git");
        string ssh = await RepositoryAsync(root, "b-ssh", ("src/b/b.csproj", Tf("net9.0")));
        await TrackAsync(ssh, "git@example.invalid:app.git");
        string plain = await RepositoryAsync(root, "c-plain", ("src/c/c.csproj", Tf("net9.0")));
        await TrackAsync(plain, "https://example.invalid/app");

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        // One group: one key, and the project of the checkout the group was read through.
        Assert.Equal([Remote + "#SYV0022#src/a/a.csproj#9.0", RootAdvisoryKey], KeysOf(FindingsOf(run.Output)));
        JsonElement reference = Assert.Single(RefsOf(run.Output));
        Assert.Equal(Remote, reference.GetProperty("remote").GetString());
        // The two other checkouts are named, with the remote they share and the checkout it was read through.
        Assert.Equal(
            [
                ssh + ": another checkout of " + Remote + "; the remote was scanned through " + https,
                plain + ": another checkout of " + Remote + "; the remote was scanned through " + https,
                Remote + ": " + RemoteSilent,
            ],
            NotCheckedOf(run.Output));
    }

    [Fact]
    public async Task The_userless_scp_spelling_joins_the_group_of_the_user_spelling_and_the_url_and_is_scanned_onceAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        // #1026: `host:owner/repo`, `git@host:owner/repo` and `https://host/owner/repo` are one remote, so one group and one
        // ls-remote answer: the other two checkouts are named, and the one silent remote appears once.
        string bare = await RepositoryAsync(root, "a-bare", ("src/a/a.csproj", Tf("net9.0")));
        await TrackAsync(bare, "example.invalid:owner/app");
        string ssh = await RepositoryAsync(root, "b-ssh", ("src/b/b.csproj", Tf("net9.0")));
        await TrackAsync(ssh, "git@example.invalid:owner/app");
        string https = await RepositoryAsync(root, "c-https", ("src/c/c.csproj", Tf("net9.0")));
        await TrackAsync(https, "https://example.invalid/owner/app");

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        const string Identity = "example.invalid/owner/app";
        Assert.Equal([Identity + "#SYV0022#src/a/a.csproj#9.0", RootAdvisoryKey], KeysOf(FindingsOf(run.Output)));
        Assert.Equal(Identity, Assert.Single(RefsOf(run.Output)).GetProperty("remote").GetString());
        Assert.Equal(
            [
                ssh + ": another checkout of " + Identity + "; the remote was scanned through " + bare,
                https + ": another checkout of " + Identity + "; the remote was scanned through " + bare,
                Identity + ": " + RemoteSilent,
            ],
            NotCheckedOf(run.Output));
    }

    [Fact]
    public async Task A_remote_with_a_port_before_its_path_is_not_read_as_a_userless_scp_spellingAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        // #1026's guard: `host:1234/app` is the shape of the gate's own host-and-port identity, not the owner `1234` of a path,
        // so it stays a group of its own and is not merged with the scp reading `host/1234/app`.
        string port = await RepositoryAsync(root, "a-port", ("src/a/a.csproj", Tf("net9.0")));
        await TrackAsync(port, "example.invalid:1234/app");
        string scp = await RepositoryAsync(root, "b-scp", ("src/b/b.csproj", Tf("net9.0")));
        await TrackAsync(scp, "git@example.invalid:1234/app");

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(
            ["example.invalid/1234/app#SYV0022#src/b/b.csproj#9.0", "example.invalid:1234/app#SYV0022#src/a/a.csproj#9.0", RootAdvisoryKey],
            KeysOf(FindingsOf(run.Output)));
        Assert.Equal(2, RefsOf(run.Output).Length);
    }

    [Fact]
    public async Task Many_remotes_resolved_in_parallel_come_out_in_the_order_the_walk_found_themAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        // #1026: the ls-remote answers are asked in parallel (bound 8) but consumed in the groups' own order. Eleven groups,
        // more than the bound, each silent, each with an advisory: the not-checked lines, the findings, the refs and the
        // stderr lines must come out in the walk's order, not in the order the answers happened to finish.
        string[] names = [.. Enumerable.Range(0, 11).Select(i => "r" + i.ToString("D2", CultureInfo.InvariantCulture))];
        foreach (string name in names)
        {
            string repository = await RepositoryAsync(root, name, ($"src/{name}/{name}.csproj", Tf("net9.0")));
            await TrackAsync(repository, $"ssh://git@example.invalid/{name}.git");
        }

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        string[] identities = [.. names.Select(name => $"example.invalid/{name}")];
        Assert.Equal(
            [.. identities.Select(identity => identity + ": " + RemoteSilent)],
            NotCheckedOf(run.Output));
        Assert.Equal(identities, RefsOf(run.Output).Select(reference => reference.GetProperty("remote").GetString()), StringComparer.Ordinal);
        string[] expectedKeys = [.. names.Select(name => $"example.invalid/{name}#SYV0022#src/{name}/{name}.csproj#9.0"), RootAdvisoryKey];
        string[] keys = KeysOf(FindingsOf(run.Output));
        Assert.Equal(expectedKeys, keys);
        string[] lines = ErrorLines(run);
        Assert.Equal(keys.Length, lines.Length);
        for (int index = 0; index < keys.Length; index++)
        {
            Assert.StartsWith("sy11a-deps: " + keys[index] + ": ", lines[index], StringComparison.Ordinal);
        }

        // Byte-identical by construction: a second run over the same root answers the same document and the same stderr.
        DepsRun again = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);
        Assert.Equal(run.Output, again.Output);
        Assert.Equal(run.Error, again.Error);
    }

    [Fact]
    public async Task The_ls_remote_calls_are_in_flight_together_and_the_bound_is_eightAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");

        // The proof of concurrency is a barrier, not a clock: a loopback listener holds every connection git opens (a
        // TLS client waiting for a server hello that never comes) until EIGHT are open at once, and only then lets them all
        // go. Serial calls could never have two connections open, so the barrier would time out (10s per call) and the
        // peak would be 1; unbounded calls would let a ninth open before the release. The peak is exactly the bound.
        // Eleven groups, more than the bound; distinct paths, so they are eleven groups and not one.
        using HoldingListener listener = new(release: 8, Token);
        for (int i = 0; i < 11; i++)
        {
            string name = "r" + i.ToString("D2", CultureInfo.InvariantCulture);
            string repository = await RepositoryAsync(root, name, ($"src/{name}/{name}.csproj", Tf("net9.0")));
            await TrackAsync(repository, string.Create(CultureInfo.InvariantCulture, $"https://127.0.0.1:{listener.Port}/{name}.git"));
        }

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(8, listener.Peak);
        Assert.Equal(11, RefsOf(run.Output).Length);
    }

    /// <summary>
    /// A loopback listener that holds every accepted connection open until <c>release</c> of them are open at once, then
    /// closes them all (and every later one at once); the peak is the most connections it saw open together.
    /// </summary>
    private sealed class HoldingListener : IDisposable
    {
        private readonly System.Net.Sockets.TcpListener _listener = new(System.Net.IPAddress.Loopback, 0);

        private readonly Lock _gate = new();

        private readonly CancellationTokenSource _stopping;

        private readonly CancellationToken _stop;

        private readonly int _release;

        private int _open;

        private volatile bool _released;

        public HoldingListener(int release, CancellationToken token)
        {
            _release = release;
            _stopping = CancellationTokenSource.CreateLinkedTokenSource(token);
            _stop = _stopping.Token;
            _listener.Start();
            Port = ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;
            _ = AcceptAsync();
        }

        public int Port { get; }

        public int Peak { get; private set; }

        public void Dispose()
        {
            // The accept loop ends on the cancel and the stop; the holds end on the cancel. Nothing is awaited: the loop
            // swallows exactly the ends this causes.
            _stopping.Cancel();
            _listener.Stop();
            _listener.Dispose();
            _stopping.Dispose();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    System.Net.Sockets.TcpClient client = await _listener.AcceptTcpClientAsync(_stop);
                    lock (_gate)
                    {
                        _open++;
                        Peak = Math.Max(Peak, _open);
                        if (_open >= _release)
                        {
                            _released = true;
                        }
                    }

                    _ = HoldAsync(client);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (System.Net.Sockets.SocketException)
            {
            }
        }

        private async Task HoldAsync(System.Net.Sockets.TcpClient client)
        {
            using (client)
            {
                try
                {
                    // Held until the barrier is met, at most ten seconds: a serial caller never meets it.
                    for (int waited = 0; !_released && waited < 200; waited++)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(50), TimeProvider.System, _stop);
                    }

                    // Then held a second more: an unbounded ninth connection racing the release still lands in the count.
                    if (_released)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(1), TimeProvider.System, _stop);
                    }
                }
                catch (OperationCanceledException)
                {
                }
            }

            lock (_gate)
            {
                _open--;
            }
        }
    }

    [Fact]
    public async Task A_remote_that_carries_a_credential_names_no_credential_anywhereAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string repository = await RepositoryAsync(root, "app", ("src/app/app.csproj", Tf("net9.0")));
        await TrackAsync(repository, "https://user:s3cr3t-token@example.invalid/app.git");

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        // The document's whole text carries no credential: neither the user info nor the token.
        Assert.DoesNotContain("user:", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3t-token", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("@example.invalid", run.Output, StringComparison.Ordinal);
        // And the run's own stderr carries none either: git's words about the remote are scrubbed of it.
        Assert.DoesNotContain("user:", run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3t-token", run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("@example.invalid", run.Error, StringComparison.Ordinal);
        // The remote is named by its identity: the host and the path alone, the user info gone.
        Assert.Equal([Remote + "#SYV0022#src/app/app.csproj#9.0", RootAdvisoryKey], KeysOf(FindingsOf(run.Output)));
        JsonElement reference = Assert.Single(RefsOf(run.Output));
        Assert.Equal(Remote, reference.GetProperty("remote").GetString());
    }

    [Fact]
    public async Task Two_repositories_without_an_origin_are_two_groups_keyed_by_their_git_dirsAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string first = await RepositoryAsync(root, "first", ("src/a/a.csproj", Tf("net9.0")));
        string second = await RepositoryAsync(root, "second", ("src/b/b.csproj", Tf("net9.0")));
        await PlantOriginHeadAsync(first);
        await PlantOriginHeadAsync(second);

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(
            [
                Path.Combine(first, ".git") + "#SYV0022#src/a/a.csproj#9.0",
                Path.Combine(second, ".git") + "#SYV0022#src/b/b.csproj#9.0",
                RootAdvisoryKey,
            ],
            KeysOf(FindingsOf(run.Output)));
        Assert.Equal(
            [
                Path.Combine(first, ".git") + ": " + RemoteSilent,
                Path.Combine(second, ".git") + ": " + RemoteSilent,
            ],
            NotCheckedOf(run.Output));
    }

    // ---- the ref

    [Fact]
    public async Task The_local_symref_names_the_ref_that_is_read_and_the_remote_that_cannot_answer_is_notedAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        // An ssh origin: the one network read of the scan (ls-remote) is https-only and refuses it — the remote answers
        // nothing, and the document says so.
        string repository = await RepositoryAsync(root, "app", ("src/app/app.csproj", Tf("net10.0")));
        await TrackAsync(repository, "ssh://git@example.invalid/app.git");

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal([RootAdvisoryKey], KeysOf(FindingsOf(run.Output)));
        // The ref the local symref named was read; the remote named no object id for HEAD, so its own id is null.
        JsonElement reference = Assert.Single(RefsOf(run.Output));
        Assert.Equal(Remote, reference.GetProperty("remote").GetString());
        Assert.Equal("refs/remotes/origin/main", reference.GetProperty("ref").GetString());
        Assert.Equal(await GitAsync(repository, "rev-parse", "HEAD"), reference.GetProperty("localObjectId").GetString());
        Assert.Equal(JsonValueKind.Null, reference.GetProperty("remoteObjectId").ValueKind);
        // The remote that answered nothing is named in the not-checked lines.
        Assert.Equal([Remote + ": " + RemoteSilent], NotCheckedOf(run.Output));
    }

    [Fact]
    public async Task A_repository_without_the_symref_resolves_its_ref_from_the_remote_over_httpsAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string source = await RepositoryAsync(directory.SideDirectory, "source", ("src/a/a.csproj", Tf("net9.0")));

        // The remote the checkout asks: the bare repository the server holds, served over https on the loopback address —
        // the one transport the gate allows (R-005).
        string serverRoot = directory.CreateSideDirectory("server");
        string execPath = (await GitAsync(directory.SideDirectory, "--exec-path")).Trim();
        _ = await GitAsync(serverRoot, "clone", "--quiet", "--bare", source, "app.git");
        using GitHttpServer server = new(serverRoot, directory.SideDirectory, execPath);

        // The checkout: a clone of the source, so it carries the objects and the tracking ref, with its origin pointing at
        // the server and its local origin HEAD symref gone — so the scan has to ask the remote where the default branch is.
        string checkout = Path.Combine(root, "app");
        _ = await GitAsync(root, "clone", "--quiet", source, "app");
        _ = await GitAsync(checkout, "remote", "set-url", "origin", server.Url);
        _ = await GitAsync(checkout, "config", "http.sslCAInfo", server.CertificatePath);
        _ = await GitAsync(checkout, "symbolic-ref", "--delete", "refs/remotes/origin/HEAD");

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal([server.Identity + "#SYV0022#src/a/a.csproj#9.0", RootAdvisoryKey], KeysOf(FindingsOf(run.Output)));
        Assert.Equal(
            [
                "sy11a-deps: " + server.Identity + "#SYV0022#src/a/a.csproj#9.0: src/a/a.csproj targets net9.0: channel 9.0 reaches end of support on 2026-11-10, 16 days left",
                "sy11a-deps: " + RootAdvisoryKey + ": " + RootAdvisoryMessage,
            ],
            ErrorLines(run));
        // Both ids are in the document: the local tracking ref resolved to the commit it holds, and the remote's own answer
        // named the same commit.
        JsonElement reference = Assert.Single(RefsOf(run.Output));
        Assert.Equal(server.Identity, reference.GetProperty("remote").GetString());
        Assert.Equal("refs/remotes/origin/main", reference.GetProperty("ref").GetString());
        string commit = await GitAsync(source, "rev-parse", "HEAD");
        Assert.Equal(commit, reference.GetProperty("localObjectId").GetString());
        Assert.Equal(commit, reference.GetProperty("remoteObjectId").GetString());
    }

    [Fact]
    public async Task A_remote_ahead_of_the_local_tracking_ref_leaves_the_local_ref_read_and_both_ids_in_the_documentAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string source = await RepositoryAsync(directory.SideDirectory, "source", ("src/a/a.csproj", Tf("net9.0")));

        // The bare repository the server holds, at the source's first commit.
        string serverRoot = directory.CreateSideDirectory("server");
        string bare = Path.Combine(serverRoot, "app.git");
        _ = await GitAsync(serverRoot, "clone", "--quiet", "--bare", source, "app.git");

        // The checkout: a clone of the bare, so its local tracking ref is the commit the bare held.
        string checkout = Path.Combine(root, "app");
        _ = await GitAsync(root, "clone", "--quiet", bare, "app");
        string local = await GitAsync(checkout, "rev-parse", "HEAD");

        // The remote moves ahead: a second commit in the source, pushed to the bare the server holds.
        await File.WriteAllTextAsync(Path.Combine(source, "src/a/a.csproj"), Tf("net10.0"), Token);
        _ = await GitAsync(source, "add", "-A");
        _ = await GitAsync(source, "commit", "--quiet", "-m", "move to 10.0");
        _ = await GitAsync(source, "push", "--quiet", bare, "main");
        string remote = await GitAsync(bare, "rev-parse", "main");
        Assert.NotEqual(local, remote, StringComparer.Ordinal);

        // The server answers the scan's one network read, and the checkout asks it. The clone keeps its local origin HEAD
        // symref: the local ref is what is read, and the remote's own answer is the id beside it.
        string execPath = (await GitAsync(directory.SideDirectory, "--exec-path")).Trim();
        using GitHttpServer server = new(serverRoot, directory.SideDirectory, execPath);
        _ = await GitAsync(checkout, "remote", "set-url", "origin", server.Url);
        _ = await GitAsync(checkout, "config", "http.sslCAInfo", server.CertificatePath);

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        // The local tracking ref is what was read: the project still targets net9.0, the commit the local ref holds.
        Assert.Equal([server.Identity + "#SYV0022#src/a/a.csproj#9.0", RootAdvisoryKey], KeysOf(FindingsOf(run.Output)));
        // Both ids are in the document and they differ: the divergence is visible in the report, not silent.
        JsonElement reference = Assert.Single(RefsOf(run.Output));
        Assert.Equal(server.Identity, reference.GetProperty("remote").GetString());
        Assert.Equal("refs/remotes/origin/main", reference.GetProperty("ref").GetString());
        Assert.Equal(local, reference.GetProperty("localObjectId").GetString());
        Assert.Equal(remote, reference.GetProperty("remoteObjectId").GetString());
    }

    [Fact]
    public async Task A_repository_without_the_symref_asks_the_remote_and_an_ssh_origin_refuses_fail_closedAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string repository = await RepositoryAsync(root, "app", ("src/app/app.csproj", Tf("net10.0")));
        _ = await GitAsync(repository, "remote", "add", "origin", "ssh://git@example.invalid/app.git");

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        JsonElement findings = FindingsOf(run.Output);
        JsonElement finding = FindingOf(findings, Remote + "#SYV-TFM#-");
        Assert.Equal("SYV-TFM", finding.GetProperty("rule").GetString());
        Assert.Equal("error", finding.GetProperty("severity").GetString());
        Assert.StartsWith(
            "the default branch's remote ref could not be resolved: the repository carries no refs/remotes/origin/HEAD symref and origin did not answer one",
            finding.GetProperty("message").GetString(),
            StringComparison.Ordinal);
        // The remote is in the document with nothing known of it: the member is there and its nulls say what is unknown.
        JsonElement reference = Assert.Single(RefsOf(run.Output));
        Assert.Equal(Remote, reference.GetProperty("remote").GetString());
        Assert.Equal(JsonValueKind.Null, reference.GetProperty("ref").ValueKind);
        Assert.Equal(JsonValueKind.Null, reference.GetProperty("localObjectId").ValueKind);
        Assert.Equal(JsonValueKind.Null, reference.GetProperty("remoteObjectId").ValueKind);
        // The stderr lines are the findings in the order they were made: the repository's refusal first, the host's advisory
        // after it.
        string[] lines = ErrorLines(run);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("sy11a-deps: " + Remote + "#SYV-TFM#-", lines[0], StringComparison.Ordinal);
        Assert.Equal("sy11a-deps: " + RootAdvisoryKey + ": " + RootAdvisoryMessage, lines[1]);
    }

    [Fact]
    public async Task A_repository_with_no_origin_and_no_symref_refuses_under_its_git_dirAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string repository = await RepositoryAsync(root, "app", ("src/app/app.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Equal([Path.Combine(repository, ".git") + "#SYV-TFM#-", RootAdvisoryKey], KeysOf(FindingsOf(run.Output)));
        // The remote is in the document with nothing known of it.
        JsonElement reference = Assert.Single(RefsOf(run.Output));
        Assert.Equal(Path.Combine(repository, ".git"), reference.GetProperty("remote").GetString());
        Assert.Equal(JsonValueKind.Null, reference.GetProperty("ref").ValueKind);
        Assert.Equal(JsonValueKind.Null, reference.GetProperty("localObjectId").ValueKind);
        Assert.Equal(JsonValueKind.Null, reference.GetProperty("remoteObjectId").ValueKind);
    }

    [Fact]
    public async Task The_head_problems_of_one_repository_join_into_one_error_findingAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string repository = await RepositoryAsync(
            root,
            "app",
            ("a.csproj", "<Project><PropertyGroup/></Project>"),
            ("b.csproj", "<Project><PropertyGroup/></Project>"));
        await TrackAsync(repository, "https://example.invalid/app.git");

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        JsonElement findings = FindingsOf(run.Output);
        JsonElement finding = FindingOf(findings, Remote + "#SYV-TFM#-");
        Assert.Equal("a.csproj: no target framework is declared; b.csproj: no target framework is declared", finding.GetProperty("message").GetString());
        // The head itself read: its commit is the object id the ref resolved to.
        JsonElement reference = Assert.Single(RefsOf(run.Output));
        Assert.Equal(await GitAsync(repository, "rev-parse", "HEAD"), reference.GetProperty("localObjectId").GetString());
        Assert.Equal(JsonValueKind.Null, reference.GetProperty("remoteObjectId").ValueKind);
        Assert.Equal(2, ErrorLines(run).Length);
    }

    [Fact]
    public async Task A_head_that_will_not_read_leaves_the_local_id_null_and_the_ref_in_the_documentAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string repository = await RepositoryAsync(root, "app", ("src/app/app.csproj", Tf("net10.0")));
        await TrackAsync(repository, "https://example.invalid/app.git");

        // The tracking ref names a tree, not a commit: the head read refuses, so the object id the ref resolved to is unknown.
        string tree = await GitAsync(repository, "rev-parse", "HEAD^{tree}");
        _ = await GitAsync(repository, "update-ref", "refs/remotes/origin/main", tree);

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        JsonElement findings = FindingsOf(run.Output);
        JsonElement finding = FindingOf(findings, Remote + "#SYV-TFM#-");
        Assert.Equal("SYV-TFM", finding.GetProperty("rule").GetString());
        Assert.Equal("error", finding.GetProperty("severity").GetString());
        Assert.StartsWith(
            "git rev-parse --verify --end-of-options refs/remotes/origin/main^{commit} failed",
            finding.GetProperty("message").GetString(),
            StringComparison.Ordinal);
        // The ref is in the document with its four members; the two ids are null — the head read refused, and the remote
        // answered nothing.
        JsonElement reference = Assert.Single(RefsOf(run.Output));
        Assert.Equal(Remote, reference.GetProperty("remote").GetString());
        Assert.Equal("refs/remotes/origin/main", reference.GetProperty("ref").GetString());
        Assert.Equal(JsonValueKind.Null, reference.GetProperty("localObjectId").ValueKind);
        Assert.Equal(JsonValueKind.Null, reference.GetProperty("remoteObjectId").ValueKind);
    }

    // ---- the host once

    [Fact]
    public async Task The_host_is_compared_once_over_the_union_not_once_per_repositoryAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string clean = await RepositoryAsync(root, "clean", ("src/clean/clean.csproj", Tf("net10.0")));
        await TrackAsync(clean, "https://example.invalid/clean.git");
        string aging = await RepositoryAsync(root, "aging", ("src/aging/aging.csproj", Tf("net9.0")));
        await TrackAsync(aging, "https://example.invalid/aging.git");

        DepsRun run = await InProcessDeps.RunAsync(ScanRunOn(directory, root, PlatformFixtures.Of(["10.0.6"], ["10.0.403"])), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        JsonElement findings = FindingsOf(run.Output);
        string[] hostKeys = [.. KeysOf(findings).Where(key => key.StartsWith("host#", StringComparison.Ordinal))];
        JsonElement behind = FindingOf(findings, "host#10.0#Microsoft.NETCore.App#10.0.6");
        Assert.Equal(["host#10.0#Microsoft.NETCore.App#10.0.6", RootAdvisoryKey], hostKeys);
        Assert.Equal("SYV0020", behind.GetProperty("rule").GetString());
        Assert.Equal("error", behind.GetProperty("severity").GetString());
        Assert.Equal("10.0.6", behind.GetProperty("installedVersion").GetString());
        Assert.Equal(PlatformFixtures.LatestRuntime, behind.GetProperty("latestVersion").GetString());
        // The clock of the finding: the earliest later patch that lists a CVE, its deadline seven days later, and the days
        // left to it — negative, because the deadline has passed (R-003).
        Assert.Equal("2026-10-13", behind.GetProperty("clockStart").GetString());
        Assert.Equal("2026-10-20", behind.GetProperty("deadline").GetString());
        Assert.Equal(-5, behind.GetProperty("daysLeft").GetInt32());
        // The CVE ids of the later patches, and the KEV feed's answer on them: the fixture's channel lists none of the
        // feed's ids, so the list is empty and the finding says so.
        string[] cves = [.. behind.GetProperty("cves").EnumerateArray().Select(cve => cve.GetString()!)];
        Assert.Equal(46, cves.Length);
        Assert.Contains("CVE-2026-111497", cves, StringComparer.Ordinal);
        Assert.Empty(behind.GetProperty("kev").EnumerateArray());
        // The 9.0 channel the repositories target joined the union and loaded; its project advises once, under its remote.
        Assert.Equal(
            ["example.invalid/aging#SYV0022#src/aging/aging.csproj#9.0", "host#10.0#Microsoft.NETCore.App#10.0.6", RootAdvisoryKey],
            KeysOf(findings));
        // One stderr line per finding, in the document's order: the repository's line, then the host's own, then the advisory.
        string[] lines = ErrorLines(run);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith(
            "sy11a-deps: example.invalid/aging#SYV0022#src/aging/aging.csproj#9.0: src/aging/aging.csproj targets net9.0: channel 9.0 reaches end of support on 2026-11-10, 16 days left",
            lines[0],
            StringComparison.Ordinal);
        Assert.StartsWith(
            "sy11a-deps: host#10.0#Microsoft.NETCore.App#10.0.6: Microsoft.NETCore.App 10.0.6 is behind 10.0.14 (channel 10.0): 46 CVEs in later patches (",
            lines[1],
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_component_behind_a_patch_and_past_its_support_is_two_findings_under_one_keyAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");

        // A runtime-only install of 9.0.6: behind the channel's later patches, which list CVEs, and inside the 90 days of the
        // channel's end of support. The two advisories of the host come with it.
        DepsRun run = await InProcessDeps.RunAsync(ScanRunOn(directory, root, PlatformFixtures.Of(["9.0.6"], [])), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        JsonElement findings = FindingsOf(run.Output);
        // The key names the channel, the kind and the version installed: the two findings of one component share it, which is
        // the residual the contract accepts.
        Assert.Equal(
            ["host#9.0#Microsoft.NETCore.App#9.0.6", "host#9.0#Microsoft.NETCore.App#9.0.6", RootAdvisoryKey, RuntimeOnlyAdvisoryKey],
            KeysOf(findings));
        JsonElement[] shared =
        [
            .. findings.EnumerateArray().Where(finding => string.Equals(finding.GetProperty("key").GetString(), "host#9.0#Microsoft.NETCore.App#9.0.6", StringComparison.Ordinal)),
        ];
        Assert.Equal(2, shared.Length);
        Assert.Equal(["SYV0020", "SYV0021"], shared.Select(finding => finding.GetProperty("rule").GetString()).Order(StringComparer.Ordinal), StringComparer.Ordinal);
        JsonElement patch = Assert.Single(shared, finding => string.Equals(finding.GetProperty("rule").GetString(), "SYV0020", StringComparison.Ordinal));
        Assert.Equal("error", patch.GetProperty("severity").GetString());
        Assert.Equal("9.0.6", patch.GetProperty("installedVersion").GetString());
        Assert.Equal("9.0.22", patch.GetProperty("latestVersion").GetString());
        JsonElement support = Assert.Single(shared, finding => string.Equals(finding.GetProperty("rule").GetString(), "SYV0021", StringComparison.Ordinal));
        Assert.Equal("advisory", support.GetProperty("severity").GetString());
        Assert.Equal("2026-11-10", support.GetProperty("clockStart").GetString());
        Assert.Equal(16, support.GetProperty("daysLeft").GetInt32());

        // The two host advisories are findings of their own, under their own keys and their own rules.
        JsonElement rootAdvisory = FindingOf(findings, RootAdvisoryKey);
        Assert.Equal(RootAdvisoryRule, rootAdvisory.GetProperty("rule").GetString());
        Assert.Equal("advisory", rootAdvisory.GetProperty("severity").GetString());
        Assert.Equal(RootAdvisoryMessage, rootAdvisory.GetProperty("message").GetString());
        JsonElement runtimeOnly = FindingOf(findings, RuntimeOnlyAdvisoryKey);
        Assert.Equal(RuntimeOnlyAdvisoryRule, runtimeOnly.GetProperty("rule").GetString());
        Assert.Equal("advisory", runtimeOnly.GetProperty("severity").GetString());
        Assert.Equal(RuntimeOnlyAdvisoryMessage, runtimeOnly.GetProperty("message").GetString());
    }

    [Fact]
    public async Task A_prerelease_runtime_is_a_not_checked_line_of_the_hostAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");

        // A runtime the rules cannot read a version from: the host comparison does not judge it, and the document says so.
        DepsRun run = await InProcessDeps.RunAsync(ScanRunOn(directory, root, PlatformFixtures.Of(["10.0.6-rc.1"], ["10.0.403"])), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(
            ["host: Microsoft.NETCore.App 10.0.6-rc.1: a prerelease or unrecognised version is not compared"],
            NotCheckedOf(run.Output));
    }

    [Fact]
    public async Task A_stale_mirror_refuses_once_before_any_repository_is_readAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        // One repository would advise and one would refuse if they were read: neither may appear when the mirror is stale.
        string aging = await RepositoryAsync(root, "aging", ("src/a/a.csproj", Tf("net9.0")));
        await TrackAsync(aging, "https://example.invalid/aging.git");
        _ = await RepositoryAsync(root, "refuses", ("src/r/r.csproj", Tf("net10.0")));
        string mirror = Path.Combine(directory.SideDirectory, "mirror");
        MirrorFixtures.Seed(mirror, _clock.AddDays(-3));
        string output = Path.Combine(directory.SideDirectory, "scan.json");

        DepsRun run = await InProcessDeps.RunAsync(
            directory.WorkDirectory,
            new FixedTimeProvider(_clock),
            MirrorFixtures.ReadOnly(mirror),
            PlatformFixtures.AtLatestSeam(),
            Token,
            ["scan", "--root", root, "--output", output]);

        Assert.True(run.ExitCode is 2, run.Describe());
        string[] lines = ErrorLines(run);
        Assert.Equal(4, lines.Length);
        Assert.All(lines, line => Assert.StartsWith("sy11a-deps: SYV-MIRROR: ", line, StringComparison.Ordinal));
        Assert.Empty(run.Output);
        Assert.False(File.Exists(output));
    }

    // ---- the keys

    [Fact]
    public async Task Two_projects_under_one_props_file_are_two_findings_with_their_own_keysAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        // One props file writes the moniker for both projects: the place of the finding cannot name the project, so the key
        // does — each finding is about its own project.
        string repository = await RepositoryAsync(
            root,
            "app",
            ("Directory.Build.props", Tf("net9.0")),
            ("src/a/a.csproj", Bare()),
            ("src/b/b.csproj", Bare()));
        await TrackAsync(repository, "https://example.invalid/app.git");

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        JsonElement findings = FindingsOf(run.Output);
        Assert.Equal(
            [
                Remote + "#SYV0022#src/a/a.csproj#9.0",
                Remote + "#SYV0022#src/b/b.csproj#9.0",
                RootAdvisoryKey,
            ],
            KeysOf(findings));
        // Each finding names the project it is about.
        Assert.Equal(
            [
                "src/a/a.csproj targets net9.0: channel 9.0 reaches end of support on 2026-11-10, 16 days left",
                "src/b/b.csproj targets net9.0: channel 9.0 reaches end of support on 2026-11-10, 16 days left",
            ],
            findings.EnumerateArray()
                .Where(finding => string.Equals(finding.GetProperty("rule").GetString(), "SYV0022", StringComparison.Ordinal))
                .Select(finding => finding.GetProperty("message").GetString()),
            StringComparer.Ordinal);
    }

    // ---- the output

    [Fact]
    public async Task The_output_option_writes_the_document_whole_to_a_created_directory_and_stdout_stays_emptyAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string repository = await RepositoryAsync(root, "app", ("src/a/a.csproj", Tf("net9.0")));
        await TrackAsync(repository, "https://example.invalid/app.git");
        string output = Path.Combine(directory.SideDirectory, "deep", "nested", "scan.json");

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root, "--output", output), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Empty(run.Output);
        Assert.True(File.Exists(output), run.Describe());
        Assert.Equal(
            [Remote + "#SYV0022#src/a/a.csproj#9.0", RootAdvisoryKey],
            KeysOf(FindingsOf(await File.ReadAllTextAsync(output, Token))));
        // The write leaves no temp file behind: the directory holds the document and nothing else.
        string[] left = Directory.GetFiles(Path.GetDirectoryName(output)!);
        Assert.Equal("scan.json", Path.GetFileName(Assert.Single(left)));
    }

    [Fact]
    public async Task A_document_the_workspace_cannot_hold_is_a_refusal_of_the_run_and_no_document_is_writtenAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "symbolic links are planted with the Unix file API");
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string repository = await RepositoryAsync(root, "app", ("src/app/app.csproj", Tf("net10.0")));
        await TrackAsync(repository, "https://example.invalid/app.git");
        // The document's own place is a link: the gate's write never travels through one, so the workspace cannot hold the
        // document and the run refuses.
        string output = Path.Combine(directory.SideDirectory, "scan.json");
        string target = Path.Combine(directory.SideDirectory, "target.json");
        await File.WriteAllTextAsync(target, "untouched", Token);
        _ = Directory.CreateSymbolicLink(output, target);

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root, "--output", output), Token);

        // The refusal of the workspace is the gate's own: SY-WORKSPACE, exit 2, and no document.
        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Empty(run.Output);
        Assert.Contains(
            ErrorLines(run),
            line => line.StartsWith("sy11a-deps: SY-WORKSPACE: ", StringComparison.Ordinal)
                && line.Contains("is a symbolic link", StringComparison.Ordinal));
        // The write did not travel through the link: what it named is untouched.
        Assert.Equal("untouched", await File.ReadAllTextAsync(target, Token));
    }

    // ---- the not-checked lines of one repository

    // The name of the settings file the head carries: the head read reads it, and not the desk in front of the checkout.
    private const string SettingsFileName = "sy11a-analyzers.json";

    // A solution the gate reads whole: the header it needs and no project of its own.
    private const string Solution = "Microsoft Visual Studio Solution File, Format Version 12.00\n";

    // A solution that lists one project of the tree: the project a glob excludes is named once, not twice.
    private const string SolutionListing = "<Solution>\n  <Project Path=\"listed/listed.csproj\" />\n</Solution>\n";

    // The oid of a gitlink: the commit of another repository, which the tree names and nobody reads.
    private const string GitlinkOid = "1111111111111111111111111111111111111111";

    /// <summary>
    /// The seven shapes of a repository's own not-checked lines: the exclude globs of the head's settings, the gitlinks of
    /// its tree, and the lines the document carries for them — the excluded paths first, the submodules after, each of them
    /// the repository's own line.
    /// </summary>
    public static TheoryData<string[], string[], string[]> RepositoryNotChecked { get; } = new()
    {
        { ["src/old/**"], [], ["src/old/old.csproj: excluded by deps.tfm.excludeProjects"] },
        { ["tests/**"], [], ["tests/t/t.csproj: excluded by deps.tfm.excludeProjects"] },
        { ["build/**"], [], ["build/app.sln: excluded by deps.tfm.excludeProjects"] },
        { ["listed/**"], [], ["listed/listed.csproj: excluded by deps.tfm.excludeProjects"] },
        {
            ["src/old/**", "tests/**"],
            [],
            ["src/old/old.csproj: excluded by deps.tfm.excludeProjects", "tests/t/t.csproj: excluded by deps.tfm.excludeProjects"]
        },
        { [], ["vendor/lib"], ["vendor/lib: a submodule; its projects are not checked"] },
        {
            ["src/old/**"],
            ["tools/tool", "vendor/lib"],
            [
                "src/old/old.csproj: excluded by deps.tfm.excludeProjects",
                "tools/tool: a submodule; its projects are not checked",
                "vendor/lib: a submodule; its projects are not checked",
            ]
        },
    };

    /// <summary>
    /// The excluded paths and the submodules of a repository reach the document under that repository's own remote, each
    /// with the <c>"&lt;remote&gt;: "</c> prefix: what the scan did not check of one repository is named against the remote
    /// the repository belongs to, so a reader of the fleet's report knows which repository a line is about.
    /// </summary>
    [Theory]
    [MemberData(nameof(RepositoryNotChecked))]
    public async Task The_excluded_paths_and_the_submodules_of_a_repository_reach_the_document_under_its_remoteAsync(IEnumerable<string> globs, IEnumerable<string> gitlinks, IEnumerable<string> expected)
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        string repository = await RepositoryWithAsync(
            root,
            "app",
            gitlinks,
            (SettingsFileName, Settings(globs)),
            ("src/app/app.csproj", Tf("net10.0")),
            ("src/old/old.csproj", Tf("net10.0")),
            ("tests/t/t.csproj", Tf("net10.0")),
            ("build/app.sln", Solution),
            ("app.slnx", SolutionListing),
            ("listed/listed.csproj", Tf("net10.0")));
        await TrackAsync(repository, "https://example.invalid/app.git");

        DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        string[] lines = [Remote + ": " + RemoteSilent, .. expected.Select(line => Remote + ": " + line)];
        Assert.Equal(lines, NotCheckedOf(run.Output));
    }

    /// <summary>
    /// The settings of a head commit, with the exclude globs of its own.
    /// </summary>
    private static string Settings(IEnumerable<string> globs)
        => "{\"schemaVersion\":1,\"deps\":{\"tfm\":{\"excludeProjects\":[" + string.Join(',', globs.Select(glob => "\"" + glob + "\"")) + "]}}}";

    /// <summary>
    /// A repository under <paramref name="parent"/> whose HEAD holds the files and the gitlinks: a submodule's entry is a
    /// gitlink, and the tree carries it as such — its projects live in another repository's tree, so the gate lists the path
    /// and reads nothing under it.
    /// </summary>
    private static async Task<string> RepositoryWithAsync(string parent, string name, IEnumerable<string> gitlinks, params (string Path, string Text)[] files)
    {
        string[] links = [.. gitlinks];
        string directory = await RepositoryAsync(parent, name, files);
        foreach (string link in links)
        {
            _ = await GitAsync(directory, "update-index", "--add", "--cacheinfo", "160000," + GitlinkOid + "," + link);
        }

        if (links.Length is 0)
        {
            return directory;
        }

        _ = await GitAsync(directory, "commit", "--quiet", "-m", "submodules");
        return directory;
    }

    // ---- the remote's own answer

    [Fact]
    public async Task A_detached_remote_head_names_its_own_object_id_and_the_scan_goes_onAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        (GitHttpServer server, string checkout, string commit) = await DetachedRemoteAsync(directory, root);
        using (server)
        {
            // The remote's own answer is one line: the object id of its HEAD, and no branch of its own.
            string answer = await GitAsync(checkout, "ls-remote", "--symref", "origin", "HEAD");
            Assert.Equal(commit + "\tHEAD", answer);

            DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

            Assert.True(run.ExitCode is 0, run.Describe());
            // The remote named no branch, but it named the object id of its HEAD: the local ref is what is read, and the
            // id the remote named rides beside it in the document.
            JsonElement reference = Assert.Single(RefsOf(run.Output));
            Assert.Equal(server.Identity, reference.GetProperty("remote").GetString());
            Assert.Equal("refs/remotes/origin/main", reference.GetProperty("ref").GetString());
            Assert.Equal(commit, reference.GetProperty("localObjectId").GetString());
            Assert.Equal(commit, reference.GetProperty("remoteObjectId").GetString());
            // Nothing was left unchecked: the remote answered.
            Assert.Empty(NotCheckedOf(run.Output));
        }
    }

    [Fact]
    public async Task A_detached_remote_head_without_the_local_symref_refuses_with_the_no_branch_wordingAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        (GitHttpServer server, string checkout, string _) = await DetachedRemoteAsync(directory, root);
        using (server)
        {
            // The local symref is gone: the remote's own answer is the only source of the default branch, and it names
            // none — the scan fails closed on that repository.
            _ = await GitAsync(checkout, "symbolic-ref", "--delete", "refs/remotes/origin/HEAD");

            DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

            Assert.True(run.ExitCode is 1, run.Describe());
            JsonElement finding = FindingOf(FindingsOf(run.Output), server.Identity + "#SYV-TFM#-");
            Assert.Equal("SYV-TFM", finding.GetProperty("rule").GetString());
            Assert.Equal("error", finding.GetProperty("severity").GetString());
            // The refusal says what the remote answered: its HEAD names no branch. The exit code of a call that succeeded
            // says nothing about the branch it did not name.
            Assert.StartsWith(
                "the default branch's remote ref could not be resolved: the repository carries no refs/remotes/origin/HEAD symref and origin's HEAD names no branch",
                finding.GetProperty("message").GetString(),
                StringComparison.Ordinal);
            Assert.DoesNotContain("git exited with", finding.GetProperty("message").GetString(), StringComparison.Ordinal);
            // The remote is in the document with nothing known of it: the id it named for HEAD is not in it either, for
            // the repository was refused whole.
            JsonElement reference = Assert.Single(RefsOf(run.Output));
            Assert.Equal(server.Identity, reference.GetProperty("remote").GetString());
            Assert.Equal(JsonValueKind.Null, reference.GetProperty("ref").ValueKind);
            Assert.Equal(JsonValueKind.Null, reference.GetProperty("localObjectId").ValueKind);
            Assert.Equal(JsonValueKind.Null, reference.GetProperty("remoteObjectId").ValueKind);
        }
    }

    [Fact]
    public async Task A_ref_of_the_remote_that_ends_in_HEAD_is_not_the_head_of_the_remoteAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string root = directory.CreateSideDirectory("root");
        (GitHttpServer server, string checkout, string commit) = await DetachedRemoteAsync(directory, root, withHeadRefOfItsOwn: true);
        using (server)
        {
            // The remote's own answer carries a line for the ref of its own that ends in HEAD — and that line names
            // another commit than the one its HEAD names.
            string answer = await GitAsync(checkout, "ls-remote", "--symref", "origin", "HEAD");
            Assert.Contains("\trefs/heads/HEAD", answer, StringComparison.Ordinal);

            DepsRun run = await InProcessDeps.RunAsync(ScanRun(directory, root), Token);

            Assert.True(run.ExitCode is 0, run.Describe());
            // The remote carries a ref of its own that ends in HEAD and names another commit: the object id in the document
            // is the one the remote's HEAD named, not the one that ref named.
            JsonElement reference = Assert.Single(RefsOf(run.Output));
            Assert.Equal(server.Identity, reference.GetProperty("remote").GetString());
            Assert.Equal(commit, reference.GetProperty("localObjectId").GetString());
            Assert.Equal(commit, reference.GetProperty("remoteObjectId").GetString());
            Assert.Empty(NotCheckedOf(run.Output));
        }
    }

    /// <summary>
    /// The fixture of a detached remote head: a bare repository whose HEAD names no branch — only the object id of the
    /// commit it points at — served over https on the loopback address, and a checkout of the source whose origin is that
    /// server. The commit the bare holds is the one the checkout's tracking ref holds, and the object id it returned.
    /// </summary>
    private static async Task<(GitHttpServer Server, string Checkout, string Commit)> DetachedRemoteAsync(TempRepository directory, string root, bool withHeadRefOfItsOwn = false)
    {
        string source = await RepositoryAsync(directory.SideDirectory, "source", ("src/a/a.csproj", Tf("net10.0")));

        // The bare repository the server holds, with its HEAD detached: `update-ref --no-deref` writes the ref itself, so
        // the HEAD of the bare names the commit and no branch — the remote's answer is one line, and it names no branch.
        string serverRoot = directory.CreateSideDirectory("server");
        string bare = Path.Combine(serverRoot, "app.git");
        _ = await GitAsync(serverRoot, "clone", "--quiet", "--bare", source, "app.git");
        string commit = await GitAsync(bare, "rev-parse", "HEAD");
        _ = await GitAsync(bare, "update-ref", "--no-deref", "HEAD", commit);
        Assert.Equal("HEAD", await GitAsync(bare, "rev-parse", "--abbrev-ref", "HEAD"));

        if (withHeadRefOfItsOwn)
        {
            // A second commit, on a branch of its own, and a ref of the server's that ends in HEAD and names that commit:
            // the remote carries a `*/HEAD` ref, and that ref is not the remote's HEAD.
            _ = await GitAsync(source, "checkout", "--quiet", "-b", "other");
            await File.WriteAllTextAsync(Path.Combine(source, "src/a/a.csproj"), Tf("net9.0"), Token);
            _ = await GitAsync(source, "add", "-A");
            _ = await GitAsync(source, "commit", "--quiet", "-m", "second");
            string other = await GitAsync(source, "rev-parse", "HEAD");
            _ = await GitAsync(source, "checkout", "--quiet", "main");
            _ = await GitAsync(source, "push", "--quiet", bare, "other:refs/heads/other");
            _ = await GitAsync(bare, "update-ref", "refs/heads/HEAD", other);
        }

        string execPath = (await GitAsync(directory.SideDirectory, "--exec-path")).Trim();
        GitHttpServer server = new(serverRoot, directory.SideDirectory, execPath);

        // The checkout: a clone of the source, so it carries the tracking ref and the symref that names it, with its
        // origin pointing at the server.
        string checkout = Path.Combine(root, "app");
        _ = await GitAsync(root, "clone", "--quiet", source, "app");
        _ = await GitAsync(checkout, "remote", "set-url", "origin", server.Url);
        _ = await GitAsync(checkout, "config", "http.sslCAInfo", server.CertificatePath);
        return (server, checkout, commit);
    }
}
