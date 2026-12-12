namespace Sy11a.Gate.Variants;

/// <summary>
/// The registry of variant counters. Counters are added sorted by <see cref="VariantCounter.Family"/>
/// (ordinal).
/// </summary>
public static class VariantCounters
{
    public static IReadOnlyList<VariantCounter> All { get; } =
    [
        new AccessibilityModifiersCounter(),
        new BracesCounter(),
        new ExpressionBodiesCounter(),
        new FieldPrefixCounter(),
        new NamespaceStyleCounter(),
        new PredefinedTypesCounter(),
        new ThisQualificationCounter(),
        new UsingPlacementCounter(),
        new VarVsExplicitCounter(),
    ];
}
