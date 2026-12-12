using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The demotion of the policy globalconfigs (0006 step 2, "findings never stop the build"): every
/// <c>&lt;key&gt;.severity = error</c> line of the covered key shapes reads <c>warning</c> in the copy the build uses;
/// nothing else changes.
/// </summary>
public sealed class InjectDemotionTests
{
    private static readonly string[] _shippedConfigs = ["Sy11a.Analyzers.globalconfig", "Sy11a.Analyzers.TestProjects.globalconfig"];

    public static TheoryData<string, string, string?> Lines()
    {
        return new TheoryData<string, string, string?>
        {
            { "dotnet_diagnostic.CA1822.severity = error", "dotnet_diagnostic.CA1822.severity = warning", null },
            { "dotnet_diagnostic.CA1822.severity=error", "dotnet_diagnostic.CA1822.severity=warning", null },
            { "  dotnet_diagnostic.CA1822.severity   =   error  ", "  dotnet_diagnostic.CA1822.severity   =   warning  ", null },
            { "\tdotnet_diagnostic.CA1822.severity\t=\terror\t", "\tdotnet_diagnostic.CA1822.severity\t=\twarning\t", null },
            { "dotnet_diagnostic.CA1822.severity = ERROR", "dotnet_diagnostic.CA1822.severity = warning", null },
            { "dotnet_diagnostic.CA1822.severity = Error", "dotnet_diagnostic.CA1822.severity = warning", null },
            { "dotnet_diagnostic.CA1822.severity = error # why", "dotnet_diagnostic.CA1822.severity = warning # why", null },
            { "dotnet_diagnostic.CA1822.severity = error; why", "dotnet_diagnostic.CA1822.severity = warning; why", null },
            { "dotnet_diagnostic.CA1822.severity = error  # a # b", "dotnet_diagnostic.CA1822.severity = warning  # a # b", null },
            { "DOTNET_DIAGNOSTIC.CA1822.SEVERITY = error", "DOTNET_DIAGNOSTIC.CA1822.SEVERITY = warning", null },
            { "dotnet_analyzer_diagnostic.severity = error", "dotnet_analyzer_diagnostic.severity = warning", null },
            { "dotnet_analyzer_diagnostic.category-Design.severity = error", "dotnet_analyzer_diagnostic.category-Design.severity = warning", null },
            { "dotnet_naming_rule.interface_should_be_begins_with_i.severity = error", "dotnet_naming_rule.interface_should_be_begins_with_i.severity = warning", null },
            { "dotnet_diagnostic.CA1822.severity = none", "dotnet_diagnostic.CA1822.severity = none", null },
            { "dotnet_diagnostic.CA1822.severity = warning", "dotnet_diagnostic.CA1822.severity = warning", null },
            { "dotnet_diagnostic.CA1822.severity = suggestion", "dotnet_diagnostic.CA1822.severity = suggestion", null },
            { "dotnet_diagnostic.CA1822.severity = errors", "dotnet_diagnostic.CA1822.severity = errors", null },
            { "dotnet_diagnostic.CA1822.severity = ", "dotnet_diagnostic.CA1822.severity = ", null },
            { "dotnet_diagnostic.CA1822.severity", "dotnet_diagnostic.CA1822.severity", null },
            { "# dotnet_diagnostic.CA1822.severity = error", "# dotnet_diagnostic.CA1822.severity = error", null },
            { "  ; dotnet_diagnostic.CA1822.severity = error", "  ; dotnet_diagnostic.CA1822.severity = error", null },
            { "dotnet_style_x.severity = error", "dotnet_style_x.severity = error", null },
            { "dotnet_analyzer_diagnostic.foo.severity = error", "dotnet_analyzer_diagnostic.foo.severity = error", null },
            { "csharp_style_var_elsewhere = error", "csharp_style_var_elsewhere = error", null },
            { "is_global = true", "is_global = true", null },
            { "[*.cs]", "[*.cs]", null },
            { string.Empty, string.Empty, null },
            { "   ", "   ", null },
            { "dotnet_diagnostic.CS8602.severity = error", "dotnet_diagnostic.CS8602.severity = error", "CS8602" },
            { "dotnet_diagnostic.CS8602.severity = ERROR # kept", "dotnet_diagnostic.CS8602.severity = ERROR # kept", "CS8602" },
            { "dotnet_diagnostic.CS8602.severity = warning", "dotnet_diagnostic.CS8602.severity = warning", null },
            { "dotnet_diagnostic.CS8602.severity = none", "dotnet_diagnostic.CS8602.severity = none", null },
            { "dotnet_diagnostic.CSX.severity = error", "dotnet_diagnostic.CSX.severity = warning", null },
        };
    }

    [Theory]
    [MemberData(nameof(Lines))]
    public void DemoteSeverityLine_RewritesOnlyACoveredErrorValue_AndKeepsACompilerId(string line, string expected, string? keptId)
    {
        InjectFileWriter.LineTransform result = InjectFileWriter.DemoteSeverityLine(line);

        Assert.Equal(expected, result.Text);
        Assert.Equal(keptId, result.KeptCsId);
    }

    [Fact]
    public void DemoteGlobalConfigText_RewritesTheCoveredLines_AndReturnsTheKeptCompilerIds()
    {
        const string text = "is_global = true\n"
            + "global_level = 100\n"
            + "\n"
            + "# a comment dotnet_diagnostic.A1.severity = error\n"
            + "dotnet_analyzer_diagnostic.severity = error\n"
            + "dotnet_diagnostic.CA1822.severity = error\n"
            + "dotnet_diagnostic.CA1062.severity = none\n"
            + "dotnet_diagnostic.CS8602.severity = error\n"
            + "dotnet_diagnostic.CS0168.severity = error\n"
            + "dotnet_naming_rule.x.severity = error  # n\n";

        InjectFileWriter.Demotion demotion = InjectFileWriter.DemoteGlobalConfigText(text);

        Assert.Equal(
            "is_global = true\n"
            + "global_level = 100\n"
            + "\n"
            + "# a comment dotnet_diagnostic.A1.severity = error\n"
            + "dotnet_analyzer_diagnostic.severity = warning\n"
            + "dotnet_diagnostic.CA1822.severity = warning\n"
            + "dotnet_diagnostic.CA1062.severity = none\n"
            + "dotnet_diagnostic.CS8602.severity = error\n"
            + "dotnet_diagnostic.CS0168.severity = error\n"
            + "dotnet_naming_rule.x.severity = warning  # n\n",
            demotion.Text);
        Assert.Equal<string>(["CS8602", "CS0168"], demotion.KeptCompilerIds, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a = b")]
    [InlineData("a = b\n")]
    [InlineData("a = b\n\n\nc = d\n")]
    [InlineData("\n")]
    [InlineData("a = b\r\nc = d\r\n")]
    [InlineData("a = b\r\n\r\nc = d")]
    [InlineData("dotnet_diagnostic.CA1822.severity = none\r\n[*.cs]\r\ncsharp_x = y\r\n")]
    public void DemoteGlobalConfigText_CopiesATextWithNothingToDemoteByteForByte_LineEndingsIncluded(string text)
    {
        InjectFileWriter.Demotion demotion = InjectFileWriter.DemoteGlobalConfigText(text);

        Assert.Equal(text, demotion.Text);
        Assert.Empty(demotion.KeptCompilerIds);
    }

    [Theory]
    [InlineData("a = b\ndotnet_diagnostic.X1.severity = error\nc = d\n", "a = b\ndotnet_diagnostic.X1.severity = warning\nc = d\n")]
    [InlineData("a = b\r\ndotnet_diagnostic.X1.severity = error\r\nc = d\r\n", "a = b\r\ndotnet_diagnostic.X1.severity = warning\r\nc = d\r\n")]
    [InlineData("dotnet_diagnostic.X1.severity = error", "dotnet_diagnostic.X1.severity = warning")]
    public void DemoteGlobalConfigText_ChangesNothingButTheValue_LineEndingsAndFinalNewlineIncluded(string text, string expected) =>
        Assert.Equal(expected, InjectFileWriter.DemoteGlobalConfigText(text).Text);

    // ---- the pin on the shipped files (spec: the demotion is derived from them, never kept by hand) ----

    private static string Shipped(string name) =>
        File.ReadAllText(Path.Combine(RepositoryRoot.Find(), "src", "Sy11a.Analyzers", "buildTransitive", name));

    private static string[] LinesOf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    // The key of a non-comment `<key>.severity = error` line (value cut at a trailing comment), else null.
    private static string? ErrorKeyOf(string line)
    {
        string trimmed = line.Trim();
        int equals = trimmed.IndexOf('=', StringComparison.Ordinal);
        if (trimmed.Length is 0 || trimmed[0] is '#' or ';' or '[' || equals <= 0)
        {
            return null;
        }

        string key = trimmed[..equals].TrimEnd();
        string value = trimmed[(equals + 1)..];
        int comment = value.IndexOfAny(['#', ';']);
        string trimmedValue = (comment < 0 ? value : value[..comment]).Trim();
        bool isError = key.EndsWith(".severity", StringComparison.OrdinalIgnoreCase) && string.Equals(trimmedValue, "error", StringComparison.OrdinalIgnoreCase);
        return isError ? key : null;
    }

    private static string? WarningKeyOf(string line)
    {
        string trimmed = line.Trim();
        int equals = trimmed.IndexOf('=', StringComparison.Ordinal);
        if (trimmed.Length is 0 || trimmed[0] is '#' or ';' or '[' || equals <= 0)
        {
            return null;
        }

        string value = trimmed[(equals + 1)..];
        int comment = value.IndexOfAny(['#', ';']);
        string trimmedValue = (comment < 0 ? value : value[..comment]).Trim();
        return string.Equals(trimmedValue, "warning", StringComparison.Ordinal) ? trimmed[..equals].TrimEnd() : null;
    }

    [Theory]
    [InlineData("Sy11a.Analyzers.globalconfig")]
    [InlineData("Sy11a.Analyzers.TestProjects.globalconfig")]
    public void EveryErrorKeyOfAShippedGlobalConfig_HasItsDemotedTwin_AndNoErrorKeyRemains(string name)
    {
        string original = Shipped(name);

        InjectFileWriter.Demotion demotion = InjectFileWriter.DemoteGlobalConfigText(original);

        string[] before = LinesOf(original);
        string[] after = LinesOf(demotion.Text);
        Assert.Equal(before.Length, after.Length);
        int errorLines = 0;
        for (int i = 0; i < before.Length; i++)
        {
            string? key = ErrorKeyOf(before[i]);
            if (key is null)
            {
                Assert.Equal(before[i], after[i]);
                continue;
            }

            errorLines++;
            Assert.Equal(key, WarningKeyOf(after[i]));
            Assert.Null(ErrorKeyOf(after[i]));
        }

        Assert.True(errorLines > 0, $"{name} has no `severity = error` line; the pin would pass vacuously.");
        Assert.Empty(demotion.KeptCompilerIds);
    }

    [Fact]
    public void TheShippedProductionConfig_SetsTheBulkKeyToError_SoItsDemotedTwinIsTheBulkWarning()
    {
        string demoted = InjectFileWriter.DemoteGlobalConfigText(Shipped("Sy11a.Analyzers.globalconfig")).Text;

        Assert.Contains("dotnet_analyzer_diagnostic.severity = warning", LinesOf(demoted), StringComparer.Ordinal);
        Assert.DoesNotContain("dotnet_analyzer_diagnostic.severity = error", LinesOf(demoted), StringComparer.Ordinal);
    }

    [Fact]
    public void TheShippedConfigsAreTheTwoTheInjectDemotes() =>
        Assert.All(_shippedConfigs, name => Assert.True(File.Exists(Path.Combine(RepositoryRoot.Find(), "src", "Sy11a.Analyzers", "buildTransitive", name)), name));
}
