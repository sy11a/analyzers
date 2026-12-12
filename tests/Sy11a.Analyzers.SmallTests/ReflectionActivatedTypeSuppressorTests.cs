using Microsoft.CodeAnalysis;
using Sy11a.Analyzers.Suppressors;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// SYS0002 in process: which MA0182 findings <see cref="ReflectionActivatedTypeSuppressor"/> suppresses. The every-type
/// stand-in analyzer of <see cref="SuppressorHarness"/> reports a finding on the name of every type declaration, the
/// place where MA0182 reports, so the cases need no Meziantou. The framework types are stand-ins declared in the test
/// source with their real namespaces: the suppressor matches on metadata names only. Each case reads back, per declared
/// type name, whether its finding came back suppressed.
/// </summary>
public sealed class ReflectionActivatedTypeSuppressorTests
{
    private const string Ma0182 = "MA0182";

    private const string FrameworkTypes = """
        namespace Microsoft.AspNetCore.Mvc { public abstract class ControllerBase { } }
        namespace MediatR
        {
            public interface IRequestHandler<TRequest, TResponse> { }
            public interface IRequestHandler<TRequest> { }
            public interface INotificationHandler<TNotification> { }
        }
        namespace Microsoft.EntityFrameworkCore.Design { public interface IDesignTimeDbContextFactory<TContext> { } }
        namespace Other { public abstract class ControllerBase { } }

        """;

    private static readonly MetadataReference[] _coreReferences = TestGateAnalyzerHarness.CoreReferences();

    /// <summary>
    /// The shared pipeline case: a controller (suppressed) next to a plain class (kept).
    /// </summary>
    internal static SuppressorCase PipelineCase()
    {
        return new(
            new ReflectionActivatedTypeSuppressor(),
            id => SuppressorHarness.EveryTypeAnalyzer(id),
            TestGateAnalyzerHarness.CompileWithoutErrors(
                FrameworkTypes + "internal class HomeController : Microsoft.AspNetCore.Mvc.ControllerBase { } internal class Plain { }",
                _coreReferences),
            "HomeController",
            "Plain");
    }

    /// <summary>
    /// The cases: a case name, the declarations (after the stand-in framework types), the comma-separated type names whose
    /// MA0182 must come back suppressed and those whose MA0182 must not.
    /// </summary>
    public static TheoryData<string, string, string, string> Cases()
    {
        return new()
        {
            { "controller", "internal class HomeController : Microsoft.AspNetCore.Mvc.ControllerBase { }", "HomeController", string.Empty },
            { "controller through an intermediate base", "internal class Base : Microsoft.AspNetCore.Mvc.ControllerBase { } internal class Leaf : Base { }", "Base,Leaf", string.Empty },
            { "request handler with a result", "internal class Handler : MediatR.IRequestHandler<int, string> { }", "Handler", string.Empty },
            { "request handler without a result", "internal class Handler : MediatR.IRequestHandler<int> { }", "Handler", string.Empty },
            { "notification handler", "internal class Handler : MediatR.INotificationHandler<int> { }", "Handler", string.Empty },
            { "design-time factory", "internal class Factory : Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory<int> { }", "Factory", string.Empty },
            { "handler interface through a base class", "internal class HandlerBase : MediatR.INotificationHandler<int> { } internal class Leaf : HandlerBase { }", "HandlerBase,Leaf", string.Empty },
            { "record class handler", "internal record RecordHandler : MediatR.INotificationHandler<int>;", "RecordHandler", string.Empty },
            { "plain class", "internal class Plain { }", string.Empty, "Plain" },
            { "names that only look right", "internal class FooController { } internal class FooHandler { }", string.Empty, "FooController,FooHandler" },
            { "another ControllerBase", "internal class NotMvc : Other.ControllerBase { }", string.Empty, "NotMvc" },
            { "struct handler", "internal struct StructHandler : MediatR.INotificationHandler<int> { }", string.Empty, "StructHandler" },
            { "record struct handler", "internal record struct RecordStructHandler : MediatR.INotificationHandler<int>;", string.Empty, "RecordStructHandler" },
            { "interface extending a handler", "internal interface IMyHandler : MediatR.IRequestHandler<int, string> { }", string.Empty, "IMyHandler" },
        };
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Ma0182_IsSuppressedOnReflectionActivatedClassesOnlyAsync(string name, string declarations, string suppressed, string notSuppressed)
    {
        Dictionary<string, bool> byType = await SuppressorHarness.SuppressedByTypeAsync(
            new ReflectionActivatedTypeSuppressor(),
            FrameworkTypes + declarations,
            _coreReferences,
            Ma0182);

        SuppressorHarness.AssertTypeSuppression(byType, name, SuppressorHarness.Names(suppressed), SuppressorHarness.Names(notSuppressed));
    }

    [Fact]
    public async Task WithoutTheFrameworkTypes_NothingIsSuppressedAsync()
    {
        Dictionary<string, bool> byType = await SuppressorHarness.SuppressedByTypeAsync(
            new ReflectionActivatedTypeSuppressor(),
            "internal class HomeController { } internal class Anything { }",
            _coreReferences,
            Ma0182);

        SuppressorHarness.AssertTypeSuppression(byType, "no framework types", suppressed: [], notSuppressed: ["HomeController", "Anything"]);
    }

    /// <summary>
    /// One framework type is enough for the suppressor to run: only the controller base, or only one handler interface.
    /// </summary>
    [Theory]
    [InlineData("namespace Microsoft.AspNetCore.Mvc { public abstract class ControllerBase { } }", "internal class Activated : Microsoft.AspNetCore.Mvc.ControllerBase { }")]
    [InlineData("namespace MediatR { public interface INotificationHandler<T> { } }", "internal class Activated : MediatR.INotificationHandler<int> { }")]
    public async Task WithOnlyOneFrameworkType_ItsClassIsSuppressedAsync(string framework, string declaration)
    {
        Dictionary<string, bool> byType = await SuppressorHarness.SuppressedByTypeAsync(
            new ReflectionActivatedTypeSuppressor(),
            framework + "\n" + declaration + " internal class Plain { }",
            _coreReferences,
            Ma0182);

        SuppressorHarness.AssertTypeSuppression(byType, "one framework type", suppressed: ["Activated"], notSuppressed: ["Plain"]);
    }
}
