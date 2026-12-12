using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Analyzers.Suppressors;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// SYS0004 in process: which CA1862 findings <see cref="ExpressionTreeComparisonSuppressor"/> suppresses. A stand-in
/// analyzer reports CA1862 on the <c>ToLower()</c> / <c>ToUpper()</c> invocation that is the receiver of a <c>Contains(...)</c>,
/// the call CA1862 points at, so the cases need no NetAnalyzers. Each case reads back whether its single finding came back suppressed.
/// </summary>
public sealed class ExpressionTreeComparisonSuppressorTests
{
    private const string Ca1862 = "CA1862";

    private const string ContainsAnalyzerSource = """
        using System.Collections.Immutable;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.CSharp;
        using Microsoft.CodeAnalysis.CSharp.Syntax;
        using Microsoft.CodeAnalysis.Diagnostics;

        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class ContainsAnalyzer : DiagnosticAnalyzer
        {
            private readonly DiagnosticDescriptor _rule;

            public ContainsAnalyzer(string id) => _rule = new DiagnosticDescriptor(id, "Contains", "Contains", "Test", DiagnosticSeverity.Warning, true);

            public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(_rule);

            public override void Initialize(AnalysisContext context)
            {
                context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
                context.EnableConcurrentExecution();
                context.RegisterSyntaxNodeAction(
                    c =>
                    {
                        // the ToLower() / ToUpper() call that is the receiver of a Contains(...): where CA1862 points
                        var invocation = (InvocationExpressionSyntax)c.Node;
                        if (invocation.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ToLower" or "ToUpper" }
                            && invocation.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Contains" })
                        {
                            c.ReportDiagnostic(Diagnostic.Create(_rule, invocation.GetLocation()));
                        }
                    },
                    SyntaxKind.InvocationExpression);
            }
        }
        """;

    private const string Prelude = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Linq.Expressions;

        public sealed class Customer { public string Name { get; set; } = ""; }

        public sealed class Db { public IQueryable<Customer> Customers => new List<Customer>().AsQueryable(); }

        public sealed class Sample
        {
            private static Expression<Func<Customer, bool>> Build(Func<Customer, bool> predicate) => null!;

            private static void M(Expression<Func<Customer, bool>> predicate) { }

            public void Run(Db db, List<Customer> list, string name, string term)
            {
        """;

    private static readonly MetadataReference[] _references = LoadReferences();

    private static readonly Func<string, DiagnosticAnalyzer> _containsAnalyzer = CompileContainsAnalyzer();

    private static MetadataReference[] LoadReferences()
    {
        string directory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        string[] extra = ["System.Linq.dll", "System.Linq.Expressions.dll", "System.Linq.Queryable.dll", "System.Collections.dll"];
        return [.. TestGateAnalyzerHarness.CoreReferences(), .. extra.Select(file => MetadataReference.CreateFromFile(Path.Combine(directory, file)))];
    }

    private static Func<string, DiagnosticAnalyzer> CompileContainsAnalyzer()
    {
        Type analyzer = StandInCompilation.LoadAnalyzerType(ContainsAnalyzerSource, "ContainsAnalyzer");
        return id => (DiagnosticAnalyzer)Activator.CreateInstance(analyzer, id)!;
    }

    private static string Program(string statements) => Prelude + "        " + statements + "\n    }\n}\n";

    /// <summary>
    /// The shared pipeline case: a queryable predicate (suppressed) next to an in-memory lambda (kept).
    /// </summary>
    internal static SuppressorCase PipelineCase()
    {
        return new(
            new ExpressionTreeComparisonSuppressor(),
            id => _containsAnalyzer(id),
            TestGateAnalyzerHarness.CompileWithoutErrors(
                Program("_ = db.Customers.Where(c => c.Name.ToLower().Contains(term)); _ = list.Where(x => x.Name.ToUpper().Contains(term));"),
                _references),
            "c.Name.ToLower()",
            "x.Name.ToUpper()");
    }

    private static async Task<bool> IsSourceSuppressedAsync(string source, IEnumerable<MetadataReference> references, string reportedId = Ca1862)
    {
        ImmutableArray<Diagnostic> diagnostics = await SuppressorHarness.RunAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(source, references), _containsAnalyzer(reportedId), new ExpressionTreeComparisonSuppressor());

        Diagnostic finding = Assert.Single(diagnostics);
        Assert.Equal(reportedId, finding.Id);
        return finding.IsSuppressed;
    }

    [Fact]
    public async Task QueryablePredicate_IsSuppressedAsync()
    {
        // the lambda converts to Expression<Func<Customer, bool>>
        Assert.True(await IsSourceSuppressedAsync(Program("_ = db.Customers.Where(c => c.Name.ToLower().Contains(term));"), _references));
    }

    [Fact]
    public async Task ExpressionVariable_IsSuppressedAsync()
    {
        // a lambda assigned to an Expression<Func<..>> variable
        Assert.True(await IsSourceSuppressedAsync(
            Program("Expression<Func<Customer, bool>> predicate = c => c.Name.ToLower().Contains(term);"), _references));
    }

    [Fact]
    public async Task InMemoryLambda_IsNotSuppressedAsync()
    {
        // the lambda converts to Func<Customer, bool>
        Assert.False(await IsSourceSuppressedAsync(Program("_ = list.Where(c => c.Name.ToLower().Contains(term));"), _references));
    }

    [Fact]
    public async Task FuncVariable_IsNotSuppressedAsync()
    {
        // a lambda assigned to a Func<..> local
        Assert.False(await IsSourceSuppressedAsync(Program("Func<Customer, bool> predicate = c => c.Name.ToLower().Contains(term);"), _references));
    }

    [Fact]
    public async Task CallOutsideAnyLambda_IsNotSuppressedAsync()
    {
        // no lambda at all
        Assert.False(await IsSourceSuppressedAsync(Program("bool hit = name.ToLower().Contains(term);"), _references));
    }

    [Fact]
    public async Task NestedFuncLambdaInsideAnExpressionTree_IsNotSuppressedAsync()
    {
        // the finding sits in the inner lambda, which converts to Func<Customer, bool>; the outer conversion does not carry it
        Assert.False(await IsSourceSuppressedAsync(
            Program("Expression<Func<Customer, Func<Customer, bool>>> predicate = c => x => x.Name.ToLower().Contains(term);"), _references));
    }

    [Fact]
    public async Task AnotherRuleInAnExpressionTree_IsNotSuppressedAsync()
    {
        // only CA1862 is suppressed
        Assert.False(await IsSourceSuppressedAsync(
            Program("Expression<Func<Customer, bool>> predicate = c => c.Name.ToLower().Contains(term);"), _references, "CA1822"));
    }

    [Fact]
    public async Task OwnExpressionTypeDeclaredInTheCompilation_IsNotSuppressedAsync()
    {
        // the compilation declares System.Linq.Expressions.Expression<T> itself (and references no other): the lambda converts
        // to that own type, which is not the framework's expression tree, so the finding is kept
        const string source = """
            using System;
            using System.Linq.Expressions;

            namespace System.Linq.Expressions
            {
                public class Expression<TDelegate> { }
            }

            public sealed class Customer { public string Name { get; set; } = ""; }

            public sealed class Sample
            {
                private static void M(Expression<Func<Customer, bool>> predicate) { }

                public void Run(string term) => M(c => c.Name.ToLower().Contains(term));
            }
            """;

        Assert.False(await IsSourceSuppressedAsync(source, TestGateAnalyzerHarness.CoreReferences()));
    }

    [Fact]
    public async Task LambdaPassedToACallWhoseResultIsAnExpressionTree_IsNotSuppressedAsync()
    {
        // Build takes a Func<Customer, bool> and only its result is an expression tree: the lambda converts to Func<>, not to
        // Expression<>, so the outer call M(...) does not bind it
        Assert.False(await IsSourceSuppressedAsync(Program("M(Build(c => c.Name.ToLower().Contains(term)));"), _references));
    }

    [Fact]
    public async Task WithoutSystemLinqExpressionsReferenced_NothingIsSuppressedAsync()
    {
        // only the core library: Expression<> cannot be resolved (the expression-is-null branch)
        const string source = """
            using System;

            public sealed class Customer { public string Name { get; set; } = ""; }

            public sealed class Sample
            {
                public void Run(string term)
                {
                    Func<Customer, bool> predicate = c => c.Name.ToLower().Contains(term);
                }
            }
            """;

        Assert.False(await IsSourceSuppressedAsync(source, TestGateAnalyzerHarness.CoreReferences()));
    }

    [Fact]
    public async Task QueryExpression_KeepsTheFindingAsync()
    {
        // pins today's behaviour: the where clause of a query expression is not suppressed (its parent in the operation tree
        // is the query operation), so the query expression keeps the finding
        Assert.False(await IsSourceSuppressedAsync(
            Program("_ = from c in db.Customers where c.Name.ToLower().Contains(term) select c;"), _references));
    }
}
