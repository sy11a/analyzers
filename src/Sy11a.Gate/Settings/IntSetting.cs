namespace Sy11a.Gate.Settings;

// The range belongs to the declaration so the loader can enforce the
// package ceiling before a repository value reaches a gate.
//
// The type is a class and not a record on purpose: the default is only
// valid inside the range, and a copy of the declaration could hold a
// default outside the range it was made with. The constructor asks both
// questions at once and the properties are get-only.
public sealed class IntSetting : SettingDeclaration
{
    // The reference is optional: the spec rule a ceiling that equals the
    // default comes from, named in the message of a value above it.
    public IntSetting(string key, string label, string? unit, int defaultValue, int min, int max, string? reference = null)
        : base(key, label, unit)
    {
        if (defaultValue < min || defaultValue > max)
        {
            throw new ArgumentException(
                "The default must be between Min and Max inclusive.",
                nameof(defaultValue));
        }

        Default = defaultValue;
        Min = min;
        Max = max;
        Reference = reference;
    }

    public int Default { get; }

    public int Min { get; }

    public int Max { get; }

    public string? Reference { get; }
}
