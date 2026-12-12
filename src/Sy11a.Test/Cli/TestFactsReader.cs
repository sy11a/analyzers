using System.Text;

namespace Sy11a.Test.Cli;

// Reads the *.test.txt facts files from the graph run dir (one per C# project
// evaluation; a multi-targeted project appears once per target framework).
internal static class TestFactsReader
{
    public static IReadOnlyList<TestProjectFacts> Read(string runDir)
    {
        List<TestProjectFacts> facts = [];
        foreach (string file in Directory.EnumerateFiles(runDir, "*.test.txt").Order(StringComparer.Ordinal))
        {
            TestProjectFacts? parsed = ReadFile(file);
            if (parsed is not null)
            {
                facts.Add(parsed);
            }
        }

        return facts;
    }

    private static TestProjectFacts? ReadFile(string file)
    {
        Dictionary<string, string> values = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (string rawLine in File.ReadAllLines(file))
        {
            int separator = rawLine.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            values[rawLine[..separator].Trim()] = Unescape(rawLine[(separator + 1)..]);
        }

        if (!values.TryGetValue("project", out string? project) || project.Length is 0)
        {
            return null;
        }

        // The two untrimmed flags are the two facts that arrive inside the
        // sentinel their writer wrapped them in, so theirs alone read
        // through Unsentinel; every other key reads the same way. Every
        // argument of the record below is named, so a dropped fact is a
        // compile error and never a silent shift of every field after it.
        string Fact(string key) => values.GetValueOrDefault(key, string.Empty);

        return new TestProjectFacts(
            ProjectPath: project,
            IsTestProject: Unsentinel(Fact("isTestProject")),
            IsTestingPlatformApplication: Unsentinel(Fact("isTestingPlatformApplication")),
            Tier: Fact("tier"),
            TargetPath: Fact("targetPath"),
            TargetFrameworks: Fact("targetFrameworks"),
            LangVersion: Fact("langVersion"),
            TargetFramework: Fact("targetFramework"),
            RunAlone: Fact("runAlone"),
            MemoryMb: Fact("memoryMb"));
    }

    // The inverse of the targets file's escaping (a literal % first,
    // then | ; CR LF, and — for the two untrimmed flags — space and
    // tab), as one left-to-right pass: a %XX that names one of the
    // escaped characters becomes the character, and every other
    // character of the text — a % that names none, the digits behind a
    // %25 the pass already took — stays as it is. That is what the
    // writer's escape order builds: its own literal % became %25 before
    // any other escape ran, so a %XX in the file is an escape the
    // writer wrote and never text the repository spelled.
    private static string Unescape(string value)
    {
        if (!value.Contains('%', StringComparison.Ordinal))
        {
            return value;
        }

        StringBuilder decoded = new(value.Length);
        int at = 0;
        while (at < value.Length)
        {
            if (value[at] is '%'
                && at + 2 < value.Length
                && Escaped(value[at + 1], value[at + 2]) is { } character)
            {
                _ = decoded.Append(character);
                at += 3;
            }
            else
            {
                _ = decoded.Append(value[at]);
                at++;
            }
        }

        return decoded.ToString();
    }

    // One of the two untrimmed flags of the record, taken out of the
    // sentinel its writer wrapped it in: the reader applies it to those
    // two facts alone, at the record's construction, and a file without
    // the key reads as the empty fact.
    //
    // The sentinel the targets file wraps the two untrimmed flags in
    // (`[` before the escaped value, `]` after it): the facts line is
    // one property split into items at each `;` and every item is
    // trimmed on the way - .NET's Trim, which eats every Unicode
    // whitespace, so no escape list could name them all (a \v, a \f, an
    // U+00A0 and an U+3000 are eaten as surely as a space). The
    // brackets are no whitespace, so the trim stops at them and every
    // leading and trailing character of the value survives; this reader
    // strips exactly the one bracket pair the writer added, so a value
    // that itself begins with `[` or ends with `]` keeps its own
    // characters. Neither bracket is an escape the reader's unescape
    // touches, so the pair survives it whole.
    private static string Unsentinel(string value)
    {
        return value.Length >= 2 && value[0] is '[' && value[^1] is ']'
            ? value[1..^1]
            : value;
    }

    // The character one %XX escape names: the seven the targets file
    // writes — the % itself, the separators of its facts line (; and |),
    // the breaks a one-line record must not carry (CR, LF) and the two
    // whitespaces the untrimmed flags keep escaped beside their
    // sentinel (space, tab) — or none.
    private static char? Escaped(char high, char low)
    {
        return (high, low) switch
        {
            ('2', '5') => '%',
            ('3', 'B') => ';',
            ('7', 'C') => '|',
            ('0', 'D') => '\r',
            ('0', 'A') => '\n',
            ('2', '0') => ' ',
            ('0', '9') => '\t',
            _ => null,
        };
    }
}
