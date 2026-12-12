using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Gate.Verdicts;

namespace Sy11a.Lint.SmallTests;

public sealed class VerdictCheckTests
{
    private const string Declared = "namespace N;\n\npublic class C\n{\n    public int M() { return 1; }\n}\n";
    private const string Id = "M:N.C.M~System.Int32";
    private const string WrongHash = "sha256:0000000000000000000000000000000000000000000000000000000000000000";

    [Fact]
    public void Check_WhenTheHashMatches_IsValid()
    {
        CSharpCompilation compilation = VerdictSource.Compile(Declared);
        VerdictEntry entry = VerdictSource.Entry("CA1822", Id, VerdictSource.HashOf(compilation, Id));

        VerdictCheckResult result = VerdictCheck.Check(entry, [compilation]);

        Assert.Equal(VerdictState.Valid, result.State);
        Assert.Same(entry, result.Entry);
    }

    [Fact]
    public void Check_ANonCanonicalIdWithTheCorrectHash_IsGone()
    {
        CSharpCompilation compilation = VerdictSource.Compile(Declared);
        string hash = VerdictSource.HashOf(compilation, Id);

        VerdictCheckResult result = VerdictCheck.Check(VerdictSource.Entry("CA1822", "M:N.C.M", hash), [compilation]);

        Assert.Equal(VerdictState.Gone, result.State);
    }

    [Fact]
    public void Check_WhenTheSymbolHasAnotherHash_IsChanged()
    {
        CSharpCompilation compilation = VerdictSource.Compile(Declared);

        VerdictCheckResult result = VerdictCheck.Check(VerdictSource.Entry("CA1822", Id, WrongHash), [compilation]);

        Assert.Equal(VerdictState.Changed, result.State);
    }

    [Fact]
    public void Check_WhenTheIdIsNotDeclared_IsGone()
    {
        CSharpCompilation compilation = VerdictSource.Compile(Declared);

        VerdictCheckResult result = VerdictCheck.Check(VerdictSource.Entry("CA1822", "M:N.C.Missing", WrongHash), [compilation]);

        Assert.Equal(VerdictState.Gone, result.State);
    }

    [Fact]
    public void Check_ASymbolThatExistsOnlyInAMetadataReference_IsGone()
    {
        CSharpCompilation compilation = VerdictSource.Compile(Declared);

        VerdictCheckResult result = VerdictCheck.Check(VerdictSource.Entry("CA1822", "M:System.Object.ToString", WrongHash), [compilation]);

        Assert.Equal(VerdictState.Gone, result.State);
    }

    [Fact]
    public void Check_WithNoCompilations_IsGone()
    {
        VerdictCheckResult result = VerdictCheck.Check(VerdictSource.Entry("CA1822", Id, WrongHash), []);

        Assert.Equal(VerdictState.Gone, result.State);
    }

    [Fact]
    public void Check_WithTwoCompilationsWhereOnlyTheSecondDeclaresIt_FindsIt()
    {
        CSharpCompilation first = VerdictSource.Compile("namespace N;\n\npublic class Other { }\n");
        CSharpCompilation second = VerdictSource.Compile(Declared);
        VerdictEntry entry = VerdictSource.Entry("CA1822", Id, VerdictSource.HashOf(second, Id));

        Assert.Equal(VerdictState.Valid, VerdictCheck.Check(entry, [first, second]).State);
        Assert.Equal(VerdictState.Changed, VerdictCheck.Check(entry with { BodyHash = WrongHash }, [first, second]).State);
    }

    [Fact]
    public void Check_WhenOneCompilationHasAnotherBodyAndAnotherMatches_IsChanged()
    {
        CSharpCompilation changed = VerdictSource.Compile(Declared.Replace("return 1;", "return 2;", StringComparison.Ordinal));
        CSharpCompilation matching = VerdictSource.Compile(Declared);
        VerdictEntry entry = VerdictSource.Entry("CA1822", Id, VerdictSource.HashOf(matching, Id));

        Assert.Equal(VerdictState.Changed, VerdictCheck.Check(entry, [changed, matching]).State);
    }

    [Fact]
    public void CheckAll_ChecksOnlyTheOwnedRulesInFileOrder()
    {
        CSharpCompilation compilation = VerdictSource.Compile(Declared);
        string hash = VerdictSource.HashOf(compilation, Id);
        VerdictEntry[] entries =
        [
            VerdictSource.Entry("CA1822", Id, hash),
            VerdictSource.Entry("SYA0107", Id, hash),
            VerdictSource.Entry("CA2000", "M:N.C.Missing", hash),
            VerdictSource.Entry("CA1031", Id, WrongHash),
        ];

        IReadOnlyList<VerdictCheckResult> results = VerdictCheck.CheckAll(entries, [compilation], static rule => !ProfileRuleOwnershipFor(rule));

        string[] expectedRules = ["CA1822", "CA2000", "CA1031"];
        Assert.Equal(expectedRules, results.Select(r => r.Entry.Rule), StringComparer.Ordinal);
        Assert.Equal([VerdictState.Valid, VerdictState.Gone, VerdictState.Changed], results.Select(r => r.State));
    }

    [Fact]
    public void CheckAll_WithNothingOwned_IsEmpty()
    {
        CSharpCompilation compilation = VerdictSource.Compile(Declared);

        IReadOnlyList<VerdictCheckResult> results = VerdictCheck.CheckAll([VerdictSource.Entry("CA1822", Id, WrongHash)], [compilation], static _ => false);

        Assert.Empty(results);
    }

    [Fact]
    public void Covers_ReturnsOnlyAValidEntryWithTheSameRuleSymbolAndHash()
    {
        CSharpCompilation compilation = VerdictSource.Compile(Declared);
        string hash = VerdictSource.HashOf(compilation, Id);
        VerdictEntry valid = VerdictSource.Entry("CA1822", Id, hash);
        VerdictEntry stale = VerdictSource.Entry("CA2000", Id, WrongHash);
        IReadOnlyList<VerdictCheckResult> results = VerdictCheck.CheckAll([valid, stale], [compilation], static _ => true);

        Assert.Same(valid, VerdictCheck.Covers(results, "CA1822", new SymbolKey(Id, hash)));
        Assert.Null(VerdictCheck.Covers(results, "CA1823", new SymbolKey(Id, hash)));
        Assert.Null(VerdictCheck.Covers(results, "CA1822", new SymbolKey("M:N.C.Other", hash)));
        Assert.Null(VerdictCheck.Covers(results, "CA1822", new SymbolKey(Id, WrongHash)));
        Assert.Null(VerdictCheck.Covers(results, "CA2000", new SymbolKey(Id, WrongHash)));
    }

    [Fact]
    public void Covers_IgnoresAnEntryWhoseSymbolIsGone()
    {
        CSharpCompilation compilation = VerdictSource.Compile(Declared);
        VerdictEntry gone = VerdictSource.Entry("CA1822", "M:N.C.Missing", WrongHash);
        IReadOnlyList<VerdictCheckResult> results = VerdictCheck.CheckAll([gone], [compilation], static _ => true);

        Assert.Null(VerdictCheck.Covers(results, "CA1822", new SymbolKey("M:N.C.Missing", WrongHash)));
    }

    private static bool ProfileRuleOwnershipFor(string rule) => rule.StartsWith("SYA", StringComparison.Ordinal);
}
