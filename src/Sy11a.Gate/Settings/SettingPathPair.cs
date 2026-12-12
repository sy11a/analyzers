namespace Sy11a.Gate.Settings;

// Two repository-relative paths one list setting pairs: the first is the
// file the gate reads, the second the file it stands for (a templated copy
// of the first, for example). The pair is two plain strings, so the report
// can print it and the gate can compare it without a serializer.
public sealed record SettingPathPair(string First, string Second);
