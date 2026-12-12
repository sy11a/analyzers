using System.Collections.Immutable;

namespace Sy11a.Analyzers.Architecture.Manifest;

public sealed class ArchitectureManifest
{
    public ArchitectureManifest(
        string path,
        int version,
        string? style,
        ImmutableArray<ManifestModule> modules,
        ImmutableArray<ManifestLayer> layers,
        ImmutableArray<ManifestSet> sets,
        ImmutableArray<ManifestRule> rules,
        ManifestDebt debt)
    {
        Path = path;
        Version = version;
        Style = style;
        Modules = Coalesce(modules);
        Layers = Coalesce(layers);
        Sets = Coalesce(sets);
        Rules = Coalesce(rules);
        MetricDebt = debt.Metric;
        ShapeDebt = debt.Shape;
    }

    public string Path { get; }

    public int Version { get; }

    public string? Style { get; }

    public ImmutableArray<ManifestModule> Modules { get; }

    public ImmutableArray<ManifestLayer> Layers { get; }

    public ImmutableArray<ManifestSet> Sets { get; }

    public ImmutableArray<ManifestRule> Rules { get; }

    public ImmutableArray<MetricDebtEntry> MetricDebt { get; }

    public ImmutableArray<ShapeDebtEntry> ShapeDebt { get; }

    // A `default` `ImmutableArray<T>` is indistinguishable from an
    // empty one for callers, so each constructor parameter is
    // collapsed to `[]` here. `ManifestDebt` shares the helper.
    internal static ImmutableArray<T> Coalesce<T>(ImmutableArray<T> value) => value.IsDefault ? [] : value;
}