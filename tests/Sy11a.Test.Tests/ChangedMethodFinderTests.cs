using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Tests;

public sealed class ChangedMethodFinderTests
{
    private const string Root = "/repo";

    private const string Simple = """
        class C
        {
            public int M(
                int x)
            {
                return x;
            }
        }
        """;

    private const string Shapes = """
        namespace N;

        public class Shapes
        {
            public int Method(int x)
            {
                return x + 1;
            }

            public int Expr(int x) => x * 2;

            public Shapes()
            {
                _ = 1;
            }

            ~Shapes()
            {
                _ = 2;
            }

            public static Shapes operator +(Shapes a, Shapes b)
            {
                return a;
            }

            public static implicit operator int(Shapes s)
            {
                return 0;
            }

            private int _v;
            public int Value
            {
                get
                {
                    return _v;
                }
                set
                {
                    _v = value;
                }
            }

            public int Init
            {
                get => _v;
                init => _v = value;
            }

            public event System.Action? Ev
            {
                add { _v++; }
                remove { _v--; }
            }

            public int Prop => _v;

            public int this[int i] => i + _v;
        }
        """;

    private const string Complexity = """
        class K
        {
            public int Plain(int x, bool a, bool b)
            {
                int r = 0;
                if (x > 0) { r++; }
                if (x > 1) { r++; }
                if (x > 2) { r++; }
                if (x > 3) { r++; }
                if (a && b) { r++; }
                for (int i = 0; i < x; i++)
                {
                    r++;
                }

                while (r > 100) { r--; }
                return r;
            }

            public int WithLambda(int x)
            {
                System.Func<int, int> f = y =>
                {
                    if (y > 0)
                    {
                        return 1;
                    }

                    return 0;
                };
                return f(x);
            }

            public int WithLocal(int x)
            {
                return Local(x);

                int Local(int y)
                {
                    if (y > 0)
                    {
                        return 1;
                    }

                    return 0;
                }
            }

            public int Straight(int x)
            {
                return x;
            }
        }
        """;

    private const string Initializers = """
        class B
        {
            protected B(int a)
            {
            }
        }

        class D : B
        {
            public D(int? a, int c)
                : base(a ?? 0)
            {
                _ = c;
            }

            public D(int? a, int c, int e)
                : base(
                    a ?? 0)
            {
                _ = c + e;
            }

            public D(int a)
                : base(a)
            {
            }

            public D()
                : this(1)
            {
            }

            private int _f;
        }

        class E
        {
            public E()
            {
                _ = 1;
            }
        }
        """;

    private const string TopLevel = """
        var x = 3;
        if (x > 0)
        {
            x++;
        }

        int Local(int y)
        {
            if (y > 0) { return 1; }
            return 0;
        }

        _ = Local(x);

        class T
        {
            public int M(int z)
            {
                if (z > 0) { return 1; }
                if (z > 1) { return 2; }
                if (z > 2) { return 3; }
                return 0;
            }
        }
        """;

    private const string PrimaryConstructor = """
        class B(int y)
        {
            public int Y { get; } = y;
        }

        class A(int? x) : B(x ?? 0)
        {
        }
        """;

    private static CSharpCompilation Compile(params (string Path, string Text)[] files)
    {
        SyntaxTree[] trees = [.. files.Select(static f => CSharpSyntaxTree.ParseText(f.Text, path: f.Path, cancellationToken: TestContext.Current.CancellationToken))];
        return CSharpCompilation.Create(
            "Fixture",
            trees,
            [InMemoryCompilation.CoreLib],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static ChangedLines Changes(params (string Path, ChangedFileLines Lines)[] entries) => NoRepositoryRoot.Of(entries);

    private static ChangedFileLines Whole() => new(WholeFile: true, []);

    private static ChangedFileLines Range(int start, int end) => new(WholeFile: false, [new ChangedLineRange(start, end)]);

    private static ChangedFileLines Deletion(int point) => new(WholeFile: false, []) { Deletions = [point] };

    private static IReadOnlyList<ChangedMethod> Find(CSharpCompilation compilation, ChangedLines changes)
        => ChangedMethodFinder.Find(compilation, Root, changes, TestContext.Current.CancellationToken);

    private static IReadOnlyList<ChangedMethod> FindSimple(ChangedFileLines change)
        => Find(Compile(("/repo/src/C.cs", Simple)), Changes(("src/C.cs", change)));

    [Fact]
    public void ChangeInsideTheBody_Counts()
    {
        ChangedMethod method = Assert.Single(FindSimple(Range(6, 6)));

        Assert.Equal("src/C.cs", method.Path);
        Assert.Equal("C.M(int)", method.Name);
        Assert.Equal(3, method.Line);
        Assert.Equal(5, method.BodyStartLine);
        Assert.Equal(7, method.BodyEndLine);
    }

    [Fact]
    public void ChangeOnlyInTheSignatureLineOutsideTheBody_DoesNotCount()
        => Assert.Empty(FindSimple(Range(4, 4)));

    [Fact]
    public void MemberShapes_GetNameLineBodySpanAndComplexity()
    {
        IReadOnlyList<ChangedMethod> methods = Find(Compile(("/repo/Shapes.cs", Shapes)), Changes(("Shapes.cs", Whole())));

        (string Name, int Line, int Start, int End)[] expected =
        [
            ("N.Shapes.Method(int)", 5, 6, 8),
            ("N.Shapes.Expr(int)", 10, 10, 10),
            ("N.Shapes.Shapes()", 12, 13, 15),
            ("N.Shapes.~Shapes()", 17, 18, 20),
            ("N.Shapes.operator +(N.Shapes, N.Shapes)", 22, 23, 25),
            ("N.Shapes.implicit operator int(N.Shapes)", 27, 28, 30),
            ("N.Shapes.Value.get", 35, 36, 38),
            ("N.Shapes.Value.set", 39, 40, 42),
            ("N.Shapes.Init.get", 47, 47, 47),
            ("N.Shapes.Init.init", 48, 48, 48),
            ("N.Shapes.Ev.add", 53, 53, 53),
            ("N.Shapes.Ev.remove", 54, 54, 54),
            ("N.Shapes.Prop.get", 57, 57, 57),
            ("N.Shapes.this[int].get", 59, 59, 59),
        ];
        Assert.Equal(expected, methods.Select(static m => (m.Name, m.Line, m.BodyStartLine, m.BodyEndLine)));
        Assert.All(methods, static m => Assert.Equal(1, m.CyclomaticComplexity));
    }

    [Fact]
    public void Complexity_CountsBranchesLambdasAndLocalFunctions()
    {
        IReadOnlyList<ChangedMethod> methods = Find(Compile(("/repo/K.cs", Complexity)), Changes(("K.cs", Whole())));

        Dictionary<string, int> byName = methods.ToDictionary(static m => m.Name, static m => m.CyclomaticComplexity, StringComparer.Ordinal);
        Assert.Equal(1, byName["K.Straight(int)"]);
        // 1 + 4 ifs + (if, &&) + for + while.
        Assert.Equal(9, byName["K.Plain(int, bool, bool)"]);
        Assert.True(byName["K.WithLambda(int)"] >= 2);
        Assert.True(byName["K.WithLocal(int)"] >= 2);
    }

    [Fact]
    public void ComplexFixture_ReachesTheR082Threshold()
    {
        const string Big = """
            class B
            {
                public int Big(int x, bool a, bool b)
                {
                    int r = 0;
                    if (x > 0) { r++; }
                    if (x > 1) { r++; }
                    if (x > 2) { r++; }
                    if (x > 3) { r++; }
                    if (a && b) { r++; }
                    if (a || b) { r++; }
                    for (int i = 0; i < x; i++) { r++; }
                    while (r > 100) { r--; }
                    return r;
                }
            }
            """;

        ChangedMethod method = Assert.Single(Find(Compile(("/repo/B.cs", Big)), Changes(("B.cs", Whole()))));

        Assert.True(method.CyclomaticComplexity >= TestPolicy.ComplexMethodThreshold);
    }

    [Fact]
    public void Trees_OutsideTheRepositoryOrNotChanged_AreSkipped()
    {
        CSharpCompilation compilation = Compile(
            ("/other/Outside.cs", Simple),
            ("Relative.cs", Simple),
            ("/repo/Unchanged.cs", Simple),
            ("/repo/Changed.cs", Simple));

        IReadOnlyList<ChangedMethod> methods = Find(
            compilation,
            Changes(("Outside.cs", Whole()), ("Relative.cs", Whole()), ("Changed.cs", Whole())));

        Assert.Equal("Changed.cs", Assert.Single(methods).Path);
    }

    [Fact]
    public void Order_IsPathThenBodyStartThenName()
    {
        CSharpCompilation compilation = Compile(("/repo/B.cs", Simple), ("/repo/A.cs", Simple));

        IReadOnlyList<ChangedMethod> methods = Find(compilation, Changes(("B.cs", Whole()), ("A.cs", Whole())));

        Assert.Equal(["A.cs", "B.cs"], methods.Select(static m => m.Path), StringComparer.Ordinal);
    }

    [Fact]
    public void TwoAccessorsOnOneLine_ComeOutInAFixedOrder()
    {
        const string Source = """
            class P
            {
                private int _v;
                public int V { set => _v = value; get => _v; }
            }
            """;

        IReadOnlyList<ChangedMethod> methods = Find(Compile(("/repo/P.cs", Source)), Changes(("P.cs", Whole())));

        Assert.Equal(["P.V.get", "P.V.set"], methods.Select(static m => m.Name), StringComparer.Ordinal);
        Assert.All(methods, static m => Assert.Equal(4, m.Line));
    }

    private static IReadOnlyList<ChangedMethod> FindIn(string path, string source, ChangedFileLines change)
        => Find(Compile(($"/repo/{path}", source)), Changes((path, change)));

    [Theory]
    [InlineData(11, 11, 14)]
    [InlineData(18, 17, 21)]
    public void ChangeOnlyInTheConstructorInitializer_CountsTheConstructor(int line, int bodyStart, int bodyEnd)
    {
        ChangedMethod method = Assert.Single(FindIn("D.cs", Initializers, Range(line, line)));

        Assert.StartsWith("D.D(", method.Name, StringComparison.Ordinal);
        Assert.Equal(bodyStart, method.BodyStartLine);
        Assert.Equal(bodyEnd, method.BodyEndLine);
    }

    [Fact]
    public void ConstructorInitializer_CountsItsBranchesInTheComplexity()
    {
        IReadOnlyList<ChangedMethod> methods = FindIn("D.cs", Initializers, Whole());

        ChangedMethod withCoalesce = Assert.Single(methods, static m => m.Name is "D.D(int?, int)");
        ChangedMethod without = Assert.Single(methods, static m => m.Name is "D.D(int)");
        Assert.Equal(without.CyclomaticComplexity + 1, withCoalesce.CyclomaticComplexity);
    }

    [Fact]
    public void ConstructorWithoutInitializer_KeepsItsBodySpan()
    {
        ChangedMethod method = Assert.Single(FindIn("D.cs", Initializers, Range(40, 40)));

        Assert.Equal("E.E()", method.Name);
        Assert.Equal(38, method.Line);
        Assert.Equal(39, method.BodyStartLine);
        Assert.Equal(41, method.BodyEndLine);
    }

    [Theory]
    [InlineData(15)]
    [InlineData(22)]
    [InlineData(27)]
    [InlineData(32)]
    public void ChangeBetweenMembers_TouchingNeitherCountsNothing(int line)
        => Assert.Empty(FindIn("D.cs", Initializers, Range(line, line)));

    [Fact]
    public void ChangeInTheTopLevelStatements_ReportsOneMethodWithTheirSpanAndComplexity()
    {
        ChangedMethod method = Assert.Single(FindIn("Program.cs", TopLevel, Range(4, 4)));

        Assert.Equal("<top-level statements>", method.Name);
        Assert.Equal(1, method.Line);
        Assert.Equal(method.Line, method.BodyStartLine);
        Assert.Equal(13, method.BodyEndLine);
        // 1 + the if + the local function's if; nothing from type T.
        Assert.Equal(3, method.CyclomaticComplexity);
    }

    [Fact]
    public void ChangeOnlyInATypeDeclaredAfterTheStatements_DoesNotReportTheTopLevelStatements()
    {
        ChangedMethod method = Assert.Single(FindIn("Program.cs", TopLevel, Range(19, 19)));

        Assert.Equal("T.M(int)", method.Name);
        Assert.Equal(4, method.CyclomaticComplexity);
    }

    [Fact]
    public void ChangeInThePrimaryConstructorBaseArguments_ReportsNothing_ByDesign()
        => Assert.Empty(FindIn("A.cs", PrimaryConstructor, Range(6, 6)));

    [Theory]
    [InlineData(5, true)]
    [InlineData(6, true)]
    [InlineData(7, false)]
    [InlineData(8, false)]
    [InlineData(4, false)]
    [InlineData(0, false)]
    public void DeletionPoint_CountsOnlyInsideTheBody(int point, bool counts)
    {
        IReadOnlyList<ChangedMethod> methods = FindSimple(Deletion(point));

        Assert.Equal(counts ? 1 : 0, methods.Count);
    }
}
