using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// What every gate's refused report write looks like (#794): the problem on stderr under the tool's name, the exit code 2 and
/// the last stdout line <c>sarif: none (...)</c> (<c>json: none (...)</c> for a mutation report) with the link reason; and nothing
/// reached the place outside the tree. Linked into the test projects of the gates, so that the wording is pinned once.
/// </summary>
internal static class ReportRefusal
{
    /// <summary>
    /// The run was refused because a link stands on the report path: exit 2, SY-WORKSPACE on stderr, the none line last, nothing outside written.
    /// </summary>
    public static void AssertLinkRefused(LinkLab lab, string tool, int exitCode, string stdout, string stderr, string label = "sarif")
    {
        ArgumentNullException.ThrowIfNull(lab);
        string describe = "stdout:" + Environment.NewLine + stdout + Environment.NewLine + "stderr:" + Environment.NewLine + stderr;
        Assert.True(exitCode is 2, describe);
        Assert.Contains(tool + ": SY-WORKSPACE: ", stderr, StringComparison.Ordinal);
        Assert.Contains("is a symbolic link", stderr, StringComparison.Ordinal);
        Assert.StartsWith(label + ": none (" + TreeWriteMessages.LinkReason, LastLine(stdout), StringComparison.Ordinal);
        Assert.EndsWith(")", LastLine(stdout), StringComparison.Ordinal);
        lab.AssertOutsideUntouched();
    }

    /// <summary>
    /// The last non-empty line of the text.
    /// </summary>
    public static string LastLine(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.TrimEnd().Split('\n')[^1].TrimEnd('\r');
    }
}
