using System.Buffers;
using System.Text;

namespace Sy11a.Lint.Cli.Profile;

// 0006 step 7 R-070: validate the workspace's BannedSymbols.txt before the
// inject loads it. The file's bytes are read once, decoded as UTF-8 (a BOM is
// allowed) and walked line by line; the first line that fails the rule is
// returned as a (lineNumber, reason) pair. Pure: bytes in, problem or null
// out. Kept in its own internal static class so the tests can exercise it
// without going through InjectFileWriter / a build.
internal static class BannedSymbolsFileValidator
{
    // The set of prefixes a documentation comment ID must start with (the
    // Roslyn DocumentationCommentId grammar: T for types, M for methods, F for
    // fields, P for properties, E for events, N for namespaces). Anything else
    // (a `//`-prefixed comment, a `<`-prefixed symbol, a missing prefix, or a
    // bare `M:` with no symbol after it) is a bad line.
    private static readonly string[] _idPrefixes =
    [
        "T:",
        "M:",
        "F:",
        "P:",
        "E:",
        "N:",
    ];

    // The "use X instead" reason when the message after the ';' is missing.
    private const string MissingMessageReason =
        "no message after ';' (R-070: each line says what to use instead)";

    // The "not a doc id" reason. The expected prefixes are listed verbatim so
    // the operator can spot a typo in the file at a glance.
    private const string BadIdReason =
        "not a documentation comment ID (expected T:, M:, F:, P:, E: or N:)";

    // Strict UTF-8 decoder (throws on invalid bytes). TryDecodeUtf8 walks
    // the bytes with System.Text.Rune.DecodeFromUtf8 so the first invalid
    // offset is observed directly - the offset a DecoderFallbackException
    // would carry is implementation-defined and not part of the contract;
    // the resulting 1-based line number is the one the operator sees in
    // an editor.
    private static readonly UTF8Encoding _strictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    // True when `bytes` is a valid BannedSymbols.txt (R-070): UTF-8, line by
    // line each non-blank, non-`//` line is `<doc id>;<message>`. The `out`
    // value is null on success; on failure it carries the 1-based line number
    // and a human-readable reason (the caller formats the BannedSymbols.txt
    // prefix into the SY-WORKSPACE message). Public so InternalsVisibleTo
    // tests can exercise the validator without going through
    // InjectFileWriter / a build.
    public static bool TryValidate(byte[] bytes, out Problem? problem)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        if (!TryDecodeUtf8(bytes, out string? text, out Problem? decodeProblem))
        {
            problem = decodeProblem;
            return false;
        }

        return TryValidateLines(text!, out problem);
    }

    // The validation result for one line: ok, or the named reason it failed
    // with. Used to keep TryValidateLines short (the MA0051 60-line cap).
    internal readonly record struct Problem(int LineNumber, string Reason);

    // UTF-8 decode step on its own so TryValidate stays under MA0051. Walks
    // the bytes with System.Text.Rune.DecodeFromUtf8 (skipping a leading
    // BOM); the first byte whose sequence is not Done is the invalid one,
    // and the reported line number is 1 + the count of line breaks before
    // that offset (LF, CRLF or bare CR each count as one - the same way
    // SplitLines counts them, so a CR-only file reports the line number
    // the operator would see in an editor).
    private static bool TryDecodeUtf8(byte[] bytes, out string? text, out Problem? problem)
    {
        int start = SkipBom(bytes);
        int offset = start;
        while (offset < bytes.Length)
        {
            OperationStatus status = Rune.DecodeFromUtf8(bytes.AsSpan(offset), out _, out int consumed);
            if (status is not OperationStatus.Done)
            {
                text = null;
                problem = new Problem(LineNumber: 1 + CountLineBreaksBefore(bytes, offset), Reason: "invalid UTF-8");
                return false;
            }

            offset += consumed;
        }

        text = _strictUtf8.GetString(bytes, start, bytes.Length - start);
        problem = null;
        return true;
    }

    // The leading UTF-8 BOM (EF BB BF) is skipped so both the validation walk
    // AND the success-path GetString start at the first user byte:
    // UTF8Encoding.GetString does not strip the BOM (it decodes EF BB BF to
    // U+FEFF), so the offset must be threaded through.
    private static int SkipBom(byte[] bytes)
    {
        return bytes.Length >= 3 && bytes[0] is 0xEF && bytes[1] is 0xBB && bytes[2] is 0xBF
            ? 3
            : 0;
    }

    private static int CountLineBreaksBefore(byte[] bytes, int upTo)
    {
        int count = 0;
        for (int i = 0; i < upTo; i++)
        {
            if (bytes[i] is 0x0D)
            {
                count++;
                if (i + 1 < upTo && bytes[i + 1] is 0x0A)
                {
                    i++;
                }
            }
            else if (bytes[i] is 0x0A)
            {
                count++;
            }
        }

        return count;
    }

    // Per-line validator. Walks the decoded text line by line and applies the
    // R-070 shape (id;message). Stops at the first bad line; the rest are not
    // checked (a workspace file with multiple bad lines gets one error naming
    // the first, the operator fixes it, the next run surfaces the next).
    private static bool TryValidateLines(string text, out Problem? problem)
    {
        problem = null;
        int lineNumber = 0;
        foreach (string line in SplitLines(text))
        {
            lineNumber++;

            string trimmed = line.Trim();
            if (IsSkippable(trimmed))
            {
                continue;
            }

            if (!TryValidateLine(line, lineNumber, out problem))
            {
                return false;
            }
        }

        return true;
    }

    // Blank lines (whitespace only) and `//` comments are the only lines the
    // validator skips; everything else must be the id/message pair. The
    // empty-trimmed check is `Length is 0` so an all-whitespace line is
    // treated as blank (matches BannedSymbols.txt readers' intent - an empty
    // line in the source is "no rule here").
    private static bool IsSkippable(string trimmed)
        => trimmed.Length is 0 || trimmed.StartsWith("//", StringComparison.Ordinal);

    // One non-skippable line: must be `<doc-id>;<message>`. The split is on
    // the FIRST ';' only (Roslyn's BannedSymbols.txt reader does the same -
    // a ';' inside the message is preserved verbatim). Returns false on any
    // failure with the appropriate reason; the caller formats the line
    // number into the SY-WORKSPACE message.
    private static bool TryValidateLine(string line, int lineNumber, out Problem? problem)
    {
        int sepIndex = line.IndexOf(';', StringComparison.Ordinal);
        if (sepIndex < 0)
        {
            problem = new Problem(lineNumber, MissingMessageReason);
            return false;
        }

        string idPart = line[..sepIndex].Trim();
        string messagePart = line[(sepIndex + 1)..].Trim();

        if (messagePart.Length is 0)
        {
            problem = new Problem(lineNumber, MissingMessageReason);
            return false;
        }

        // The id must be a documentation comment id: starts with one of
        // the six prefixes AND has at least one character of symbol text
        // after the prefix. A bare `M:` (or a misspelled `X:`) fails the
        // second check.
        if (!HasValidPrefix(idPart) || idPart.Length <= 2)
        {
            problem = new Problem(lineNumber, BadIdReason);
            return false;
        }

        problem = null;
        return true;
    }

    private static bool HasValidPrefix(string id)
    {
        foreach (string prefix in _idPrefixes)
        {
            if (id.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // Line splitter that keeps physical lines (LF, CRLF or CR) separate so
    // the validator can count 1-based line numbers the way the operator sees
    // them in an editor. A trailing newline still produces a zero-length
    // "line", which the validator's blank-line check drops. The terminator
    // is intentionally discarded: the bytes-on-disk form is preserved by the
    // caller (the copy is written verbatim, byte-for-byte), so the only thing
    // the validator cares about is the per-line string.
    private static IEnumerable<string> SplitLines(string text)
    {
        if (text.Length is 0)
        {
            yield return string.Empty;
            yield break;
        }

        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\n')
            {
                yield return text[start..i].TrimEnd('\r');
                start = i + 1;
            }
            else if (c == '\r')
            {
                (int nextStart, int skip) = NextLineStartAfterCarriageReturn(text, i);
                yield return text[start..i].TrimEnd('\r');
                start = nextStart;
                i += skip;
            }
        }

        if (start >= text.Length)
        {
            yield break;
        }

        yield return text[start..].TrimEnd('\r');
    }

    // The CRLF (`\r\n`) and bare-CR cases differ only in how many characters
    // the new line consumes: CRLF is two (so the loop's `i++` must skip one
    // more), bare CR is one. Returns the next `start` index and the extra
    // skip count the for-loop must apply, so the splitter stays flat
    // (RCS1208).
    private static (int NextStart, int ExtraSkip) NextLineStartAfterCarriageReturn(string text, int i)
    {
        if (i + 1 < text.Length && text[i + 1] == '\n')
        {
            return (i + 2, 1);
        }

        return (i + 1, 0);
    }
}