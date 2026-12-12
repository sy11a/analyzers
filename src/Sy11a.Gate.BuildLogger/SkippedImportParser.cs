using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Sy11a.Gate.BuildLogger;

// Parses MSBuild's "import was skipped" messages (issue #482, decision 0009).
// The gate runs the build inside the sandbox of decision 0009, which mounts a
// closed tmpfs over /tmp and /run (all of /run since #1465, /run/user before)
// to seal off the compiler-server and MSBuild-node pipes and the host's
// runtime sockets. An `<Import Condition="Exists('/tmp/...')"/>` the
// host build imports is skipped inside the sandbox without a diagnostic,
// because the file exists on the host but the sandbox's empty tmpfs hides
// it: the condition's Exists() is false there, and MSBuild skips a false
// condition silently, while the host build would have imported it. With
// `MSBUILDLOGIMPORTS=1` MSBuild raises a `ProjectImportedEventArgs` for
// every skipped import, but the event's
// `ImportedProjectFile` is null for some reasons and non-null for others
// (MissingFile/EmptyFile/InvalidFile/ExpressionEvaluatedToEmpty set it to
// the path MSBuild TRIED), so the recorder cannot filter on that field and
// instead routes every ProjectImportedEventArgs to this parser; the
// successful-import message starts with `Importing project "` and the
// recorder drops it. The evaluated path appears in the message text for
// the skip reasons, never on the event. SDK 10.0.106 has exactly six skip
// templates in English (the gate pins English via
// `DOTNET_CLI_UI_LANGUAGE=en-US`), all of the form
//
//   Project "{0}" was not imported by "{1}" at ({2},{3}), due to <reason>
//
// where <reason> is `false condition; (...) was evaluated as (...).`,
// `no matching files.`, `the file not existing.`, `the file being empty.`,
// `the file being invalid.`, or `the expression evaluating to an empty
// string.`. {0} is the Import's `Project` attribute AFTER property
// expansion and MSBuild-escaping (`%28` for `(`, etc.) - a wildcard for
// NoMatches, a literal path for MissingFile (both surfaced as the
// candidate), the file path (a non-empty path - the file existed and was
// rejected) for EmptyFile/InvalidFile, the unexpanded `Project` attribute
// for FalseCondition (the condition is `{4}` and its evaluated form
// `{5}`, which `ExistsArguments` parses separately), and the property
// name for ExpressionEvaluatedToEmpty. Only three of those (NoMatches,
// MissingFile, FalseCondition) surface paths the gate can check against
// the host. On top of those six, MSBuild raises a
// `ProjectImportedEventArgs` whose message starts with
// `Could not resolve SDK "` when the SDK resolver fails - that is the
// seventh pattern this parser recognises, with no `Project` and no
// path. Unknown text is rejected: the six skip templates plus the
// SDK-resolution message are the entire set SDK 10.0.106 raises on the
// import event channel, and any new pattern is the kind of MSBuild
// upgrade that must update this parser. TryParse returns false on
// unknown text and the caller records a logger error so the record fails
// closed.
internal static partial class SkippedImportParser
{
    // The prefix MSBuild uses for an SDK-resolution failure. Recognised here
    // (rather than dismissed as an unknown text) because it arrives on the
    // same `ProjectImportedEventArgs` channel as the six skip messages above
    // and the recorder must treat it as a known reason, not a logger error.
    private const string CouldNotResolveSdkPrefix = "Could not resolve SDK \"";

    // The five single-token reason texts SDK 10.0.106 emits. FalseCondition
    // is a two-argument template and is parsed by `FalseConditionPattern`
    // below rather than matched against a constant - the constant just
    // doubles up the placeholders.
    private const string ReasonNoMatches = "no matching files.";
    private const string ReasonMissingFile = "the file not existing.";
    private const string ReasonEmptyFile = "the file being empty.";
    private const string ReasonInvalidFile = "the file being invalid.";
    private const string ReasonExpressionEvaluatedToEmpty = "the expression evaluating to an empty string.";

    // The full skip-message shape shared by every skip reason. `project` is
    // the Import's `Project` attribute AFTER property expansion and
    // MSBuild-escaping - a wildcard for NoMatches, a literal path for
    // MissingFile, the file path for EmptyFile/InvalidFile (non-empty), the
    // unexpanded `Project` attribute for FalseCondition (the condition is
    // `{4}` and its evaluated form `{5}`, which `ExistsArguments` parses
    // separately); `reason` carries the reason-specific tail. Singleline +
    // greedy captures cover a project name or an evaluated condition that
    // contains newlines (rare but possible).
    [GeneratedRegex(
        @"^Project ""(?<project>.*)"" was not imported by ""(?<importer>.*)"" at \((?<line>\d+),(?<column>\d+)\), due to (?<reason>.*)$",
        RegexOptions.Singleline | RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking)]
    private static partial Regex CommonPattern { get; }

    // The FalseCondition reason: `false condition; (X) was evaluated as (Y).`
    // The captured `evaluated` is the post-evaluation form, which
    // `ExistsArguments` walks for the candidate paths the sandbox should
    // have surfaced but didn't.
    [GeneratedRegex(
        @"^false condition; \((?<condition>.*)\) was evaluated as \((?<evaluated>.*)\)\.$",
        RegexOptions.Singleline | RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking)]
    private static partial Regex FalseConditionPattern { get; }

    // One `Exists(arg)` argument inside the evaluated form of a FalseCondition
    // reason. Whitespace is allowed between `Exists` and `(` (MSBuild's
    // condition language permits any whitespace around the parens); the
    // argument may be single-quoted, double-quoted, or unquoted (the
    // unquoted form runs to the closing `)` of the call and is then
    // trimmed; a literal `)` inside an unquoted path stays a known
    // limitation). `Exists` itself is matched case-insensitively to match
    // MSBuild's Condition casing.
    [GeneratedRegex(
        @"Exists\s*\(\s*(?:'(?<single>[^']*)'|""(?<double>[^""]*)""|(?<unquoted>[^)]*))\s*\)",
        RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex ExistsArgumentPattern { get; }

    public static bool TryParse(string message, [NotNullWhen(true)] out SkippedImport? import)
    {
        ArgumentNullException.ThrowIfNull(message);
        import = null;

        // SDK-resolution fail arrives on the same `ProjectImportedEventArgs`
        // channel; handle it before the common-shape regex, which does not
        // match it. No importer, line, column or path to surface - the kind
        // alone tells the report which `<Sdk>` (or implicit SDK reference)
        // MSBuild could not find.
        if (message.StartsWith(CouldNotResolveSdkPrefix, StringComparison.Ordinal))
        {
            import = new SkippedImport(
                SkippedImportKind.CouldNotResolveSdk,
                ImportingFile: string.Empty,
                Line: 0,
                Column: 0,
                Candidates: []);
            return true;
        }

        Match common = CommonPattern.Match(message);
        if (!common.Success)
        {
            return false;
        }

        if (!TryReadLocation(common, out string importer, out int line, out int column))
        {
            return false;
        }

        if (!TryClassifyReason(common.Groups["reason"].Value, common.Groups["project"].Value,
                out SkippedImportKind kind, out IReadOnlyList<string> rawCandidates))
        {
            return false;
        }

        import = new SkippedImport(kind, importer, line, column, Absolutize(rawCandidates, importer));
        return true;
    }

    // The candidates that the sandbox hid under its closed tmpfs (`/tmp` and
    // `/run` from BuildSandboxArguments.TmpfsMounts, decision 0009; `/run`
    // whole since #1465, `/run/user` before it; `/var/run` read as `/run`):
    // keeps only candidates equal to or under one of those roots, in input
    // order, distinct (Ordinal). A candidate under `/tmp` is the only one a
    // project would have written (and read back) through the build; anything
    // outside those roots is a host-resident path the sandbox already saw.
    // Since #1473 the roots are BuildSandboxArguments.ClosedMounts of the
    // build's $HOME: ~/.cache, ~/.ssh and ~/.gnupg join /tmp and /run. The
    // logger runs inside the sandbox, where TMPDIR is the sandbox's /tmp, so
    // a host TMPDIR under $HOME outside ~/.cache is not among them here; the
    // recorder adds the host's own list (SkippedImportRecorder,
    // BuildLoggerClosedMounts) through the overload below.
    public static IReadOnlyList<string> UnderTmpfs(IEnumerable<string> candidates)
        => UnderTmpfs(candidates, Sy11a.Gate.BuildSandboxArguments.ClosedMounts(Environment.GetEnvironmentVariable("HOME")));

    // The same filter against the given closed mounts.
    internal static IReadOnlyList<string> UnderTmpfs(IEnumerable<string> candidates, IReadOnlyList<string> mounts)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(mounts);

        List<string> result = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (string candidate in candidates)
        {
            if (string.IsNullOrEmpty(candidate) || !seen.Add(candidate))
            {
                continue;
            }

            if (IsUnderAny(AsRunSpelling(candidate), mounts))
            {
                result.Add(candidate);
            }
        }

        return result;
    }

    // #1465 review: /var/run is a link to /run (BuildSandboxArguments.ClosesRun
    // refuses a sandbox where it is not), so an Import under /var/run is hidden
    // by the closed /run tmpfs too; read it as /run for the comparison only -
    // the recorded candidate keeps the spelling the build used.
    private static string AsRunSpelling(string candidate)
    {
        const string varRun = Sy11a.Gate.BuildSandboxArguments.VarRunMount;
        if (string.Equals(candidate, varRun, StringComparison.Ordinal))
        {
            return Sy11a.Gate.BuildSandboxArguments.RunMount;
        }

        return candidate.StartsWith(varRun + "/", StringComparison.Ordinal)
            ? Sy11a.Gate.BuildSandboxArguments.RunMount + candidate[varRun.Length..]
            : candidate;
    }

    private static bool TryReadLocation(Match common, out string importer, out int line, out int column)
    {
        importer = common.Groups["importer"].Value;
        if (!int.TryParse(common.Groups["line"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out line))
        {
            column = 0;
            return false;
        }

        return int.TryParse(common.Groups["column"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out column);
    }

    // The kind classification. FalseCondition runs through
    // FalseConditionPattern to extract the captured `evaluated` text and lets
    // ExistsArguments pull the `Exists(...)` arguments from it; NoMatches and
    // MissingFile take the `project` (the Import's `Project` attribute AFTER
    // property expansion and MSBuild-escaping - a wildcard pattern in the
    // NoMatches case, a literal path in the MissingFile case - unescaped
    // before absolutising so `%28` becomes `(` again); the other three skip
    // kinds have no path to surface.
    private static bool TryClassifyReason(string reason, string project,
        out SkippedImportKind kind, out IReadOnlyList<string> candidates)
    {
        if (string.Equals(reason, ReasonNoMatches, StringComparison.Ordinal))
        {
            kind = SkippedImportKind.NoMatches;
            candidates = [UnescapePercentEncoded(project)];
            return true;
        }

        if (string.Equals(reason, ReasonMissingFile, StringComparison.Ordinal))
        {
            kind = SkippedImportKind.MissingFile;
            candidates = [UnescapePercentEncoded(project)];
            return true;
        }

        if (string.Equals(reason, ReasonEmptyFile, StringComparison.Ordinal))
        {
            kind = SkippedImportKind.EmptyFile;
            candidates = [];
            return true;
        }

        if (string.Equals(reason, ReasonInvalidFile, StringComparison.Ordinal))
        {
            kind = SkippedImportKind.InvalidFile;
            candidates = [];
            return true;
        }

        if (string.Equals(reason, ReasonExpressionEvaluatedToEmpty, StringComparison.Ordinal))
        {
            kind = SkippedImportKind.ExpressionEvaluatedToEmpty;
            candidates = [];
            return true;
        }

        if (FalseConditionPattern.Match(reason) is { Success: true } falseMatch)
        {
            kind = SkippedImportKind.FalseCondition;
            candidates = ExistsArguments(falseMatch.Groups["evaluated"].Value);
            return true;
        }

        kind = default;
        candidates = [];
        return false;
    }

    // Reverses MSBuild's `%XX` percent-escaping of Import `Project`
    // attributes: `%28` -> `(`, `%2C` -> `,`, etc. A `%` that is not
    // followed by two hex digits (or sits near the end of the string) is
    // left as a literal `%` - the caller already has the candidate and a
    // partial sequence should not lose a real `%` from a different context.
    // NoMatches and MissingFile take the `Project` attribute directly, so
    // this unescaping belongs here, not in Absolutize.
    private static string UnescapePercentEncoded(string value)
    {
        if (value.IndexOf('%', StringComparison.Ordinal) < 0)
        {
            return value;
        }

        StringBuilder builder = new(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char current = value[i];
            if (current == '%' && i + 2 < value.Length
                && IsAsciiHex(value[i + 1]) && IsAsciiHex(value[i + 2]))
            {
                int hi = FromAsciiHex(value[i + 1]);
                int lo = FromAsciiHex(value[i + 2]);
                builder.Append((char)((hi << 4) | lo));
                i += 2;
                continue;
            }

            builder.Append(current);
        }

        return builder.ToString();
    }

    private static bool IsAsciiHex(char c) =>
        c is (>= '0' and <= '9') or (>= 'A' and <= 'F') or (>= 'a' and <= 'f');

    private static int FromAsciiHex(char c)
    {
        return c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'A' and <= 'F' => c - 'A' + 10,
            >= 'a' and <= 'f' => c - 'a' + 10,
            _ => 0,
        };
    }

    // Walks every `Exists(arg)` occurrence in the evaluated form and returns
    // the candidates in match order. Empty arguments are dropped here rather
    // than later - the Absolutize step would drop them too, but the gate
    // wants the candidate list to reflect the actual paths the condition
    // referenced.
    private static IReadOnlyList<string> ExistsArguments(string evaluated)
    {
        List<string> result = [];
        foreach (Match match in ExistsArgumentPattern.Matches(evaluated))
        {
            string raw = ArgumentOf(match);
            if (raw.Length is not 0)
            {
                result.Add(raw);
            }
        }

        return result;
    }

    // Picks whichever capture group matched - `Exists\s*\(` is followed by
    // exactly one of the three argument forms, so the other two groups are
    // always unsuccessful.
    private static string ArgumentOf(Match match)
    {
        if (match.Groups["single"].Success)
        {
            return match.Groups["single"].Value;
        }

        if (match.Groups["double"].Success)
        {
            return match.Groups["double"].Value;
        }

        return match.Groups["unquoted"].Value.Trim();
    }

    private static List<string> Absolutize(IReadOnlyList<string> candidates, string importer)
    {
        List<string> result = [];
        foreach (string candidate in candidates)
        {
            string? absolute = Absolute(candidate, importer);
            if (absolute is not null)
            {
                result.Add(absolute);
            }
        }

        return result;
    }

    // Combines a relative candidate with the importer's directory (the
    // location the condition was evaluated against), then runs the result
    // through `Path.GetFullPath`. A rooted candidate (a `/tmp/...` literal,
    // a `<repo>/...` absolute path) is taken as-is; `Path.GetFullPath`
    // normalises trailing separators and `.`/`..` segments either way. A
    // path that the platform refuses (an embedded NUL, an unparseable
    // Windows path) is silently dropped: the caller's fail-closed check
    // would otherwise reject every malformed path even though the message
    // itself parsed fine.
    private static string? Absolute(string candidate, string importer)
    {
        string trimmed = candidate.Trim();
        if (trimmed.Length is 0)
        {
            return null;
        }

        // #482, MSBuild's own Unix normalisation.
        if (!OperatingSystem.IsWindows() && trimmed.Contains('\\', StringComparison.Ordinal))
        {
            trimmed = trimmed.Replace('\\', '/');
        }

        try
        {
            string combined = Path.IsPathFullyQualified(trimmed)
                ? trimmed
                : Path.Combine(Path.GetDirectoryName(importer) ?? string.Empty, trimmed);
            return Path.GetFullPath(combined);
        }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
        catch (PathTooLongException) { return null; }
    }

    private static bool IsUnderAny(string candidate, IReadOnlyList<string> mounts)
    {
        for (int i = 0; i < mounts.Count; i++)
        {
            if (IsUnder(candidate, mounts[i]))
            {
                return true;
            }
        }

        return false;
    }

    // "candidate is under mount" when candidate equals mount (the mount
    // root itself - e.g. an `<Import>` of `/tmp/x.props` is the canonical
    // case the sandbox hides) or when candidate has `mount + "/"` as a
    // prefix. Ordinal per decision 0009 (the mount paths are exact, not
    // OS-canonicalised).
    private static bool IsUnder(string candidate, string mount)
    {
        if (string.Equals(candidate, mount, StringComparison.Ordinal))
        {
            return true;
        }

        return candidate.Length > mount.Length
            && candidate[mount.Length] == '/'
            && candidate.StartsWith(mount, StringComparison.Ordinal);
    }
}
