using Microsoft.CodeAnalysis;
using Sy11a.Analyzers.Suppressors;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// SYS0001 in process: which CA1515 findings <see cref="MakeTypesInternalSuppressor"/> suppresses. The every-type
/// stand-in analyzer of <see cref="SuppressorHarness"/> reports a finding on the name of every type declaration, the
/// place where CA1515 reports, so the cases need no NetAnalyzers. Each case reads back, per declared type name, whether
/// its finding came back suppressed.
/// </summary>
public sealed class MakeTypesInternalSuppressorTests
{
    private const string Ca1515 = "CA1515";

    private static readonly MetadataReference[] _coreReferences = TestGateAnalyzerHarness.CoreReferences();

    private static readonly MetadataReference[] _xunitReferences = LoadXunitReferences();

    private static MetadataReference[] LoadXunitReferences()
    {
        Type[] xunitTypes = [typeof(CollectionDefinitionAttribute), typeof(IClassFixture<>), typeof(ICollectionFixture<>), typeof(AssemblyFixtureAttribute)];
        // xunit.v3.core is a netstandard2.0 assembly: its attributes name System.Attribute through netstandard.dll.
        string netstandard = Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "netstandard.dll");
        IEnumerable<string> paths = xunitTypes.Select(t => t.Assembly.Location).Append(netstandard).Distinct(StringComparer.Ordinal);
        return [.. _coreReferences, .. paths.Select(path => MetadataReference.CreateFromFile(path))];
    }

    /// <summary>
    /// The shared pipeline case: a collection definition (suppressed) next to a plain class (kept).
    /// </summary>
    internal static SuppressorCase PipelineCase()
    {
        return new(
            new MakeTypesInternalSuppressor(),
            id => SuppressorHarness.EveryTypeAnalyzer(id),
            TestGateAnalyzerHarness.CompileWithoutErrors(
                "using Xunit; [CollectionDefinition(\"Console\")] public sealed class ConsoleCollection { } public sealed class Plain { }",
                _xunitReferences),
            "ConsoleCollection",
            "Plain");
    }

    /// <summary>
    /// The xUnit cases: a case name, the declarations (global namespace, after <c>using Xunit;</c>), the comma-separated type
    /// names whose CA1515 must come back suppressed and those whose CA1515 must not.
    /// </summary>
    public static TheoryData<string, string, string, string> XunitCases()
    {
        return new()
        {
            { "collection definition, plain class", "[CollectionDefinition(\"Console\")] public sealed class ConsoleCollection { } public sealed class Plain { }", "ConsoleCollection", "Plain" },
            { "class fixture", "public sealed class DatabaseFixture { } public sealed class DatabaseTests : IClassFixture<DatabaseFixture> { }", "DatabaseFixture", "DatabaseTests" },
            { "collection fixture", "public sealed class SharedServer { } [CollectionDefinition(\"Server\")] public sealed class ServerCollection : ICollectionFixture<SharedServer> { }", "SharedServer,ServerCollection", string.Empty },
            { "assembly fixture", "[assembly: AssemblyFixture(typeof(ProcessFixture))] public sealed class ProcessFixture { } public sealed class Unrelated { }", "ProcessFixture", "Unrelated" },
            { "generic fixture", "public sealed class Box<T> { } public sealed class BoxTests : IClassFixture<Box<int>> { }", "Box", "BoxTests" },
            { "nested test class", "public sealed class NestedFixture { } public static class Outer { public static class Middle { public sealed class InnerTests : IClassFixture<NestedFixture> { } } }", "NestedFixture", "InnerTests" },
            { "interface fixture", "public interface IServiceFixture { } public sealed class ServiceTests : IClassFixture<IServiceFixture> { }", string.Empty, "IServiceFixture" },
        };
    }

    [Theory]
    [MemberData(nameof(XunitCases))]
    public async Task Ca1515_IsSuppressedOnCollectionDefinitionsAndClassFixturesOnlyAsync(string name, string declarations, string suppressed, string notSuppressed)
    {
        Dictionary<string, bool> byType = await SuppressorHarness.SuppressedByTypeAsync(
            new MakeTypesInternalSuppressor(),
            "using Xunit;\n\n" + declarations,
            _xunitReferences,
            Ca1515);

        SuppressorHarness.AssertTypeSuppression(byType, name, SuppressorHarness.Names(suppressed), SuppressorHarness.Names(notSuppressed));
    }

    [Fact]
    public async Task WithoutXunitReferenced_NothingIsSuppressedAsync()
    {
        Dictionary<string, bool> byType = await SuppressorHarness.SuppressedByTypeAsync(
            new MakeTypesInternalSuppressor(),
            "public sealed class Anything { }",
            _coreReferences,
            Ca1515);

        SuppressorHarness.AssertTypeSuppression(byType, "no xunit", suppressed: [], notSuppressed: ["Anything"]);
    }
}
