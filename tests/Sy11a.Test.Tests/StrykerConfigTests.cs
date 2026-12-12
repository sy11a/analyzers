using System.Text.Json;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

public sealed class StrykerConfigTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private JsonElement WriteAndParse(IReadOnlyList<string> patterns, TimeSpan additionalTimeout)
    {
        string path = _temp.Combine("stryker-config.json");
        StrykerConfig.Write(path, "Lib.csproj", patterns, additionalTimeout);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.Clone();
    }

    [Fact]
    public void Write_HasOneRootObject_NamedStrykerConfig()
    {
        JsonElement root = WriteAndParse(["**/A.cs"], TimeSpan.FromMinutes(1));

        JsonProperty only = Assert.Single(root.EnumerateObject());
        Assert.Equal("stryker-config", only.Name);
        Assert.Equal(JsonValueKind.Object, only.Value.ValueKind);
    }

    [Fact]
    public void Write_HoldsTheFixedSettings_AndTheCallersValues()
    {
        JsonElement config = WriteAndParse(["**/A.cs{0..5}", "**/B.cs"], TimeSpan.FromMinutes(5))
            .GetProperty("stryker-config");

        Assert.Equal(
            ["test-runner", "concurrency", "mutation-level", "project", "mutate", "reporters", "additional-timeout"],
            config.EnumerateObject().Select(p => p.Name),
            StringComparer.Ordinal);
        Assert.Equal("mtp", config.GetProperty("test-runner").GetString());
        Assert.Equal(1, config.GetProperty("concurrency").GetInt32());
        Assert.Equal("Standard", config.GetProperty("mutation-level").GetString());
        Assert.Equal("Lib.csproj", config.GetProperty("project").GetString());
        Assert.Equal(["**/A.cs{0..5}", "**/B.cs"], config.GetProperty("mutate").EnumerateArray().Select(e => e.GetString()), StringComparer.Ordinal);
        Assert.Equal(["json"], config.GetProperty("reporters").EnumerateArray().Select(e => e.GetString()), StringComparer.Ordinal);
        Assert.Equal(300_000, config.GetProperty("additional-timeout").GetInt64());
    }

    [Theory]
    [InlineData(1, 60_000)]
    [InlineData(15, 900_000)]
    public void Write_AdditionalTimeout_IsInMilliseconds(int minutes, long milliseconds)
    {
        JsonElement config = WriteAndParse(["**/A.cs"], TimeSpan.FromMinutes(minutes)).GetProperty("stryker-config");

        Assert.Equal(milliseconds, config.GetProperty("additional-timeout").GetInt64());
    }

    [Fact]
    public void Write_WithoutPatterns_OmitsTheMutateKey()
    {
        JsonElement config = WriteAndParse([], TimeSpan.FromMinutes(5)).GetProperty("stryker-config");

        Assert.Equal(
            ["test-runner", "concurrency", "mutation-level", "project", "reporters", "additional-timeout"],
            config.EnumerateObject().Select(p => p.Name),
            StringComparer.Ordinal);
        Assert.False(config.TryGetProperty("mutate", out _));
    }

    private string WriteWithLanguageVersion(string fileName, IReadOnlyList<string> patterns, string? languageVersion)
    {
        string path = _temp.Combine(fileName);
        StrykerConfig.Write(path, "Lib.csproj", patterns, TimeSpan.FromMinutes(5), languageVersion);
        return path;
    }

    private JsonElement WriteWithLanguageVersionAndParse(string? languageVersion)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(WriteWithLanguageVersion("stryker-config.json", ["**/A.cs"], languageVersion)));
        return document.RootElement.GetProperty("stryker-config").Clone();
    }

    // #1541: Stryker re-resolves a symbolic dialect against its own, older Roslyn, so every symbolic LangVersion is sent
    // as `preview` (case-insensitive, trimmed).
    [Theory]
    [InlineData("latest")]
    [InlineData("default")]
    [InlineData("latestmajor")]
    [InlineData("preview")]
    [InlineData("Latest")]
    [InlineData("LATESTMAJOR")]
    [InlineData("Default")]
    [InlineData("PREVIEW")]
    [InlineData("  latest  ")]
    [InlineData("\tLatestMajor\n")]
    public void Write_ASymbolicLanguageVersion_IsWrittenAsPreview(string languageVersion)
    {
        JsonElement config = WriteWithLanguageVersionAndParse(languageVersion);

        Assert.Equal("preview", config.GetProperty("language-version").GetString());
    }

    // Stryker accepts only its own enum names, so a numeric version is translated: `N`/`N.0` -> `CSharpN` (the major
    // wins), `7.1`..`7.3` -> `CSharp7_1`.., `ISO-2` -> `CSharp2`, a major of 15 or more -> `preview`; trimmed first.
    [Theory]
    [InlineData("13.0", "CSharp13")]
    [InlineData("12", "CSharp12")]
    [InlineData("9.0", "CSharp9")]
    [InlineData("  13.0  ", "CSharp13")]
    [InlineData("\t12.0\n", "CSharp12")]
    [InlineData("ISO-2", "CSharp2")]
    [InlineData("15.0", "preview")]
    [InlineData("15", "preview")]
    [InlineData("7.0", "CSharp7")]
    [InlineData("7.1", "CSharp7_1")]
    [InlineData("7.3", "CSharp7_3")]
    [InlineData("13.1", "CSharp13")]
    public void Write_AnExplicitLanguageVersion_IsTranslatedToStrykersEnumName(string languageVersion, string expected)
    {
        JsonElement config = WriteWithLanguageVersionAndParse(languageVersion);

        Assert.Equal(expected, config.GetProperty("language-version").GetString());
    }

    // A word that merely contains a symbolic one is not symbolic, and is not a version either: no key is written.
    [Theory]
    [InlineData("latest.1")]
    [InlineData("previewX")]
    [InlineData("latest major")]
    public void Write_ALanguageVersionThatOnlyContainsASymbolicWord_WritesNoKey(string languageVersion)
    {
        JsonElement config = WriteWithLanguageVersionAndParse(languageVersion);

        Assert.False(config.TryGetProperty("language-version", out _));
    }

    // Facts Stryker has no enum member for (ISO-1, major 1 or less) or that are not versions at all write no key.
    [Theory]
    [InlineData("ISO-1")]
    [InlineData("abc")]
    [InlineData("Experimental")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("-1")]
    public void Write_ALanguageVersionStrykerHasNoNameFor_WritesNoKey(string languageVersion)
    {
        JsonElement config = WriteWithLanguageVersionAndParse(languageVersion);

        Assert.False(config.TryGetProperty("language-version", out _));
        Assert.Equal(
            ["test-runner", "concurrency", "mutation-level", "project", "mutate", "reporters", "additional-timeout"],
            config.EnumerateObject().Select(p => p.Name),
            StringComparer.Ordinal);
    }

    [Fact]
    public void Write_ALanguageVersion_IsTheLastKeyOfTheConfig_AfterTheFixedSettings()
    {
        JsonElement config = WriteWithLanguageVersionAndParse("13.0");

        Assert.Equal(
            ["test-runner", "concurrency", "mutation-level", "project", "mutate", "reporters", "additional-timeout", "language-version"],
            config.EnumerateObject().Select(p => p.Name),
            StringComparer.Ordinal);
        Assert.Equal("CSharp13", config.GetProperty("language-version").GetString());
        Assert.Equal(300_000, config.GetProperty("additional-timeout").GetInt64());
    }

    [Fact]
    public void Write_ALanguageVersionWithoutPatterns_KeepsTheMutateKeyOmitted()
    {
        string path = WriteWithLanguageVersion("stryker-config.json", [], "latest");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement config = document.RootElement.GetProperty("stryker-config");

        Assert.Equal(
            ["test-runner", "concurrency", "mutation-level", "project", "reporters", "additional-timeout", "language-version"],
            config.EnumerateObject().Select(p => p.Name),
            StringComparer.Ordinal);
        Assert.Equal("preview", config.GetProperty("language-version").GetString());
    }

    // #1541: no resolved LangVersion writes no key at all; the file is byte-identical to the one written before the
    // parameter existed (the call that does not pass it).
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public void Write_ANullEmptyOrBlankLanguageVersion_WritesNoKey_AndTheSameBytesAsWithoutIt(string? languageVersion)
    {
        string without = _temp.Combine("without.json");
        StrykerConfig.Write(without, "Lib.csproj", ["**/A.cs"], TimeSpan.FromMinutes(5));

        string given = WriteWithLanguageVersion("given.json", ["**/A.cs"], languageVersion);

        Assert.Equal(File.ReadAllBytes(without), File.ReadAllBytes(given));
        Assert.DoesNotContain("language-version", File.ReadAllText(given), StringComparison.Ordinal);
    }

    [Fact]
    public void Write_ABlankLanguageVersionWithoutPatterns_WritesTheSameBytesAsWithoutIt()
    {
        string without = _temp.Combine("without.json");
        StrykerConfig.Write(without, "Lib.csproj", [], TimeSpan.FromMinutes(5));

        string given = WriteWithLanguageVersion("given.json", [], string.Empty);

        Assert.Equal(File.ReadAllBytes(without), File.ReadAllBytes(given));
    }

    [Fact]
    public void Write_RejectsAnEmptyProjectFileName()
    {
        _ = Assert.Throws<ArgumentException>(
            () => StrykerConfig.Write(_temp.Combine("c.json"), string.Empty, [], TimeSpan.FromMinutes(1)));
    }
}
