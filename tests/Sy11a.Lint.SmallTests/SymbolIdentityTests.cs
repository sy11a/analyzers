using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Gate.Verdicts;

namespace Sy11a.Lint.SmallTests;

public sealed class SymbolIdentityTests
{
    private const string Members = """
        using System;

        [assembly: CLSCompliant(false)]

        namespace N;

        public class Base
        {
        }

        public class C : Base
        {
            public int First = 1, Second = 2;

            public C()
            {
                First = 10;
            }

            public int Prop
            {
                get { return 1; }
                set { First = value; }
            }

            public int Method(int a)
            {
                Func<int, int> lambda = x => x + 100;
                int Local(int y) => y * 200;
                return lambda(a) + Local(a);
            }

            public enum Colors { Alpha, Beta }
        }
        """;

    private static readonly string[] _mixedDirectiveBody =
    [
        "#if NET8_0",
        "        return 1;",
        "#else",
        "        return 2;",
        "#endif",
    ];

    public static TheoryData<string, string> PositionsAndSymbols()
    {
        TheoryData<string, string> data = [];
        data.Add("First = 10;", "M:N.C.#ctor");
        data.Add("return 1;", "P:N.C.Prop");
        data.Add("First = value;", "P:N.C.Prop");
        data.Add("return lambda(a)", "M:N.C.Method(System.Int32)~System.Int32");
        data.Add("x + 100", "M:N.C.Method(System.Int32)~System.Int32");
        data.Add("y * 200", "M:N.C.Method(System.Int32)~System.Int32");
        data.Add("First = 1,", "F:N.C.First");
        data.Add("Second = 2;", "F:N.C.Second");
        data.Add("Alpha", "F:N.C.Colors.Alpha");
        data.Add("Beta", "F:N.C.Colors.Beta");
        data.Add("Base\n{\n    public int First", "T:N.C");
        return data;
    }

    [Theory]
    [MemberData(nameof(PositionsAndSymbols))]
    public void ContainingSymbol_IsTheInnermostMemberAtThePosition(string marker, string expectedId)
    {
        CSharpCompilation compilation = VerdictSource.Compile(Members);
        SyntaxTree tree = compilation.SyntaxTrees[0];
        int position = VerdictSource.PositionOf(tree, marker);

        ISymbol? symbol = SymbolIdentity.ContainingSymbol(compilation.GetSemanticModel(tree), position);

        Assert.NotNull(symbol);
        Assert.Equal(expectedId, SymbolIdentity.DocumentationId(symbol));
    }

    [Fact]
    public void ContainingSymbol_InATypeButOutsideAnyMember_IsTheType()
    {
        CSharpCompilation compilation = VerdictSource.Compile("public class C : Base { }\npublic class Base { }\n");
        SyntaxTree tree = compilation.SyntaxTrees[0];

        ISymbol? symbol = SymbolIdentity.ContainingSymbol(compilation.GetSemanticModel(tree), VerdictSource.PositionOf(tree, ": Base") + 2);

        Assert.Equal("T:C", SymbolIdentity.DocumentationId(Assert.IsType<ISymbol>(symbol, exactMatch: false)));
    }

    [Theory]
    [InlineData("System;")]
    [InlineData("CLSCompliant(false)")]
    [InlineData("namespace N;")]
    public void ContainingSymbol_OutsideAnyType_IsNull(string marker)
    {
        CSharpCompilation compilation = VerdictSource.Compile(Members);
        SyntaxTree tree = compilation.SyntaxTrees[0];

        Assert.Null(SymbolIdentity.ContainingSymbol(compilation.GetSemanticModel(tree), VerdictSource.PositionOf(tree, marker)));
        Assert.Null(SymbolIdentity.KeyAt(compilation.GetSemanticModel(tree), VerdictSource.PositionOf(tree, marker)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(100000)]
    public void ContainingSymbol_AtAPositionOutsideTheTree_IsNull(int position)
    {
        CSharpCompilation compilation = VerdictSource.Compile(Members);

        Assert.Null(SymbolIdentity.ContainingSymbol(compilation.GetSemanticModel(compilation.SyntaxTrees[0]), position));
    }

    [Fact]
    public void KeyAt_GivesTheDocumentationIdAndTheBodyHashOfTheMember()
    {
        CSharpCompilation compilation = VerdictSource.Compile(Members);
        SyntaxTree tree = compilation.SyntaxTrees[0];

        SymbolKey? key = SymbolIdentity.KeyAt(compilation.GetSemanticModel(tree), VerdictSource.PositionOf(tree, "x + 100"));

        Assert.NotNull(key);
        Assert.Equal("M:N.C.Method(System.Int32)~System.Int32", key.Symbol);
        Assert.Equal(VerdictSource.HashOf(compilation, "M:N.C.Method(System.Int32)"), key.BodyHash);
    }

    [Fact]
    public void BodyHash_HasTheShaPrefixAndSixtyFourLowercaseHexDigits()
    {
        CSharpCompilation compilation = VerdictSource.Compile(Members);

        Assert.Matches("^sha256:[0-9a-f]{64}$", VerdictSource.HashOf(compilation, "M:N.C.Method(System.Int32)"));
        Assert.Matches("^sha256:[0-9a-f]{64}$", VerdictSource.HashOf(compilation, "T:N.C"));
        Assert.Matches("^sha256:[0-9a-f]{64}$", VerdictSource.HashOf(compilation, "F:N.C.First"));
    }

    [Fact]
    public void BodyHash_IsTheSameForTheSameSourceAndDiffersBetweenMembers()
    {
        CSharpCompilation first = VerdictSource.Compile(Members);
        CSharpCompilation second = VerdictSource.Compile(Members);

        Assert.Equal(VerdictSource.HashOf(first, "P:N.C.Prop"), VerdictSource.HashOf(second, "P:N.C.Prop"));
        Assert.NotEqual(VerdictSource.HashOf(first, "P:N.C.Prop"), VerdictSource.HashOf(first, "M:N.C.Method(System.Int32)"), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("int M()\n    {\n        return 1;\n    }")]
    [InlineData("int   M ( )   {   return    1 ;   }")]
    [InlineData("int M()\n{\n\n\n    return\n        1\n        ;\n}")]
    [InlineData("int M() // trailing comment\n    {\n        // a new comment\n        return 1; /* inline */\n    }")]
    [InlineData("/// <summary>Docs.</summary>\n    int M() { return 1; }")]
    public void BodyHash_KeepsItsValueWhenOnlyWhitespaceAndCommentsChange(string variant)
    {
        string baseline = HashOfM("int M() { return 1; }");

        Assert.Equal(baseline, HashOfM(variant));
    }

    [Theory]
    [InlineData("int M() { return 2; }")]
    [InlineData("int Renamed() { return 1; }")]
    [InlineData("int M() { return 1 + 0; }")]
    [InlineData("long M() { return 1; }")]
    [InlineData("int M() { var x = 1; return x; }")]
    [InlineData("int M() { return \"1\".Length; }")]
    public void BodyHash_ChangesWhenATokenChanges(string variant)
    {
        string baseline = HashOfM("int M() { return 1; }");

        Assert.NotEqual(baseline, HashOfAny(variant), StringComparer.Ordinal);
    }

    [Fact]
    public void BodyHash_ChangesWhenAnIdentifierOrLiteralInsideABodyChanges()
    {
        string original = HashOfM("int M() { int total = 5; return total; }");

        Assert.NotEqual(original, HashOfM("int M() { int sum = 5; return sum; }"), StringComparer.Ordinal);
        Assert.NotEqual(original, HashOfM("int M() { int total = 6; return total; }"), StringComparer.Ordinal);
    }

    [Fact]
    public void BodyHash_ChangesWhenAPreprocessorConditionChanges()
    {
        string net8 = HashOfM(ConditionalBody("NET8_0"));
        string net9 = HashOfM(ConditionalBody("NET9_0"));

        Assert.NotEqual(net8, net9, StringComparer.Ordinal);
    }

    [Fact]
    public void BodyHash_IsTheSameWhateverPreprocessorSymbolsTheSourceIsParsedWith()
    {
        string source = Wrap(string.Join('\n', ["int M()", "    {", .. _mixedDirectiveBody, "    }"]));
        string withSymbol = HashWith(source, CSharpParseOptions.Default.WithPreprocessorSymbols("NET8_0"));
        string without = HashWith(source, CSharpParseOptions.Default);
        string other = HashWith(source, CSharpParseOptions.Default.WithPreprocessorSymbols("NET9_0", "OTHER"));

        Assert.Equal(withSymbol, without);
        Assert.Equal(withSymbol, other);
    }

    [Fact]
    public void BodyHash_OfAPartialMember_IsTheSameWhicheverPartTheSymbolCameFrom()
    {
        SyntaxTree definition = CSharpSyntaxTree.ParseText("public partial class C { partial void P(int a); }", path: "/virtual/A.cs", cancellationToken: TestContext.Current.CancellationToken);
        SyntaxTree implementation = CSharpSyntaxTree.ParseText("public partial class C { partial void P(int a) { _ = a; } }", path: "/virtual/B.cs", cancellationToken: TestContext.Current.CancellationToken);
        CSharpCompilation compilation = VerdictSource.Create([definition, implementation]);
        IMethodSymbol symbol = Assert.IsType<IMethodSymbol>(Assert.Single(compilation.GetTypeByMetadataName("C")!.GetMembers("P")), exactMatch: false);

        IMethodSymbol definitionPart = symbol.PartialDefinitionPart ?? symbol;
        IMethodSymbol implementationPart = symbol.PartialImplementationPart ?? symbol;

        Assert.NotSame(definitionPart, implementationPart);
        Assert.Equal(SymbolIdentity.BodyHash(definitionPart), SymbolIdentity.BodyHash(implementationPart));
        Assert.Equal(SymbolIdentity.DocumentationId(definitionPart), SymbolIdentity.DocumentationId(implementationPart));
    }

    [Fact]
    public void BodyHash_OfAPartialMember_ChangesWhenTheImplementationChanges()
    {
        string before = PartialHash("{ _ = a; }");
        string after = PartialHash("{ _ = a + 1; }");

        Assert.NotEqual(before, after, StringComparer.Ordinal);
    }

    [Fact]
    public void BodyHash_OfAFieldWithTwoDeclarators_IsTheOneOfTheWholeDeclaration()
    {
        CSharpCompilation compilation = VerdictSource.Compile("public class C { public int A = 1, B = 2; }");

        Assert.Equal(VerdictSource.HashOf(compilation, "F:C.A"), VerdictSource.HashOf(compilation, "F:C.B"));
    }

    private static string PartialHash(string body)
    {
        SyntaxTree definition = CSharpSyntaxTree.ParseText("public partial class C { partial void P(int a); }", path: "/virtual/A.cs", cancellationToken: TestContext.Current.CancellationToken);
        SyntaxTree implementation = CSharpSyntaxTree.ParseText($"public partial class C {{ partial void P(int a) {body} }}", path: "/virtual/B.cs", cancellationToken: TestContext.Current.CancellationToken);
        CSharpCompilation compilation = VerdictSource.Create([definition, implementation]);
        return SymbolIdentity.BodyHash(Assert.Single(compilation.GetTypeByMetadataName("C")!.GetMembers("P")));
    }

    private static string ConditionalBody(string symbol)
        => $"int M()\n    {{\n#if {symbol}\n        return 1;\n#else\n        return 2;\n#endif\n    }}";

    private static string Wrap(string member) => $"namespace N;\n\npublic class C\n{{\n    {member}\n}}\n";

    private static string HashOfM(string member)
        => VerdictSource.HashOf(VerdictSource.Compile(Wrap(member)), "M:N.C.M");

    private static string HashOfAny(string member)
    {
        CSharpCompilation compilation = VerdictSource.Compile(Wrap(member));
        INamedTypeSymbol type = compilation.GetTypeByMetadataName("N.C")!;
        return SymbolIdentity.BodyHash(type.GetMembers().First(m => m.Kind is SymbolKind.Method && !m.IsImplicitlyDeclared));
    }

    private static string HashWith(string source, CSharpParseOptions options)
        => VerdictSource.HashOf(VerdictSource.Compile(options, source), "M:N.C.M");
}
