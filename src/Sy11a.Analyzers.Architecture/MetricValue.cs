using System;

namespace Sy11a.Analyzers.Architecture;

// One rule's value (with its threshold and direction) for one symbol. Produced
// by MetricEvaluator.ValuesOf so the arch tool's no-growth check can compare a
// symbol's head and base metric values (case 0006 R-061, metric no-growth)
// without re-implementing the rule table.
public sealed class MetricValue
{
    public MetricValue(string key, int value, int threshold, bool isWorseWhenHigher)
    {
        Key = key;
        Value = value;
        Threshold = threshold;
        IsWorseWhenHigher = isWorseWhenHigher;
        IsOverThreshold = isWorseWhenHigher ? value > threshold : value < threshold;
    }

    public string Key { get; }

    public int Value { get; }

    public int Threshold { get; }

    public bool IsWorseWhenHigher { get; }

    public bool IsOverThreshold { get; }

    public bool IsWorseThan(MetricValue other)
    {
        if (other is null)
        {
            throw new ArgumentNullException(nameof(other));
        }

        if (!string.Equals(Key, other.Key, StringComparison.Ordinal))
        {
            throw new ArgumentException("Cannot compare metric values across different rule keys.", nameof(other));
        }

        return IsWorseWhenHigher ? Value > other.Value : Value < other.Value;
    }
}
