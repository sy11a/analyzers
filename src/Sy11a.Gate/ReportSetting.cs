namespace Sy11a.Gate;

// A repository setting that differs from its default. Ceiling is the highest
// value the setting may take, when it has one; HeaderLine is the human text
// for the report header.
public sealed record ReportSetting(string Key, string Default, string Value, string? Ceiling, string HeaderLine);
