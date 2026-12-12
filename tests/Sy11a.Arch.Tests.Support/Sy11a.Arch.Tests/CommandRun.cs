using System.Globalization;

namespace Sy11a.Arch.Tests;

internal sealed record CommandRun(int ExitCode, string Output, string Error)
{
    public string Describe()
        => string.Create(CultureInfo.InvariantCulture, $"exit {ExitCode}{Environment.NewLine}stdout:{Environment.NewLine}{Output}{Environment.NewLine}stderr:{Environment.NewLine}{Error}");
}
