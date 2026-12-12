using Microsoft.CodeAnalysis;
using Sy11a.Metrics;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// Values known by hand, and the single-symbol entry point against the whole-compilation one.
/// </summary>
public sealed class ValueTests
{
    private static (Compilation Compilation, MetricsContext Context) Setup(string source)
    {
        Compilation compilation = NetAnalyzersHarness.Compile(source);
        return (compilation, new MetricsContext(compilation, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("public int M(int a) { return a; }", 1)]
    [InlineData("public int M(int a) { if (a > 0) { a++; } if (a > 5) { a--; } return a; }", 3)]
    [InlineData("public int M(int a) { for (int i = 0; i < a; i++) { if (i > 2) { a++; } } return a; }", 3)]
    [InlineData("public int M(int a) { while (a > 0) { a--; } return a; }", 2)]
    public void MethodCyclomaticComplexityIsOnePlusItsBranches(string method, int expected)
    {
        (_, MetricsContext context) = Setup($"public class C {{ {method} }}");

        CodeMetricData data = NetAnalyzersHarness.Find(CodeMetricData.Compute(context), "M");

        Assert.Equal(expected, data.CyclomaticComplexity);
        Assert.Equal(SymbolKind.Method, data.Symbol.Kind);
        Assert.Null(data.DepthOfInheritance);
    }

    [Fact]
    public void TypeCyclomaticComplexityIsTheSumOfItsMembers()
    {
        (_, MetricsContext context) = Setup("public class C { public int A(int a) { return a; } public int B(int a) { if (a > 0) { a++; } if (a > 5) { a--; } return a; } }");

        CodeMetricData type = NetAnalyzersHarness.Find(CodeMetricData.Compute(context), "C");

        Assert.Equal(4, type.CyclomaticComplexity);
        Assert.Equal(["A", "B"], type.Children.Select(c => c.Symbol.Name).Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void DepthOfInheritanceCountsSourceBaseTypesAndNotSystemOnes()
    {
        (_, MetricsContext context) = Setup("public class A { } public class B : A { } public class C : B { } public class E : System.ApplicationException { }");
        CodeMetricData root = CodeMetricData.Compute(context);

        Assert.Equal(0, NetAnalyzersHarness.Find(root, "A").DepthOfInheritance);
        Assert.Equal(1, NetAnalyzersHarness.Find(root, "B").DepthOfInheritance);
        Assert.Equal(2, NetAnalyzersHarness.Find(root, "C").DepthOfInheritance);
        Assert.Equal(0, NetAnalyzersHarness.Find(root, "E").DepthOfInheritance);
    }

    [Fact]
    public void CoupledNamedTypesAreTheDistinctTypesAMethodUses()
    {
        (_, MetricsContext context) = Setup("public class X { } public class Y { } public class C { public X M(Y a, Y b) { return new X(); } }");

        CodeMetricData method = NetAnalyzersHarness.Find(CodeMetricData.Compute(context), "M");

        Assert.Equal(["X", "Y"], method.CoupledNamedTypes.Select(t => t.Name).Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void GenericArgumentsOfAnAlreadySeenGenericTypeStillCouple()
    {
        Compilation compilation = NetAnalyzersHarness.Compile(ParitySources.GenericCoupling);

        CodeMetricData method = NetAnalyzersHarness.Find(CodeMetricData.Compute(new MetricsContext(compilation, TestContext.Current.CancellationToken)), "Method");

        string[] coupled = [.. method.CoupledNamedTypes.Select(t => t.Name)];
        Assert.Contains("Foo", coupled, StringComparer.Ordinal);
        Assert.Contains("Bar", coupled, StringComparer.Ordinal);
        Assert.Contains("Baz", coupled, StringComparer.Ordinal);
    }

    private const string ImmutableArrayOfT = "System.Collections.Immutable.ImmutableArray<T>";

    // A user collection type with its own builder, whose Create takes the elements as a span.
    private const string Bag = """
        using System;
        using System.Collections.Generic;
        using System.Runtime.CompilerServices;

        [CollectionBuilder(typeof(Bag), nameof(Bag.Create))]
        public sealed class Bag
        {
            public static Bag Create(ReadOnlySpan<int> items) => new();

            public IEnumerator<int> GetEnumerator() => throw new NotSupportedException();
        }
        """;

    // #1330: the span Roslyn 5.12 passes to the builder of a `[CollectionBuilder]` target (the implicit elements placeholder) does
    // not couple; the target, a span the author writes, the `with(...)` arguments and a non-builder target still do. The expected
    // value is the coupled types' display strings in ordinal order, joined by ", ".
    public static TheoryData<string, string> CollectionExpressionCouplings { get; } = new()
    {
        { "public static ImmutableArray<string> M() => [];", ImmutableArrayOfT },
        { "public static int M() { Bag b = [1, 2]; return 0; }", "Bag" },
        { "public static void M(string x) { ReadOnlySpan<string> s = [x]; ImmutableArray<string> a = [x]; }", ImmutableArrayOfT + ", System.ReadOnlySpan<T>" },
        {
            "public static ImmutableHashSet<string> M(string x) => [with(StringComparer.Ordinal), x];",
            "System.Collections.Generic.IEqualityComparer<T>, System.Collections.Immutable.ImmutableHashSet<T>, System.StringComparer"
        },
        { "public static List<string> M(string x) => [x];", "System.Collections.Generic.List<T>" },
    };

    [Theory]
    [MemberData(nameof(CollectionExpressionCouplings))]
    public void ACollectionExpressionCouplesToItsTargetButNotToTheBuildersElementSpan(string method, string expected)
    {
        string user = "using System;\nusing System.Collections.Generic;\nusing System.Collections.Immutable;\n\npublic static class C\n{\n    " + method + "\n}\n";
        MetadataReference immutable = MetadataReference.CreateFromFile(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System.Collections.Immutable.dll"));
        Compilation compilation = DependencyHarness.Compile([("/src/Bag.cs", Bag), ("/src/C.cs", user)], [immutable], TestContext.Current.CancellationToken);
        DependencyHarness.AssertCompiles(compilation, TestContext.Current.CancellationToken);

        CodeMetricData data = NetAnalyzersHarness.Find(CodeMetricData.Compute(new MetricsContext(compilation, TestContext.Current.CancellationToken)), "M");

        Assert.Equal(expected, string.Join(", ", data.CoupledNamedTypes.Select(t => t.ToDisplayString()).Order(StringComparer.Ordinal)));
    }

    [Fact]
    public void CompilerGeneratedAndGeneratedCodeTypesDoNotCouple()
    {
        (_, MetricsContext context) = Setup(ParitySources.GeneratedTypes);
        CodeMetricData root = CodeMetricData.Compute(context);

        CodeMetricData user = NetAnalyzersHarness.Find(root, "FilterUser");

        string[] coupled = [.. user.CoupledNamedTypes.Select(t => t.Name)];
        Assert.Contains("OrdinaryType", coupled, StringComparer.Ordinal);
        Assert.DoesNotContain("MarkedType", coupled, StringComparer.Ordinal);
        Assert.DoesNotContain("EmittedType", coupled, StringComparer.Ordinal);
        Assert.Empty(NetAnalyzersHarness.Find(root, "GetMarked").CoupledNamedTypes);
        Assert.Empty(NetAnalyzersHarness.Find(root, "GetEmitted").CoupledNamedTypes);
    }

    [Fact]
    public void ComputeDoesNotThrowOnACompilationWithErrors()
    {
        Compilation compilation = SubjectCompilation.CreateUnchecked(
            ["[Missing] public class C { [Missing(1)] public int F; [Missing] public int M([Missing] int a) { return a; } [Missing] public int P { get; set; } }"],
            TestContext.Current.CancellationToken);
        Assert.Contains(compilation.GetDiagnostics(TestContext.Current.CancellationToken), d => d.Severity is DiagnosticSeverity.Error);

        CodeMetricData root = CodeMetricData.Compute(new MetricsContext(compilation, TestContext.Current.CancellationToken));

        Assert.Equal(1, NetAnalyzersHarness.Find(root, "M").CyclomaticComplexity);
    }

    [Theory]
    [InlineData("Lambdas")]
    [InlineData("Catch")]
    [InlineData("SwitchExpression")]
    public void ComputeOfOneMethodEqualsTheSameMethodInsideTheWholeCompilation(string methodName)
    {
        Compilation compilation = NetAnalyzersHarness.Compile(ParitySources.Flow);
        MetricsContext context = new(compilation, TestContext.Current.CancellationToken);
        CodeMetricData inTree = NetAnalyzersHarness.Find(CodeMetricData.Compute(context), methodName);

        CodeMetricData alone = CodeMetricData.Compute(inTree.Symbol, new MetricsContext(compilation, TestContext.Current.CancellationToken));

        AssertSame(inTree, alone);
    }

    [Fact]
    public void ComputeOfOneTypeEqualsTheSameTypeInsideTheWholeCompilation()
    {
        Compilation compilation = NetAnalyzersHarness.Compile(ParitySources.Members);
        CodeMetricData inTree = NetAnalyzersHarness.Find(CodeMetricData.Compute(new MetricsContext(compilation, TestContext.Current.CancellationToken)), "Circle");

        CodeMetricData alone = CodeMetricData.Compute(inTree.Symbol, new MetricsContext(compilation, TestContext.Current.CancellationToken));

        AssertSame(inTree, alone);
        Assert.Equal(inTree.Children.Select(c => c.Symbol.Name), alone.Children.Select(c => c.Symbol.Name), StringComparer.Ordinal);
    }

    private static void AssertSame(CodeMetricData expected, CodeMetricData actual)
    {
        Assert.True(SymbolEqualityComparer.Default.Equals(expected.Symbol, actual.Symbol));
        Assert.Equal(expected.MaintainabilityIndex, actual.MaintainabilityIndex);
        Assert.Equal(expected.CyclomaticComplexity, actual.CyclomaticComplexity);
        Assert.Equal(expected.SourceLines, actual.SourceLines);
        Assert.Equal(expected.ExecutableLines, actual.ExecutableLines);
        Assert.Equal(expected.DepthOfInheritance, actual.DepthOfInheritance);
        Assert.Equal(
            expected.CoupledNamedTypes.Select(t => t.ToDisplayString()).Order(StringComparer.Ordinal),
            actual.CoupledNamedTypes.Select(t => t.ToDisplayString()).Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
    }
}
