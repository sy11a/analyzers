using Sy11a.Gate.GitProcess;

namespace Sy11a.Opsec.Inputs;

// The -z listing of the index as entries (R-003): every NUL-terminated record parsed by the
// one ls-files entry parser, a record that does not have the shape git writes failing the
// read instead of being skipped - what is not understood is not scanned. A record that does
// not parse is quoted through the runner's one sanitiser (BoundedGit.Sanitized), which the
// tool binds to the mask of shown text (m3 of the review over #1300 + #1305): the mask sees
// the whole record before the cap cuts the quote, so a fragment across the cut cannot
// leave its head behind.
internal static class IndexEntries
{
    public static IReadOnlyList<IndexEntry> Parse(string output, string command)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(command);

        string[] records = output.Split('\0');
        List<IndexEntry> entries = [];
        for (int i = 0; i < records.Length; i++)
        {
            // Only the empty record after the final NUL is skipped: git ends the listing with
            // one NUL and never writes \0\0, so an empty record anywhere else is an answer
            // that does not parse - the read fails, an entry is never invented.
            string record = records[i];
            if (record.Length is 0)
            {
                if (i != records.Length - 1)
                {
                    throw new GitReadException($"{command}: answered an empty entry before the end");
                }

                continue;
            }

            IndexEntry entry = TryRead(record)
                ?? throw new GitReadException($"{command}: answered an entry that does not parse: {BoundedGit.Sanitized(record)}");
            entries.Add(entry);
        }

        return entries;
    }

    // One record `<mode> SP <oid> SP <stage> TAB <path>`: the mode one git prints for an
    // index entry, the oid a full hex object id, the stage one digit. Null when the record
    // holds none of these shapes.
    private static IndexEntry? TryRead(string record)
    {
        int tab = record.IndexOf('\t', StringComparison.Ordinal);
        if (tab < 0)
        {
            return null;
        }

        string[] fields = record[..tab].Split(' ');
        if (fields.Length is not 3
            || !IsMode(fields[0])
            || !IsOid(fields[1])
            || fields[2].Length is not 1
            || !char.IsAsciiDigit(fields[2][0]))
        {
            return null;
        }

        string path = record[(tab + 1)..];
        return path.Length is 0 ? null : new IndexEntry(fields[0], fields[1], fields[2][0] - '0', path);
    }

    private static bool IsMode(string mode)
        => mode is "100644" or "100755" or "120000" or "160000";

    private static bool IsOid(string oid)
        => oid.Length is 40 or 64 && oid.All(static c => char.IsAsciiHexDigit(c));
}
