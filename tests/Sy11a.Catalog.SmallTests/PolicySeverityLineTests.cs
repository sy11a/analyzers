using Sy11a.Catalog.Cli;

namespace Sy11a.Catalog.SmallTests;

public sealed class PolicySeverityLineTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string[] Transform(string line)
    {
        string source = _temp.WriteFile("source.globalconfig", line + "\n");
        string target = _temp.Combine("target.globalconfig");
        AuditBuildFiles.TransformPolicyGlobalconfig(source, target, 1000);
        return File.ReadAllText(target).Split('\n', StringSplitOptions.None)[..^1];
    }

    [Theory]
    [InlineData("  dotnet_diagnostic.CA1001.severity   =   error  ", "  dotnet_diagnostic.CA1001.severity   =   warning  ")]
    [InlineData("dotnet_diagnostic.CA1001.severity =error", "dotnet_diagnostic.CA1001.severity =warning")]
    [InlineData("dotnet_diagnostic.CA1001.category-Design.severity = error", "dotnet_diagnostic.CA1001.category-Design.severity = warning")]
    [InlineData("dotnet_diagnostic.CA1001.severity = none", "dotnet_diagnostic.CA1001.severity = none")]
    [InlineData("dotnet_diagnostic.CA1001.severity = suggestion\t", "dotnet_diagnostic.CA1001.severity = suggestion\t")]
    public void Prefix_and_suffix_are_kept_byte_exact(string input, string expected) =>
        Assert.Equal([expected], Transform(input));

    [Theory]
    [InlineData("dotnet_diagnostic.CA1001.severity = error # why")]
    [InlineData("dotnet_diagnostic.CA1001.severity = ")]
    [InlineData("dotnet_diagnostic.CA1001.Severity = error")]
    [InlineData("xdotnet_diagnostic.CA1001.severity = error")]
    public void Lines_that_are_not_a_whole_severity_line_are_copied_unchanged(string input) =>
        Assert.Equal([input], Transform(input));

    [Theory]
    [InlineData("global_level = 5", "global_level = 1000")]
    [InlineData("  global_level=7  ", "global_level = 1000")]
    [InlineData("global_level = x", "global_level = x")]
    public void Global_level_line_is_replaced_only_when_numeric(string input, string expected) =>
        Assert.Equal([expected], Transform(input));

    [Fact]
    public void Very_long_near_matching_line_completes_without_throwing()
    {
        string line = "dotnet_diagnostic.CA1001.severity = error" + new string(' ', 100_000) + "# tail";

        string[] result = Transform(line);

        Assert.Equal([line], result);
    }

    [Fact]
    public void Very_long_key_without_an_equals_sign_completes_without_throwing()
    {
        string line = "dotnet_diagnostic." + new string('A', 100_000);

        Assert.Equal([line], Transform(line));
    }
}
