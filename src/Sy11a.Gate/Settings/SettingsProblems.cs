namespace Sy11a.Gate.Settings;

// The message of the problems of the settings file: the JSON path of
// the offending key and what the file must hold instead. A file with
// several problems names them all, one after the other.
//
// The one composition of the settings readers: the 'deps' section of
// the deps gate, the 'git' section of the git gate and the settings of
// the docs gate read the same file through the same loader and word
// its problems the same way, so the message is written once here and
// every gate calls it.
public static class SettingsProblems
{
    // The message of one problem of the file: the JSON path of the
    // offending key and what the file must hold instead.
    public static string Message(SettingsError error)
    {
        ArgumentNullException.ThrowIfNull(error);

        return error.Path + ": " + error.Message;
    }

    // The message of a key an object holds twice. The path of the error names
    // the key; the file must say each key once.
    public static string RepeatedKey(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        return "The key '" + name + "' is repeated; the file must hold each key once.";
    }

    // The message of the problems of the file: the JSON path of the
    // offending key and what the file must hold instead, one problem
    // after the other. A file with no problem named at all - the
    // loader answered none - is the one message that says the file
    // could not be read.
    public static string Message(IReadOnlyList<SettingsError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);

        if (errors.Count is 0)
        {
            return "The settings file could not be read.";
        }

        return string.Join("; ", errors.Select(static error => Message(error)));
    }
}
