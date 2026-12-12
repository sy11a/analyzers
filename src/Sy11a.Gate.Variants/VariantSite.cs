using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Gate.Variants;

/// <summary>
/// One site of a variant family: which variant of the family the syntax at
/// <see cref="VariantSite.Span"/> is, and where in the source tree it sits.
/// </summary>
public readonly record struct VariantSite(string Variant, TextSpan Span);
