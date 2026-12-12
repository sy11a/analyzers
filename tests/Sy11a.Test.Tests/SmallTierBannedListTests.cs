using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class SmallTierBannedListTests
{
    private const string Source = """
        using Ns;

        namespace Ns
        {
            public class A { }
            public class B { }
            public class C { }
            public class D { }

            public class Holder
            {
                public void Do() { }
                public int Prop => 0;

                public class Inner
                {
                    public void Deep() { }
                }
            }

            public static class Ext
            {
                public static void Ban(this string s) { }
                public static void Gm<T>(T x) { }
            }

            public class G<T>
            {
                public void M() { }
            }
        }

        namespace Outer.Inner.Deep
        {
            public class Leaf
            {
                public void M() { }
            }
        }

        public class Globalc
        {
            public void M() { }
        }

        public class Use
        {
            public void U(int prm)
            {
                int local = 1;
                "a".Ban();
            }
        }
        """;

    private static readonly CSharpCompilation _compilation = InMemoryCompilation.Compile(("/repo/Source.cs", Source));

    private static INamedTypeSymbol Type(string metadataName)
        => _compilation.GetTypeByMetadataName(metadataName) ?? throw new InvalidOperationException(metadataName);

    private static ISymbol Member(string typeName, string memberName)
        => Type(typeName).GetMembers(memberName).Single();

    private static SmallTierBannedList List(params string[] lines) => SmallTierBannedList.Parse([string.Join('\n', lines)]);

    [Fact]
    public void Parse_TrimsLines_SkipsBlanksAndComments_AndTakesTheIdBeforeTheFirstSemicolon()
    {
        SmallTierBannedList list = SmallTierBannedList.Parse(["\r\n   \r\n// T:Ns.C\r\n  T:Ns.A ; a message; with more\r\n\tT:Ns.B\t\r\n"]);

        Assert.True(list.IsBanned(Type("Ns.A")));
        Assert.True(list.IsBanned(Type("Ns.B")));
        Assert.False(list.IsBanned(Type("Ns.C")));
        Assert.False(list.IsBanned(Type("Ns.D")));
    }

    [Fact]
    public void Parse_UnitesTheIdsOfSeveralFileTexts()
    {
        SmallTierBannedList list = SmallTierBannedList.Parse(["T:Ns.A;first", "T:Ns.D"]);

        Assert.True(list.IsBanned(Type("Ns.A")));
        Assert.True(list.IsBanned(Type("Ns.D")));
        Assert.False(list.IsBanned(Type("Ns.B")));
    }

    [Fact]
    public void IsBanned_MatchesAType()
    {
        SmallTierBannedList list = List("T:Ns.A");

        Assert.True(list.IsBanned(Type("Ns.A")));
        Assert.False(list.IsBanned(Type("Ns.B")));
    }

    [Fact]
    public void IsBanned_MatchesAMethod_AndOnlyThatMethod()
    {
        SmallTierBannedList list = List("M:Ns.Holder.Do");

        Assert.True(list.IsBanned(Member("Ns.Holder", "Do")));
        Assert.False(list.IsBanned(Member("Ns.Holder", "Prop")));
        Assert.False(list.IsBanned(Type("Ns.Holder")));
    }

    [Fact]
    public void IsBanned_MatchesAnExtensionMethodCalledInReducedForm_ThroughReducedFrom()
    {
        SmallTierBannedList list = List("M:Ns.Ext.Ban(System.String)");
        SyntaxTree tree = _compilation.SyntaxTrees.Single();
        InvocationExpressionSyntax call = tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>().Single();

        IMethodSymbol reduced = Assert.IsType<IMethodSymbol>(_compilation.GetSemanticModel(tree).GetSymbolInfo(call, TestContext.Current.CancellationToken).Symbol, exactMatch: false);

        Assert.NotNull(reduced.ReducedFrom);
        Assert.True(list.IsBanned(reduced));
    }

    [Fact]
    public void IsBanned_MatchesAProperty()
    {
        SmallTierBannedList list = List("P:Ns.Holder.Prop");

        Assert.True(list.IsBanned(Member("Ns.Holder", "Prop")));
        Assert.False(list.IsBanned(Member("Ns.Holder", "Do")));
    }

    [Fact]
    public void IsBanned_MatchesAMemberOfABannedType_AndAMemberOfItsNestedType()
    {
        SmallTierBannedList list = List("T:Ns.Holder");

        Assert.True(list.IsBanned(Member("Ns.Holder", "Do")));
        Assert.True(list.IsBanned(Member("Ns.Holder", "Prop")));
        Assert.True(list.IsBanned(Member("Ns.Holder+Inner", "Deep")));
        Assert.False(list.IsBanned(Member("Ns.G`1", "M")));
    }

    [Fact]
    public void IsBanned_MatchesATypeAndItsMembersInABannedNamespace_GoingUpTheNamespaces()
    {
        SmallTierBannedList list = List("N:Outer.Inner");

        Assert.True(list.IsBanned(Type("Outer.Inner.Deep.Leaf")));
        Assert.True(list.IsBanned(Member("Outer.Inner.Deep.Leaf", "M")));
        Assert.False(list.IsBanned(Type("Ns.A")));
        Assert.False(list.IsBanned(Member("Ns.Holder", "Do")));
    }

    [Fact]
    public void IsBanned_MatchesAGenericMethod_ThroughItsOriginalDefinition()
    {
        SmallTierBannedList list = List("M:Ns.Ext.Gm``1(``0)");
        IMethodSymbol original = Assert.IsType<IMethodSymbol>(Member("Ns.Ext", "Gm"), exactMatch: false);
        IMethodSymbol constructed = original.Construct(_compilation.GetSpecialType(SpecialType.System_Int32));

        Assert.NotSame(original, constructed);
        Assert.True(list.IsBanned(constructed));
        Assert.True(list.IsBanned(original));
    }

    [Fact]
    public void IsBanned_MatchesAGenericType_AndItsMembers_ThroughTheOriginalDefinition()
    {
        SmallTierBannedList list = List("T:Ns.G`1");
        INamedTypeSymbol constructed = Type("Ns.G`1").Construct(_compilation.GetSpecialType(SpecialType.System_Int32));

        Assert.True(list.IsBanned(constructed));
        Assert.True(list.IsBanned(constructed.GetMembers("M").Single()));
    }

    [Fact]
    public void IsBanned_NeverMatchesAClassInTheGlobalNamespace_ThroughTheGlobalNamespaceId()
    {
        SmallTierBannedList list = List("N:", "N:Global", "T:Ns.A");

        Assert.False(list.IsBanned(Type("Globalc")));
        Assert.False(list.IsBanned(Member("Globalc", "M")));
    }

    [Fact]
    public void IsBanned_NeverMatchesALocalOrAParameter()
    {
        SmallTierBannedList list = List("T:Ns.A", "N:Ns", "M:Use.U(System.Int32)");
        SyntaxTree tree = _compilation.SyntaxTrees.Single();
        SemanticModel model = _compilation.GetSemanticModel(tree);
        SyntaxNode root = tree.GetRoot(TestContext.Current.CancellationToken);
        ISymbol local = model.GetDeclaredSymbol(root.DescendantNodes().OfType<VariableDeclaratorSyntax>().Single(), TestContext.Current.CancellationToken)!;
        ISymbol parameter = model.GetDeclaredSymbol(root.DescendantNodes().OfType<ParameterSyntax>().Single(static p => p.Identifier.Text is "prm"), TestContext.Current.CancellationToken)!;

        Assert.False(list.IsBanned(local));
        Assert.False(list.IsBanned(parameter));
    }

    [Fact]
    public void Load_ReturnsAListWithASymbolOfTheSmallFileAndOneOfTheMediumFile_AndTheSameInstanceTwice()
    {
        CSharpCompilation compilation = InMemoryCompilation.Compile(("/repo/Process.cs", "namespace System.Diagnostics { public class Process { public void Kill() { } } }"));
        INamedTypeSymbol process = compilation.GetTypeByMetadataName("System.Diagnostics.Process")!;
        IPropertySymbol now = (IPropertySymbol)compilation.GetSpecialType(SpecialType.System_DateTime).GetMembers("Now").Single();

        SmallTierBannedList first = SmallTierBannedListResource.Load();
        SmallTierBannedList second = SmallTierBannedListResource.Load();

        Assert.Same(first, second);
        Assert.True(first.IsBanned(now));
        Assert.True(first.IsBanned(process));
        Assert.True(first.IsBanned(process.GetMembers("Kill").Single()));
        Assert.False(first.IsBanned(compilation.GetSpecialType(SpecialType.System_String)));
    }
}
