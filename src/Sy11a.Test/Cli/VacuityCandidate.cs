namespace Sy11a.Test.Cli;

// One new or changed test row the vacuity gate (#1120, R-103) judges. Key is the TestMethodIndex key
// ("Ns.Outer+Inner.Method"); Path and Line locate the declaration for the finding. InlineDataCount is the
// head's [InlineData] count and BaseInlineDataCount the base's (null: the method does not exist at the base,
// so it is new). OnlyInlineData is true when the theory's data comes from [InlineData] alone, so the count
// difference is meaningful. PinsReason is the [Trait("Pins", ...)] reason, null or blank when there is none.
internal sealed record VacuityCandidate(
    string Key,
    string Path,
    int Line,
    bool IsTheory,
    int InlineDataCount,
    int? BaseInlineDataCount,
    bool OnlyInlineData,
    string? PinsReason)
{
    // A reason shorter than this counts as no marker (plan section 3).
    public const int MinimumPinsReasonLength = 12;

    // The candidate of a row S1 found: the head's declaration, and the base's inline-data count when the method
    // exists at the base. A theory's count difference is meaningful only when both versions take their data
    // from [InlineData] alone.
    public static VacuityCandidate From(VacuityRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        bool onlyInline = row.Head.OnlyInlineData && (row.Base?.OnlyInlineData ?? true);
        return new VacuityCandidate(
            row.Key,
            row.Path,
            row.Head.StartLine,
            row.Head.IsTheory,
            row.Head.InlineDataCount,
            row.Base?.InlineDataCount,
            onlyInline,
            row.Head.PinsReason);
    }

    public bool IsNew => BaseInlineDataCount is null;

    public bool IsPinned => PinsReason?.Trim().Length >= MinimumPinsReasonLength;
}
