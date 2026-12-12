using System.Reflection;
using Sy11a.Gate.Workspace;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The pure helpers profile mode shares between the tools (0006 R-002): the engine version of an assembly and the escaping of build property values.
/// </summary>
public sealed class WorkspaceEngineTests
{
    [Fact]
    public void VersionOf_CutsTheMetadataOffTheInformationalVersion()
    {
        Assembly assembly = typeof(WorkspaceEngine).Assembly;
        string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Assert.False(string.IsNullOrEmpty(informational));

        string version = WorkspaceEngine.VersionOf(assembly);

        Assert.DoesNotContain('+', version);
        Assert.Equal(informational.Split('+')[0], version);
    }

    [Fact]
    public void VersionOf_RejectsNoAssembly()
        => _ = Assert.Throws<ArgumentNullException>(() => WorkspaceEngine.VersionOf(null!));

    [Theory]
    [InlineData("100%", "100%25")]
    [InlineData("x;y", "x%3By")]
    [InlineData("x,y", "x%2Cy")]
    [InlineData("%;", "%25%3B")]
    [InlineData("plain", "plain")]
    public void EscapeBuildPropertyValue_EscapesPercentSemicolonAndComma(string value, string expected)
        => Assert.Equal(expected, WorkspaceDefaults.EscapeBuildPropertyValue(value));
}
