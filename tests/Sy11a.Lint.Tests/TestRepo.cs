using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// A temporary repository root with source files and SARIF logs shaped like the C# compiler's. This part starts no process
/// and is linked into the small tier; the git part (<c>TestRepo.Git.cs</c>) stays in the large tier.
/// </summary>
internal sealed partial class TestRepo : IDisposable
{
    private const string MainConfigName = "Sy11a.Analyzers.globalconfig";
    private const string TestProjectsConfigName = "Sy11a.Analyzers.TestProjects.globalconfig";
    private const string ForeignXunitAnalyzersVersion = "2.3.0";

    public const string TierSmallListName = "BannedSymbols.Sy11a.TierSmall.txt";
    public const string TierMediumListName = "BannedSymbols.Sy11a.TierMedium.txt";
    public const string TestProjectsListName = "BannedSymbols.Sy11a.TestProjects.txt";
    public const string ProductionListName = "BannedSymbols.Production.txt";

    /// <summary>
    /// The rules the allowlisted DiagnosticSuppressors may silence, each gated at error: the catalog of the suppression tests.
    /// </summary>
    internal static readonly (string Id, string Severity)[] SuppressibleRules =
        [("CA1515", "error"), ("MA0182", "error"), ("CA1822", "error"), ("IDE0058", "error"), ("CA1507", "error"), ("CA5391", "error"), ("CA1862", "error"), ("VSTHRD202", "error"), ("MA0053", "error"), ("CA1852", "error")];

    private readonly List<CompiledProject> _projects = [];
    private readonly Dictionary<string, string> _generatedConfigs = [with(StringComparer.Ordinal)];
    private readonly HashSet<string> _unrepaired = [with(StringComparer.Ordinal)];

    public TestRepo()
    {
        Root = Directory.CreateTempSubdirectory("sy11a-lint-").FullName;
        Outside = Directory.CreateTempSubdirectory("sy11a-outside-").FullName;

        PackagesRoot = Path.Combine(Outside, "packages");
        NetCoreRoot = Path.Combine(Outside, "dotnet");
        PackageDir = Path.Combine(PackagesRoot, "sy11a.analyzers", AuditedSdk.PackageVersion, "buildTransitive");
        InstallPackageFiles(PackageDir);
        _ = Directory.CreateDirectory(NetCoreRoot);

        Trust = new TrustRoots(PackagesRoot, NetCoreRoot, AuditedSdk.Version, Root);
        File.WriteAllText(Path.Combine(Root, "global.json"), GlobalJson(AuditedSdk.Version));
        // A project file kept outside the repository still resolves an audited global.json.
        File.WriteAllText(Path.Combine(Outside, "global.json"), GlobalJson(AuditedSdk.Version));
    }

    public string Root { get; }

    public string Outside { get; }

    /// <summary>
    /// The machine's packages folder, outside <see cref="Root"/>, holding the audited package version.
    /// </summary>
    public string PackagesRoot { get; }

    public string NetCoreRoot { get; }

    /// <summary>
    /// <c>&lt;PackagesRoot&gt;/sy11a.analyzers/&lt;audited version&gt;/buildTransitive</c> with the real, hash-equal globalconfigs.
    /// </summary>
    public string PackageDir { get; }

    public string MainConfigPath => Path.Combine(PackageDir, MainConfigName);

    /// <summary>
    /// The lint-side trust roots <see cref="Build"/> passes; replace it to model a broken install.
    /// </summary>
    public TrustRoots Trust { get; set; }

    public bool SelfPolicy { get; set; }

    public static string GlobalJson(string version, string rollForward = "latestPatch") =>
        $$"""{ "sdk": { "version": "{{version}}", "rollForward": "{{rollForward}}" } }""";

    /// <summary>
    /// Copies the package's real globalconfigs next to each other so their SHA-256 equals the hashes embedded in the lint.
    /// </summary>
    public static void InstallPackageFiles(string packageDir)
    {
        string source = Path.Combine(RepositoryRoot.Find(), "src", "Sy11a.Analyzers", "buildTransitive");
        _ = Directory.CreateDirectory(packageDir);
        foreach (string name in new[] { MainConfigName, TestProjectsConfigName, TierSmallListName, TierMediumListName, TestProjectsListName, ProductionListName })
        {
            File.Copy(Path.Combine(source, name), Path.Combine(packageDir, name), overwrite: true);
        }
    }

    /// <summary>
    /// The analyzer paths a healthy build records for the package: every required policy dll at its trusted location.
    /// </summary>
    public IReadOnlyList<string> HealthyAnalyzers()
    {
        return
        [
            PackageFile("meziantou.analyzer", PackageLocation.MeziantouAnalyzerVersion, "analyzers", "dotnet", "roslyn4.7", "cs", "Meziantou.Analyzer.dll"),
            PackageFile("roslynator.analyzers", PackageLocation.RoslynatorAnalyzersVersion, "analyzers", "dotnet", "roslyn4.7", "cs", "Roslynator.CSharp.Analyzers.dll"),
            PackageFile("microsoft.visualstudio.threading.analyzers", PackageLocation.VsThreadingAnalyzersVersion, "analyzers", "cs", "Microsoft.VisualStudio.Threading.Analyzers.CSharp.dll"),
            PackageFile("microsoft.codeanalysis.bannedapianalyzers", PackageLocation.BannedApiAnalyzersVersion, "analyzers", "dotnet", "cs", "Microsoft.CodeAnalysis.CSharp.BannedApiAnalyzers.dll"),
            Path.Combine(NetCoreRoot, "sdk", AuditedSdk.Version, "Analyzers", "cs", "Microsoft.CodeAnalysis.CSharp.NetAnalyzers.dll"),
            Sy11aAnalyzer("Sy11a.Analyzers.Suppressors.dll"),
            Sy11aAnalyzer("Sy11a.Analyzers.TestGate.dll"),
            Sy11aAnalyzer("Sy11a.Analyzers.Policy.dll"),
            Sy11aAnalyzer("Sy11a.Analyzers.Architecture.dll"),
            Sy11aAnalyzer("Sy11a.Metrics.dll"),
            Sy11aAnalyzer("YamlDotNet.dll"),
            PackageFile("xunit.analyzers", ForeignXunitAnalyzersVersion, "analyzers", "dotnet", "cs", "xunit.analyzers.dll"),
        ];
    }

    // A file of a package in the packages root: the package folder, its version and the path inside the package.
    private string PackageFile(string package, string version, params string[] inside)
        => Path.Combine([PackagesRoot, package, version, .. inside]);

    // A dll of the Sy11a analyzer package at the audited package version.
    private string Sy11aAnalyzer(string dll)
        => PackageFile("sy11a.analyzers", AuditedSdk.PackageVersion, "analyzers", "dotnet", "cs", dll);

    /// <summary>
    /// The properties a healthy build of a package consumer records (the same values the lint-side trust roots hold).
    /// </summary>
    public Dictionary<string, string> HealthyProperties(string projectName = "App")
    {
        string generated = GeneratedCodeConfigPath(projectName);
        WriteGeneratedCodeConfig(generated, []);
        return new(StringComparer.OrdinalIgnoreCase)
        {
            ["Sy11aAnalyzersVersion"] = AuditedSdk.PackageVersion,
            ["Sy11aAuditedSdkVersion"] = AuditedSdk.Version,
            ["Sy11aAnalyzersPackageDir"] = PackageDir,
            ["NETCoreSdkVersion"] = AuditedSdk.Version,
            ["NuGetPackageRoot"] = PackagesRoot,
            ["NetCoreRoot"] = NetCoreRoot,
            ["Sy11aSdkDirVersion"] = AuditedSdk.Version,
            ["Sy11aGeneratedCodeConfigFile"] = generated,
        };
    }

    /// <summary>
    /// Gives a project the healthy policy record: package applied, trusted analyzers, audited SDK.
    /// </summary>
    public CompiledProject WithHealthyPolicy(CompiledProject project)
    {
        return project with
        {
            Properties = HealthyProperties(project.ProjectName),
            ConfigFiles = [MainConfigPath, GeneratedCodeConfigPath(project.ProjectName)],
            PackageReferences = ["Sy11a.Analyzers"],
            Analyzers = [.. HealthyAnalyzers()],
            AdditionalFiles = [Path.Combine(PackageDir, ProductionListName)],
        };
    }

    /// <summary>
    /// Where a healthy project's package-generated <c>generated_code</c> editorconfig sits (outside <see cref="Root"/>, like the
    /// package's own files, so the repository scans do not list it).
    /// </summary>
    public string GeneratedCodeConfigPath(string projectName) =>
        Path.Combine(Outside, "obj", projectName + ".Sy11aGeneratedCode.globalconfig");

    /// <summary>
    /// The content the package's inline task writes for these compile items: <c>is_global = true</c>, then a section per item
    /// with <c>true</c> for an EF migration file name and <c>false</c> for every other file ('\n' line ends).
    /// </summary>
    public static string GeneratedCodeConfigContent(IEnumerable<string> compileFiles)
    {
        StringBuilder content = new("is_global = true\n");
        foreach (string file in compileFiles)
        {
            string section = file.Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("*", "\\*", StringComparison.Ordinal)
                .Replace("?", "\\?", StringComparison.Ordinal)
                .Replace("[", "\\[", StringComparison.Ordinal)
                .Replace("]", "\\]", StringComparison.Ordinal)
                .Replace("{", "\\{", StringComparison.Ordinal)
                .Replace("}", "\\}", StringComparison.Ordinal)
                .Replace(",", "\\,", StringComparison.Ordinal)
                .Replace("#", "\\#", StringComparison.Ordinal);
            string value = IsEfMigrationFileName(Path.GetFileName(file)) ? "true" : "false";
            _ = content.Append('[').Append(section).Append("]\n").Append("generated_code = ").Append(value).Append('\n');
        }

        return content.ToString();
    }

    private static bool IsEfMigrationFileName(string fileName) => EfMigrationFileNameRegex.IsMatch(fileName);

    [GeneratedRegex(@"^(\d{14}_[A-Za-z_][A-Za-z0-9_-]*(\.Designer)?|[A-Za-z_][A-Za-z0-9_]*ModelSnapshot)\.cs$", RegexOptions.CultureInvariant | RegexOptions.ECMAScript, matchTimeoutMilliseconds: 1000)]
    private static partial Regex EfMigrationFileNameRegex { get; }

    private void WriteGeneratedCodeConfig(string path, IEnumerable<string> compileFiles)
    {
        string content = GeneratedCodeConfigContent(compileFiles);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        _generatedConfigs[path] = content;
    }

    /// <summary>
    /// A project whose build did not feed the package's generated-code file to the compiler: <see cref="Build"/> leaves it
    /// out of the config files (and otherwise adds it back for a project whose test replaced them).
    /// </summary>
    public void LeaveGeneratedCodeConfigOutOfConfigFiles(string projectName) => _ = _unrepaired.Add(projectName);

    // A healthy project's generated-code file follows the compile items its test gives it and stays among its config files,
    // unless the test changed the file or asked for it to be left out.
    public void SyncGeneratedCodeConfigs()
    {
        for (int i = 0; i < _projects.Count; i++)
        {
            CompiledProject project = _projects[i];
            if (!project.Properties.TryGetValue("Sy11aGeneratedCodeConfigFile", out string? path)
                || !_generatedConfigs.TryGetValue(path, out string? written)
                || !File.Exists(path)
                || File.ReadAllText(path) != written)
            {
                continue;
            }

            WriteGeneratedCodeConfig(path, project.CompileFiles);
            bool left = _unrepaired.Contains(project.ProjectName);
            bool listed = project.ConfigFiles.Contains(path, StringComparer.Ordinal);
            if (left && listed)
            {
                _projects[i] = project with { ConfigFiles = [.. project.ConfigFiles.Where(f => !string.Equals(f, path, StringComparison.Ordinal))] };
            }
            else if (!left && !listed)
            {
                _projects[i] = project with { ConfigFiles = [.. project.ConfigFiles, path] };
            }
        }
    }

    public IReadOnlyList<CompiledProject> Projects => _projects;

    public string WriteSource(string relativePath, params string[] lines)
    {
        string full = Path.Combine(Root, relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllLines(full, lines);
        return full;
    }

    /// <summary>
    /// Adds the healthy project App (net10.0) whose build reports <paramref name="ruleId"/> at <c>src/A.cs:3:5</c>, suppressed
    /// by <paramref name="suppressions"/>; <paramref name="analyzers"/>, when given, replaces the analyzer paths the build recorded.
    /// </summary>
    internal void AddSuppressed(string ruleId, IReadOnlyList<string>? analyzers, params DiagSuppression[] suppressions)
    {
        string file = WriteSource("src/A.cs", "class A { }");
        Diag diag = new(ruleId, "warning", file, 3, 5, Suppressions: suppressions);
        _ = analyzers is null
            ? AddProject("App", "net10.0", diag)
            : AddWith("App", "net10.0", p => p with { Analyzers = analyzers }, diag);
    }

    /// <summary>
    /// Builds the report and returns the message of its one SY-SUPPRESS finding, or null when it holds none.
    /// </summary>
    public string? BuildSuppressRefusal()
    {
        Finding[] suppress = [.. Build().Findings.Where(f => f.RuleId is "SY-SUPPRESS")];
        return suppress.Length is 0 ? null : Assert.Single(suppress).Message;
    }

    public string FullPath(string relativePath) => Path.Combine(Root, relativePath);

    public string OutsidePath(string name) => Path.Combine(Outside, name);

    // #867: a package-relative spelling whose `..` follows a link into the outside tree (kind "link") or a missing directory;
    // intake keeps such a spelling raw.
    public string PackageSpellingBehind(string kind, string tail)
    {
        string evil = Path.Combine(Outside, "evil", "sub");
        _ = Directory.CreateDirectory(evil);
        if (kind is "link")
        {
            _ = Directory.CreateSymbolicLink(Path.Combine(PackageDir, "lnk"), evil);
        }

        return $"{PackageDir}/{(kind is "link" ? "lnk" : "nothere")}/../{tail}";
    }


    public CompiledProject AddProject(string name, string tfm, params Diag[] diagnostics)
        => AddRaw(name, tfm, BuildLog(diagnostics));

    /// <summary>
    /// Replaces the most recently added project with what <paramref name="configure"/> returns.
    /// </summary>
    public void ReconfigureLast(Func<CompiledProject, CompiledProject> configure) => _projects[^1] = configure(_projects[^1]);

    /// <summary>
    /// Adds a project without diagnostics and lets the caller set the recorded members the scanners read.
    /// </summary>
    public CompiledProject AddScanned(string name, string tfm, Func<CompiledProject, CompiledProject> configure)
    {
        CompiledProject project = configure(AddProject(name, tfm));
        _projects[^1] = project;
        return project;
    }

    /// <summary>
    /// Adds a healthy project with diagnostics and lets the caller change what the build recorded.
    /// </summary>
    public CompiledProject AddWith(string name, string tfm, Func<CompiledProject, CompiledProject> configure, params Diag[] diagnostics)
    {
        CompiledProject project = configure(AddProject(name, tfm, diagnostics));
        _projects[^1] = project;
        return project;
    }

    /// <summary>
    /// A catalog whose rules carry the given decision severities (<c>error</c> gates the rule, <c>none</c> does not).
    /// </summary>
    public static RuleCatalog CatalogOf(params (string Id, string Severity)[] rules)
    {
        JsonArray entries = [];
        foreach ((string id, string severity) in rules)
        {
            entries.Add(new JsonObject
            {
                ["id"] = id,
                ["title"] = "Title of " + id,
                ["decision"] = new JsonObject { ["severity"] = severity },
            });
        }

        return RuleCatalog.Parse(new JsonObject { ["rules"] = entries }.ToJsonString());
    }

    public static string[] PropsWith(params string[] lines) =>
        ["<Project>", "  <PropertyGroup>", .. lines, "  </PropertyGroup>", "</Project>"];

    public CompiledProject AddRaw(string name, string tfm, string? content)
    {
        string path = Path.Combine(Root, "artifacts", name + "." + tfm + ".sarif");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (content is not null)
        {
            File.WriteAllText(path, content);
        }

        CompiledProject project = WithHealthyPolicy(new CompiledProject(name, tfm, path));
        _projects.Add(project);
        return project;
    }

    /// <summary>
    /// Adds a project that records nothing about the package, the analyzers or the SDK (a build that applied no policy).
    /// </summary>
    public CompiledProject AddBare(string name, string tfm, Func<CompiledProject, CompiledProject>? configure = null)
    {
        CompiledProject project = new(name, tfm, Path.Combine(Root, "artifacts", name + "." + tfm + ".sarif"));
        _ = Directory.CreateDirectory(Path.GetDirectoryName(project.SarifPath)!);
        File.WriteAllText(project.SarifPath, BuildLog([]));
        if (configure is not null)
        {
            project = configure(project);
        }

        _projects.Add(project);
        return project;
    }

    /// <summary>
    /// The catalog <see cref="Build"/> uses; empty by default so the titles in the logs stay visible.
    /// </summary>
    public RuleCatalog Catalog { get; set; } = RuleCatalog.Parse(/*lang=json,strict*/ """{"rules":[]}""");

    /// <summary>
    /// What git tracks in <see cref="Root"/>; <see langword="null"/> (git unavailable) until the git part of this class
    /// (<c>TestRepo.Git.cs</c>, in the large tier only) tracks files.
    /// </summary>
    public TrackedFiles? Tracked { get; private set; }

    /// <summary>
    /// The per-run author-signature verdicts <see cref="Build"/> passes; <see langword="null"/> (no package is signature-trusted) by default.
    /// </summary>
    public PackageSignatureTrust.Cache? SignatureTrust { get; set; }

    /// <summary>
    /// The build logger's record <see cref="Build"/> passes; <see langword="null"/> (no compiler checks, no cross-check) by default.
    /// </summary>
    public BuildEvidence? Evidence { get; set; }

    /// <summary>
    /// The profile-mode trust input <see cref="Build"/> passes; <see langword="null"/> (the 0001 behaviour) by default.
    /// </summary>
    internal InjectPolicy? Inject { get; set; }

    /// <summary>
    /// The compiler-audit source <see cref="Build"/> passes to the report builder; dotnet by default.
    /// </summary>
    internal CompilerAuditSource AuditSource { get; set; } = CompilerAuditSource.Dotnet;

    /// <summary>
    /// Whether the build came from the live logger, so a list without a compile-time hash is refused; false by default.
    /// </summary>
    internal bool RequireCompileTimeHashes { get; set; }

    /// <summary>
    /// The resolved MSBuild root <see cref="Build"/> passes when <see cref="AuditSource"/> is msbuild; <see langword="null"/> by default.
    /// </summary>
    internal string? MsBuildRoot { get; set; }

    /// <summary>
    /// The run directory <see cref="Build"/> passes, outside <see cref="Root"/>; the lint writes its SARIFs there.
    /// </summary>
    public string RunDir
    {
        get
        {
            string dir = Path.Combine(Outside, "run");
            _ = Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>
    /// Adds a healthy project whose SARIF is a <c>&lt;guid&gt;.sarif</c> in <see cref="RunDir"/> and whose project file is
    /// <c>&lt;name&gt;/&lt;name&gt;.csproj</c> below <see cref="Root"/>, the way a real build records it. A <paramref name="sarifPath"/>
    /// puts the SARIF somewhere else; an empty one records a build without an ErrorLog (no file).
    /// </summary>
    public CompiledProject AddRecorded(string name, string tfm, string? sarifPath = null, params Diag[] diagnostics)
    {
        string sarif = sarifPath ?? Path.Combine(RunDir, Guid.NewGuid().ToString("D") + ".sarif");
        if (sarif.Length > 0)
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(sarif)!);
            File.WriteAllText(sarif, BuildLog(diagnostics));
        }

        CompiledProject project = WithHealthyPolicy(new CompiledProject(name, tfm, sarif, FullPath(Path.Combine(name, name + ".csproj"))));
        _projects.Add(project);
        return project;
    }

    /// <summary>
    /// The audited SDK's compiler as the lint expects to find it: <c>&lt;NetCoreRoot&gt;/sdk/&lt;version&gt;/Roslyn/...</c>.
    /// </summary>
    public string AuditedRoslyn(params string[] relative) =>
        Path.Combine([NetCoreRoot, "sdk", AuditedSdk.Version, "Roslyn", .. relative]);

    /// <summary>
    /// The <c>Csc</c> call a healthy build records for a project: the audited task assembly, the audited compiler and the
    /// lint's own ErrorLog.
    /// </summary>
    public BuildEvidenceTask HealthyCsc(CompiledProject project)
    {
        BuildEvidenceTaskParameter[] inputs = project.SarifPath.Length is 0 ? [] : [EvidenceBuilder.Parameter("ErrorLog", project.SarifPath + ",version=2.1")];
        return EvidenceBuilder.Csc(
            AuditedRoslyn("Microsoft.Build.Tasks.CodeAnalysis.dll"),
            AuditedRoslyn("bincore", "csc") + " /noconfig /errorlog:" + project.SarifPath,
            inputs);
    }

    /// <summary>
    /// Whether <see cref="Build"/> reports a build that ran unsandboxed on this platform (decision 0009).
    /// </summary>
    public bool UnsandboxedPlatform { get; set; }

    /// <summary>
    /// The scan-time snapshot of the config files <see cref="Build"/> hands the report (issue #572); null leaves the report to read the disk.
    /// </summary>
    public ConfigFileSnapshot? ConfigFiles { get; set; }

    /// <summary>
    /// The SY-LAYOUT root <see cref="Build"/> passes; <see langword="null"/> (the layout check measures nothing) by default.
    /// </summary>
    public string? LayoutRoot { get; set; }

    /// <summary>
    /// The direct dependents per project <see cref="Build"/> passes to SY-LAYOUT; <see langword="null"/> by default.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? ProjectDependents { get; set; }

    /// <summary>
    /// The report of one project "App" in a full run that lists the given other configurations.
    /// </summary>
    public CheckReport BuildFullRun(IReadOnlyList<RunOtherConfiguration>? otherConfigurations)
    {
        _ = AddProject("App", "net10.0");
        CheckRunInfo run = new(
            "full", BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: 1.5,
            OtherConfigurations: otherConfigurations);

        return Build() with { Run = run };
    }

    public CheckReport Build(params ToolProblem[] extra)
    {
        SyncGeneratedCodeConfigs();
        if (Evidence is not null)
        {
            return ReportBuilder.Build(Root, _projects, extra, Catalog, Tracked, Trust, SelfPolicy, SignatureTrust, Evidence, RunDir, Inject, AuditSource, MsBuildRoot, UnsandboxedPlatform, ConfigFiles,
                layoutRoot: LayoutRoot, projectDependents: ProjectDependents, requireCompileTimeHashes: RequireCompileTimeHashes);
        }

        // Without a record of its own the logger "saw" exactly what each SARIF reports, and no project has a Csc entry.
        // A project the logger has something to say about needs a path to be attributed to.
        List<CompiledProject> projects = [.. _projects.Select(p => WithAttributablePath(p))];
        BuildEvidence echo = EvidenceBuilder.Record([], projects.SelectMany(p => LoggerView(p)));
        return ReportBuilder.Build(Root, projects, extra, Catalog, Tracked, Trust, SelfPolicy, SignatureTrust, echo, string.Empty, Inject, AuditSource, MsBuildRoot, UnsandboxedPlatform, ConfigFiles,
                layoutRoot: LayoutRoot, projectDependents: ProjectDependents, requireCompileTimeHashes: RequireCompileTimeHashes);
    }

    private CompiledProject WithAttributablePath(CompiledProject project)
    {
        bool needsPath = project.ProjectPath is null && LoggerView(project).Any();
        return needsPath ? project with { ProjectPath = FullPath(Path.Combine(project.ProjectName, project.ProjectName + ".csproj")) } : project;
    }

    private static IEnumerable<BuildEvidenceDiagnostic> LoggerView(CompiledProject project)
    {
        JsonNode? results;
        try
        {
            results = JsonNode.Parse(File.ReadAllText(project.SarifPath))?["runs"]?[0]?["results"];
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return [];
        }

        return results is JsonArray array
            ? [.. array.OfType<JsonObject>().Where(r => r["suppressions"] is not JsonArray { Count: > 0 } && ((string?)r["level"] ?? "warning") is "error" or "warning").Select(r => LoggerDiagnostic(project, r))]
            : [];
    }

    private static BuildEvidenceDiagnostic LoggerDiagnostic(CompiledProject project, JsonObject result)
    {
        JsonNode? physical = result["locations"]?[0]?["physicalLocation"];
        string uri = (string?)physical?["artifactLocation"]?["uri"] ?? string.Empty;
        string file = uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ? new Uri(uri).LocalPath : uri;
        return EvidenceBuilder.Diagnostic(
            (string?)result["level"] ?? "warning",
            (string?)result["ruleId"] ?? string.Empty,
            file,
            (int?)physical?["region"]?["startLine"] ?? 0,
            (int?)physical?["region"]?["startColumn"] ?? 0,
            project.ProjectPath,
            project.TargetFramework);
    }

    /// <summary>
    /// The tool.driver.version of a real Roslyn 4.14 compiler; the Roslyn floor (R-022) reads it from every SARIF.
    /// </summary>
    public const string DefaultDriverVersion = "4.14.0-3.25262.10 (8edf7bf6)";

    public static string BuildLog(IEnumerable<Diag> diagnostics, string? driverVersion = DefaultDriverVersion)
    {
        List<Diag> diags = [.. diagnostics];
        JsonArray rules = [];
        foreach (string? id in diags.Select(d => d.RuleId).Distinct(StringComparer.Ordinal))
        {
            rules.Add(new JsonObject
            {
                ["id"] = id,
                ["shortDescription"] = new JsonObject { ["text"] = "Title of " + id },
                ["fullDescription"] = new JsonObject { ["text"] = "Full text of " + id },
                ["helpUri"] = "https://example.test/" + id,
            });
        }

        JsonArray results = [];
        foreach (Diag d in diags)
        {
            results.Add(BuildResult(d));
        }

        JsonObject driver = new() { ["name"] = "Microsoft (R) Visual C# Compiler", ["rules"] = rules };
        if (driverVersion is not null)
        {
            driver["version"] = driverVersion;
        }

        JsonObject log = new()
        {
            ["version"] = "2.1.0",
            ["runs"] = new JsonArray(new JsonObject
            {
                ["tool"] = new JsonObject { ["driver"] = driver },
                ["results"] = results,
            }),
        };
        return log.ToJsonString();
    }

    private static JsonObject BuildResult(Diag d)
    {
        JsonObject result = new()
        {
            ["ruleId"] = d.RuleId,
            ["message"] = new JsonObject { ["text"] = d.Message },
        };
        if (d.Level is not null)
        {
            result["level"] = d.Level;
        }

        if (!d.NoLocation)
        {
            result["locations"] = new JsonArray(new JsonObject
            {
                ["physicalLocation"] = new JsonObject
                {
                    ["artifactLocation"] = new JsonObject { ["uri"] = new Uri(d.File).AbsoluteUri },
                    ["region"] = new JsonObject
                    {
                        ["startLine"] = d.Line,
                        ["startColumn"] = d.Column,
                        ["endLine"] = d.Line,
                        ["endColumn"] = d.Column + 1,
                    },
                },
            });
        }

        if (d.Suppressions is not null)
        {
            result["suppressions"] = new JsonArray([.. d.Suppressions.Select(s => BuildSuppression(s))]);
        }
        else if (d.Suppressed)
        {
            result["suppressions"] = new JsonArray(new JsonObject { ["kind"] = "inSource" });
        }

        return result;
    }

    private static JsonObject BuildSuppression(DiagSuppression suppression)
    {
        JsonObject node = new() { ["kind"] = "inSource" };
        if (suppression.Justification is not null)
        {
            node["justification"] = suppression.Justification;
        }

        if (suppression.SuppressionType is not null)
        {
            node["properties"] = new JsonObject { ["suppressionType"] = suppression.SuppressionType };
        }

        return node;
    }

    public void Dispose()
    {
        Directory.Delete(Root, recursive: true);
        Directory.Delete(Outside, recursive: true);
    }
}
