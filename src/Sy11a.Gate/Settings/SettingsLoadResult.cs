namespace Sy11a.Gate.Settings;

// The outcome of reading the settings file: the settings of one section, or
// the problems that stopped the reading. Decision 0010 reads strictly, so a
// file with one problem yields no settings at all: a gate never runs on a
// half-read file, where one typo could silently loosen a setting.
public sealed class SettingsLoadResult
{
    private SettingsLoadResult(GateSettings? settings, IReadOnlyList<SettingsError> errors)
    {
        Settings = settings;
        Errors = errors;
    }

    // The settings of the section, or null when the file holds a problem.
    public GateSettings? Settings { get; }

    // The problems of the file, in document order. Empty when the file was
    // read; a failed load always holds at least one problem.
    public IReadOnlyList<SettingsError> Errors { get; }

    // True when the file could not be read: the gate stops with exit 2.
    public bool IsError => Errors.Count > 0;

    public static SettingsLoadResult Ok(GateSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new SettingsLoadResult(settings, Array.Empty<SettingsError>());
    }

    public static SettingsLoadResult Failed(IReadOnlyList<SettingsError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.Count is 0)
        {
            throw new ArgumentException(
                "A failed settings load must hold at least one error.",
                nameof(errors));
        }

        return new SettingsLoadResult(settings: null, errors);
    }

    public static SettingsLoadResult Failed(SettingsError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new SettingsLoadResult(settings: null, new[] { error });
    }
}
