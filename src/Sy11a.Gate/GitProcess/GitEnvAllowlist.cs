namespace Sy11a.Gate.GitProcess;

// The environment words a caller may put on one bounded git run
// (GitRunOptions.ExtraEnvironment): a fixed list, and a name that is
// not on it is refused by name before the run starts - the earliest
// point the runner can refuse it at, so a caller hears of a foreign
// word before a git does.
//
// The list is the gate's own words and no others:
// - GIT_INDEX_FILE, GIT_OBJECT_DIRECTORY and
//   GIT_ALTERNATE_OBJECT_DIRECTORIES: the index copy and the fresh
//   object directory of a run that works on a copy, with the user's
//   own object database as the alternate.
// - GIT_CONFIG_NOSYSTEM: the system config of the machine is not the
//   checkout's, and a run that says so does not read it. The shared
//   environment sets it to 1 for every run since #1446; a caller's word
//   may only repeat that value (the runner sets the caller's words last,
//   so a 0 would turn the system config back on): any other value is
//   refused by name and value (EnsureAllowed with the value).
//   GIT_CONFIG_GLOBAL is not on the list: its /dev/null is the shared
//   environment's alone, and no caller may name a file.
// - GIT_OPTIONAL_LOCKS: a read takes none of the repository's
//   optional locks.
//
// What is not on the list never reaches the child: the program of the
// run and its PATH are the runner's own, the loader's family and the
// interpreter's class are the shared strip's, and the words that name
// a transport (GIT_ALLOW_PROTOCOL, GIT_PROTOCOL_FROM_USER) are the
// shared environment's - a caller cannot widen what a run may dial,
// and cannot bring back the lazy fetch (GIT_NO_LAZY_FETCH) either.
// The repository a run reads is the pin's word (PinRepositoryPath),
// not the list's.
public static class GitEnvAllowlist
{
    private static readonly HashSet<string> _allowed =
    [
        with(StringComparer.Ordinal),
        "GIT_ALTERNATE_OBJECT_DIRECTORIES",
        "GIT_CONFIG_NOSYSTEM",
        "GIT_INDEX_FILE",
        "GIT_OBJECT_DIRECTORY",
        "GIT_OPTIONAL_LOCKS",
    ];

    // The names whose value is fixed: the shared environment's own value,
    // which a caller's word may repeat but not change.
    private static readonly KeyValuePair<string, string>[] _fixedValues =
    [
        new("GIT_CONFIG_NOSYSTEM", "1"),
    ];

    // Whether the name is one a caller may pass.
    public static bool IsAllowed(string name) => _allowed.Contains(name);

    // The refusal of a name that is not on the list: the name is in
    // the message, so the caller knows which word to drop.
    public static void EnsureAllowed(string name)
    {
        if (IsAllowed(name))
        {
            return;
        }

        throw new ArgumentException(
            $"the environment name '{name}' is not on the allowlist of the bounded git runner",
            nameof(name));
    }

    // The refusal of a word whose name is not on the list, or whose
    // value is not the one its name is fixed to: the name and the value
    // are in the message, so the caller knows which word to drop.
    public static void EnsureAllowed(string name, string value)
    {
        EnsureAllowed(name);

        foreach (KeyValuePair<string, string> fixedValue in _fixedValues)
        {
            if (string.Equals(fixedValue.Key, name, StringComparison.Ordinal)
                && !string.Equals(fixedValue.Value, value, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"the environment word '{name}' may only be '{fixedValue.Value}' on the bounded git runner, not '{value}'",
                    nameof(value));
            }
        }
    }
}
