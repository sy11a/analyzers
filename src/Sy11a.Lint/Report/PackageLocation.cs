using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// One place that knows where the package lives and what its files look like. Trust roots
// (packages folder and .NET install) come from the lint side; never from values a project
// recorded. Per M4 review 2 should-fix 3, every trust check resolves symlinks on the
// candidate path and on the root before comparison, and refuses any resolved path that
// lands under the repository root. Per blocker 2, only the Sy11a.Analyzers version the
// lint was built against is trusted, and only with matching content hashes; no table of
// older versions. Per should-fix 7, the expected Sy11a.Analyzers version is the
// <Version> from src/Sy11a.Analyzers/Sy11a.Analyzers.csproj, embedded at lint build time
// as Sy11aPackageVersion.
internal static partial class PackageLocation
{
    private const string PackageName = "Sy11a.Analyzers";
    private const string MainConfigName = "Sy11a.Analyzers.globalconfig";
    private const string TestProjectsConfigName = "Sy11a.Analyzers.TestProjects.globalconfig";
    private const string SuppressorDllName = "Sy11a.Analyzers.Suppressors.dll";
    private const string TestGateDllName = "Sy11a.Analyzers.TestGate.dll";
    private const string PolicyDllName = "Sy11a.Analyzers.Policy.dll";
    private const string ArchitectureDllName = "Sy11a.Analyzers.Architecture.dll";
    private const string MetricsDllName = "Sy11a.Metrics.dll";
    private const string YamlDotNetDllName = "YamlDotNet.dll";
    private const string InTreeBuildTransitive = "src/Sy11a.Analyzers/buildTransitive";

    // The in-tree project folders whose bin/obj output is one of the package's own
    // analyzer dlls under --self-policy (the same projects Directory.Build.props loads
    // the dlls from in this repository's own build).
    private const string InTreeSuppressorsProject = "src/Sy11a.Analyzers.Suppressors";
    private const string InTreeTestGateProject = "src/Sy11a.Analyzers.TestGate";
    private const string InTreePolicyProject = "src/Sy11a.Analyzers.Policy";
    private const string InTreeArchitectureProject = "src/Sy11a.Analyzers.Architecture";
    private const string InTreeMetricsProject = "src/Sy11a.Metrics";

    // The package's own banned-symbol lists, packed into buildTransitive next to the
    // globalconfigs. TierMedium rides the small and medium tiers, TierSmall the small
    // tier, TestProjects every test project (R-022, R-027).
    internal const string TierMediumListName = "BannedSymbols.Sy11a.TierMedium.txt";
    internal const string TierSmallListName = "BannedSymbols.Sy11a.TierSmall.txt";
    internal const string TestProjectsListName = "BannedSymbols.Sy11a.TestProjects.txt";

    // The list of bans for production projects only (#1118): the package's targets add
    // it to every project that is not a test project, not a test-support project and
    // has no tier, so the lint requires it from exactly those projects.
    internal const string ProductionListName = "BannedSymbols.Production.txt";

    // Band segment under <id>/<v>/analyzers/dotnet/<band>/: the package's per-language
    // analysis DLL subfolder. Per M4 review 2, the band must match this regex exactly
    // (roslyn 3.8, roslyn 4.7, etc.). Source-generated so the lint's own analyzers are
    // happy (MA0110).
    [GeneratedRegex(@"^roslyn\d+\.\d+$", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex BandRegex { get; }

    // The analyzer packages the gate pins by location, with the exact versions
    // Directory.Packages.props pins (#1119). The PinnedDepth entries below take
    // these constants, so a pinned version is spelled once in production, and a
    // test reads the same value instead of spelling it (the test projects reach
    // these constants through InternalsVisibleTo; the public surface is
    // unchanged).
    internal const string MeziantouAnalyzerPackageId = "meziantou.analyzer";
    internal const string MeziantouAnalyzerVersion = "3.0.340";
    internal const string RoslynatorAnalyzersPackageId = "roslynator.analyzers";
    internal const string RoslynatorAnalyzersVersion = "5.0.1";
    internal const string VsThreadingAnalyzersPackageId = "microsoft.visualstudio.threading.analyzers";
    internal const string VsThreadingAnalyzersVersion = "18.12.1";
    internal const string BannedApiAnalyzersPackageId = "microsoft.codeanalysis.bannedapianalyzers";
    internal const string BannedApiAnalyzersVersion = "5.6.0";

    // Per M4 review 2: each entry pins a package id, the version (or null for the
    // EmbeddedVersionOnly case where the version comes from AuditedSdk.PackageVersion),
    // the exact depth under the packages root, and a per-segment validator. The general
    // list (per the brief) requires the <id>/<v>/analyzers/dotnet/... shape; packages
    // with a different shape (microsoft.visualstudio.threading.analyzers) are pinned.
    //
    // Each pin/general entry has a one-line comment naming why it is here (the
    // transitive dependency or the trust policy that put it on disk). A consumer that
    // loads another version of these packages, or a side file alongside the analyzers
    // dll, gets its allowlisted suppressions refused.
    // Pin approvals: the exact transitive pins microsoft.codeanalysis.analyzers
    // 3.3.4/3.11.0 and humanizer.core 3.0.10 (M4), modelcontextprotocol.core 2.1.0
    // (2026-10-10), microsoft.net.illink.tasks 8.0.26 (2026-10-21; 10.0.6 from
    // the same approval dropped 2026-11-20, #1328),
    // microsoft.net.illink.tasks 10.0.12/10.0.13 (2026-10-28, #1012),
    // microsoft.net.illink.tasks 8.0.34/10.0.15/11.0.0 (2026-11-19, #1317),
    // awssdk.s3 4.0.25.3 and awssdk.bedrockruntime 4.0.100.5 (2026-10-22),
    // opencvsharp4 4.13.0.20260627 (2026-10-23);
    // targeting packs demoted (#472, 2026-10-19).
    // The policy packages are pinned by Directory.Packages.props; xunit.analyzers is
    // pinned to exact versions (2026-10-11); 2.0.0 and 2.1.0 were retired with
    // #1280 once no consumer was below xunit.v3 4.0.2.
    private static readonly IReadOnlyList<AnalyzerShape> _trustedAnalyzerShapes =
    [
        // microsoft.codeanalysis.analyzers 3.3.4 - transitive of Microsoft.CodeAnalysis.* 3.x
        // in Sy11a.Analyzers.Suppressors (the assembly that hosts the in-tree
        // SYS0001/SYS0002/SYS0003/SYS0004/SYS0005/SYS0006 suppressors). Analyzers ship in analyzers/dotnet/{cs,vb}/...
        AnalyzerShape.PinnedDepth("microsoft.codeanalysis.analyzers", "3.3.4", 6,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "cs|vb",
                5 => "Microsoft.CodeAnalysis.Analyzers.dll,Microsoft.CodeAnalysis.CSharp.Analyzers.dll,Microsoft.CodeAnalysis.VisualBasic.Analyzers.dll",
                _ => string.Empty,
            }),

        // microsoft.codeanalysis.analyzers 3.11.0 - transitive of Microsoft.CodeAnalysis.* 3.x
        // in Sy11a.Catalog and Sy11a.Catalog.Tests. Same shape.
        AnalyzerShape.PinnedDepth("microsoft.codeanalysis.analyzers", "3.11.0", 6,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "cs|vb",
                5 => "Microsoft.CodeAnalysis.Analyzers.dll,Microsoft.CodeAnalysis.CSharp.Analyzers.dll,Microsoft.CodeAnalysis.VisualBasic.Analyzers.dll",
                _ => string.Empty,
            }),

        // humanizer.core 3.0.10 - transitive in Sy11a.Lint.Tests. Analyzers ship in
        // analyzers/dotnet/<band>/cs/...
        AnalyzerShape.PinnedDepth("humanizer.core", "3.0.10", 7,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "<band>",     // matches ^roslyn\d+\.\d+$
                5 => "cs",
                6 => "Humanizer.Analyzers.dll",
                _ => string.Empty,
            }),

        // modelcontextprotocol.core 2.1.0 - transitive in a consumer's test project.
        // The package carries only the nuget.org repository signature (no author
        // signature), so the Microsoft-signature trust does not cover it, and every
        // allowlisted suppression in that project was refused. Operator-approved
        // 2026-10-10. Shape: analyzers/dotnet/cs/<dll>, depth 6.
        AnalyzerShape.PinnedDepth("modelcontextprotocol.core", "2.1.0", 6,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "cs",
                5 => "ModelContextProtocol.Analyzers.dll",
                _ => string.Empty,
            }),

        // modelcontextprotocol.core 2.4.1 - consumed by felixCore's MCP slice
        // (#1530). Same shape as 2.1.0: analyzers/dotnet/cs/
        // ModelContextProtocol.Analyzers.dll, depth 6, nuget.org repository
        // signature only (no author signature). The SDK flows the analyzer into
        // dependent test projects non-deterministically, and SY-SUPPRESS then
        // refuses their CA1515 exemptions. Operator-approved 2026-12-05 (#1530).
        AnalyzerShape.PinnedDepth("modelcontextprotocol.core", "2.4.1", 6,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "cs",
                5 => "ModelContextProtocol.Analyzers.dll",
                _ => string.Empty,
            }),

        // microsoft.net.illink.tasks 8.0.26 / 8.0.34 / 10.0.12 / 10.0.13 /
        // 10.0.15 / 11.0.0 - the SDK's ILLink analyzers, loaded into every
        // IsAotCompatible/PublishAot project (8.0.26 for net8.0 targets,
        // 10.0.12/10.0.13 for net10.0 targets under the auto-updated SDK
        // 10.0.11x band, #1012; SDK 11.0.100 selects 11.0.0 for net11.0
        // targets, 10.0.15 for net10.0 targets and 8.0.34 for net8.0 targets,
        // #1317).
        // 10.0.6 (net10.0 targets under SDK 10.0.106) was dropped on 2026-11-20
        // (#1328): its pinned hashes were those of the distro copy under
        // /usr/lib64/dotnet/library-packs/, which is gone, so a restore brought
        // the nuget.org copy with other bytes and every lint run failed closed
        // (SY-TRUST); no installed SDK selects 10.0.6 any more (the 10.0 band
        // resolves to 10.0.113, ILLink 10.0.13). Dropping it narrows trust: a
        // consumer that still resolves 10.0.6 gets no location trust and falls
        // to the signature rule, which accepts only a Microsoft author-signed
        // copy as an analyzer (never as a suppressor source); an unsigned or
        // altered copy is untrusted (SY-SUPPRESS).
        // Trusted by location, not by signature: the nuget.org copies of 8.0.26 /
        // 8.0.34 / 10.0.15 / 11.0.0 carry a Microsoft author signature, but a
        // copy can also arrive unsigned from the distro's library packs
        // (/usr/lib64/dotnet/library-packs/, as the cache copy of 10.0.13
        // does, NU3004), so the signature gate cannot be the trust root
        // (#618). A copy whose bytes differ from the pinned hashes fails closed.
        // Operator-approved 2026-10-21 (8.0.26), 2026-10-28
        // (10.0.12/10.0.13, #1012) and 2026-11-19 (8.0.34/10.0.15/11.0.0,
        // #1317). Versions follow the SDK band the fleet pins; a new SDK band
        // needs a new entry. Every version's analyzers/ tree was verified on
        // disk; all six share the shape:
        // analyzers/dotnet/cs/{ILLink.CodeFixProvider.dll,ILLink.RoslynAnalyzer.dll},
        // depth 6.
        AnalyzerShape.PinnedDepth("microsoft.net.illink.tasks", "8.0.26", 6,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "cs",
                5 => "ILLink.CodeFixProvider.dll,ILLink.RoslynAnalyzer.dll",
                _ => string.Empty,
            }),

        AnalyzerShape.PinnedDepth("microsoft.net.illink.tasks", "8.0.34", 6,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "cs",
                5 => "ILLink.CodeFixProvider.dll,ILLink.RoslynAnalyzer.dll",
                _ => string.Empty,
            }),

        AnalyzerShape.PinnedDepth("microsoft.net.illink.tasks", "10.0.12", 6,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "cs",
                5 => "ILLink.CodeFixProvider.dll,ILLink.RoslynAnalyzer.dll",
                _ => string.Empty,
            }),

        AnalyzerShape.PinnedDepth("microsoft.net.illink.tasks", "10.0.13", 6,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "cs",
                5 => "ILLink.CodeFixProvider.dll,ILLink.RoslynAnalyzer.dll",
                _ => string.Empty,
            }),

        AnalyzerShape.PinnedDepth("microsoft.net.illink.tasks", "10.0.15", 6,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "cs",
                5 => "ILLink.CodeFixProvider.dll,ILLink.RoslynAnalyzer.dll",
                _ => string.Empty,
            }),

        AnalyzerShape.PinnedDepth("microsoft.net.illink.tasks", "11.0.0", 6,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "cs",
                5 => "ILLink.CodeFixProvider.dll,ILLink.RoslynAnalyzer.dll",
                _ => string.Empty,
            }),

        // awssdk.s3 4.0.25.3 / awssdk.bedrockruntime 4.0.100.5 - the AWS SDK for
        // .NET injects these analyzers into every project that references the
        // package, even with ExcludeAssets="analyzers" on the PackageReference,
        // so the trust by location has to cover them (found by the fleet
        // rollout, RKruiterApi, #661).
        // Operator-approved 2026-10-22. A new AWSSDK version needs a new
        // entry. Shape: analyzers/dotnet/cs/{<Service>.CodeAnalysis.dll,
        // SharedAnalysisCode.dll}, depth 6.
        AnalyzerShape.PinnedDepth("awssdk.s3", "4.0.25.3", 6,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "cs",
                5 => "AWSSDK.S3.CodeAnalysis.dll,SharedAnalysisCode.dll",
                _ => string.Empty,
            }),

        AnalyzerShape.PinnedDepth("awssdk.bedrockruntime", "4.0.100.5", 6,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "cs",
                5 => "AWSSDK.BedrockRuntime.CodeAnalysis.dll,SharedAnalysisCode.dll",
                _ => string.Empty,
            }),

        // opencvsharp4 4.13.0.20260627 - repository-signed by nuget.org only (no
        // author signature), so the Microsoft-signature trust does not cover it,
        // and it flows transitively from a project that references OpenCvSharp4
        // into every project above it, so every allowlisted suppression in such
        // a project was refused (found by the fleet rollout, RKruiterApi, #665).
        // Operator-approved 2026-10-23. A new OpenCvSharp4 version needs a new
        // entry. Shape: analyzers/dotnet/cs/OpenCvSharp.Analyzers.dll, depth 6.
        AnalyzerShape.PinnedDepth("opencvsharp4", "4.13.0.20260627", 6,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "cs",
                5 => "OpenCvSharp.Analyzers.dll",
                _ => string.Empty,
            }),

        // meziantou.analyzer 3.0.340 - pinned in Directory.Packages.props. The
        // Meziantou DiagnosticSuppressor ships from this package (MAS0001..MAS0004). Shape:
        // analyzers/dotnet/<band>/cs/<dll>. Both the analyzer and the code-fix dll are
        // listed (per the actual files under the package).
        AnalyzerShape.PinnedDepth(MeziantouAnalyzerPackageId, MeziantouAnalyzerVersion, 7,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "<band>",
                5 => "cs",
                6 => "Meziantou.Analyzer.dll,Meziantou.Analyzer.CodeFixers.dll",
                _ => string.Empty,
            }),

        // xunit.analyzers 2.2.0 / 2.3.0 - the xunit DiagnosticSuppressor
        // (xUnitSuppress-CA1515) ships from this package. Operator-approved exact pins
        // (the XunitAnalyzers* constants are the single source of truth, shared with
        // SuppressorAllowlist); 2.2.0 added with the xunit.v3 4.0.2 bump (PR #673),
        // 2.3.0 with the xunit.v3 4.0.3 bump (#1266). Shape:
        // analyzers/dotnet/cs/{xunit.analyzers.dll, xunit.analyzers.fixes.dll}, depth 6.
        AnalyzerShape.PinnedDepth(XunitAnalyzersPackageId, XunitAnalyzersVersion2_2_0, 6,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "cs",
                5 => "xunit.analyzers.dll,xunit.analyzers.fixes.dll",
                _ => string.Empty,
            }),

        AnalyzerShape.PinnedDepth(XunitAnalyzersPackageId, XunitAnalyzersVersion2_3_0, 6,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "cs",
                5 => "xunit.analyzers.dll,xunit.analyzers.fixes.dll",
                _ => string.Empty,
            }),

        // sy11a.analyzers <embedded> - the package's own analyzers and their runtime
        // dependencies. Per case 0003 R-035/R-036 the SYA analyzer (case 0003), the
        // shared metric code (case 0003 R-053, also used by 0002) and the third-party
        // YamlDotNet (the manifest parser) all ship next to the SYS0001/SYS0002/SYS0003/SYS0004/SYS0005/SYS0006
        // suppressors
        // and the SYT / SYG analyzers. Per M4 review 2 blocker 2 / should-fix 5 /
        // should-fix 7, only the exact version embedded in the lint (read at build
        // time from src/Sy11a.Analyzers/Sy11a.Analyzers.csproj <Version>) is
        // trusted, and only at depth 6.
        AnalyzerShape.EmbeddedVersion("sy11a.analyzers", 6,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "cs",
                5 => $"{SuppressorDllName},{TestGateDllName},{PolicyDllName},{ArchitectureDllName},{MetricsDllName},{YamlDotNetDllName}",
                _ => string.Empty,
            }),

        // microsoft.visualstudio.threading.analyzers 18.12.1 - pinned in
        // Directory.Packages.props. This package uses analyzers/cs/<dll> (no dotnet
        // subfolder), so it does NOT fit the general "analyzers/dotnet/..." rule and
        // must be a pin. Shape: analyzers/cs/<dll>, depth 5.
        AnalyzerShape.PinnedDepth(VsThreadingAnalyzersPackageId, VsThreadingAnalyzersVersion, 5,
            i => i switch
            {
                2 => "analyzers",
                3 => "cs",
                4 => "Microsoft.VisualStudio.Threading.Analyzers.dll,Microsoft.VisualStudio.Threading.Analyzers.CSharp.dll,Microsoft.VisualStudio.Threading.Analyzers.CodeFixes.dll",
                _ => string.Empty,
            }),

        // roslynator.analyzers 5.0.1 - pinned in Directory.Packages.props. Shape:
        // analyzers/dotnet/<band>/cs/<dll>, depth 7.
        AnalyzerShape.PinnedDepth(RoslynatorAnalyzersPackageId, RoslynatorAnalyzersVersion, 7,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "<band>",
                5 => "cs",
                6 => "Roslynator.CSharp.Analyzers.dll,Roslynator.CSharp.Analyzers.CodeFixes.dll,Roslynator_Analyzers_Roslynator.Common.dll,Roslynator_Analyzers_Roslynator.Core.dll,Roslynator_Analyzers_Roslynator.CSharp.dll,Roslynator_Analyzers_Roslynator.CSharp.Workspaces.dll,Roslynator_Analyzers_Roslynator.Workspaces.Common.dll,Roslynator_Analyzers_Roslynator.Workspaces.Core.dll",
                _ => string.Empty,
            }),

        // microsoft.codeanalysis.bannedapianalyzers 5.6.0 - pinned in Directory.Packages
        // .props. Shape: analyzers/dotnet/<lang>/<dll>, depth 6.
        AnalyzerShape.PinnedDepth(BannedApiAnalyzersPackageId, BannedApiAnalyzersVersion, 6,
            i => i switch
            {
                2 => "analyzers",
                3 => "dotnet",
                4 => "cs|vb",
                5 => "Microsoft.CodeAnalysis.BannedApiAnalyzers.dll,Microsoft.CodeAnalysis.CSharp.BannedApiAnalyzers.dll,Microsoft.CodeAnalysis.VisualBasic.BannedApiAnalyzers.dll",
                _ => string.Empty,
            }),

        // The Microsoft targeting packs are not listed: a copy in the NuGet cache is
        // untrusted (decision 0009, #472), and the SDK's own packs under the .NET root
        // are trusted with that root.
    ];

    // xunit.analyzers is pinned to exact versions, now
    // these two: the constants feed the PinnedDepth entries above and, through
    // XunitAnalyzersVersions, the SY-SUPPRESS allowlist (SuppressorAllowlist). One
    // source of truth: a version is added or removed here once, everywhere at once.
    // 2.2.0 was added with the xunit.v3 4.0.2 bump (PR #673), 2.3.0 with the 4.0.3 bump (#1266);
    // 2.0.0 and 2.1.0 were retired with #1280 once no consumer was below xunit.v3 4.0.2.
    private const string XunitAnalyzersPackageId = "xunit.analyzers";
    private const string XunitAnalyzersVersion2_2_0 = "2.2.0";
    private const string XunitAnalyzersVersion2_3_0 = "2.3.0";

    // Pinned in Directory.Packages.props. The --self-policy check that admits the
    // Architecture project's untracked bin/obj YamlDotNet.dll compares this value
    // against the file's AssemblyInformationalVersion (FileVersionInfo.ProductVersion),
    // which is the attribute that carries "18.1.0" on the real 18.1.0 dll
    // (AssemblyVersion is 18.0.0.0 and AssemblyFileVersion is 18.1.0.0). A file
    // that cannot be read, or that does not carry this value exactly, is refused.
    private const string YamlDotNetPinnedVersion = "18.1.0";

    // The exact xunit.analyzers versions the gate accepts as the version segment of a
    // trusted analyzer path (OrdinalIgnoreCase); the same two pins as the shapes above.
    internal static IReadOnlySet<string> XunitAnalyzersVersions { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            XunitAnalyzersVersion2_2_0,
            XunitAnalyzersVersion2_3_0,
        };

    private static readonly string[] _packageConfigNames = [MainConfigName, TestProjectsConfigName];

    // The general "allowed package ids" set kept for the AllowlistedAnalyzer / package-
    // name-based tests. Each id is the first segment of one of the entries above; the
    // trusted-analyzer path check uses the full _trustedAnalyzerShapes table, not this.
    public static IReadOnlyCollection<string> AllowedPackagesUnderRoot { get; } =
        _trustedAnalyzerShapes.Select(s => s.PackageId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    // The distinct trusted analyzer package ids (the shapes above), for the
    // nuget.config packageSourceMapping check: each of these ids may be mapped only
    // to its canonical feed (sy11a.analyzers -> the sy11a GitHub feed, everything
    // else -> nuget.org). OrdinalIgnoreCase, matching NuGet id comparisons.
    internal static IReadOnlySet<string> TrustedAnalyzerPackageIds { get; } =
        _trustedAnalyzerShapes.Select(s => s.PackageId).ToHashSet(StringComparer.OrdinalIgnoreCase);

    // The exact-version entries of the table (the policy packages pinned by
    // Directory.Packages.props and the scope-2 pairs, #472); the sy11a.analyzers
    // entry (embedded version) is not listed. A drift test keeps the closure's
    // trusted list in step with this table, so adding or removing a shape here
    // and forgetting the closure fails the build.
    internal static IReadOnlyList<(string Id, string Version)> PinnedAnalyzerPackages { get; } =
        [.. _trustedAnalyzerShapes
            .Where(s => s.ExactVersion is not null)
            .Select(s => (s.PackageId, s.ExactVersion!))
            .Distinct()
            .OrderBy(p => p.PackageId, StringComparer.Ordinal)
            .ThenBy(p => p.Item2, StringComparer.Ordinal),
        ];

    public static bool IsPackageFile(TrustRoots trust, string repositoryRoot, bool selfPolicy,
        CompiledProject project, string path, InjectPolicy? inject = null, ConfigFileSnapshot? configFiles = null)
    {
        ArgumentNullException.ThrowIfNull(trust);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(path);

        // Per M4 fix 7 finding 2: reject a config-file path with a `.` or `..`
        // segment, or (on Unix) a backslash (#841), before any normalisation,
        // the same rule that applies to the package dir and the analyzers.
        if (PathHelper.HasUntrustedSpelling(path))
        {
            return false;
        }

        // #867: ConfigFiles entries are collapsed at intake; refuse a config
        // whose spelling the intake kept raw (a `.`/`..` segment a link or an
        // unresolvable prefix came before).
        if (project.RawConfigSpellings.TryGetValue(path, out string? rawSpelling)
            && PathHelper.HasUntrustedSpelling(rawSpelling))
        {
            return false;
        }

        string? packageDir = GetProperty(project, Properties.PackageDir);
        if (!MayBePackageFileByName(path, inject)
            || string.IsNullOrEmpty(packageDir)
            || !IsTrustedPackageDir(trust, repositoryRoot, selfPolicy, project, packageDir, inject))
        {
            return false;
        }

        // Round 8 (maintainer 2026-10-17): in the inject branch the file
        // counts only when its real path is a verified buildTransitive entry of
        // sy11a.analyzers AND the bytes still match the recorded hash. The
        // location-only prefix match in the round-7 code could be exploited by
        // a build that drops the globalconfig or swaps it for a permissive
        // copy. Round 10 (maintainer 2026-10-17): VerifiedBuildTransitivePaths
        // is the union of every policy package's buildTransitive set, so the
        // file must additionally sit directly under the resolved, trusted
        // sy11a.analyzers packageDir (the buildTransitive folder
        // IsTrustedPackageDir already vetted). Outside the inject branch the
        // package-dir path equality is unchanged; with a snapshot,
        // IsSnapshotCachePackageFile decides on the snapshot's hash, and without one the
        // branch trusts the on-disk content through IsTrustedCachePackageDir (which is
        // gated by the embedded version and the AuditedSdk content hashes).
        //
        // Round 11 (ruling 2026-10-17, "findings never stop the build"):
        // the two DEMOTED globalconfig copies InjectFileWriter wrote
        // under <tempRoot>/inject/demoted/ are also accepted on exact real
        // path + observed-hash match (the writer recorded both at
        // generation time). A file at the right path with the wrong bytes
        // (or the right bytes at a different path) is never exempt.
        if (inject?.Packages.Count > 0)
        {
            return IsInjectTrustedFile(path, packageDir, inject, project, configFiles);
        }

        return configFiles is null
            ? IsTrustedCachePackageFile(path, packageDir)
            : IsSnapshotCachePackageFile(path, packageDir, configFiles);
    }

    // #594: outside the inject branch only the package's two globalconfigs can be package files,
    // so any other name is refused before the directory check, which re-hashes both globalconfigs
    // from disk (a consumer .editorconfig would pay for it). The name check of the non-inject
    // branch admits a subset of these names, so the decision is unchanged.
    private static bool MayBePackageFileByName(string path, InjectPolicy? inject) =>
        inject?.Packages.Count > 0 || AuditedHashForConfigName(Path.GetFileName(path)) is not null;

    // #591: the non-inject branch with a snapshot decides on the bytes the
    // scan-time trust check read, never on a later disk read. The directory is still trusted
    // exactly as before (IsTrustedPackageDir, which includes the AuditedSdk
    // content hashes), but the file itself counts only when the snapshot holds
    // it AND its hash equals the audited hash for its name: a file the compiler
    // read tampered and that was restored before the scan is not trusted, and a
    // path the snapshot does not hold is not trusted either.
    private static bool IsSnapshotCachePackageFile(string path, string packageDir, ConfigFileSnapshot configFiles)
    {
        string? audited = AuditedHashForConfigName(Path.GetFileName(path));
        if (string.IsNullOrEmpty(audited) || !configFiles.TryGetHash(path, out string? hash))
        {
            return false;
        }

        return IsTrustedCachePackageFile(path, packageDir)
            && string.Equals(hash, audited, StringComparison.OrdinalIgnoreCase);
    }

    // The AuditedSdk SHA-256 the two package globalconfigs must carry, by file
    // name; null for every other name, so the snapshot branch admits exactly the
    // two files IsTrustedCachePackageFile's name check admits.
    private static string? AuditedHashForConfigName(string? fileName)
    {
        if (string.Equals(fileName, MainConfigName, StringComparison.OrdinalIgnoreCase))
        {
            return AuditedSdk.MainConfigHash;
        }

        return string.Equals(fileName, TestProjectsConfigName, StringComparison.OrdinalIgnoreCase)
            ? AuditedSdk.TestProjectsConfigHash
            : null;
    }

    // Issue #478: in dotnet mode the compiler must also have read the recorded bytes (InjectCompileTimeHash).
    // Per #591: when a snapshot exists the inject branch decides on its
    // bytes (those Verify read), not on a later disk read, so a file
    // tampered when Verify read it and restored before GetObservedHash no
    // longer slips through. In dotnet mode InjectCompileTimeHash also ties
    // the compiler's bytes to the recorded hash; in msbuild mode it always
    // passes, so the snapshot comparison is the only tie there. The path the
    // snapshot is keyed by is the original `path`, never the resolved one.
    private static bool IsInjectTrustedFile(string path, string packageDir, InjectPolicy inject, CompiledProject project,
        ConfigFileSnapshot? configFiles = null)
    {
        return (IsInjectTrustedPackageFile(path, packageDir, inject, configFiles)
                || IsInjectTrustedDemotedConfig(path, inject, configFiles))
            && InjectCompileTimeHash.MatchesRecorded(project, path, inject);
    }

    // The non-inject branch: the file name must match one of the
    // buildTransitive entries of the trusted package directory.
    private static bool IsTrustedCachePackageFile(string path, string packageDir)
    {
        foreach (string name in _packageConfigNames)
        {
            if (PathsEqual(path, Path.Combine(packageDir, name)))
            {
                return true;
            }
        }

        return false;
    }

    // Round 8 (maintainer 2026-10-17) + round 10 (maintainer 2026-10-17):
    // an inject-trusted package file is a buildTransitive file of the trusted
    // sy11a.analyzers package (buildTransitive is the only subfolder
    // IsTrustedPackageDir vets in the inject path) AND its real path is one
    // of the snapshot's verified buildTransitive entries AND the bytes still
    // match the recorded hash. VerifiedBuildTransitivePaths holds entries
    // from every policy package, so the file must additionally sit directly
    // under the resolved packageDir (the buildTransitive folder), else a
    // buildTransitive file of another policy package could pass. The round-7
    // prefix match could be exploited by a build that drops or swaps a
    // file under one of the other packages' directories.
    // Round 11 (ruling 2026-10-17, "findings never stop the build"): a
    // demoted copy is a file the gate generated under <tempRoot>/inject/
    // demoted/. It is recognised only when the candidate's real path is
    // exactly one of InjectPolicy.VerifiedDemotedConfigPaths' keys AND the
    // SHA-256 of the file's bytes (the snapshot's bytes when there is one, else read now)
    // equals the hash the writer recorded. Any other file (same name in
    // another folder, same path with different bytes) is never exempt and
    // is scanned as today.
    // Per #591: when `configFiles` is non-null the bytes are the snapshot's
    // (those Verify read); the on-disk read is only the fallback for a profile
    // that did not produce a snapshot. The snapshot is keyed by `path`, never
    // by `resolved`, so a file it does not hold returns null and the
    // empty-hash guard fails closed.
    private static bool IsInjectTrustedDemotedConfig(string path, InjectPolicy inject,
        ConfigFileSnapshot? configFiles = null)
    {
        if (TrustRoots.ResolvedPlain(path) is not { } resolved)
        {
            return false;
        }

        if (TrustRoots.RecordedHash(inject.VerifiedDemotedConfigPaths, resolved) is not { } recorded)
        {
            return false;
        }

        string? current = CurrentHash(path, resolved, inject, configFiles);
        return !string.IsNullOrEmpty(current)
            && string.Equals(current, recorded, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsInjectTrustedPackageFile(string path, string packageDir, InjectPolicy inject,
        ConfigFileSnapshot? configFiles = null)
    {
        if (TrustRoots.ResolvedPlain(path) is not { } resolved)
        {
            return false;
        }

        // Per round 10 (review 4 finding 6): both sides must compare like
        // with like. `dir` was the `Replace('\\', '/').TrimEnd('/')` form;
        // `resolvedPackageDir` was the raw ResolveFinal result. The path
        // comparer folds `\` into `/` on Windows only (on Unix a `\` is
        // an ordinary name character and is kept, #841), so the resolved
        // package dir's separator-on-Windows '\\' shape made the
        // StartsWith-and-Equals comparison fail closed for any package on a Windows
        // machine. Round 10 had the same comparison ALREADY failing closed
        // because the dir-side lost any trailing slash; normalising both
        // here closes the residual.
        string dir = PathHelper.FoldSeparatorsOnWindows(Path.GetDirectoryName(resolved) ?? string.Empty).TrimEnd('/'); // #841: fold '\' only on Windows; on Unix it is a file-name character.
        if (PathHelper.ResolveFinal(packageDir) is not { Length: > 0 } resolvedPackageDirRaw)
        {
            return false;
        }

        string resolvedPackageDir = PathHelper.FoldSeparatorsOnWindows(resolvedPackageDirRaw).TrimEnd('/'); // #841
        if (string.IsNullOrEmpty(resolvedPackageDir)
            || !string.Equals(dir, resolvedPackageDir, TrustRoots.PathComparison))
        {
            return false;
        }

        if (!inject.VerifiedBuildTransitivePaths.Contains(resolved))
        {
            return false;
        }

        if (TrustRoots.RecordedHash(inject.VerifiedFiles, resolved) is not { } recorded)
        {
            return false;
        }

        // Per #591: when there is a snapshot the current hash is its hash of
        // `path` (the bytes Verify read); the disk read is only the fallback.
        string? current = CurrentHash(path, resolved, inject, configFiles);
        return !string.IsNullOrEmpty(current)
            && string.Equals(current, recorded, StringComparison.OrdinalIgnoreCase);
    }

    // Per #591: the hash the inject branch compares against `recorded`. When
    // `configFiles` is non-null the snapshot's hash of the original `path`
    // (the bytes ConfigFileScanTrustCheck hashed) decides; otherwise the
    // on-disk read `inject.GetObservedHash(resolved)` makes. The snapshot is
    // keyed by the ConfigFiles entry `path`, NOT by `resolved`, so a file the
    // snapshot does not hold returns null and the helpers' empty-hash guard
    // fails closed.
    private static string? CurrentHash(string path, string resolved, InjectPolicy inject, ConfigFileSnapshot? configFiles)
    {
        if (configFiles is null)
        {
            return inject.GetObservedHash(resolved);
        }

        return configFiles.TryGetHash(path, out string? hash) ? hash : null;
    }

    // #594: `configFiles` is the scan-time snapshot; with it the config file counts by the
    // snapshot's hash, the same decision the file-by-file scan makes, never by a later disk read.
    public static bool IsPackageApplied(TrustRoots trust, string repositoryRoot, bool selfPolicy,
        CompiledProject project, InjectPolicy? inject = null, ConfigFileSnapshot? configFiles = null)
    {
        ArgumentNullException.ThrowIfNull(trust);
        ArgumentNullException.ThrowIfNull(project);

        if (!HasRecordedPackageVersion(project))
        {
            return false;
        }

        foreach (string file in project.ConfigFiles)
        {
            if (IsPackageFile(trust, repositoryRoot, selfPolicy, project, file, inject, configFiles)
                && string.Equals(Path.GetFileName(file), MainConfigName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasPackageReference(CompiledProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        foreach (string name in project.PackageReferences)
        {
            if (string.Equals(name, PackageName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasRecordedPackageVersion(CompiledProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        string? version = GetProperty(project, Properties.Version);
        return !string.IsNullOrEmpty(version);
    }

    public static bool HasVersionOverride(CompiledProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return project.VersionOverrides.ContainsKey(PackageName);
    }

    public static string GetVersionOverride(CompiledProject project)
        => project.VersionOverrides.TryGetValue(PackageName, out string? value) ? value : string.Empty;

    // The evaluated MSBuild property names the lint reads from each compiled project
    // (the consumer-contract subset of ProjectPropertyNames.Expected): one const per
    // name, and GetProperty as the one lookup, so no per-name getter.
    internal static class Properties
    {
        public const string Version = "Sy11aAnalyzersVersion";
        public const string PackageDir = "Sy11aAnalyzersPackageDir";
        public const string NuGetPackageRoot = "NuGetPackageRoot";
        public const string NetCoreRoot = "NetCoreRoot";
        public const string SdkDirVersion = "Sy11aSdkDirVersion";
        public const string NETCoreSdkVersion = "NETCoreSdkVersion";
        public const string ManagePackageVersionsCentrally = "ManagePackageVersionsCentrally";
        public const string CentralPackageVersionOverrideEnabled = "CentralPackageVersionOverrideEnabled";
        public const string TestTier = "Sy11aTestTier";
        public const string IsTestProject = "IsTestProject";
        public const string IsTestingPlatformApplication = "IsTestingPlatformApplication";
        public const string TestSupport = "Sy11aTestSupport";

        // The evaluation-time tier inputs the targets recorded next to the run-time ones
        // (round-6 review of 0002 M1, should-fix 2).
        public const string EvalIsTestProject = "Sy11aEvalIsTestProject";
        public const string EvalIsTestingPlatformApplication = "Sy11aEvalIsTestingPlatformApplication";
        public const string EvalTestTier = "Sy11aEvalTestTier";
        public const string EvalTestSupport = "Sy11aEvalTestSupport";

        public const string GeneratedEditorConfigFile = "GeneratedMSBuildEditorConfigFile";
        public const string GenerateMSBuildEditorConfigFile = "GenerateMSBuildEditorConfigFile";
        public const string GeneratedCodeConfigFile = "Sy11aGeneratedCodeConfigFile";
        public const string BaseIntermediateOutputPath = "BaseIntermediateOutputPath";
        public const string BaseOutputPath = "BaseOutputPath";
    }

    // The package's per-file generated-code editorconfig (R-038, #121) with the obj and
    // bin roots its inline task filters compile items against, all recorded as full
    // paths by the sy11a-lint targets.
    public static string? GetGeneratedCodeConfigFile(CompiledProject project)
        => GetProperty(project, Properties.GeneratedCodeConfigFile);

    public static string? GetBaseIntermediateOutputPath(CompiledProject project)
        => GetProperty(project, Properties.BaseIntermediateOutputPath);

    public static string? GetBaseOutputPath(CompiledProject project)
        => GetProperty(project, Properties.BaseOutputPath);

    // True when `path` is one of the package's own banned-symbol lists at the trusted
    // package location with content equal to `expectedHash` (the SHA-256 of the
    // in-repo file, embedded at lint build time). Same shape as IsPackageFile: the
    // recorded package dir must be trusted (the cache folder at the lockstep version,
    // or the in-tree buildTransitive dir under --self-policy), and the file must be
    // exactly <packageDir>/<file name>.
    //
    // Profile mode (#1221, #1046): with an inject policy that holds packages the
    // recorded package dir is the verified inject copy's buildTransitive folder (the
    // run imports that copy's Sy11a.Analyzers.targets), and the list counts only like
    // the inject branch of IsPackageFile: its real path is a verified buildTransitive
    // entry of sy11a.analyzers directly under that folder, its bytes match the hash the
    // inject recorded, and (dotnet mode) the compiler read those bytes. A list from any
    // other place, the cache folder included, is not the copy the run verified.
    //
    // The file name is compared exactly (ordinal, #1221): the BannedApiAnalyzers read any
    // AdditionalFiles entry named BannedSymbols.txt or BannedSymbols.*.txt, so a list under
    // another casing of the name can still reach the compiler and ban. It is not the list the
    // package adds, though, so it is not the trusted list and the spelling is refused (fail closed).
    public static bool IsTrustedTierListPath(TrustRoots trust, string repositoryRoot, bool selfPolicy,
        CompiledProject project, string path, string expectedHash, bool requireCompileTimeHash = false,
        InjectPolicy? inject = null)
    {
        ArgumentNullException.ThrowIfNull(trust);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(path);

        if (string.IsNullOrEmpty(expectedHash) || PathHelper.HasUntrustedSpelling(path))
        {
            return false;
        }

        string fileName = Path.GetFileName(path);
        if (!IsTierListFileName(fileName))
        {
            return false;
        }

        string? packageDir = GetProperty(project, Properties.PackageDir);
        if (string.IsNullOrEmpty(packageDir) || !IsTrustedPackageDir(trust, repositoryRoot, selfPolicy, project, packageDir, inject))
        {
            return false;
        }

        if (!PathsEqual(path, Path.Combine(packageDir, fileName)))
        {
            return false;
        }

        if (inject?.Packages.Count > 0
            && !(IsInjectTrustedPackageFile(path, packageDir, inject)
                && InjectCompileTimeHash.MatchesRecorded(project, path, inject)))
        {
            return false;
        }

        // The bytes the compiler read decide when the live logger recorded them: a packages
        // root relocated into a throwaway (the cold-home sandbox) is not readable at the
        // recorded path afterwards, and a later disk read is weaker than the compile-time
        // hash anyway. With the live logger (requireCompileTimeHash) a missing entry means
        // the logger could not read the file or it was over its size cap: fail closed.
        // Without it (msbuild mode) the disk read stays, at the effective packages root's
        // spelling of the path like ConfigFileScanTrustCheck.NowHash.
        string? actual;
        if (project.InputFileHashes.TryGetValue(path, out string? compileTimeHash))
        {
            actual = compileTimeHash;
        }
        else if (requireCompileTimeHash)
        {
            return false;
        }
        else
        {
            actual = FileSha256.ComputeOrNull(trust.ToEffectivePackagesRootSpelling(path));
        }

        return string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTierListFileName(string fileName)
    {
        return string.Equals(fileName, TierMediumListName, StringComparison.Ordinal)
            || string.Equals(fileName, TierSmallListName, StringComparison.Ordinal)
            || string.Equals(fileName, TestProjectsListName, StringComparison.Ordinal)
            || string.Equals(fileName, ProductionListName, StringComparison.Ordinal);
    }

    // Returns true if `packageDir` is the trusted location for the package's own
    // globalconfig files. Per M4 review 2 blocker 2 / should-fix 5: the version must
    // equal the embedded Sy11a.Analyzers version, the content hashes must match (for
    // the trusted-version case), and the path must resolve to a real directory that is
    // NOT inside the repository root (with --self-policy the in-tree package dir is
    // also allowed, with matching hashes). Per M4 fix 7 finding 2: a path with a `.`
    // or `..` segment, or (on Unix) a backslash (#841), is rejected before any
    // normalisation (NormalizeAbsolute would otherwise collapse it and the trust
    // check would look at a different directory). Internal (not public) because
    // the public IsPackageFile / IsTrustedAnalyzerPath / IsTrustedOwnAnalyzerPath
    // are the only entry points for trust decisions on a user-supplied path;
    // BuildFileScanner.IsFallbackSuppressedByTrustedValue is the sole additional
    // caller, and tests need the same access (InternalsVisibleTo).
    internal static bool IsTrustedPackageDir(TrustRoots trust, string repositoryRoot, bool selfPolicy,
        CompiledProject project, string packageDir, InjectPolicy? inject = null)
    {
        if (PathHelper.HasUntrustedSpelling(packageDir))
        {
            return false;
        }

        if (!trust.Valid)
        {
            return selfPolicy
                && IsInTreePackageDir(repositoryRoot, packageDir)
                && ValidateInTreeHashes(repositoryRoot, PathHelper.NormalizeAbsolute(packageDir));
        }

        if (IsInTreeSelfPolicyPackageDir(repositoryRoot, selfPolicy, project, packageDir))
        {
            return true;
        }

        if (IsTrustedCachePackageDir(trust, repositoryRoot, project, packageDir))
        {
            return true;
        }

        // Profile mode (0006 R-023): the verified inject copy under <tempRoot>/policy/
        // is trusted. ResolvePolicyAsync already hash-verified the copy; we trust the
        // location here without re-verifying the bytes. The recorded Sy11aAnalyzersVersion
        // is checked against the resolved sy11a.analyzers version, the same rule the
        // cache path applies (else a downgrade swap could sail through).
        return inject is not null
            && IsInjectTrustedPackageDir(repositoryRoot, project, packageDir, inject);
    }

    // Per maintainer 2026-10-17, round 8: an inject-trusted package dir is
    // ONLY the sy11a.analyzers package's real `buildTransitive` folder
    // (with or without a trailing separator), AND that folder lies inside
    // this run's real tempRoot, AND the recorded Sy11aAnalyzersVersion
    // equals the resolved package version (a project with no recorded
    // version is NOT inject-trusted, item 6 fail closed). No other package
    // and no subdirectory of another package qualifies: the round-7 form
    // accepted any path under a resolved inject package directory, which a
    // build that drops or swaps a file could exploit (maintainer
    // 2026-10-17, plan-step2 Decisions).
    private static bool IsInjectTrustedPackageDir(string repositoryRoot, CompiledProject project,
        string packageDir, InjectPolicy inject)
    {
        if (inject.Packages.Count is 0)
        {
            return false;
        }

        if (TrustRoots.ResolvedOutside(packageDir, repositoryRoot) is not { } resolvedDir)
        {
            return false;
        }

        if (inject.RealTempRoot is not { Length: > 0 } realTempRoot)
        {
            return false;
        }

        // Only sy11a.analyzers has buildTransitive files in the verified
        // closure, and only its `buildTransitive` folder is the inject-trusted
        // package dir. Every other package's directory (and every subdirectory
        // of sy11a.analyzers outside `buildTransitive`) is untrusted.
        ResolvedPackage? sy11a = null;
        foreach (ResolvedPackage pkg in inject.Packages)
        {
            if (string.Equals(pkg.Package.Id, PackageName, StringComparison.OrdinalIgnoreCase))
            {
                sy11a = pkg;
                break;
            }
        }

        if (sy11a is null)
        {
            return false;
        }

        if (PathHelper.ResolveFinal(sy11a.PackageDirectory) is not { Length: > 0 } resolvedPkg
            || !IsResolvedUnderRoot(resolvedPkg, realTempRoot))
        {
            return false;
        }

        string expectedWithSep = resolvedPkg.EndsWith('/', StringComparison.Ordinal) ? resolvedPkg + "buildTransitive/" : resolvedPkg + "/buildTransitive/";
        string expectedNoSep = resolvedPkg.EndsWith('/', StringComparison.Ordinal) ? resolvedPkg + "buildTransitive" : resolvedPkg + "/buildTransitive";
        bool dirMatch = string.Equals(resolvedDir, expectedWithSep, TrustRoots.PathComparison)
            || string.Equals(resolvedDir, expectedNoSep, TrustRoots.PathComparison);

        return dirMatch
            && IsInjectPackageVersionTrusted(sy11a, project);
    }

    // Per maintainer 2026-10-17, round 8: only sy11a.analyzers reaches this
    // check (IsInjectTrustedPackageDir already filtered for that id), and
    // IsTrustedCachePackageDir's recorded-version rule applies: a project
    // with no recorded Sy11aAnalyzersVersion (or one that disagrees) is not
    // inject-trusted (item 6: fail closed).
    private static bool IsInjectPackageVersionTrusted(ResolvedPackage matched, CompiledProject project)
    {
        string? recordedVersion = GetProperty(project, Properties.Version);
        return !string.IsNullOrEmpty(recordedVersion)
            && string.Equals(recordedVersion, matched.Package.Version, StringComparison.OrdinalIgnoreCase);
    }

    // In-tree self-policy exemption: the in-tree package dir is allowed when
    // --self-policy is on and the recorded package version matches the embedded one.
    // The in-tree path is by definition under the repository root, so it fails the
    // symlink check in IsTrustedCachePackageDir; handle it first.
    private static bool IsInTreeSelfPolicyPackageDir(string repositoryRoot, bool selfPolicy,
        CompiledProject project, string packageDir)
    {
        if (!selfPolicy || !IsInTreePackageDir(repositoryRoot, packageDir))
        {
            return false;
        }

        string? recordedVersion = GetProperty(project, Properties.Version);
        return !string.IsNullOrEmpty(recordedVersion)
            && string.Equals(recordedVersion, AuditedSdk.PackageVersion, StringComparison.OrdinalIgnoreCase)
            && ValidateInTreeHashes(repositoryRoot, PathHelper.NormalizeAbsolute(packageDir));
    }

    // The cache-root path: <packagesRoot>/sy11a.analyzers/<embeddedVersion>/buildTransitive,
    // resolved through every symlink, with the in-tree location explicitly refused. Per
    // M4 review 2 blocker 2, only the embedded version is trusted, with matching hashes.
    private static bool IsTrustedCachePackageDir(TrustRoots trust, string repositoryRoot,
        CompiledProject project, string packageDir)
    {
        if (!TrustRoots.TryPlaceUnderPackagesRoot(packageDir, trust.PackagesRoot, repositoryRoot,
            out string? resolvedDir, out string? packagesRoot))
        {
            return false;
        }

        string relative = Path.GetRelativePath(packagesRoot, resolvedDir);
        string[] segments = PathHelper.SplitSegments(relative);
        // exact depth: <packagesRoot>/sy11a.analyzers/<version>/buildTransitive
        if (segments.Length is not 3
            || !string.Equals(segments[^1], "buildTransitive", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(segments[^3], PackageName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string? version = GetProperty(project, Properties.Version);
        if (string.IsNullOrEmpty(version)
            || !string.Equals(segments[^2], AuditedSdk.PackageVersion, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(version, AuditedSdk.PackageVersion, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // M-3 (#962): the bytes are read at the run's effective
        // packages-root spelling - when the restore wrote the packages
        // into the .nuget throwaway, the build loaded the throwaway's
        // copy, and that is the copy whose hashes must match here (the
        // real root is empty of them by construction).
        return ValidateInTreeHashes(repositoryRoot, trust.ToEffectivePackagesRootSpelling(resolvedDir));
    }

    private static bool IsInTreePackageDir(string repositoryRoot, string packageDir)
    {
        string normalizedDir = PathHelper.NormalizeAbsolute(packageDir);
        string inTreeDir = PathHelper.NormalizeAbsolute(Path.Combine(repositoryRoot, InTreeBuildTransitive.Replace('/', Path.DirectorySeparatorChar)));
        return PathsEqual(normalizedDir, inTreeDir);
    }

    private static bool ValidateInTreeHashes(string repositoryRoot, string normalizedDir)
    {
        _ = repositoryRoot;
        string mainPath = Path.Combine(normalizedDir, MainConfigName);
        string testPath = Path.Combine(normalizedDir, TestProjectsConfigName);

        if (!File.Exists(mainPath) || !File.Exists(testPath))
        {
            return false;
        }

        if (!string.Equals(FileSha256.ComputeOrNull(mainPath), AuditedSdk.MainConfigHash, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return string.Equals(FileSha256.ComputeOrNull(testPath), AuditedSdk.TestProjectsConfigHash, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsTrustedAnalyzerPath(TrustRoots trust, string path, CompiledProject project,
        InjectPolicy? inject = null)
    {
        ArgumentNullException.ThrowIfNull(trust);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(project);

        if (!trust.Valid)
        {
            // 0006 R-023: profile mode (trust.Valid is false in dev/test setups) still
            // trusts the verified inject copies when present.
            return inject is not null
                && IsInjectTrustedAnalyzerPath(trust.RepositoryRoot, path, inject);
        }

        return IsTrustedAnalyzerPathUnderTrust(trust, path, inject);
    }

    // The trust.Valid branch extracted to keep IsTrustedAnalyzerPath under the
    // SYA0101 cyclomatic-complexity cap. Per M4 fix 7 finding 2: reject `.` / `..`
    // or (on Unix) a backslash (#841) before any normalisation. The recorded SDK
    // version only steers Path.Combine when byte-identical to the trust's own
    // (M4 review 10 finding 7). 0006 R-023:
    // profile mode adds the verified inject copy as a final fallthrough.
    private static bool IsTrustedAnalyzerPathUnderTrust(TrustRoots trust, string path,
        InjectPolicy? inject)
    {
        if (PathHelper.HasUntrustedSpelling(path))
        {
            return false;
        }

        if (TrustRoots.ResolvedOutside(path, trust.RepositoryRoot) is not { } resolved)
        {
            return false;
        }

        if (TrustRoots.ResolvedOutside(trust.PackagesRoot, trust.RepositoryRoot) is { } packagesRoot
            && TrustRoots.IsAtOrUnder(resolved, packagesRoot))
        {
            return MatchesTrustedAnalyzerShape(resolved, packagesRoot);
        }

        if (TrustRoots.ResolvedOutside(trust.NetCoreRoot, trust.RepositoryRoot) is { } netCoreRoot
            && TrustRoots.IsAtOrUnder(resolved, netCoreRoot))
        {
            return true;
        }

        // Fix 7 item 2:
        // the resolved path is not under packagesRoot, and either netCoreRoot is
        // not a valid location or the path is not under netCoreRoot either.
        // Profile mode's verified inject copy is the additional trusted location;
        // 0001 / outside-inject callers see no change because `inject is null`
        // keeps this fallthrough closed.
        return inject is not null
            && IsInjectTrustedAnalyzerPath(trust.RepositoryRoot, path, inject);
    }

    private static bool IsResolvedUnderRoot(string resolved, string resolvedRoot)
        => TrustRoots.IsAtOrUnder(resolved, resolvedRoot);

    // Per maintainer 2026-10-17, round 8: an analyzer path is inject-trusted
    // ONLY when
    //   - the candidate's real path (PathHelper.ResolveFinal, not
    //     NormalizeAbsolute) is one of the snapshot's analyzer keys,
    //   - the file's real path lies inside inject.RealTempRoot (keeps the
    //     "this run's verified copies" gate), and
    //   - the SHA-256 of the file's bytes READ NOW equals the recorded hash
    //     from the snapshot the BuildPipeline took right after
    //     InjectFileWriter.Write.
    // The round-7 form accepted any path under a resolved inject package
    // directory - that is exactly the residual a build that drops a DLL or
    // swaps one for a permissive copy could exploit (the build runs
    // arbitrary MSBuild between ResolvePolicyAsync and the report scan).
    // A missing or unreadable file is untrusted.
    private static bool IsInjectTrustedAnalyzerPath(string repositoryRoot, string path, InjectPolicy inject)
    {
        if (inject.Packages.Count is 0 || PathHelper.HasUntrustedSpelling(path))
        {
            return false;
        }

        if (TrustRoots.ResolvedOutside(path, repositoryRoot) is not { } resolved)
        {
            return false;
        }

        if (inject.RealTempRoot is not { Length: > 0 } realTempRoot
            || !IsResolvedUnderRoot(resolved, realTempRoot))
        {
            return false;
        }

        if (!inject.VerifiedAnalyzerPaths.Contains(resolved))
        {
            return false;
        }

        if (!inject.VerifiedFiles.TryGetValue(resolved, out string? recorded) || string.IsNullOrEmpty(recorded))
        {
            return false;
        }

        string? current = inject.GetObservedHash(resolved);
        return !string.IsNullOrEmpty(current)
            && string.Equals(current, recorded, StringComparison.OrdinalIgnoreCase);
    }

    // One of the package's own analyzer dlls: the exact dll file name, and the
    // in-tree project folders whose bin/obj output is the dll's --self-policy
    // location (usually one; Sy11a.Metrics.dll is produced by the Metrics project
    // and, copied local, by the Architecture and the Policy projects' output). The one public
    // entry point for own-analyzer trust is IsTrustedOwnAnalyzerPath, which takes
    // the instance. Only these six static instances exist: the five own-analyzer
    // dlls plus the packed YamlDotNet dll. The constructor is private, so no
    // caller can create a trust entry of its own.
    internal sealed class OwnAnalyzer
    {
        private OwnAnalyzer(string dllName, params string[] inTreeProjects)
        {
            DllName = dllName;
            InTreeProjects = inTreeProjects;
        }

        public string DllName { get; }

        public string[] InTreeProjects { get; }

        public static OwnAnalyzer Suppressor { get; } = new(SuppressorDllName, InTreeSuppressorsProject);

        // Same trust as the suppressor dll, for the package's own SYT test-gate analyzer:
        // only the package's own analyzers folder at the lockstep version, or (with
        // --self-policy) the bin/obj output of the exact in-tree project that builds it.
        public static OwnAnalyzer TestGate { get; } = new(TestGateDllName, InTreeTestGateProject);

        // Same trust as the suppressor dll, for the package's own SYG0001 policy analyzer
        // (case 0001, R-038): only the package's own analyzers folder at the lockstep
        // version, or (with --self-policy) the bin/obj output of the exact in-tree project
        // that builds it.
        public static OwnAnalyzer Policy { get; } = new(PolicyDllName, InTreePolicyProject);

        // Same trust as the suppressor dll, for the case 0003 architecture analyzer
        // (SYA0001..SYA0901): only the package's own analyzers folder at the lockstep
        // version, or (with --self-policy) the bin/obj output of the exact in-tree
        // project that builds it.
        public static OwnAnalyzer Architecture { get; } = new(ArchitectureDllName, InTreeArchitectureProject);

        // Same trust as the suppressor dll, for the case 0003 shared metric library
        // (Sy11a.Metrics, R-053 / R-061 - the SYA01xx rules and the case 0002 CRAP rules
        // both load it). Only the package's own analyzers folder at the lockstep version,
        // or (with --self-policy) the bin/obj output of the exact in-tree project that
        // builds it. The in-tree self-policy wiring loads the case 0003 architecture
        // analyzer from the Architecture project's bin/obj, where the project produces
        // Sy11a.Metrics.dll alongside it (a ProjectReference of the analyzer, copied
        // local), so the metric library is also trusted from that folder. The in-tree
        // Policy analyzer depends on Sy11a.Metrics and loads it from its own bin/obj
        // folder (a shared compiler server otherwise fails with AD0001), so the metric
        // library is trusted from that folder too.
        public static OwnAnalyzer Metrics { get; } = new(MetricsDllName, InTreeMetricsProject, InTreeArchitectureProject, InTreePolicyProject);

        // The third-party dll the architecture analyzer packs alongside its own:
        // trusted from the Architecture project's bin/obj only (not the Metrics
        // entry's locations), plus the pinned-version check that
        // IsTrustedYamlDotNetPath adds as an extra condition.
        internal static OwnAnalyzer YamlDotNet { get; } = new(YamlDotNetDllName, InTreeArchitectureProject);

        // #978: every own-analyzer dll by file name, built from the statics' own
        // DllName values: the per-file switch and the allowlist disjunction read
        // this one map, so the repeated call shape cannot re-clone. The packed
        // YamlDotNet dll is not here: its trust has the pinned-version condition
        // and keeps its own entry point.
        internal static readonly IReadOnlyDictionary<string, OwnAnalyzer> ByDllName =
            new Dictionary<string, OwnAnalyzer>(StringComparer.OrdinalIgnoreCase)
            {
                [Suppressor.DllName] = Suppressor,
                [TestGate.DllName] = TestGate,
                [Policy.DllName] = Policy,
                [Architecture.DllName] = Architecture,
                [Metrics.DllName] = Metrics,
            };
    }

    // Trust for the third-party dll the architecture analyzer packs alongside its
    // own. Two accepted locations: the package's own analyzers folder at the lockstep
    // version, and (with --self-policy) the untracked bin/obj output of the in-tree
    // Architecture project, on the extra condition that the dll's
    // AssemblyInformationalVersion (FileVersionInfo.ProductVersion) is exactly
    // YamlDotNetPinnedVersion - any other copy dropped into the bin/obj is
    // untrusted, regardless of how it got there. YamlDotNet has no in-tree project
    // of its own; a build-output copy under any other
    // src/**/bin|obj/**/YamlDotNet.dll is always untrusted.
    public static bool IsTrustedYamlDotNetPath(TrustRoots trust, string repositoryRoot, bool selfPolicy,
        TrackedFiles trackedFiles, CompiledProject project, string path, InjectPolicy? inject = null)
    {
        return IsTrustedOwnAnalyzerPath(trust, repositoryRoot, selfPolicy, trackedFiles, project, path,
            OwnAnalyzer.YamlDotNet, inject, dll => HasPinnedYamlDotNetVersion(dll));
    }

    // True when the AssemblyInformationalVersion (FileVersionInfo.ProductVersion) of
    // the dll at `path` is exactly YamlDotNetPinnedVersion (OrdinalIgnoreCase). Any
    // read failure (missing file, not a valid PE, locked file) returns false; the
    // pin check is part of the trust, so an unreadable file is untrusted.
    private static bool HasPinnedYamlDotNetVersion(string path)
    {
        try
        {
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(path);
            return !string.IsNullOrEmpty(info.ProductVersion)
                && string.Equals(info.ProductVersion, YamlDotNetPinnedVersion, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (NotSupportedException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    // Trust for one of the package's own analyzer dlls, shared by the suppressor, the
    // test-gate analyzer, the SYG0001 policy analyzer, the case 0003 architecture
    // analyzer, the Sy11a.Metrics shared library and the packed YamlDotNet dll:
    // exact dll name, exact path shape, and no location outside the two trusted
    // ones. `inTreeExtraCheck`, when set, must also hold for the normalized in-tree
    // path before the self-policy branch trusts it.
    public static bool IsTrustedOwnAnalyzerPath(TrustRoots trust, string repositoryRoot, bool selfPolicy,
        TrackedFiles trackedFiles, CompiledProject project, string path, OwnAnalyzer analyzer,
        InjectPolicy? inject = null, Func<string, bool>? inTreeExtraCheck = null)
    {
        if (OwnAnalyzerPrologue(trust, repositoryRoot, project, path, inject, analyzer.DllName) is { } verdict)
        {
            return verdict;
        }

        // In-tree self-policy exemption: the in-tree dll is allowed when
        // --self-policy is on, and `inTreeExtraCheck`, when given, must also
        // hold for the normalized in-tree path. The in-tree path is by
        // definition under the repository root, so it fails the symlink check
        // below; handle it first.
        string normalized = PathHelper.NormalizeAbsolute(path);
        if (selfPolicy
            && !string.IsNullOrEmpty(repositoryRoot)
            && (trackedFiles?.IsTracked(normalized) is not true)
            && IsInTreeOwnAnalyzerProject(repositoryRoot, normalized, analyzer, inTreeExtraCheck))
        {
            return true;
        }

        if (MatchesTrustedOwnAnalyzerShape(path, trust, repositoryRoot, analyzer.DllName))
        {
            return true;
        }

        // Profile mode (0006 R-023): the verified inject copy is an additional trusted
        // location for the package's own analyzers.
        return IsInjectOnlyTrusted(repositoryRoot, path, inject, analyzer.DllName);
    }

    // The in-tree half of the self-policy exemption of IsTrustedOwnAnalyzerPath: the
    // normalized path must be the dll in the bin/obj output of one of the analyzer's
    // in-tree projects, in order (Sy11a.Metrics rides the Metrics, the Architecture
    // and the Policy project), and `inTreeExtraCheck`, when given, must hold for it.
    private static bool IsInTreeOwnAnalyzerProject(string repositoryRoot, string normalized,
        OwnAnalyzer analyzer, Func<string, bool>? inTreeExtraCheck)
    {
        foreach (string inTreeProjectDir in analyzer.InTreeProjects)
        {
            if (IsInTreeOwnAnalyzer(repositoryRoot, normalized, inTreeProjectDir, analyzer.DllName)
                && (inTreeExtraCheck is null || inTreeExtraCheck(normalized)))
            {
                return true;
            }
        }

        return false;
    }

    // The prologue of IsTrustedOwnAnalyzerPath, which IsTrustedYamlDotNetPath
    // reaches through delegation (#841): the argument guards, the
    // untrusted-spelling refusal, and the profile-mode (!trust.Valid) verdict,
    // where a copy under the verified inject store is the only trusted location
    // (0006 R-023). Returns null when the caller must continue with its own
    // trust.Valid checks; any bool is the path's verdict.
    private static bool? OwnAnalyzerPrologue(TrustRoots trust, string repositoryRoot, CompiledProject project,
        string path, InjectPolicy? inject, string dllName)
    {
        ArgumentNullException.ThrowIfNull(trust);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(path);

        if (PathHelper.HasUntrustedSpelling(path))
        {
            return false;
        }

        if (trust.Valid)
        {
            return null;
        }

        // Profile mode (0006 R-023): the verified inject copy is the only
        // trusted location.
        return IsInjectOnlyTrusted(repositoryRoot, path, inject, dllName);
    }

    // The inject-only check of IsTrustedOwnAnalyzerPath (its prologue and its
    // tail), which IsTrustedYamlDotNetPath reaches through delegation (#1352):
    // the dll must be one of the sy11a.analyzers inject package's own verified
    // analyzer dlls at the embedded version (AuditedSdk.PackageVersion), at the
    // exact place analyzers/dotnet/cs/<dllName> below that package's directory.
    // The union VerifiedAnalyzerPaths plus a file-name match is not enough: it
    // would accept the dll under any other package's verified copy, a
    // sub-folder, or a sy11a.analyzers copy at another version.
    private static bool IsInjectOnlyTrusted(string repositoryRoot, string path, InjectPolicy? inject, string dllName)
    {
        return TryGetInjectPackageAnalyzerSegments(repositoryRoot, path, inject, PackageName,
                AuditedSdk.PackageVersion, out string[]? belowPackage)
            && IsOwnAnalyzerSegments(belowPackage, dllName);
    }

    // analyzers/dotnet/cs/<dllName>, the own analyzers' place inside the package.
    private static bool IsOwnAnalyzerSegments(string[] belowPackage, string dllName)
    {
        return belowPackage.Length is 4
            && string.Equals(belowPackage[0], "analyzers", StringComparison.OrdinalIgnoreCase)
            && string.Equals(belowPackage[1], "dotnet", StringComparison.OrdinalIgnoreCase)
            && string.Equals(belowPackage[2], "cs", StringComparison.OrdinalIgnoreCase)
            && string.Equals(belowPackage[3], dllName, StringComparison.OrdinalIgnoreCase);
    }

    // Profile mode (0006 R-023, #1351/#1352): true when `path` is one of the
    // verified analyzer dlls of THE inject package `packageId` at `version`, and
    // `belowPackage` is then the path's segments below that package's directory
    // (e.g. analyzers, dotnet, cs, X.dll) for the caller's exact-shape check. All of:
    //   - IsInjectTrustedAnalyzerPath holds (this run's real temp root, in the
    //     snapshot, the bytes read now match the recorded hash),
    //   - exactly one resolved inject package carries `packageId`, and its
    //     version equals `version` (the gate's own pin, never a recorded value),
    //   - that package's real directory is exactly <RealTempRoot>/policy/<id>/<version>
    //     (InjectPackages copies every verified package there; the same tempRoot
    //     is the run's InjectPolicy.TempRoot), and
    //   - the path's real form is one of THAT package's own AnalyzerDlls and lies
    //     under its directory: a dll another package's list names, or one added
    //     after the snapshot, is refused.
    internal static bool TryGetInjectPackageAnalyzerSegments(string repositoryRoot, string path, InjectPolicy? inject,
        string packageId, string version, [NotNullWhen(true)] out string[]? belowPackage)
    {
        belowPackage = null;
        if (inject is null
            || string.IsNullOrEmpty(packageId)
            || string.IsNullOrEmpty(version)
            || !IsInjectTrustedAnalyzerPath(repositoryRoot, path, inject))
        {
            return false;
        }

        if (SingleInjectPackage(inject, packageId) is not { } package
            || !string.Equals(package.Package.Version, version, StringComparison.OrdinalIgnoreCase)
            || InjectPackageRoot(inject, package, packageId, version) is not { } packageRoot)
        {
            return false;
        }

        if (TrustRoots.ResolvedOutside(path, repositoryRoot) is not { } resolved
            || !IsOneOfPackageAnalyzerDlls(package, resolved)
            || !IsResolvedUnderRoot(resolved, packageRoot))
        {
            return false;
        }

        string[] segments = PathHelper.SplitSegments(Path.GetRelativePath(packageRoot, resolved));
        if (segments.Length is 0 || segments.Contains("..", StringComparer.Ordinal))
        {
            return false;
        }

        belowPackage = segments;
        return true;
    }

    // The one resolved inject package with this id; null when none or more than one
    // carries it (an ambiguous closure is not trusted).
    private static ResolvedPackage? SingleInjectPackage(InjectPolicy inject, string packageId)
    {
        ResolvedPackage? found = null;
        foreach (ResolvedPackage pkg in inject.Packages)
        {
            if (!string.Equals(pkg.Package.Id, packageId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (found is not null)
            {
                return null;
            }

            found = pkg;
        }

        return found;
    }

    // The package's real directory when it is exactly <RealTempRoot>/policy/<id>/<version>,
    // else null.
    private static string? InjectPackageRoot(InjectPolicy inject, ResolvedPackage package, string packageId,
        string version)
    {
        if (inject.RealTempRoot is not { Length: > 0 } realTempRoot
            || PathHelper.ResolveFinal(package.PackageDirectory) is not { Length: > 0 } packageRoot
            || !IsResolvedUnderRoot(packageRoot, realTempRoot))
        {
            return null;
        }

        string[] segments = PathHelper.SplitSegments(Path.GetRelativePath(realTempRoot, packageRoot));
        return segments.Length is 3
            && string.Equals(segments[0], "policy", StringComparison.Ordinal)
            && string.Equals(segments[1], packageId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(segments[2], version, StringComparison.OrdinalIgnoreCase)
                ? packageRoot
                : null;
    }

    // The resolved path is the real form of one of the package's own analyzer dlls.
    private static bool IsOneOfPackageAnalyzerDlls(ResolvedPackage package, string resolved)
    {
        foreach (string dll in package.AnalyzerDlls)
        {
            if (PathHelper.ResolveFinal(dll) is { } real && string.Equals(real, resolved, TrustRoots.PathComparison))
            {
                return true;
            }
        }

        return false;
    }

    // The exact-path shape check of IsTrustedOwnAnalyzerPath, which
    // IsTrustedYamlDotNetPath reaches through delegation (the package's own
    // analyzer dlls, and the third-party dll the architecture analyzer packs
    // alongside): reject a `.` or `..` segment, or (on Unix) a backslash (#841),
    // before any normalisation (same reason as IsTrustedAnalyzerPath), then
    // resolve, refuse anything under the repository, require the exact dll
    // name, and accept only the cache location verified by
    // IsAtTrustedOwnAnalyzerLocation.
    private static bool MatchesTrustedOwnAnalyzerShape(string path, TrustRoots trust, string repositoryRoot,
        string dllName)
    {
        if (PathHelper.HasUntrustedSpelling(path))
        {
            return false;
        }

        if (TrustRoots.ResolvedOutside(path, repositoryRoot) is not { } resolved)
        {
            return false;
        }

        if (!string.Equals(Path.GetFileName(resolved), dllName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return IsAtTrustedOwnAnalyzerLocation(resolved, trust, repositoryRoot, dllName);
    }

    // True if `resolved` is the trusted cache location of one of the package's own
    // analyzer dlls: <packagesRoot>/sy11a.analyzers/<embeddedVersion>/analyzers/
    // dotnet/cs/<dllName> (exact depth, exact segments).
    private static bool IsAtTrustedOwnAnalyzerLocation(string resolved, TrustRoots trust, string repositoryRoot,
        string dllName)
    {
        if (TrustRoots.ResolvedOutside(trust.PackagesRoot, repositoryRoot) is not { } packagesRoot)
        {
            return false;
        }

        if (!TrustRoots.IsAtOrUnder(resolved, packagesRoot))
        {
            return false;
        }

        string[] segments = PathHelper.SplitSegments(Path.GetRelativePath(packagesRoot, resolved));
        return segments.Length is 6
            && string.Equals(segments[0], PackageName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(segments[1], AuditedSdk.PackageVersion, StringComparison.OrdinalIgnoreCase)
            && IsOwnAnalyzerSegments(segments[2..], dllName);
    }

    private static bool IsInTreeOwnAnalyzer(string repositoryRoot, string normalized, string inTreeProjectDir,
        string dllName)
    {
        string inTreeRoot = PathHelper.NormalizeAbsolute(Path.Combine(repositoryRoot, inTreeProjectDir.Replace('/', Path.DirectorySeparatorChar)));
        if (!normalized.StartsWith(inTreeRoot + "/", TrustRoots.PathComparison)
            && !string.Equals(normalized, inTreeRoot, TrustRoots.PathComparison))
        {
            return false;
        }

        // only build output: bin or obj underneath the project, and the file
        // must be named exactly <dllName> (per M4 review 3 nit 12). Without
        // the filename check, any untracked DLL written under bin/obj would be trusted as
        // a package-own analyzer.
        string relative = Path.GetRelativePath(inTreeRoot, normalized);
        string[] segments = PathHelper.SplitSegments(relative);
        return segments.Length >= 3
            && (string.Equals(segments[0], "bin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(segments[0], "obj", StringComparison.OrdinalIgnoreCase))
            && string.Equals(Path.GetFileName(normalized), dllName, StringComparison.OrdinalIgnoreCase);
    }

    // A path that must not be redirected onto the repository: any recorded trust root that
    // differs from the lint-side value is consumer-controlled and a SY-BUILDPROP signal.
    public static (string Name, string Expected, string Actual)[] MismatchedTrustRoots(
        TrustRoots trust, CompiledProject project)
    {
        ArgumentNullException.ThrowIfNull(trust);
        ArgumentNullException.ThrowIfNull(project);

        List<(string, string, string)> mismatches = [];
        string? recordedPackages = GetProperty(project, Properties.NuGetPackageRoot);
        if (IsMismatchedRoot(recordedPackages, trust.PackagesRoot))
        {
            mismatches.Add(("NuGetPackageRoot", trust.PackagesRoot, recordedPackages));
        }

        string? recordedNetCore = GetProperty(project, Properties.NetCoreRoot);
        if (IsMismatchedRoot(recordedNetCore, trust.NetCoreRoot))
        {
            mismatches.Add(("NetCoreRoot", trust.NetCoreRoot, recordedNetCore));
        }

        return [.. mismatches];
    }

    private static bool IsMismatchedRoot([NotNullWhen(true)] string? recorded, string trusted)
    {
        return !string.IsNullOrEmpty(recorded)
            && (PathHelper.HasUntrustedSpelling(recorded)
                || !PathsEqual(PathHelper.NormalizeAbsolute(recorded), PathHelper.NormalizeAbsolute(trusted)));
    }

    // Apply the _trustedAnalyzerShapes table to the resolved path. A match is:
    //   - id (segments[0]) matches one entry
    //   - version (segments[1]) matches the entry's version (the sy11a.analyzers
    //     EmbeddedVersionOnly entry requires the embedded Sy11aPackageVersion; the
    //     others require an exact literal version)
    //   - segments.Length equals the entry's exact depth
    //   - each segment matches the entry's per-position predicate
    // Any other layout (a side file, a wrong version, a different language, a nested
    // folder) is refused.
    private static bool MatchesTrustedAnalyzerShape(string resolved, string packagesRoot)
    {
        string relative = Path.GetRelativePath(packagesRoot, resolved);
        string[] segments = PathHelper.SplitSegments(relative);
        if (segments.Length < 2)
        {
            return false;
        }

        string id = segments[0];
        string version = segments[1];
        foreach (AnalyzerShape shape in _trustedAnalyzerShapes)
        {
            if (!string.Equals(id, shape.PackageId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!VersionMatches(shape, version))
            {
                continue;
            }

            if (segments.Length != shape.Depth)
            {
                continue;
            }

            // segments[0] (id) and segments[1] (version) were already matched above;
            // the per-segment predicate covers the layout from segment 2 onwards.
            bool allMatch = true;
            for (int i = 2; i < shape.Depth; i++)
            {
                if (!shape.SegmentMatches(i, segments[i]))
                {
                    allMatch = false;
                    break;
                }
            }

            if (allMatch)
            {
                return true;
            }
        }

        return false;
    }

    private static bool VersionMatches(AnalyzerShape shape, string version)
    {
        if (shape.EmbeddedVersionOnly)
        {
            return !string.IsNullOrEmpty(AuditedSdk.PackageVersion)
                && string.Equals(version, AuditedSdk.PackageVersion, StringComparison.OrdinalIgnoreCase);
        }

        return !string.IsNullOrEmpty(shape.ExactVersion)
            && string.Equals(version, shape.ExactVersion, StringComparison.OrdinalIgnoreCase);
    }

    public static string? GetProperty(CompiledProject project, string name)
        => project.Properties.TryGetValue(name, out string? value) ? value : null;

    private static bool PathsEqual(string a, string b)
    {
        string na = PathHelper.NormalizeAbsolute(a);
        string nb = PathHelper.NormalizeAbsolute(b);
        if (na.EndsWith('/', StringComparison.Ordinal))
        {
            na = na[..^1];
        }

        if (nb.EndsWith('/', StringComparison.Ordinal))
        {
            nb = nb[..^1];
        }

        return string.Equals(na, nb, TrustRoots.PathComparison);
    }

    // One trusted-analyzer shape definition. EmbeddedVersionOnly: when true, the
    // version segment is taken from AuditedSdk.PackageVersion rather than ExactVersion.
    // The SegmentMatches index is the absolute position in the path under
    // <packagesRoot>/<id>/<version>/. A predicate of "<band>" means the segment is
    // matched against the ^roslyn\d+\.\d+$ regex; a "a|b" pipe-separated value matches
    // either; a comma-separated value matches any of the dll names. Single literals
    // match exactly (case-insensitive).
    private sealed record AnalyzerShape(
        string PackageId,
        string? ExactVersion,
        int Depth,
        bool EmbeddedVersionOnly,
        Func<int, string> SegmentSpec)
    {
        public static AnalyzerShape PinnedDepth(string packageId, string exactVersion, int depth, Func<int, string> segmentSpec)
            => new(packageId, exactVersion, depth, EmbeddedVersionOnly: false, segmentSpec);

        public static AnalyzerShape EmbeddedVersion(string packageId, int depth, Func<int, string> segmentSpec)
            => new(packageId, ExactVersion: null, depth, EmbeddedVersionOnly: true, segmentSpec);

        public bool SegmentMatches(int index, string segment)
        {
            string spec = SegmentSpec(index);
            if (string.IsNullOrEmpty(spec))
            {
                return false;
            }

            if (spec is "<band>")
            {
                return BandRegex.IsMatch(segment);
            }

            // Two separator styles for the alternatives list:
            //   '|'  language/band alternatives, e.g. "cs|vb"
            //   ','  dll name alternatives, e.g. "Microsoft.CodeAnalysis.Analyzers.dll,Microsoft.CodeAnalysis.CSharp.Analyzers.dll"
            // The dll names can themselves contain '.' (never '|' or ',' in the names we
            // accept), so we can split on either character without ambiguity.
            string[] alternatives = spec.Split('|', ',');
            foreach (string alt in alternatives)
            {
                string trimmed = alt.Trim();
                if (string.Equals(trimmed, segment, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
