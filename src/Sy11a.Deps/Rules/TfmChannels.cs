using System.Collections.Frozen;
using System.Globalization;

namespace Sy11a.Deps.Rules;

// The moniker arithmetic of the target-framework rules (case 0011
// R-062): a project file writes the frameworks it builds for as
// `net8.0`, `net8.0-windows` or `netcoreapp3.1`, and the channel
// each targets is the key the release metadata files its
// end-of-support date under. The reading is case-insensitive on the
// prefixes, the way MSBuild itself is, and ordinal beyond them; the
// digits are ASCII only, so a key with another digit would never
// answer the mirror's own ordinal lookup.
internal static class TfmChannels
{
    // One moniker's channel (plan ruling "Target frameworks without
    // a build"): `netX.Y` and `netX.Y-<platform>` (X >= 5) and
    // `netcoreappX.Y` target channel `X.Y`; `netstandardX.Y` and the
    // .NET Framework (`net20` through `net481`) target none — their
    // lifecycle is not one this gate dates. The shapes the gate
    // knows are the whole legal grammar (review 1.4, item 3): a
    // moniker in any other shape is unrecognised, and the caller
    // refuses it as SYV-TFM instead of guessing — the gate does not
    // answer for a declaration it cannot even name.
    public static TfmChannel ChannelOf(string moniker)
    {
        if (!moniker.StartsWith("net", StringComparison.OrdinalIgnoreCase))
        {
            return TfmChannel.Unrecognised;
        }

        string rest = moniker["net".Length..];
        if (rest.StartsWith("coreapp", StringComparison.OrdinalIgnoreCase))
        {
            return CoreApp(rest["coreapp".Length..]);
        }

        return rest.StartsWith("standard", StringComparison.OrdinalIgnoreCase)
            ? Standard(rest["standard".Length..])
            : Numbered(rest);
    }

    // `netcoreappX.Y`: the older name of the same channels, with X
    // of any size — the line never reached 5 under this name, so it
    // inherits no `X >= 5` rule — and no platform suffix of its own.
    private static TfmChannel CoreApp(string body)
        => TwoPart(body) is { } version ? Channel(version.Major, version.Minor) : TfmChannel.Unrecognised;

    // `netstandardX.Y`: no channel — the standard's lifecycle is not
    // one this gate dates — but the shape is still the grammar's:
    // two digit parts and nothing else.
    private static TfmChannel Standard(string body)
        => TwoPart(body) is { } ? TfmChannel.None : TfmChannel.Unrecognised;

    // The `net`-numbered shapes: `X.Y` with an optional `-platform`
    // and an optional platform version (X >= 5) name the channel,
    // the framework's own version alone names the .NET Framework.
    // The platform suffix — `-windows`, `-ios18.0`,
    // `-windows10.0.19041.0` — is dropped: the channel dates the
    // runtime, not the platform pack on top of it.
    private static TfmChannel Numbered(string rest)
    {
        int dot = rest.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0)
        {
            // `net` and the framework's version only (`net48`): the
            // .NET Framework, whose lifecycle is Windows' (plan
            // ruling "Target frameworks without a build") — no
            // channel, and no finding.
            return Framework(rest) ? TfmChannel.None : TfmChannel.Unrecognised;
        }

        string minorAndPlatform = rest[(dot + 1)..];
        int dash = minorAndPlatform.IndexOf('-', StringComparison.Ordinal);
        string minor = dash < 0 ? minorAndPlatform : minorAndPlatform[..dash];
        if (minor.Length is 0 || (dash >= 0 && !LegalPlatform(minorAndPlatform[(dash + 1)..])))
        {
            return TfmChannel.Unrecognised;
        }

        return Digits(rest[..dot], out int major) && Digits(minor, out int minorNumber) && major >= 5
            ? Channel(major, minorNumber)
            : TfmChannel.Unrecognised;
    }

    // The .NET Framework's own form (review 1.4, item 8): `net` and
    // the version's digits only — exactly one of the digit strings
    // below, the versions the framework shipped as monikers
    // (`net20` through `net481`), compared ordinally, so `net045`
    // is not `net45`. The list is exact, not a range over 20..481:
    // a number the band admits but no framework ever shipped —
    // `net100`, `net400` — and any other run of digits — `net5`,
    // `net1`, `net4811` — are shapes the grammar does not know,
    // refused as SYV-TFM rather than read as a framework no
    // Windows ever carried.
    private static bool Framework(string body)
        => _shippedFrameworkMonikers.Contains(body);

    // The .NET Framework versions Microsoft shipped as monikers,
    // as their digit strings, ordinal.
    private static readonly FrozenSet<string> _shippedFrameworkMonikers = new[]
    {
        "20", "35", "40", "403", "45", "451", "452",
        "46", "461", "462", "47", "471", "472", "48", "481",
    }.ToFrozenSet(StringComparer.Ordinal);

    // A `-platform` suffix, with the platform version that may
    // follow the name with no separator of its own: a name of
    // letters — `windows`, `ios`, `android` — then digits, and
    // dotted digits after them, no empty part and no trailing dot
    // (`ios18.0`, `windows10.0.19041.0`). The name is letters only,
    // so the digits after it are the version and nothing else.
    private static bool LegalPlatform(string suffix)
    {
        int at = 0;
        while (at < suffix.Length && char.IsAsciiLetter(suffix[at]))
        {
            at++;
        }

        return at > 0 && (at == suffix.Length || DottedDigits(suffix, at));
    }

    // Digits, then any number of `.digits`: a version part is never
    // empty and never ends on a dot.
    private static bool DottedDigits(string text, int from)
    {
        int at = from;
        while (true)
        {
            int digits = at;
            while (digits < text.Length && char.IsAsciiDigit(text[digits]))
            {
                digits++;
            }

            if (digits == at || (digits < text.Length && text[digits] != '.'))
            {
                return false;
            }

            if (digits == text.Length)
            {
                return true;
            }

            // Past the dot: the next part must bring digits of its own.
            at = digits + 1;
        }
    }

    // `X.Y` and nothing else: two digit parts — the shape
    // `netcoreappX.Y` and `netstandardX.Y` share, with no platform
    // and no third part. A null answer is a shape the grammar does
    // not know.
    private static (int Major, int Minor)? TwoPart(string body)
    {
        int dot = body.IndexOf('.', StringComparison.Ordinal);
        return dot > 0
            && dot < body.Length - 1
            && Digits(body[..dot], out int major)
            && Digits(body[(dot + 1)..], out int minor)
            ? (major, minor)
            : null;
    }

    // `X.Y` as the channel key: written from the parsed numbers,
    // invariant — the same text `HostVersions` derives the host's
    // channels by, so one channel answers both comparisons.
    private static TfmChannel Channel(int major, int minor)
        => new(string.Create(CultureInfo.InvariantCulture, $"{major}.{minor}"), Recognised: true);

    // ASCII digits only, at least one: `NumberStyles.None` takes no
    // sign and no whitespace, and the invariant parser takes no
    // digit outside the ASCII ten.
    private static bool Digits(string text, out int value)
    {
        if (text.Length > 0 && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed))
        {
            value = parsed;
            return true;
        }

        value = 0;
        return false;
    }
}
