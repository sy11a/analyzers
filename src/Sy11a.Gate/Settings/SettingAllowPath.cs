namespace Sy11a.Gate.Settings;

// One entry of an allowPaths list: the glob that names the paths the entry
// covers, the rule ids it exempts them from, and the reason a reviewer reads.
// Three plain members, so the report can print the entry and the gate can
// match it without a serializer. Which rule ids an entry may name is the
// owning gate's own word (the opsec gate's, case 0013 R-031); the reader
// holds the entry to its shape only.
public sealed record SettingAllowPath(string Path, IReadOnlyList<string> Rules, string Reason);
