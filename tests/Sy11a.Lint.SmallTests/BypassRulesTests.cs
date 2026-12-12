using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

public sealed class BypassRulesTests
{
    [Theory]
    [InlineData("SY-SUPPRESS", "A gated rule is suppressed in source", "#pragma warning disable CA1031 / [SuppressMessage(\"Design\", \"CA1031\")]")]
    [InlineData("SY-PRAGMA", "#pragma warning disable without a rule ID", "#pragma warning disable")]
    [InlineData("SY-NOWARN", "A gated rule is listed in NoWarn or WarningsNotAsErrors", "<NoWarn>$(NoWarn);CA1707</NoWarn>")]
    [InlineData("SY-SEVERITY", "A config file lowers the severity of a gated rule", "dotnet_diagnostic.CA1861.severity = none")]
    [InlineData("SY-BUILDPROP", "A build property weakens the gate", "<TreatWarningsAsErrors>false</TreatWarningsAsErrors>")]
    [InlineData("SY-GENERATED", "generated_code = true on repository files", "generated_code = true")]
    [InlineData("SY-TIERROLE", "A project declares Sy11aTestTier but is neither a test project nor declared test support", "<Sy11aTestTier>small</Sy11aTestTier> in src/Foo/Foo.csproj to get the test rules")]
    [InlineData("SY-LAYOUT", "A test project is outside tests/, or a production project is inside it", "src/Foo.Tests/Foo.Tests.csproj next to src/Foo/Foo.csproj")]
    public void Table_HasTheRuleTextOfTheBrief(string id, string title, string not)
    {
        Assert.True(BypassRules.TryGet(id, out RuleInfo? rule));

        Assert.Equal(id, rule.Id);
        Assert.Equal(title, rule.Title);
        Assert.Equal(not, rule.Not);
        Assert.False(string.IsNullOrWhiteSpace(rule.Why));
        Assert.False(string.IsNullOrWhiteSpace(rule.Do));
        Assert.Null(rule.HelpUri);
    }

    [Theory]
    [InlineData("CA1031")]
    [InlineData("SY-BUILD")]
    public void Table_DoesNotKnowOtherIds(string id) => Assert.False(BypassRules.TryGet(id, out _));
}
