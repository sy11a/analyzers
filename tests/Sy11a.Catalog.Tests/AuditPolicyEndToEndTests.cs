using System.Globalization;
using System.Text.Json;

namespace Sy11a.Catalog.Tests;

[Trait("Category", "EndToEnd")]
public sealed class AuditPolicyEndToEndTests(AuditPolicyFixture fixture) : IClassFixture<AuditPolicyFixture>
{
    private JsonElement Root
    {
        get
        {
            Assert.True(fixture.ExitCode is 0, string.Create(CultureInfo.InvariantCulture, $"exit {fixture.ExitCode}{Environment.NewLine}{fixture.Output}"));
            return fixture.Audit.RootElement;
        }
    }

    private int Hits(string id)
    {
        return Root.GetProperty("rules").EnumerateArray().Single(r => r.GetProperty("id").GetString() == id)
            .GetProperty("hits").GetInt32();
    }

    [Fact]
    public void Policy_mode_is_recorded()
    {
        Assert.Equal("policy", Root.GetProperty("mode").GetString());
        Assert.All(
            Root.GetProperty("repositories").EnumerateArray(),
            r => Assert.Equal("ok", r.GetProperty("status").GetString()));
    }

    [Fact]
    public void Rule_the_policy_sets_to_none_does_not_fire_while_its_counterpart_does()
    {
        Assert.True(Hits("IDE0008") >= 1);
        Assert.Equal(0, Hits("IDE0007"));
    }

    [Fact]
    public void Test_project_globalconfig_silences_CA1707_in_an_xunit_v3_project() => Assert.Equal(0, Hits("CA1707"));
}
