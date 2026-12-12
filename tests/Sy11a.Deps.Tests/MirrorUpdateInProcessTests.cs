using System.Globalization;
using System.Net;
using System.Text;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.Tests;

/// <summary>
/// <c>mirror update</c> in this process (0011 R-020): every download goes through the stub handler into a temp directory, so
/// nothing reaches the network or the user's cache.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class MirrorUpdateInProcessTests
{
    private static readonly DateTimeOffset _now = new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);

    private static readonly FixedTimeProvider _clock = new(_now);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string MirrorDirectory(TempRepository directory) => Path.Combine(directory.SideDirectory, "mirror");

    // `mirror update` against the stub, at the clock (or at `at`), with the HTTP timeout when given.
    private static DepsInvocation Update(TempRepository directory, MirrorStub stub, DateTimeOffset? at = null, TimeSpan? timeout = null)
    {
        return new DepsInvocation(
            directory.WorkDirectory,
            at is null ? _clock : new FixedTimeProvider(at.Value),
            MirrorFixtures.Options(MirrorDirectory(directory), stub, timeout),
            PlatformFixtures.AtLatestSeam(),
            ["mirror", "update"]);
    }

    private static async Task<DepsRun> UpdateFullAsync(TempRepository directory, DateTimeOffset? at = null, CancellationToken? token = null)
    {
        using MirrorStub stub = MirrorStub.FullyServed();
        return await InProcessDeps.RunAsync(Update(directory, stub, at), token ?? Token);
    }

    private static string[] LinesOf(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string[] EntryNames(string directory)
        => [.. Directory.GetFileSystemEntries(directory).Select(entry => Path.GetFileName(entry)).Order(StringComparer.Ordinal)];

    private static string[] CompleteMirrorNames()
        => [.. MirrorFixtures.DataFiles.SelectMany(file => new[] { file, MirrorFixtures.Sidecar(file) }).Order(StringComparer.Ordinal)];

    private static string SuccessLine(string id, string fixture)
    {
        byte[] data = MirrorFixtures.Read(fixture);
        return string.Create(CultureInfo.InvariantCulture, $"{id} {data.Length} bytes sha256 {MirrorFixtures.Sha256(data)}");
    }

    private static UnixFileMode? ModeOf(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return null;
        }

        return File.GetUnixFileMode(path);
    }

    private static MirrorSidecar SidecarOf(string mirrorDirectory, string dataFile)
    {
        MirrorSidecar? sidecar = MirrorSidecar.Parse(File.ReadAllBytes(Path.Combine(mirrorDirectory, MirrorFixtures.Sidecar(dataFile))));
        Assert.NotNull(sidecar);
        return sidecar;
    }

    private static byte[] Bytes(string mirrorDirectory, string file) => File.ReadAllBytes(Path.Combine(mirrorDirectory, file));

    private static (byte[] Data, byte[] Sidecar) Snapshot(string mirrorDirectory, string file)
        => (Bytes(mirrorDirectory, file), Bytes(mirrorDirectory, MirrorFixtures.Sidecar(file)));

    private static void AssertSnapshotKept(string mirrorDirectory, string file, byte[] data, byte[] sidecar)
    {
        Assert.Equal(data, Bytes(mirrorDirectory, file));
        Assert.Equal(sidecar, Bytes(mirrorDirectory, MirrorFixtures.Sidecar(file)));
    }

    private static void AssertSourceFailed(DepsRun run, string linePrefix)
    {
        DepsAssert.Exit(run, 2);
        Assert.Contains(linePrefix, run.Error, StringComparison.Ordinal);
    }

    private static void AssertNoTempFile(TempRepository directory)
        => Assert.DoesNotContain(EntryNames(MirrorDirectory(directory)), name => name.StartsWith(".tmp-", StringComparison.Ordinal));

    private static async Task<DepsRun> UpdateServedAsync(TempRepository directory, Action<MirrorStub> configure)
    {
        using MirrorStub stub = MirrorStub.FullyServed();
        configure(stub);
        return await InProcessDeps.RunAsync(Update(directory, stub), Token);
    }

    // The update's action called straight, with two writers of the test: no command line and no console in between, so
    // a line that still went to the real console would be missing from these writers.
    private static async Task<DepsRun> InvokeWithWritersAsync(TempRepository directory, MirrorStub stub)
    {
        await using StringWriter output = new();
        await using StringWriter error = new();
        Func<string, CancellationToken, Task<int>> update = MirrorUpdate.Invocation<string>(
            MirrorFixtures.Options(MirrorDirectory(directory), stub), _clock, output, error);
        int exitCode = await update(string.Empty, Token);
        return new DepsRun(exitCode, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task With_every_source_served_it_exits_0_and_prints_one_line_per_source_index_firstAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await UpdateFullAsync(directory);

        DepsAssert.Succeeded(run);
        Assert.Empty(run.Error);
        string[] expected =
        [
            SuccessLine("dotnet-releases-index", "dotnet-releases-index.json"),
            SuccessLine("dotnet-releases-10.0", MirrorFixtures.ChannelsFile10),
            SuccessLine("dotnet-releases-9.0", MirrorFixtures.ChannelsFile9),
            SuccessLine("cisa-kev", "cisa-kev.json"),
        ];
        Assert.Equal(expected, LinesOf(run.Output));
    }

    [Fact]
    public async Task With_every_source_served_the_directory_holds_each_data_file_and_its_sidecarAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await UpdateFullAsync(directory);

        DepsAssert.Succeeded(run);
        string mirror = MirrorDirectory(directory);
        Assert.Equal(CompleteMirrorNames(), EntryNames(mirror));
        foreach (string file in MirrorFixtures.DataFiles)
        {
            Assert.Equal(MirrorFixtures.Read(file), Bytes(mirror, file));
        }
    }

    [Fact]
    public async Task Each_sidecar_records_the_url_the_size_the_hash_and_the_injected_clockAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await UpdateFullAsync(directory);

        DepsAssert.Succeeded(run);
        string mirror = MirrorDirectory(directory);
        (string File, string Url)[] sources =
        [
            ("dotnet-releases-index.json", MirrorStub.Index),
            (MirrorFixtures.ChannelsFile10, MirrorStub.Channel10),
            (MirrorFixtures.ChannelsFile9, MirrorStub.Channel9),
            ("cisa-kev.json", MirrorStub.Kev),
        ];
        foreach ((string file, string url) in sources)
        {
            MirrorSidecar sidecar = SidecarOf(mirror, file);
            byte[] data = MirrorFixtures.Read(file);
            Assert.Equal(new Uri(url), sidecar.Url);
            Assert.Equal(data.Length, sidecar.Size);
            Assert.Equal(MirrorFixtures.Sha256(data), sidecar.Sha256);
            Assert.Equal(_now, sidecar.FetchedAt);
        }
    }

    [Fact]
    public async Task A_complete_run_leaves_no_temp_file_behindAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await UpdateFullAsync(directory);

        DepsAssert.Succeeded(run);
        AssertNoTempFile(directory);
    }

    [Fact]
    public async Task On_Unix_the_mirror_directory_is_created_for_the_user_aloneAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "file modes are a Unix concept");
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await UpdateFullAsync(directory);

        DepsAssert.Succeeded(run);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, ModeOf(MirrorDirectory(directory)));
    }

    [Fact]
    public async Task A_second_run_replaces_the_copies_and_moves_the_fetch_timeAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        DateTimeOffset later = _now.AddHours(5);

        DepsRun first = await UpdateFullAsync(directory);
        DepsRun second = await UpdateFullAsync(directory, later);

        DepsAssert.Succeeded(first);
        DepsAssert.Succeeded(second);
        Assert.Equal(later, SidecarOf(MirrorDirectory(directory), "cisa-kev.json").FetchedAt);
        Assert.Equal(CompleteMirrorNames(), EntryNames(MirrorDirectory(directory)));
    }

    [Fact]
    public async Task When_the_index_fails_it_exits_2_with_one_stderr_line_and_requests_no_channelAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        using MirrorStub stub = MirrorStub.FullyServed();
        stub.Fail(MirrorStub.Index, HttpStatusCode.InternalServerError);

        DepsRun run = await InProcessDeps.RunAsync(Update(directory, stub), Token);

        DepsAssert.Exit(run, 2);
        Assert.Empty(run.Output);
        string[] errors = LinesOf(run.Error);
        _ = Assert.Single(errors);
        Assert.StartsWith("sy11a-deps: SYV-MIRROR: dotnet-releases-index: ", errors[0], StringComparison.Ordinal);
        Assert.Equal([MirrorStub.Index], stub.Requests);
        Assert.Empty(EntryNames(MirrorDirectory(directory)));
    }

    [Fact]
    public async Task When_one_channel_fails_it_exits_2_but_the_other_sources_are_still_fetchedAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        using MirrorStub stub = MirrorStub.FullyServed();
        stub.Fail(MirrorStub.Channel10, HttpStatusCode.InternalServerError);

        DepsRun run = await InProcessDeps.RunAsync(Update(directory, stub), Token);

        DepsAssert.Exit(run, 2);
        Assert.Equal(
            [
                SuccessLine("dotnet-releases-index", "dotnet-releases-index.json"),
                SuccessLine("dotnet-releases-9.0", MirrorFixtures.ChannelsFile9),
                SuccessLine("cisa-kev", "cisa-kev.json"),
            ],
            LinesOf(run.Output));
        string[] errors = LinesOf(run.Error);
        _ = Assert.Single(errors);
        Assert.StartsWith("sy11a-deps: SYV-MIRROR: dotnet-releases-10.0: ", errors[0], StringComparison.Ordinal);
        Assert.Equal([MirrorStub.Index, MirrorStub.Channel10, MirrorStub.Channel9, MirrorStub.Kev], stub.Requests);
    }

    [Fact]
    public async Task The_action_given_its_writers_prints_every_success_line_to_its_output_and_nothing_to_its_errorAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        using MirrorStub stub = MirrorStub.FullyServed();

        DepsRun run = await InvokeWithWritersAsync(directory, stub);

        DepsAssert.Succeeded(run);
        Assert.Empty(run.Error);
        Assert.Equal(
            [
                SuccessLine("dotnet-releases-index", "dotnet-releases-index.json"),
                SuccessLine("dotnet-releases-10.0", MirrorFixtures.ChannelsFile10),
                SuccessLine("dotnet-releases-9.0", MirrorFixtures.ChannelsFile9),
                SuccessLine("cisa-kev", "cisa-kev.json"),
            ],
            LinesOf(run.Output));
    }

    [Fact]
    public async Task The_action_given_its_writers_prints_a_failed_index_to_its_error_and_exits_2Async()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        using MirrorStub stub = MirrorStub.FullyServed();
        stub.Fail(MirrorStub.Index, HttpStatusCode.InternalServerError);

        DepsRun run = await InvokeWithWritersAsync(directory, stub);

        DepsAssert.Exit(run, 2);
        Assert.Empty(run.Output);
        string[] errors = LinesOf(run.Error);
        _ = Assert.Single(errors);
        Assert.StartsWith("sy11a-deps: SYV-MIRROR: dotnet-releases-index: ", errors[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("channel", "redirect-other-host", "redirect to")]
    [InlineData("channel", "redirect-http", "redirect to")]
    [InlineData("channel", "redirect-port", "redirect to")]
    [InlineData("channel", "four-redirects", "redirect to")]
    [InlineData("channel", "declared-too-large", "declares")]
    [InlineData("channel", "streamed-too-large", "passed the cap")]
    [InlineData("channel", "invalid-json", "not valid JSON")]
    [InlineData("channel", "truncated-json", "not valid JSON")]
    [InlineData("channel", "empty-body", "not valid JSON")]
    [InlineData("channel", "array-root", "not a")]
    [InlineData("channel", "nested-too-deep", "not valid JSON")]
    [InlineData("channel", "server-error", "500")]
    [InlineData("channel", "not-found", "404")]
    [InlineData("channel", "handler-throws", "connection refused")]
    [InlineData("channel", "redirect-userinfo", "redirect to")]
    [InlineData("channel", "redirect-no-location", "302 redirect without Location")]
    [InlineData("channel", "empty-object", "")]
    [InlineData("channel", "empty-array", "")]
    [InlineData("channel", "depth-65", "not valid JSON")]
    [InlineData("index", "empty-object", "")]
    [InlineData("index", "empty-array", "")]
    [InlineData("index", "depth-65", "not valid JSON")]
    [InlineData("index", "not-found", "404")]
    [InlineData("kev", "empty-object", "")]
    [InlineData("kev", "empty-array", "")]
    [InlineData("kev", "depth-65", "not valid JSON")]
    [InlineData("kev", "handler-throws", "connection refused")]
    [InlineData("index", "redirect-other-host", "redirect to")]
    [InlineData("index", "declared-too-large", "declares")]
    [InlineData("index", "streamed-too-large", "passed the cap")]
    [InlineData("index", "array-root", "not a")]
    [InlineData("index", "nested-too-deep", "not valid JSON")]
    [InlineData("kev", "redirect-http", "redirect to")]
    [InlineData("kev", "declared-too-large", "declares")]
    [InlineData("kev", "streamed-too-large", "passed the cap")]
    [InlineData("kev", "array-root", "not a")]
    [InlineData("kev", "nested-too-deep", "not valid JSON")]
    public async Task A_refused_download_exits_2_and_leaves_the_previous_copy_untouchedAsync(string target, string kind, string reason)
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string mirror = MirrorDirectory(directory);
        (string url, string id, string file) = target switch
        {
            "index" => (MirrorStub.Index, "dotnet-releases-index", "dotnet-releases-index.json"),
            "kev" => (MirrorStub.Kev, "cisa-kev", "cisa-kev.json"),
            _ => (MirrorStub.Channel10, "dotnet-releases-10.0", MirrorFixtures.ChannelsFile10),
        };
        DepsRun first = await UpdateFullAsync(directory);
        DepsAssert.Succeeded(first);
        (byte[] previousData, byte[] previousSidecar) = Snapshot(mirror, file);
        using MirrorStub stub = MirrorStub.FullyServed();
        await using GeneratedStream streamed = new(MirrorSources.MaxBytes + (10L * 1024 * 1024), (byte)'0');
        Break(stub, url, kind, streamed);

        DepsRun run = await InProcessDeps.RunAsync(Update(directory, stub, _now.AddHours(1)), Token);

        DepsAssert.Exit(run, 2);
        Assert.Contains($"sy11a-deps: SYV-MIRROR: {id}: ", run.Error, StringComparison.Ordinal);
        Assert.Contains(reason, run.Error, StringComparison.Ordinal);
        AssertSnapshotKept(mirror, file, previousData, previousSidecar);
        Assert.Equal(CompleteMirrorNames(), EntryNames(mirror));
        Assert.True(streamed.Produced <= MirrorSources.MaxBytes + (1024 * 1024), "the download read on after the cap: " + streamed.Produced.ToString(CultureInfo.InvariantCulture));
        if (target is not "index")
        {
            return;
        }

        Assert.Equal([MirrorStub.Index], stub.Requests);
    }

    private const string Moved = MirrorStub.ChannelBase + "10.0/";

    private static readonly Dictionary<string, Action<MirrorStub, string, GeneratedStream>> _breakers = new(StringComparer.Ordinal)
    {
        ["redirect-other-host"] = (stub, url, _) => stub.RedirectTo(url, "https://evil.example/releases.json"),
        ["redirect-http"] = (stub, url, _) => stub.RedirectTo(url, "http://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json"),
        ["redirect-port"] = (stub, url, _) => stub.RedirectTo(url, "https://builds.dotnet.microsoft.com:8443/dotnet/release-metadata/10.0/releases.json"),
        ["redirect-userinfo"] = (stub, url, _) => stub.RedirectTo(url, "https://user:secret@builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json"),
        ["redirect-no-location"] = (stub, url, _) => stub.Respond(url, _ => new HttpResponseMessage(HttpStatusCode.Redirect)),
        ["four-redirects"] = (stub, url, _) => FourRedirects(stub, url),
        ["declared-too-large"] = (stub, url, _) => stub.Respond(url, _ => MirrorStub.Declaring(MirrorSources.MaxBytes + 1, "{}"u8.ToArray())),
        ["streamed-too-large"] = (stub, url, streamed) => stub.Respond(url, _ => MirrorStub.Streaming(streamed)),
        ["invalid-json"] = (stub, url, _) => stub.Serve(url, "this is not json"u8.ToArray()),
        ["truncated-json"] = (stub, url, _) => stub.Serve(url, "{\"a\":[1,2"u8.ToArray()),
        ["empty-body"] = (stub, url, _) => stub.Serve(url, []),
        ["array-root"] = (stub, url, _) => stub.Serve(url, "[1,2,3]"u8.ToArray()),
        ["nested-too-deep"] = (stub, url, _) => stub.Serve(url, MirrorFixtures.Nested(100)),
        ["not-found"] = (stub, url, _) => stub.Fail(url, HttpStatusCode.NotFound),
        ["server-error"] = (stub, url, _) => stub.Fail(url, HttpStatusCode.InternalServerError),
        ["handler-throws"] = (stub, url, _) => stub.Respond(url, _ => throw new HttpRequestException("connection refused")),
        ["empty-object"] = (stub, url, _) => stub.Serve(url, "{}"u8.ToArray()),
        ["empty-array"] = (stub, url, _) => stub.Serve(url, Encoding.UTF8.GetBytes("{\"" + MirrorFixtures.RequiredArrayOf(url) + "\":[]}")),
        ["depth-65"] = (stub, url, _) => stub.Serve(url, MirrorFixtures.ArrayHolding(MirrorFixtures.RequiredArrayOf(url), 65)),
    };

    private static void Break(MirrorStub stub, string url, string kind, GeneratedStream streamed)
        => _breakers[kind](stub, url, streamed);

    // A chain of four same-host https redirects, the last one to a good document: the fourth is one too many.
    private static void FourRedirects(MirrorStub stub, string url)
    {
        stub.RedirectTo(url, Moved + "r1.json");
        stub.RedirectTo(Moved + "r1.json", Moved + "r2.json");
        stub.RedirectTo(Moved + "r2.json", Moved + "r3.json");
        stub.RedirectTo(Moved + "r3.json", Moved + "r4.json");
        stub.Serve(Moved + "r4.json", MirrorFixtures.Read(MirrorFixtures.ChannelsFile10));
    }

    [Fact]
    public async Task A_document_nested_exactly_64_deep_is_acceptedAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await UpdateServedAsync(directory, stub => stub.Serve(MirrorStub.Kev, MirrorFixtures.ArrayHolding("vulnerabilities", 64)));

        DepsAssert.Succeeded(run);
    }

    [Fact]
    public async Task A_stalled_body_fails_within_the_timeout_keeps_the_previous_pair_and_leaves_no_temp_fileAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string mirror = MirrorDirectory(directory);
        DepsRun first = await UpdateFullAsync(directory);
        DepsAssert.Succeeded(first);
        (byte[] previousData, byte[] previousSidecar) = Snapshot(mirror, MirrorFixtures.ChannelsFile10);
        using MirrorStub stub = MirrorStub.FullyServed();
        stub.Respond(MirrorStub.Channel10, _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) });
        using CancellationTokenSource guard = CancellationTokenSource.CreateLinkedTokenSource(Token);
        guard.CancelAfter(TimeSpan.FromSeconds(60));

        DepsRun run = await InProcessDeps.RunAsync(Update(directory, stub, _now.AddHours(1), TimeSpan.FromMilliseconds(300)), guard.Token);

        AssertSourceFailed(run, "SYV-MIRROR: dotnet-releases-10.0: ");
        AssertSnapshotKept(mirror, MirrorFixtures.ChannelsFile10, previousData, previousSidecar);
        Assert.Equal(CompleteMirrorNames(), EntryNames(mirror));
        Assert.Equal(1, stub.RequestCount(MirrorStub.Kev));
    }

    [Fact]
    public async Task A_redirect_without_a_location_names_the_status_codeAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await UpdateServedAsync(directory, stub => stub.Respond(MirrorStub.Kev, _ => new HttpResponseMessage(HttpStatusCode.Redirect)));

        DepsAssert.MirrorRefused(run, "cisa-kev", "a 302 redirect without Location");
    }

    [Fact]
    public async Task Control_characters_of_an_index_entry_do_not_reach_stderr_rawAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string index = MirrorFixtures.IndexWithControlCharacters();

        DepsRun run = await UpdateServedAsync(directory, stub => stub.Serve(MirrorStub.Index, Encoding.UTF8.GetBytes(index)));

        DepsAssert.Exit(run, 2);
        Assert.Contains("channel entry refused", run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', run.Error);
        Assert.DoesNotContain('\u0007', run.Error);
    }

    [Fact]
    public async Task A_symlinked_mirror_directory_is_refused_per_sourceAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "symbolic links are planted with the Unix file API");
        using TempRepository directory = TempRepository.CreateNonRepository();
        string real = LinkMirrorToEmptyDirectory(directory);

        DepsRun run = await UpdateFullAsync(directory);

        AssertSourceFailed(run, "SYV-MIRROR: dotnet-releases-index: ");
        Assert.Empty(Directory.GetFileSystemEntries(real));
    }

    [Fact]
    public async Task A_symlinked_mirror_directory_passed_with_a_trailing_separator_is_still_refusedAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "symbolic links are planted with the Unix file API");
        using TempRepository directory = TempRepository.CreateNonRepository();
        string real = LinkMirrorToEmptyDirectory(directory);
        using MirrorStub stub = MirrorStub.FullyServed();

        DepsRun run = await InProcessDeps.RunAsync(
            directory.WorkDirectory,
            _clock,
            MirrorFixtures.Options(MirrorDirectory(directory) + Path.DirectorySeparatorChar, stub),
            PlatformFixtures.AtLatestSeam(),
            Token,
            "mirror",
            "update");

        AssertSourceFailed(run, "SYV-MIRROR: dotnet-releases-index: ");
        Assert.Empty(Directory.GetFileSystemEntries(real));
    }

    [Fact]
    public async Task A_group_writable_mirror_directory_is_refused_per_sourceAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "file modes are a Unix concept");
        using TempRepository directory = TempRepository.CreateNonRepository();
        string mirror = MirrorDirectory(directory);
        _ = Directory.CreateDirectory(mirror);
        MirrorFixtures.SetGroupWritable(mirror);

        DepsRun run = await UpdateFullAsync(directory);

        AssertSourceFailed(run, "SYV-MIRROR: dotnet-releases-index: ");
        Assert.Empty(Directory.GetFileSystemEntries(mirror));
    }

    private static string LinkMirrorToEmptyDirectory(TempRepository directory)
    {
        string real = directory.CreateSideDirectory("real");
        _ = Directory.CreateSymbolicLink(MirrorDirectory(directory), real);
        return real;
    }

    [Fact]
    public async Task One_same_host_https_redirect_is_followed_and_the_sidecar_names_the_source_urlAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        using MirrorStub stub = MirrorStub.FullyServed();
        const string moved = MirrorStub.ChannelBase + "10.0/releases-moved.json";
        stub.RedirectTo(MirrorStub.Channel10, moved);
        stub.Serve(moved, MirrorFixtures.Read(MirrorFixtures.ChannelsFile10));

        DepsRun run = await InProcessDeps.RunAsync(Update(directory, stub), Token);

        DepsAssert.Succeeded(run);
        Assert.Equal(1, stub.RequestCount(moved));
        Assert.Equal(new Uri(MirrorStub.Channel10), SidecarOf(MirrorDirectory(directory), MirrorFixtures.ChannelsFile10).Url);
    }

    [Fact]
    public async Task A_relative_redirect_on_the_same_host_is_followedAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        using MirrorStub stub = MirrorStub.FullyServed();
        stub.RedirectTo(MirrorStub.Channel10, "/dotnet/release-metadata/10.0/releases-relative.json");
        stub.Serve(MirrorStub.ChannelBase + "10.0/releases-relative.json", MirrorFixtures.Read(MirrorFixtures.ChannelsFile10));

        DepsRun run = await InProcessDeps.RunAsync(Update(directory, stub), Token);

        DepsAssert.Succeeded(run);
    }

    [Fact]
    public async Task Three_same_host_redirects_are_followedAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        using MirrorStub stub = MirrorStub.FullyServed();
        const string moved = MirrorStub.ChannelBase + "10.0/";
        stub.RedirectTo(MirrorStub.Channel10, moved + "r1.json");
        stub.RedirectTo(moved + "r1.json", moved + "r2.json");
        stub.RedirectTo(moved + "r2.json", moved + "r3.json");
        stub.Serve(moved + "r3.json", MirrorFixtures.Read(MirrorFixtures.ChannelsFile10));

        DepsRun run = await InProcessDeps.RunAsync(Update(directory, stub), Token);

        DepsAssert.Succeeded(run);
        Assert.Equal(1, stub.RequestCount(moved + "r3.json"));
    }

    [Fact]
    public async Task A_refused_redirect_target_is_never_requestedAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        using MirrorStub stub = MirrorStub.FullyServed();
        stub.RedirectTo(MirrorStub.Channel10, "https://evil.example/releases.json");
        stub.Serve("https://evil.example/releases.json", MirrorFixtures.Read(MirrorFixtures.ChannelsFile10));

        DepsRun run = await InProcessDeps.RunAsync(Update(directory, stub), Token);

        DepsAssert.Exit(run, 2);
        Assert.Equal(0, stub.RequestCount("https://evil.example/releases.json"));
        Assert.DoesNotContain(EntryNames(MirrorDirectory(directory)), name => string.Equals(name, MirrorFixtures.ChannelsFile10, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_stream_past_the_cap_is_cut_off_instead_of_being_read_to_the_endAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        using MirrorStub stub = MirrorStub.FullyServed();
        await using GeneratedStream streamed = new(10L * MirrorSources.MaxBytes, (byte)' ');
        stub.Respond(MirrorStub.Kev, _ => MirrorStub.Streaming(streamed));

        DepsRun run = await InProcessDeps.RunAsync(Update(directory, stub), Token);

        DepsAssert.Exit(run, 2);
        Assert.True(streamed.Produced > MirrorSources.MaxBytes, "the cap was not reached: " + streamed.Produced.ToString(CultureInfo.InvariantCulture));
        Assert.True(streamed.Produced <= MirrorSources.MaxBytes + (1024 * 1024), "read on after the cap: " + streamed.Produced.ToString(CultureInfo.InvariantCulture));
        AssertNoTempFile(directory);
    }

    [Theory]
    [InlineData("../x", "https://builds.dotnet.microsoft.com/dotnet/release-metadata/x/releases.json")]
    [InlineData("8.0", "https://evil.example/dotnet/release-metadata/8.0/releases.json")]
    [InlineData("8.0", "http://builds.dotnet.microsoft.com/dotnet/release-metadata/8.0/releases.json")]
    [InlineData("8.0", "https://builds.dotnet.microsoft.com:8443/dotnet/release-metadata/8.0/releases.json")]
    [InlineData("8.0", "https://user:secret@builds.dotnet.microsoft.com/dotnet/release-metadata/8.0/releases.json")]
    [InlineData("8", "https://builds.dotnet.microsoft.com/dotnet/release-metadata/8/releases.json")]
    public async Task An_index_entry_the_rules_refuse_exits_2_and_creates_no_file_named_from_it_but_the_valid_channels_runAsync(
        string channel, string address)
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string index = MirrorFixtures.IndexAround(channel, address);
        using MirrorStub stub = MirrorStub.FullyServed();
        stub.Serve(MirrorStub.Index, Encoding.UTF8.GetBytes(index));
        stub.Serve(address, MirrorFixtures.Read(MirrorFixtures.ChannelsFile10));

        DepsRun run = await InProcessDeps.RunAsync(Update(directory, stub), Token);

        DepsAssert.Exit(run, 2);
        Assert.Contains($"sy11a-deps: SYV-MIRROR: dotnet-releases-index: channel entry refused: {channel} {address}", run.Error, StringComparison.Ordinal);
        Assert.Equal(0, stub.RequestCount(address));
        Assert.Equal(CompleteMirrorNames(), EntryNames(MirrorDirectory(directory)));
        Assert.Equal(1, stub.RequestCount(MirrorStub.Channel10));
        Assert.Equal(1, stub.RequestCount(MirrorStub.Channel9));
        Assert.Equal(1, stub.RequestCount(MirrorStub.Kev));
    }

    [Fact]
    public async Task A_timeout_that_the_caller_did_not_ask_for_is_a_failure_not_a_cancellationAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        using MirrorStub stub = MirrorStub.FullyServed();
        stub.Respond(MirrorStub.Channel10, _ => throw new TaskCanceledException("the request timed out"));

        DepsRun run = await InProcessDeps.RunAsync(Update(directory, stub), Token);

        AssertSourceFailed(run, "SYV-MIRROR: dotnet-releases-10.0: ");
        Assert.Equal(1, stub.RequestCount(MirrorStub.Kev));
        AssertNoTempFile(directory);
    }

    [Fact]
    public async Task A_timeout_of_the_index_exits_2_and_requests_nothing_elseAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        using MirrorStub stub = MirrorStub.FullyServed();
        stub.Respond(MirrorStub.Index, _ => throw new TaskCanceledException("the request timed out"));

        DepsRun run = await InProcessDeps.RunAsync(Update(directory, stub), Token);

        DepsAssert.Exit(run, 2);
        Assert.Equal([MirrorStub.Index], stub.Requests);
    }

    [Fact]
    public async Task A_network_error_is_a_failure_with_the_sources_idAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await UpdateServedAsync(directory, stub => stub.Respond(MirrorStub.Kev, _ => throw new HttpRequestException("connection refused")));

        DepsAssert.Exit(run, 2);
        Assert.Contains("SYV-MIRROR: cisa-kev: connection refused", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_caller_token_cancelled_during_a_download_propagates_and_leaves_no_temp_fileAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using MirrorStub stub = MirrorStub.FullyServed();
        stub.Respond(MirrorStub.Channel10, _ =>
        {
            cancellation.Cancel();
            throw new TaskCanceledException("cancelled", innerException: null, cancellation.Token);
        });

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await InProcessDeps.RunAsync(Update(directory, stub), cancellation.Token));

        AssertNoTempFile(directory);
        Assert.Equal(0, stub.RequestCount(MirrorStub.Kev));
    }

    [Fact]
    public async Task A_token_cancelled_before_the_run_propagatesAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await UpdateFullAsync(directory, token: cancellation.Token));
    }
}
