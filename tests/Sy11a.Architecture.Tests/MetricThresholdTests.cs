using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using static Sy11a.Architecture.Tests.ManifestHarness;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// SYA0101 to SYA0104 at and past their thresholds, through the analyzer (0003 R-050, R-051).
/// </summary>
public sealed class MetricThresholdTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Diagnostic[] About(ImmutableArray<Diagnostic> found, string id, MetricSubject subject)
        => [.. found.Where(d => string.Equals(d.Id, id, StringComparison.Ordinal) && MessageOf(d).StartsWith($"'{subject.Display}'", StringComparison.Ordinal))];

    // The findings of a run without debt with the rule id that are about the subject.
    private static async Task<Diagnostic[]> AboutAsync(MetricSubject subject, string id)
    {
        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(MetricHarness.NoDebt, [subject.Source], Token);

        return About(found, id, subject);
    }

    // A threshold finding: the message with the rule's fix clause, an error of the Architecture category reported at the
    // end of the compilation, located at the subject's identifier.
    private static void AssertThresholdFinding(Diagnostic only, MetricSubject subject, string id, string message)
    {
        string fix = id switch
        {
            "SYA0101" => FixClauses.Sya0101,
            "SYA0102" => FixClauses.Sya0102,
            "SYA0103" => FixClauses.Sya0103,
            "SYA0104" => FixClauses.Sya0104,
            _ => throw new ArgumentOutOfRangeException(nameof(id), id, "not a threshold metric id"),
        };
        Assert.Equal(message + fix, MessageOf(only), StringComparer.Ordinal);
        Assert.Equal(DiagnosticSeverity.Error, only.Severity);
        Assert.Equal("Architecture", only.Descriptor.Category, StringComparer.Ordinal);
        Assert.Contains(WellKnownDiagnosticTags.CompilationEnd, only.Descriptor.CustomTags, StringComparer.Ordinal);
        Assert.Equal(MetricHarness.SourcePath(0), only.Location.GetLineSpan().Path, StringComparer.Ordinal);
        Assert.Equal(subject.Identifier, DependencyHarness.TextOf(only.Location), StringComparer.Ordinal);
    }

    // ---- SYA0101: cyclomatic complexity, 15 / 16 ----

    [Fact]
    public async Task CyclomaticComplexity_AtTheThreshold_IsCleanAsync()
    {
        MetricSubject subject = MetricSubjects.Complexity(15);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(MetricHarness.NoDebt, [subject.Source], Token);

        Assert.Empty(found);
    }

    [Fact]
    public async Task CyclomaticComplexity_OnePastTheThreshold_FiresAsync()
    {
        MetricSubject subject = MetricSubjects.Complexity(16);

        Diagnostic only = Assert.Single(await AboutAsync(subject, "SYA0101"));

        AssertThresholdFinding(only, subject, "SYA0101", $"'{subject.Display}' has a cyclomatic complexity of 16, over the limit of 15");
    }

    [Fact]
    public async Task CyclomaticComplexity_OfAType_NeverFiresAsync()
    {
        MetricSubject subject = MetricSubjects.Methods(perMethod: 10);
        Assert.True(MetricSubjects.Data(subject).CyclomaticComplexity > 15, "the type's complexity must be over the method threshold for the test to mean anything");

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(MetricHarness.NoDebt, [subject.Source], Token);

        Assert.Empty(found);
    }

    // ---- SYA0102: maintainability index, 20 / 19 ----

    [Fact]
    public async Task MaintainabilityIndex_AtTheThreshold_IsCleanAsync()
    {
        MetricSubject subject = MetricSubjects.Maintainability(20);
        Assert.Equal(20, MetricSubjects.Data(subject).MaintainabilityIndex);

        Diagnostic[] about = await AboutAsync(subject, "SYA0102");

        Assert.Empty(about);
    }

    [Fact]
    public async Task MaintainabilityIndex_OnePastTheThreshold_FiresAsync()
    {
        MetricSubject subject = MetricSubjects.Maintainability(19);
        Assert.Equal(19, MetricSubjects.Data(subject).MaintainabilityIndex);

        Diagnostic only = Assert.Single(await AboutAsync(subject, "SYA0102"));

        AssertThresholdFinding(only, subject, "SYA0102", $"'{subject.Display}' has a maintainability index of 19, under the limit of 20");
    }

    [Fact]
    public async Task MaintainabilityIndex_OfAType_FiresAtTheTypeAsync()
    {
        MetricSubject method = MetricSubjects.Maintainability(19);
        MetricSubject type = new(method.Source, "T:N.C", "N.C", "C");
        int measured = MetricSubjects.Data(type).MaintainabilityIndex;
        Assert.True(measured < 20, "a type of one method this unmaintainable is itself under the limit");
        string value = measured.ToString(CultureInfo.InvariantCulture);

        Diagnostic only = Assert.Single(await AboutAsync(type, "SYA0102"));

        AssertThresholdFinding(only, type, "SYA0102", $"'N.C' has a maintainability index of {value}, under the limit of 20");
    }

    // ---- SYA0103: class coupling, type 80 / 81, member 35 / 36 ----

    [Fact]
    public async Task ClassCoupling_OfAType_AtTheThreshold_IsCleanAsync()
    {
        Diagnostic[] about = await AboutAsync(MetricSubjects.TypeCoupling(80), "SYA0103");

        Assert.Empty(about);
    }

    [Fact]
    public async Task ClassCoupling_OfAType_OnePastTheThreshold_FiresAsync()
    {
        MetricSubject subject = MetricSubjects.TypeCoupling(81);

        Diagnostic only = Assert.Single(await AboutAsync(subject, "SYA0103"));

        AssertThresholdFinding(only, subject, "SYA0103", $"'{subject.Display}' is coupled with 81 types, over the limit of 80");
    }

    [Fact]
    public async Task ClassCoupling_OfAMethod_AtTheThreshold_IsCleanAsync()
    {
        Diagnostic[] about = await AboutAsync(MetricSubjects.MethodCoupling(35), "SYA0103");

        Assert.Empty(about);
    }

    [Fact]
    public async Task ClassCoupling_OfAMethod_OnePastTheThreshold_FiresAsync()
    {
        MetricSubject subject = MetricSubjects.MethodCoupling(36);

        Diagnostic only = Assert.Single(await AboutAsync(subject, "SYA0103"));

        AssertThresholdFinding(only, subject, "SYA0103", $"'{subject.Display}' is coupled with 36 types, over the limit of 35");
    }

    [Fact]
    public async Task ClassCoupling_OfAProperty_AtTheThreshold_IsCleanAsync()
    {
        Diagnostic[] about = await AboutAsync(MetricSubjects.PropertyCoupling(35), "SYA0103");

        Assert.Empty(about);
    }

    [Fact]
    public async Task ClassCoupling_OfAProperty_OnePastTheThreshold_FiresAsync()
    {
        MetricSubject subject = MetricSubjects.PropertyCoupling(36);

        Diagnostic only = Assert.Single(await AboutAsync(subject, "SYA0103"));

        AssertThresholdFinding(only, subject, "SYA0103", $"'{subject.Display}' is coupled with 36 types, over the limit of 35");
    }

    [Fact]
    public async Task ClassCoupling_OfAField_AtTheThreshold_IsCleanAsync()
    {
        Diagnostic[] about = await AboutAsync(MetricSubjects.FieldCoupling(35), "SYA0103");

        Assert.Empty(about);
    }

    [Fact]
    public async Task ClassCoupling_OfAField_OnePastTheThreshold_FiresAsync()
    {
        MetricSubject subject = MetricSubjects.FieldCoupling(36);

        Diagnostic only = Assert.Single(await AboutAsync(subject, "SYA0103"));

        AssertThresholdFinding(only, subject, "SYA0103", $"'{subject.Display}' is coupled with 36 types, over the limit of 35");
    }

    [Fact]
    public async Task ClassCoupling_OfAnEvent_AtTheThreshold_IsCleanAsync()
    {
        Diagnostic[] about = await AboutAsync(MetricSubjects.EventCoupling(35), "SYA0103");

        Assert.Empty(about);
    }

    [Fact]
    public async Task ClassCoupling_OfAnEvent_OnePastTheThreshold_FiresAsync()
    {
        MetricSubject subject = MetricSubjects.EventCoupling(36);

        Diagnostic only = Assert.Single(await AboutAsync(subject, "SYA0103"));

        AssertThresholdFinding(only, subject, "SYA0103", $"'{subject.Display}' is coupled with 36 types, over the limit of 35");
    }

    // ---- SYA0104: depth of inheritance, 3 / 4 ----

    [Fact]
    public async Task DepthOfInheritance_AtTheThreshold_IsCleanAsync()
    {
        MetricSubject subject = MetricSubjects.Depth(3);

        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(MetricHarness.NoDebt, [subject.Source], Token);

        Assert.Empty(found);
    }

    [Fact]
    public async Task DepthOfInheritance_OnePastTheThreshold_FiresOnTheTypeOnlyAsync()
    {
        MetricSubject subject = MetricSubjects.Depth(4);

        Diagnostic only = Assert.Single(await AboutAsync(subject, "SYA0104"));

        AssertThresholdFinding(only, subject, "SYA0104", $"'{subject.Display}' has a depth of inheritance of 4, over the limit of 3");

        // The leaf also declares a method: depth of inheritance does not apply to it.
        ImmutableArray<Diagnostic> found = await MetricHarness.RunAsync(MetricHarness.NoDebt, [subject.Source], Token);
        Assert.Equal("SYA0104", Assert.Single(found).Id, StringComparer.Ordinal);
    }
}
