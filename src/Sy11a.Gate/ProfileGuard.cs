using System.Globalization;

namespace Sy11a.Gate;

// Guard for the package profile's `profile.globalconfig` (0006 step 4
// R-042): parses the file and refuses every line that lowers a quality
// rule, names an unknown rule, sets an option the profile-option list
// does not allow, or carries a structural defect (a section header, a
// duplicate key, a missing reason). `Check` is the only public entry;
// the rest are small helpers, one rule at a time, so the per-line case
// in `ClassifyLine` stays a flat cascade of named predicates.
public static class ProfileGuard
{
    // Prefix and suffix of an editorconfig severity line. Both are matched
    // ordinal-ignore-case, because globalconfig is the case-insensitive
    // editorconfig dialect; the `<id>` middle is taken as the file wrote
    // it, since the kinds dictionary compares case-sensitively.
    private const string SeverityLinePrefix = "dotnet_diagnostic.";
    private const string SeverityLineSuffix = ".severity";
    private const string BulkSeverityPrefix = "dotnet_analyzer_diagnostic.";
    private const string DotnetIsGlobalKey = "is_global";
    private const string DotnetGlobalLevelKey = "global_level";

    // One leading U+FEFF (byte-order mark) is stripped here; a profile
    // file that carries one is the only kind that can carry any, and only
    // at column zero (Roslyn rejects a BOM in the middle of a file as an
    // invalid character, which would drop the third (BOM) line of the
    // overlay and silently lose a profile option). Anything more is left
    // for `Check` to refuse as a stray control character. The text
    // returned is what `Check`, `Severities`, and `ProfileOverlayWriter`
    // all key off, so a single helper keeps the three paths in lockstep.
    public static string StripBom(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            return text[1..];
        }

        return text;
    }

    // `Check` is called once per profile; every refusal is collected in
    // line order, so the caller can surface the list verbatim without
    // re-sorting. `policySeverityOf` is the production policy's own
    // lookup: the EFFECTIVE severity of a rule (an explicit
    // `dotnet_diagnostic.<id>.severity` line if one is present, else the
    // bulk `dotnet_analyzer_diagnostic.severity`), never the test-project
    // file's severity and never a demoted copy the inject (30) wrote
    // for unchanged files. `null` means the production policy carries no
    // severity for that id (a profile cannot set a quality rule whose
    // severity the production policy does not name).
    public static IReadOnlyList<ProfileGuardRefusal> Check(
        string text,
        RuleKinds kinds,
        ProfileOptions options,
        Func<string, string?> policySeverityOf)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(policySeverityOf);

        // Roslyn's `SourceText` breaks lines on `\r\n`, a lone `\r`, a lone
        // `\n`, U+0085, U+2028 and U+2029. A profile whose file uses any
        // other line break, a stray C0 control below U+0020 (except `\n`),
        // U+007F, the C1 controls U+0080-U+009F, a stray U+FEFF, or a
        // U+200B would split in the build's hands but on a different
        // boundary than the guard sees: a line hidden behind a lone `\r`
        // or a U+2028 inside a comment would pass `ClassifyLine` and
        // reach the build untouched. The caller is expected to decode
        // the file as strict UTF-8 (`new UTF8Encoding(false,
        // throwOnInvalidBytes: true)`), so a stray BOM here is the only
        // byte-order mark we tolerate and only at column zero. One
        // refusal on the line where the offender sits, then no further
        // checks: a profile that smuggles a forbidden character cannot
        // be patched by the gate.
        text = StripBom(text);

        if (TryFindForbiddenCharacter(text, out int offendingIndex, out int offendingCodePoint))
        {
            // One '\n' before the offender is the line break that put
            // it on its line; +1 turns the count into the 1-based line
            // number `ProfileGuardRefusal.Line` carries. The text was
            // already split on '\n' for the line-by-line pass below,
            // but a second split would re-allocate every piece for
            // every refusal; counting in the existing span keeps the
            // probe O(n) and zero-allocation.
            int offendingLine = text.AsSpan(0, offendingIndex).Count('\n') + 1;

            return [new ProfileGuardRefusal(offendingLine, "control or line-break character U+" + offendingCodePoint.ToString("X4", CultureInfo.InvariantCulture) + " is not allowed in a profile")];
        }

        string[] lines = SplitLines(text);
        Dictionary<string, int> seenKeys = [with(StringComparer.OrdinalIgnoreCase)];
        List<ProfileGuardRefusal> refusals = [];
        for (int i = 0; i < lines.Length; i++)
        {
            ProfileGuardRefusal? refusal = ClassifyLine(lines, i, kinds, options, policySeverityOf, seenKeys);
            if (refusal is not null)
            {
                refusals.Add(refusal);
            }
        }

        return refusals;
    }

    // A single forbidden character anywhere in the text fails the whole
    // profile: a lone `\r` (one Roslyn does not pair with a following
    // `\n`), U+0085 (NEL), U+2028 (LS), U+2029 (PS), any other C0 control
    // below U+0020 except `\t` and `\n`, U+007F (DEL), the other C1
    // controls U+0080-U+009F, a stray U+FEFF (one leading BOM is
    // stripped before the scan; any later one would drop a line the
    // way a hidden CRLF would), and U+200B (zero-width space, the
    // common zero-width that hides a line the same way). `\t` stays
    // because editorconfig allows it inside a value; `\n` stays because
    // it is the line separator `SplitLines` works on; the `\r` of a
    // `\r\n` pair stays because `SplitLines` drops it as the trailing
    // carriage return of a Windows line.
    private static bool TryFindForbiddenCharacter(string text, out int index, out int codePoint)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    continue;
                }

                index = i;
                codePoint = c;
                return true;
            }

            if (c is '\n' or '\t')
            {
                continue;
            }

            if (c < ' ')
            {
                index = i;
                codePoint = c;
                return true;
            }

            // The other offenders Roslyn's SourceText does not name:
            // U+007F (DEL), the rest of the C1 range U+0080-U+009F
            // (U+0085 is in this range but listed separately so its
            // refusal message keeps the original wording), the
            // Unicode line-break / paragraph / next-line separators
            // U+2028 (LS) and U+2029 (PS), a stray U+FEFF (anywhere
            // after the leading BOM `StripBom` removed), and U+200B
            // (zero-width space).
            if (c is '\u007F' or '\u0085' or '\u2028' or '\u2029' or '\uFEFF' or '\u200B')
            {
                index = i;
                codePoint = c;
                return true;
            }

            if (c is >= '\u0080' and <= '\u009F')
            {
                index = i;
                codePoint = c;
                return true;
            }
        }

        index = -1;
        codePoint = -1;
        return false;
    }

    // `\n` separates lines; a trailing `\r` (the Windows form) is
    // dropped so the per-line work uses one normalized representation.
    // A final empty line a trailing `\n` produces is fine: the blank
    // rule in `ClassifyLine` swallows it.
    private static string[] SplitLines(string text)
    {
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.Length > 0 && line[^1] == '\r')
            {
                lines[i] = line[..^1];
            }
        }

        return lines;
    }

    // The cascade of named predicates for one line: each rule returns
    // either a refusal or `null` to fall through to the next. The
    // order is the spec's order; an early rule that fires short-
    // circuits the rest.
    private static ProfileGuardRefusal? ClassifyLine(
        string[] lines,
        int index,
        RuleKinds kinds,
        ProfileOptions options,
        Func<string, string?> policySeverityOf,
        Dictionary<string, int> seenKeys)
    {
        int lineNumber = index + 1;
        string line = lines[index];

        // A line that is whitespace only is blank; `IsNullOrWhiteSpace`
        // already covers the leading-space, trailing-space, and empty
        // cases the editorconfig grammar allows.
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        // A `#` or `;` after optional leading whitespace is a comment
        // line; its reason text is what the next severity line looks up.
        int markerIndex = FirstNonWhitespace(line);
        char marker = line[markerIndex];
        if (marker is '#' or ';')
        {
            return null;
        }

        // Editorconfig section headers sit at column zero (no leading
        // whitespace is allowed there); a line that starts with `[` is
        // a hand error worth surfacing before any key/value parsing runs.
        if (line[0] == '[')
        {
            return Refuse(lineNumber, "section headers are not allowed in a profile");
        }

        int equals = line.IndexOf('=', StringComparison.Ordinal);
        if (equals < 0)
        {
            return Refuse(lineNumber, "not a key = value line");
        }

        string key = line[..equals].Trim();
        string value = line[(equals + 1)..].Trim();
        return CheckKeyValue(lineNumber, key, value, lines, index, kinds, options, policySeverityOf, seenKeys);
    }

    // After the syntactic `key = value` split, every rule below
    // refuses a specific profile mistake. The order mirrors the
    // spec: structural first (`is_global`/duplicate), then the
    // kind of line (severity or option), then the per-kind checks.
    private static ProfileGuardRefusal? CheckKeyValue(
        int lineNumber,
        string key,
        string value,
        string[] lines,
        int index,
        RuleKinds kinds,
        ProfileOptions options,
        Func<string, string?> policySeverityOf,
        Dictionary<string, int> seenKeys)
    {
        if (key.Length is 0 || value.Length is 0)
        {
            return Refuse(lineNumber, "key and value must both be non-empty");
        }

        if (value.Contains('#', StringComparison.Ordinal) || value.Contains(';', StringComparison.Ordinal))
        {
            return Refuse(lineNumber, "inline comments are not allowed");
        }

        if (string.Equals(key, DotnetIsGlobalKey, StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, DotnetGlobalLevelKey, StringComparison.OrdinalIgnoreCase))
        {
            return Refuse(lineNumber, "'" + key + "' is set by the gate, not the profile");
        }

        // Duplicate-key detection reads the dictionary built by
        // earlier iterations; the current key is added below, after the
        // read, so this rule always fires on the second and later
        // occurrences only.
        if (seenKeys.TryGetValue(key, out int firstLine))
        {
            return Refuse(lineNumber, "duplicate key '" + key + "' (first on line " + firstLine.ToString(CultureInfo.InvariantCulture) + ")");
        }

        seenKeys.Add(key, lineNumber);

        if (key.StartsWith(BulkSeverityPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return Refuse(lineNumber, "bulk and category severity keys are not allowed");
        }

        if (TryGetSeverityId(key, out string id))
        {
            return CheckSeverityLine(lineNumber, value, id, lines, index, kinds, policySeverityOf);
        }

        return CheckOption(lineNumber, key, value, options);
    }

    // The severity-line rule is its own cascade: previous-line comment,
    // allowed severity word, kinds presence, and the per-kind
    // comparison for quality rules. Consistency rules fall through
    // (any of the five is fine).
    private static ProfileGuardRefusal? CheckSeverityLine(
        int lineNumber,
        string value,
        string id,
        string[] lines,
        int index,
        RuleKinds kinds,
        Func<string, string?> policySeverityOf)
    {
        // The previous line is the editorconfig "reason" comment. A
        // severity line with no reason is a refused profile; the very
        // first line of the file cannot have one, so `index is 0` is
        // also a refusal.
        if (index is 0 || !IsCommentWithReason(lines[index - 1]))
        {
            return Refuse(lineNumber, "severity line for '" + id + "' has no # reason directly above it");
        }

        if (!IsAllowedSeverity(value))
        {
            return Refuse(lineNumber, "severity value '" + value + "' for '" + id + "' is not one of error, warning, suggestion, silent, none");
        }

        if (!kinds.TryGet(id, out RuleKindEntry? entry))
        {
            // Case-sensitive `kinds.TryGet` missed; name the canonical spelling.
            string? canonical = CanonicalCase(kinds.Entries.Select(e => e.Id), id);

            return canonical is not null
                ? Refuse(lineNumber, "write the rule id as " + canonical)
                : Refuse(lineNumber, "'" + id + "' has no line in the kinds file (unknown, or none in the policy)");
        }

        // A quality rule's severity is fixed by the policy; the
        // profile may not lower it. A null lookup means the
        // production policy carries no severity for this rule (it is
        // not named explicitly and the bulk key has not raised it),
        // which is not the same as "none" in the policy: a profile
        // could otherwise turn a rule the policy keeps silent into
        // `error` by guessing the id, so the refusal fails closed.
        if (entry.Kind is not RuleKind.Quality)
        {
            return null;
        }

        string? policySeverity = policySeverityOf(id);
        if (policySeverity is null)
        {
            return Refuse(lineNumber, "'" + id + "': the policy severity is unknown; a profile cannot set a quality rule");
        }

        if (string.Equals(policySeverity, value, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return Refuse(lineNumber, "'" + id + "' is a quality rule: a profile cannot change its severity from " + policySeverity + " to " + value);
    }

    // An option line is refused two ways: the key is unknown to the
    // profile-option list (no profile may loosen a quality rule
    // through an option), or the value is one the list does not
    // allow. The two messages differ so an operator can tell what
    // to fix.
    private static ProfileGuardRefusal? CheckOption(int lineNumber, string key, string value, ProfileOptions options)
    {
        if (!options.TryGet(key, out ProfileOptionEntry? entry))
        {
            // Case-sensitive `options.TryGet` missed; name the canonical spelling.
            string? canonical = CanonicalCase(options.Entries.Select(e => e.Key), key);

            return canonical is not null
                ? Refuse(lineNumber, "write the option key as " + canonical)
                : Refuse(lineNumber, "option '" + key + "' is not on the profile option list");
        }

        // `Allows` owns the (key, value) membership question; the
        // duplicate key/value work this method used to repeat is gone.
        if (options.Allows(key, value))
        {
            return null;
        }

        return Refuse(lineNumber, "option '" + key + "' cannot be '" + value + "' (allowed: " + string.Join(", ", entry.Values) + ")");
    }

    // 0006 step 4 plan item 16: the profile's severities, read from text
    // `Check` already accepted. The text was already accepted: no
    // forbidden character, no unknown id, no option the profile list
    // doesn't allow, no duplicate key, no severity line without a
    // `# reason`, every severity value is one of the five editorconfig
    // words. `Severities` therefore just walks the lines, recognises a
    // severity line by the `dotnet_diagnostic.<id>.severity` key with
    // the same `TryGetSeverityId` parser `Check` uses, lower-cases the
    // value (the editorconfig dialect is case-insensitive, so the
    // lookup can do an ordinal compare on a normalised value), and
    // stores it under the id the file wrote. The dictionary's comparer
    // is OrdinalIgnoreCase to match the dialect; the id is kept as the
    // file wrote it so what `Check` parsed is what `Severities`
    // returns. Call only on text `Check` accepted.
    public static IReadOnlyDictionary<string, string> Severities(string checkedText)
    {
        ArgumentNullException.ThrowIfNull(checkedText);

        // Same one-leading-U+FEFF strip `Check` performs: callers feed
        // `Severities` the bytes the overlay writer received (the raw
        // globalconfig text from the restored profile package), not the
        // text `Check` already stripped internally, so the dictionary
        // would otherwise see the BOM as the first character of the
        // file's first key line and mis-parse the severity. Only one BOM
        // at column zero is tolerated; anything more is left for `Check`
        // to refuse.
        checkedText = StripBom(checkedText);

        Dictionary<string, string> severities = [with(StringComparer.OrdinalIgnoreCase)];
        string[] lines = SplitLines(checkedText);
        foreach (string raw in lines)
        {
            int equals = raw.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0)
            {
                continue;
            }

            string key = raw[..equals].Trim();
            if (TryGetSeverityId(key, out string id))
            {
                string value = raw[(equals + 1)..].Trim();
                severities[id] = value.ToLowerInvariant();
            }
        }

        return severities;
    }

    // The (reason, key, value) triples of a profile text `Check` accepted, in
    // file order: each `key = value` line with the `# reason` comment directly
    // above it (null when the line above is no reason comment), the key and
    // value trimmed. Nothing else of the text survives: free comments, blank
    // lines and odd whitespace are not part of a triple. The overlay is written
    // from these (#515 item 5), not from the raw text, so a difference between
    // this parser and the build's cannot put a line into the overlay that the
    // guard did not classify. Call only on text `Check` accepted.
    public static IReadOnlyList<ProfileGuardLine> Lines(string checkedText)
    {
        ArgumentNullException.ThrowIfNull(checkedText);

        string[] lines = SplitLines(StripBom(checkedText));
        List<ProfileGuardLine> result = [];
        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];
            int equals = raw.IndexOf('=', StringComparison.Ordinal);
            if (string.IsNullOrWhiteSpace(raw) || equals < 0 || raw[FirstNonWhitespace(raw)] is '#' or ';')
            {
                continue;
            }

            string? reason = i > 0 && IsCommentWithReason(lines[i - 1])
                ? lines[i - 1][(FirstNonWhitespace(lines[i - 1]) + 1)..].Trim()
                : null;
            result.Add(new ProfileGuardLine(reason, raw[..equals].Trim(), raw[(equals + 1)..].Trim()));
        }

        return result;
    }

    private static ProfileGuardRefusal Refuse(int lineNumber, string message) => new(lineNumber, message);

    private static int FirstNonWhitespace(string line)
    {
        for (int i = 0; i < line.Length; i++)
        {
            if (!char.IsWhiteSpace(line[i]))
            {
                return i;
            }
        }

        // The caller (`ClassifyLine`) has already rejected the
        // all-whitespace case; reaching this return means the contract
        // was broken, and the helper still returns a defined index.
        return -1;
    }

    private static bool IsCommentWithReason(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        int markerIndex = FirstNonWhitespace(line);
        char marker = line[markerIndex];
        if (marker is not ('#' or ';'))
        {
            return false;
        }

        // Text after the marker must be non-empty after trimming,
        // because a severity line wants the reason, not just a bare
        // `#` or `;` divider.
        string tail = line[(markerIndex + 1)..].Trim();
        return tail.Length > 0;
    }

    // True for the five severity words the editorconfig dialect
    // accepts, matched case-insensitively because globalconfig is the
    // case-insensitive editorconfig.
    private static bool IsAllowedSeverity(string value)
    {
        return string.Equals(value, "error", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "warning", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "suggestion", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "silent", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "none", StringComparison.OrdinalIgnoreCase);
    }

    // Parses `dotnet_diagnostic.<id>.severity`; the prefix and suffix
    // are matched case-insensitively, the `<id>` middle is taken as
    // the file wrote it. An empty middle, a middle that contains a
    // `.`, or a key that is too short to hold both ends, is not a
    // severity line (the caller falls through to the option check).
    private static bool TryGetSeverityId(string key, out string id)
    {
        id = string.Empty;
        if (!key.StartsWith(SeverityLinePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!key.EndsWith(SeverityLineSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int middleLength = key.Length - SeverityLinePrefix.Length - SeverityLineSuffix.Length;
        if (middleLength <= 0)
        {
            return false;
        }

        string middle = key.Substring(SeverityLinePrefix.Length, middleLength);
        if (middle.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        id = middle;
        return true;
    }

    // First OrdinalIgnoreCase match of `written`, in its canonical
    // case-sensitive form, or null. The case-sensitive lookup is the
    // authoritative one and fails closed; this only recovers the
    // spelling the refusal will name. Duplicates are rejected at parse,
    // so the first match wins.
    private static string? CanonicalCase(IEnumerable<string> names, string written)
    {
        foreach (string name in names)
        {
            if (string.Equals(name, written, StringComparison.OrdinalIgnoreCase))
            {
                return name;
            }
        }

        return null;
    }
}