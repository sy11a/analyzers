using System.Security.Cryptography;
using System.Text;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The frozen, trimmed mirror sources under <c>Fixtures/mirror</c>, and the helpers that put a mirror on disk without a
/// download.
/// </summary>
internal static class MirrorFixtures
{
    public const string ChannelsFile10 = "dotnet-releases-10.0.json";

    public const string ChannelsFile9 = "dotnet-releases-9.0.json";

    public const string ChannelsFile11 = "dotnet-releases-11.0.json";

    // The release index with an 11.0 channel ahead of 10.0 and 9.0: planted only by SeedWithChannel11, so the stubbed
    // downloads and the mirror tests keep the two-channel index.
    private const string IndexWithChannel11File = "dotnet-releases-index-with-11.0.json";

    /// <summary>
    /// The data file names of a complete mirror, index first.
    /// </summary>
    public static IReadOnlyList<string> DataFiles { get; } =
        ["dotnet-releases-index.json", ChannelsFile10, ChannelsFile9, "cisa-kev.json"];

    public static byte[] Read(string name)
        => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "mirror", name));

    public static string Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public static string Sidecar(string dataFile) => dataFile + ".meta.json";

    /// <summary>
    /// A mirror options record over a directory and a stub.
    /// </summary>
    public static MirrorOptions Options(string directory, HttpMessageHandler handler, TimeSpan? timeout = null)
    {
        MirrorOptions options = new(directory, () => handler);
        return timeout is null ? options : options with { DownloadTimeout = timeout.Value };
    }

    /// <summary>
    /// A mirror options record whose handler is never asked for anything useful: for the runs that only read the mirror.
    /// </summary>
    public static MirrorOptions ReadOnly(string directory) => new(directory, static () => new MirrorStub());

    /// <summary>
    /// Writes the four fixture files and their sidecars as a successful run at <paramref name="fetchedAt"/> would leave
    /// them.
    /// </summary>
    public static void Seed(string directory, DateTimeOffset fetchedAt)
    {
        _ = Directory.CreateDirectory(directory);
        Plant(directory, "dotnet-releases-index.json", MirrorSources.ReleaseIndex.Uri, fetchedAt);
        Plant(directory, ChannelsFile10, new Uri(MirrorStub.Channel10), fetchedAt);
        Plant(directory, ChannelsFile9, new Uri(MirrorStub.Channel9), fetchedAt);
        Plant(directory, "cisa-kev.json", MirrorSources.Kev.Uri, fetchedAt);
    }

    /// <summary>
    /// <see cref="Seed"/> plus an 11.0 channel in the index and its channel file: for the runs whose child reads the platform
    /// from the dotnet that runs it, so every channel of this repository's SDK has a mirror source.
    /// </summary>
    public static void SeedWithChannel11(string directory, DateTimeOffset fetchedAt)
    {
        Seed(directory, fetchedAt);
        PlantBytes(directory, "dotnet-releases-index.json", Read(IndexWithChannel11File), MirrorSources.ReleaseIndex.Uri, fetchedAt);
        Plant(directory, ChannelsFile11, new Uri(MirrorStub.ChannelBase + "11.0/releases.json"), fetchedAt);
    }

    /// <summary>
    /// Writes one data file from the fixtures and a matching sidecar.
    /// </summary>
    public static void Plant(string directory, string dataFile, Uri url, DateTimeOffset fetchedAt)
        => PlantBytes(directory, dataFile, Read(dataFile), url, fetchedAt);

    /// <summary>
    /// Writes a data file with the given bytes and a sidecar that vouches for exactly those bytes.
    /// </summary>
    public static void PlantBytes(string directory, string dataFile, byte[] data, Uri url, DateTimeOffset fetchedAt)
    {
        File.WriteAllBytes(Path.Combine(directory, dataFile), data);
        MirrorSidecar sidecar = new(url, fetchedAt, data.Length, Sha256(data));
        File.WriteAllBytes(Path.Combine(directory, Sidecar(dataFile)), sidecar.ToJson());
    }

    /// <summary>
    /// A JSON object nesting arrays <paramref name="depth"/> deep.
    /// </summary>
    public static byte[] Nested(int depth)
        => Encoding.UTF8.GetBytes("{\"a\":" + new string('[', depth) + new string(']', depth) + "}");

    /// <summary>
    /// A JSON object whose required array holds one array nested so that the whole document is exactly
    /// <paramref name="totalDepth"/> levels deep (the object is level 1, the required array level 2).
    /// </summary>
    public static byte[] ArrayHolding(string member, int totalDepth)
        => Encoding.UTF8.GetBytes("{\"" + member + "\":[" + new string('[', totalDepth - 2) + new string(']', totalDepth - 2) + "]}");

    /// <summary>
    /// The required array a source's document must hold, by its URL.
    /// </summary>
    public static string RequiredArrayOf(string url)
    {
        if (string.Equals(url, MirrorStub.Index, StringComparison.Ordinal))
        {
            return "releases-index";
        }

        return string.Equals(url, MirrorStub.Kev, StringComparison.Ordinal) ? "vulnerabilities" : "releases";
    }

    /// <summary>
    /// A release index document with one entry per channel and releases address.
    /// </summary>
    public static string Index(params (string Channel, string Url)[] entries)
        => "{\"releases-index\":[" + string.Join(',', entries.Select(entry => "{\"channel-version\":\"" + entry.Channel + "\",\"releases.json\":\"" + entry.Url + "\"}")) + "]}";

    /// <summary>
    /// The index with the 10.0 channel first, then the given entry, then the 9.0 channel.
    /// </summary>
    public static string IndexAround(string channel, string url)
        => Index(("10.0", MirrorStub.Channel10), (channel, url), ("9.0", MirrorStub.Channel9));

    /// <summary>
    /// The index whose second entry carries an escape and a bell in its channel and its address (as JSON escapes).
    /// </summary>
    public static string IndexWithControlCharacters()
        => Index(("10.0", MirrorStub.Channel10), ("evil\\u001b[2Jx", "https://evil.example/\\u0007bell"));

    /// <summary>
    /// Makes a directory group-writable (the modes of the mirror directory are a Unix concept: no-op on Windows).
    /// </summary>
    public static void SetGroupWritable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupWrite);
    }
}
