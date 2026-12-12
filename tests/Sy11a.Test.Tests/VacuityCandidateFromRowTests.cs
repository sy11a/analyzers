using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class VacuityCandidateFromRowTests
{
    private static TestMethodDeclaration Declaration(int inline = 0, bool onlyInline = false, bool theory = false, string? pins = null) =>
        new("Ns.C.M", 10, 20, Skipped: false, "hash", pins, theory, inline, onlyInline);

    [Fact]
    public void ANewRow_HasNoBaseCount_AndTheHeadsFacts()
    {
        VacuityCandidate candidate = VacuityCandidate.From(new VacuityRow("Ns.C.M", "tests/C.cs", "tests", Declaration(3, onlyInline: true, theory: true, pins: "guards the old behaviour"), Base: null));

        Assert.True(candidate.IsNew);
        Assert.Equal(10, candidate.Line);
        Assert.Equal(3, candidate.InlineDataCount);
        Assert.True(candidate.OnlyInlineData);
        Assert.True(candidate.IsPinned);
    }

    [Fact]
    public void AChangedTheory_CarriesTheBaseCount_AndCountsOnlyWhenBothSidesUseInlineDataAlone()
    {
        VacuityRow both = new("Ns.C.M", "tests/C.cs", "tests", Declaration(3, onlyInline: true, theory: true), Declaration(2, onlyInline: true, theory: true));
        VacuityRow baseHasMember = new("Ns.C.M", "tests/C.cs", "tests", Declaration(3, onlyInline: true, theory: true), Declaration(2, onlyInline: false, theory: true));

        VacuityCandidate candidate = VacuityCandidate.From(both);

        Assert.False(candidate.IsNew);
        Assert.Equal(2, candidate.BaseInlineDataCount);
        Assert.True(candidate.OnlyInlineData);
        Assert.False(VacuityCandidate.From(baseHasMember).OnlyInlineData);
    }
}
