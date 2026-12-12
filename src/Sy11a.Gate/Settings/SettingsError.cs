namespace Sy11a.Gate.Settings;

// One problem the settings file holds. `Path` is the JSON path of the
// offending key, with the section it belongs to ("docs.sessionBudgetBytes.
// claude"), or "$" when the problem is the file or the envelope itself.
// The message says what the file must hold instead, so a reader of the
// report can fix the file without reading the loader.
public sealed record SettingsError(string Path, string Message);
