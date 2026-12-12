using Sy11a.Opsec.Cli;
using Sy11a.Opsec.Inputs;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// Every public seam of the gate's pure pieces refuses a null argument with <see cref="ArgumentNullException"/> instead of
/// answering for it: one row per argument. A refused argument is checked before any state is read or written, so the rows
/// of the process-wide mask run beside the others.
/// </summary>
public sealed class NullArgumentTests
{
    private static readonly ProtectedFragment _vendor = new("zzqvendor", 1);

    public static TheoryData<string, Action> Calls { get; } = new()
    {
        { "FragmentMatcher.TextContains(text)", static () => FragmentMatcher.TextContains(null!, _vendor) },
        { "FragmentMatcher.TextContains(fragment)", static () => FragmentMatcher.TextContains("x", null!) },
        { "FragmentMatcher.BytesContain(bytes)", static () => FragmentMatcher.BytesContain(null!, _vendor) },
        { "FragmentMatcher.Mask(text)", static () => FragmentMatcher.Mask(null!, _vendor) },
        { "FragmentMatcher.ColumnOf(line)", static () => FragmentMatcher.ColumnOf(null!, "a", "A", 0) },
        { "PathExemptions.IsExempt(path)", static () => PathExemptions.None.IsExempt(null!, "SYO0002") },
        { "PathExemptions.IsExempt(ruleId)", static () => PathExemptions.None.IsExempt("a", null!) },
        { "RunHeader.Render(facts)", static () => RunHeader.Render(null!) },
        { "ProtectedText.Register(fragments)", static () => ProtectedText.Register(null!) },
        { "ProtectedText.Mask(text)", static () => ProtectedText.Mask(null!) },
        { "ProtectedText.Detail(text)", static () => ProtectedText.Detail(null!) },
        { "ProtectedIdentifierRule.Check(file)", static () => new ProtectedIdentifierRule([_vendor]).Check(null!, []) },
        { "ProtectedIdentifierRule.Check(findings)", static () => new ProtectedIdentifierRule([_vendor]).Check(new ScannedFile("a", "a", "b", Bytes: null), null!) },
        { "RuleInfoTable.For(fragments)", static () => RuleInfoTable.For(null!) },
        { "OpsecRules.Of(rule)", static () => OpsecRules.Embedded.Of(null!) },
        { "ShapeScan.Lines(text)", static () => ShapeScan.Lines(null!) },
        { "ShapeScan.SecretHits(line)", static () => ShapeScan.SecretHits(null!, []) },
        { "ShapeScan.SecretHits(shapes)", static () => ShapeScan.SecretHits("x", null!) },
        { "ShapeScan.Candidates(line)", static () => ShapeScan.Candidates(null!, []) },
        { "ShapeScan.Candidates(shapes)", static () => ShapeScan.Candidates("x", null!) },
        { "SecretShapeRule.Check(file)", static () => ShapeRows.Secrets.Check(null!, []) },
        { "SecretShapeRule.Check(findings)", static () => ShapeRows.Secrets.Check(ShapeRows.Text("x"), null!) },
        { "SecretShapeRule.IsExemptFor(file)", static () => ShapeRows.Secrets.IsExemptFor(null!, PathExemptions.None) },
        { "SecretShapeRule.IsExemptFor(exemptions)", static () => ShapeRows.Secrets.IsExemptFor(ShapeRows.Text("x"), null!) },
        { "EngagementDataRule(shapes)", static () => new EngagementDataRule(null!) },
        { "EngagementDataRule.Check(file)", static () => ShapeRows.Engagement.Check(null!, []) },
        { "EngagementDataRule.Check(findings)", static () => ShapeRows.Engagement.Check(ShapeRows.Text("x"), null!) },
        { "EngagementDataRule.IsExemptFor(file)", static () => ShapeRows.Engagement.IsExemptFor(null!, PathExemptions.None) },
    };

    [Theory]
    [MemberData(nameof(Calls), DisableDiscoveryEnumeration = true)]
    public void A_null_argument_is_refused(string seam, Action call)
    {
        ArgumentNullException refused = Assert.Throws<ArgumentNullException>(call);

        Assert.False(string.IsNullOrEmpty(refused.ParamName), seam + " names no parameter");
    }
}
