using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Analyzers.Suppressors;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// SYS0005 in process (#1275): which VSTHRD202 findings <see cref="InterfaceForwarderSuppressor"/> suppresses. A stand-in
/// analyzer reports the finding, so the cases need no vs-threading analyzers, in one of two modes. In the async mode it
/// reports on every async method and local function (on its name) and on every async lambda (on its <c>async</c>
/// keyword): VSTHRD202 fires on async members only, at the <c>async</c> modifier, and a finding on the modifier or on
/// the name maps to the same declaration. In the plain mode it reports on every method and local function with a body
/// that is not async, the shape MA0214 judges. Each case reads back, per finding's span text, whether it came back
/// suppressed, and asserts the whole set: no finding is missing and none is extra.
/// </summary>
public sealed class InterfaceForwarderSuppressorTests
{
    private const string Vsthrd202 = "VSTHRD202";

    private const string Ma0214 = "MA0214";

    private const string ForwarderAnalyzerSource = """
        using System.Collections.Immutable;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.CSharp;
        using Microsoft.CodeAnalysis.CSharp.Syntax;
        using Microsoft.CodeAnalysis.Diagnostics;

        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class ForwarderAnalyzer : DiagnosticAnalyzer
        {
            private readonly DiagnosticDescriptor _rule;
            private readonly bool _onAsync;

            public ForwarderAnalyzer(string id, bool onAsync)
            {
                _rule = new DiagnosticDescriptor(id, "Forwarder", "Forwarder", "Test", DiagnosticSeverity.Warning, true);
                _onAsync = onAsync;
            }

            public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(_rule);

            public override void Initialize(AnalysisContext context)
            {
                context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
                context.EnableConcurrentExecution();
                context.RegisterSyntaxNodeAction(
                    c =>
                    {
                        switch (c.Node)
                        {
                            case MethodDeclarationSyntax method when method.Body != null || method.ExpressionBody != null:
                                Report(c, method.Modifiers.Any(SyntaxKind.AsyncKeyword), method.Identifier);
                                break;
                            case LocalFunctionStatementSyntax local:
                                Report(c, local.Modifiers.Any(SyntaxKind.AsyncKeyword), local.Identifier);
                                break;
                            case AnonymousFunctionExpressionSyntax lambda when _onAsync && lambda.AsyncKeyword.IsKind(SyntaxKind.AsyncKeyword):
                                c.ReportDiagnostic(Diagnostic.Create(_rule, lambda.AsyncKeyword.GetLocation()));
                                break;
                        }
                    },
                    SyntaxKind.MethodDeclaration,
                    SyntaxKind.LocalFunctionStatement,
                    SyntaxKind.ParenthesizedLambdaExpression,
                    SyntaxKind.SimpleLambdaExpression,
                    SyntaxKind.AnonymousMethodExpression);
            }

            private void Report(SyntaxNodeAnalysisContext c, bool isAsync, SyntaxToken name)
            {
                if (isAsync == _onAsync)
                {
                    c.ReportDiagnostic(Diagnostic.Create(_rule, name.GetLocation()));
                }
            }
        }
        """;

    private const string Prelude = """
        using System;
        using System.Threading.Tasks;

        public interface ISender
        {
            Task<int> SendAsync(int x);

            Task RunAsync();
        }

        public abstract class SenderBase
        {
            public abstract Task<int> SendAsync(int x);
        }

        public interface IPendingSource
        {
            Task<int> Pending { get; }
        }

        public sealed record Req(int Id);

        public interface IRequester
        {
            Task<int> SendAsync(Req request);
        }

        """;

    private static readonly Func<string, bool, DiagnosticAnalyzer> _forwarderAnalyzer =
        StandInCompilation.LoadAnalyzer(ForwarderAnalyzerSource, "ForwarderAnalyzer");

    private static string Source(string types) => Prelude + types;

    // A type with the given header (after any declarations the case needs) and members, next to an inner sender, a
    // pending task and plain helpers the argument shapes call, all static so a static class or an interface can use
    // them too. The prelude and the helpers have no async body, so they add no finding in the async mode.
    private static string Type(string header, string members)
    {
        return Source($$"""
            {{header}}
            {
                private static readonly ISender _inner = null;
                private static readonly ISender[] _senders = [];
                private static readonly IPendingSource _source = null;
                private static readonly Task<int> _pending = null;
                private static readonly int[] _values = [0];
                private static readonly int? _maybe = null;
                private static readonly Req _request = new(0);
                private static int _count;

                private static int Map(int x) => x;

                private static ISender GetInner() => _inner;

                private static Task<int> NameAsync(string name) => _pending;

                private static Task<int> SendRequestAsync(Req request) => _pending;

                private static Task<int> ReadAsync(ref int x) => _pending;

                private static Task<int> FillAsync(out int x)
                {
                    x = _count;
                    return _pending;
                }

                private sealed class Client
                {
                    public Task<int> SendAsync(int x) => _pending;
                }

                {{members}}
            }
            """);
    }

    // A base class whose virtual SendAsync has a plain body.
    private const string VirtualSender = "public class VirtualSender { public virtual Task<int> SendAsync(int x) => Task.FromResult(x); }";

    private const string SenderHeader = "public sealed class Sender : ISender";

    private const string RunNothing = " public Task RunAsync() => Task.CompletedTask;";

    // An ISender implementation with the given SendAsync and a RunAsync that awaits nothing.
    private static string Sender(string sendAsync) => Type(SenderHeader, sendAsync + RunNothing);

    private const string SendForwarder = "public async Task<int> SendAsync(int x) => await _inner.SendAsync(x);";

    // An ISender member that forwards one await next to a public method of the same class with the same body that
    // implements nothing.
    private static string InterfaceNextToPlainForwarder() =>
        Sender(SendForwarder + " public async Task<int> ForwardAsync(int x) => await _inner.SendAsync(x);");

    /// <summary>
    /// The shared pipeline case: an interface member that forwards one await (suppressed) next to a public method of the
    /// same class with the same body that implements nothing (kept).
    /// </summary>
    internal static SuppressorCase PipelineCase()
    {
        return new(
            new InterfaceForwarderSuppressor(),
            id => _forwarderAnalyzer(id, true),
            TestGateAnalyzerHarness.CompileWithoutErrors(
                InterfaceNextToPlainForwarder(),
                TestGateAnalyzerHarness.CoreReferences()),
            "SendAsync",
            "ForwardAsync");
    }

    private static async Task<Dictionary<string, bool>> SuppressedBySpanAsync(string source, string reportedId, bool onAsync)
    {
        ImmutableArray<Diagnostic> diagnostics = await SuppressorHarness.RunAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(source, TestGateAnalyzerHarness.CoreReferences()),
            _forwarderAnalyzer(reportedId, onAsync),
            new InterfaceForwarderSuppressor());
        return SuppressorHarness.SuppressedBySpan(diagnostics, reportedId);
    }

    // The run's findings are exactly the given spans, each with the given verdict.
    private static void AssertExactly(Dictionary<string, bool> bySpan, string caseName, params (string Span, bool Suppressed)[] expected)
    {
        string[] spans = [.. expected.Select(e => e.Span).Order(StringComparer.Ordinal)];
        string[] found = [.. bySpan.Keys.Order(StringComparer.Ordinal)];
        Assert.Equal(spans, found);
        Assert.All(expected, e => Assert.True(bySpan[e.Span] == e.Suppressed, $"{caseName}: {e.Span} suppressed should be {e.Suppressed}"));
    }

    /// <summary>
    /// Shapes whose one VSTHRD202 finding is suppressed: (case, type header, members, span of the finding).
    /// </summary>
    public static TheoryData<string, string, string, string> SuppressedCases()
    {
        return new()
        {
            {
                "ImplicitExpressionBody",
                "public sealed class Sender : ISender",
                "public async Task<int> SendAsync(int x) => await _inner.SendAsync(x); public Task RunAsync() => Task.CompletedTask;",
                "SendAsync"
            },
            {
                "ImplicitBlockReturnAwait",
                "public sealed class Sender : ISender",
                "public async Task<int> SendAsync(int x) { return await _inner.SendAsync(x); } public Task RunAsync() => Task.CompletedTask;",
                "SendAsync"
            },
            {
                "ExplicitInterfaceImplementation",
                "public sealed class Sender : ISender",
                "async Task<int> ISender.SendAsync(int x) => await _inner.SendAsync(x); public Task RunAsync() => Task.CompletedTask;",
                "SendAsync"
            },
            { "Override", "public sealed class Derived : SenderBase", "public override async Task<int> SendAsync(int x) => await _inner.SendAsync(x);", "SendAsync" },
            {
                "AwaitWithoutValueBlock",
                "public sealed class Sender : ISender",
                "public Task<int> SendAsync(int x) => _pending; public async Task RunAsync() { await _inner.RunAsync(); }",
                "RunAsync"
            },
            {
                "AwaitWithoutValueExpressionBody",
                "public sealed class Sender : ISender",
                "public Task<int> SendAsync(int x) => _pending; public async Task RunAsync() => await _inner.RunAsync();",
                "RunAsync"
            },
            {
                "ConfigureAwaitFalse",
                "public sealed class Sender : ISender",
                "public async Task<int> SendAsync(int x) => await _inner.SendAsync(x).ConfigureAwait(false); public Task RunAsync() => Task.CompletedTask;",
                "SendAsync"
            },
            {
                "ConfigureAwaitFalseWithoutValue",
                "public sealed class Sender : ISender",
                "public Task<int> SendAsync(int x) => _pending; public async Task RunAsync() { await _inner.RunAsync().ConfigureAwait(false); }",
                "RunAsync"
            },
            {
                "LocalFunctionInsideAnInterfaceMember",
                "public sealed class Sender : ISender",
                "public Task<int> SendAsync(int x) { return Local(); async Task<int> Local() => await _inner.SendAsync(x); } public Task RunAsync() => Task.CompletedTask;",
                "Local"
            },
            {
                "LambdaInsideAnInterfaceMember",
                "public sealed class Sender : ISender",
                "public Task<int> SendAsync(int x) => _pending; public Task RunAsync() { Func<Task> run = async () => await _inner.RunAsync(); return run(); }",
                "async"
            },
        };
    }

    /// <summary>
    /// Forwarders whose receiver chain and arguments are only the simple nodes the carve-out allows (this, base, member
    /// access, named, ref and out wrappers, default, nameof, a literal), or whose ConfigureAwait is ValueTask's, whose one
    /// VSTHRD202 finding is suppressed: (case, type header, members, span).
    /// </summary>
    public static TheoryData<string, string, string, string> SuppressedSimpleOperandCases()
    {
        return new()
        {
            {
                "ThisQualifiedReceiver",
                SenderHeader,
                "private readonly ISender _own = null; public async Task<int> SendAsync(int x) => await this._own.SendAsync(x);" + RunNothing,
                "SendAsync"
            },
            {
                "BaseCallInAnOverride",
                VirtualSender + " public sealed class Derived : VirtualSender",
                "public override async Task<int> SendAsync(int x) => await base.SendAsync(x);",
                "SendAsync"
            },
            {
                "MemberAccessArgument",
                "public sealed class Requester : IRequester",
                "public async Task<int> SendAsync(Req request) => await _inner.SendAsync(request.Id);",
                "SendAsync"
            },
            { "NamedArgument", SenderHeader, "public async Task<int> SendAsync(int x) => await _inner.SendAsync(x: x);" + RunNothing, "SendAsync" },
            { "RefArgument", SenderHeader, "public async Task<int> SendAsync(int x) => await ReadAsync(ref x);" + RunNothing, "SendAsync" },
            { "OutArgument", SenderHeader, "public async Task<int> SendAsync(int x) => await FillAsync(out x);" + RunNothing, "SendAsync" },
            { "DefaultLiteralArgument", SenderHeader, "public async Task<int> SendAsync(int x) => await _inner.SendAsync(default);" + RunNothing, "SendAsync" },
            { "DefaultExpressionArgument", SenderHeader, "public async Task<int> SendAsync(int x) => await _inner.SendAsync(default(int));" + RunNothing, "SendAsync" },
            { "NameofArgument", SenderHeader, "public async Task<int> SendAsync(int x) => await NameAsync(nameof(x));" + RunNothing, "SendAsync" },
            { "LiteralArgument", SenderHeader, "public async Task<int> SendAsync(int x) => await _inner.SendAsync(1);" + RunNothing, "SendAsync" },
            {
                "ValueTaskConfigureAwaitFalse",
                "public interface IValueSender { ValueTask<int> SendAsync(int x); } public sealed class ValueSender : IValueSender",
                "private static readonly IValueSender _valueInner = null; public async ValueTask<int> SendAsync(int x) => await _valueInner.SendAsync(x).ConfigureAwait(false);",
                "SendAsync"
            },
        };
    }

    /// <summary>
    /// Forwarders that are no interface or override member (a hiding or extension member included), whose one VSTHRD202
    /// finding is kept: (case, type header, members, span).
    /// </summary>
    public static TheoryData<string, string, string, string> NotAContractMemberCases()
    {
        return new()
        {
            { "NonInterfaceInstanceMethod", "public sealed class Plain", "public async Task<int> ForwardAsync(int x) => await _inner.SendAsync(x);", "ForwardAsync" },
            { "Main", "public static class Program", "public static async Task Main() => await _inner.RunAsync();", "Main" },
            { "StaticMethod", "public static class Forwarding", "public static async Task<int> ForwardAsync(int x) => await _inner.SendAsync(x);", "ForwardAsync" },
            {
                "PrivateHelperOfAnInterfaceMember",
                "public sealed class Sender : ISender",
                "public Task<int> SendAsync(int x) => HelperAsync(x); private async Task<int> HelperAsync(int x) => await _inner.SendAsync(x); public Task RunAsync() => Task.CompletedTask;",
                "HelperAsync"
            },
            {
                "LocalFunctionInsideANonInterfaceMethod",
                "public sealed class Plain",
                "public Task<int> ForwardAsync(int x) { return Local(); async Task<int> Local() => await _inner.SendAsync(x); }",
                "Local"
            },
            { "LambdaInsideAStaticMethod", "public static class Forwarding", "public static Func<Task> Of() => async () => await _inner.RunAsync();", "async" },
            {
                "NewHidingAnImplementingBaseMethod",
                "public class SenderImpl : ISender { public Task<int> SendAsync(int x) => null; public Task RunAsync() => null; } public sealed class Hiding : SenderImpl",
                "public new async Task<int> SendAsync(int x) => await _inner.SendAsync(x);",
                "SendAsync"
            },
            {
                "NewOverAVirtualBaseMethod",
                VirtualSender + " public sealed class Shadowing : VirtualSender",
                "public new async Task<int> SendAsync(int x) => await _inner.SendAsync(x);",
                "SendAsync"
            },
            {
                "PreludeInANonInterfaceInstanceMethod",
                "public sealed class Plain",
                "public async Task<int> ForwardAsync(int x) { int y = Map(x); return await _inner.SendAsync(y); }",
                "ForwardAsync"
            },
            {
                "PreludeInAStaticMethod",
                "public static class Forwarding",
                "public static async Task<int> ForwardAsync(int x) { int y = Map(x); return await _inner.SendAsync(y); }",
                "ForwardAsync"
            },
            {
                "ExtensionBlockMember",
                "public static class SenderExtensions",
                "extension(ISender sender) { public async Task<int> ForwardAsync(int x) => await sender.SendAsync(x); }",
                "ForwardAsync"
            },
        };
    }

    /// <summary>
    /// Contract members outside the carve-out, whose one VSTHRD202 finding is kept: a static, accessor-owned or
    /// interface-declared member, or a forwarder whose ConfigureAwait is a user extension: (case, type header, members,
    /// span). An accessor is never async, so the accessor rows are the lambda and the local function inside one.
    /// </summary>
    public static TheoryData<string, string, string, string> NotCarvedOutContractMemberCases()
    {
        return new()
        {
            {
                "StaticImplementationOfAStaticAbstractMember",
                "public interface IFactory { static abstract Task<int> CreateAsync(int x); } public sealed class Factory : IFactory",
                "public static async Task<int> CreateAsync(int x) => await _inner.SendAsync(x);",
                "CreateAsync"
            },
            {
                "LambdaInsideAPropertyAccessorThatImplements",
                "public interface IRunSource { Func<Task> Run { get; } } public sealed class RunSource : IRunSource",
                "public Func<Task> Run => async () => await _inner.RunAsync();",
                "async"
            },
            {
                "LocalFunctionInsideAPropertyAccessorThatImplements",
                "public interface IRunSource { Func<Task> Run { get; } } public sealed class RunSource : IRunSource",
                "public Func<Task> Run { get { return Local; async Task Local() => await _inner.RunAsync(); } }",
                "Local"
            },
            {
                "LambdaInsideAnEventAccessorThatImplements",
                "public interface INotifier { event Func<Task> Changed; } public sealed class Notifier : INotifier",
                "public event Func<Task> Changed { add { Func<Task> run = async () => await _inner.RunAsync(); } remove { } }",
                "async"
            },
            { "ExplicitImplementationInAnInterface", "public interface IRunner : ISender", "async Task ISender.RunAsync() => await _inner.RunAsync();", "RunAsync" },
            { "DefaultInterfaceMethod", "public interface IDefaultRunner", "async Task RunTwiceAsync() => await _inner.RunAsync();", "RunTwiceAsync" },
            {
                "UserExtensionConfigureAwait",
                "public static class MarkerTaskExtensions { public static Task<int> ConfigureAwait(this Task<int> task, int marker) => task; } " + SenderHeader,
                "public async Task<int> SendAsync(int x) => await _inner.SendAsync(x).ConfigureAwait(1);" + RunNothing,
                "SendAsync"
            },
        };
    }

    // A message handler base in the DelegatingHandler shape: a virtual SendAsync over a mutable request.
    private const string HandlerBase =
        "public sealed class Message { public int Version { get; set; } } "
        + "public class Handler { public virtual Task<int> SendAsync(Message request, System.Threading.CancellationToken ct) => Task.FromResult(request.Version); }";

    /// <summary>
    /// Interface or override members whose body is a sync prelude (statements that hold no await and do not scope the
    /// rest of the block) followed by one forwarding await, whose one VSTHRD202 finding is suppressed (#1312): (case,
    /// type header, members, span). Every row has more than one statement, so each one fails on the #1275 shape.
    /// </summary>
    public static TheoryData<string, string, string, string> SuppressedPreludeCases()
    {
        return new()
        {
            { "LocalDeclarationPrelude", SenderHeader, "public async Task<int> SendAsync(int x) { int y = x; return await _inner.SendAsync(y); }" + RunNothing, "SendAsync" },
            {
                "TwoLocalDeclarationsPrelude",
                SenderHeader,
                "public async Task<int> SendAsync(int x) { int y = x; int z = Map(y); return await _inner.SendAsync(z); }" + RunNothing,
                "SendAsync"
            },
            { "FieldAssignmentPrelude", SenderHeader, "public async Task<int> SendAsync(int x) { _count = x; return await _inner.SendAsync(x); }" + RunNothing, "SendAsync" },
            {
                "IfWithEarlyReturnPrelude",
                SenderHeader,
                "public async Task<int> SendAsync(int x) { if (x < 0) { return 0; } return await _inner.SendAsync(x); }" + RunNothing,
                "SendAsync"
            },
            {
                "PreludeThenConfigureAwaitFalse",
                SenderHeader,
                "public async Task<int> SendAsync(int x) { int y = Map(x); return await _inner.SendAsync(y).ConfigureAwait(false); }" + RunNothing,
                "SendAsync"
            },
            {
                "PreludeHoldingANonAsyncLambda",
                SenderHeader,
                "public async Task<int> SendAsync(int x) { Func<int, int> next = v => v + 1; int y = next(x); return await _inner.SendAsync(y); }" + RunNothing,
                "SendAsync"
            },
            {
                "PreludeInAnOverride",
                "public sealed class Derived : SenderBase",
                "public override async Task<int> SendAsync(int x) { int y = Map(x); return await _inner.SendAsync(y); }",
                "SendAsync"
            },
            {
                "PreludeInAnExplicitInterfaceImplementation",
                SenderHeader,
                "async Task<int> ISender.SendAsync(int x) { int y = Map(x); return await _inner.SendAsync(y); }" + RunNothing,
                "SendAsync"
            },
            {
                "PreludeBeforeAnAwaitWithoutValue",
                SenderHeader,
                "public Task<int> SendAsync(int x) => _pending; public async Task RunAsync() { _count++; await _inner.RunAsync(); }",
                "RunAsync"
            },
        };
    }

    /// <summary>
    /// Decorators and handlers with a sync prelude before the forwarding await, the shapes of #1312's consumer sites
    /// (a request field set before the base call, a publish before the inner start, an entry or an attached request
    /// built into a local), whose one VSTHRD202 finding is suppressed: (case, type header, members, span).
    /// </summary>
    public static TheoryData<string, string, string, string> SuppressedDecoratorPreludeCases()
    {
        return new()
        {
            {
                "PropertyAssignmentThenBaseCall",
                HandlerBase + " public sealed class VersionHandler : Handler",
                "public override async Task<int> SendAsync(Message request, System.Threading.CancellationToken ct) { request.Version = 2; return await base.SendAsync(request, ct); }",
                "SendAsync"
            },
            {
                "VoidCallThenAwaitInADecorator",
                "public interface IBus { void Publish(int x); } public interface IStarter { Task StartAsync(int x, System.Threading.CancellationToken ct); } "
                + "public sealed class PublishingStarter : IStarter",
                "private readonly IBus _bus = null; private readonly IStarter _starter = null; "
                + "public async Task StartAsync(int x, System.Threading.CancellationToken ct) { _bus.Publish(x); await _starter.StartAsync(x, ct); }",
                "StartAsync"
            },
            {
                "CreationIntoALocalThenForward",
                "public sealed record Entry(int Id, string Name); public interface IRepo { Task UpsertAsync(Entry entry, System.Threading.CancellationToken ct); } "
                + "public interface IStore { Task SaveAsync(int id, string name, System.Threading.CancellationToken ct); } public sealed class Store : IStore",
                "private readonly IRepo _repo = null; "
                + "public async Task SaveAsync(int id, string name, System.Threading.CancellationToken ct) { var entry = new Entry(id, name); await _repo.UpsertAsync(entry, ct); }",
                "SaveAsync"
            },
            {
                "InvocationIntoALocalThenForward",
                "public interface IForwarder { Task<int> ForwardAsync(Req request, System.Threading.CancellationToken ct); } public sealed class AttachingForwarder : IForwarder",
                "private readonly IForwarder _next = null; private static Req Attach(Req request) => request; "
                + "public async Task<int> ForwardAsync(Req request, System.Threading.CancellationToken ct) { var attached = Attach(request); return await _next.ForwardAsync(attached, ct); }",
                "ForwardAsync"
            },
        };
    }

    /// <summary>
    /// Interface members whose body is a prelude that is not sync (an await, an await foreach or await using, a statement
    /// that scopes or hides the forwarding await) or whose last statement is no forwarding await, whose one VSTHRD202
    /// finding is kept (#1312): (case, SendAsync). Helpers a row needs follow its SendAsync.
    /// </summary>
    public static TheoryData<string, string> NotASyncPreludeCases()
    {
        return new()
        {
            { "TwoAwaits", "public async Task<int> SendAsync(int x) { await _inner.RunAsync(); return await _inner.SendAsync(x); }" },
            { "AwaitInAPreludeLocal", "public async Task<int> SendAsync(int x) { int y = await _inner.SendAsync(x); return await _inner.SendAsync(y); }" },
            { "AwaitInAPreludeLoop", "public async Task<int> SendAsync(int x) { for (int i = 0; i < x; i++) { await _inner.RunAsync(); } return await _inner.SendAsync(x); }" },
            {
                "AwaitForeachInThePrelude",
                "public async Task<int> SendAsync(int x) { await foreach (int v in Items()) { x += v; } return await _inner.SendAsync(x); } "
                + "private static System.Collections.Generic.IAsyncEnumerable<int> Items() => null;"
            },
            {
                "AwaitUsingStatementInThePrelude",
                "public async Task<int> SendAsync(int x) { await using (AsyncResource()) { x++; } return await _inner.SendAsync(x); } "
                + "private static IAsyncDisposable AsyncResource() => null;"
            },
            {
                "AwaitUsingDeclarationBeforeTheAwait",
                "public async Task<int> SendAsync(int x) { await using IAsyncDisposable resource = AsyncResource(); return await _inner.SendAsync(x); } "
                + "private static IAsyncDisposable AsyncResource() => null;"
            },
            {
                "UsingDeclarationBeforeTheAwait",
                "public async Task<int> SendAsync(int x) { using IDisposable resource = Resource(); return await _inner.SendAsync(x); } private static IDisposable Resource() => null;"
            },
            {
                "UsingStatementBeforeTheAwait",
                "public async Task<int> SendAsync(int x) { using (Resource()) { x++; } return await _inner.SendAsync(x); } private static IDisposable Resource() => null;"
            },
            {
                "LockBeforeTheAwait",
                "public async Task<int> SendAsync(int x) { lock (_gate) { _count++; } return await _inner.SendAsync(x); } private static readonly object _gate = new();"
            },
            { "TryBeforeTheAwait", "public async Task<int> SendAsync(int x) { try { x = Map(x); } finally { _count++; } return await _inner.SendAsync(x); }" },
            { "LocalFunctionInThePrelude", "public async Task<int> SendAsync(int x) { int Twice(int v) => v * 2; return await _inner.SendAsync(Twice(x)); }" },
            { "LocalFunctionBeforeASimpleForward", "public async Task<int> SendAsync(int x) { int Twice(int v) => v * 2; int y = Twice(x); return await _inner.SendAsync(y); }" },
            { "PreludeThenAReturnedValue", "public async Task<int> SendAsync(int x) { int y = Map(x); return y; }" },
            { "AwaitThenAReturnedValue", "public async Task<int> SendAsync(int x) { int y = await _inner.SendAsync(x); return y; }" },
            { "PreludeThenAForwardWithAnInvocationArgument", "public async Task<int> SendAsync(int x) { int y = x; return await _inner.SendAsync(Map(y)); }" },
        };
    }

    /// <summary>
    /// Interface members whose body is more than one forwarding await, whose one VSTHRD202 finding is kept: (case, SendAsync).
    /// </summary>
    public static TheoryData<string, string> NotOneForwardingAwaitCases()
    {
        return new()
        {
            { "AwaitOfAField", "public async Task<int> SendAsync(int x) => await _pending;" },
            { "ExtraWorkAfterTheAwait", "public async Task<int> SendAsync(int x) => await _inner.SendAsync(x) + 1;" },
            { "InvocationInAnArgument", "public async Task<int> SendAsync(int x) => await _inner.SendAsync(Map(x));" },
            { "AwaitInAnArgument", "public async Task<int> SendAsync(int x) => await _inner.SendAsync(await _pending);" },
            { "InvocationReceiver", "public async Task<int> SendAsync(int x) => await GetInner().SendAsync(x);" },
            { "InvocationInTheConfigureAwaitArgument", "public async Task<int> SendAsync(int x) => await _inner.SendAsync(x).ConfigureAwait(Map(x) > 0);" },
            { "ParenthesizedCall", "public async Task<int> SendAsync(int x) => await (_inner.SendAsync(x));" },
            { "ConditionalAccessCall", "public async Task<int> SendAsync(int x) => await _inner?.SendAsync(x);" },
            { "ConfigureAwaitOnAField", "public async Task<int> SendAsync(int x) => await _pending.ConfigureAwait(false);" },
            { "ConfigureAwaitOnATaskProperty", "public async Task<int> SendAsync(int x) => await _source.Pending.ConfigureAwait(false);" },
            {
                "OwnConfigureAwaitMethod",
                "public async Task<int> SendAsync(int x) => await ConfigureAwait(false); private static Task<int> ConfigureAwait(bool continueOnCapturedContext) => _pending;"
            },
            {
                "UserInstanceConfigureAwait",
                "public async Task<int> SendAsync(int x) => await Start(x).ConfigureAwait(false); private static Call Start(int x) => null; "
                + "private sealed class Call { public Task<int> ConfigureAwait(bool continueOnCapturedContext) => _pending; }"
            },
            { "CreationArgument", "public async Task<int> SendAsync(int x) => await SendRequestAsync(new Req(x));" },
            { "AwaitedCallOnACreationArgument", "public async Task<int> SendAsync(int x) => await _inner.SendAsync(await new Client().SendAsync(x));" },
            { "CreationReceiver", "public async Task<int> SendAsync(int x) => await new Client().SendAsync(x);" },
            { "AssignmentArgument", "public async Task<int> SendAsync(int x) => await _inner.SendAsync(_count = x);" },
            { "IncrementArgument", "public async Task<int> SendAsync(int x) => await _inner.SendAsync(x++);" },
            { "CoalesceThrowArgument", "public async Task<int> SendAsync(int x) => await _inner.SendAsync(_maybe ?? throw new InvalidOperationException());" },
            { "SwitchArgument", "public async Task<int> SendAsync(int x) => await _inner.SendAsync(x switch { 0 => 1, _ => x });" },
            { "ConditionalArgument", "public async Task<int> SendAsync(int x) => await _inner.SendAsync(x > 0 ? x : 0);" },
            { "WithArgument", "public async Task<int> SendAsync(int x) => await SendRequestAsync(_request with { Id = x });" },
            { "ElementAccessArgument", "public async Task<int> SendAsync(int x) => await _inner.SendAsync(_values[0]);" },
            { "CastArgument", "public async Task<int> SendAsync(int x) => await _inner.SendAsync((int)x);" },
            { "InterpolatedStringArgument", "public async Task<int> SendAsync(int x) => await NameAsync($\"{x}\");" },
            { "OutVarArgument", "public async Task<int> SendAsync(int x) => await FillAsync(out var y);" },
            { "NegativeLiteralArgument", "public async Task<int> SendAsync(int x) => await _inner.SendAsync(-1);" },
            { "PredefinedTypeMemberArgument", "public async Task<int> SendAsync(int x) => await NameAsync(string.Empty);" },
            { "ElementAccessReceiver", "public async Task<int> SendAsync(int x) => await _senders[0].SendAsync(x);" },
        };
    }

    [Theory]
    [MemberData(nameof(SuppressedCases))]
    [MemberData(nameof(SuppressedSimpleOperandCases))]
    [MemberData(nameof(SuppressedPreludeCases))]
    [MemberData(nameof(SuppressedDecoratorPreludeCases))]
    public async Task ForwardingInterfaceOrOverrideMember_IsSuppressedAsync(string caseName, string header, string members, string span) =>
        AssertExactly(await SuppressedBySpanAsync(Type(header, members), Vsthrd202, onAsync: true), caseName, (span, true));

    [Theory]
    [MemberData(nameof(NotAContractMemberCases))]
    [MemberData(nameof(NotCarvedOutContractMemberCases))]
    public async Task ForwarderOutsideTheCarveOut_IsReportedAsync(string caseName, string header, string members, string span) =>
        AssertExactly(await SuppressedBySpanAsync(Type(header, members), Vsthrd202, onAsync: true), caseName, (span, false));

    [Theory]
    [MemberData(nameof(NotOneForwardingAwaitCases))]
    [MemberData(nameof(NotASyncPreludeCases))]
    public async Task InterfaceMemberThatDoesMoreThanForwardOneAwait_IsReportedAsync(string caseName, string sendAsync) =>
        AssertExactly(await SuppressedBySpanAsync(Sender(sendAsync), Vsthrd202, onAsync: true), caseName, ("SendAsync", false));

    [Fact]
    public async Task InterfaceForwarderNextToAPlainForwarder_OnlyTheInterfaceMemberIsSuppressedAsync()
    {
        Dictionary<string, bool> bySpan = await SuppressedBySpanAsync(InterfaceNextToPlainForwarder(), Vsthrd202, onAsync: true);

        AssertExactly(bySpan, "InterfaceForwarderNextToAPlainForwarder", ("SendAsync", true), ("ForwardAsync", false));
    }

    [Fact]
    public async Task AwaitInAnAsyncLambdaOfThePrelude_KeepsTheMemberFindingAsync()
    {
        // the prelude's lambda forwards one await inside an interface member, so its own finding is lifted as in
        // LambdaInsideAnInterfaceMember; the member's prelude holds that await, so the member's finding stays
        Dictionary<string, bool> bySpan = await SuppressedBySpanAsync(
            Sender("public async Task<int> SendAsync(int x) { Func<Task> run = async () => await _inner.RunAsync(); return await _inner.SendAsync(x); }"),
            Vsthrd202,
            onAsync: true);

        AssertExactly(bySpan, "AwaitInAnAsyncLambdaOfThePrelude", ("async", true), ("SendAsync", false));
    }

    [Fact]
    public async Task Ma0214OnTheSuppressedShape_IsReportedAsync()
    {
        // the same forwarding interface member, reported as MA0214: only VSTHRD202 is suppressed
        Dictionary<string, bool> bySpan = await SuppressedBySpanAsync(Sender(SendForwarder), Ma0214, onAsync: true);

        AssertExactly(bySpan, "Ma0214OnTheSuppressedShape", ("SendAsync", false));
    }

    [Fact]
    public async Task Ma0214OnAReturnedTaskInAnInterfaceMember_IsReportedAsync()
    {
        // the shape MA0214 itself judges: interface members that return the inner task without await
        Dictionary<string, bool> bySpan = await SuppressedBySpanAsync(
            Source("public sealed class Passing : ISender { private readonly ISender _inner = null; public Task<int> SendAsync(int x) => _inner.SendAsync(x); public Task RunAsync() => _inner.RunAsync(); }"),
            Ma0214,
            onAsync: false);

        AssertExactly(bySpan, "Ma0214OnAReturnedTaskInAnInterfaceMember", ("SendAsync", false), ("RunAsync", false));
    }

    [Fact]
    public void SupportedSuppression_IsSys0005ForVsthrd202NamingIssue1275()
    {
        SuppressionDescriptor descriptor = Assert.Single(new InterfaceForwarderSuppressor().SupportedSuppressions);

        Assert.Equal("SYS0005", descriptor.Id);
        Assert.Equal(Vsthrd202, descriptor.SuppressedDiagnosticId);
        Assert.Contains("issue #1275", descriptor.Justification.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
