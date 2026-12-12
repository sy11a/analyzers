using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static Sy11a.Architecture.Tests.ManifestHarness;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// Which uses count (0003 plan "Shape" 6): what the source names, not what the compiler adds. Domain may use only itself
/// and <c>@dotnet-core</c>, so every named Infrastructure symbol is one SYA0001.
/// </summary>
public sealed partial class DependencyUseTests
{
    private const string Infrastructure = """
        namespace App.Infrastructure;

        public interface IThing { }
        public class Widget { public Widget Next { get; set; } public static int Count; }
        public class Box<T> { }
        public static class Tools { public static int Run() => 1; public static int Value = 2; }
        public static class Ext { public static int Twice(this Widget w) => 1; }
        public static class Factory
        {
            public static Widget Create() => new Widget();
            public static Widget[] Many() => null;
            public static System.Threading.Tasks.Task<Widget> Later() => null;
        }
        public class Outer { public class Inner { } public class Mid { public class Inner { } } }
        public class TagAttribute : System.Attribute { }
        public class Res : System.IDisposable { public void Dispose() { } public static Res Make() => null; }
        public class Pair { public void Deconstruct(out int a, out int b) { a = 0; b = 0; } public static Pair Make() => null; }
        public class Money { public static Money operator +(Money a, Money b) => a; }
        """;

    private static readonly string _kindsManifest = Lines(
        "version: 1",
        "layers:",
        "  Domain:",
        "    namespaces: [\"App.Domain\"]",
        "  Infrastructure:",
        "    namespaces: [\"App.Infrastructure\"]",
        "rules:",
        "  - from: Domain",
        "    to: [\"@dotnet-core\", Domain]",
        "    principle: pure-domain",
        "  - from: Infrastructure",
        "    to: [\"@dotnet-core\"]",
        "    principle: infra");

    private static readonly string _predefinedManifest = Lines(
        "version: 1",
        "layers:",
        "  Domain:",
        "    namespaces: [\"App.Domain\"]",
        "  Infrastructure:",
        "    namespaces: [\"App.Infrastructure\"]",
        "rules:",
        "  - from: Domain",
        "    to: [Domain]",
        "    principle: pure-domain",
        "  - from: Infrastructure",
        "    to: [\"@dotnet-core\"]",
        "    principle: infra");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string, string[]> Uses { get; } = new()
    {
        { "public class C : Widget { }", ["App.Infrastructure.Widget"] },
        { "public class C : IThing { }", ["App.Infrastructure.IThing"] },
        { "[Mark] public class C { }", ["App.Infrastructure.MarkAttribute.MarkAttribute()"] },
        { "public class C { public Widget F; }", ["App.Infrastructure.Widget"] },
        { "public class C { public Widget P { get; set; } }", ["App.Infrastructure.Widget"] },
        { "public class C { public void M(Widget w) { } }", ["App.Infrastructure.Widget"] },
        { "public class C { public Widget M() => null; }", ["App.Infrastructure.Widget"] },
        { "public class C { public Box<Widget> F; }", ["App.Infrastructure.Box<App.Infrastructure.Widget>", "App.Infrastructure.Widget"] },
        { "public class C { public object F = typeof(Widget); }", ["App.Infrastructure.Widget"] },
        { "public class C { public string F = nameof(Widget); }", ["App.Infrastructure.Widget"] },
        { "public class C { public object F = new Widget(); }", ["App.Infrastructure.Widget"] },
        { "public class C { public int F = Tools.Value; }", ["App.Infrastructure.Tools", "App.Infrastructure.Tools.Value"] },
        { "public class C { public int F = Tools.Run(); }", ["App.Infrastructure.Tools", "App.Infrastructure.Tools.Run()"] },
        { "public class C { public int M(Widget w) => w.Twice(); }", ["App.Infrastructure.Widget", "App.Infrastructure.Widget.Twice()"] },
        { "public class C { public void M() { Widget w = null; } }", ["App.Infrastructure.Widget"] },
        { "public class C { public bool M(object o) => o is Widget; }", ["App.Infrastructure.Widget"] },
        { "public class C { public bool M(object o) => o is Widget w; }", ["App.Infrastructure.Widget"] },
        { "public class C { public Widget[] F; }", ["App.Infrastructure.Widget"] },
        { "public class C { public Outer.Inner F; }", ["App.Infrastructure.Outer.Inner"] },
        { "public class C { public App.Infrastructure.Widget F; }", ["App.Infrastructure.Widget"] },
        { "public class C { public App.Infrastructure.Outer.Inner F; }", ["App.Infrastructure.Outer.Inner"] },
        { "public class C { public App.Infrastructure.Outer.Mid.Inner F; }", ["App.Infrastructure.Outer.Mid.Inner"] },
        { "public class C { public global::App.Infrastructure.Widget F; }", ["App.Infrastructure.Widget"] },
        { "public class C { public object F = Factory.Create(); }", ["App.Infrastructure.Factory", "App.Infrastructure.Factory.Create()"] },
    };

    public static TheoryData<string, string[]> NotUses { get; } = new()
    {
        { "public class C { public void M() { var x = Factory.Create(); } }", ["App.Infrastructure.Factory", "App.Infrastructure.Factory.Create()"] },
        { "public class C { public void M() { foreach (var x in Factory.Many()) { } } }", ["App.Infrastructure.Factory", "App.Infrastructure.Factory.Many()"] },
        {
            "public class C { public async System.Threading.Tasks.Task M() { await Factory.Later(); } }",
            ["App.Infrastructure.Factory", "App.Infrastructure.Factory.Later()"]
        },
        {
            "public class C { public Money Add(Money a, Money b) => a + b; }",
            ["App.Infrastructure.Money", "App.Infrastructure.Money", "App.Infrastructure.Money"]
        },
        { "public class C { public void M() { var a = new { X = 1 }; _ = a.X; } }", [] },
        {
            "public class C { public void M() { using var r = Res.Make(); } }",
            ["App.Infrastructure.Res", "App.Infrastructure.Res.Make()"]
        },
        {
            "public class C { public void M() { var (a, b) = Pair.Make(); } }",
            ["App.Infrastructure.Pair", "App.Infrastructure.Pair.Make()"]
        },
        { "public class C { public bool M(Widget w) => w is var x; }", ["App.Infrastructure.Widget"] },
        { "public class C { }", [] },
        { "public class G<T> { public T F; public T M(T t) => t; }", [] },
        { "public class C { public void M() { } }", [] },
    };

    [Theory]
    [MemberData(nameof(Uses))]
    public async Task EveryNamedSymbol_IsOneUseAsync(string body, IEnumerable<string> expected)
    {
        string[] used = await UsedNamesAsync(_kindsManifest, body);

        Assert.Equal([.. expected.Order(StringComparer.Ordinal)], used);
    }

    [Theory]
    [MemberData(nameof(NotUses))]
    public async Task WhatTheCompilerAddsOrDeclares_IsNotAUseAsync(string body, IEnumerable<string> expected)
    {
        string[] used = await UsedNamesAsync(_kindsManifest, body);

        Assert.Equal([.. expected.Order(StringComparer.Ordinal)], used);
    }

    [Fact]
    public async Task APredefinedType_IsAUseOfItsSystemTypeAsync()
    {
        string[] used = await UsedNamesAsync(_predefinedManifest, "public class C { public int F; public string G; public void M() { } }");

        Assert.Equal(["int", "string"], used);
    }

    [Fact]
    public async Task AGenericQualifiedName_CountsTheGenericTypeAndItsTypeArgumentAsync()
    {
        string[] used = await UsedNamesAsync(_predefinedManifest, "public class C { public App.Infrastructure.Box<int> F; }");

        Assert.Equal(["App.Infrastructure.Box<int>", "int"], used);
    }

    [Fact]
    public async Task AnArrayOfAPredefinedType_IsAUseOfItsElementTypeAsync()
    {
        string[] used = await UsedNamesAsync(_predefinedManifest, "public class C { public int[] F; }");

        Assert.Equal(["int"], used);
    }

    [Fact]
    public async Task APredefinedType_IsAllowedWhenTheSetAllowsSystemAsync()
    {
        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(_kindsManifest, Domain("public class C { public int F; public string G; public object[] H; }"), Token, extraReferences: MarkLibrary());

        Assert.Empty(found);
    }

    [Fact]
    public async Task UsingDirectivesAndNamespaceNames_AreNotUsesAsync()
    {
        const string Source = """
            using App.Infrastructure;
            using static App.Infrastructure.Tools;
            using W = App.Infrastructure.Widget;

            namespace App.Domain.Sub
            {
                public class C { }
            }
            """;
        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(
            _kindsManifest,
            [("/src/infra.cs", Infrastructure), ("/src/domain.cs", Source)],
            Token);

        Assert.Empty(found);
    }

    [Fact]
    public async Task ANamespaceQualifiedName_IsOneUseOfItsRightmostSymbolAsync()
    {
        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(_kindsManifest, Domain("public class C { public App.Infrastructure.Widget F; }"), Token, extraReferences: MarkLibrary());

        Diagnostic only = Assert.Single(found);
        Assert.Equal("SYA0001", only.Id, StringComparer.Ordinal);
        Assert.Equal("Widget", DependencyHarness.TextOf(only.Location), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("[Tag] public class C { }")]
    [InlineData("public class C : Widget { }")]
    [InlineData("public class C<T> where T : IThing { }")]
    [InlineData("public class C { public class N { public Widget F; } }")]
    public async Task TheSourceNamespace_IsTheNamespaceOfTheTypeBlockScopedOrFileScopedAsync(string body)
    {
        string[] sources =
        [
            "using App.Infrastructure;\nnamespace A.B\n{\n" + body + "\n}\n",
            "using App.Infrastructure;\nnamespace A.B;\n" + body + "\n",
        ];

        foreach (string source in sources)
        {
            ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(
                _kindsManifest,
                [("/src/infra.cs", Infrastructure), ("/src/s.cs", source)],
                Token);

            Diagnostic only = Assert.Single(found);
            Assert.Equal("SYA0001", only.Id, StringComparer.Ordinal);
            Assert.StartsWith("'A.B' uses ", MessageOf(only), StringComparison.Ordinal);
        }
    }

    // The infrastructure source and a file of App.Domain that holds body, with App.Infrastructure imported.
    private static (string Path, string Text)[] Domain(string body)
        => [("/src/infra.cs", Infrastructure), ("/src/domain.cs", "using App.Infrastructure;\nnamespace App.Domain;\n" + body + "\n")];

    // A referenced library outside the compilation that declares App.Infrastructure.MarkAttribute.
    private static MetadataReference[] MarkLibrary()
    {
        CSharpCompilation library = DependencyHarness.Compile(
            [("/lib/mark.cs", "namespace App.Infrastructure { public class MarkAttribute : System.Attribute { } }")],
            extraReferences: null,
            Token);
        return [library.ToMetadataReference()];
    }

    private static async Task<string[]> UsedNamesAsync(string manifest, string body)
    {
        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(manifest, Domain(body), Token, extraReferences: MarkLibrary());

        Assert.All(found, d => Assert.True(
            string.Equals(d.Id, "SYA0001", StringComparison.Ordinal) && UsesPattern.IsMatch(MessageOf(d)),
            d.Id + ": " + MessageOf(d)));
        return
        [
            .. found
                .Select(d => UsesPattern.Match(MessageOf(d)).Groups["symbol"].Value)
                .Order(StringComparer.Ordinal),
        ];
    }

    [GeneratedRegex(@"^'App\.Domain' uses '(?<symbol>.+?)' \(", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UsesPattern { get; }
}
