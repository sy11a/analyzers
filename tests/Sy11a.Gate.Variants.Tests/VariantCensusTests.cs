using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Sy11a.Gate.Variants.Tests;

public sealed class VariantCensusTests
{
    private const string FileScoped = "namespace N;";
    private const string BlockScoped = "namespace N { }";

    [Fact]
    public void Count_NoCompilations_HasEveryFamilyAndVariantAtZero_AsTheRegistryOrders()
    {
        VariantCensusResult result = VariantCensus.Count([], "/repo", TestContext.Current.CancellationToken);

        Assert.Equal(0, result.CSharpFiles);
        Assert.Equal(VariantCounters.All.Select(static c => c.Family), result.Families.Select(static f => f.Family), StringComparer.Ordinal);
        for (int i = 0; i < VariantCounters.All.Count; i++)
        {
            VariantCounter counter = VariantCounters.All[i];
            VariantFamilyCount family = result.Families[i];
            Assert.Equal(counter.RuleIds, family.RuleIds, StringComparer.Ordinal);
            Assert.Equal(counter.Variants, family.Counts.Select(static c => c.Key), StringComparer.Ordinal);
            Assert.All(family.Counts, static c => Assert.Equal(0, c.Value));
        }
    }

    [Fact]
    public void Count_SumsSitesAndFilesAcrossTreesAndCompilations()
    {
        Compilation first = Build("a", Tree("/repo/A.cs", FileScoped), Tree("/repo/sub/B.cs", BlockScoped));
        Compilation second = Build("b", Tree("/repo/C.cs", FileScoped));

        VariantCensusResult result = VariantCensus.Count([first, second], "/repo", TestContext.Current.CancellationToken);

        Assert.Equal(3, result.CSharpFiles);
        Assert.Equal(["block-scoped=1", "file-scoped=2"], Row(result, "namespace-style"), StringComparer.Ordinal);
    }

    [Fact]
    public void Count_AFileInTwoCompilations_CountsOnce_WhetherTheSameTreeOrAParsedCopy()
    {
        SyntaxTree shared = Tree("/repo/Shared.cs", FileScoped);
        Compilation net8 = Build("net8", shared, Tree("/repo/Only8.cs", BlockScoped));
        Compilation net10 = Build("net10", shared, Tree("/repo/Only10.cs", BlockScoped));
        Compilation copy = Build("copy", Tree("/repo/Shared.cs", FileScoped));

        VariantCensusResult result = VariantCensus.Count([net8, net10, copy], "/repo", TestContext.Current.CancellationToken);

        Assert.Equal(3, result.CSharpFiles);
        Assert.Equal(["block-scoped=2", "file-scoped=1"], Row(result, "namespace-style"), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("/elsewhere/A.cs")]
    [InlineData("/repo2/A.cs")]
    [InlineData("/rep/A.cs")]
    [InlineData("")]
    [InlineData("A.cs")]
    public void Count_TreesOutsideTheRepositoryRoot_AreSkipped(string path)
    {
        Compilation compilation = Build("a", Tree(path, FileScoped), Tree("/repo/In.cs", BlockScoped));

        VariantCensusResult result = VariantCensus.Count([compilation], "/repo", TestContext.Current.CancellationToken);

        Assert.Equal(1, result.CSharpFiles);
        Assert.Equal(["block-scoped=1", "file-scoped=0"], Row(result, "namespace-style"), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("/repo/obj/Debug/net10.0/A.AssemblyInfo.cs")]
    [InlineData("/repo/bin/Gen.cs")]
    [InlineData("/repo/src/App/obj/x.cs")]
    [InlineData("/repo/src/bin/Debug/x.cs")]
    [InlineData("/repo/obj/bin/x.cs")]
    public void Count_TreesUnderObjOrBin_AreSkipped(string path)
    {
        Compilation compilation = Build("a", Tree(path, FileScoped), Tree("/repo/In.cs", BlockScoped));

        VariantCensusResult result = VariantCensus.Count([compilation], "/repo", TestContext.Current.CancellationToken);

        Assert.Equal(1, result.CSharpFiles);
        Assert.Equal(["block-scoped=1", "file-scoped=0"], Row(result, "namespace-style"), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("/repo/objects/A.cs")]
    [InlineData("/repo/binary/A.cs")]
    [InlineData("/repo/Obj/A.cs")]
    [InlineData("/repo/src/my.obj/A.cs")]
    public void Count_FoldersOnlyNamedLikeObjOrBin_AreKept(string path)
    {
        Compilation compilation = Build("a", Tree(path, FileScoped));

        VariantCensusResult result = VariantCensus.Count([compilation], "/repo", TestContext.Current.CancellationToken);

        Assert.Equal(1, result.CSharpFiles);
    }

    [Theory]
    [InlineData("/repo")]
    [InlineData("/repo/")]
    [InlineData("\\repo")]
    public void Count_RepositoryRoot_IsNormalisedForSeparators(string repository)
    {
        Compilation compilation = Build("a", Tree("/repo/A.cs", FileScoped), Tree("\\repo\\sub\\B.cs", FileScoped));

        VariantCensusResult result = VariantCensus.Count([compilation], repository, TestContext.Current.CancellationToken);

        Assert.Equal(2, result.CSharpFiles);
        Assert.Equal(["block-scoped=0", "file-scoped=2"], Row(result, "namespace-style"), StringComparer.Ordinal);
    }

    [Fact]
    public void Count_EveryFamilyRowKeepsEveryVariantAndTheRuleIds_WhenOnlyOneFamilyHasSites()
    {
        Compilation compilation = Build("a", Tree("/repo/A.cs", "namespace N;\nclass C { int _f; }"));

        VariantCensusResult result = VariantCensus.Count([compilation], "/repo", TestContext.Current.CancellationToken);

        Assert.Equal(VariantCounters.All.Count, result.Families.Count);
        foreach (VariantFamilyCount family in result.Families)
        {
            VariantCounter counter = VariantCounters.All.Single(c => string.Equals(c.Family, family.Family, StringComparison.Ordinal));
            Assert.Equal(counter.Variants, family.Counts.Select(static c => c.Key), StringComparer.Ordinal);
        }

        Assert.Equal(["block-scoped=0", "file-scoped=1"], Row(result, "namespace-style"), StringComparer.Ordinal);
        Assert.Equal(["IDE0161"], result.Families.Single(static f => f.Family is "namespace-style").RuleIds, StringComparer.Ordinal);
    }

    [Fact]
    public void Count_NullArguments_AreRefused()
    {
        _ = Assert.Throws<ArgumentNullException>(() => VariantCensus.Count(null!, "/repo", TestContext.Current.CancellationToken));
        _ = Assert.Throws<ArgumentNullException>(() => VariantCensus.Count([], null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Count_ACancelledToken_StopsBeforeWalkingACompilation()
    {
        Compilation compilation = Build("a", Tree("/repo/A.cs", FileScoped));
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();

        _ = Assert.Throws<OperationCanceledException>(() => VariantCensus.Count([compilation], "/repo", cancelled.Token));
    }

    private static string[] Row(VariantCensusResult result, string family)
        => [.. result.Families.Single(f => string.Equals(f.Family, family, StringComparison.Ordinal)).Counts.Select(static c => c.Key + "=" + c.Value.ToString(CultureInfo.InvariantCulture))];

    private static SyntaxTree Tree(string path, string source)
        => CSharpSyntaxTree.ParseText(source, CSharpParseOptions.Default, path, cancellationToken: TestContext.Current.CancellationToken);

    private static CSharpCompilation Build(string name, params SyntaxTree[] trees)
        => CSharpCompilation.Create(name, trees);
}
