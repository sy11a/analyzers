namespace Sy11a.Gate.Tests;

public sealed class ProfileOptionsTests
{
    private const string Braces = /*lang=json,strict*/ """{"key":"csharp_prefer_braces","family":"braces","values":["true","false"],"reason":"house variant: braces"}""";

    private const string VarElsewhere = /*lang=json,strict*/ """{"key":"csharp_style_var_elsewhere","family":"var-vs-explicit","values":["true","false"],"reason":"house variant: var"}""";

    public static TheoryData<string, string> Refusals()
    {
        return new()
        {
            { Doc(VarElsewhere, Braces), "keys must strictly increase" },
            { Doc(Braces, Braces), "keys must strictly increase" },
            { Doc(Braces, "42"), "Profile options entry 1 must be a JSON object" },
            { Doc(Entry("csharp_prefer_braces", "Var_Explicit")), "key 'family' must be kebab-case" },
            { Doc(Entry("csharp_prefer_braces", "var--explicit")), "key 'family' must be kebab-case" },
            { Doc(Entry("csharp_prefer_braces", "braces", "[]")), "key 'values' must be a non-empty array" },
            { Doc(Entry("csharp_prefer_braces", "braces", "\"true\"")), "key 'values' must be a non-empty array" },
            { Doc(Entry("csharp_prefer_braces", "braces", """["true",""]""")), "values[1] must be a non-empty string" },
            { Doc(Entry("csharp_prefer_braces", "braces", """["true",1]""")), "values[1] must be a non-empty string" },
            { Doc(Entry("csharp_prefer_braces", "braces", """["true","true"]""")), "values[1] ('true') is a duplicate" },
            { Doc(Entry("dotnet_diagnostic.ca1000.severity")), "must not start with 'dotnet_diagnostic.'" },
            { Doc(Entry("dotnet_analyzer_diagnostic.severity")), "must not start with 'dotnet_analyzer_diagnostic.'" },
            { Doc(Entry("is_global")), "must not start with 'is_global'" },
            { Doc(Entry("global_level")), "must not start with 'global_level'" },
            { Doc(Entry("Csharp_prefer_braces")), "must match [a-z0-9_.]+" },
            { Doc(Entry("csharp prefer braces")), "must match [a-z0-9_.]+" },
            { Doc(Entry(string.Empty)), "key 'key' must be a non-empty string" },
            { Doc("""{"key":"csharp_prefer_braces","family":"braces","values":["true"],"reason":""}"""), "key 'reason' must be a non-empty string" },
            { Doc("""{"key":"csharp_prefer_braces","family":"braces","values":["true"]}"""), "key 'reason' is missing" },
            { Doc("""{"key":"csharp_prefer_braces","family":"braces","values":["true"],"reason":"r","note":"x"}"""), "unknown key 'note'" },
            { Doc("""{"key":"csharp_prefer_braces","key":"csharp_prefer_braces","family":"braces","values":["true"],"reason":"r"}"""), "key 'key' appears more than once" },
            { "{ not json", "is not valid JSON" },
            { "{}", "root must be an array" },
        };
    }

    [Fact]
    public void Parse_AValidDocument_KeepsTheEntriesInFileOrder()
    {
        ProfileOptions options = ProfileOptions.Parse(Doc(Braces, VarElsewhere));

        Assert.Equal(["csharp_prefer_braces", "csharp_style_var_elsewhere"], options.Entries.Select(e => e.Key), StringComparer.Ordinal);
        ProfileOptionEntry entry = options.Entries[1];
        Assert.Equal("var-vs-explicit", entry.Family);
        Assert.Equal(["true", "false"], entry.Values);
        Assert.Equal("house variant: var", entry.Reason);
    }

    [Fact]
    public void TryGet_AListedKey_GivesItsEntry_AndAnUnlistedOrDifferentlyCasedKeyDoesNot()
    {
        ProfileOptions options = ProfileOptions.Parse(Doc(Braces, VarElsewhere));

        Assert.True(options.TryGet("csharp_prefer_braces", out ProfileOptionEntry? entry));
        Assert.Equal("braces", entry.Family);
        Assert.False(options.TryGet("CSHARP_PREFER_BRACES", out _));
        Assert.False(options.TryGet("dotnet_style_qualification_for_field", out _));
    }

    [Theory]
    [InlineData("csharp_prefer_braces", "true", true)]
    [InlineData("csharp_prefer_braces", "false", true)]
    [InlineData("csharp_prefer_braces", "TRUE", false)]
    [InlineData("csharp_prefer_braces", "true:warning", false)]
    [InlineData("csharp_prefer_braces", "", false)]
    [InlineData("dotnet_style_qualification_for_field", "true", false)]
    public void Allows_OnlyAListedValueOfAListedKey(string key, string value, bool expected) =>
        Assert.Equal(expected, ProfileOptions.Parse(Doc(Braces, VarElsewhere)).Allows(key, value));

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Parse_AnInvalidDocument_Throws(string json, string detail)
    {
        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => ProfileOptions.Parse(json));

        Assert.Contains(detail, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_AnEmptyArray_HasNoEntries() => Assert.Empty(ProfileOptions.Parse("[]").Entries);

    [Fact]
    public void Parse_Null_Throws() => _ = Assert.Throws<ArgumentNullException>(() => ProfileOptions.Parse(null!));

    [Fact]
    public void Embedded_LoadsThePackagePolicyFileOnce()
    {
        ProfileOptions embedded = ProfileOptions.Embedded;

        Assert.NotEmpty(embedded.Entries);
        Assert.Same(embedded, ProfileOptions.Embedded);
        Assert.True(embedded.TryGet("csharp_style_var_elsewhere", out ProfileOptionEntry? entry));
        Assert.Equal("var-vs-explicit", entry.Family);
        Assert.True(embedded.Allows("csharp_style_var_elsewhere", "true"));
    }

    private static string Entry(string key, string family = "braces", string values = """["true"]""") =>
        "{\"key\":\"" + key + "\",\"family\":\"" + family + "\",\"values\":" + values + ",\"reason\":\"r\"}";

    private static string Doc(params string[] entries) => "[" + string.Join(',', entries) + "]";
}
