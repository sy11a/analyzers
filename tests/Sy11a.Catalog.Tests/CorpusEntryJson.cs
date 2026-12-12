using System.Text.Json;
using Sy11a.Catalog.Cli;

namespace Sy11a.Catalog.Tests;

/// <summary>
/// A corpus entry as the corpus file writes it, read the way the audit reads the file (<see cref="AuditJson.ReaderOptions"/>).
/// The rows that hand an entry to <see cref="CorpusRevision"/> build it here, from the file's own field names, so a row
/// states what the operator's corpus file says, not which record members the code has.
/// </summary>
internal static class CorpusEntryJson
{
    public static CorpusRepositoryEntry Read(IReadOnlyDictionary<string, string> fields)
        => JsonSerializer.Deserialize<CorpusRepositoryEntry>(JsonSerializer.Serialize(fields), AuditJson.ReaderOptions)!;

    /// <summary>
    /// An entry at <paramref name="path"/> with the ref <paramref name="reference"/>, pinned to <paramref name="url"/> and
    /// <paramref name="commit"/> when they are given.
    /// </summary>
    public static CorpusRepositoryEntry Entry(string path, string reference, string? url = null, string? commit = null)
    {
        Dictionary<string, string> fields = new(StringComparer.Ordinal)
        {
            ["name"] = "corpus",
            ["path"] = path,
            ["ref"] = reference,
        };
        if (url is not null)
        {
            fields["url"] = url;
        }

        if (commit is not null)
        {
            fields["commit"] = commit;
        }

        return Read(fields);
    }
}
