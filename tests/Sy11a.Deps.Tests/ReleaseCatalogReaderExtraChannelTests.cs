using System.Text;
using System.Text.Json.Nodes;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The extra channels of the release catalog (0011 R-022, plan ruling "Target frameworks without a build"): a channel a caller
/// asks for leniently that the release index does not list is no problem and no entry, while a channel the index lists is read
/// whole or not at all, a requested channel keeps its refusal, and a broken index lets no extra slip past.
/// </summary>
public sealed class ReleaseCatalogReaderExtraChannelTests
{
    private static readonly DateTimeOffset _then = new(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);

    private static string MirrorDirectory(TempRepository directory) => Path.Combine(directory.SideDirectory, "mirror");

    private static TempRepository SeededMirror()
    {
        TempRepository directory = TempRepository.CreateNonRepository();
        MirrorFixtures.Seed(MirrorDirectory(directory), _then);
        return directory;
    }

    private static ReleaseCatalog Load(TempRepository directory, string[] requested, string[] extra)
        => ReleaseCatalogReader.Load(new MirrorStore(MirrorDirectory(directory)), requested, extra);

    private static void Delete(TempRepository directory, string dataFile)
    {
        File.Delete(Path.Combine(MirrorDirectory(directory), dataFile));
        File.Delete(Path.Combine(MirrorDirectory(directory), MirrorFixtures.Sidecar(dataFile)));
    }

    [Fact]
    public void An_extra_channel_the_index_does_not_list_is_no_problem_and_no_entry()
    {
        using TempRepository directory = SeededMirror();

        ReleaseCatalog catalog = Load(directory, ["10.0"], ["8.0"]);

        Assert.Empty(catalog.Problems);
        Assert.Equal(["10.0"], catalog.Channels.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void An_extra_channel_the_index_lists_is_an_entry_like_any_other()
    {
        using TempRepository directory = SeededMirror();

        ReleaseCatalog catalog = Load(directory, ["10.0"], ["9.0"]);

        Assert.Empty(catalog.Problems);
        Assert.Equal(["10.0", "9.0"], catalog.Channels.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal(new DateOnly(2026, 11, 10), catalog.Channels["9.0"].EndOfSupport);
    }

    [Fact]
    public void A_requested_channel_the_index_does_not_list_keeps_its_problem_while_the_extra_stays_lenient()
    {
        using TempRepository directory = SeededMirror();

        ReleaseCatalog catalog = Load(directory, ["8.0"], ["7.0"]);

        Assert.Equal(["8.0: no mirror source for the channel"], catalog.Problems);
        Assert.Empty(catalog.Channels);
    }

    [Fact]
    public void An_extra_channel_the_index_lists_but_whose_file_is_missing_is_a_problem_and_no_entry()
    {
        using TempRepository directory = SeededMirror();
        Delete(directory, MirrorFixtures.ChannelsFile9);

        ReleaseCatalog catalog = Load(directory, ["10.0"], ["9.0"]);

        Assert.Equal(["dotnet-releases-9.0: missing"], catalog.Problems);
        Assert.Equal(["10.0"], catalog.Channels.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void An_extra_channel_whose_file_has_a_member_of_the_wrong_kind_is_whole_or_nothing()
    {
        using TempRepository directory = SeededMirror();
        JsonObject root = JsonNode.Parse(MirrorFixtures.Read(MirrorFixtures.ChannelsFile9))!.AsObject();
        root["eol-date"] = 5;
        MirrorFixtures.PlantBytes(
            MirrorDirectory(directory),
            MirrorFixtures.ChannelsFile9,
            Encoding.UTF8.GetBytes(root.ToJsonString()),
            new Uri(MirrorStub.Channel9),
            _then);

        ReleaseCatalog catalog = Load(directory, ["10.0"], ["9.0"]);

        Assert.Equal(["dotnet-releases-9.0: unreadable: eol-date"], catalog.Problems);
        Assert.DoesNotContain("9.0", catalog.Channels.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void An_extra_the_platform_already_requests_is_read_once_and_the_requested_refusal_is_not_repeated()
    {
        using TempRepository directory = SeededMirror();
        Delete(directory, MirrorFixtures.ChannelsFile10);

        ReleaseCatalog catalog = Load(directory, ["10.0"], ["10.0", "10.0"]);

        Assert.Equal(["dotnet-releases-10.0: missing"], catalog.Problems);
    }

    [Fact]
    public void A_channel_named_twice_among_the_extras_is_read_once()
    {
        using TempRepository directory = SeededMirror();
        Delete(directory, MirrorFixtures.ChannelsFile9);

        ReleaseCatalog catalog = Load(directory, [], ["9.0", "9.0"]);

        Assert.Equal(["dotnet-releases-9.0: missing"], catalog.Problems);
    }

    [Fact]
    public void An_unlisted_extra_named_twice_is_no_problem()
    {
        using TempRepository directory = SeededMirror();

        ReleaseCatalog catalog = Load(directory, [], ["8.0", "8.0"]);

        Assert.Empty(catalog.Problems);
        Assert.Empty(catalog.Channels);
    }

    [Fact]
    public void A_missing_index_is_its_own_problem_and_no_extra_slips_past_it()
    {
        using TempRepository directory = SeededMirror();
        Delete(directory, "dotnet-releases-index.json");

        ReleaseCatalog catalog = Load(directory, [], ["9.0", "8.0"]);

        Assert.Equal(["dotnet-releases-index: missing"], catalog.Problems);
        Assert.Empty(catalog.Channels);
    }

    [Fact]
    public void The_KEV_feed_is_read_whatever_the_extras_are()
    {
        using TempRepository directory = SeededMirror();

        ReleaseCatalog catalog = Load(directory, [], ["8.0"]);

        Assert.Equal(3, catalog.KevCves.Count);
    }

    [Fact]
    public void No_extras_is_the_plain_load()
    {
        using TempRepository directory = SeededMirror();

        ReleaseCatalog plain = ReleaseCatalogReader.Load(new MirrorStore(MirrorDirectory(directory)), ["10.0", "9.0"]);
        ReleaseCatalog withNone = Load(directory, ["10.0", "9.0"], []);

        Assert.Equal(plain.Problems, withNone.Problems);
        Assert.Equal(plain.Channels.Keys.Order(StringComparer.Ordinal), withNone.Channels.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }
}
