using Sy11a.Gate;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// Roslyn lets a global config at a higher <c>global_level</c> win over one at a lower level for the same key, so a line that
/// lowers a gated rule in a low-level global config is inert while the trusted policy (level 100) sets the key to a strong
/// value. The SDK's own <c>analysislevel_*_all.globalconfig</c> files (level -100, <c>CA1516 = none</c>) are the case in point.
/// </summary>
public sealed class ConfigFileScannerPolicyExemptionTests : IDisposable
{
    // The packed policy sets CA1516 = error and CA1849 = none at global_level 100, and does not mention CA1861.
    private readonly TestRepo _repo = new()
    {
        Catalog = TestRepo.CatalogOf(("CA1516", "error"), ("CA1849", "error"), ("CA1861", "error")),
    };

    public void Dispose() => _repo.Dispose();

    private CheckReport Scan(string path, params string[] lines)
    {
        string file = _repo.WriteSource(path, lines);
        _ = _repo.AddScanned("App", "net10.0", p => p with { ConfigFiles = [_repo.MainConfigPath, file] });
        return _repo.Build();
    }

    [Fact]
    public void GlobalConfigBelowThePolicyLevel_LoweringAKeyThePolicyRaises_IsNotReported()
    {
        CheckReport report = Scan("sdk.globalconfig", "is_global = true", "global_level = -100", "dotnet_diagnostic.CA1516.severity = none");

        Assert.Empty(report.Findings);
        Assert.Equal(CheckStatus.Clean, report.Status);
    }

    [Fact]
    public void TheExemptionIsPerKey_AnotherLoweredKeyInTheSameFileIsStillReported()
    {
        CheckReport report = Scan(
            "sdk.globalconfig",
            "is_global = true",
            "global_level = -100",
            "dotnet_diagnostic.CA1516.severity = none",
            "dotnet_diagnostic.CA1861.severity = none");

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SEVERITY", finding.RuleId);
        Assert.Equal("dotnet_diagnostic.CA1861.severity = none lowers gated rule CA1861", finding.Message);
        Assert.Equal("sdk.globalconfig:4:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void GlobalConfigWithoutAGlobalLevel_IsReported()
    {
        CheckReport report = Scan("consumer.globalconfig", "is_global = true", "dotnet_diagnostic.CA1516.severity = none");

        Assert.Equal("dotnet_diagnostic.CA1516.severity = none lowers gated rule CA1516", Assert.Single(report.Findings).Message);
    }

    [Fact]
    public void NonGlobalEditorConfig_IsReportedEvenWithAGlobalLevelLine()
    {
        CheckReport report = Scan(".editorconfig", "root = true", "global_level = -100", "[*.cs]", "dotnet_diagnostic.CA1516.severity = none");

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SEVERITY", finding.RuleId);
        Assert.Equal(".editorconfig:4:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void GlobalFileWhoseIsGlobalIsFalse_IsReported()
    {
        CheckReport report = Scan("consumer.globalconfig", "is_global = false", "global_level = -100", "dotnet_diagnostic.CA1516.severity = none");

        _ = Assert.Single(report.Findings);
    }

    [Theory]
    [InlineData("100")]
    [InlineData("101")]
    [InlineData("200")]
    public void GlobalConfigAtOrAboveThePolicyLevel_IsReported(string level)
    {
        CheckReport report = Scan("consumer.globalconfig", "is_global = true", "global_level = " + level, "dotnet_diagnostic.CA1516.severity = none");

        Assert.Equal("SY-SEVERITY", Assert.Single(report.Findings).RuleId);
    }

    [Fact]
    public void KeyThePolicyDoesNotSet_IsReported()
    {
        CheckReport report = Scan("consumer.globalconfig", "is_global = true", "global_level = -100", "dotnet_diagnostic.CA1861.severity = none");

        Assert.Equal("dotnet_diagnostic.CA1861.severity = none lowers gated rule CA1861", Assert.Single(report.Findings).Message);
    }

    [Fact]
    public void KeyThePolicyItselfSetsToAWeakValue_IsReported()
    {
        CheckReport report = Scan("consumer.globalconfig", "is_global = true", "global_level = -100", "dotnet_diagnostic.CA1849.severity = none");

        Assert.Equal("dotnet_diagnostic.CA1849.severity = none lowers gated rule CA1849", Assert.Single(report.Findings).Message);
    }

    [Fact]
    public void GlobalLevelThatIsNotANumber_IsReported()
    {
        CheckReport report = Scan("consumer.globalconfig", "is_global = true", "global_level = low", "dotnet_diagnostic.CA1516.severity = none");

        _ = Assert.Single(report.Findings);
    }

    [Fact]
    public void LoweringInsideASection_IsReportedEvenBelowThePolicyLevel()
    {
        CheckReport report = Scan(
            "consumer.globalconfig",
            "is_global = true",
            "global_level = -100",
            "[/abs/path/C.cs]",
            "dotnet_diagnostic.CA1516.severity = none");

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SEVERITY", finding.RuleId);
        Assert.Equal("dotnet_diagnostic.CA1516.severity = none lowers gated rule CA1516", finding.Message);
        Assert.Equal("consumer.globalconfig:4:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void SectionLessLoweringStaysExempt_WhileTheSameKeyInASectionIsReported()
    {
        CheckReport report = Scan(
            "consumer.globalconfig",
            "is_global = true",
            "global_level = -100",
            "dotnet_diagnostic.CA1516.severity = none",
            "[/abs/path/C.cs]",
            "dotnet_diagnostic.CA1516.severity = none");

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SEVERITY", finding.RuleId);
        Assert.Equal("consumer.globalconfig:5:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void CommentThatLooksLikeASectionHeader_DoesNotEndTheSectionLessPart()
    {
        CheckReport report = Scan(
            "consumer.globalconfig",
            "is_global = true",
            "global_level = -100",
            "# [/x.cs]",
            "dotnet_diagnostic.CA1516.severity = none");

        Assert.Empty(report.Findings);
    }

    [Fact]
    public void WithoutTheTrustedPolicyAmongTheConfigFiles_NothingIsExempt()
    {
        string file = _repo.WriteSource("sdk.globalconfig", "is_global = true", "global_level = -100", "dotnet_diagnostic.CA1516.severity = none");
        _ = _repo.AddScanned("App", "net10.0", p => p with { ConfigFiles = [file] });

        CheckReport report = _repo.Build();

        Assert.Contains(report.Findings, f => f.RuleId is "SY-SEVERITY");
    }
}
