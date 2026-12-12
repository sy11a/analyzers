using System.Globalization;
using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// Maps vacuity verdicts to findings (#1120, R-103): SYT-VACUOUS (error), SYT-PINNED (note), SYT-VACUITY-UNRUN
// (note). A row that shows the change yields none. Every message ends with ". Fix: <imperative>." (#1100).
internal static class VacuityFindings
{
    public const string VacuousId = "SYT-VACUOUS";
    public const string PinnedId = "SYT-PINNED";
    public const string UnrunId = "SYT-VACUITY-UNRUN";

    private const int ShortShaLength = 7;

    public static List<Finding> For(IEnumerable<VacuityVerdict> verdicts, string baseSha)
    {
        string shortBase = baseSha.Length > ShortShaLength ? baseSha[..ShortShaLength] : baseSha;
        List<Finding> findings = [];
        foreach (VacuityVerdict verdict in verdicts)
        {
            (string Id, string Level, string Message)? mapped = Map(verdict, shortBase);
            if (mapped is { } m)
            {
                findings.Add(new Finding(m.Id, m.Level, m.Message, verdict.Candidate.Path, verdict.Candidate.Line, 1, verdict.Candidate.Line, 1, [], []));
            }
        }

        return findings;
    }

    private static (string Id, string Level, string Message)? Map(VacuityVerdict verdict, string shortBase)
    {
        string key = verdict.Candidate.Key;
        return verdict.Outcome switch
        {
            VacuityOutcome.Vacuous => (VacuousId, "error", VacuousMessage(verdict, shortBase)),
            VacuityOutcome.Pinned => (PinnedId, "note", Format(
                $"{key} is marked as pinning existing behaviour ({verdict.Candidate.PinsReason?.Trim()}) and passes on the base commit {shortBase} (R-103). Fix: confirm in the review that the pin guards the change.")),
            VacuityOutcome.PinnedMarkerNotNeeded => (PinnedId, "note", Format(
                $"{key} is marked [Trait(\"Pins\", \"{verdict.Candidate.PinsReason?.Trim()}\")] but fails on the base commit {shortBase}, so the marker is not needed (R-103). Fix: remove the Pins trait.")),
            VacuityOutcome.Unrun => (UnrunId, "note", Format(
                $"{key} was not run on the base commit {shortBase}: {verdict.UnrunDetail} (R-103). Fix: check this row by hand or by the mutation run; vacuity was not measured.")),
            _ => null,
        };
    }

    private static string VacuousMessage(VacuityVerdict verdict, string shortBase)
    {
        string key = verdict.Candidate.Key;
        if (verdict.Candidate.IsTheory && verdict.TotalRows > 1)
        {
            string passing = string.Join(", ", verdict.PassingRows);
            return Format(
                $"{key}: {verdict.RequiredFailures} data rows must fail on the base commit {shortBase} but only {verdict.FailedRows} do ({passing}) (R-103). Fix: make the passing data rows fail on the base commit: drive the input the change handles and assert what the change adds; if they deliberately keep behaviour the base already has, mark the theory [Trait(\"Pins\", \"<the change it guards>\")].");
        }

        return Format(
            $"{key} passes on the base commit {shortBase} as well, so it does not show the change (R-103). Fix: make the row fail on the base commit: drive the input the change handles and assert what the change adds; if the row deliberately keeps behaviour the base already has, mark it [Trait(\"Pins\", \"<the change it guards>\")].");
    }

    private static string Format(FormattableString message) => message.ToString(CultureInfo.InvariantCulture);
}
