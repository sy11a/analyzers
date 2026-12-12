using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Analyzers.TestGate;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// SYT0001 and SYT0002 run in process on a <see cref="CSharpCompilation"/> with fixed analyzer options, without a
/// build: the cases that need no MSBuild (the conflict, the invalid value and the missing attribute class).
/// </summary>
public sealed class TestTierAnalyzerTests
{
    private static readonly MetadataReference[] _coreReferences = TestGateAnalyzerHarness.CoreReferences();

    private static CSharpCompilation Compile(string name, string source, MetadataReference[] references)
    {
        return CSharpCompilation.Create(
            name,
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static MetadataReference SupportReference(params string[] tierValues)
    {
        string stamps = string.Concat(tierValues.Select(t => $"[assembly: System.Reflection.AssemblyMetadata(\"Sy11aTestTier\", \"{t}\")]{Environment.NewLine}"));
        return Compile("Support", stamps + "public class Support { }", _coreReferences).ToMetadataReference();
    }

    private static Dictionary<string, string> Options(string? tier, string? isTestProject = null)
    {
        Dictionary<string, string> options = [with(StringComparer.Ordinal)];
        if (tier is not null)
        {
            options["build_property.Sy11aTestTier"] = tier;
        }

        if (isTestProject is not null)
        {
            options["build_property.IsTestProject"] = isTestProject;
        }

        return options;
    }

    private static async Task<(string Id, string Message)[]> AnalyzeAsync(Dictionary<string, string> options, params MetadataReference[] references)
    {
        CSharpCompilation compilation = Compile("Tests", "public class Tests { }", references);
        return TestGateAnalyzerHarness.IdsAndMessages(
            await TestGateAnalyzerHarness.WithOptions(compilation, new TestTierAnalyzer(), options).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken));
    }

    // The message of the one finding of the analysis, which must be SYT0002.
    private static async Task<string> Syt0002MessageAsync(Dictionary<string, string> options, params MetadataReference[] references)
    {
        (string id, string message) = Assert.Single(await AnalyzeAsync(options, references));
        Assert.Equal("SYT0002", id);
        return message;
    }

    [Fact]
    public async Task ReferenceCarryingTwoDifferentTiers_IsSyt0002AsConflictingAsync()
    {
        string message = await Syt0002MessageAsync(Options("small"), [.. _coreReferences, SupportReference("small", "large")]);

        Assert.Contains("references 'Support'", message, StringComparison.Ordinal);
        Assert.Contains("metadata conflicts", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReferenceCarryingAnInvalidTier_IsSyt0002Async()
    {
        string message = await Syt0002MessageAsync(Options("small"), [.. _coreReferences, SupportReference("huge")]);

        Assert.Contains("'huge' is not one of small, medium or large", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReferenceCarryingAValidAndAnInvalidTier_IsSyt0002Async()
    {
        string message = await Syt0002MessageAsync(Options("large"), [.. _coreReferences, SupportReference("small", "huge")]);

        Assert.Contains("'huge' is not one of small, medium or large", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompilationWithoutTheAssemblyMetadataAttributeClass_IsSyt0002AndNotSilentAsync()
    {
        string message = await Syt0002MessageAsync(Options("small"));

        Assert.Contains("System.Reflection.AssemblyMetadataAttribute could not be resolved", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("small", "large", true)]
    [InlineData("small", "medium", true)]
    [InlineData("medium", "large", true)]
    [InlineData("small", "small", false)]
    [InlineData("large", "small", false)]
    public async Task ReferenceOfAHigherTier_IsSyt0002OnlyWhenHigherAsync(string ownTier, string referencedTier, bool reported)
    {
        (string Id, string Message)[] found = await AnalyzeAsync(Options(ownTier), [.. _coreReferences, SupportReference(referencedTier)]);

        if (reported)
        {
            (string id, string message) = Assert.Single(found);
            Assert.Equal("SYT0002", id);
            Assert.Contains($"Sy11aTestTier '{referencedTier}' is a higher tier", message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(found);
        }
    }

    [Fact]
    public async Task ReferenceDeclaringItsOwnAssemblyMetadataAttribute_IsStillReadByFullNameAsync()
    {
        // The code reads the tier: the attribute class is matched by its full metadata name, not by symbol identity, so a
        // source copy of System.Reflection.AssemblyMetadataAttribute in the support assembly still carries its tier.
        const string source = """
            [assembly: System.Reflection.AssemblyMetadata("Sy11aTestTier", "large")]
            namespace System.Reflection
            {
                [System.AttributeUsage(System.AttributeTargets.Assembly, AllowMultiple = true)]
                public sealed class AssemblyMetadataAttribute : System.Attribute
                {
                    public AssemblyMetadataAttribute(string key, string value) { }
                }
            }
            public class Support { }
            """;
        MetadataReference support = Compile("Support", source, _coreReferences).ToMetadataReference();

        string message = await Syt0002MessageAsync(Options("small"), [.. _coreReferences, support]);

        Assert.Contains("Sy11aTestTier 'large' is a higher tier", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReferenceWithoutTheMetadata_IsNotReportedAsync()
    {
        (string Id, string Message)[] found = await AnalyzeAsync(Options("small"), [.. _coreReferences, SupportReference()]);

        Assert.Empty(found);
    }

    [Theory]
    [InlineData(null, "true", true)]
    [InlineData("", "true", true)]
    [InlineData("Small", "true", true)]
    [InlineData("huge", null, true)]
    [InlineData(null, null, false)]
    [InlineData("", null, false)]
    [InlineData("small", "true", false)]
    [InlineData("large", null, false)]
    public async Task TierInput_IsSyt0001OnlyForATestProjectOrAnInvalidNonEmptyTierAsync(string? tier, string? isTestProject, bool reported)
    {
        (string Id, string Message)[] found = await AnalyzeAsync(Options(tier, isTestProject), _coreReferences);

        if (reported)
        {
            (string id, string message) = Assert.Single(found);
            Assert.Equal("SYT0001", id);
            Assert.Contains($"found '{tier}'", message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(found);
        }
    }
}
