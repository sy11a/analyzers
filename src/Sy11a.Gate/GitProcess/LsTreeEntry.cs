using System.Globalization;

namespace Sy11a.Gate.GitProcess;

// The parser of one `git ls-tree` entry, in the two forms the gate
// reads: the plain form `<mode> SP <type> SP <object> TAB <path>`
// (GitChanges' read at a ref) and the long form of `ls-tree -l`
// (GitObjects' listing), `<mode> SP <type> SP <oid> SP <size> TAB
// <path>`, where the size is right-aligned after one or more spaces
// and `-` names an entry that has none (a tree, a submodule). The
// fields before the tab are fixed-format in both, so a path that holds
// a tab does not disturb the parse, because the tab that ends the
// fixed fields comes before the path.
// A line that does not have the shape asked for, an entry for another
// path, or a type a tree does not hold is not understood: Unknown or a
// false answer, and the caller fails closed.
internal static class LsTreeEntry
{
    internal static LsTreeType ReadType(string entry, string path)
    {
        int modeEnd = entry.IndexOf(' ', StringComparison.Ordinal);
        if (modeEnd < 1)
        {
            return LsTreeType.Unknown;
        }

        int typeEnd = entry.IndexOf(' ', modeEnd + 1, StringComparison.Ordinal);
        if (typeEnd < 0)
        {
            return LsTreeType.Unknown;
        }

        int objectEnd = entry.IndexOf('\t', typeEnd + 1, StringComparison.Ordinal);
        if (objectEnd < 1 || objectEnd == typeEnd + 1)
        {
            return LsTreeType.Unknown;
        }

        if (!IsHex(entry[..modeEnd]) || !IsHex(entry[(typeEnd + 1)..objectEnd]))
        {
            return LsTreeType.Unknown;
        }

        // The path of the entry, compared with the path that was asked
        // for: an entry for another path is not the entry of this path.
        // The path is compared as git prints it, so a caller passes a path
        // in git's form - as every caller does, a path git printed - and a
        // path that is not canonical, such as `./src`, fails closed.
        if (!string.Equals(entry[(objectEnd + 1)..], path, StringComparison.Ordinal))
        {
            return LsTreeType.Unknown;
        }

        return TypeOf(entry[(modeEnd + 1)..typeEnd]);
    }

    // The fields of one long (`-l`) entry, as `ls-tree -z` prints it:
    // the mode octal, the type, the object id, the size in bytes - null
    // when git prints `-`, which no blob ever gets - and the raw path.
    internal readonly record struct LsTreeFields(
        string Mode,
        LsTreeType Type,
        string Oid,
        long? Size,
        string Path);

    // One long-form entry `<mode> SP <type> SP <oid> SP+ <size or ->
    // TAB <path>`: the mode must be exactly six octal digits, the oid a
    // full 40- or 64-hex-digit id, the type one of the three a tree
    // holds, the size `-` or decimal digits a long holds, and the path
    // after the tab non-empty (n3: the mode and the oid have the one
    // shape git prints, so an entry's fields always have the shape they
    // claim). Anything else is not understood: false, and the caller
    // fails closed on the whole listing, never skipping the entry.
    internal static bool TryReadLong(string entry, out LsTreeFields fields)
    {
        fields = default;
        int modeEnd = entry.IndexOf(' ', StringComparison.Ordinal);
        if (modeEnd < 1)
        {
            return false;
        }

        int typeEnd = entry.IndexOf(' ', modeEnd + 1, StringComparison.Ordinal);
        if (typeEnd < 0)
        {
            return false;
        }

        int oidEnd = entry.IndexOf(' ', typeEnd + 1, StringComparison.Ordinal);
        if (oidEnd < 0)
        {
            return false;
        }

        int pathStart = entry.IndexOf('\t', oidEnd + 1, StringComparison.Ordinal);
        if (pathStart < 0)
        {
            return false;
        }

        string mode = entry[..modeEnd];
        string oid = entry[(typeEnd + 1)..oidEnd];
        LsTreeType type = TypeOf(entry[(modeEnd + 1)..typeEnd]);
        string path = entry[(pathStart + 1)..];
        if (!IsMode(mode) || !IsOid(oid) || type is LsTreeType.Unknown || path.Length is 0)
        {
            return false;
        }

        // The size is right-aligned by git behind one or more spaces;
        // the padding goes, the field stays.
        if (!TryReadSize(entry[(oidEnd + 1)..pathStart].TrimStart(' '), out long? size))
        {
            return false;
        }

        fields = new LsTreeFields(mode, type, oid, size, path);
        return true;
    }

    // The size field of a long entry: `-` - no size, a tree or a
    // submodule carries none - or decimal digits a long holds. A value
    // past long.MaxValue does not parse: the entry is not understood
    // and the caller fails closed.
    private static bool TryReadSize(string text, out long? size)
    {
        size = null;
        if (text is "-")
        {
            return true;
        }

        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value))
        {
            return false;
        }

        size = value;
        return true;
    }

    private static LsTreeType TypeOf(string type)
    {
        return type switch
        {
            "blob" => LsTreeType.Blob,
            "tree" => LsTreeType.Tree,
            "commit" => LsTreeType.Commit,
            _ => LsTreeType.Unknown,
        };
    }

    // A full object id as git prints one: 40 or 64 ASCII lowercase hex
    // digits - the only two lengths git prints, in the only case it
    // prints them. A string of this shape cannot look like a git
    // option, so what passes here is safe to hand git as an argument.
    internal static bool IsOid(string text)
    {
        return text.Length is 40 or 64
            && text.All(static c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));
    }

    // A tree entry's mode as git prints it: exactly six octal digits
    // (100644, 100755, 120000, 160000, 040000) - anything else is not a
    // mode git writes.
    private static bool IsMode(string text)
    {
        return text.Length is 6
            && text.All(static c => c is >= '0' and <= '7');
    }

    // Whether the text is a hexadecimal number: the object id of an entry
    // is hexadecimal and its mode is octal, and every octal digit is also
    // a hex digit, so one check takes both.
    private static bool IsHex(string text)
    {
        foreach (char c in text)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }

        return text.Length > 0;
    }
}
