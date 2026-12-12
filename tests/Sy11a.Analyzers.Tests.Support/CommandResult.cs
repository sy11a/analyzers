using System.Globalization;

namespace Sy11a.Analyzers.Tests;

internal sealed record CommandResult(int ExitCode, string Output, string Error, string CommandLine)
{
    public string Describe()
    {
        string header = string.Create(
            CultureInfo.InvariantCulture,
            $"command: {CommandLine}{Environment.NewLine}exit code: {ExitCode}{Environment.NewLine}");
        return header
            + $"--- stdout ---{Environment.NewLine}{Output}{Environment.NewLine}--- stderr ---{Environment.NewLine}{Error}";
    }
}
