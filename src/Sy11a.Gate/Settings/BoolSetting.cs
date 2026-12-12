namespace Sy11a.Gate.Settings;

// A boolean setting has no unit; its two values are shown verbatim in the
// report header. A default of null is auto: the gate decides the value
// when the file does not set the key, and the report shows "auto".
public sealed class BoolSetting : SettingDeclaration
{
    public BoolSetting(string key, string label, bool? defaultValue)
        : base(key, label, unit: null)
        => Default = defaultValue;

    // The value the setting has when the file does not mention it. Null is
    // auto: the gate resolves it.
    public bool? Default { get; }
}
