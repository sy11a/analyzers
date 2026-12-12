using Sy11a.Gate.Verdicts;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// <see cref="VerdictApplication.Apply"/> and <see cref="VerdictText"/>: the matcher both profile tools share.
/// </summary>
public sealed class VerdictApplicationTests
{
    private static readonly SymbolKey _key = new("M:A.B.C", "sha256:" + new string('a', 64));

    private static VerdictEntry Entry(string rule, string symbol = "M:A.B.C") => VerdictSource.Entry(rule, symbol, _key.BodyHash);

    [Fact]
    public void Apply_ANullKeyStaysFailingWithNoKey()
    {
        VerdictApplicationResult<string> result = VerdictApplication.Apply(
            ["x"], static _ => null, static _ => "CA1822", [new VerdictCheckResult(Entry("CA1822"), VerdictState.Valid)]);

        FailingItem<string> item = Assert.Single(result.StillFailing);
        Assert.Equal("x", item.Item);
        Assert.Null(item.Key);
        Assert.Empty(result.Accepted);
    }

    [Fact]
    public void Apply_AKeyCoveredByAValidVerdictIsAccepted()
    {
        VerdictEntry entry = Entry("CA1822");

        VerdictApplicationResult<string> result = VerdictApplication.Apply(
            ["x"], static _ => _key, static _ => "CA1822", [new VerdictCheckResult(entry, VerdictState.Valid)]);

        AcceptedItem<string> item = Assert.Single(result.Accepted);
        Assert.Equal("x", item.Item);
        Assert.Same(entry, item.Verdict);
        Assert.Empty(result.StillFailing);
        Assert.Empty(result.Expired);
    }

    [Fact]
    public void Apply_AKeyNoVerdictCoversStaysFailingWithTheKey()
    {
        VerdictApplicationResult<string> result = VerdictApplication.Apply(
            ["x"], static _ => _key, static _ => "CA9999", [new VerdictCheckResult(Entry("CA1822"), VerdictState.Valid)]);

        FailingItem<string> item = Assert.Single(result.StillFailing);
        Assert.Equal(_key, item.Key);
        Assert.Empty(result.Accepted);
    }

    [Fact]
    public void Apply_AnExpiredVerdictCoversNothingAndIsListedInResultOrder()
    {
        VerdictCheckResult gone = new(Entry("CA1822", "M:A.Gone"), VerdictState.Gone);
        VerdictCheckResult valid = new(Entry("CA0001", "M:A.Other"), VerdictState.Valid);
        VerdictCheckResult changed = new(Entry("CA1822"), VerdictState.Changed);

        VerdictApplicationResult<string> result = VerdictApplication.Apply(["x"], static _ => _key, static _ => "CA1822", [gone, valid, changed]);

        Assert.Empty(result.Accepted);
        _ = Assert.Single(result.StillFailing);
        Assert.Equal([gone, changed], result.Expired);
    }

    // #512 item 4: a verdict for a rule the caller says warns in profile mode is listed as expired whatever its state,
    // in result order, and its state names the reason; the other rules are unaffected.
    [Fact]
    public void Apply_AVerdictForAWarnRuleIsListedAsWarnsInProfileMode_WhateverItsState()
    {
        VerdictCheckResult warnValid = new(Entry("CA1822"), VerdictState.Valid);
        VerdictCheckResult warnGone = new(Entry("CA1822", "M:A.Gone"), VerdictState.Gone);
        VerdictCheckResult blockValid = new(Entry("CA2100"), VerdictState.Valid);
        VerdictCheckResult blockGone = new(Entry("CA2100", "M:A.Gone"), VerdictState.Gone);

        VerdictApplicationResult<string> result = VerdictApplication.Apply<string>(
            [], static _ => _key, static _ => "CA2100", [warnValid, blockValid, warnGone, blockGone], static rule => rule is "CA1822");

        Assert.Equal(
            [(warnValid.Entry, VerdictState.WarnsInProfileMode), (warnGone.Entry, VerdictState.WarnsInProfileMode), (blockGone.Entry, VerdictState.Gone)],
            result.Expired.Select(static r => (r.Entry, r.State)));
    }

    [Fact]
    public void Apply_WithoutAWarnPredicate_ListsOnlyTheNonValidVerdicts()
    {
        VerdictCheckResult valid = new(Entry("CA1822"), VerdictState.Valid);

        VerdictApplicationResult<string> result = VerdictApplication.Apply<string>([], static _ => _key, static _ => "CA2100", [valid]);

        Assert.Empty(result.Expired);
    }

    [Fact]
    public void Apply_KeepsTheOrderOfTheFailingList()
    {
        VerdictApplicationResult<int> result = VerdictApplication.Apply(
            [1, 2, 3, 4],
            static n => n % 2 is 0 ? _key : null,
            static _ => "CA1822",
            [new VerdictCheckResult(Entry("CA1822"), VerdictState.Valid)]);

        Assert.Equal([2, 4], result.Accepted.Select(a => a.Item));
        Assert.Equal([1, 3], result.StillFailing.Select(f => f.Item));
    }

    [Theory]
    [InlineData(VerdictState.Gone, "gone")]
    [InlineData(VerdictState.Changed, "changed")]
    [InlineData(VerdictState.WarnsInProfileMode, "rule warns in profile mode")]
    public void State_GivesTheReportText(VerdictState state, string expected)
        => Assert.Equal(expected, VerdictText.State(state));

    [Fact]
    public void State_ForValid_Throws()
        => _ = Assert.Throws<ArgumentOutOfRangeException>(static () => VerdictText.State(VerdictState.Valid));

    [Fact]
    public void Approved_IsYearMonthDayWhateverTheCulture()
    {
        System.Globalization.CultureInfo previous = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("ar-SA");
        try
        {
            Assert.Equal("2026-10-07", VerdictText.Approved(new DateOnly(2026, 10, 7)));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void FromCompilations_KeyAtAndCheckAllBehaveAsAfterBuild()
    {
        const string Source = "namespace App;\n\ninternal sealed class C\n{\n    internal int M() => 1;\n}\n";
        string root = Path.GetFullPath("/virtual-root");
        string path = root + "/App/C.cs";
        Microsoft.CodeAnalysis.CSharp.CSharpCompilation compilation = VerdictSource.Create(
        [
            Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(Source, path: path, cancellationToken: TestContext.Current.CancellationToken),
        ]);
        VerdictCompilations compilations = VerdictCompilations.FromCompilations([new VerdictProjectCompilation("App", "net10.0", compilation)], root);

        SymbolKey? key = compilations.KeyAt("App/C.cs", 5, 18, ["App"]);

        Assert.NotNull(key);
        Assert.Equal("M:App.C.M~System.Int32", key.Symbol);
        Assert.Matches("^sha256:[0-9a-f]{64}$", key.BodyHash);
        Assert.Empty(compilations.Problems);
        Assert.Null(compilations.KeyAt("App/Other.cs", 1, 1, ["App"]));
        Assert.Null(compilations.KeyAt("App/C.cs", 1, 1, ["App"]));

        VerdictCheckResult valid = Assert.Single(compilations.CheckAll([VerdictSource.Entry("CA1822", key.Symbol, key.BodyHash)], static _ => true));
        VerdictCheckResult changed = Assert.Single(compilations.CheckAll([VerdictSource.Entry("CA1822", key.Symbol, "sha256:" + new string('0', 64))], static _ => true));
        VerdictCheckResult gone = Assert.Single(compilations.CheckAll([VerdictSource.Entry("CA1822", "M:App.C.Nope", key.BodyHash)], static _ => true));
        Assert.Empty(compilations.CheckAll([VerdictSource.Entry("SYA0005", key.Symbol, key.BodyHash)], static id => id is not "SYA0005"));
        Assert.Equal([VerdictState.Valid, VerdictState.Changed, VerdictState.Gone], [valid.State, changed.State, gone.State]);
    }

    private static VerdictProjectCompilation Project(string root, string tfm, string source)
    {
        return new VerdictProjectCompilation("App", tfm, VerdictSource.Create(
        [
            Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(source, path: root + "/" + tfm + "/C.cs", cancellationToken: TestContext.Current.CancellationToken),
        ]));
    }

    [Fact]
    public void FromCompilations_TwoTargetFrameworksOfOneProjectAreOneProjectForTheFailClosedCheck()
    {
        const string Method1 = "namespace App;\n\ninternal sealed class C\n{\n    internal int M() => 1;\n}\n";
        const string Method2 = "namespace App;\n\ninternal sealed class C\n{\n    internal int M() => 2;\n}\n";
        string root = Path.GetFullPath("/virtual-root");
        VerdictCompilations compilations = VerdictCompilations.FromCompilations([Project(root, "net8.0", Method1), Project(root, "net10.0", Method2)], root);
        SymbolKey key = compilations.KeyAt("net8.0/C.cs", 5, 18, ["App"])!;

        VerdictCheckResult result = Assert.Single(compilations.CheckAll([VerdictSource.Entry("CA1822", key.Symbol, key.BodyHash)], static _ => true));

        Assert.Equal(VerdictState.Changed, result.State);
    }
}
