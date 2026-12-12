using Microsoft.CodeAnalysis;
using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Analyzers.Architecture;

public sealed class MetricFinding
{
    public MetricFinding(
        MetricFindingKind kind,
        string key,
        ISymbol? symbol,
        MetricDebtEntry? entry,
        int value,
        int threshold,
        int? debt)
    {
        Kind = kind;
        Key = key;
        Symbol = symbol;
        Entry = entry;
        Value = value;
        Threshold = threshold;
        Debt = debt;
    }

    public MetricFindingKind Kind { get; }

    public string Key { get; }

    public ISymbol? Symbol { get; }

    public MetricDebtEntry? Entry { get; }

    public int Value { get; }

    public int Threshold { get; }

    public int? Debt { get; }
}
