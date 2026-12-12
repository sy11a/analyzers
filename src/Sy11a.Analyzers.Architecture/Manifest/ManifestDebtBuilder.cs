using System.Collections.Generic;

namespace Sy11a.Analyzers.Architecture.Manifest;

// The accumulating side of `ManifestDebt` (case 0005 step 4 D1).
// The reader grows one of each internal list as it walks
// `metric_debt` and `shape_debt`, then hands the result to
// `ArchitectureManifest` as the single `ManifestDebt` value the
// constructor takes.
internal sealed class ManifestDebtBuilder
{
    private readonly List<MetricDebtEntry> _metric = [];

    private readonly List<ShapeDebtEntry> _shape = [];

    public void Add(MetricDebtEntry entry) => _metric.Add(entry);

    public void Add(ShapeDebtEntry entry) => _shape.Add(entry);

    public ManifestDebt ToManifestDebt() => new([.. _metric], [.. _shape]);
}
