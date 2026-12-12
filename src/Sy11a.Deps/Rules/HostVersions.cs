using System.Globalization;

namespace Sy11a.Deps.Rules;

// The version arithmetic of the host rules (case 0011 R-060): the
// platform and the release metadata both write `X.Y.Z`, three
// non-negative integers and nothing else, so a prerelease (`-rc1`), a
// two-part version and any other form is not a number to compare —
// the gate never guesses a component a document did not state.
internal static class HostVersions
{
    // `X.Y.Z` as the host rules read it: exactly three parts, each
    // digits, no sign, no space, no suffix. `Version` carries what the
    // comparisons need: the major and the minor name the channel, and
    // the build holds the patch and, in hundreds, an SDK's band.
    public static bool TryParse(string text, out Version version)
    {
        string[] parts = text.Split('.');
        if (parts.Length is 3
            && Part(parts[0], out int major)
            && Part(parts[1], out int minor)
            && Part(parts[2], out int build))
        {
            version = new Version(major, minor, build);
            return true;
        }

        version = new Version(0, 0, 0);
        return false;
    }

    // One part: `NumberStyles.None` takes no sign and no whitespace,
    // so a part with either, an empty one, or one too long for an int
    // is not a version's number.
    private static bool Part(string text, out int value)
        => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    // The channel of a parsed version: its major and minor
    // (`10.0.106` is `10.0`), the key the catalog was asked for.
    public static string ChannelOf(Version version)
        => string.Create(CultureInfo.InvariantCulture, $"{version.Major}.{version.Minor}");

    // The feature band of a parsed SDK version: the patch's hundreds
    // (`10.0.106` is the `1xx` band) — a `2xx` SDK is another line and
    // never makes a `1xx` one behind.
    public static int BandOf(Version version)
        => version.Build / 100;
}
