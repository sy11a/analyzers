using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Sy11a.Git.ReleasePlease;

namespace Sy11a.Git.SmallTests.ReleasePlease;

/// <summary>
/// The port of release-please 17.11.2 against its oracle corpus (0010 R-041): the real packages ran over 20,000 generated
/// messages, the history of this repository's master and the parser's own tests. The port must agree on the full result of
/// every entry, and the corpus must have been made by the version the port names.
/// </summary>
public sealed class OracleCorpusTests
{
    private const string Sha = "0000000000000000000000000000000000000000";
    private const string ErrorPrefix = "error message: Error: ";
    private const string DropPrefix = "commit could not be parsed: ";
    private const int ShownMismatches = 40;

    public static TheoryData<string> CorpusFiles { get; } = OracleCorpus.FileNameData();

    [Fact]
    public void The_corpus_has_its_thirteen_files()
    {
        string[] names = [.. OracleCorpus.FileNames()];

        Assert.Equal(13, names.Length);
        Assert.Contains("history.jsonl", names, StringComparer.Ordinal);
        Assert.Contains("parser-tests.jsonl", names, StringComparer.Ordinal);
        Assert.Equal(11, names.Count(static name => name.StartsWith("generated-", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_generated_files_hold_20000_entries()
    {
        int total = OracleCorpus.FileNames()
            .Where(static name => name.StartsWith("generated-", StringComparison.Ordinal))
            .Sum(static name => OracleCorpus.Read(name).Entries.Count);

        Assert.Equal(20_000, total);
    }

    [Theory]
    [MemberData(nameof(CorpusFiles))]
    public void The_header_names_the_version_the_port_follows(string fileName)
    {
        CorpusFile file = OracleCorpus.Read(fileName);

        Assert.Equal(ReleasePleaseCommits.ReleasePleaseVersion, file.Header["releasePlease"]!.GetValue<string>());
        Assert.Equal("0.4.1", file.Header["parser"]!.GetValue<string>());
    }

    [Theory]
    [MemberData(nameof(CorpusFiles))]
    public void The_header_count_is_the_number_of_entries(string fileName)
    {
        CorpusFile file = OracleCorpus.Read(fileName);

        Assert.NotEmpty(file.Entries);
        Assert.Equal(file.Header["count"]!.GetValue<int>(), file.Entries.Count);
    }

    [Theory]
    [MemberData(nameof(CorpusFiles))]
    public void The_port_agrees_with_the_oracle_on_every_entry(string fileName)
    {
        CorpusFile file = OracleCorpus.Read(fileName);
        List<string> mismatches = [];

        foreach (CorpusEntry entry in file.Entries)
        {
            Compare(fileName, entry, mismatches);
        }

        Assert.True(
            mismatches.Count is 0,
            string.Create(
                CultureInfo.InvariantCulture,
                $"{mismatches.Count} mismatches in {file.Entries.Count} entries of {fileName}:\n{string.Join('\n', mismatches.Take(ShownMismatches))}"));
    }

    private static void Compare(string fileName, CorpusEntry entry, List<string> mismatches)
    {
        string where = "entry " + entry.Id + " of " + fileName;
        ParseResult actual;
        try
        {
            actual = ReleasePleaseCommits.ParseConventionalCommits([new ReleasePleaseCommit(Sha, entry.Message, entry.PullRequestBody)]);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or IndexOutOfRangeException or KeyNotFoundException or FormatException or NullReferenceException or RegexMatchTimeoutException)
        {
            mismatches.Add(where + ": the port threw " + exception.GetType().Name + ": " + exception.Message);
            return;
        }

        CompareCommits(where, entry.Expected["commits"]!.AsArray(), actual.Commits, mismatches);
        CompareDrops(where, entry.Expected, actual.Drops, mismatches);
    }

    private static void CompareCommits(string where, JsonArray expected, List<ConventionalCommit> actual, List<string> mismatches)
    {
        if (expected.Count != actual.Count)
        {
            mismatches.Add(where + ": commit count expected " + expected.Count.ToString(CultureInfo.InvariantCulture) + " actual " + actual.Count.ToString(CultureInfo.InvariantCulture));
            return;
        }

        for (int i = 0; i < expected.Count; i++)
        {
            JsonNode commit = expected[i]!;
            ConventionalCommit port = actual[i];
            string at = where + " commits[" + i.ToString(CultureInfo.InvariantCulture) + "]";

            Check(mismatches, at + ".type", Text(commit["type"]), port.Type);
            Check(mismatches, at + ".scope", Text(commit["scope"]), port.Scope);
            Check(mismatches, at + ".message", Text(commit["message"]), port.Message);
            Check(mismatches, at + ".bareMessage", Text(commit["bareMessage"]), port.BareMessage);
            Check(mismatches, at + ".breaking", Text(commit["breaking"]), port.Breaking ? "true" : "false");
            Check(mismatches, at + ".sha", Sha, port.Sha);
            CompareNotes(at, commit["notes"]!.AsArray(), port.Notes, mismatches);
            CompareReferences(at, commit["references"]!.AsArray(), port.References, mismatches);
        }
    }

    private static void CompareNotes(string at, JsonArray expected, List<ChangelogNote> actual, List<string> mismatches)
    {
        if (expected.Count != actual.Count)
        {
            mismatches.Add(at + ".notes count expected " + expected.Count.ToString(CultureInfo.InvariantCulture) + " actual " + actual.Count.ToString(CultureInfo.InvariantCulture));
            return;
        }

        for (int i = 0; i < expected.Count; i++)
        {
            string note = at + ".notes[" + i.ToString(CultureInfo.InvariantCulture) + "]";
            Check(mismatches, note + ".title", Text(expected[i]!["title"]), actual[i].Title);
            Check(mismatches, note + ".text", Text(expected[i]!["text"]), actual[i].Text);
        }
    }

    private static void CompareReferences(string at, JsonArray expected, List<ChangelogReference> actual, List<string> mismatches)
    {
        if (expected.Count != actual.Count)
        {
            mismatches.Add(at + ".references count expected " + expected.Count.ToString(CultureInfo.InvariantCulture) + " actual " + actual.Count.ToString(CultureInfo.InvariantCulture));
            return;
        }

        for (int i = 0; i < expected.Count; i++)
        {
            string reference = at + ".references[" + i.ToString(CultureInfo.InvariantCulture) + "]";
            Check(mismatches, reference + ".prefix", Text(expected[i]!["prefix"]), actual[i].Prefix);
            Check(mismatches, reference + ".action", Text(expected[i]!["action"]), actual[i].Action);
            Check(mismatches, reference + ".issue", Text(expected[i]!["issue"]), actual[i].Issue);
        }
    }

    private static void CompareDrops(string where, JsonNode expected, List<ParseDrop> actual, List<string> mismatches)
    {
        bool dropped = expected["dropped"]!.GetValue<bool>();
        if (dropped != (actual.Count > 0))
        {
            mismatches.Add(where + ": dropped expected " + (dropped ? "true" : "false") + " actual " + (actual.Count > 0 ? "true" : "false"));
            return;
        }

        if (!dropped)
        {
            return;
        }

        CompareLoggedDrops(where, LoggedDrops(expected["logged"]!.AsArray()), actual, mismatches);
    }

    private static void CompareLoggedDrops(string where, List<(string FirstLine, string Error)> logged, List<ParseDrop> actual, List<string> mismatches)
    {
        if (logged.Count != actual.Count)
        {
            mismatches.Add(where + ": drop count expected " + logged.Count.ToString(CultureInfo.InvariantCulture) + " actual " + actual.Count.ToString(CultureInfo.InvariantCulture));
            return;
        }

        for (int i = 0; i < logged.Count; i++)
        {
            string at = where + " drops[" + i.ToString(CultureInfo.InvariantCulture) + "]";
            Check(mismatches, at + ".firstLine", logged[i].FirstLine, actual[i].FirstLine);
            Check(mismatches, at + ".error", logged[i].Error, actual[i].Error);
        }
    }

    // The two debug lines release-please logs for a drop, in pairs: the commit that could not be parsed (sha and first
    // line) and the error. The lines may carry the "debug: " of the logger.
    private static List<(string FirstLine, string Error)> LoggedDrops(JsonArray logged)
    {
        List<(string FirstLine, string Error)> drops = [];
        string? firstLine = null;
        foreach (JsonNode? node in logged)
        {
            string line = node!.GetValue<string>();
            if (line.StartsWith("debug: ", StringComparison.Ordinal))
            {
                line = line["debug: ".Length..];
            }

            if (line.StartsWith(DropPrefix, StringComparison.Ordinal))
            {
                string rest = line[DropPrefix.Length..];
                Assert.StartsWith(Sha + " ", rest, StringComparison.Ordinal);
                firstLine = rest[(Sha.Length + 1)..];
            }
            else
            {
                Assert.StartsWith(ErrorPrefix, line, StringComparison.Ordinal);
                drops.Add((firstLine!, line[ErrorPrefix.Length..]));
                firstLine = null;
            }
        }

        return drops;
    }

    private static string? Text(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        return node.GetValueKind() is JsonValueKind.String
            ? node.GetValue<string>()
            : node.ToJsonString();
    }

    private static void Check(List<string> mismatches, string field, string? expected, string? actual)
    {
        if (string.Equals(expected, actual, StringComparison.Ordinal))
        {
            return;
        }

        mismatches.Add(field + " expected " + Show(expected) + " actual " + Show(actual));
    }

    private static string Show(string? value)
    {
        if (value is null)
        {
            return "null";
        }

        StringBuilder text = new("\"");
        foreach (char c in value)
        {
            _ = c switch
            {
                '\n' => text.Append("\\n"),
                '\r' => text.Append("\\r"),
                _ => text.Append(c),
            };
        }

        return text.Append('"').ToString();
    }
}
