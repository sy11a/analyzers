using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Sy11a.Test.Tests;

public sealed class SmallCandidateFinderTests
{
    private const string Root = "/repo";

    // Outside the repository root, so none of it is a test class of the scan. Lib.Banned is the banned type.
    private const string Support = """
        namespace Xunit
        {
            public class FactAttribute : System.Attribute { }
            public class TheoryAttribute : FactAttribute { }
        }

        namespace Lib
        {
            public static class Banned
            {
                public const int Value = 1;
                public static int Now() => 0;
            }

            public sealed class MarkAttribute : System.Attribute
            {
                public MarkAttribute(int value) { }
            }
        }
        """;

    private static readonly SmallTierBannedList _banned = SmallTierBannedList.Parse(["T:Lib.Banned"]);

    private static SmallCandidateScan Scan(params (string Path, string Text)[] files)
        => Scan(references: [], _banned, files);

    private static SmallCandidateScan Scan(MetadataReference[] references, SmallTierBannedList banned, params (string Path, string Text)[] files)
    {
        CSharpCompilation compilation = InMemoryCompilation.Compile(references, [("/other/Support.cs", Support), .. files]);
        return SmallCandidateFinder.Scan(compilation, banned, Root, TestContext.Current.CancellationToken);
    }

    private static SmallCandidateScan Scan(string source) => Scan(("/repo/T.cs", source));

    private static SmallCandidate Single(SmallCandidateScan scan) => Assert.Single(scan.Candidates);

    [Fact]
    public void ATestClassInABlockScopedNamespace_IsFound()
    {
        SmallCandidateScan scan = Scan("namespace Ns { public class T { [Xunit.Fact] public void F() { } } }");

        SmallCandidate candidate = Single(scan);
        Assert.Equal("Ns.T", candidate.ClassName);
        Assert.Equal("T.cs", candidate.Path);
        Assert.Equal(1, candidate.TestCount);
        Assert.Equal(1, scan.TestClassCount);
    }

    [Fact]
    public void ATestClassInAFileScopedNamespace_IsFound()
    {
        SmallCandidateScan scan = Scan("namespace Ns;\npublic class T { [Xunit.Theory] public void F() { } }");

        SmallCandidate candidate = Single(scan);
        Assert.Equal("Ns.T", candidate.ClassName);
        Assert.Equal(2, candidate.Line);
    }

    [Fact]
    public void ANestedTestClass_IsFound()
    {
        SmallCandidateScan scan = Scan("namespace Ns { public class Outer { public class T { [Xunit.Fact] public void F() { } } } }");

        Assert.Equal("Ns.Outer.T", Single(scan).ClassName);
        Assert.Equal(1, scan.TestClassCount);
    }

    [Fact]
    public void APartialClassAcrossTwoFiles_CountsOnce_WithTheIdentifierLineOfTheSmallestPart()
    {
        SmallCandidateScan scan = Scan(
            ("/repo/Z.cs", "namespace Ns;\npublic partial class T\n{\n    [Xunit.Fact] public void G() { }\n}\n"),
            ("/repo/A.cs", "namespace Ns;\n[System.Obsolete]\npublic partial class T\n{\n    [Xunit.Fact] public void F() { }\n}\n"));

        SmallCandidate candidate = Single(scan);
        Assert.Equal("A.cs", candidate.Path);
        Assert.Equal(3, candidate.Line);
        Assert.Equal(2, candidate.TestCount);
        Assert.Equal(1, scan.TestClassCount);
    }

    [Fact]
    public void AnAbstractClass_IsNotACandidate_ButAConcreteClassInheritingAllItsTestsIs()
    {
        SmallCandidateScan scan = Scan("namespace Ns { public abstract class Base { [Xunit.Fact] public void F() { } [Xunit.Fact] public void G() { } } public class Derived : Base { } }");

        SmallCandidate candidate = Single(scan);
        Assert.Equal("Ns.Derived", candidate.ClassName);
        Assert.Equal(2, candidate.TestCount);
        Assert.Equal(1, scan.TestClassCount);
    }

    [Fact]
    public void AnAttributeDerivedFromFactAttribute_Counts()
    {
        SmallCandidateScan scan = Scan("namespace Ns { public class MyFact : Xunit.FactAttribute { } public class T { [MyFact] public void F() { } } }");

        Assert.Equal("Ns.T", Single(scan).ClassName);
    }

    [Fact]
    public void AClassWithoutATestMethod_IsNotATestClass()
    {
        SmallCandidateScan scan = Scan("namespace Ns { public class Helper { public void F() { } } }");

        Assert.Empty(scan.Candidates);
        Assert.Equal(0, scan.TestClassCount);
    }

    [Fact]
    public void AFactVirtualOverriddenByAFactOverride_CountsOnce()
    {
        SmallCandidateScan scan = Scan("namespace Ns { public class B { [Xunit.Fact] public virtual void M() { } } public class D : B { [Xunit.Fact] public override void M() { } } }");

        Assert.Equal(2, scan.TestClassCount);
        Assert.Equal(1, scan.Candidates.Single(static c => c.ClassName is "Ns.B").TestCount);
        Assert.Equal(1, scan.Candidates.Single(static c => c.ClassName is "Ns.D").TestCount);
    }

    [Fact]
    public void AClassOutsideTheRepositoryRoot_IsIgnored()
    {
        SmallCandidateScan scan = Scan(("/other/T.cs", "namespace Ns { public class T { [Xunit.Fact] public void F() { } } }"));

        Assert.Empty(scan.Candidates);
        Assert.Equal(0, scan.TestClassCount);
    }

    [Theory]
    [InlineData("", "Lib.Banned.Now();")]
    [InlineData("private static void H() { Lib.Banned.Now(); }", "H();")]
    [InlineData("private readonly int _x = Lib.Banned.Now();", "")]
    [InlineData("", "_ = typeof(Lib.Banned);")]
    [InlineData("private static void H(Lib.Banned b) { }", "H(null);")]
    public void ABannedSymbolInTheClass_MakesItNoCandidate_ButCountsItAsATestClass(string members, string body)
    {
        SmallCandidateScan scan = Scan($"namespace Ns {{ public class T {{ {members} [Xunit.Fact] public void F() {{ {body} }} }} }}");

        Assert.Empty(scan.Candidates);
        Assert.Equal(1, scan.TestClassCount);
    }

    [Fact]
    public void ABannedSymbolInAConstructorInitializer_MakesItNoCandidate()
    {
        SmallCandidateScan scan = Scan("namespace Ns { public class Base { protected Base(int x) { } } public class T : Base { public T() : base(Lib.Banned.Now()) { } [Xunit.Fact] public void F() { } } }");

        Assert.DoesNotContain(scan.Candidates, static c => c.ClassName is "Ns.T");
        Assert.Equal(1, scan.TestClassCount);
    }

    [Fact]
    public void ABannedSymbolInAnAttributeArgument_MakesItNoCandidate()
    {
        SmallCandidateScan scan = Scan("namespace Ns { [Lib.Mark(Lib.Banned.Value)] public class T { [Xunit.Fact] public void F() { } } }");

        Assert.Empty(scan.Candidates);
        Assert.Equal(1, scan.TestClassCount);
    }

    [Fact]
    public void ABannedSymbolInAFixture_ReachedThroughAField_MakesItNoCandidate()
    {
        SmallCandidateScan scan = Scan("namespace Ns { public class Fixture { public int X = Lib.Banned.Now(); } public class T { private readonly Fixture _f = new(); [Xunit.Fact] public void F() { } } }");

        Assert.Empty(scan.Candidates);
        Assert.Equal(1, scan.TestClassCount);
    }

    [Fact]
    public void ABannedSymbolInABaseClass_MakesItNoCandidate()
    {
        SmallCandidateScan scan = Scan("namespace Ns { public class Base { public Base() { Lib.Banned.Now(); } } public class T : Base { [Xunit.Fact] public void F() { } } }");

        Assert.Empty(scan.Candidates);
        Assert.Equal(1, scan.TestClassCount);
    }

    [Fact]
    public void ABannedSymbolInAHelperTypeInAnotherFile_MakesItNoCandidate()
    {
        SmallCandidateScan scan = Scan(
            ("/repo/Helper.cs", "namespace Ns { public static class Helper { public static int Go() => Lib.Banned.Now(); } }"),
            ("/repo/T.cs", "namespace Ns { public class T { [Xunit.Fact] public void F() { Helper.Go(); } } }"));

        Assert.DoesNotContain(scan.Candidates, static c => c.ClassName is "Ns.T");
        Assert.Equal(1, scan.TestClassCount);
    }

    [Fact]
    public void ACleanClassWithCleanHelpers_IsACandidate()
    {
        SmallCandidateScan scan = Scan(
            ("/repo/Helper.cs", "namespace Ns { public static class Helper { public static int Go() => 1; } public class Fixture { public int X = 2; } }"),
            ("/repo/T.cs", "namespace Ns { public class T { private readonly Fixture _f = new(); [Xunit.Fact] public void F() { H(); Helper.Go(); } private void H() { } } }"));

        Assert.Equal("Ns.T", Single(scan).ClassName);
    }

    [Fact]
    public void ACallIntoAReferencedAssembly_IsNotScanned_OnlyNamesInTheSourceCount()
    {
        CSharpCompilation library = InMemoryCompilation.Compile(("/lib/Library.cs", "namespace Ext { public static class Helper { public static object Go() => System.DateTime.Now; } }"));
        SmallTierBannedList banned = SmallTierBannedList.Parse(["P:System.DateTime.Now"]);

        SmallCandidateScan scan = Scan(
            [library.ToMetadataReference()],
            banned,
            ("/repo/T.cs", "namespace Ns { public class T { [Xunit.Fact] public void F() { Ext.Helper.Go(); } } }"));

        Assert.Equal("Ns.T", Single(scan).ClassName);
    }

    [Fact]
    public void MutuallyRecursiveHelpers_AndASelfReferencingClass_Terminate()
    {
        SmallCandidateScan scan = Scan("namespace Ns { public class T { public static int S; [Xunit.Fact] public void F() { A(); _ = nameof(T); _ = T.S; _ = new T(); } private void A() { B(); } private void B() { A(); } } }");

        Assert.Equal("Ns.T", Single(scan).ClassName);
    }

    [Fact]
    public void MutuallyRecursiveHelpers_StillFindTheBannedSymbolBehindThem()
    {
        SmallCandidateScan scan = Scan("namespace Ns { public class T { [Xunit.Fact] public void F() { A(); } private void A() { B(); } private void B() { A(); Lib.Banned.Now(); } } }");

        Assert.Empty(scan.Candidates);
        Assert.Equal(1, scan.TestClassCount);
    }

    [Fact]
    public void Candidates_AreOrderedByClassNameOrdinally_WithARepoRelativePath_AndTestClassCountCountsEveryTestClass()
    {
        SmallCandidateScan scan = Scan(
            ("/repo/tests/Zeta.cs", "namespace Ns { public class Zeta { [Xunit.Fact] public void F() { } } }"),
            ("/repo/tests/alpha.cs", "namespace Ns { public class alpha { [Xunit.Fact] public void F() { } } }"),
            ("/repo/tests/Dirty.cs", "namespace Ns { public class Dirty { [Xunit.Fact] public void F() { Lib.Banned.Now(); } } }"));

        Assert.Equal(["Ns.Zeta", "Ns.alpha"], scan.Candidates.Select(static c => c.ClassName), StringComparer.Ordinal);
        Assert.Equal(["tests/Zeta.cs", "tests/alpha.cs"], scan.Candidates.Select(static c => c.Path), StringComparer.Ordinal);
        Assert.Equal(3, scan.TestClassCount);
    }
}
