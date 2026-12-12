using System.Globalization;
using System.Text;
using Sy11a.Gate;

namespace Sy11a.Opsec.Inputs;

// The reader of the protected list (case 0013 R-010, R-011): the environment variable
// SY11A_OPSEC_LIST names an absolute path outside every repository it protects; the file is
// UTF-8, each line trimmed, empty lines and comments skipped, every other line one literal
// fragment. Every refusal is exit 2 with SYO-LIST and a reason that names no fragment and no
// path: the list is the one secret the gate holds, and the wall that cannot see it refuses.
internal static class ProtectedListLoad
{
    internal const string VariableName = "SY11A_OPSEC_LIST";
    internal const string ProblemId = "SYO-LIST";

    // The least a fragment may be (R-011): two characters match too much of the world.
    private const int MinimumFragmentCharacters = 3;

    // The most the list may hold: a wall with an unbounded list is a gate a runaway file
    // holds - the read is capped and the refusal names the cap.
    private const long MaxListBytes = 8L * 1024 * 1024;

    private static readonly UTF8Encoding _strictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    // The outcome of the load: the fragments the scan holds, or the problem that refused
    // them - one of the two.
    internal sealed record Outcome(IReadOnlyList<ProtectedFragment>? Fragments, ToolProblem? Problem);

    public static async Task<Outcome> LoadAsync(string repositoryRoot, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        string? named = Environment.GetEnvironmentVariable(VariableName);
        if (string.IsNullOrWhiteSpace(named))
        {
            return Refused("the environment variable SY11A_OPSEC_LIST is not set: the protected list is runtime input, never repository content (R-010)");
        }

        string trimmed = named.Trim();
        if (!Path.IsPathFullyQualified(trimmed))
        {
            return Refused("the list path is relative: SY11A_OPSEC_LIST names an absolute path outside the scanned repository");
        }

        try
        {
            return await ReadAsync(trimmed, repositoryRoot, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // The message of the failure names the path, and the path is not the report's to
            // carry: the refusal says what happened, not where.
            return Refused("the list file cannot be read (missing, unreadable, or not a regular file)");
        }
    }

    private static async Task<Outcome> ReadAsync(string trimmed, string repositoryRoot, CancellationToken ct)
    {
        // The placement first (R-011): links resolved, full paths compared with the
        // platform's own case rule - a list inside the scanned work tree is repository
        // content by another door, and the wall refuses it.
        string? resolvedList = PathHelper.ResolveFinal(Path.GetFullPath(trimmed));
        string? resolvedRoot = PathHelper.ResolveFinal(repositoryRoot);
        if (resolvedList is null || resolvedRoot is null)
        {
            return Refused($"the place of the list file cannot be resolved: {PathHelper.UnresolvableReason}");
        }

        if (PathHelper.IsUnder(resolvedList, resolvedRoot))
        {
            return Refused("the list file resolves inside the scanned repository's work tree: the list is never repository content");
        }

        // The directory first: File.Exists answers false for a directory too, so the
        // other order would call a directory missing - the wrong reason for the refusal.
        if (Directory.Exists(trimmed))
        {
            return Refused("the list file is a directory, not a regular file");
        }

        if (!File.Exists(trimmed))
        {
            return Refused("the list file does not exist");
        }

        byte[] bytes = await ReadCappedAsync(trimmed, ct).ConfigureAwait(false);
        string text;
        try
        {
            text = _strictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Refused("the list file is not valid UTF-8");
        }

        // One leading U+FEFF goes after the decode, the way the blob read answers a BOM an
        // editor wrote: `Trim` leaves it, and the first entry would carry it forever - a
        // fragment that never matches, an entry off with no word. A second one stays and
        // refuses below.
        if (text is ['\uFEFF', ..])
        {
            text = text[1..];
        }

        return Parse(text);
    }

    // The list of a run that never scans, for the mask alone (M4 of the review over
    // #1300 + #1305): a run refused before it started - a refused command line, a
    // target that is no work tree - still shows paths (the `sarif:` line, the SARIF's
    // SRCROOT), and the mask of those paths is the list's fragments. The read is the
    // load's own without the refusals: there is no work tree to place the list against
    // and no run to refuse. One bad line refuses the list as a whole but does not
    // silence the lines around it (n2 of the review over #1307): the mask keeps every
    // line that parses, because the paths still print and those lines still name what
    // must never show. A list this read cannot deliver at all masks nothing: no
    // fragment is known, so none can leak, and the run's own failure stays its
    // outcome - the caller never sees a problem. The environment variable is read the
    // same way, so the operator's one list serves every run of the gate.
    public static async Task<IReadOnlyList<ProtectedFragment>?> LoadForMaskingAsync(CancellationToken ct)
    {
        string? named = Environment.GetEnvironmentVariable(VariableName);
        if (string.IsNullOrWhiteSpace(named))
        {
            return null;
        }

        string trimmed = named.Trim();
        if (!Path.IsPathFullyQualified(trimmed))
        {
            return null;
        }

        try
        {
            byte[] bytes = await ReadCappedAsync(trimmed, ct).ConfigureAwait(false);
            string text;
            try
            {
                text = _strictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return null;
            }

            if (text is ['\uFEFF', ..])
            {
                text = text[1..];
            }

            return WalkLines(text).Fragments is { Count: > 0 } fragments ? fragments : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    // The bytes of the list under the cap: the length is read before the first byte, so a
    // file that lies about it is caught by the read itself.
    private static async Task<byte[]> ReadCappedAsync(string path, CancellationToken ct)
    {
        FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 64 * 1024);
        await using (stream.ConfigureAwait(false))
        {
            if (stream.Length > MaxListBytes)
            {
                throw new IOException($"the list file is larger than the cap of {MaxListBytes} bytes");
            }

            byte[] bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes.AsMemory(), ct).ConfigureAwait(false);
            return bytes;
        }
    }

    // The lines of the list (R-010): trimmed, empty lines and `#` comments skipped, every
    // other line one fragment with its 1-based line number kept (R-013). A fragment shorter
    // than three characters refuses the list naming only its line; so does a fragment that
    // holds a Unicode format character (category Cf) - a zero-width mark no honest match
    // ever spells, a fragment that could only disable itself in hiding; a list that holds
    // no fragment at all is no list (R-011).
    private static Outcome Parse(string text)
    {
        (List<ProtectedFragment> fragments, ToolProblem? problem) = WalkLines(text);
        return problem is null
            ? new Outcome(fragments, Problem: null)
            : new Outcome(Fragments: null, Problem: problem);
    }

    // The walk the scanning parse and the masking load share: every line that parses
    // becomes a fragment, and the FIRST line that cannot be one is the problem the
    // walk remembers - the walk does not stop there, so the lines after a bad one
    // still parse (the mask of a refused run keeps them, n2 of the review over
    // #1307, while the scanning load refuses the whole list on the remembered
    // problem, R-011).
    private static (List<ProtectedFragment> Fragments, ToolProblem? Problem) WalkLines(string text)
    {
        List<ProtectedFragment> fragments = [];
        ToolProblem? problem = null;
        int lineNumber = 0;
        foreach (string raw in text.Split('\n'))
        {
            lineNumber++;
            string line = (raw.Length > 0 && raw[^1] is '\r' ? raw[..^1] : raw).Trim();
            if (line.Length is 0 || line.StartsWith('#', StringComparison.Ordinal))
            {
                continue;
            }

            if (line.Length < MinimumFragmentCharacters)
            {
                problem ??= Refusal(
                    string.Create(
                        System.Globalization.CultureInfo.InvariantCulture,
                        $"line {lineNumber} of the list holds a fragment shorter than {MinimumFragmentCharacters} characters"));
                continue;
            }

            if (line.Any(static ch => char.GetUnicodeCategory(ch) is UnicodeCategory.Format))
            {
                problem ??= Refusal(
                    string.Create(
                        System.Globalization.CultureInfo.InvariantCulture,
                        $"line {lineNumber} of the list holds a format character (Unicode Cf): a fragment with a zero-width mark never matches honestly"));
                continue;
            }

            fragments.Add(new ProtectedFragment(line, lineNumber));
        }

        problem ??= fragments.Count > 0
            ? null
            : Refusal("the list file holds no fragment: every line is empty or a comment");
        return (fragments, problem);
    }

    private static Outcome Refused(string reason)
        => new(Fragments: null, Problem: Refusal(reason));

    private static ToolProblem Refusal(string reason)
        => new(ProblemId, reason);
}
