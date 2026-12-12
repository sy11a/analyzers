using System;
using System.Collections.Immutable;

namespace Sy11a.Analyzers.Architecture.Manifest;

// The two debt lists the manifest collects (case 0005 step 4 D1):
// metric_debt (SYA0101..SYA0106) and shape_debt (SYA0201..SYA0204).
// They travel together on the `ArchitectureManifest` constructor —
// each analyzer filters one of the two lists — so they are grouped
// here once. The public `MetricDebt` and `ShapeDebt` properties on
// the manifest keep the existing callers readable
// (`manifest.MetricDebt.Where(...)`).
public readonly struct ManifestDebt : IEquatable<ManifestDebt>
{
    public ManifestDebt(ImmutableArray<MetricDebtEntry> metricDebt, ImmutableArray<ShapeDebtEntry> shapeDebt)
    {
        Metric = ArchitectureManifest.Coalesce(metricDebt);
        Shape = ArchitectureManifest.Coalesce(shapeDebt);
    }

    public ImmutableArray<MetricDebtEntry> Metric { get; }

    public ImmutableArray<ShapeDebtEntry> Shape { get; }

    public static bool operator ==(ManifestDebt left, ManifestDebt right) => left.Equals(right);

    public static bool operator !=(ManifestDebt left, ManifestDebt right) => !left.Equals(right);

    public bool Equals(ManifestDebt other) => Metric.Equals(other.Metric) && Shape.Equals(other.Shape);

    public override bool Equals(object? obj) => obj is ManifestDebt other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            return (Metric.GetHashCode() * 397) ^ Shape.GetHashCode();
        }
    }
}