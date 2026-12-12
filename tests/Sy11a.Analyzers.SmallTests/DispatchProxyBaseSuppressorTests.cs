using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Analyzers.Suppressors;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// SYS0006 in process: which MA0053 and CA1852 findings <see cref="DispatchProxyBaseSuppressor"/> suppresses. The
/// every-type stand-in analyzer of <see cref="SuppressorHarness"/> reports a finding on the name of every type
/// declaration, the place where MA0053 and CA1852 report, so the cases need no Meziantou or NetAnalyzers. The
/// compilations reference the real runtime assembly that holds <see cref="DispatchProxy"/>: the suppressor matches the
/// metadata type of another assembly only, so a look-alike declared in source must not count. Each case reads back, per
/// declared type name, whether its finding came back suppressed.
/// </summary>
public sealed class DispatchProxyBaseSuppressorTests
{
    private const string Ma0053 = "MA0053";

    private const string Ca1852 = "CA1852";

    private const string DirectProxy = """
        internal class Proxy : System.Reflection.DispatchProxy
        {
            protected override object Invoke(System.Reflection.MethodInfo targetMethod, object[] args) => null;
        }

        internal class Plain { }
        """;

    private const string IndirectProxy = """
        internal abstract class ProxyBase : System.Reflection.DispatchProxy { }

        internal class Leaf : ProxyBase
        {
            protected override object Invoke(System.Reflection.MethodInfo targetMethod, object[] args) => null;
        }

        internal class Plain { }
        """;

    private const string LookAlike = """
        namespace System.Reflection { public abstract class DispatchProxy { } }

        internal class Fake : System.Reflection.DispatchProxy { }
        """;

    private static readonly MetadataReference[] _coreReferences = TestGateAnalyzerHarness.CoreReferences();

    private static readonly MetadataReference[] _proxyReferences = LoadProxyReferences();

    private static MetadataReference[] LoadProxyReferences()
    {
        string coreLibrary = typeof(object).Assembly.Location;
        string dispatchProxy = typeof(DispatchProxy).Assembly.Location;
        Assert.NotEqual(coreLibrary, dispatchProxy, StringComparer.Ordinal);
        return [.. _coreReferences, MetadataReference.CreateFromFile(dispatchProxy)];
    }

    /// <summary>
    /// The shared pipeline case: a direct DispatchProxy subclass (suppressed) next to a plain class (kept).
    /// </summary>
    internal static SuppressorCase PipelineCase()
    {
        return new(
            new DispatchProxyBaseSuppressor(),
            id => SuppressorHarness.EveryTypeAnalyzer(id),
            TestGateAnalyzerHarness.CompileWithoutErrors(DirectProxy, _proxyReferences),
            "Proxy",
            "Plain");
    }

    /// <summary>
    /// The cases against the real DispatchProxy: the reported rule, a case name, the declarations, the comma-separated
    /// type names whose finding must come back suppressed and those whose finding must not.
    /// </summary>
    public static TheoryData<string, string, string, string, string> Cases()
    {
        return new()
        {
            { Ma0053, "direct proxy", DirectProxy, "Proxy", "Plain" },
            { Ca1852, "direct proxy", DirectProxy, "Proxy", "Plain" },
            { Ma0053, "proxy through an intermediate base", IndirectProxy, "ProxyBase,Leaf", "Plain" },
            { Ca1852, "proxy through an intermediate base", IndirectProxy, "ProxyBase,Leaf", "Plain" },
            { Ma0053, "plain classes only", "internal class Plain { } internal class ProxyLike { }", string.Empty, "Plain,ProxyLike" },
            { Ca1852, "plain classes only", "internal class Plain { } internal class ProxyLike { }", string.Empty, "Plain,ProxyLike" },
            { Ma0053, "source look-alike next to the real one", LookAlike, string.Empty, "DispatchProxy,Fake" },
            { Ca1852, "source look-alike next to the real one", LookAlike, string.Empty, "DispatchProxy,Fake" },
        };
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task SealFindings_AreSuppressedOnDispatchProxySubclassesOnlyAsync(string rule, string name, string declarations, string suppressed, string notSuppressed)
    {
        Dictionary<string, bool> byType = await SuppressorHarness.SuppressedByTypeAsync(
            new DispatchProxyBaseSuppressor(),
            declarations,
            _proxyReferences,
            rule);

        SuppressorHarness.AssertTypeSuppression(byType, $"{rule} {name}", SuppressorHarness.Names(suppressed), SuppressorHarness.Names(notSuppressed));
    }

    [Theory]
    [InlineData(Ma0053)]
    [InlineData(Ca1852)]
    public async Task WithOnlyASourceLookAlike_NothingIsSuppressedAsync(string rule)
    {
        Dictionary<string, bool> byType = await SuppressorHarness.SuppressedByTypeAsync(
            new DispatchProxyBaseSuppressor(),
            LookAlike,
            _coreReferences,
            rule);

        SuppressorHarness.AssertTypeSuppression(byType, $"{rule} look-alike only", suppressed: [], notSuppressed: ["DispatchProxy", "Fake"]);
    }

    [Theory]
    [InlineData("CA1822")]
    [InlineData("CA1515")]
    public async Task AnotherRuleOnTheProxyClass_IsNotSuppressedAsync(string otherRule)
    {
        Dictionary<string, bool> byType = await SuppressorHarness.SuppressedByTypeAsync(
            new DispatchProxyBaseSuppressor(),
            IndirectProxy,
            _proxyReferences,
            otherRule);

        SuppressorHarness.AssertTypeSuppression(byType, otherRule, suppressed: [], notSuppressed: ["ProxyBase", "Leaf", "Plain"]);
    }

    [Fact]
    public void SupportedSuppressions_AreOneSys0006DescriptorPerSealRule()
    {
        DiagnosticSuppressor suppressor = new DispatchProxyBaseSuppressor();

        Assert.Equal(2, suppressor.SupportedSuppressions.Length);
        Assert.All(suppressor.SupportedSuppressions, descriptor => Assert.Equal("SYS0006", descriptor.Id));
        Assert.Equal(
            [Ca1852, Ma0053],
            suppressor.SupportedSuppressions.Select(descriptor => descriptor.SuppressedDiagnosticId).Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
        Assert.All(
            suppressor.SupportedSuppressions,
            descriptor => Assert.Contains("DispatchProxy", descriptor.Justification.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }
}
