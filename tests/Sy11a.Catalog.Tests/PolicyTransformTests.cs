using System.Globalization;
using Sy11a.Catalog.Cli;

namespace Sy11a.Catalog.Tests;

public sealed class PolicyTransformTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string[] Transform(string[] lines, int globalLevel)
    {
        string source = _temp.WriteFile("source.globalconfig", string.Join('\n', lines) + "\n");
        string target = _temp.Combine("target.globalconfig");
        AuditBuildFiles.TransformPolicyGlobalconfig(source, target, globalLevel);
        return File.ReadAllText(target).Split('\n', StringSplitOptions.None)[..^1];
    }

    [Theory]
    [InlineData("dotnet_diagnostic.CA1001.severity = error", "dotnet_diagnostic.CA1001.severity = warning")]
    [InlineData("dotnet_analyzer_diagnostic.severity = error", "dotnet_analyzer_diagnostic.severity = warning")]
    [InlineData(
        "dotnet_analyzer_diagnostic.category-Style.severity = error",
        "dotnet_analyzer_diagnostic.category-Style.severity = warning")]
    [InlineData(
        "dotnet_naming_rule.private_fields.severity = error",
        "dotnet_naming_rule.private_fields.severity = warning")]
    public void Error_becomes_warning_for_each_severity_line_kind(string input, string expected)
    {
        string[] result = Transform([input], 1000);

        Assert.Equal([expected], result);
    }

    [Fact]
    public void None_and_other_lines_stay_and_global_level_is_replaced()
    {
        string[] input =
        [
            "# comment dotnet_diagnostic.CA1001.severity = error",
            "is_global = true",
            "global_level = 100",
            string.Empty,
            "dotnet_diagnostic.IDE0007.severity = none",
            "dotnet_diagnostic.CA1002.severity = warning",
            "csharp_style_var_elsewhere = false",
            "dotnet_naming_rule.x.symbols = fields",
            "dotnet_diagnostic.CA1001.severity = error",
        ];

        string[] result = Transform(input, 1001);

        Assert.Equal(input.Length, result.Length);
        Assert.Equal("global_level = 1001", result[2]);
        Assert.Equal(input[3], result[3]);
        Assert.Equal(input[4], result[4]);
        Assert.Equal(input[5], result[5]);
        Assert.Equal(input[6], result[6]);
        Assert.Equal(input[7], result[7]);
        Assert.Equal(input[0], result[0]);
        Assert.Equal(input[1], result[1]);
        Assert.Equal("dotnet_diagnostic.CA1001.severity = warning", result[8]);
    }

    [Theory]
    [InlineData("Sy11a.Analyzers.globalconfig", 1000)]
    [InlineData("Sy11a.Analyzers.TestProjects.globalconfig", 1001)]
    public async Task Real_policy_files_keep_their_line_count_and_lose_every_errorAsync(string fileName, int globalLevel)
    {
        await using AuditFixture fixture = new();
        string source = Path.Combine(fixture.RepositoryRoot, "src", "Sy11a.Analyzers", "buildTransitive", fileName);
        string target = _temp.Combine("out.globalconfig");

        AuditBuildFiles.TransformPolicyGlobalconfig(source, target, globalLevel);

        string[] before = await File.ReadAllLinesAsync(source, TestContext.Current.CancellationToken);
        string[] after = await File.ReadAllLinesAsync(target, TestContext.Current.CancellationToken);
        Assert.Equal(before.Length, after.Length);
        Assert.DoesNotContain(after, l => l.Replace(" ", string.Empty, StringComparison.Ordinal).EndsWith("=error", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"global_level = {globalLevel}"), after, StringComparer.Ordinal);
    }
}
