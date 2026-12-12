using Sy11a.Gate.Workspace;

namespace Sy11a.Gate.Tests;

/// <summary>
/// #1369 S4-1a: <see cref="BuildPropertyValue.Escape"/>, the build property escape moved into Sy11a.Gate so the tool restore
/// (ToolRestoreRun.Arguments) reaches it. #1369 S4-1b (PR #1520's first review): each row names its expected escape, '%' first
/// (to %25), then ';' (%3B) and ',' (%2C), so the row pins the escape itself and not only that
/// <see cref="WorkspaceDefaults.EscapeBuildPropertyValue"/> forwards to it; the forwarder must give the same answer, so the lint's
/// build and the tool restore see one value. Vacuity: on the base commit of S4-1a <c>BuildPropertyValue</c> does not exist (the
/// class does not compile); on 3f0d7ebe1 the rows pass by design (the escape is unchanged), and a swapped order of the passes
/// ('%' last) fails the "100%", the mixed and the "%3B" rows.
/// </summary>
public sealed class BuildPropertyValueTests
{
    // #1369 S4-1a, S4-1b: '%', ';' and ',' alone, mixed (an escaped-looking "%3B" is escaped again, never kept), and a plain
    // value, each with its exact escape.
    [Theory]
    [InlineData("100%", "100%25")]
    [InlineData("x;NoWarn=CA1822", "x%3BNoWarn=CA1822")]
    [InlineData("x,y", "x%2Cy")]
    [InlineData("%;,%3B", "%25%3B%2C%253B")]
    [InlineData("plain", "plain")]
    public void Escape_GivesTheExpectedValue_AndTheWorkspaceDefaultsForwarderGivesTheSame(string value, string expected)
    {
        Assert.Equal(expected, BuildPropertyValue.Escape(value), StringComparer.Ordinal);
        Assert.Equal(expected, WorkspaceDefaults.EscapeBuildPropertyValue(value), StringComparer.Ordinal);
    }
}
