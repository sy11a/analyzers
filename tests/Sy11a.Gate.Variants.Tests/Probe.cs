using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Sy11a.Gate.Variants.Tests;

internal static class Probe
{
    public const string MixedSource =
        "using System; namespace N { class C { int _f; int P { get { return _f; } } void M() { var x = 1; if (x > 0) { _f = this._f; } } } }";

    public static SyntaxTree Parse(string source, LanguageVersion? languageVersion = null)
    {
        CSharpParseOptions options = languageVersion is { } version
            ? CSharpParseOptions.Default.WithLanguageVersion(version)
            : CSharpParseOptions.Default;
        return CSharpSyntaxTree.ParseText(source, options, cancellationToken: TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Returns the sites of <paramref name="counter"/> in <paramref name="source"/> as
    /// <c>variant|spanned-text</c> entries, in the order the counter returns them.
    /// </summary>
    public static string[] Sites(VariantCounter counter, string source, LanguageVersion? languageVersion = null)
    {
        SyntaxTree tree = Parse(source, languageVersion);
        string text = tree.GetText(TestContext.Current.CancellationToken).ToString();
        return [.. counter.Sites(tree, TestContext.Current.CancellationToken)
            .Select(site => $"{site.Variant}|{text.Substring(site.Span.Start, site.Span.Length)}"),];
    }

    public static string Joined(VariantCounter counter, string source, LanguageVersion? languageVersion = null)
        => string.Join(' ', Sites(counter, source, languageVersion));

    public static string InMethod(string body)
        => $"class C {{ void M() {{ {body} }} }}";

    public static string InClass(string members)
        => $"class C {{ {members} }}";
}
