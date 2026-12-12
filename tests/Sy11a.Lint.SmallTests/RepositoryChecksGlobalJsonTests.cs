using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// How <see cref="RepositoryChecks.ScanAll"/> judges the content of the global.json nearest a project (SY-SDKPIN): an
/// sdk.paths other than exactly <c>["$host$"]</c>, a missing sdk.version, a version outside the audited band, a
/// rollForward that is no string and a rollForward outside disable, patch and latestPatch are reported, each at the
/// line of its key; everything else passes. The global.json is written to a temporary repository.
/// </summary>
public sealed class RepositoryChecksGlobalJsonTests : IDisposable
{
    private const string Suffix = "; pin the SDK the policy was audited against with rollForward latestPatch";
    private const string PathsMessage = "global.json sdk.paths overrides the host install; pin to [\"$host$\"] or remove the property" + Suffix;
    private const string NoVersionMessage = "global.json has no sdk.version" + Suffix;
    private const string NotAStringMessage = "global.json rollForward must be a string" + Suffix;

    private readonly TempDirectory _repo = new();

    public void Dispose() => _repo.Dispose();

    // The SY-SDKPIN findings of one project under src/App whose nearest global.json is the repository root's.
    private List<(string Message, string Path, int Line, int Column)> Scan(string globalJson)
    {
        _ = _repo.WriteFile("global.json", globalJson);
        CompiledProject project = new("App", "net10.0", "app.sarif", _repo.Combine("src", "App", "App.csproj"));
        CheckState state = new(_repo.Path, new TrustRoots(packagesRoot: string.Empty, netCoreRoot: string.Empty, sdkVersion: null),
            SelfPolicy: false, Tracked: TrackedFiles.Unavailable);

        return [.. RepositoryChecksFindings.Of(state, project, "SY-SDKPIN").OrderBy(f => f.Line)];
    }

    private static string Audited => AuditedSdk.Version;

    // The lines of a global.json, one key per line, so each finding's line names its key.
    private static string Lines(params string[] lines) => string.Join('\n', lines);

    // A global.json with the audited version at line 3 and one more sdk key at line 4, its value written raw.
    private static string WithAuditedVersionAnd(string key, string rawValue) =>
        Lines("{", "  \"sdk\": {", $"    \"version\": \"{Audited}\",", $"    \"{key}\": {rawValue}", "  }", "}");

    // ---- sdk.paths ----

    [Fact]
    public void SdkPathsOfExactlyTheHost_Passes() =>
        Assert.Empty(Scan($$"""{ "sdk": { "version": "{{Audited}}", "paths": ["$host$"] } }"""));

    [Theory]
    [InlineData("""[".dotnet"]""")]
    [InlineData("[]")]
    [InlineData("""["$host$", ".dotnet"]""")]
    [InlineData("""["$HOST$"]""")]
    [InlineData("[5]")]
    [InlineData("\"$host$\"")]
    public void AnyOtherSdkPaths_IsReportedAtItsLine(string paths) =>
        Assert.Equal([(PathsMessage, "global.json", 4, 1)], Scan(WithAuditedVersionAnd("paths", paths)));

    // The paths check comes first: a global.json that also lacks a version gets the paths finding alone.
    [Fact]
    public void ABadSdkPathsWithoutAVersion_IsOnlyThePathsFinding() =>
        Assert.Equal([(PathsMessage, "global.json", 1, 1)], Scan("""{ "sdk": { "paths": [".dotnet"] } }"""));

    // ---- sdk.version ----

    [Theory]
    [InlineData("""{ "sdk": { "rollForward": "latestPatch" } }""")]
    [InlineData("""{ "sdk": 5 }""")]
    [InlineData("[]")]
    [InlineData("""{ "tools": { "version": "1.0.0" } }""")]
    public void NoReadableSdkVersion_IsReportedAtLineOne(string text) =>
        Assert.Equal([(NoVersionMessage, "global.json", 1, 1)], Scan(text));

    // An empty or non-string version is no version; the finding sits at the version key's line.
    [Theory]
    [InlineData("\"\"")]
    [InlineData("10")]
    [InlineData("null")]
    public void AnEmptyOrNonStringVersion_IsReportedAtTheVersionLine(string version)
    {
        string text = Lines("{", "  \"sdk\": {", $"    \"version\": {version}", "  }", "}");

        Assert.Equal([(NoVersionMessage, "global.json", 3, 1)], Scan(text));
    }

    [Fact]
    public void AVersionInAnotherBand_NamesBothBandsAtTheVersionLine()
    {
        string text = Lines("{", "  \"sdk\": {", "    \"version\": \"9.0.100\",", "    \"rollForward\": \"latestPatch\"", "  }", "}");
        string auditedBand = Audited[..(Audited.LastIndexOf('.', StringComparison.Ordinal) + 2)];

        Assert.Equal(
            [($"global.json sdk.version is 9.0.100 (band 9.0.1); the audited band is {auditedBand} (from {Audited})" + Suffix, "global.json", 3, 1)],
            Scan(text));
    }

    // The band is the major, minor and first patch digit: another patch in the same band passes.
    [Fact]
    public void AVersionInTheAuditedBandWithAnotherPatch_Passes()
    {
        string band = Audited[..(Audited.LastIndexOf('.', StringComparison.Ordinal) + 2)];

        Assert.Empty(Scan($$"""{ "sdk": { "version": "{{band}}99", "rollForward": "latestPatch" } }"""));
    }

    // A version without a band (no major.minor.patch shape) is not compared with the audited band.
    [Fact]
    public void AVersionWithoutABand_IsNotComparedWithTheAuditedBand() =>
        Assert.Empty(Scan("""{ "sdk": { "version": "preview" } }"""));

    // ---- sdk.rollForward ----

    [Theory]
    [InlineData("5")]
    [InlineData("true")]
    [InlineData("""["latestPatch"]""")]
    [InlineData("""{ "value": "patch" }""")]
    public void ANonStringRollForward_IsReportedAtItsLine(string rollForward) =>
        Assert.Equal([(NotAStringMessage, "global.json", 4, 1)], Scan(WithAuditedVersionAnd("rollForward", rollForward)));

    // A JSON null, an empty string and a missing key all mean latestPatch.
    [Theory]
    [InlineData(", \"rollForward\": null")]
    [InlineData(", \"rollForward\": \"\"")]
    [InlineData("")]
    public void ANullEmptyOrMissingRollForward_Passes(string rollForward) =>
        Assert.Empty(Scan($$"""{ "sdk": { "version": "{{Audited}}"{{rollForward}} } }"""));

    [Theory]
    [InlineData("disable")]
    [InlineData("patch")]
    [InlineData("latestPatch")]
    [InlineData("LATESTPATCH")]
    [InlineData("Patch")]
    public void ARollForwardThatKeepsTheBand_Passes(string rollForward) =>
        Assert.Empty(Scan($$"""{ "sdk": { "version": "{{Audited}}", "rollForward": "{{rollForward}}" } }"""));

    // An unknown rollForward is a run-level finding without the pin suffix, at the rollForward key's line.
    [Theory]
    [InlineData("major")]
    [InlineData("latestFeature")]
    [InlineData("latestMajor")]
    public void AnUnknownRollForward_IsReportedAtItsLine(string rollForward)
    {
        string text = WithAuditedVersionAnd("rollForward", $"\"{rollForward}\"");

        Assert.Equal(
            [($"global.json rollForward is '{rollForward}'; allowed values for the audited policy are disable, patch, latestPatch", "global.json", 4, 1)],
            Scan(text));
    }

    // The value is neutralised, so a control character in it cannot break a report line.
    [Fact]
    public void AnUnknownRollForwardWithAControlCharacter_IsNeutralised()
    {
        (string Message, string Path, int Line, int Column) finding =
            Assert.Single(Scan($$"""{ "sdk": { "version": "{{Audited}}", "rollForward": "ma\njor" } }"""));

        Assert.StartsWith("global.json rollForward is 'ma", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', finding.Message);
    }
}
