namespace Sy11a.Gate.Settings;

// The metadata every gate setting shares: its dotted path inside one
// section, the human label used in the report header, and an optional unit.
//
// The type is a class and not a record on purpose. A record copies its
// fields with a `with` expression, and a check that lives in a property
// initializer would then run only for the property the expression names,
// so the copy could hold a value the original refused. The checks live in
// the setters instead, so every way of setting a value asks the same
// question.
public abstract class SettingDeclaration
{
    protected SettingDeclaration(string key, string label, string? unit)
    {
        Key = key;
        Label = label;
        Unit = unit;
    }

    // The dotted path of the setting inside its section. The check lives in
    // the setter, so an object initializer cannot slip an empty key past it.
    public string Key { get; init => field = ValidateText(value, "key"); }

    // The name the report shows for the setting.
    public string Label { get; init => field = ValidateText(value, "label"); }

    // The unit of the value, when the report shows one.
    public string? Unit { get; init; }

    private static string ValidateText(string text, string name)
    {
        if (string.IsNullOrEmpty(text))
        {
            throw new ArgumentException("The " + name + " of a settings declaration must not be empty.", name);
        }

        return text;
    }
}
