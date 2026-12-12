using System.Globalization;
using System.Text;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.Tests;

/// <summary>
/// <c>host</c> reads the mirror before any rule (0011 R-022): a source that is missing, unreadable or older than 48 hours is
/// one <c>SYV-MIRROR</c> problem, exit 2. The mirror is written by a stubbed <c>mirror update</c> or planted file by file.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class MirrorHostInProcessTests
{
    private static readonly DateTimeOffset _then = new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string MirrorDirectory(TempRepository directory) => Path.Combine(directory.SideDirectory, "mirror");

    private static string HostSarif(TempRepository directory)
        => Path.Combine(directory.WorkDirectory, "artifacts", "sy11a-deps", "host.sarif");

    private static async Task<DepsRun> UpdateAtAsync(TempRepository directory, DateTimeOffset at)
    {
        using MirrorStub stub = MirrorStub.FullyServed();
        return await InProcessDeps.RunAsync(
            directory.WorkDirectory,
            new FixedTimeProvider(at),
            MirrorFixtures.Options(MirrorDirectory(directory), stub),
            PlatformFixtures.AtLatestSeam(),
            Token,
            "mirror",
            "update");
    }

    private static TempRepository SeededMirror()
    {
        TempRepository directory = TempRepository.CreateNonRepository();
        MirrorFixtures.Seed(MirrorDirectory(directory), _then);
        return directory;
    }

    private static async Task<TempRepository> UpdatedMirrorAsync()
    {
        TempRepository directory = TempRepository.CreateNonRepository();
        DepsRun update = await UpdateAtAsync(directory, _then);
        DepsAssert.Succeeded(update);
        return directory;
    }

    private static void PlantKev(TempRepository directory, DateTimeOffset fetchedAt)
        => MirrorFixtures.Plant(MirrorDirectory(directory), "cisa-kev.json", new Uri(MirrorStub.Kev), fetchedAt);

    private static void PlantIndex(TempRepository directory, byte[] data)
        => MirrorFixtures.PlantBytes(MirrorDirectory(directory), "dotnet-releases-index.json", data, new Uri(MirrorStub.Index), _then);

    private static void PlantIndex(TempRepository directory, string json) => PlantIndex(directory, Encoding.UTF8.GetBytes(json));

    private static void LinkMirrorToSeededDirectory(TempRepository directory)
    {
        string real = Path.Combine(directory.SideDirectory, "real");
        MirrorFixtures.Seed(real, _then);
        _ = Directory.CreateSymbolicLink(MirrorDirectory(directory), real);
    }

    private static void AssertIndexAndKevUnreadable(DepsRun run)
    {
        DepsAssert.Exit(run, 2);
        Assert.Contains("SYV-MIRROR: dotnet-releases-index: unreadable", run.Error, StringComparison.Ordinal);
        Assert.Contains("SYV-MIRROR: cisa-kev: unreadable", run.Error, StringComparison.Ordinal);
    }

    private static DepsInvocation HostAt(TempRepository directory, DateTimeOffset at)
        => new(directory.WorkDirectory, new FixedTimeProvider(at), MirrorFixtures.ReadOnly(MirrorDirectory(directory)), PlatformFixtures.AtLatestSeam(), ["host"]);

    private static string[] ErrorLines(DepsRun run)
        => run.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string SidecarFile(TempRepository directory, string dataFile)
        => Path.Combine(MirrorDirectory(directory), MirrorFixtures.Sidecar(dataFile));

    [Fact]
    public async Task A_mirror_written_47_hours_ago_is_fresh_and_host_exits_0_with_a_clean_reportAsync()
    {
        using TempRepository directory = await UpdatedMirrorAsync();

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then.AddHours(47)), Token);

        DepsAssert.Succeeded(run);
        Assert.Empty(run.Error);
        SarifDocument sarif = SarifDocument.Read(HostSarif(directory));
        Assert.Equal(0, sarif.ResultCount);
        Assert.Empty(sarif.ProblemIds);
    }

    [Fact]
    public async Task A_mirror_exactly_48_hours_old_is_still_freshAsync()
    {
        using TempRepository directory = SeededMirror();

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then.AddHours(48)), Token);

        DepsAssert.Succeeded(run);
    }

    [Fact]
    public async Task A_mirror_written_49_hours_ago_exits_2_and_names_every_source_in_stderr_and_the_sarifAsync()
    {
        using TempRepository directory = await UpdatedMirrorAsync();

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then.AddHours(49)), Token);

        DepsAssert.Exit(run, 2);
        string[] ids = ["dotnet-releases-index", "dotnet-releases-10.0", "dotnet-releases-9.0", "cisa-kev"];
        string[] lines = ErrorLines(run);
        Assert.Equal(ids.Length, lines.Length);
        for (int i = 0; i < ids.Length; i++)
        {
            Assert.StartsWith($"sy11a-deps: SYV-MIRROR: {ids[i]}: older than 48 hours", lines[i], StringComparison.Ordinal);
        }

        SarifDocument sarif = SarifDocument.Read(HostSarif(directory));
        Assert.Equal(ids.Length, sarif.ProblemIds.Count);
        Assert.All(sarif.ProblemIds, id => Assert.Equal("SYV-MIRROR", id));
        for (int i = 0; i < ids.Length; i++)
        {
            Assert.StartsWith($"{ids[i]}: older than 48 hours", sarif.ProblemMessages[i], StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task An_empty_mirror_directory_reports_the_index_and_the_kev_feed_as_missingAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        _ = Directory.CreateDirectory(MirrorDirectory(directory));

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.Exit(run, 2);
        Assert.Equal(
            ["sy11a-deps: SYV-MIRROR: dotnet-releases-index: missing", "sy11a-deps: SYV-MIRROR: cisa-kev: missing"],
            ErrorLines(run));
        Assert.Equal(["SYV-MIRROR", "SYV-MIRROR"], SarifDocument.Read(HostSarif(directory)).ProblemIds);
    }

    [Fact]
    public async Task A_mirror_directory_that_does_not_exist_is_missing_tooAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "dotnet-releases-index", "missing");
        Assert.Contains("SYV-MIRROR: cisa-kev: missing", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_data_file_edited_by_one_byte_after_the_update_is_unreadable_by_its_hashAsync()
    {
        using TempRepository directory = await UpdatedMirrorAsync();
        string kev = Path.Combine(MirrorDirectory(directory), "cisa-kev.json");
        byte[] data = await File.ReadAllBytesAsync(kev, Token);
        data[data.Length / 2] ^= 1;
        await File.WriteAllBytesAsync(kev, data, Token);

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then.AddHours(1)), Token);

        DepsAssert.MirrorRefused(run, "cisa-kev", "unreadable: the SHA-256");
        _ = Assert.Single(ErrorLines(run));
    }

    [Fact]
    public async Task A_truncated_data_file_is_unreadable_by_its_sizeAsync()
    {
        using TempRepository directory = SeededMirror();
        string index = Path.Combine(MirrorDirectory(directory), "dotnet-releases-index.json");
        byte[] data = await File.ReadAllBytesAsync(index, Token);
        await File.WriteAllBytesAsync(index, data[..(data.Length - 1)], Token);

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "dotnet-releases-index", "unreadable: the data file is");
    }

    [Theory]
    [InlineData("dotnet-releases-index.json", "dotnet-releases-index")]
    [InlineData("dotnet-releases-10.0.json", "dotnet-releases-10.0")]
    [InlineData("cisa-kev.json", "cisa-kev")]
    public async Task A_deleted_sidecar_makes_its_source_missingAsync(string dataFile, string id)
    {
        using TempRepository directory = SeededMirror();
        File.Delete(SidecarFile(directory, dataFile));

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, id, "missing");
    }

    [Fact]
    public async Task A_sidecar_with_a_fetch_time_one_hour_after_the_clock_is_unreadable_not_freshAsync()
    {
        using TempRepository directory = SeededMirror();
        PlantKev(directory, _then.AddHours(1));

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "cisa-kev", "unreadable: the fetch time is more than 5 minutes after now");
    }

    [Fact]
    public async Task A_fetch_time_a_few_minutes_after_the_clock_is_within_the_slackAsync()
    {
        using TempRepository directory = SeededMirror();
        PlantKev(directory, _then.AddMinutes(4));

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.Succeeded(run);
    }

    [Fact]
    public async Task A_channel_the_index_lists_but_whose_files_are_gone_is_named_as_missingAsync()
    {
        using TempRepository directory = SeededMirror();
        File.Delete(Path.Combine(MirrorDirectory(directory), MirrorFixtures.ChannelsFile9));
        File.Delete(SidecarFile(directory, MirrorFixtures.ChannelsFile9));

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "dotnet-releases-9.0", "missing");
        _ = Assert.Single(ErrorLines(run));
    }

    [Fact]
    public async Task A_channel_the_index_lists_with_a_stale_sidecar_is_named_as_oldAsync()
    {
        using TempRepository directory = SeededMirror();
        MirrorFixtures.Plant(MirrorDirectory(directory), MirrorFixtures.ChannelsFile10, new Uri(MirrorStub.Channel10), _then.AddDays(-3));

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "dotnet-releases-10.0", "older than 48 hours");
        _ = Assert.Single(ErrorLines(run));
    }

    [Fact]
    public async Task An_index_entry_the_rules_refuse_is_a_problem_of_the_index_itselfAsync()
    {
        using TempRepository directory = SeededMirror();
        string index = MirrorFixtures.IndexAround("../x", "https://evil.example/releases.json");
        PlantIndex(directory, index);

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "dotnet-releases-index", "channel entry refused: ../x https://evil.example/releases.json");
        _ = Assert.Single(ErrorLines(run));
    }

    [Fact]
    public async Task The_age_in_the_message_rounds_hours_upAsync()
    {
        using TempRepository directory = SeededMirror();
        PlantKev(directory, _then.AddHours(-48).AddMinutes(-40));

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "cisa-kev", "older than 48 hours");
        Assert.Contains("age 49 hours", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_tick_over_48_hours_is_staleAsync()
    {
        using TempRepository directory = SeededMirror();
        PlantKev(directory, _then.AddHours(-48).AddTicks(-1));

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "cisa-kev", "older than 48 hours");
    }

    [Fact]
    public async Task A_fetch_time_exactly_5_minutes_after_the_clock_is_freshAsync()
    {
        using TempRepository directory = SeededMirror();
        PlantKev(directory, _then.AddMinutes(5));

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.Succeeded(run);
    }

    [Fact]
    public async Task A_fetch_time_5_minutes_and_one_tick_after_the_clock_is_unreadableAsync()
    {
        using TempRepository directory = SeededMirror();
        PlantKev(directory, _then.AddMinutes(5).AddTicks(1));

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "cisa-kev", "unreadable");
    }

    [Theory]
    [InlineData("{\"releases-index\":[]}")]
    [InlineData("{}")]
    [InlineData("{\"releases-index\":{}}")]
    [InlineData("[]")]
    public async Task A_planted_index_without_entries_is_unreadable_not_cleanAsync(string index)
    {
        using TempRepository directory = SeededMirror();
        PlantIndex(directory, index);

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "dotnet-releases-index", "unreadable");
    }

    [Fact]
    public async Task A_planted_empty_releases_index_array_says_there_are_no_entriesAsync()
    {
        using TempRepository directory = SeededMirror();
        PlantIndex(directory, "{\"releases-index\":[]}"u8.ToArray());

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "dotnet-releases-index", "unreadable:");
        Assert.Contains("no releases-index entries", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_data_file_deleted_while_its_sidecar_stays_is_missingAsync()
    {
        using TempRepository directory = SeededMirror();
        File.Delete(Path.Combine(MirrorDirectory(directory), "cisa-kev.json"));

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "cisa-kev", "missing");
    }

    [Fact]
    public async Task New_data_with_the_old_sidecar_the_torn_state_is_unreadableAsync()
    {
        using TempRepository directory = SeededMirror();
        await File.WriteAllBytesAsync(
            Path.Combine(MirrorDirectory(directory), "cisa-kev.json"),
            MirrorFixtures.Read(MirrorFixtures.ChannelsFile9),
            Token);

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "cisa-kev", "unreadable");
    }

    [Fact]
    public async Task Host_never_asks_for_the_handler_and_never_creates_the_mirror_directoryAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        MirrorOptions mirror = new(MirrorDirectory(directory), () => throw new InvalidOperationException("host must not build a handler"));

        DepsRun run = await InProcessDeps.RunAsync(directory.WorkDirectory, new FixedTimeProvider(_then), mirror, PlatformFixtures.AtLatestSeam(), Token, "host");

        DepsAssert.Exit(run, 2);
        Assert.DoesNotContain("host must not build a handler", run.Error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(MirrorDirectory(directory)));
    }

    [Fact]
    public async Task A_symlinked_mirror_directory_makes_every_source_unreadableAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "symbolic links are planted with the Unix file API");
        using TempRepository directory = TempRepository.CreateNonRepository();
        LinkMirrorToSeededDirectory(directory);

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        AssertIndexAndKevUnreadable(run);
    }

    [Fact]
    public async Task A_symlinked_mirror_directory_passed_with_a_trailing_separator_is_still_refusedAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "symbolic links are planted with the Unix file API");
        using TempRepository directory = TempRepository.CreateNonRepository();
        LinkMirrorToSeededDirectory(directory);

        DepsRun run = await InProcessDeps.RunAsync(
            directory.WorkDirectory,
            new FixedTimeProvider(_then),
            MirrorFixtures.ReadOnly(MirrorDirectory(directory) + Path.DirectorySeparatorChar),
            PlatformFixtures.AtLatestSeam(),
            Token,
            "host");

        DepsAssert.Exit(run, 2);
        Assert.Contains("SYV-MIRROR: dotnet-releases-index: unreadable", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_channel_with_a_url_of_200_characters_keeps_the_whole_url_on_its_stderr_lineAsync()
    {
        using TempRepository directory = SeededMirror();
        string url = "https://evil.example/" + new string('a', 178) + "z";
        Assert.Equal(200, url.Length);
        string index = MirrorFixtures.Index(("10.0", MirrorStub.Channel10), ("../x", url));
        PlantIndex(directory, index);

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "dotnet-releases-index", "channel entry refused");
        string line = Assert.Single(ErrorLines(run));
        Assert.EndsWith(url, line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_group_writable_mirror_directory_makes_every_source_unreadableAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "file modes are a Unix concept");
        using TempRepository directory = SeededMirror();
        MirrorFixtures.SetGroupWritable(MirrorDirectory(directory));

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        AssertIndexAndKevUnreadable(run);
    }

    [Fact]
    public async Task Control_characters_of_a_planted_index_entry_do_not_reach_stderr_rawAsync()
    {
        using TempRepository directory = SeededMirror();
        string index = MirrorFixtures.IndexWithControlCharacters();
        PlantIndex(directory, index);

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "dotnet-releases-index", "channel entry refused");
        Assert.DoesNotContain('\u001b', run.Error);
        Assert.DoesNotContain('\u0007', run.Error);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(65)]
    public async Task A_planted_index_nested_deeper_than_64_is_reported_and_host_exits_2_without_crashingAsync(int depth)
    {
        using TempRepository directory = SeededMirror();
        PlantIndex(directory, MirrorFixtures.Nested(depth));

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "dotnet-releases-index", "unreadable");
        Assert.DoesNotContain("internal error", run.Error, StringComparison.Ordinal);
        Assert.Equal(["SYV-MIRROR"], SarifDocument.Read(HostSarif(directory)).ProblemIds);
    }

    [Fact]
    public async Task A_planted_index_that_is_not_json_is_reported_and_host_exits_2Async()
    {
        using TempRepository directory = SeededMirror();
        PlantIndex(directory, "<html>not json</html>"u8.ToArray());

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "dotnet-releases-index", "unreadable: not valid JSON");
    }

    [Fact]
    public async Task A_sidecar_nested_deeper_than_64_for_the_index_is_unreadableAsync()
    {
        using TempRepository directory = SeededMirror();
        await File.WriteAllTextAsync(
            SidecarFile(directory, "dotnet-releases-index.json"),
            SidecarText("dotnet-releases-index.json", MirrorStub.Index, "deep"),
            Token);

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "dotnet-releases-index", "unreadable");
    }

    [Theory]
    [InlineData("deep")]
    [InlineData("extra-type-member")]
    [InlineData("extra-id-member")]
    [InlineData("extra-ref-member")]
    [InlineData("size-string")]
    [InlineData("size-fraction")]
    [InlineData("size-huge")]
    [InlineData("size-null")]
    [InlineData("url-number")]
    [InlineData("url-relative")]
    [InlineData("url-other-source")]
    [InlineData("fetchedAt-number")]
    [InlineData("fetchedAt-date-only")]
    [InlineData("sha256-null")]
    [InlineData("sha256-wrong")]
    [InlineData("trailing-object")]
    [InlineData("trailing-garbage")]
    [InlineData("trailing-comma")]
    [InlineData("leading-comment")]
    [InlineData("root-array")]
    [InlineData("root-string")]
    [InlineData("empty")]
    [InlineData("truncated")]
    public async Task A_malformed_sidecar_reads_as_unreadable_never_as_presentAsync(string kind)
    {
        using TempRepository directory = SeededMirror();
        await File.WriteAllTextAsync(SidecarFile(directory, "cisa-kev.json"), SidecarText("cisa-kev.json", MirrorStub.Kev, kind), Token);

        DepsRun run = await InProcessDeps.RunAsync(HostAt(directory, _then), Token);

        DepsAssert.MirrorRefused(run, "cisa-kev", "unreadable");
        _ = Assert.Single(ErrorLines(run));
        Assert.Equal(["SYV-MIRROR"], SarifDocument.Read(HostSarif(directory)).ProblemIds);
    }

    // The sidecar a good run would write for the file, bent in one way named by the kind.
    private static string SidecarText(string dataFile, string url, string kind)
    {
        byte[] data = MirrorFixtures.Read(dataFile);
        string fetchedAt = _then.ToString("O", CultureInfo.InvariantCulture);
        string size = data.Length.ToString(CultureInfo.InvariantCulture);
        string sha = MirrorFixtures.Sha256(data);
        string good = $"{{\"url\":\"{url}\",\"fetchedAt\":\"{fetchedAt}\",\"size\":{size},\"sha256\":\"{sha}\"}}";
        string deep = ",\"x\":" + new string('[', 100) + new string(']', 100);
        return kind switch
        {
            "deep" => WithExtra(good, deep),
            "extra-type-member" => WithExtra(good, ",\"$type\":\"System.Diagnostics.Process, System.Diagnostics.Process\""),
            "extra-id-member" => WithExtra(good, ",\"$id\":\"1\""),
            "extra-ref-member" => WithExtra(good, ",\"$ref\":\"1\""),
            "size-string" => good.Replace($"\"size\":{size}", $"\"size\":\"{size}\"", StringComparison.Ordinal),
            "size-fraction" => good.Replace($"\"size\":{size}", $"\"size\":{size}.5", StringComparison.Ordinal),
            "size-huge" => good.Replace($"\"size\":{size}", "\"size\":99999999999999999999999", StringComparison.Ordinal),
            "size-null" => good.Replace($"\"size\":{size}", "\"size\":null", StringComparison.Ordinal),
            "url-number" => good.Replace($"\"{url}\"", "5", StringComparison.Ordinal),
            "url-relative" => good.Replace(url, "relative/path.json", StringComparison.Ordinal),
            "url-other-source" => good.Replace(url, "https://www.cisa.gov/other.json", StringComparison.Ordinal),
            "fetchedAt-number" => good.Replace($"\"{fetchedAt}\"", "5", StringComparison.Ordinal),
            "fetchedAt-date-only" => good.Replace(fetchedAt, "2026-10-25", StringComparison.Ordinal),
            "sha256-null" => good.Replace($"\"{sha}\"", "null", StringComparison.Ordinal),
            "sha256-wrong" => good.Replace(sha, new string('0', 64), StringComparison.Ordinal),
            "trailing-object" => good + "{}",
            "trailing-garbage" => good + " garbage",
            "trailing-comma" => WithExtra(good, ","),
            "leading-comment" => "/* planted */" + good,
            "root-array" => "[]",
            "root-string" => "\"sidecar\"",
            "empty" => string.Empty,
            _ => good[..20],
        };
    }

    // The object text with one more piece before its closing brace.
    private static string WithExtra(string objectText, string extra) => objectText[..^1] + extra + "}";
}
