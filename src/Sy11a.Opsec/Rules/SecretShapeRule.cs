using Sy11a.Gate;

namespace Sy11a.Opsec.Rules;

// SYO0002: the shape of a known secret in scanned content (case 0013 R-021, R-023,
// R-024). The shipped rule file holds one shape per family - the classic and fine-grained
// GitHub tokens, AWS access key ids, OpenAI-style keys, Stripe live keys, Slack tokens,
// Google API keys and the PEM private-key header - and every quantifier's word context is
// bounded in code (ShapeScan), so an "sk-" inside an ordinary hyphenated word or a token
// attached to a longer run is no hit. Text lines only: a binary blob is skipped and
// counted in the header (R-023). A finding names the family and the shape id ("GitHub
// token shape (github-classic)") and never the matched text; the path itself is scanned
// too (R-004), a hit there a finding at line 1, column 1 of the masked path. At most one
// finding per file, line, column and message: a path hit and a line-1 content hit that
// coincide are one finding, not two.
internal sealed class SecretShapeRule(IReadOnlyList<OpsecShape> shapes) : IOpsecRule
{
    private const string RuleId = "SYO0002";

    public RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "secret shape in tracked content",
        FullDescription: "The text of a scanned file matches the shape of a known secret family: a GitHub token, an AWS access key id, an OpenAI-style key, a Stripe live key, a Slack token, a Google API key, or a PEM private-key header. The finding names the family and the shape id only; the matched text is never printed.",
        HelpUri: null,
        Why: "a token or key of a known family in tracked content is a credential leak waiting for anyone with a clone of the repository (case 0013, decision 0015)",
        Do: "remove the secret from the file, revoke it at its provider, and write the cover value; a leak already committed needs the operator's history procedure, not a new commit on top",
        Not: "do not keep a real secret as a fixture: synthesise the value instead, or exempt the path with an opsec.allowPaths entry that names SYO0002 (case 0013 R-031)");

    public bool IsExemptFor(ScannedFile file, PathExemptions exemptions)
        => RuleFindings.ExemptFor(file, exemptions, RuleId);

    public void Check(ScannedFile file, ICollection<Finding> findings)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(findings);

        // The findings of this file, deduplicated before they reach the caller: one
        // finding per (file, line, column, message).
        List<Finding> found = [];

        // The path itself (R-004): a hit is a finding at line 1, column 1 of the masked
        // path. The path is text whatever the blob is, so it is scanned even for the
        // binary blobs whose content the shape rules skip (R-023).
        foreach ((OpsecShape shape, int _) in ShapeScan.SecretHits(file.Path, shapes))
        {
            found.Add(RuleFindings.ShapeFinding(RuleId, file, line: 1, column: 1, shape));
        }

        // The content, text lines only (R-023): a binary blob is skipped and counted in
        // the header.
        if (file.Text is { } text)
        {
            foreach ((int number, string line) in ShapeScan.Lines(text))
            {
                foreach ((OpsecShape shape, int column) in ShapeScan.SecretHits(line, shapes))
                {
                    found.Add(RuleFindings.ShapeFinding(RuleId, file, number, column, shape));
                }
            }
        }

        RuleFindings.EmitDeduplicated(findings, found);
    }
}
