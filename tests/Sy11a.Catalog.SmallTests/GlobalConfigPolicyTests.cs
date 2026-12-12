using Sy11a.Catalog.Analysis;
using Sy11a.Catalog.Model;

namespace Sy11a.Catalog.SmallTests;

public sealed class GlobalConfigPolicyTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Config(params string[] lines) => _temp.WriteFile("test.globalconfig", string.Join('\n', lines) + "\n");

    [Fact]
    public void Parses_error_and_none_lines()
    {
        string path = Config(
            "is_global = true",
            "dotnet_diagnostic.CA1001.severity = error",
            "dotnet_diagnostic.IDE0005.severity = none");

        IReadOnlyDictionary<string, Decision> decisions = GlobalConfigPolicy.Parse(path);

        Assert.Equal(2, decisions.Count);
        Assert.Equal("error", decisions["CA1001"].Severity);
        Assert.Equal("none", decisions["IDE0005"].Severity);
    }

    [Fact]
    public void Reason_is_the_comment_directly_above()
    {
        string path = Config(
            "# Too noisy for tests",
            "dotnet_diagnostic.MA0004.severity = none");

        Decision decision = GlobalConfigPolicy.Parse(path)["MA0004"];

        Assert.Equal("none", decision.Severity);
        Assert.Equal("Too noisy for tests", decision.Reason);
    }

    [Fact]
    public void No_comment_gives_null_reason()
    {
        string path = Config("dotnet_diagnostic.MA0004.severity = none");

        Assert.Null(GlobalConfigPolicy.Parse(path)["MA0004"].Reason);
    }

    [Fact]
    public void Non_comment_line_above_gives_null_reason()
    {
        string path = Config(
            "# A comment for the first rule",
            "dotnet_diagnostic.CA1001.severity = error",
            "dotnet_diagnostic.CA1002.severity = error");

        IReadOnlyDictionary<string, Decision> decisions = GlobalConfigPolicy.Parse(path);

        Assert.Equal("A comment for the first rule", decisions["CA1001"].Reason);
        Assert.Null(decisions["CA1002"].Reason);
    }

    [Fact]
    public void Blank_line_between_comment_and_rule_gives_null_reason()
    {
        string path = Config(
            "# Detached comment",
            string.Empty,
            "dotnet_diagnostic.MA0004.severity = none");

        Assert.Null(GlobalConfigPolicy.Parse(path)["MA0004"].Reason);
    }

    [Theory]
    [InlineData("warning")]
    [InlineData("suggestion")]
    [InlineData("silent")]
    public void Other_severities_throw_naming_rule_and_line(string severity)
    {
        string path = Config(
            "is_global = true",
            "dotnet_diagnostic.CA1001.severity = error",
            $"dotnet_diagnostic.CA2000.severity = {severity}");

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => GlobalConfigPolicy.Parse(path));

        Assert.Contains("CA2000", ex.Message, StringComparison.Ordinal);
        Assert.Contains("line 3", ex.Message, StringComparison.Ordinal);
        Assert.Contains(severity, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Non_severity_keys_are_ignored()
    {
        string path = Config(
            "is_global = true",
            "dotnet_diagnostic.CA1001.foo = bar",
            "dotnet_diagnostic.CA1001.category-Design.severity = warning",
            "dotnet_code_quality.CA1001.api_surface = public",
            "dotnet_style_qualification_for_field = warning",
            "dotnet_diagnostic.CA1002.severity = error");

        IReadOnlyDictionary<string, Decision> decisions = GlobalConfigPolicy.Parse(path);

        Assert.Equal(["CA1002"], decisions.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void Missing_file_throws() => _ = Assert.Throws<FileNotFoundException>(() => GlobalConfigPolicy.Parse(_temp.Combine("absent.globalconfig")));
}
