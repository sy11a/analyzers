using System.Globalization;

namespace Sy11a.Opsec.Tests;

/// <summary>
/// What one run of the tool printed and answered.
/// </summary>
internal sealed record OpsecRun(int ExitCode, string Output, string Error)
{
    /// <summary>
    /// The REFUSE lines of stderr (R-005), in the order the tool wrote them.
    /// </summary>
    public IReadOnlyList<string> RefuseLines
        => [.. Error.Split('\n').Select(static line => line.TrimEnd('\r')).Where(static line => line.StartsWith("REFUSE ", StringComparison.Ordinal))];

    public string Describe()
        => string.Create(CultureInfo.InvariantCulture, $"exit {ExitCode}{Environment.NewLine}stdout:{Environment.NewLine}{Output}{Environment.NewLine}stderr:{Environment.NewLine}{Error}");
}
