namespace Sy11a.Gate.Tests;

public sealed class ProfileManifestTests
{
    public static TheoryData<string, string> Refusals()
    {
        return new()
        {
            { """{"schemaVersion":2,"policyVersion":"0.26.0"}""", "schemaVersion must be 1, but was 2" },
            { """{"schemaVersion":0,"policyVersion":"0.26.0"}""", "schemaVersion must be 1, but was 0" },
            { """{"schemaVersion":1.0,"policyVersion":"0.26.0"}""", "must be the integer 1" },
            { """{"schemaVersion":"1","policyVersion":"0.26.0"}""", "must be the number 1" },
            { """{"policyVersion":"0.26.0"}""", "key 'schemaVersion' is missing" },
            { """{"schemaVersion":1}""", "key 'policyVersion' is missing" },
            { """{"schemaVersion":1,"policyVersion":"0.26.0","extra":true}""", "unknown key 'extra'" },
            { """{"schemaVersion":1,"schemaVersion":1,"policyVersion":"0.26.0"}""", "key 'schemaVersion' appears more than once" },
            { """{"schemaVersion":1,"policyVersion":"0.026.0"}""", "'0.026.0' is not" },
            { """{"schemaVersion":1,"policyVersion":"00.26.0"}""", "'00.26.0' is not" },
            { """{"schemaVersion":1,"policyVersion":"0.26.01"}""", "'0.26.01' is not" },
            { """{"schemaVersion":1,"policyVersion":"0.26"}""", "has 2 part(s)" },
            { """{"schemaVersion":1,"policyVersion":"0.26.0.1"}""", "has 4 part(s)" },
            { """{"schemaVersion":1,"policyVersion":"v0.26.0"}""", "'v0.26.0' is not" },
            { """{"schemaVersion":1,"policyVersion":"0.26.0-beta"}""", "'0.26.0-beta' is not" },
            { """{"schemaVersion":1,"policyVersion":"0.26.0+meta"}""", "'0.26.0+meta' is not" },
            { """{"schemaVersion":1,"policyVersion":"0.-26.0"}""", "'0.-26.0' is not" },
            { """{"schemaVersion":1,"policyVersion":" 0.26.0"}""", "' 0.26.0' is not" },
            { """{"schemaVersion":1,"policyVersion":"0..0"}""", "'0..0' is not" },
            { """{"schemaVersion":1,"policyVersion":""}""", "must be a string 'x.y.z'" },
            { """{"schemaVersion":1,"policyVersion":26}""", "must be a string 'x.y.z'" },
            { """[{"schemaVersion":1,"policyVersion":"0.26.0"}]""", "root must be an object" },
            { "{ not json", "is not valid JSON" },
        };
    }

    [Theory]
    [InlineData("0.26.0")]
    [InlineData("0.0.0")]
    [InlineData("10.20.30")]
    public void Parse_AValidManifest_GivesTheSchemaAndThePolicyVersion(string version)
    {
        ProfileManifest manifest = ProfileManifest.Parse("{\"policyVersion\":\"" + version + "\",\"schemaVersion\":1}");

        Assert.Equal(new ProfileManifest(SchemaVersion: 1, version), manifest);
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Parse_AnInvalidManifest_Throws(string json, string detail)
    {
        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => ProfileManifest.Parse(json));

        Assert.Contains(detail, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_Null_Throws() => _ = Assert.Throws<ArgumentNullException>(() => ProfileManifest.Parse(null!));

    [Theory]
    [InlineData(ProfileManifestVersion.MinimumPolicyVersion, ProfileManifestVersion.MinimumPolicyVersion)]
    [InlineData(ProfileManifestVersion.MinimumPolicyVersion, "99.0.0")]
    [InlineData("90.0.0", "90.0.0")]
    [InlineData("90.0.0", "90.0.0-dev.3+abc")]
    [InlineData("90.0.0", "90.0.0+meta")]
    [InlineData("90.0.0", "90.0.0-dev")]
    [InlineData("90.0.0", "90.0.1-dev")]
    public void Refusal_IsNull_InsideTheMinimumAndTheEngineBounds(string policyVersion, string engineVersion) =>
        Assert.Null(ProfileManifestVersion.Refusal(Manifest(policyVersion), engineVersion));

    [Theory]
    [InlineData("0.25.99")]
    [InlineData("0.0.0")]
    public void Refusal_AnOlderPolicyThanTheMinimum_SaysRegenerate(string policyVersion)
    {
        string? refusal = ProfileManifestVersion.Refusal(Manifest(policyVersion), "99.0.0");

        Assert.NotNull(refusal);
        Assert.Contains("older than the minimum " + ProfileManifestVersion.MinimumPolicyVersion, refusal, StringComparison.Ordinal);
        Assert.Contains("regenerate the profile from a census", refusal, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("90.0.1", "90.0.0")]
    [InlineData("90.1.0", "90.0.9")]
    [InlineData("91.0.0", "90.99.99")]
    [InlineData("90.0.1", "90.0.0-dev.3+abc")]
    public void Refusal_ANewerPolicyThanTheEngine_SaysUpdateTheTool(string policyVersion, string engineVersion)
    {
        string? refusal = ProfileManifestVersion.Refusal(Manifest(policyVersion), engineVersion);

        Assert.NotNull(refusal);
        Assert.Contains("is newer than the engine " + engineVersion, refusal, StringComparison.Ordinal);
        Assert.Contains("update sy11a-lint", refusal, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("abc")]
    [InlineData("")]
    public void Refusal_AMalformedEngineVersion_Throws(string engineVersion) =>
        _ = Assert.Throws<InvalidDataException>(() => ProfileManifestVersion.Refusal(Manifest("90.0.0"), engineVersion));

    private static ProfileManifest Manifest(string policyVersion) =>
        ProfileManifest.Parse("{\"schemaVersion\":1,\"policyVersion\":\"" + policyVersion + "\"}");
}
