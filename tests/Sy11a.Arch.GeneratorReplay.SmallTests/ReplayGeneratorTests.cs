using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Sy11a.Arch.GeneratorReplay.SmallTests;

/// <summary>
/// The gate's replay generator (#1369 S2b, #1377): run by the compiler's own generator driver over an empty compilation, it
/// emits exactly the (hint, text) pairs it was loaded with, in order, and nothing it was not; an instance never loaded emits
/// nothing; a second, different list is a programming error; and a pair the compiler refuses (a hint twice) is the driver's
/// reported generator failure, never a silent drop of one text.
/// </summary>
public sealed class ReplayGeneratorTests
{
    private static readonly KeyValuePair<string, string>[] _recorded =
    [
        new("Gen.Assembly/Gen.Assembly.Generator/First.g.cs", "namespace Generated { public static class First { } }\n"),
        new("Other/Other.Generator`1+Nested/sub/Second.cs", "namespace Generated { internal static class Second { public const string Text = \"\u00e9\u4e2d\"; } }\n"),
    ];

    private static GeneratorDriverRunResult Run(ReplayGenerator generator)
    {
        CSharpCompilation compilation = CSharpCompilation.Create("Replayed", options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generator).RunGenerators(compilation, TestContext.Current.CancellationToken);
        return driver.GetRunResult();
    }

    private static List<KeyValuePair<string, string>> Emitted(GeneratorDriverRunResult result)
        => [.. Assert.Single(result.Results).GeneratedSources.Select(source => new KeyValuePair<string, string>(source.HintName, source.SourceText.ToString()))];

    [Fact]
    public void ALoadedGenerator_EmitsExactlyTheRecordedPairsInOrder()
    {
        ReplayGenerator generator = new();
        generator.Load(_recorded);

        GeneratorDriverRunResult result = Run(generator);

        Assert.Equal(_recorded, Emitted(result));
        Assert.Empty(result.Diagnostics);
        Assert.Equal(_recorded.Length, result.GeneratedTrees.Length);
    }

    // The compiler appends ".cs" to a hint without it; the text is still the recorded one.
    [Fact]
    public void AHintWithoutTheExtension_IsEmittedWithIt()
    {
        ReplayGenerator generator = new();
        generator.Load([new("Asm/Asm.Type/NoExtension", "class NoExtension { }\n")]);

        KeyValuePair<string, string> emitted = Assert.Single(Emitted(Run(generator)));

        Assert.Equal("Asm/Asm.Type/NoExtension.cs", emitted.Key);
        Assert.Equal("class NoExtension { }\n", emitted.Value);
    }

    [Fact]
    public void AGeneratorNeverLoaded_EmitsNothing()
    {
        GeneratorDriverRunResult result = Run(new ReplayGenerator());

        Assert.Empty(Emitted(result));
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void AnEmptyList_EmitsNothing()
    {
        ReplayGenerator generator = new();
        generator.Load([]);

        Assert.Empty(Emitted(Run(generator)));
    }

    [Fact]
    public void LoadingNull_Throws()
        => Assert.Throws<ArgumentNullException>(() => new ReplayGenerator().Load(null!));

    // The same list again is the same project's: accepted, and emitted once.
    [Fact]
    public void TheSameListLoadedTwice_IsEmittedOnce()
    {
        ReplayGenerator generator = new();
        generator.Load(_recorded);
        generator.Load(_recorded);

        Assert.Equal(_recorded, Emitted(Run(generator)));
    }

    // Another list, even with equal content, is another project's sources: refused, and the first list stays the one emitted.
    [Fact]
    public void AnotherList_IsRefusedAndTheFirstStays()
    {
        ReplayGenerator generator = new();
        generator.Load(_recorded);

        InvalidOperationException refusal = Assert.Throws<InvalidOperationException>(() => generator.Load([.. _recorded]));

        Assert.Equal("the replay generator was loaded with the sources of another project (#1369)", refusal.Message);
        Assert.Equal(_recorded, Emitted(Run(generator)));
    }

    // The compiler refuses a hint twice (ignoring case and the ".cs" it appends). The replay does not choose a text: the driver
    // reports the generator's failure and keeps none of its output, which the rebuild refuses as a short replay.
    [Theory]
    [InlineData("Asm/T/Same.cs", "Asm/T/Same.cs")]
    [InlineData("Asm/T/Same.cs", "asm/t/same.CS")]
    [InlineData("Asm/T/Same", "Asm/T/Same.cs")]
    public void AHintTwice_IsAReportedGeneratorFailureNotASilentDrop(string first, string second)
    {
        ReplayGenerator generator = new();
        generator.Load([new(first, "class A { }\n"), new(second, "class B { }\n")]);

        GeneratorDriverRunResult result = Run(generator);

        GeneratorRunResult run = Assert.Single(result.Results);
        Assert.NotNull(run.Exception);
        Assert.Empty(run.GeneratedSources);
        Diagnostic failure = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticSeverity.Warning, failure.Severity);
        Assert.Contains(nameof(ReplayGenerator), failure.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // The replay reads nothing of the compilation: the same output over a compilation that already has sources of its own.
    [Fact]
    public void TheOutput_DoesNotDependOnTheCompilation()
    {
        ReplayGenerator generator = new();
        generator.Load(_recorded);
        CSharpCompilation compilation = CSharpCompilation.Create(
            "WithSources",
            [CSharpSyntaxTree.ParseText("namespace Hand { class Written { } }\n", cancellationToken: TestContext.Current.CancellationToken)],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriverRunResult result = CSharpGeneratorDriver.Create(generator).RunGenerators(compilation, TestContext.Current.CancellationToken).GetRunResult();

        Assert.Equal(_recorded, Emitted(result));
    }
}
