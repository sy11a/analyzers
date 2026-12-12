using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The SYA1201 carve-out for declaration-only syntax (0004 R-040a, S-3a, #710): <c>DeclarationOnlySyntax.CountLogicTokens</c> and
/// <c>DeclarationOnlySyntax.HasDisabledCode</c> on a marked span of a parsed source. A span that lies wholly in declaration-only syntax counts 0.
/// The span of a case is the text between <c>⟦</c> and <c>⟧</c>; a member case sits inside a class body, and for the file cases (<c>CoveredFileCases</c>, <c>NotCoveredFileCases</c>) the marked text is the whole file.
/// </summary>
public sealed class DeclarationOnlySyntaxTests
{
    private const char Open = '⟦';

    private const char Close = '⟧';

    private const string Row = "new RuleInfo(Id: \"X\", Title: \"t\", FullDescription: null, HelpUri: null, Why: \"w\", Do: \"d\", Not: \"n\")";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string> CoveredCases { get; } =
    [
        // Positional types with no members: the whole head.
        "⟦internal sealed record R([property: JsonPropertyName(\"a\")] string? A = null, int? B = null);⟧",
        "⟦internal sealed record R([property: JsonPropertyName(\"a\")] string? A = null, int? B = null) { }⟧",
        "⟦internal sealed record R(string A) : Base(\"x\", 1);⟧",
        "⟦internal sealed record R(string A) : Base(\"x\", 1) { }⟧",
        "⟦internal sealed record R(string A) : Base(-1, \"a\" + \"b\", default(int));⟧",
        "⟦internal readonly record struct R(string A);⟧",
        "⟦public sealed class C(string a, int b);⟧",
        // Attribute lists.
        "⟦[Obsolete(\"x\")]⟧ public int F;",
        "⟦[Serializable, Obsolete]⟧\n    public int F;",
        "// before\n    ⟦// inside\n    [Obsolete(\"x\")] // after⟧\n    public int F;",
        // Auto-properties.
        "⟦public int A { get; set; }⟧",
        "⟦public int A { get; set; } = 5;⟧",
        "⟦public string A { get; } = \"a\";⟧",
        "⟦public string? A { get; init; } = null;⟧",
        // The three extra literal forms.
        "⟦public int A { get; } = default(int);⟧",
        "⟦public int A { get; } = -1;⟧",
        "⟦public string A { get; } = \"a\" + \"b\";⟧",
        "⟦public int A { get; } = default;⟧",
        "object _t = ⟦[default]⟧;",
        "object _t = ⟦[default(int)]⟧;",
        "object _t = ⟦[-1]⟧;",
        "object _t = ⟦[\"a\" + \"b\"]⟧;",
        "object _t = ⟦[default(int), -1, \"a\" + \"b\"]⟧;",
        // Tables: the RuleInfoTable shape.
        "IReadOnlyList<RuleInfo> _t =\n    ⟦[\n        " + Row + ",\n        " + Row + ",\n        " + Row + ",\n    ]⟧;",
        // Tables: the BypassRules shape, the region is the initializer.
        "Dictionary<string, RuleInfo> _t = new Dictionary<string, RuleInfo>(StringComparer.Ordinal)\n    ⟦{\n        [\"A\"] = " + Row + ",\n        [\"B\"] = " + Row + ",\n    }⟧;",
        "object _t = ⟦[new T(\"a\", new U(1, 'c', true, null)), new T(\"b\", new U(2, 'd', false, null))]⟧;",
        "object _t = new T() ⟦{ Name = \"x\", Count = 3 }⟧;",
        "object _t = new T ⟦{ Name = \"x\" }⟧;",
        "object _t = new D() ⟦{ [\"a\", \"b\"] = new T() }⟧;",
        "object _t = new D() ⟦{ [\"a\", 1] = new T(), [\"b\", 2] = new T() }⟧;",
        "object _t = ⟦[]⟧;",
        // #910: a name is data (it was logic in #710).
        "⟦internal sealed record R(string A) : Base(\"x\", Texts.A);⟧",
        "⟦public int A { get; } = Texts.A;⟧",
        "⟦public int A { get; } = A.B + C;⟧",
        "IReadOnlyList<RuleInfo> _t =\n    ⟦[\n        " + Row + ",\n        new RuleInfo(Id: \"X\", Title: Texts.A, FullDescription: null, HelpUri: null, Why: \"w\", Do: \"d\", Not: \"n\"),\n    ]⟧;",
        // #1102 R10: a run of constants is a table of names.
        "⟦private const string A = \"a\";⟧",
        "⟦private const string A = \"a\";\n    private const string B = \"b\";\n    public const int C = 3, D = -1;⟧",
        "⟦private const string A = Texts.A + \"x\";⟧",
        // #1102 R11: switch arms that each make one call, the comma after an arm included.
        "string _t = x switch { ⟦\"quota\" => Commands.Quota(args[1..]),\n        \"usage\" => Commands.Usage(args[1..]),\n        _ => Fail(args),⟧ };",
        "string _t = x switch { ⟦\"quota\" => Commands.Quota(args[1..]),⟧ \"usage\" => Commands.Usage(args[1..]) };",
        "string _t = x switch { ⟦\"a\" or \"b\" => Foo(a),\n        Kind.A => Foo(args[^1]),\n        not null => Foo(args[1..2], ref b),⟧ _ => Fail() };",
        // Trivia inside the span does not matter.
        "object _t = ⟦[\n        // first\n        new T(\"a\"),\n\n        /* two */ new T(\"b\"), // end\n    ]⟧;",
    ];

    public static TheoryData<string, int> NotCoveredCases { get; } = new()
    {
        // Positional type with a primary-constructor base whose argument is logic.
        { "⟦internal sealed record R(string A) : Base(Compute());⟧", 10 },
        // A positional record with a member: the head is outside.
        { "⟦internal sealed record R(int A)⟧ { public int M() => A; }", 2 },
        { "internal sealed ⟦record⟧ R(int A) { public int M() => A; }", 1 },
        { "internal sealed record ⟦R⟧ (int A) { public int M() => A; }", 1 },
        { "⟦internal sealed record R(int A) { public int M() => A; }⟧", 11 },
        // A member with a body.
        { "⟦public int M() { return 1; }⟧", 9 },
        { "⟦public int M() => 1;⟧", 7 },
        // Properties that are logic.
        { "⟦public int A { get { return 1; } }⟧", 10 },
        { "⟦public int A { get => 1; }⟧", 8 },
        { "⟦public int A { get; set; } = Make();⟧", 13 },
        // Table rows that are logic (S-3a).
        { "IReadOnlyList<RuleInfo> _t =\n    ⟦[\n        " + Row + ",\n        new RuleInfo(Id: Make(\"X\"), Title: \"t\", FullDescription: null, HelpUri: null, Why: \"w\", Do: \"d\", Not: \"n\"),\n    ]⟧;", 69 },
        { "object _t = ⟦[new T(nameof(X))]⟧;", 10 },
        { "object _t = ⟦[nameof(X)]⟧;", 6 },
        { "object _t = ⟦[typeof(X)]⟧;", 6 },
        { "object _t = ⟦[new T(typeof(X))]⟧;", 10 },
        { "object _t = ⟦[..other, new T(\"a\")]⟧;", 10 },
        { "object _t = ⟦[Make(), new T(\"a\")]⟧;", 11 },
        { "object _t = ⟦[() => 1]⟧;", 6 },
        { "object _t = ⟦[true ? 1 : 2]⟧;", 7 },
        { "object _t = x ⟦with { A = 1 }⟧;", 6 },
        { "object _t = new T() ⟦{ Name = Make() }⟧;", 7 },
        { "object _t = new D() ⟦{ [Make(), \"b\"] = new T() }⟧;", 14 },
        { "object _t = new D() ⟦{ [\"a\"] = Make() }⟧;", 9 },
        { "Dictionary<string, RuleInfo> _t = new Dictionary<string, RuleInfo>(StringComparer.Ordinal)\n    ⟦{\n        [\"A\"] = " + Row + ",\n        [\"B\"] = Build(),\n    }⟧;", 46 },
        // #1102 narrowing controls: a switch arm with more than one call, or a lambda, a condition, a `when` clause; a const mixed with statements; a field that is not const or not data.
        { "string _t = x switch { ⟦\"quota\" => Commands.Quota(Parse(args[1..])),⟧ _ => Fail() };", 16 },
        { "string _t = x switch { ⟦\"quota\" when Ok() => Commands.Quota(args[1..]),⟧ _ => Fail() };", 17 },
        { "string _t = x switch { ⟦\"quota\" => Make().Quota(args[1..]),⟧ _ => Fail() };", 15 },
        { "string _t = x switch { ⟦\"quota\" => Commands.Quota(a => a),⟧ _ => Fail() };", 11 },
        { "string _t = x switch { ⟦\"quota\" => ok ? A() : B(),⟧ _ => Fail() };", 12 },
        { "⟦private const string A = \"a\";\n    public int M() { return 1; }⟧", 9 },
        { "⟦private static readonly string A = \"a\";⟧", 5 },
        { "⟦private const string A = Make();⟧", 7 },
        // A mixed span: table rows followed by a method body.
        { "object _t = ⟦[new T(\"a\")];\n    int M()\n    {\n        return 1;\n    }⟧", 10 },
        // The same table with a logic row and trivia in the span.
        { "object _t = ⟦[\n        // first\n        new T(\"a\"),\n\n        /* two */ new T(Make()), // end\n    ]⟧;", 16 },
    };

    // R7 (#373, R-040a): the modifiers of a member declaration, alone or after the member's attribute lists. The first case is the
    // consumer's shape: jscpd's span runs from `[Theory]` to the end of the method's `public`.
    public static TheoryData<string> CoveredModifierCases { get; } =
    [
        "⟦[Theory]\n    [InlineData(\"arch\", 0)]\n    [InlineData(\"arch\", 1)]\n    [InlineData(\"test\", 0)]\n    [InlineData(\"test\", 1)]\n    [InlineData(\"test\", 2)]\n    [InlineData(\"mutate\", 0)]\n    [InlineData(\"mutate\", 2)]\n    [InlineData(\"mutate\", 143)]\n    public⟧ async Task Given_x_Async(string tool, int toolExit) { await Task.Yield(); }",
        "⟦[Theory]\n    [InlineData(\"a\", 0)]\n    public async⟧ Task M() { await Task.Yield(); }",
        "⟦[Fact]\n    public static⟧ void M() { Run(); }",
        "⟦[Fact]\n    // a comment between\n    protected internal virtual⟧ void M() { Run(); }",
        "⟦public⟧ void M() { Run(); }",
        "⟦public override⟧ string ToString() => Make();",
        // Every kind of member declaration: constructor, field, property, event, indexer, operator, conversion operator, type, delegate.
        "⟦[Obsolete]\n    public⟧ Host() { Run(); }",
        "⟦[NonSerialized]\n    private static readonly⟧ object F = Make();",
        "⟦public virtual⟧ int A => Make();",
        "⟦public static⟧ event EventHandler E;",
        "⟦public⟧ int this[int i] => Make(i);",
        "⟦public static⟧ Host operator +(Host a, Host b) => Make(a, b);",
        "⟦public static⟧ implicit operator int(Host h) => Make(h);",
        "⟦[Obsolete]\n    internal sealed⟧ class Inner { int M() => Make(); }",
        "⟦internal⟧ sealed record R(int A) { public int M() => A; }",
        "⟦public⟧ delegate int D(int x);",
        // The tail of a member the other rules cover, then the next member's attribute and modifiers.
        "⟦public int A { get; set; }\n\n    [Obsolete]\n    public⟧ int M() => Make();",
    ];

    // R7 covers the modifier tokens only: never the member's return type, name, parameters or body, and never a modifier that
    // does not belong to a member declaration (local function, lambda, local declaration, accessor, argument, parameter).
    public static TheoryData<string, int> NotCoveredModifierCases { get; } = new()
    {
        // The consumer's shape, one token further: the return type.
        { "⟦public static readonly int⟧ F = 1;", 1 },
        { "⟦public int⟧ A => Make();", 1 },
        { "⟦public Host⟧() { Run(); }", 1 },
        { "⟦public void M() { Run(); }⟧", 10 },
        { "⟦[Fact]\n    public void M()\n    {\n        Run();\n    }⟧", 10 },
        { "public void M() { Run(); ⟦}\n\n    public⟧ void N() { Run(); }", 1 },
        { "⟦public static implicit⟧ operator int(Host h) => Make(h);", 1 },
        // Modifiers that are not a member's.
        { "void M()\n    {\n        ⟦static⟧ int Local() => 1;\n        _ = Local();\n    }", 1 },
        { "void M()\n    {\n        ⟦async⟧ Task Local() => await Task.Yield();\n    }", 1 },
        { "object _t = ⟦static⟧ () => 1;", 1 },
        { "Func<Task> _t = ⟦async⟧ () => await Task.Yield();", 1 },
        { "void M()\n    {\n        ⟦const⟧ int X = 1;\n    }", 1 },
        { "public int A { get => 1; ⟦private⟧ set { Run(); } }", 1 },
        { "void M(ref int a)\n    {\n        M(⟦ref⟧ a);\n    }", 1 },
        { "void M(out int a)\n    {\n        M(⟦out⟧ a);\n    }", 1 },
    };

    // Whole-file cases: using directives and namespace headers sit outside a class body, so the marked text is the file.
    public static TheoryData<string> CoveredFileCases { get; } =
    [
        "⟦using System;\nusing System.Text;\nusing System.Linq;⟧\n\nclass C { }",
        "⟦global using System;⟧\n\nclass C { }",
        "⟦using static System.Math;⟧\n\nclass C { }",
        "⟦using A = System.Text.StringBuilder;⟧\n\nclass C { }",
        "⟦global using A = System.Text;⟧\n\nclass C { }",
        "⟦using System;\nusing System.Text;\n\nnamespace App;⟧\n\nclass C { }",
        "using System;\n\n⟦namespace App.Inner\n{⟧\n    class C { }\n}",
        "namespace App\n{\n    ⟦using System;\n    using System.Text;⟧\n\n    class C { }\n}",
        "⟦namespace App;⟧\n\nclass C { }",
        "namespace A\n{\n    ⟦namespace B\n    {⟧\n        class C { }\n    }\n}",
    ];

    public static TheoryData<string, int> NotCoveredFileCases { get; } = new()
    {
        // A namespace member is not part of the header.
        { "namespace App;\n\n⟦class C { }⟧", 4 },
        { "⟦namespace App;\n\nclass C { }⟧", 4 },
        { "namespace App\n{\n    ⟦class C { }⟧\n}", 4 },
        { "⟦namespace App\n{\n    class C { }⟧\n}", 4 },
        // The closing brace of a block namespace is not part of the header.
        { "namespace App\n{\n    class C { }\n⟦}⟧", 1 },
        { "namespace A\n{\n    namespace B\n    {\n        class C { }\n    ⟦}⟧\n}", 1 },
        { "namespace App\n{\n    ⟦class C { }\n}⟧", 5 },
        // Usings plus code.
        { "⟦using System;\nclass C { }⟧", 4 },
        { "⟦using System;\nnamespace App;\nclass C { }⟧", 4 },
        { "⟦using System;\nint x = 1;⟧", 5 },
        { "namespace App\n{\n    ⟦using System;\n    class C { }⟧\n}", 4 },
    };

    private const string Prefix = "using System;\nclass Host\n{\n    ";

    private static string InHost(string marked) => Prefix + marked + "\n}\n";

    private static int LogicTokens(string marked) => LogicTokensInSource(InHost(marked));

    private static int LogicTokensInSource(string full)
    {
        (SyntaxTree tree, TextSpan span) = Parse(full);
        return DeclarationOnlySyntax.CountLogicTokens(tree, span, Token);
    }

    private static void AssertNoLogic(string marked) => AssertNoLogicInSource(InHost(marked));

    private static void AssertLogic(string marked) => AssertLogicInSource(InHost(marked));

    private static void AssertNoLogicInSource(string full)
    {
        int count = LogicTokensInSource(full);
        Assert.True(count is 0, string.Create(CultureInfo.InvariantCulture, $"{count} logic tokens in: {full}"));
    }

    private static void AssertLogicInSource(string full)
        => Assert.True(LogicTokensInSource(full) > 0, "no logic tokens in: " + full);

    private static bool HasDisabledCode(string marked)
    {
        (SyntaxTree tree, TextSpan span) = Parse(InHost(marked));
        return DeclarationOnlySyntax.HasDisabledCode(tree, span, Token);
    }

    private static (SyntaxTree Tree, TextSpan Span) Parse(string full)
    {
        int start = full.IndexOf(Open, StringComparison.Ordinal);
        full = full.Remove(start, 1);
        int end = full.IndexOf(Close, StringComparison.Ordinal);
        full = full.Remove(end, 1);
        return (CSharpSyntaxTree.ParseText(full, cancellationToken: Token), TextSpan.FromBounds(start, end));
    }

    [Theory]
    [MemberData(nameof(CoveredFileCases))]
    public void CountLogicTokens_IsZeroForUsingDirectivesAndNamespaceHeaders(string marked)
        => AssertNoLogicInSource(marked);

    [Fact]
    public void CountLogicTokens_CountsAUsingStatementAndAUsingDeclarationInsideAMethod()
    {
        AssertLogic("void M()\n    {\n        ⟦using (var s = new S()) { }⟧\n    }");
        AssertLogic("void M()\n    {\n        ⟦using var s = new S();⟧\n    }");
    }

    [Theory]
    [MemberData(nameof(NotCoveredFileCases))]
    public void CountLogicTokens_CountsNamespaceMembersTheClosingBraceAndUsingsMixedWithCode(string marked, int expected)
    {
        (SyntaxTree tree, TextSpan span) = Parse(marked);
        Assert.Equal(expected, DeclarationOnlySyntax.CountLogicTokens(tree, span, Token));
    }

    [Fact]
    public void CountLogicTokens_AMemberlessPositionalRecordIsZeroAsAWholeButAMemberedOneOnlyInItsParameterList()
    {
        AssertNoLogic("⟦internal sealed record R(int A);⟧");
        AssertLogic("⟦internal sealed record R(int A)⟧ { public int M() => A; }");
        AssertNoLogic("internal sealed record R⟦(int A)⟧ { public int M() => A; }");
    }

    [Theory]
    [MemberData(nameof(CoveredCases))]
    public void CountLogicTokens_IsZeroForDeclarationOnlySyntax(string marked)
        => AssertNoLogic(marked);

    [Fact]
    public void CountLogicTokens_AnAutoPropertyOfAPositionalRecordWithAMethodIsZeroAlone()
    {
        AssertNoLogic("internal sealed record R(int A)\n    {\n        ⟦public int B { get; init; }⟧\n        public int M() => A;\n    }");
        AssertLogic("internal sealed record R(int A)\n    {\n        public int B { get; init; }\n        ⟦public int M() => A;⟧\n    }");
    }

    // #1102 narrowing controls for R11: a call whose argument is not a name, a literal or a literal index, and a pattern that is not a constant or a discard, count as logic.
    [Theory]
    [InlineData("string _t = x switch { ⟦\"quota\" => Commands.Quota(a + b),⟧ _ => Fail() };")]
    [InlineData("string _t = x switch { ⟦\"quota\" => Commands.Quota(a ? b : c),⟧ _ => Fail() };")]
    [InlineData("string _t = x switch { ⟦\"quota\" => Commands.Quota(x + y),⟧ _ => Fail() };")]
    [InlineData("string _t = x switch { ⟦\"quota\" => Commands.Quota($\"{x}\"),⟧ _ => Fail() };")]
    [InlineData("string _t = x switch { ⟦\"quota\" => Commands.Quota((int)x),⟧ _ => Fail() };")]
    [InlineData("string _t = x switch { ⟦\"quota\" => Commands.Quota(new[] { p, q }),⟧ _ => Fail() };")]
    [InlineData("string _t = x switch { ⟦\"quota\" => Commands.Quota(from i in xs where i > 1 select i),⟧ _ => Fail() };")]
    [InlineData("string _t = x switch { ⟦\"quota\" => Commands.Quota(args[i + 1..]),⟧ _ => Fail() };")]
    [InlineData("string _t = x switch { ⟦\"quota\" => Commands.Quota(x.Length - 1),⟧ _ => Fail() };")]
    [InlineData("string _t = x switch { ⟦\"quota\" => Commands.Quota(!x),⟧ _ => Fail() };")]
    [InlineData("string _t = x switch { ⟦\"quota\" => Commands.Quota(x ?? y),⟧ _ => Fail() };")]
    [InlineData("string _t = x switch { ⟦{ Kind: Kind.A } => Foo(a),⟧ _ => Fail() };")]
    [InlineData("string _t = x switch { ⟦var (a, b) => Foo(a),⟧ _ => Fail() };")]
    public void CountLogicTokens_ASwitchArmWithALogicArgumentOrPatternIsLogic(string marked)
        => AssertLogic(marked);

    [Theory]
    [MemberData(nameof(NotCoveredCases))]
    [MemberData(nameof(NotCoveredModifierCases))]
    public void CountLogicTokens_CountsTheLogicOfAMemberAndOfModifiersThatAreNotAMembers(string marked, int expected)
        => Assert.Equal(expected, LogicTokens(marked));

    [Fact]
    public void CountLogicTokens_TriviaDoesNotChangeTheCount()
    {
        const string Plain = "object _t = ⟦[new T(\"a\"), new T(\"b\")]⟧;";
        const string Noisy = "object _t = ⟦[\n        // one\n\n        new T(\"a\"), /* two */\n\n\n        new T(\"b\") // three\n    ]⟧;";
        const string LogicPlain = "object _t = ⟦[new T(\"a\"), new T(Make())]⟧;";
        const string LogicNoisy = "object _t = ⟦[\n        // one\n\n        new T(\"a\"), /* two */\n\n\n        new T(Make()) // three\n    ]⟧;";

        Assert.Equal(0, LogicTokens(Plain));
        Assert.Equal(0, LogicTokens(Noisy));

        // The collection is logic as a whole: `[`, both rows with their commas and parentheses, and `]`.
        Assert.Equal(15, LogicTokens(LogicPlain));
        Assert.Equal(15, LogicTokens(LogicNoisy));
    }

    [Theory]
    [MemberData(nameof(CoveredModifierCases))]
    public void CountLogicTokens_IsZeroForTheModifiersOfAMemberDeclaration(string marked)
        => AssertNoLogic(marked);

    [Fact]
    public void CountLogicTokens_APureDeclarationSpanCountsZeroHoweverLong()
    {
        string rows = string.Concat(Enumerable.Range(1, 20).Select(static i => string.Create(CultureInfo.InvariantCulture, $"[InlineData(\"t{i}\", {i})]\n    ")));

        Assert.Equal(0, LogicTokens("⟦[Theory]\n    " + rows + "public⟧ void M(string a, int b) { Run(); }"));
        Assert.Equal(1, LogicTokens("⟦[Theory]\n    " + rows + "public void M(string a, int b) {⟧ Run(); }"));
    }

    // #710: the exact count on jscpd's span. Only tokens whose own span overlaps the marked span count; trivia never does.
    public static TheoryData<string, int> CountCases { get; } = new()
    {
        // `public` is a member modifier (R7); the rest of the member is logic.
        { "⟦public int M() { return 1; }⟧", 9 },
        { "⟦[Obsolete]\n    public int M() => 1;⟧", 7 },
        { "⟦[Fact]\n    public void M()\n    {\n        Run();\n    }⟧", 10 },
        // Declaration-only syntax next to logic adds nothing: the auto-property and the table count 0, the rest counts.
        { "⟦public int A { get; set; }\n\n    public int M() => A;⟧", 7 },
        { "object _t = ⟦[new T(\"a\")];\n    int M()\n    {\n        return 1;\n    }⟧", 10 },
        // Comments and blank lines inside the span add nothing.
        { "void M()\n    {\n        ⟦/* a */ Run(); // b\n\n        // c\n        Run();⟧\n    }", 8 },
        // A span that ends inside the next line's indentation does not count the next token.
        { "void M()\n    {\n        ⟦Run();\n    ⟧    Run();\n    }", 4 },
        // A span that starts right after a token does not count that token.
        { "void M()\n    {\n        Run();⟦\n        Run();⟧\n    }", 4 },
        // A token cut by the span's edge counts.
        { "void M()\n    {\n        Ru⟦n();⟧\n    }", 4 },
        // An empty span counts nothing.
        { "void M()\n    {\n        ⟦⟧Run();\n    }", 0 },
        // A RuleInfo-style row with a constant name argument is data (#910; it was logic as a whole in #710). An invocation makes the row logic, the collection's brackets included.
        { "IReadOnlyList<RuleInfo> _t =\n    ⟦[\n        new(Id: RuleId, Title: \"t\", FullDescription: null, HelpUri: null, Why: \"w\", Do: \"d\", Not: \"n\"),\n    ]⟧;", 0 },
        { "IReadOnlyList<RuleInfo> _t =\n    ⟦[\n        new(Id: Make(), Title: \"t\", FullDescription: null, HelpUri: null, Why: \"w\", Do: \"d\", Not: \"n\"),\n    ]⟧;", 35 },
    };

    [Theory]
    [MemberData(nameof(CountCases))]
    public void CountLogicTokens_CountsExactlyTheLogicTokensOfTheSpan(string marked, int expected)
        => Assert.Equal(expected, LogicTokens(marked));

    // #1334: a collection expression that opens with `with(<data arguments>)`, and a table whose rows are tuple literals of data, are R4 regions.
    public static TheoryData<string> CoveredWithAndTupleTableCases { get; } =
    [
        "static readonly HashSet<string> A = ⟦[with(StringComparer.Ordinal), \"a\", \"b\", \"c\"]⟧;",
        // The reference form IDE0028 rewrites into the one above: the region is the initializer.
        "static readonly HashSet<string> A = new(StringComparer.Ordinal) ⟦{ \"a\", \"b\", \"c\" }⟧;",
        "object _t = ⟦[with(capacity: 4), 'x', -1]⟧;",
        // Tuple-literal rows, in a collection expression and in an array initializer.
        "static readonly (string Id, string Rule)[] T = ⟦[(\"CA1515\", \"error\"), (\"CA1852\", \"warning\")]⟧;",
        "static readonly (string Id, string Rule)[] T = new[] ⟦{ (\"CA1515\", \"error\"), (\"CA1852\", \"warning\") }⟧;",
        // Named members and a PascalCase constant name.
        "object _t = ⟦[(Id: \"CA1515\", Rule: \"error\"), (\"x\", Version)]⟧;",
        // A nested tuple.
        "object _t = ⟦[((\"a\", 1), \"b\"), ((\"c\", -2), \"d\" + \"e\")]⟧;",
        // A `with` collection nested in a larger table: as an element, an object-creation argument, a tuple member and an initializer value.
        "object _t = ⟦[[with(StringComparer.Ordinal), \"a\"], [with(StringComparer.OrdinalIgnoreCase), \"b\"]]⟧;",
        "object _t = ⟦[new T(\"a\", [with(StringComparer.Ordinal), \"x\"]), new T(\"b\", null)]⟧;",
        "object _t = ⟦[(\"a\", [with(StringComparer.Ordinal), \"x\"])]⟧;",
        "Dictionary<string, HashSet<string>> _t = new(StringComparer.Ordinal)\n    ⟦{\n        [\"A\"] = [with(StringComparer.Ordinal), \"a\"],\n    }⟧;",
    ];

    // #1334 narrowing controls: a `with` whose argument is a read or a call, a `with` that is not the first element, a logic element after a `with`, a tuple
    // row with a call, a read or a lambda: the whole collection counts. A tuple literal outside a table is no region by itself.
    public static TheoryData<string, int> NotCoveredWithAndTupleTableCases { get; } = new()
    {
        { "object _t = ⟦[with(comparer), \"a\", \"b\", \"c\"]⟧;", 12 },
        { "object _t = ⟦[with(Make()), \"a\", \"b\", \"c\"]⟧;", 14 },
        { "object _t = ⟦[\"a\", with(StringComparer.Ordinal), \"b\"]⟧;", 12 },
        { "object _t = ⟦[with(StringComparer.Ordinal), \"a\", Make()]⟧;", 14 },
        { "object _t = ⟦[with(StringComparer.Ordinal), \"a\", $\"{x}\"]⟧;", 16 },
        { "object _t = ⟦[(\"CA1515\", Make()), (\"CA1852\", \"warning\")]⟧;", 15 },
        { "object _t = ⟦[(\"CA1515\", x), (\"CA1852\", \"warning\")]⟧;", 13 },
        { "object _t = ⟦[(\"a\", () => 1), (\"b\", \"c\")]⟧;", 16 },
        { "(string, string) M() { return ⟦(\"a\", \"b\")⟧; }", 5 },
        { "object _t = ⟦(\"a\", \"b\")⟧;", 5 },
    };

    [Theory]
    [MemberData(nameof(CoveredWithAndTupleTableCases))]
    public void CountLogicTokens_IsZeroForAWithCollectionAndATableOfTupleLiterals(string marked)
        => AssertNoLogic(marked);

    [Theory]
    [MemberData(nameof(NotCoveredWithAndTupleTableCases))]
    public void CountLogicTokens_CountsAWithCollectionOrATupleTableWithALogicMemberAsAWhole(string marked, int expected)
        => Assert.Equal(expected, LogicTokens(marked));

    public static TheoryData<string> DisabledCodeCases { get; } =
    [
        "void M()\n    {\n        ⟦Run();\n#if NEVER\n        Run(Make());\n#endif\n        Run();⟧\n    }",
        "void M()\n    {\n        ⟦Run();\n#if !NEVER\n        Run();\n#else\n        Make();\n#endif\n        Run();⟧\n    }",
        "⟦[Obsolete]\n#if NEVER\n    [Serializable]\n#endif\n    public⟧ int M() => 1;",
    ];

    public static TheoryData<string> NoDisabledCodeCases { get; } =
    [
        "void M()\n    {\n        ⟦Run();\n        Run();⟧\n    }",
        // An active `#if` region is code, not disabled text.
        "void M()\n    {\n        ⟦Run();\n#if !NEVER\n        Run();\n#endif\n        Run();⟧\n    }",
        // An inactive region outside the span.
        "void M()\n    {\n        ⟦Run();⟧\n        Run();\n#if NEVER\n        Make();\n#endif\n        Run();\n    }",
        // An inactive region that ends right before the span.
        "void M()\n    {\n#if NEVER\n        Make();\n#endif\n        ⟦Run();⟧\n    }",
        "⟦// #if NEVER in a comment\n    [Obsolete]⟧ public int F;",
    ];

    [Theory]
    [MemberData(nameof(DisabledCodeCases))]
    public void HasDisabledCode_IsTrueForAnInactiveRegionInsideTheSpan(string marked)
        => Assert.True(HasDisabledCode(marked), marked);

    [Theory]
    [MemberData(nameof(NoDisabledCodeCases))]
    public void HasDisabledCode_IsFalseWithoutAnInactiveRegionInTheSpan(string marked)
        => Assert.False(HasDisabledCode(marked), marked);

    [Fact]
    public void HasDisabledCode_TheDisabledTextIsNotCountedAsLogic()
    {
        // The parser keeps the inactive line as trivia, so the count alone would miss it; this is why the gate fails closed on it.
        Assert.Equal(8, LogicTokens("void M()\n    {\n        ⟦Run();\n#if NEVER\n        Run(Make(), Make(), Make());\n#endif\n        Run();⟧\n    }"));
    }

    // #910, constant names: a bare identifier or a dotted chain of identifiers is data, wherever a data expression is read.
    public static TheoryData<string> CoveredConstantNameCases { get; } =
    [
        "⟦public Info A { get; } = new(Id: RuleId);⟧",
        "⟦public Info A { get; } = new(Id: RuleId, Input: RuleInputs.Diff, Deep: A.B.C);⟧",
        "⟦public RuleInputs A { get; } = RuleInputs.Diff;⟧",
        "⟦public int A { get; } = RuleId;⟧",
        "⟦public int A { get; } = A.B.C;⟧",
        "⟦public int A { get; } = A.b;⟧",
        "object _t = ⟦[A.b, Texts.a]⟧;",
        "object _t = ⟦[RuleId, RuleInputs.Diff, A.B.C]⟧;",
        "object _t = ⟦[new T(RuleId, RuleInputs.Diff)]⟧;",
        "object _t = new T() ⟦{ Name = RuleInputs.Diff }⟧;",
        "object _t = new D() ⟦{ [RuleId] = new T(A.B.C) }⟧;",
        // The two forms a name takes in the old table rows.
        "IReadOnlyList<RuleInfo> _t =\n    ⟦[\n        new RuleInfo(Id: RuleId, Title: \"t\", FullDescription: null, HelpUri: null, Why: \"w\", Do: \"d\", Not: \"n\"),\n    ]⟧;",
    ];

    // #910: what is not a constant name stays logic. The count is the tokens of the whole auto-property less its modifier: `int A { get ; } = ` and `;` are 8, the initializer adds the rest.
    public static TheoryData<string, int> NotCoveredConstantNameCases { get; } = new()
    {
        { "⟦public int A { get; } = Make();⟧", 11 },
        { "⟦public int A { get; } = A.B();⟧", 13 },
        { "⟦public int A { get; } = A[0];⟧", 12 },
        { "⟦public int A { get; } = A?.B;⟧", 12 },
        { "⟦public int A { get; } = this.A;⟧", 11 },
        { "⟦public int A { get; } = base.A;⟧", 11 },
        { "⟦public int A { get; } = A<int>.B;⟧", 14 },
        { "⟦public int A { get; } = A.B().C;⟧", 15 },
        { "object _t = ⟦[A.B()]⟧;", 7 },
        { "object _t = ⟦[new T(Make())]⟧;", 9 },
        // #910: a name is data only when its root identifier is upper-case: a local, a parameter or a field is a read, not a constant.
        { "object _t = ⟦[x]⟧;", 3 },
        { "object _t = ⟦[_f]⟧;", 3 },
        { "object _t = ⟦[src.Id]⟧;", 5 },
        { "object _t = new T() ⟦{ A = s.A }⟧;", 7 },
        { "object _t = new T() ⟦{ A = x }⟧;", 5 },
        { "object _t = ⟦new T(src.Id)⟧;", 7 },
        { "⟦public int A { get; } = src.Id;⟧", 11 },
        { "⟦public int A { get; } = _f;⟧", 9 },
        { "⟦public int A { get; } = a.B.C;⟧", 13 },
    };

    // #910 R8: an expression-bodied property with a data body is declaration-only as a whole.
    public static TheoryData<string> CoveredExpressionBodiedPropertyCases { get; } =
    [
        "⟦public RuleInputs Needs => RuleInputs.Diff;⟧",
        "⟦public RuleInputs Needs => Diff;⟧",
        "⟦public string Id => \"X\";⟧",
        "⟦public int Id => 1;⟧",
        "⟦public string? Id => null;⟧",
        "⟦public string Id => \"a\" + \"b\";⟧",
        "⟦public int Id => A.B + C;⟧",
        "⟦public int Id => A.b;⟧",
        "⟦public IReadOnlyList<string> Ids => [\"a\", \"b\"];⟧",
        "⟦public Info Info => new(Id: RuleId);⟧",
        "⟦[Obsolete]\n    public RuleInputs Needs => RuleInputs.Diff;⟧",
        // Trivia in the member does not matter.
        "⟦public RuleInputs Needs // the inputs\n        => RuleInputs.Diff; // done⟧",
    ];

    // #910 R8: a body that is not data keeps every token but the modifier.
    public static TheoryData<string, int> NotCoveredExpressionBodiedPropertyCases { get; } = new()
    {
        { "⟦public RuleInputs Needs => Make();⟧", 7 },
        { "⟦public RuleInputs Needs => A.B();⟧", 9 },
        { "⟦public int Needs => a ? b : c;⟧", 9 },
        { "⟦public int Needs => this.A;⟧", 7 },
        { "⟦public int Needs => _items.Count;⟧", 7 },
        { "⟦public int Needs => src.Id;⟧", 7 },
        { "⟦public int Needs => x;⟧", 5 },
        { "⟦public int Needs => _f;⟧", 5 },
        { "⟦public int Needs => A[0];⟧", 8 },
        { "⟦public int Needs => (int)A;⟧", 8 },
        { "⟦public int Needs => A is B;⟧", 7 },
        // An accessor list is R3, not R8: a getter with an expression body is logic.
        { "⟦public int Needs { get => RuleInputs.Diff; }⟧", 10 },
        { "⟦public int Needs { get { return RuleId; } }⟧", 10 },
        // The data property next to a logic one: only the first is covered.
        { "⟦public RuleInputs Needs => RuleInputs.Diff;\n    public int N => Make();⟧", 7 },
    };

    // #910 R9: every token of a method header is declaration-only, and nothing of its body.
    public static TheoryData<string> CoveredMethodHeaderCases { get; } =
    [
        "⟦int M()⟧ { return 1; }",
        "⟦public int M(int a, string b)⟧ { return 1; }",
        "⟦public static async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)⟧ { await Task.Yield(); }",
        "⟦public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)⟧\n    {\n        return null;\n    }",
        "⟦void M<T>(T a)⟧ { Run(); }",
        "⟦void M<T, U>(T a, U b) where T : class where U : struct, IDisposable⟧ { Run(); }",
        "⟦void M<T>(T a)\n        where T : class, new()⟧\n    {\n        Run();\n    }",
        "⟦Task IFoo.Bar<T>(T t) where T : class⟧ { return Task.CompletedTask; }",
        "⟦Task<int> IFoo<int>.Bar(int t)⟧ { return null; }",
        "⟦void M(int a = 0, string? b = null, params int[] rest)⟧ { Run(); }",
        "⟦void M(ref int a, out int b, in int c)⟧ { b = 0; }",
        "⟦int M(int a)⟧ => a;",
        "⟦Dictionary<string, List<int>> M(Func<int, string> f)⟧ => null;",
        "⟦void M()⟧;",
        // The return type, the name and the parameter modifiers are header: the modifiers of the member are R7, the rest R9.
        "⟦[Theory]\n    [InlineData(\"arch\", 0)]\n    [InlineData(\"arch\", 1)]\n    public async Task⟧ Given_x_Async(string tool, int toolExit) { await Task.Yield(); }",
        "⟦[Fact]\n    public void⟧ M() { Run(); }",
        "⟦public void M⟧() { Run(); }",
        "⟦public static int M(int a)⟧ => a;",
        "void M(⟦ref⟧ int a) { Run(); }",
        "void M(⟦params⟧ int[] a) { Run(); }",
        // The attribute list is R2 and the modifiers R7; the header follows.
        "⟦[Fact]\n    public async Task Given_x_Async(string tool)⟧ { await Task.Yield(); }",
        // A whole method header across the members next to it: the property and the header, then the body starts.
        "⟦public RuleInfo Info { get; } = new(Id: RuleId, Title: \"t\");\n\n    public RuleInputs Needs => RuleInputs.Diff;\n\n    public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)⟧\n    {\n        return null;\n    }",
    ];

    // #910 R9: the body, the expression body, the `;` of an abstract method and what sits inside the body are logic, header or not.
    public static TheoryData<string, int> NotCoveredMethodBodyCases { get; } = new()
    {
        // A block body: `{ return 1 ; }`.
        { "int M() ⟦{ return 1; }⟧", 5 },
        { "int M() ⟦{⟧ return 1; }", 1 },
        { "int M() { return 1; ⟦}⟧", 1 },
        // An expression body: `=> a ;`. The `;` of a bodiless method is not part of the header either.
        { "int M(int a) ⟦=> a;⟧", 3 },
        { "void M(int a)⟦;⟧", 1 },
        // The whole method (#910): the clone covers the header and the whole body, so the header counts; `public` stays free (R7).
        { "⟦public int M(int a) { return a; }⟧", 11 },
        { "⟦public int M(int a) => a;⟧", 9 },
        // A lambda in the body keeps its own parameter list: it is not the method's.
        { "void M() { Run(⟦(x, y) => x⟧); }", 7 },
        { "void M() { Run(⟦x => x⟧); }", 3 },
        { "void M() { Func<int, int> f = ⟦(int x) => x⟧; }", 6 },
        { "void M() { Run(⟦static (int x, int y) => x + y⟧); }", 12 },
        { "void M() { Run(⟦delegate (int x) { return x; }⟧); }", 10 },
        // A local function is a statement: its header is logic.
        { "void M()\n    {\n        ⟦int Local(int a) => a;⟧\n    }", 9 },
        { "void M()\n    {\n        ⟦static Task<T> Local<T>(T a) where T : class { return null; }⟧\n    }", 22 },
        { "void M()\n    {\n        ⟦int Local(int a)⟧ => a;\n    }", 6 },
        // The outer header stays free next to a local function.
        { "⟦void M()⟧\n    {\n        int Local(int a) => a;\n    }", 0 },
        // The tokens of the next member are not the header of this one.
        { "void M() { Run(); ⟦}\n\n    void N()⟧ { Run(); }", 1 },
        // A constructor and a property accessor are not methods.
        { "⟦C(int a)⟧ { Run(); }", 5 },
        { "⟦public int A { get { return 1; } }⟧", 10 },
        // A conversion operator and an operator are not methods either.
        { "⟦static C operator +(C a, C b)⟧ { return a; }", 10 },
    };

    [Theory]
    [MemberData(nameof(CoveredConstantNameCases))]
    public void CountLogicTokens_IsZeroForConstantNamesInADeclaration(string marked)
        => AssertNoLogic(marked);

    [Theory]
    [MemberData(nameof(NotCoveredConstantNameCases))]
    public void CountLogicTokens_CountsInvocationsIndexingConditionalAccessAndGenericNamesAsLogic(string marked, int expected)
        => Assert.Equal(expected, LogicTokens(marked));

    [Theory]
    [MemberData(nameof(CoveredExpressionBodiedPropertyCases))]
    public void CountLogicTokens_IsZeroForAnExpressionBodiedPropertyWithADataBody(string marked)
        => AssertNoLogic(marked);

    [Theory]
    [MemberData(nameof(NotCoveredExpressionBodiedPropertyCases))]
    public void CountLogicTokens_CountsAnExpressionBodiedPropertyWhoseBodyIsNotData(string marked, int expected)
        => Assert.Equal(expected, LogicTokens(marked));

    [Theory]
    [MemberData(nameof(CoveredMethodHeaderCases))]
    public void CountLogicTokens_IsZeroForTheHeaderOfAMethod(string marked)
        => AssertNoLogic(marked);

    [Theory]
    [MemberData(nameof(NotCoveredMethodBodyCases))]
    public void CountLogicTokens_CountsTheBodyOfAMethodAndWhatIsNotItsHeader(string marked, int expected)
        => Assert.Equal(expected, LogicTokens(marked));

    [Fact]
    public void CountLogicTokens_AMethodHeaderIsFreeButItsBodyKeepsEveryToken()
    {
        string statements = string.Concat(Enumerable.Repeat("Run(); ", 12));

        // Twelve `Run();` are 48 tokens, and the braces two more; the header adds nothing until the span covers the whole method (#910), then its 12 tokens count.
        Assert.Equal(0, LogicTokens("⟦public async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)⟧ { " + statements + "}"));
        Assert.Equal(49, LogicTokens("⟦public async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct) { " + statements + "⟧}"));
        Assert.Equal(62, LogicTokens("⟦public async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct) { " + statements + "}⟧"));
    }

    private const string CheckHeader = "public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)";

    private static string TenRuns { get; } = string.Concat(Enumerable.Repeat("Run(); ", 10));

    // #910: a span that holds the method from the return type to its end copies it whole, so the 12 tokens of `Task<RuleOutcome> CheckAsync(...)` count; the 42 of the body and its braces are 54.
    [Fact]
    public void CountLogicTokens_AWholeMethodCountsItsHeaderAndTheBodyAloneStaysUnderTheMinimum()
    {
        Assert.Equal(54, LogicTokens("⟦" + CheckHeader + " { " + TenRuns + "}⟧"));
        Assert.Equal(42, LogicTokens(CheckHeader + " ⟦{ " + TenRuns + "}⟧"));
        Assert.Equal(0, LogicTokens("⟦" + CheckHeader + "⟧ { " + TenRuns + "}"));
    }

    [Theory]
    [InlineData("⟦public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct) { Run(); }⟧", 18)]
    [InlineData("public ⟦Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct) { Run(); }⟧", 18)]
    [InlineData("⟦[Fact]\n    [Trait(\"a\", \"b\")]\n    public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct) { Run(); }⟧", 18)]
    [InlineData("⟦public static async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct) { Run(); }⟧", 18)]
    [InlineData("⟦void M<T>(T a) where T : class { Run(); }⟧", 19)]
    [InlineData("⟦Task IFoo.Bar<T>(T t) where T : class { Run(); }⟧", 21)]
    [InlineData("⟦public int M(int a) => a;⟧", 9)]
    [InlineData("⟦[Obsolete]\n    public int M(int a) => a;⟧", 9)]
    public void CountLogicTokens_AWholeMethodFromItsModifiersOrAttributesCountsItsHeader(string marked, int expected)
        => Assert.Equal(expected, LogicTokens(marked));

    // The header stays free while the span stops short of the end of the method: before the closing brace, before the `;` of an expression body, or inside the body.
    [Theory]
    [InlineData("⟦public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct) { Run(); ⟧}", 5)]
    [InlineData("⟦public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct) { Run();⟧ }", 5)]
    [InlineData("⟦public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct) {⟧ Run(); }", 1)]
    [InlineData("⟦public int M(int a) => a⟧;", 2)]
    [InlineData("⟦public int M(int a) =>⟧ a;", 1)]
    [InlineData("⟦public int M(int a)⟧ => a;", 0)]
    [InlineData("⟦void M<T>(T a) where T : class { Run(); ⟧}", 5)]
    public void CountLogicTokens_AMethodWhoseEndIsNotInTheSpanKeepsItsHeaderFree(string marked, int expected)
        => Assert.Equal(expected, LogicTokens(marked));

    // Each header token is judged on its own: it counts when the span runs from that token through the end of the method. A span that starts at the name counts the name and the parameters, but not the return type, which lies before it.
    [Theory]
    [InlineData("public Task<RuleOutcome> ⟦CheckAsync(RunContext context, CancellationToken ct) { Run(); }⟧", 14)]
    [InlineData("public Task<RuleOutcome> CheckAsync(⟦RunContext context, CancellationToken ct) { Run(); }⟧", 12)]
    [InlineData("public Task<⟦RuleOutcome> CheckAsync(RunContext context, CancellationToken ct) { Run(); }⟧", 16)]
    [InlineData("public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct⟦) { Run(); }⟧", 7)]
    [InlineData("public int ⟦M(int a) { return a; }⟧", 10)]
    [InlineData("public int M(int a) ⟦{ return a; }⟧", 5)]
    [InlineData("public int ⟦M(int a) => a;⟧", 8)]
    public void CountLogicTokens_ASpanThatStartsInsideTheHeaderCountsTheHeaderTokensFromItsStart(string marked, int expected)
        => Assert.Equal(expected, LogicTokens(marked));

    // #896: the property, the `RuleInfo` initializer and the header are free, whether the span stops at the header or inside the body.
    [Theory]
    [InlineData("⟦public RuleInfo Info { get; } = new(Id: RuleId, Title: \"t\", FullDescription: null, HelpUri: null, Why: \"w\", Do: \"d\", Not: \"n\");\n\n    public RuleInputs Needs => RuleInputs.Diff;\n\n    public async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)⟧\n    {\n        Run();\n    }", 0)]
    [InlineData("⟦public RuleInfo Info { get; } = new(Id: RuleId, Title: \"t\", FullDescription: null, HelpUri: null, Why: \"w\", Do: \"d\", Not: \"n\");\n\n    public RuleInputs Needs => RuleInputs.Diff;\n\n    public async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)\n    {⟧\n        Run();\n    }", 1)]
    [InlineData("⟦public RuleInfo Info { get; } = new(Id: RuleId, Title: \"t\", FullDescription: null, HelpUri: null, Why: \"w\", Do: \"d\", Not: \"n\");\n\n    public RuleInputs Needs => RuleInputs.Diff;\n\n    public async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)\n    {\n        Run();⟧\n    }", 5)]
    public void CountLogicTokens_TheRuleInfoNeedsAndCheckHeaderShapeStaysUnderTheMinimum(string marked, int expected)
    {
        int count = LogicTokens(marked);
        Assert.Equal(expected, count);
        Assert.True(count < 50);
    }

    // A method without a body has nothing to copy: R9 keeps its header free however the span is cut.
    [Theory]
    [InlineData("⟦public abstract int M(int a);⟧", 1)]
    [InlineData("⟦protected abstract Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct);⟧", 1)]
    [InlineData("interface I { ⟦Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct);⟧ }", 1)]
    [InlineData("interface I { ⟦void M<T>(T a) where T : class;⟧ }", 1)]
    [InlineData("⟦partial void M(int a);⟧", 1)]
    [InlineData("⟦static extern int M(int a);⟧", 1)]
    public void CountLogicTokens_AMethodWithoutABodyNeverCountsItsHeader(string marked, int expected)
        => Assert.Equal(expected, LogicTokens(marked));

    // The lambda and the local function in a method that is copied whole are counted once, as logic, next to the header: nothing is exempted or counted twice.
    [Theory]
    [InlineData("⟦public void M() { Run((x, y) => x); }⟧", 17)]
    [InlineData("⟦public void M() { Run(x => x); }⟧", 13)]
    [InlineData("⟦public void M() { int Local(int a) => a; }⟧", 15)]
    [InlineData("⟦public void M() { static T Local<T>(T a) where T : class { return a; } }⟧", 25)]
    [InlineData("⟦public void M() { Run(delegate (int x) { return x; }); }⟧", 20)]
    public void CountLogicTokens_ALambdaOrLocalFunctionInAWholeMethodKeepsItsOwnParametersAsLogic(string marked, int expected)
        => Assert.Equal(expected, LogicTokens(marked));

    [Fact]
    public void CountLogicTokens_AWholeMethodIsTheHeaderPlusWhatTheSameSpanWithoutTheClosingBraceCounts()
    {
        const string Method = "public void M(int a) { Run((x, y) => x + a); ";

        int cut = LogicTokens("⟦" + Method + "⟧}");
        int whole = LogicTokens("⟦" + Method + "}⟧");

        // `void M ( int a )` is 6 tokens and the closing brace is one more.
        Assert.Equal(cut + 7, whole);
    }
}
