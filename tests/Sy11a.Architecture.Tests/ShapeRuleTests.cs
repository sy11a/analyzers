using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using static Sy11a.Architecture.Tests.ManifestHarness;
using static Sy11a.Architecture.Tests.ShapeHarness;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// SYA0201 to SYA0204 through the analyzer: a positive and a negative case for each rule, and the message texts (0005 step 4, R-030, S-4).
/// </summary>
public sealed class ShapeRuleTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Both => Manifest("[aggregate, value-object]");

    // The summaries of the run of the source under Both, ordinally sorted (none: nothing is reported).
    private static async Task<string[]> SummariesAsync(string source)
    {
        ImmutableArray<Diagnostic> found = await ShapeHarness.RunAsync(Both, source, Token);

        return Summaries(found);
    }

    // Each listed finding is an error in the source file with exactly this message.
    private static void AssertMessages(ImmutableArray<Diagnostic> found, params (string Summary, string Message)[] messages)
    {
        foreach ((string summary, string message) in messages)
        {
            Diagnostic diagnostic = Only(found, summary);
            Assert.Equal(message, MessageOf(diagnostic), StringComparer.Ordinal);
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal(MetricHarness.SourcePath(0), diagnostic.Location.GetLineSpan().Path, StringComparer.Ordinal);
        }
    }

    // ---- SYA0201 ----

    [Fact]
    public async Task ANonSealedRecordAClassAndAMutableRecordStruct_AreSya0201Async()
    {
        const string Source = """
            namespace N;
            public record OpenRecord : IValueObject;
            public class PlainClass : IValueObject { }
            public record struct MutableRecordStruct : IValueObject;
            """;

        ImmutableArray<Diagnostic> found = await ShapeHarness.RunAsync(Both, Source, Token);

        Assert.Equal(Sorted("SYA0201 OpenRecord", "SYA0201 PlainClass", "SYA0201 MutableRecordStruct"), Summaries(found));
        AssertMessages(
            found,
            ("SYA0201 OpenRecord", "the value object 'OpenRecord' must be a sealed record or a readonly record struct. Fix: declare it as a sealed record or as a readonly record struct."));
    }

    [Fact]
    public async Task ASealedRecordAndAReadonlyRecordStruct_AreNotSya0201Async()
    {
        const string Source = """
            namespace N;
            public sealed record SealedRecord : IValueObject;
            public readonly record struct ReadonlyRecordStruct : IValueObject;
            """;

        string[] found = await SummariesAsync(Source);

        Assert.Empty(found);
    }

    // ---- SYA0202 ----

    [Fact]
    public async Task ASetAndAMutableInstanceField_AreSya0202Async()
    {
        const string Source = """
            namespace N;
            public sealed record Mixed : IValueObject
            {
                public int Settable { get; set; }
                public int MutableField;
            }
            """;

        ImmutableArray<Diagnostic> found = await ShapeHarness.RunAsync(Both, Source, Token);

        Assert.Equal(Sorted("SYA0202 Settable", "SYA0202 MutableField"), Summaries(found));
        AssertMessages(
            found,
            ("SYA0202 Settable", "'Mixed.Settable' is mutable state of the value object 'Mixed'. Fix: make the property get-only or init, or the field readonly, and build a new value instead of changing one."),
            ("SYA0202 MutableField", "'Mixed.MutableField' is mutable state of the value object 'Mixed'. Fix: make the property get-only or init, or the field readonly, and build a new value instead of changing one."));
    }

    [Fact]
    public async Task InitGetOnlyReadonlyConstAndStaticMembers_AreNotSya0202Async()
    {
        const string Source = """
            namespace N;
            public sealed record Fine : IValueObject
            {
                public int Initable { get; init; }
                public int GetOnly { get; }
                public readonly int ReadonlyField = 1;
                public const int Max = 1;
                public static int Counter;
                public static int Shared { get; set; }
            }
            """;

        string[] found = await SummariesAsync(Source);

        Assert.Empty(found);
    }

    // ---- positional records ----

    [Fact]
    public async Task APositionalSealedRecordAndAPositionalReadonlyRecordStruct_AreValueObjectsWithNothingToReportAsync()
    {
        const string Source = """
            namespace N;
            public sealed record Money(decimal Amount) : IValueObject;
            public readonly record struct Price(decimal Amount) : IValueObject;
            """;

        string[] found = await SummariesAsync(Source);

        Assert.Empty(found);
    }

    [Fact]
    public async Task APositionalRecordStructThatIsNotReadonly_IsSya0201AndItsPropertyIsSya0202AndNothingElseAsync()
    {
        const string Source = """
            namespace N;
            public record struct Loose(decimal Amount) : IValueObject;
            """;

        string[] found = await SummariesAsync(Source);

        Assert.Equal(Sorted("SYA0201 Loose", "SYA0202 Amount"), found);
    }

    [Fact]
    public async Task ConstAndStaticFields_AreNeitherSya0202NorSya0203Async()
    {
        const string Source = """
            namespace N;
            public sealed record Fine : IValueObject
            {
                public const int Max = 1;
                public static int Counter;
                public static readonly int Limit = 1;
            }
            public class Order : IAggregateRoot
            {
                public const int Max = 1;
                public static int Counter;
                public static readonly int Limit = 1;
            }
            """;

        string[] found = await SummariesAsync(Source);

        Assert.Empty(found);
    }

    // ---- SYA0203 ----

    [Fact]
    public async Task APublicInternalOrProtectedSetOrInitAndAPublicMutableField_AreSya0203Async()
    {
        const string Source = """
            namespace N;
            public class Order : IAggregateRoot
            {
                public int PublicSet { get; set; }
                public int PublicInit { get; init; }
                internal int InternalSet { get; set; }
                protected int ProtectedSet { get; set; }
                public int PublicField;
            }
            """;

        ImmutableArray<Diagnostic> found = await ShapeHarness.RunAsync(Both, Source, Token);

        Assert.Equal(Sorted("SYA0203 PublicSet", "SYA0203 PublicInit", "SYA0203 InternalSet", "SYA0203 ProtectedSet", "SYA0203 PublicField"), Summaries(found));
        AssertMessages(
            found,
            ("SYA0203 PublicSet", "'Order.PublicSet' lets callers change the aggregate 'Order'. Fix: make the setter private, or the field private or readonly, and change the state through a method of the aggregate."),
            ("SYA0203 PublicField", "'Order.PublicField' lets callers change the aggregate 'Order'. Fix: make the setter private, or the field private or readonly, and change the state through a method of the aggregate."));
    }

    [Fact]
    public async Task APrivateSetAGetOnlyPropertyAndPrivateOrReadonlyFields_AreNotSya0203Async()
    {
        const string Source = """
            namespace N;
            public class Order : IAggregateRoot
            {
                public int PrivateSet { get; private set; }
                public int GetOnly { get; }
                public readonly int ReadonlyField = 1;
                private int _private;
                public void Change() { _private++; PrivateSet++; }
            }
            """;

        string[] found = await SummariesAsync(Source);

        Assert.Empty(found);
    }

    // ---- SYA0204 ----

    private static string Holder(string type)
    {
        return $$"""
            using System.Collections.Generic;
            namespace N;
            public class Holder : IAggregateRoot
            {
                public {{type}} Items { get; } = default!;
            }
            """;
    }

    [Theory]
    [InlineData("List<string>", true)]
    [InlineData("string[]", true)]
    [InlineData("IList<string>", true)]
    [InlineData("ICollection<string>", true)]
    [InlineData("ISet<string>", true)]
    [InlineData("HashSet<string>", true)]
    [InlineData("SortedSet<string>", true)]
    [InlineData("Dictionary<string, int>", true)]
    [InlineData("IDictionary<string, int>", true)]
    [InlineData("SortedDictionary<string, int>", true)]
    [InlineData("System.Collections.ObjectModel.Collection<string>", true)]
    [InlineData("IReadOnlyList<string>", false)]
    [InlineData("IReadOnlyCollection<string>", false)]
    [InlineData("IReadOnlyDictionary<string, int>", false)]
    [InlineData("IEnumerable<string>", false)]
    [InlineData("string", false)]
    [InlineData("Queue<string>", false)]
    public async Task OnlyTheTypesOfTheFixedList_AreSya0204Async(string type, bool reported)
    {
        string[] expected = reported ? ["SYA0204 Items"] : [];

        string[] found = await SummariesAsync(Holder(type));

        Assert.Equal(expected, found);
    }

    [Fact]
    public async Task APrivateListFieldAndAPrivateListProperty_AreNotSya0204Async()
    {
        const string Source = """
            using System.Collections.Generic;
            namespace N;
            public class Basket : IAggregateRoot
            {
                private readonly List<string> _items = new();
                private List<string> Hidden { get; } = new();
                public IReadOnlyList<string> Items => _items;
            }
            """;

        string[] found = await SummariesAsync(Source);

        Assert.Empty(found);
    }

    [Fact]
    public async Task APublicListPropertyAndAPublicListField_AreSya0204WithTheTypeInTheMessageAsync()
    {
        const string Source = """
            using System.Collections.Generic;
            namespace N;
            public class Basket : IAggregateRoot
            {
                public List<string> Items { get; } = new();
                public readonly string[] Names = [];
            }
            """;

        ImmutableArray<Diagnostic> found = await ShapeHarness.RunAsync(Both, Source, Token);

        Assert.Equal(Sorted("SYA0204 Items", "SYA0204 Names"), Summaries(found));
        AssertMessages(
            found,
            ("SYA0204 Items", "'Basket.Items' exposes the mutable collection type 'List<string>' of the aggregate 'Basket'. Fix: keep the collection in a private field, expose a read-only interface over it, and change it through a method of the aggregate."),
            ("SYA0204 Names", "'Basket.Names' exposes the mutable collection type 'string[]' of the aggregate 'Basket'. Fix: keep the collection in a private field, expose a read-only interface over it, and change it through a method of the aggregate."));
    }

    [Fact]
    public async Task OneMemberCanBeBothSya0203AndSya0204Async()
    {
        const string Source = """
            using System.Collections.Generic;
            namespace N;
            public class Basket : IAggregateRoot
            {
                public List<string> Items { get; set; } = new();
                public List<string> Field = new();
            }
            """;

        string[] found = await SummariesAsync(Source);

        Assert.Equal(Sorted("SYA0203 Items", "SYA0204 Items", "SYA0203 Field", "SYA0204 Field"), found);
    }
}
