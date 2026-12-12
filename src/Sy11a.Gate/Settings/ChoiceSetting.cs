namespace Sy11a.Gate.Settings;

// The allowed values are declaration data, so the loader can refuse a
// misspelled choice before a gate sees it. JSON strings are matched ordinally.
//
// The type is a class and not a record on purpose: the default must be one
// of the allowed values, and a copy of the declaration could hold a default
// the allowed values do not name. The constructor asks both questions at
// once and the properties are get-only.
public sealed class ChoiceSetting : SettingDeclaration
{
    public ChoiceSetting(string key, string label, IReadOnlyList<string> values, string defaultValue)
        : base(key, label, unit: null)
    {
        Values = ValidateValues(values, defaultValue);
        Default = defaultValue;
    }

    public IReadOnlyList<string> Values { get; }

    public string Default { get; }

    private static IReadOnlyList<string> ValidateValues(IReadOnlyList<string> values, string defaultValue)
    {
        if (values is null)
        {
            throw new ArgumentException("The allowed values must not be null.", nameof(values));
        }

        if (values.Count is 0)
        {
            throw new ArgumentException("The allowed values must not be empty.", nameof(values));
        }

        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (string value in values)
        {
            if (value is null)
            {
                throw new ArgumentException("An allowed value must not be null.", nameof(values));
            }

            if (!seen.Add(value))
            {
                throw new ArgumentException("The allowed values must be distinct.", nameof(values));
            }
        }

        if (!seen.Contains(defaultValue))
        {
            throw new ArgumentException("The default must be one of the allowed values.", nameof(defaultValue));
        }

        return values.ToArray();
    }
}
