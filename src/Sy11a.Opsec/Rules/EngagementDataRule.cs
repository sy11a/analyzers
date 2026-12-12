using System.Net;
using System.Net.Sockets;
using Sy11a.Gate;

namespace Sy11a.Opsec.Rules;

// SYO0003: engagement data in scanned content (case 0013 R-022 to R-024). The shipped
// rule file names the candidate patterns - the IPv4 dotted quad, the IPv6 token, the
// email - and the classification is this code, so the shared file stays plain data: an
// address is a finding only when it is public (the reserved ranges and the documentation
// domains are the tables below), honestly written (no leading zeros), its own token (not
// inside a longer dotted or alphanumeric run) and not the tail of a version word; an
// IPv6 candidate must be an address IPAddress.TryParse accepts, inside 2000::/3 and
// outside 2001:db8::/32 - the colons around one are the address's own punctuation, and a
// candidate that is none of that still holds a public address its greedy match swallowed
// ("a:b:2345:6789::abcd") or that a word before it rejects ("src:2a00:..."), so it is
// classified again from every group start inside it; an
// email must sit on a domain outside the reserved documentation domains. Text lines only
// (R-023); a finding names the kind and the shape id ("public IPv4 address shape
// (ipv4-public)") and never the matched text; the path itself is scanned too (R-004).
internal sealed class EngagementDataRule : IOpsecRule
{
    private const string RuleId = "SYO0003";

    // The shape ids this rule classifies (R-022): the loader's file may hold any id, and a
    // shape with no classifier is a refused file (SYO-RULES), never a shape that runs and
    // never fires.
    private const string Ipv4Id = "ipv4-public";

    private const string Ipv6Id = "ipv6-public";

    private const string EmailId = "email-address";

    // The reserved IPv4 blocks of R-022: a dotted quad inside one of them is documentation
    // or infrastructure, not engagement data.
    private static readonly (uint Network, int Prefix)[] _reservedIpv4 =
    [
        (0x00000000u, 8), (0x0A000000u, 8), (0x64400000u, 10), (0x7F000000u, 8),
        (0xA9FE0000u, 16), (0xAC100000u, 12), (0xC0000000u, 24), (0xC0000200u, 24),
        (0xC0586300u, 24), (0xC0A80000u, 16), (0xC6120000u, 15), (0xC6336400u, 24),
        (0xCB007100u, 24), (0xE0000000u, 4), (0xF0000000u, 4),
    ];

    // The reserved email domains of R-022 (amended 2026-11-17): the documentation domains
    // with every subdomain of theirs, and localhost, against the lower-cased domain of the
    // candidate.
    private static readonly string[] _reservedEmailDomains = ["example.com", "example.org", "example.net", "localhost"];

    private static readonly string[] _reservedEmailSuffixes = [".example", ".test", ".invalid", ".localhost", "users.noreply.github.com"];

    // The scaled-asset image extensions of R-022 (amended 2026-11-17): a domain of exactly
    // "<digits>x.<ext>" with one of these extensions, read case-insensitively, names a
    // scaled file, not a mailbox.
    private static readonly string[] _assetScaleExtensions =
    [
        "png", "jpg", "jpeg", "gif", "webp", "avif", "svg", "ico", "bmp", "tif", "tiff",
    ];

    private readonly IReadOnlyList<OpsecShape> _shapes;

    // The longest text an IPv6 address is spelled in - eight groups of four hex digits
    // and seven colons - with room for the colons a greedy candidate swallows past its
    // end and the trim strips again.
    private const int MaxIpv6Text = 45;

    public EngagementDataRule(IReadOnlyList<OpsecShape> shapes)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        foreach (OpsecShape shape in shapes)
        {
            if (shape.Id is not (Ipv4Id or Ipv6Id or EmailId))
            {
                throw new InvalidDataException("opsec-rules.json: the shape '" + shape.Id + "' names no engagement classifier of " + RuleId + ".");
            }
        }

        _shapes = shapes;
    }

    public RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "engagement data in tracked content",
        FullDescription: "The text of a scanned file holds engagement data: a public IPv4 or IPv6 address, or an email address outside the reserved documentation domains. Reserved ranges, leading zeros, version strings and the reserved domains are not findings. The finding names the kind and the shape id only; the address, the email and the matched text are never printed.",
        HelpUri: null,
        Why: "a public address or a real email in tracked content ties the repository to one engagement and its people (case 0013, decision 0015)",
        Do: "replace the address or the email with a documentation value (the reserved ranges and domains of R-022), or route it through the operator's cover procedure",
        Not: "do not write a real address or email where a documentation one reads: SYO0003 exempts only through an opsec.allowPaths entry that names it (case 0013 R-031)");

    public bool IsExemptFor(ScannedFile file, PathExemptions exemptions)
        => RuleFindings.ExemptFor(file, exemptions, RuleId);

    public void Check(ScannedFile file, ICollection<Finding> findings)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(findings);

        // The findings of this file, deduplicated before they reach the caller: one
        // finding per (file, line, column, message).
        List<Finding> found = [];

        // The path itself (R-004): a hit is a finding at line 1, column 1 of the masked
        // path, whatever the blob is (R-023) - the path's candidates classified exactly
        // like a line of content (R-022: a version directory or a documentation address
        // in a path is no finding).
        foreach ((OpsecShape shape, int _, int _) in Classified(file.Path, _shapes))
        {
            found.Add(RuleFindings.ShapeFinding(RuleId, file, line: 1, column: 1, shape));
        }

        // The content, text lines only (R-023).
        if (file.Text is { } text)
        {
            foreach ((int number, string line) in ShapeScan.Lines(text))
            {
                foreach ((OpsecShape shape, int start, int _) in Classified(line, _shapes))
                {
                    found.Add(RuleFindings.ShapeFinding(RuleId, file, number, start + 1, shape));
                }
            }
        }

        RuleFindings.EmitDeduplicated(findings, found);
    }

    // The classified candidates of one text (R-022): every raw candidate the classifiers
    // below keep, with the span of what was classified - from the start of the classified
    // text to the end of the candidate it came out of. The content lines and the path
    // itself (R-004) read the one list, so a path is classified exactly like a line, and
    // the mask of a shown path (ProtectedText, R-013) masks the span the rule found.
    public static IEnumerable<(OpsecShape Shape, int Start, int End)> Classified(string text, IReadOnlyList<OpsecShape> shapes)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(shapes);
        return WalkClassified(text, shapes);
    }

    private static IEnumerable<(OpsecShape Shape, int Start, int End)> WalkClassified(string text, IReadOnlyList<OpsecShape> shapes)
    {
        foreach ((OpsecShape shape, int index, int length) in ShapeScan.Candidates(text, shapes))
        {
            if (IsFinding(shape, text, index, length, out int start, out int end))
            {
                yield return (shape, start, end);
            }
        }
    }

    // The classification of one candidate (R-022): the shape's id names the classifier,
    // and the constructor has refused any id this rule cannot classify. The finding's
    // column is the start of what was classified - the candidate's own start, or the
    // group a public IPv6 address was found at inside it - and the span runs from that
    // start to the end of the classified text.
    private static bool IsFinding(OpsecShape shape, string line, int index, int length, out int start, out int end)
    {
        string value = line.AsSpan(index, length).ToString();
        start = index;
        end = index + length;
        return shape.Id switch
        {
            Ipv4Id => IsPublicIpv4(line, index, length, value),
            Ipv6Id => IsPublicIpv6(line, index, length, out start, out end),
            EmailId => IsEmailOutsideReservedDomains(value),
            _ => throw new InvalidOperationException("the engagement classifier of a shape the constructor refused"),
        };
    }

    // A public IPv4 address (R-022): its own token in the line, not the tail of a
    // version word, four octets 0-255 without leading zeros, and outside every reserved
    // block of the table.
    private static bool IsPublicIpv4(string line, int index, int length, string value)
    {
        return !TouchingRun(line, index, length)
            && !AfterVersionWord(line, index)
            && TryReadOctets(value, out uint address)
            && !IsReservedIpv4(address);
    }

    // A public IPv6 address (R-022): its own token in the line - no letter or dotted run
    // touches it, while the colons around it are the address's own punctuation, so a
    // public address glued to extra colons still stands - and an address
    // IPAddress.TryParse accepts as IPv6, inside 2000::/3 and outside 2001:db8::/32.
    // A candidate that is none of that - an address the parse refuses, or a token the
    // line's text fuses into a longer run, which a key ending in a hex letter spells
    // before its colon ("src:2a00:1450:4001:82a::200e": the leftmost candidate starts
    // at the "c") - still holds a public address its greedy match swallowed, so it is
    // classified again from every group start inside it: the resume one character on,
    // that a sub-candidate is still classified by, read once instead of per position
    // (R-022: a rejected candidate does not hide an address inside it). A sub-span is
    // judged on its own right edge - an address that runs into a word there
    // ("id:2a00::1z") is still no finding - and the span answered is the address's own
    // text, trimmed of the colons around it.
    private static bool IsPublicIpv6(string line, int index, int length, out int start, out int end)
    {
        start = index;
        end = index + length;
        (int trimmed, int _) = TrimmedColons(line, index, index + length);
        if (!TouchingRun(line, index, length) && IsPublicIpv6From(line, trimmed, out start, out end))
        {
            return true;
        }

        for (int group = trimmed + 1; group < index + length; group++)
        {
            if (line[group - 1] is ':' && IsHexDigit(line[group])
                && IsPublicIpv6From(line, group, out start, out end)
                && !TouchingRun(line, start, end - start))
            {
                return true;
            }
        }

        return false;
    }

    // Whether a public IPv6 address begins at a group start of the candidate: the
    // hex-and-colon text from there - one address is at most eight groups of four hex
    // digits and seven colons, and the bound leaves room for the lone colons the trim
    // below strips - trimmed of those colons at its edges, is an address
    // IPAddress.TryParse accepts as IPv6 inside 2000::/3 and outside 2001:db8::/32.
    // The span answered is the trimmed text the parse accepted.
    private static bool IsPublicIpv6From(string line, int group, out int start, out int end)
    {
        int stop = group;
        while (stop < line.Length && stop - group < MaxIpv6Text && (IsHexDigit(line[stop]) || line[stop] is ':'))
        {
            stop++;
        }

        (start, end) = TrimmedColons(line, group, stop);
        if (!IPAddress.TryParse(line.AsSpan(start, end - start), out IPAddress? parsed)
            || parsed.AddressFamily is not AddressFamily.InterNetworkV6)
        {
            return false;
        }

        byte[] bytes = parsed.GetAddressBytes();
        return bytes.Length is 16
            && bytes[0] is >= 0x20 and <= 0x3F
            && !(bytes[0] is 0x20 && bytes[1] is 0x01 && bytes[2] is 0x0D && bytes[3] is 0xB8);
    }

    // The span with the colons a greedy candidate swallows at its edges trimmed: a lone
    // ':' goes, a '::' stays - it is the compression marker an address itself begins or
    // ends with.
    private static (int Start, int End) TrimmedColons(string line, int start, int end)
    {
        while (start + 1 < end && line[start] is ':' && line[start + 1] is not ':')
        {
            start++;
        }

        while (end - 1 > start && line[end - 1] is ':' && line[end - 2] is not ':')
        {
            end--;
        }

        return (start, end);
    }

    // An email address outside the reserved domains (R-022): a local part, an @, and a
    // domain of non-empty labels whose last label is the letters-only top-level domain;
    // a sentence's trailing dot is trimmed before the domain is read. A domain of exactly
    // two labels "<digits>x.<ext>" (R-022, amended 2026-11-17) where <ext> is a
    // scaled-asset image extension ("logo@2x.png", "icon@3x.webp") names a scaled file,
    // not a mailbox.
    private static bool IsEmailOutsideReservedDomains(string value)
    {
        int at = value.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at == value.Length - 1)
        {
            return false;
        }

        string domain = value[(at + 1)..].TrimEnd('.');
        string[] labels = domain.Split('.');
        if (labels.Length < 2)
        {
            return false;
        }

        foreach (string label in labels)
        {
            if (label.Length is 0 || label[0] is '-' || label[^1] is '-')
            {
                return false;
            }
        }

        if (labels.Length is 2 && IsAssetScaleLabel(labels[0]) && IsAssetScaleExtension(labels[1]))
        {
            return false;
        }

        string tld = labels[^1];
        if (tld.Length < 2 || !tld.All(static c => IsAsciiLetter(c)))
        {
            return false;
        }

        string lowered = domain.ToLowerInvariant();
        return !ReservedEmailDomain(lowered) && !ReservedEmailSuffix(lowered);
    }

    // Whether a label is an asset scale name: one or more digits and a closing 'x' or 'X'
    // ("2x", "3X", "10x") - the retina suffix a scaled asset carries in its file name.
    private static bool IsAssetScaleLabel(string label)
        => label.Length >= 2 && label[^1] is 'x' or 'X' && label[..^1].All(static c => c is >= '0' and <= '9');

    // Whether a label is a scaled-asset image extension: one of the table's extensions,
    // spelled in any case, as the "<ext>" of "<digits>x.<ext>".
    private static bool IsAssetScaleExtension(string label)
    {
        string lowered = label.ToLowerInvariant();
        foreach (string extension in _assetScaleExtensions)
        {
            if (string.Equals(lowered, extension, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ReservedEmailDomain(string loweredDomain)
    {
        foreach (string reserved in _reservedEmailDomains)
        {
            if (string.Equals(loweredDomain, reserved, StringComparison.Ordinal)
                || loweredDomain.EndsWith("." + reserved, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ReservedEmailSuffix(string loweredDomain)
    {
        foreach (string reserved in _reservedEmailSuffixes)
        {
            if (loweredDomain.EndsWith(reserved, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // Four octets 0-255 without leading zeros (R-022), as the 32-bit address the reserved
    // table reads.
    private static bool TryReadOctets(string value, out uint address)
    {
        address = 0;
        string[] octets = value.Split('.');
        if (octets.Length is not 4)
        {
            return false;
        }

        foreach (string octet in octets)
        {
            if (octet.Length is 0 or > 3 || (octet.Length > 1 && octet[0] is '0'))
            {
                return false;
            }

            int parsed = 0;
            foreach (char c in octet)
            {
                if (c is < '0' or > '9')
                {
                    return false;
                }

                parsed = (parsed * 10) + (c - '0');
            }

            if (parsed > 255)
            {
                return false;
            }

            address = (address << 8) | (uint)parsed;
        }

        return true;
    }

    private static bool IsReservedIpv4(uint address)
    {
        foreach ((uint network, int prefix) in _reservedIpv4)
        {
            uint mask = prefix is 0 ? 0 : uint.MaxValue << (32 - prefix);
            if ((address & mask) == network)
            {
                return true;
            }
        }

        return false;
    }

    // Whether the candidate at [index, index + length) touches the text around it so it
    // is part of a longer run (R-022): a letter or digit directly before or after (an
    // alphanumeric run, "x8.8.8.8"), or a '.' that itself touches the run on its other
    // side (a dotted run, "1.2.3.4.5"). A sentence's trailing dot, with nothing
    // token-shaped after it, is punctuation, not a run. A ':' counts as neither: the
    // colons around an IPv6 candidate are the address's own punctuation, so an address
    // glued to extra ones is still judged on its own.
    private static bool TouchingRun(string line, int index, int length)
    {
        char? before = index > 0 ? line[index - 1] : null;
        if (FusesWithRun(before) || (before is '.' && index >= 2 && ContinuesRun(line[index - 2])))
        {
            return true;
        }

        int after = index + length;
        char? next = after < line.Length ? line[after] : null;
        return FusesWithRun(next) || (next is '.' && after + 1 < line.Length && ContinuesRun(line[after + 1]));
    }

    // Whether a character directly beside a candidate fuses it into a longer run.
    private static bool FusesWithRun(char? c)
        => c is { } value && IsAsciiLetterOrDigit(value);

    // Whether the candidate is directly after a version word (R-022, amended 2026-11-17):
    // a lone v or V, or an identifier ending in "version" (any case: "version", "Version",
    // "newVersion", "oldVersion", "assemblyVersion"), plus at most three characters of
    // '=', ':', '"', '\'' and space - the "1.2.3.4" of "newVersion = \"1.2.3.4\"" is a
    // version, not an address. The identifier must stand alone - the 'v' a letter or digit
    // sits behind ("srv 1.2.3.4") is a word's tail, not a version word.
    private static bool AfterVersionWord(string line, int index)
    {
        int end = index;
        for (int taken = 0; taken < 3 && end > 0 && line[end - 1] is '=' or ':' or '"' or '\'' or ' '; taken++)
        {
            end--;
        }

        if (end >= 1 && line[end - 1] is 'v' or 'V' && (end is 1 || !IsIdentifierChar(line[end - 2])))
        {
            return true;
        }

        int start = end;
        while (start > 0 && IsIdentifierChar(line[start - 1]))
        {
            start--;
        }

        return end - start >= 7
            && line.AsSpan(end - 7, 7).Equals("version", StringComparison.OrdinalIgnoreCase);
    }

    // The characters an identifier is written with (the word characters of the run checks).
    private static bool IsIdentifierChar(char c)
        => IsAsciiLetterOrDigit(c) || c is '_';

    // The characters a dotted or alphanumeric run continues with.
    private static bool ContinuesRun(char c)
        => IsAsciiLetterOrDigit(c) || c is '.';

    private static bool IsAsciiLetterOrDigit(char c)
        => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9');

    // The hex digits an IPv6 group is written with.
    private static bool IsHexDigit(char c)
        => c is (>= '0' and <= '9') or (>= 'A' and <= 'F') or (>= 'a' and <= 'f');

    private static bool IsAsciiLetter(char c)
        => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z');
}
