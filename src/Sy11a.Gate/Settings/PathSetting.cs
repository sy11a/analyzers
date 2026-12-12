namespace Sy11a.Gate.Settings;

// An unset path lets the gate resolve an automatic value. When MustExist is
// true, the resolved path must be a file or directory in the repository.
public sealed class PathSetting : SettingDeclaration
{
    public PathSetting(string key, string label, bool mustExist)
        : base(key, label, unit: null)
        => MustExist = mustExist;

    public bool MustExist { get; }
}
