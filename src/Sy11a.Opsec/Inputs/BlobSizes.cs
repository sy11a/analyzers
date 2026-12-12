using System.Globalization;
using System.Text;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Opsec.Inputs;

// The sizes of the index blobs (R-003): `git ls-files -s` names no size, and the batched
// reader judges every answer against the size the listing carried (GitObjectBatch), so one
// `cat-file --batch-check` answers them all - one bounded run through BoundedGit, the oids
// on stdin as data of the process, never as arguments of it. An answer in no form the gate
// reads is quoted through the runner's one sanitiser (BoundedGit.Sanitized), which the
// tool binds to the mask of shown text (m3 of the review over #1300 + #1305): the mask
// sees the whole answer before the cap cuts the quote, so a fragment across the cut
// cannot leave its head behind.
internal static class BlobSizes
{
    private const string Command = "git cat-file --batch-check";

    private static readonly TimeSpan _deadline = TimeSpan.FromMinutes(10);

    public static async Task<IReadOnlyDictionary<string, long>> ReadAsync(
        string repositoryRoot,
        IReadOnlyList<string> oids,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(oids);
        if (oids.Count is 0)
        {
            return new Dictionary<string, long>(StringComparer.Ordinal);
        }

        // One answer is one hex oid, one word of type and one decimal size - under a hundred
        // bytes; the cap holds every answer with room, and a stream that ran past it is the
        // breach the runner kills.
        long cap = (96L * oids.Count) + 1024;
        BoundedGit.GitRunOptions options = new(cap, _deadline)
        {
            StandardInputWriter = async (stdin, token) => await WriteOidsAsync(stdin, oids, token).ConfigureAwait(false),
        };

        string output = await GitRunText.RunAsync(repositoryRoot, ["cat-file", "--batch-check"], options, ct).ConfigureAwait(false);
        return Parse(output, oids.Count);
    }

    // The requests: one oid per line, hex, so a line can mean nothing but this one object -
    // the same discipline the batched reader writes its requests with.
    private static async Task WriteOidsAsync(Stream stdin, IReadOnlyList<string> oids, CancellationToken ct)
    {
        StringBuilder sb = new();
        foreach (string oid in oids)
        {
            _ = sb.Append(oid).Append('\n');
        }

        byte[] bytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stdin.WriteAsync(bytes.AsMemory(), ct).ConfigureAwait(false);
        await stdin.FlushAsync(ct).ConfigureAwait(false);
    }

    // The answers, in the order git gives them: `<oid> blob <size>` for an object the store
    // holds, `<oid> missing` for one it lost - a broken index, the read fails closed - and
    // anything else is an answer in no form the gate reads.
    private static IReadOnlyDictionary<string, long> Parse(string output, int asked)
    {
        Dictionary<string, long> sizes = [with(StringComparer.Ordinal)];
        string[] lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length != asked)
        {
            throw new GitReadException(
                string.Create(CultureInfo.InvariantCulture, $"{Command}: answered {lines.Length} of {asked} requests"));
        }

        foreach (string line in lines)
        {
            string[] fields = line.Split(' ');
            if (fields.Length is 2 && fields[1] is "missing")
            {
                throw new GitReadException($"{Command}: the object store holds no object {fields[0]}, which the index names");
            }

            if (fields.Length is not 3
                || fields[1] is not "blob"
                || !long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out long size))
            {
                throw new GitReadException($"{Command}: answered '{BoundedGit.Sanitized(line)}', which is no answer git --batch-check writes");
            }

            sizes[fields[0]] = size;
        }

        return sizes;
    }
}
