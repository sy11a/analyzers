using System.Globalization;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// What one git run of a fixture printed.
/// </summary>
internal sealed record FixtureGitRun(int ExitCode, string Output, string Error)
{
    public string Describe() => string.Create(CultureInfo.InvariantCulture, $"exit {ExitCode}; stdout: {Output}; stderr: {Error}");
}
