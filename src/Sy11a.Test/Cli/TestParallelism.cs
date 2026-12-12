using System.Globalization;

namespace Sy11a.Test.Cli;

// The `--parallel` option of `check` (#1077): how many test projects run at
// once. The parse is the one of `--tiers`: a value that is not a whole
// number of one or more is a usage refusal (exit 2), and the message names
// the rule, so the caller does not have to look it up. The default is one
// project at a time — the run without the option is the run that always
// was.
internal static class TestParallelism
{
    public const int Default = 1;

    public static bool TryParse(string? value, out int count, out string? error)
    {
        count = Default;
        error = null;
        if (value is null)
        {
            return true;
        }

        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) || parsed < 1)
        {
            error = $"--parallel must be a whole number of 1 or more; got '{value}'";
            return false;
        }

        count = parsed;
        return true;
    }
}
