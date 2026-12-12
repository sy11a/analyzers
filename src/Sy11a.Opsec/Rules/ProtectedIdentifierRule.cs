using System.Globalization;
using System.Text;
using Sy11a.Gate;
using Sy11a.Opsec.Inputs;

namespace Sy11a.Opsec.Rules;

// SYO0001: a fragment of the protected list in scanned content (case 0013 R-012, R-013).
// The rule sees every file whole (R-004: a leak anywhere fails): the path itself first, then
// the content - the text per line with the line and the column of the match, the raw
// bytes of a blob that carries them at line 1, column 1. A finding says "protected identifier (list entry
// N)", N the 1-based line of the fragment in the list file; it never prints the fragment or
// the matched text, and its path is the masked one (R-013). At most one finding per file,
// line, column and fragment: the first match of a fragment on a line is the finding, a
// path hit and a line-1 content hit that coincide are one finding, not two, and a
// fragment the text scan of the file already found gets no second finding from the byte
// scan - one finding per fragment per file.
internal sealed class ProtectedIdentifierRule(IReadOnlyList<ProtectedFragment> fragments) : IOpsecRule
{
    private const string RuleId = "SYO0001";

    public RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "protected identifier in tracked content",
        FullDescription: "A literal fragment of the protected list appears in scanned content: in the text of a file, in the raw bytes of a binary blob, or in the path itself. The finding names the list entry's line number only; the fragment and the matched text are never printed.",
        HelpUri: null,
        Why: "the protected list names the real names, credentials and engagement specifics that may never enter git-tracked content, and a fragment of it in a scanned file, path or blob is the leak the wall exists to stop (case 0013, decision 0015)",
        Do: "remove the protected identifier from the file, the blob or the path and write the cover name; a leak already committed needs the operator's history procedure, not a new commit on top",
        Not: "do not allowlist a protected identifier: SYO0001 has no allowPaths entry (decision 0015)");

    // SYO0001 can never be allowlisted (decision 0015): the wall reads every file,
    // whatever the settings say - the answer is the rule's own and never the settings'.
    public bool IsExemptFor(ScannedFile file, PathExemptions exemptions) => false;

    public void Check(ScannedFile file, ICollection<Finding> findings)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(findings);

        // The findings of this file, deduplicated before they reach the caller: one
        // finding per (file, line, column, fragment). The path itself and line 1 of the
        // content can hold the same fragment at the same 1:1 - one leak, shown once.
        List<Finding> found = [];

        // The path itself (R-004): a hit is a finding at line 1, column 1 of the masked path.
        foreach (ProtectedFragment fragment in fragments)
        {
            if (FragmentMatcher.TextContains(file.Path, fragment))
            {
                found.Add(FindingOf(file, line: 1, column: 1, fragment));
            }
        }

        // The content (R-012): the text per line when the blob has one - a blob with no
        // NUL that strict UTF-8 refuses still reads totally (Latin-1), so its text is
        // scanned like any other - and the bytes too: a blob that carries its raw bytes
        // (a binary, or a total decode) is scanned on them at line 1, column 1. A blob
        // read totally is scanned both ways, so the fragments the text scan found are
        // remembered: the byte scan speaks only for what the text could not show, one
        // finding per fragment per file.
        HashSet<ProtectedFragment> seenInText = [];
        if (file.Text is { } text)
        {
            CheckText(file, text, found, seenInText);
        }

        if (file.Bytes is { Length: > 0 } bytes)
        {
            CheckBytes(file, bytes, found, seenInText);
        }

        // The message names the list entry, so (line, column, message) is the fragment's
        // identity on that line: the second identical finding of one fragment goes.
        RuleFindings.EmitDeduplicated(findings, found);
    }

    // The text per line (R-012): NFKC-normalised, upper-invariant, ordinal; the finding
    // carries the line and the 1-based column of the match in the line as it was read.
    // Every fragment found is remembered: the byte scan of the same file skips it.
    private void CheckText(ScannedFile file, string text, ICollection<Finding> findings, HashSet<ProtectedFragment> seenInText)
    {
        int lineNumber = 0;
        foreach (string raw in text.Split('\n'))
        {
            lineNumber++;
            string line = raw.Length > 0 && raw[^1] is '\r' ? raw[..^1] : raw;
            string normalised = line.Normalize(NormalizationForm.FormKC);
            string folded = normalised.ToUpperInvariant();
            foreach (ProtectedFragment fragment in fragments)
            {
                if (FragmentMatcher.Contains(folded, fragment, out int index))
                {
                    findings.Add(FindingOf(file, lineNumber, FragmentMatcher.ColumnOf(line, normalised, folded, index), fragment));
                    seenInText.Add(fragment);
                }
            }
        }
    }

    // The bytes of a blob the read kept them for (R-012): a binary blob, or one read
    // through the total decode. The finding is at line 1, column 1. The blob is folded
    // once and every fragment searched in that one copy, and a fragment the text scan
    // already found in this file is skipped - one finding per fragment per file.
    private void CheckBytes(ScannedFile file, byte[] bytes, ICollection<Finding> findings, HashSet<ProtectedFragment> seenInText)
    {
        byte[] folded = ProtectedFragment.FoldAscii(bytes);
        foreach (ProtectedFragment fragment in fragments)
        {
            if (seenInText.Contains(fragment))
            {
                continue;
            }

            if (FragmentMatcher.FoldedBytesContain(folded, fragment))
            {
                findings.Add(FindingOf(file, line: 1, column: 1, fragment));
            }
        }
    }

    // One finding: the masked path, the location, and the message that names the list entry
    // only. The end of the region is its start: the finding shows no length, no text.
    private static Finding FindingOf(ScannedFile file, int line, int column, ProtectedFragment fragment)
    {
        return new Finding(
            RuleId,
            Level: "error",
            Message: string.Create(CultureInfo.InvariantCulture, $"protected identifier (list entry {fragment.Line})"),
            Path: file.ShownPath,
            StartLine: line,
            StartColumn: column,
            EndLine: line,
            EndColumn: column,
            Projects: [],
            TargetFrameworks: []);
    }
}
