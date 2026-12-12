using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sy11a.Docs.Repository;
using Sy11a.Gate;

namespace Sy11a.Docs.Rules;

// SYD0007, the `instructions` entries of `opencode.json` (case 0009
// R-051).
//
// opencode reads every file that an `instructions` entry matches, and it
// skips an entry that matches nothing without a word. The rule names the
// entry that matches no tracked file of the repository: the instructions
// it stood for never reach a session.
//
// The config is the tracked `opencode.json` of the root of the
// repository, read through the index like every other file of the rules.
// A repository that tracks no such file, a file that is not JSON and a
// file that holds no `instructions` array are not findings of this rule:
// a JSON that does not parse is SYD0011's (R-060), a later rule.
//
// An entry that names a URL is no pattern of the files of the repository:
// opencode fetches such an entry, and the rule has nothing to say about
// it.
//
// An entry that names a file outside the repository is no pattern of the
// files of the repository either: opencode reads such an entry, and the
// gate cannot see the file it names. The entry is no finding, and the rule
// lists it as an advisory signal (R-051).
//
// The paths an entry is matched against are the entries of the index as
// npm glob 13 with `follow: false` expands them (opencode v1.19.4): the
// walk of `InstructionWalk` names the matches, a match is named by its
// link path, and a match that names no file adds nothing and is no match
// of the entry (rulings of the review 2026-10-27, #901).
//
// The braces of an entry are expanded before its normalisation, and
// every alternative of them is normalised and matched on its own: an
// entry one of whose alternatives names a file outside the repository
// is outside as a whole (ruling of the review 2026-10-28, #861).
//
// The alternatives of an entry are matched by the one walk of the
// entry, and the budget of the walk is the budget of the entry and not
// the budget of one of its alternatives (#861).
internal static class InstructionsRule
{
    // The rule of the `instructions` entries.
    private const string RuleId = "SYD0007";

    // The config of opencode: the tracked file of the root of the
    // repository.
    private const string ConfigPath = "opencode.json";

    // The key of the entries in the config.
    private const string InstructionsKey = "instructions";

    // The separators of the segments of a path: the gate takes a '/'
    // and a '\' as separators on every system, so that its result does
    // not depend on the system opencode runs on (where a '\' is a
    // separator on Windows only, and an escape on POSIX).
    private static readonly char[] _separators = ['/', '\\'];

    // The check of the `instructions` entries of the config: the files
    // the entries name, and the findings of the entries that name none.
    //
    // The files of the result are the names that at least one entry
    // matches, each of them once, in the ordinal order of the name, and
    // the reals are the files of the index the names resolve to. The
    // advisory signals are the entries that name a file outside the
    // repository: they are listed, and they gate nothing.
    public static async Task<InstructionsResult> CheckAsync(
        RepositorySnapshot snapshot,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        List<Finding> findings = [];
        List<AdvisorySignal> advisory = [];

        // The files the entries name, in the ordinal order of the name:
        // the name every match has, and the file it resolves to.
        SortedDictionary<string, string> files = [with(StringComparer.Ordinal)];

        // The text of the tracked `opencode.json` of the root of the
        // repository, or null when the repository tracks no such file or
        // tracks a file that is not a regular file.
        string? text;
        if (!snapshot.TryGetEntry(ConfigPath, out IndexEntry? entry) || !entry.IsRegular)
        {
            // A symlink and a gitlink are no config of opencode.
            text = null;
        }
        else
        {
            text = await snapshot.ReadTextAsync(entry, ct).ConfigureAwait(false);
        }

        if (text is null)
        {
            // The repository tracks no config of opencode.
            return new InstructionsResult([], [], findings, advisory);
        }

        // The bytes of the config: the document and the reader read the
        // same bytes.
        byte[] bytes = Encoding.UTF8.GetBytes(text);

        // The entries of the config: the patterns of the entries are
        // walked over the index of the repository, and the entries that
        // name no file of it are findings of the rule.
        await CheckEntriesAsync(snapshot, bytes, files, findings, advisory, ct).ConfigureAwait(false);

        return new InstructionsResult([.. files.Keys], [.. files.Values], findings, advisory);
    }

    // The entries of the config: the patterns of every entry of it are
    // walked over the index of the repository, and the entries that name
    // no file of it are findings of the rule.
    //
    // A config that is no JSON holds no entry: the parse of it is
    // SYD0011's (R-060), a later rule, and this rule has nothing to say
    // about it.
    private static async Task CheckEntriesAsync(
        RepositorySnapshot snapshot,
        byte[] bytes,
        SortedDictionary<string, string> files,
        List<Finding> findings,
        List<AdvisorySignal> advisory,
        CancellationToken ct)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
        }
        catch (JsonException)
        {
            // A JSON that does not parse is SYD0011's (R-060), a later
            // rule: this rule has nothing to say about it.
            return;
        }

        foreach ((string pattern, int line) in Patterns(bytes))
        {
            if (IsUrl(pattern))
            {
                // opencode fetches a URL: it names no file of the
                // repository.
                continue;
            }

            // The normalised alternatives of the entry: the same result
            // says whether the entry is outside the repository and what
            // is matched. A null result is an entry that names a file
            // outside the repository, rooted or by its '..' segments.
            List<string>? normalized = NormalizedAlternatives(pattern);

            if (normalized is null)
            {
                // The entry names a file outside the repository: opencode
                // reads it, and the gate cannot see it.
                advisory.Add(OutsideSignal(pattern, line));
                continue;
            }

            await CheckEntryAsync(snapshot, pattern, normalized, line, files, findings, ct).ConfigureAwait(false);
        }
    }

    // The normalised alternatives of an entry, or null when the entry
    // names a file outside the repository.
    //
    // The braces of the entry are expanded before the normalisation,
    // and every alternative is normalised on its own (#861): an entry
    // one of whose alternatives names a file outside the repository is
    // outside as a whole, for opencode reads that file and the gate
    // cannot see it.
    private static List<string>? NormalizedAlternatives(string pattern)
    {
        List<string> alternatives = [];

        foreach (string alternative in InstructionWalk.ExpandBraces(pattern))
        {
            // The normalised pattern of an alternative: the '..'
            // segments of a relative alternative are resolved once, and
            // the same result says whether the alternative is outside
            // the repository and what is matched. A null result is an
            // alternative that names a file outside the repository,
            // rooted or by its '..' segments.
            string? normalized = IsRootedOutside(alternative) ? null : Normalized(alternative);

            if (normalized is null)
            {
                return null;
            }

            alternatives.Add(normalized);
        }

        return alternatives;
    }

    // The check of one entry of the config: the patterns of the entry —
    // the normalised form of every alternative of its braces — are
    // walked over the index of the repository, and the finding of an
    // entry that matches no file of it is added.
    //
    // The entry is the text of the config as it is written there, and
    // the patterns are its normalised alternatives: the patterns are
    // the ones that are matched, and the entry is the one the finding
    // and the failure name.
    //
    // A pattern the matcher of a segment cannot be built from, and a
    // match that runs into the timeout of the matcher, are a
    // `PatternException`: the entry is no pattern of the files of the
    // repository, and the run stops (SY-PATTERN). The finding of the
    // entry is made outside the try: a failure of it is a bug of the
    // rule, and not a pattern of the repository.
    private static async Task CheckEntryAsync(
        RepositorySnapshot snapshot,
        string entry,
        IReadOnlyList<string> patterns,
        int line,
        SortedDictionary<string, string> files,
        List<Finding> findings,
        CancellationToken ct)
    {
        // A match that names no file adds nothing: it is no match of the
        // entry, and the entry that has no other match through any of
        // its alternatives is a finding.
        bool matched = false;

        try
        {
            // The patterns of the entry are walked by the one walk: the
            // walk names the matches of the entry, and the file of the
            // index every name resolves to. The budget of the walk is
            // the budget of the entry and not the budget of one of its
            // alternatives (#861).
            IReadOnlyList<(string Name, string? File)> matches = await InstructionWalk.MatchAsync(snapshot, patterns, ct).ConfigureAwait(false);

            foreach ((string name, string? file) in matches)
            {
                if (file is null)
                {
                    continue;
                }

                matched = true;
                files[name] = file;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or RegexMatchTimeoutException)
        {
            throw PatternFailure(entry, ex);
        }

        if (matched)
        {
            return;
        }

        // The line of the finding is the line the reader found the
        // string of the entry on: the same text may stand elsewhere in
        // the config, and only the reader knows where the entry is.
        findings.Add(DocsFinding.Create(
            RuleId,
            ConfigPath,
            line,
            0,
            "instructions entry '" + Sy11a.Gate.ShownText.Of(entry) + "' matches no tracked file"));
    }

    // The advisory signal of an entry that names a file outside the
    // repository: opencode reads such an entry, and the gate cannot see
    // the file it names, so the entry is not measured.
    //
    // The signal is about the entry of the config, and its line is the
    // line the reader found the entry on: the same line a finding of the
    // entry would have.
    private static AdvisorySignal OutsideSignal(string pattern, int line)
    {
        return new AdvisorySignal(
            Kind: "instructions-outside",
            Path: ConfigPath,
            Line: line,
            Message: "instructions entry '" + Sy11a.Gate.ShownText.Of(pattern) + "' is outside the repository, not measured",
            Detail: null);
    }

    // The failure of the pattern of an entry: the entry is no pattern of
    // the files of the repository, and the run stops (SY-PATTERN).
    //
    // The entry is named as it is written in the config, and not as it
    // is normalised: the reader of the report knows the entry of the
    // config it has to change.
    //
    // The message of the exception may hold the text of the repository (a
    // regex error names the pattern), so it is cleaned before it is shown.
    private static PatternException PatternFailure(string entry, Exception ex)
    {
        return new PatternException(
            "instructions entry '" + Sy11a.Gate.ShownText.Of(entry) + "' could not be matched: " + Sy11a.Gate.ShownText.Clean(ex.Message),
            ex);
    }

    // The patterns of the config: the string items of the array
    // `instructions` of the root object, each of them with the line the
    // reader found its string on.
    //
    // The reader reads the config in one pass: the line of an entry is
    // where the reader found its string, and not where the same text
    // stands first in the config (another key may hold it).
    //
    // A config that is no object, an object that holds no `instructions`
    // key and a key whose value is no array hold no pattern. Only the
    // key of the root object counts: the key of a nested object is no
    // such key. The root object that holds the key more than once is
    // worth the last one only: the patterns of an earlier one are
    // dropped.
    private static List<(string Pattern, int Line)> Patterns(byte[] bytes)
    {
        List<(string Pattern, int Line)> patterns = [];

        // The reader reads the bytes of the config once, with the default
        // options, which are as strict as the parse of the document that
        // has told that the config is JSON.
        Utf8JsonReader reader = new(bytes, new JsonReaderOptions());

        if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
        {
            // The config is no object: it holds no `instructions` array.
            return patterns;
        }

        // The newlines of the config are counted once, up to each
        // entry: the token start of the entries only grows during the
        // pass, so every byte is counted once.
        int counted = 0;
        int line = 1;

        // The members of the root object, one after the other.
        while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
        {
            bool isInstructions = reader.ValueTextEquals(InstructionsKey);

            if (!reader.Read())
            {
                break;
            }

            if (!isInstructions)
            {
                // The value of another key holds no pattern: a container
                // is skipped with its children.
                SkipContainer(ref reader);

                continue;
            }

            // The last `instructions` key of the root object wins: the
            // patterns of an earlier one are dropped. The newlines are
            // still counted once, up to each entry: the counters hold
            // the positions in the text, and not the entries.
            patterns.Clear();

            // The string items of the array, each with its line.
            ReadArray(ref reader, bytes, ref counted, ref line, patterns);
        }

        return patterns;
    }

    // The value of the `instructions` key: the string items of the
    // array, each of them with the line the reader found its string on.
    // A value that is no array holds no pattern: it is skipped.
    private static void ReadArray(
        ref Utf8JsonReader reader,
        byte[] bytes,
        ref int counted,
        ref int line,
        List<(string Pattern, int Line)> patterns)
    {
        if (reader.TokenType is not JsonTokenType.StartArray)
        {
            // The value is no array: it holds no pattern.
            SkipContainer(ref reader);

            return;
        }

        // The items of the array, one after the other.
        while (reader.Read() && reader.TokenType is not JsonTokenType.EndArray)
        {
            if (reader.TokenType is JsonTokenType.String)
            {
                string? pattern = reader.GetString();
                if (pattern is not null)
                {
                    // The line of the entry is the line the reader
                    // found its string on. A line ends at a '\n' only, as
                    // System.Text.Json counts the lines of a JSON text:
                    // the Markdown line model of `LineIndex`, that knows a
                    // lone '\r' as the end of a line, is not the model of a
                    // JSON text.
                    int start = (int)reader.TokenStartIndex;
                    line += bytes.AsSpan(counted, start - counted).Count((byte)'\n');
                    counted = start;
                    patterns.Add((pattern, line));
                }
            }
            else if (reader.TokenType is JsonTokenType.StartArray or JsonTokenType.StartObject)
            {
                // A nested array or object holds no pattern.
                reader.Skip();
            }
        }
    }

    // A container of the config is skipped with its children: the value
    // of a key that is no array of strings holds no pattern.
    private static void SkipContainer(ref Utf8JsonReader reader)
    {
        if (reader.TokenType is not (JsonTokenType.StartArray or JsonTokenType.StartObject))
        {
            // A primitive value has no children.
            return;
        }

        reader.Skip();
    }

    // True when the entry names a URL and not a pattern of the files of
    // the repository. The scheme of a URL is case-insensitive, so the
    // comparison is too.
    private static bool IsUrl(string pattern)
    {
        return pattern.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || pattern.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }

    // True when the entry names a file outside the repository by its
    // root: an absolute entry, an entry at the root of the file system,
    // an entry at a drive of the machine, a share or the home of the
    // user. Such an entry is no pattern of the files of the repository:
    // opencode reads the file it names, and the gate cannot see it
    // (R-051).
    //
    // An absolute pattern with a glob ('/etc/*.md') is outside as well.
    //
    // A relative pattern that leaves the repository by its '..' segments
    // ('../x.md') is outside as well: the normalisation of every
    // alternative of the pattern says it, and its null result is read as
    // outside.
    private static bool IsRootedOutside(string pattern)
    {
        if (pattern.StartsWith('/', StringComparison.Ordinal))
        {
            // A path at the root of the file system.
            return true;
        }

        if (pattern.StartsWith('\\', StringComparison.Ordinal))
        {
            // A root of the drive, or a share, on Windows, where opencode
            // runs too.
            return true;
        }

        if (pattern.StartsWith("~/", StringComparison.Ordinal))
        {
            // A path at the home of the user: opencode expands only '~/'.
            return true;
        }

        // A path at a drive of the machine: an ASCII letter, a colon and
        // a separator.
        return pattern.Length >= 3
            && char.IsAsciiLetter(pattern[0])
            && pattern[1] is ':'
            && pattern[2] is '/' or '\\';
    }

    // The normalised pattern of an alternative of an entry: the pattern
    // with its '..' segments resolved, or null when the alternative
    // leaves the repository.
    //
    // A '..' removes the segment before it only when that segment is a
    // real name: after a '**', which may stand for no segment at all,
    // and after another '..' the '..' stands as it is, for the glob of
    // opencode collapses no '..' there (#861). A '..' that no real name
    // stands before — nothing at all, or '**' segments only, which may
    // stand for no segment — may stand at the root of the repository,
    // and it then names the parent of the root: the pattern is null.
    //
    // The same normalisation decides whether the alternative is outside
    // the repository and what is matched: the two cannot disagree.
    private static string? Normalized(string pattern)
    {
        string[] segments = pattern.Split(_separators, StringSplitOptions.None);

        List<string> kept = [];

        foreach (string segment in segments)
        {
            if (segment.Length is 0 || segment is ".")
            {
                // An empty segment and a '.' name no directory.
                continue;
            }

            if (segment is "..")
            {
                if (kept.Count > 0 && kept[^1] is not ("**" or ".."))
                {
                    // The segment before the '..' is a real name, and it
                    // is removed: a glob segment ('*', '*.md') names a
                    // child of a directory and is a real name too.
                    kept.RemoveAt(kept.Count - 1);
                    continue;
                }

                if (kept.TrueForAll(static before => before is "**"))
                {
                    // The parent of the root of the repository: no real
                    // name stands before the '..', and a '**' may stand
                    // for no segment at all (#861).
                    return null;
                }

                // The '..' stands after a '**' or another '..': the glob
                // of opencode collapses neither (#861).
                kept.Add("..");
                continue;
            }

            // Any other segment names a directory below the current
            // one: a glob segment ('**', '*.md') names one too, and a
            // '**' may stand for no directory at all.
            kept.Add(segment);
        }

        string result = string.Join('/', kept);

        // A trailing separator and a trailing '.' are no file of the
        // repository: opencode reads nothing for 'AGENTS.md/' and for
        // 'AGENTS.md/.', and the matcher matches the whole path, so the
        // result ends with a '/' and matches no file.
        if (result.Length > 0 && (segments[^1].Length is 0 || segments[^1] is "."))
        {
            result += '/';
        }

        return result;
    }
}
