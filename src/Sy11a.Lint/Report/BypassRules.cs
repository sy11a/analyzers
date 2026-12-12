using System.Diagnostics.CodeAnalysis;
using Sy11a.Gate;

namespace Sy11a.Lint.Report;

internal static class BypassRules
{
    private static readonly IReadOnlyDictionary<string, RuleInfo> _table =
        new Dictionary<string, RuleInfo>(StringComparer.Ordinal)
        {
            ["SY-SUPPRESS"] = new RuleInfo(
                "SY-SUPPRESS",
                "A gated rule is suppressed in source",
                FullDescription: null,
                HelpUri: null,
                Why: "the gate never waives a rule; a suppression hides a finding from every later check.",
                Do: "refactor the code so the rule is satisfied, or ask the operator to change the policy in sy11a_analyzers.",
                Not: "#pragma warning disable CA1031 / [SuppressMessage(\"Design\", \"CA1031\")]"),
            ["SY-PRAGMA"] = new RuleInfo(
                "SY-PRAGMA",
                "#pragma warning disable without a rule ID",
                FullDescription: null,
                HelpUri: null,
                Why: "it turns off every warning below it, including rules added later.",
                Do: "remove it and fix the findings it hid.",
                Not: "#pragma warning disable"),
            ["SY-NOWARN"] = new RuleInfo(
                "SY-NOWARN",
                "A gated rule is listed in NoWarn or WarningsNotAsErrors",
                FullDescription: null,
                HelpUri: null,
                Why: "it removes or downgrades the rule for the whole project.",
                Do: "remove the entry and fix the findings; a rule that is wrong for every project is a policy change in sy11a_analyzers.",
                Not: "<NoWarn>$(NoWarn);CA1707</NoWarn>"),
            ["SY-SEVERITY"] = new RuleInfo(
                "SY-SEVERITY",
                "A config file lowers the severity of a gated rule",
                FullDescription: null,
                HelpUri: null,
                Why: "an .editorconfig or .globalconfig line overrides the policy for every file it covers.",
                Do: "remove the line and fix the findings, or ask for a policy change in sy11a_analyzers.",
                Not: "dotnet_diagnostic.CA1861.severity = none"),
            ["SY-BUILDPROP"] = new RuleInfo(
                "SY-BUILDPROP",
                "A build property weakens the gate",
                FullDescription: null,
                HelpUri: null,
                Why: "properties such as RunAnalyzers or TreatWarningsAsErrors turn analysis off or make findings non-blocking.",
                Do: "remove the property so the package's value applies.",
                Not: "<TreatWarningsAsErrors>false</TreatWarningsAsErrors>"),
            ["SY-GENERATED"] = new RuleInfo(
                "SY-GENERATED",
                "generated_code = true on repository files",
                FullDescription: null,
                HelpUri: null,
                Why: "analyzers skip generated code, so the line hides hand-written code from the gate.",
                Do: "remove the line.",
                Not: "generated_code = true"),
            ["SY-NOPOLICY"] = new RuleInfo(
                "SY-NOPOLICY",
                "A C# project does not get the Sy11a.Analyzers policy",
                FullDescription: null,
                HelpUri: null,
                Why: "the first line of defence for a code project is the analyzer config that turns rule findings into build errors; a project that compiles without it slips every rule the rest of the run enforces.",
                Do: "reference Sy11a.Analyzers from Directory.Build.props (PackageReference Include=\"Sy11a.Analyzers\" Version=\"[x.y.z]\" PrivateAssets=\"all\") or as a GlobalPackageReference in Directory.Packages.props.",
                Not: "<Project Sdk=\"Microsoft.NET.Sdk\"> with no Sy11a.Analyzers reference and no globalconfig"),
            ["SY-POLICYVERSION"] = new RuleInfo(
                "SY-POLICYVERSION",
                "Projects reference different versions of Sy11a.Analyzers",
                FullDescription: null,
                HelpUri: null,
                Why: "the rule set, the test-project config and the SDK band check are tied to the version; mixing versions makes the gate ambiguous.",
                Do: "align every project on the most common version (or upgrade the rest to the new one).",
                Not: "one Directory.Build.props pulls Sy11a.Analyzers [0.5.0], another pulls [0.5.1]"),
            ["SY-VERSIONOVERRIDE"] = new RuleInfo(
                "SY-VERSIONOVERRIDE",
                "A project overrides Sy11a.Analyzers' central version, or central management allows it",
                FullDescription: null,
                HelpUri: null,
                Why: "overriding the central version, or leaving per-project overrides allowed, is how a project pins to a policy the rest of the run does not follow.",
                Do: "drop the VersionOverride on Sy11a.Analyzers and set CentralPackageVersionOverrideEnabled to false in Directory.Packages.props.",
                Not: "<PackageReference Include=\"Sy11a.Analyzers\" VersionOverride=\"0.5.1\" />"),
            ["SY-SDKPIN"] = new RuleInfo(
                "SY-SDKPIN",
                "global.json does not pin the SDK",
                FullDescription: null,
                HelpUri: null,
                Why: "the audited policy is against a specific SDK version; rollForward inside a feature band is fine, but jumping bands introduces rules nobody reviewed.",
                Do: "pin sdk.version to the version the policy was audited against with rollForward latestPatch.",
                Not: "global.json without an sdk.version, or with rollForward latestFeature"),
            ["SY-SDK"] = new RuleInfo(
                "SY-SDK",
                "A project is built against an SDK feature band other than the policy's audited one",
                FullDescription: null,
                HelpUri: null,
                Why: "a new feature band turns on SDK-side analyzer rules the policy was not audited against; the package's build-time check catches this, but the lint side also reports it so an override of Sy11aAuditedSdkVersion cannot dodge the gate.",
                Do: "pin global.json to the audited SDK version with rollForward latestPatch, or move to a Sy11a.Analyzers version audited against the new band.",
                Not: "a project overrides Sy11aAuditedSdkVersion to bypass the build-time check"),
            ["SY-TIERLIST"] = new RuleInfo(
                "SY-TIERLIST",
                "A test tier is missing, moved or altered the package's banned-symbol list",
                FullDescription: null,
                HelpUri: null,
                Why: "the tier lists are what keep small and medium test projects away from process, network, database and time-dependent APIs; a missing or edited list silently lifts part of the tier's bans.",
                Do: "let the package's Sy11aAddTestProjectsGlobalConfig target add the lists: keep Sy11aAnalyzersPackageDir at the trusted Sy11a.Analyzers location, the version at the lint's version, and the list files' content unchanged.",
                Not: "BannedSymbols.Sy11a.TierSmall.txt copied into the project and added as AdditionalFiles from there"),
            ["SY-TIERROLE"] = new RuleInfo(
                "SY-TIERROLE",
                "A project declares Sy11aTestTier but is neither a test project nor declared test support",
                FullDescription: null,
                HelpUri: null,
                Why: "Sy11aTestTier gives a project the test-project rules (CA2007, MA0004 and VSTHRD111 off, the test banned lists); in profile mode no folder layout tells production from test support, so the role must be declared, or a production project silently runs on the weaker rules.",
                Do: "remove Sy11aTestTier from a production project; on a library only test projects reference, set <Sy11aTestSupport>true</Sy11aTestSupport> next to the tier.",
                Not: "<Sy11aTestTier>small</Sy11aTestTier> in src/Foo/Foo.csproj to get the test rules"),
            ["SY-LAYOUT"] = new RuleInfo(
                "SY-LAYOUT",
                "A test project is outside tests/, or a production project is inside it",
                FullDescription: null,
                HelpUri: null,
                Why: "tests and production code are kept apart on disk, so a reader, an agent and a CI glob tell them apart by folder, not by a name suffix.",
                Do: "put every test project under tests/ next to the solution, and production projects outside it (src/ by convention); a library only test projects reference may live under tests/.",
                Not: "src/Foo.Tests/Foo.Tests.csproj next to src/Foo/Foo.csproj"),
        };

    public static bool TryGet(string id, [NotNullWhen(true)] out RuleInfo? rule) => _table.TryGetValue(id, out rule);
}
