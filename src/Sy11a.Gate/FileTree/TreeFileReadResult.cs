namespace Sy11a.Gate.FileTree;

// The answer of the link-safe read of the tree (TreeFileRead): the bytes,
// or why there are none. The caller words the refusal in its own report;
// `Detail` carries what the read itself knows — the link's path for a
// link, the kind's word for a file that is not a regular one, the
// kernel's wording for an unreadable file, the limitation for a host the
// read cannot run on — and is empty for the other kinds.
public sealed record TreeFileReadResult(TreeFileReadKind Kind, ReadOnlyMemory<byte> Bytes, string Detail)
{
    internal static TreeFileReadResult Read(ReadOnlyMemory<byte> bytes) => new(TreeFileReadKind.Read, bytes, string.Empty);

    internal static TreeFileReadResult Gone() => new(TreeFileReadKind.Gone, ReadOnlyMemory<byte>.Empty, string.Empty);

    internal static TreeFileReadResult Link(string path) => new(TreeFileReadKind.Link, ReadOnlyMemory<byte>.Empty, path);

    internal static TreeFileReadResult NotRegular(string kindWord) => new(TreeFileReadKind.NotRegular, ReadOnlyMemory<byte>.Empty, kindWord);

    internal static TreeFileReadResult SecondName() => new(TreeFileReadKind.SecondName, ReadOnlyMemory<byte>.Empty, string.Empty);

    internal static TreeFileReadResult TooLarge() => new(TreeFileReadKind.TooLarge, ReadOnlyMemory<byte>.Empty, string.Empty);

    internal static TreeFileReadResult Changed() => new(TreeFileReadKind.Changed, ReadOnlyMemory<byte>.Empty, string.Empty);

    internal static TreeFileReadResult Unreadable(string reason) => new(TreeFileReadKind.Unreadable, ReadOnlyMemory<byte>.Empty, reason);

    internal static TreeFileReadResult Unsupported(string limitation) => new(TreeFileReadKind.Unsupported, ReadOnlyMemory<byte>.Empty, limitation);

    internal static TreeFileReadResult OutsideRoot(string root) => new(TreeFileReadKind.OutsideRoot, ReadOnlyMemory<byte>.Empty, root);

    // The read bytes as UTF-8 text, the UTF-8 BOM taken off and reported,
    // so a caller that writes the file back can put the BOM back (the
    // operator-invoked rewrites of Lint's bump and Arch's debt, #1220).
    public (string Text, bool HasUtf8Bom) Utf8Text()
    {
        ReadOnlySpan<byte> bytes = Bytes.Span;
        bool hasBom = bytes.Length >= 3 && bytes[0] is 0xEF && bytes[1] is 0xBB && bytes[2] is 0xBF;
        return (System.Text.Encoding.UTF8.GetString(hasBom ? bytes[3..] : bytes), hasBom);
    }

    // Why a read that did not answer bytes refused, in one plain clause
    // for a caller with no wording of its own (an operator-invoked
    // command's one stderr line, #1220): `cap` is the bound the caller
    // passed. Empty for a read file.
    public string RefusalReason(long cap)
    {
        return Kind switch
        {
            TreeFileReadKind.Read => string.Empty,
            TreeFileReadKind.Gone => "it is not there",
            TreeFileReadKind.Link => $"{Detail} is a symbolic link, and the read does not follow it",
            TreeFileReadKind.NotRegular => $"it is {Detail}, not a regular file",
            TreeFileReadKind.SecondName => "it has more than one hard link",
            TreeFileReadKind.TooLarge => $"it is past the {cap.ToString(System.Globalization.CultureInfo.InvariantCulture)}-byte bound of the read",
            TreeFileReadKind.Changed => "it changed between its check and its open",
            TreeFileReadKind.OutsideRoot => $"it is not spelled below the tree {Detail} the read is bounded to",
            _ => Detail,
        };
    }
}
