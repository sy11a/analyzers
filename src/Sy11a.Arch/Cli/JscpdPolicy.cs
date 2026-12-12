using System.Globalization;
using System.Runtime.InteropServices;

namespace Sy11a.Arch.Cli;

// The jscpd pin (spec R-044, S-4). A version change is a policy change and edits only this file:
// the version string, the per-platform asset name, the SHA-256 of the tarball, and the
// SHA-256 of the extracted executable. Tarball hashes are taken from the release's
// `checksums.txt` and have been verified; executable hashes were measured by the orchestrator
// from the verified tarballs (lab #133).
//
// The download URL is the GitHub release asset URL; every asset is a `.tar.gz` (Windows too)
// containing the executable and `LICENSE`.
internal static class JscpdPolicy
{
    public const string Version = "5.4.1";

    public const string ReleaseBase = "https://github.com/kucherenko/jscpd/releases/download/v" + Version;

    // 50 equals jscpd 5.4.1's default and is pinned so that a jscpd upgrade cannot move it
    // (spec R-040, docs/cases/0004-solution-analysis/corpus-142.md). A change is a policy change.
    public const int MinTokens = 50;

    // Type 3 advisory run only: the `--max-gap-lines` value. Named so a future audit can change
    // it without grepping for `3`.
    public const int AdvisoryMaxGapLines = 3;

    // The structural-candidates threshold for member-name Jaccard similarity (spec R-042 / D21).
    public const double StructuralSimilarityThreshold = 0.5;

    // Reported in --full: at most this many Type 1/2 clones, then "N more".
    public const int ReportedCloneLimit = 20;

    // The eight pin rows are data, kept as one positional block, parsed once at type load.
    // Columns are positional: id | asset | executable | tarball sha-256 | executable sha-256.
    private const string PlatformsCsv =
        "linux-x64-gnu|jscpd-linux-x64-gnu.tar.gz|jscpd|f2017a17de2a8d5708f8354c6e7223f82da3dc6489675bce543ba00d9d529468|9656bc09c9a537006735356798c2f4b78299f81e0d57431e7843b88622e74372" + "\n"
        + "linux-x64-musl|jscpd-linux-x64-musl.tar.gz|jscpd|226149bbf3e48df408005dd3222d5c42367f7cfef4c5788e4da9f4f6a5003b63|a2217c30cf91205ccabf7ed42509fcebcac44c2fc1d6c43fe4ef82ecf63c8f7c" + "\n"
        + "linux-arm64-gnu|jscpd-linux-arm64-gnu.tar.gz|jscpd|6f8ddab0aec0232d08a6aa0c36cddb435ddde2c24a447cc9afe603ac8556748c|ea943633332cbf9f14e966f4aa12964a4dfb27e74de7040df0e4303d13afb29f" + "\n"
        + "linux-arm64-musl|jscpd-linux-arm64-musl.tar.gz|jscpd|9a89b6c6a62d798759d2e94142e22bfcfdb6962dfca9b12b890a92d541c4069e|7227178e87816b8ad54ddb7df084db4c9487ebb34848ead2635b0da162232619" + "\n"
        + "osx-x64|jscpd-darwin-x64.tar.gz|jscpd|101a9b9e0d1a4ffea7b9ac86d91003745ef471f00a8a2a921353a65647b5d12f|da19d3a2de025f52e00550fc2437eb955ccfdc9aa4b3b2c24e7e1e77f86e5c06" + "\n"
        + "osx-arm64|jscpd-darwin-arm64.tar.gz|jscpd|48dedc0b8fa4f2900fc6ac8f06797e8eee7e36a8ab4f67f54b1ad25fd7ae103c|aaa9cd3cef9d1e1e7280e0f4f551b50de533d62f2ec7effb19a99bd6b58d3f7a" + "\n"
        + "win-x64|jscpd-windows-x64-msvc.tar.gz|jscpd.exe|69b3868a271a7f9c33c4dc0c82b861c290abc70cfb98ea59fba235a25776afe7|d6a514877c1e5c4ac647f4d2f0cb2321b0170d9b5eb088104e809b64020023a9" + "\n"
        + "win-arm64|jscpd-windows-arm64-msvc.tar.gz|jscpd.exe|d4c098cc3157f889748820ae6b926f0e577526957da53a57597b4f7f3cb4bdba|02a68936be7fc3b689318dce55e7120d13e13821375871fd5f5607e91b88bd77";

    private static readonly JscpdPlatform[] _platforms = ParsePlatforms(PlatformsCsv);

    internal static IReadOnlyList<JscpdPlatform> Platforms => _platforms;

    // Resolves the host platform (OS + arch + libc) to a pin row. Returns null when the host
    // is not in the table; the caller exits 2 with a hint on a manual install.
    public static JscpdPlatform? ResolvePlatform()
    {
        Architecture arch = RuntimeInformation.ProcessArchitecture;
        if (OperatingSystem.IsLinux())
        {
            string libc = DetectLinuxLibc();
            return Find(arch,
                libc is "musl" ? "linux-x64-musl" : "linux-x64-gnu",
                libc is "musl" ? "linux-arm64-musl" : "linux-arm64-gnu");
        }

        if (OperatingSystem.IsMacOS())
        {
            return Find(arch, "osx-x64", "osx-arm64");
        }

        return OperatingSystem.IsWindows() ? Find(arch, "win-x64", "win-arm64") : null;
    }

    // One switch on the host architecture: each OS layer passes the two IDs (x64 then
    // arm64). `Architecture` cases cover the supported arches; everything else returns
    // null. The three `ResolveX` helpers collapse into one so the OS layers don't
    // duplicate the switch.
    private static JscpdPlatform? Find(Architecture arch, string x64Id, string arm64Id)
    {
        return arch switch
        {
            Architecture.X64 => FindById(x64Id),
            Architecture.Arm64 => FindById(arm64Id),
            _ => null,
        };
    }

    public static string DownloadUrl(JscpdPlatform platform)
        => ReleaseBase + "/" + platform.Asset;

    private static JscpdPlatform? FindById(string id)
    {
        foreach (JscpdPlatform platform in _platforms)
        {
            if (string.Equals(platform.Id, id, StringComparison.Ordinal))
            {
                return platform;
            }
        }

        return null;
    }

    // glibc vs musl on Linux: musl when `/lib/ld-musl-*` exists, else glibc. The loader file
    // is the simplest, no-shell test (BusyBox / Void are musl; every glibc Linux has glibc's
    // loader at `/lib64/ld-linux-x86-64.so.2` or `/lib/ld-linux-aarch64.so.1`).
    private static string DetectLinuxLibc()
    {
        try
        {
            foreach (string path in Directory.EnumerateFiles("/lib", "ld-musl-*"))
            {
                if (!string.IsNullOrEmpty(path))
                {
                    return "musl";
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }

        return "glibc";
    }

    private static JscpdPlatform[] ParsePlatforms(string csv)
    {
        string[] rows = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        JscpdPlatform[] platforms = new JscpdPlatform[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            string[] fields = rows[i].Split('|');
            if (fields.Length is not 5)
            {
                throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"PlatformsCsv row {i + 1} ({rows[i]}) does not have exactly 5 fields (id | asset | executable | tarball sha-256 | executable sha-256)."));
            }

            platforms[i] = new JscpdPlatform(
                Id: fields[0],
                Asset: fields[1],
                Executable: fields[2],
                TarballSha256: fields[3],
                ExecutableSha256: fields[4]);
        }

        return platforms;
    }
}
