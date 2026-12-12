namespace Sy11a.Gate.Settings;

// The default list is empty. Every value is one allowPaths entry (case 0013
// R-030): an object of a path glob, the rule ids it exempts and a reason,
// in the style of PathPairListSetting. The reader reads the entries against
// their shape; the gate that owns the section judges the rule ids.
public sealed class AllowPathsSetting : SettingDeclaration
{
    public AllowPathsSetting(string key, string label)
        : base(key, label, unit: null)
    {
    }
}
