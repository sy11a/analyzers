namespace Sy11a.Gate.Settings;

// The default list is empty. Every value pairs two repository-relative paths,
// and both paths must exist when the gate consumes the setting.
public sealed class PathPairListSetting : SettingDeclaration
{
    public PathPairListSetting(string key, string label)
        : base(key, label, unit: null)
    {
    }
}
