using System.Text.Json;

namespace Sy11a.Gate;

// Reads the build logger's record (plan 0001 M7, T71). A missing file, unreadable
// file, invalid JSON, an unknown schema version, or a record with loggerErrors is a
// tool problem: the evidence is never returned partially, so a logger that failed
// partway can never turn into a silent exemption.
public static class BuildEvidenceReader
{
    public const string ProblemId = "SY-BUILDLOG";

    public static BuildEvidence? Read(string path, ICollection<ToolProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(problems);

        if (!File.Exists(path))
        {
            problems.Add(new ToolProblem(ProblemId, $"build record not found: {path}"));
            return null;
        }

        BuildEvidence? evidence;
        try
        {
            using FileStream stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            evidence = JsonSerializer.Deserialize<BuildEvidence>(stream, BuildEvidence.SerializerOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problems.Add(new ToolProblem(ProblemId, $"{Path.GetFileName(path)}: cannot read ({ex.Message})"));
            return null;
        }
        catch (JsonException ex)
        {
            problems.Add(new ToolProblem(ProblemId, $"{Path.GetFileName(path)}: not a valid build record ({ex.Message})"));
            return null;
        }

        if (evidence is null)
        {
            problems.Add(new ToolProblem(ProblemId, $"{Path.GetFileName(path)}: record is empty"));
            return null;
        }

        if (evidence.SchemaVersion != BuildEvidence.CurrentSchemaVersion)
        {
            problems.Add(new ToolProblem(ProblemId,
                $"{Path.GetFileName(path)}: unknown schema version {evidence.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture)} (expected {BuildEvidence.CurrentSchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture)})"));
            return null;
        }

        foreach (string error in evidence.LoggerErrors)
        {
            // The ONE place consumer text of a record is neutralised
            // (#1246, review batch 92985711 minor 3): the logger writes
            // its errors raw - a project path, a task name, an assembly
            // location, an exception message can be quoted in them -
            // and the reader is their only sink, so every character
            // that could forge a line, an escape or an inline code
            // span is escaped here, once. (The logger used to
            // neutralise at its write sites too, so an escaped newline
            // reached this loop and was escaped a second time, as
            // \\u000A.) The text is capped before it is neutralised:
            // an exception message or a project path can be as long as
            // the build made it, and a problem line is not.
            problems.Add(new ToolProblem(ProblemId, $"{Path.GetFileName(path)}: logger error: {Shown(error)}"));
        }

        return evidence.LoggerErrors.Count is 0 ? evidence : null;
    }

    // The most characters of a logger error a problem line shows: the
    // record's own text is capped here, at the sink, before it is
    // neutralised - and a cut is marked, so a part is never shown as
    // the whole.
    private const int ShownErrorCharacters = 400;

    // The logger error as a problem line shows it: cut to
    // ShownErrorCharacters (never through a surrogate pair), neutralised
    // once, every marker-text occurrence the consumer text itself spells
    // defused (DefuseCutMarkers), and the cut marker appended after the
    // neutraliser (review fix f1f2 minor 5): everything the neutraliser
    // walked is the consumer's own text, and the marker is this sink's
    // own suffix, never a part of what was neutralised - so a real cut
    // is the only way a shown line ends in the literal marker. The
    // neutraliser escapes nothing in the marker (no control, format,
    // backtick or backslash character is in it), so the marker appended
    // after it arrives exactly as written.
    private static string Shown(string error)
    {
        int length = Math.Min(error.Length, ShownErrorCharacters);
        if (length < error.Length && char.IsHighSurrogate(error[length - 1]))
        {
            length--;
        }

        string neutralised = ShownText.Neutralise(length < error.Length ? error[..length] : error);
        string defused = DefuseCutMarkers(neutralised);
        return length < error.Length ? defused + FileTree.UntrustedText.CutMarker : defused;
    }

    // The neutralised consumer text with no marker-text occurrence of its
    // own: the '[' of every " [cut]" the consumer spells is written in
    // the neutraliser's own \uXXXX form, which reads " \u005Bcut]". The
    // neutraliser itself escapes no '[' (it is no control, format,
    // backtick or backslash character), so without this pass a consumer
    // text that ends in " [cut]" would show exactly like a real cut - and
    // the defusing runs over the neutralised form, so an escape the
    // neutraliser wrote can never complete a marker the consumer did not
    // spell.
    private static string DefuseCutMarkers(string neutralised)
        => neutralised.Replace(FileTree.UntrustedText.CutMarker, " \\u005Bcut]", StringComparison.Ordinal);
}
