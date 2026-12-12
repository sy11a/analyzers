using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Sy11a.Arch.Tests;

/// <summary>
/// Decision G7 (#683): an invariant about this repository's internals is a test here, not a gate rule. Every analyzer the gate
/// trusts by location is spelled in three places that must agree: the <c>PackageDownload</c> and the <c>_Sy11aTrustedPackage</c>
/// items of <c>src/Sy11a.Lint/Sy11a.Lint.csproj</c>, and the <c>PinnedDepth</c> entries of <c>PackageLocation</c>. The policy
/// packages that <c>Directory.Packages.props</c> pins take their version from there. A pin bump without its trust entry gives
/// consumers exit 2 (#665, #667), so the test fails in the pull request that bumps the pin. The sources are read as text: the
/// pin table is internal to Sy11a.Lint, and the project file and the props file are not types at all.
/// </summary>
public sealed partial class TrustListPinsTests
{
    private const string LintProject = "src/Sy11a.Lint/Sy11a.Lint.csproj";
    private const string PackageLocationSource = "src/Sy11a.Lint/Report/PackageLocation.cs";
    private const string CentralPins = "Directory.Packages.props";

    // Made-up pins of the props fixture of CentralVersions_TfmConditionedRows_TakesTheToolsPinAndSkipsTheNetStandardFloor.
    private const string FixtureRoslynToolsVersion = "9.1.0";
    private const string FixtureXunitVersion = "1.2.3";

    // `AnalyzerShape.PinnedDepth(<id>, <version>,` where each argument is a string literal or the name of a const of the file.
    [GeneratedRegex(@"AnalyzerShape\.PinnedDepth\(\s*(?<id>""[^""]+""|\w+)\s*,\s*(?<version>""[^""]+""|\w+)\s*,", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 2000)]
    private static partial Regex PinnedDepthCall { get; }

    [GeneratedRegex(@"const\s+string\s+(?<name>\w+)\s*=\s*""(?<value>[^""]+)""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 2000)]
    private static partial Regex StringConstant { get; }

    private static string Root => PackedTool.FindRepositoryRoot();

    private static XDocument Load(string relativePath) => XDocument.Load(Path.Combine(Root, relativePath));

    private static string Key(string id, string version) => id.ToUpperInvariant() + "/" + version;

    // Versions as the project file spells them: `[3.3.4];[3.11.0]`.
    private static IEnumerable<string> ExactVersions(string spelled)
        => spelled.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(version => version.Trim('[', ']'));

    private static string[] PackageDownloadKeys()
    {
        return
        [
        .. Load(LintProject).Descendants("PackageDownload")
            .SelectMany(item => ExactVersions((string)item.Attribute("Version")!)
                .Select(version => Key((string)item.Attribute("Include")!, version))),
        ];
    }

    private static string[] TrustedPackageKeys()
    {
        return
        [
        .. Load(LintProject).Descendants("_Sy11aTrustedPackage")
            .Select(item => Key(item.Element("PackageId")!.Value, item.Element("PackageVersion")!.Value)),
        ];
    }

    private static string[] TrustedPackageIncludeKeys()
    {
        return
        [
        .. Load(LintProject).Descendants("_Sy11aTrustedPackage")
            .Select(item => ((string)item.Attribute("Include")!).ToUpperInvariant()),
        ];
    }

    private static Dictionary<string, string> CentralVersions() => CentralVersions(Load(CentralPins));

    // The version each id resolves to for the tools (every TFM but the analyzers' netstandard2.0). An id may carry two rows
    // conditioned on the TFM: the analyzers' netstandard2.0 floor (`[5.0.0, )`) and the tools' exact pin; the floor row is skipped.
    private static Dictionary<string, string> CentralVersions(XDocument props)
    {
        return props.Descendants("PackageVersion")
            .Where(item => !IsNetStandardOnly((string?)item.Attribute("Condition")))
            .ToDictionary(item => ((string)item.Attribute("Include")!).ToUpperInvariant(), item => ((string)item.Attribute("Version")!).Trim('[', ']'), StringComparer.Ordinal);
    }

    private static bool IsNetStandardOnly(string? condition)
        => condition?.Replace(" ", string.Empty, StringComparison.Ordinal).Contains("=='netstandard2.0'", StringComparison.Ordinal) is true;

    // The (id, version) of each PinnedDepth entry, with the id upper-cased and the constants resolved.
    private static List<(string Id, string Version)> PinnedDepths()
    {
        string text = File.ReadAllText(Path.Combine(Root, PackageLocationSource));
        Dictionary<string, string> constants = StringConstant.Matches(text)
            .ToDictionary(match => match.Groups["name"].Value, match => match.Groups["value"].Value, StringComparer.Ordinal);
        return [.. PinnedDepthCall.Matches(text)
            .Select(match => (Resolve(match.Groups["id"].Value, constants).ToUpperInvariant(), Resolve(match.Groups["version"].Value, constants))),];
    }

    private static string Resolve(string argument, Dictionary<string, string> constants)
    {
        if (argument.StartsWith('"', StringComparison.Ordinal))
        {
            return argument.Trim('"');
        }

        Assert.True(constants.TryGetValue(argument, out string? value), $"{PackageLocationSource}: the PinnedDepth argument {argument} is neither a literal nor a const string of the file; extend this scan.");
        return value;
    }

    // What one list has and the other lacks, one message per key and side.
    internal static string[] Differences(string leftName, IEnumerable<string> left, string rightName, IEnumerable<string> right)
    {
        string[] leftKeys = [.. left];
        string[] rightKeys = [.. right];
        return
        [
        .. leftKeys.Except(rightKeys, StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(key => $"{key} is in {leftName} but not in {rightName}"),
        .. rightKeys.Except(leftKeys, StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(key => $"{key} is in {rightName} but not in {leftName}"),
        ];
    }

    private static void AssertNoDifferences(string[] differences)
        => Assert.True(differences is [], string.Join("; ", differences));

    [Fact]
    public void EveryPackageDownload_IsATrustedPackageAndEveryTrustedPackageIsDownloaded()
    {
        string[] downloads = PackageDownloadKeys();

        Assert.NotEmpty(downloads);
        AssertNoDifferences(Differences("PackageDownload", downloads, "_Sy11aTrustedPackage", TrustedPackageKeys()));
    }

    [Fact]
    public void EveryTrustedPackage_HasAnIncludeThatSpellsItsIdAndVersion()
        => AssertNoDifferences(Differences("the Include of _Sy11aTrustedPackage", TrustedPackageIncludeKeys(), "its PackageId and PackageVersion", TrustedPackageKeys()));

    [Fact]
    public void EveryLocationTrustedPin_IsATrustedPackageAndEveryTrustedPackageIsPinned()
    {
        Dictionary<string, string> central = CentralVersions();
        string[] locationPins = [.. PinnedDepths().Where(pin => !central.ContainsKey(pin.Id)).Select(pin => Key(pin.Id, pin.Version))];

        Assert.NotEmpty(locationPins);
        AssertNoDifferences(Differences("the PinnedDepth entries of PackageLocation", locationPins, "_Sy11aTrustedPackage", TrustedPackageKeys()));
    }

    [Fact]
    public void EveryPolicyPin_AgreesWithTheVersionOfDirectoryPackagesProps()
    {
        Dictionary<string, string> central = CentralVersions();
        List<(string Id, string Version)> policyPins = [.. PinnedDepths().Where(pin => central.ContainsKey(pin.Id))];

        Assert.NotEmpty(policyPins);
        AssertNoDifferences(Differences(
            "the PinnedDepth entries of PackageLocation",
            policyPins.Select(pin => Key(pin.Id, pin.Version)),
            CentralPins,
            policyPins.Select(pin => Key(pin.Id, central[pin.Id]))));
    }

    [Fact]
    public void CentralVersions_TfmConditionedRows_TakesTheToolsPinAndSkipsTheNetStandardFloor()
    {
        XDocument props = XDocument.Parse(
            $$"""
            <Project>
              <ItemGroup>
                <PackageVersion Include="Microsoft.CodeAnalysis.CSharp" Version="[5.0.0, )" Condition="'$(TargetFramework)' == 'netstandard2.0'" />
                <PackageVersion Include="Microsoft.CodeAnalysis.CSharp" Version="[{{FixtureRoslynToolsVersion}}]" Condition="'$(TargetFramework)' != 'netstandard2.0'" />
                <PackageVersion Include="xunit.v3" Version="[{{FixtureXunitVersion}}]" />
              </ItemGroup>
            </Project>
            """);

        Dictionary<string, string> central = CentralVersions(props);

        Assert.Equal(FixtureRoslynToolsVersion, central["MICROSOFT.CODEANALYSIS.CSHARP"]);
        Assert.Equal(FixtureXunitVersion, central["XUNIT.V3"]);
        Assert.Equal(2, central.Count);
    }

    [Fact]
    public void Differences_AKeyOnOneSideOnly_NamesTheKeyAndTheSide()
    {
        string[] differences = Differences("left", ["A/1", "B/1"], "right", ["B/1", "C/2"]);

        Assert.Equal<string>(["A/1 is in left but not in right", "C/2 is in right but not in left"], differences, StringComparer.Ordinal);
    }

    [Fact]
    public void Differences_EqualLists_IsEmpty()
        => Assert.Empty(Differences("left", ["A/1", "B/1"], "right", ["B/1", "A/1"]));

    [Fact]
    public void ExactVersions_SplitsTheSpelledListAndStripsTheBrackets()
        => Assert.Equal<string>(["3.3.4", "3.11.0"], ExactVersions("[3.3.4];[3.11.0]"), StringComparer.Ordinal);
}
