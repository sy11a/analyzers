using System.Collections.Frozen;
using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

// Plan 0001 M7, T72: build the lint's CompiledProjects from the MSBuild logger's
// BuildEvidence record. Replaces the per-project *.txt manifest reader that
// previously parsed the targets file's manifest: the lint now reads the compiler
// evidence from the MSBuild logger's BuildEvidence record, and the SARIF findings
// themselves are still pulled from the SARIF files the Csc task wrote - the logger
// sees the SARIF it was meant to write, and a separate cross-check in this layer
// (EvidenceCrossCheck) compares the two.
//
// One CompiledProject per record project entry that has exactly one Csc task. An
// entry with more than one Csc is a SY-BUILDLOG tool problem (a project that runs
// Csc twice in one context shape has ambiguous compile evidence). An entry with no
// Csc is skipped silently. A reader problem makes the caller report it as
// SY-BUILDLOG and pass an empty list forward; the caller decides whether
// SY-BUILDLOG is a retryable failure (CheckCommand does) or not.
//
// ProjectName is the project file name without extension. TargetFramework is the
// entry's own TargetFramework (the Csc input carries no TargetFramework; the
// entry's key is the build-time value the build attribute used). ProjectPath is
// the entry's path (the project file). The Csc inputs feed most CompiledProject
// fields; SarifPath comes from the Csc ErrorLog input with any trailing
// `,version=...` stripped. A Csc that ran without an ErrorLog is kept with
// SarifPath="" (the ErrorLog check raises SY-BUILDPROP for it; T73/T74 no longer
// rely on dropping the project).
internal static class BuildEvidenceProjects
{
    private const string CscTaskName = "Csc";

    private static readonly char[] _listSeparatorChars = [';', ','];

    // The two property names whose evaluated values are listed under
    // IntermediateDirectories (BaseIntermediateOutputPath and IntermediateOutputPath),
    // in declaration order. The list is constant for the life of the process, so a
    // static readonly field is the right shape.
    private static readonly string[] _intermediateDirectoryPropertyNames =
    [
        "BaseIntermediateOutputPath",
        "IntermediateOutputPath",
    ];

    // #1246 ruling 3: the evaluated properties that are joined into paths, so
    // CopyEvaluatedProperties keeps them trimmed (M7, T74); every other
    // recorded value is kept verbatim.
    private static readonly FrozenSet<string> _trimmedPathPropertyNames =
        new[]
        {
            "MSBuildProjectDirectory",
            "MSBuildBinPath",
            "IntermediateOutputPath",
            "OutDir",
            "BaseIntermediateOutputPath",
            "BaseOutputPath",
            "Sy11aGeneratedCodeConfigFile",
            "GeneratedMSBuildEditorConfigFile",
            "NuGetPackageRoot",
            "NetCoreRoot",
            "RestorePackagesPath",
            "Sy11aAnalyzersPackageDir",
        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    // The run-time inputs the SYT/SYG analyzers read; their values come from the
    // editorconfig task's PropertyItems Value metadata (the Csc compiler-side value)
    // when the property item names it, falling back to the evaluated value when not.
    // _propertyItemValue is checked in src/Sy11a.Analyzers/buildTransitive/: the tier
    // and the shape facts are all CompilerVisibleProperty there. Sy11aTestSupport is
    // lint-read only (SY-TIERROLE), but it travels the same way.
    private static readonly FrozenSet<string> _compilerVisiblePropertyValueSet =
        new[]
        {
            "IsTestProject",
            "IsTestingPlatformApplication",
            "Sy11aTestTier",
            "Sy11aTestSupport",
            "Sy11aShapeComputed",
            "Sy11aShapeHasXunit3",
            "Sy11aShapeXunit3Inline",
            "Sy11aShapeXunit3Version",
            "Sy11aShapeTargetFrameworks",
            "Sy11aShapeReferenceTargetFrameworks",
            "Sy11aShapeMtpProperties",
            "Sy11aShapeHasCoverletMtp",
            "Sy11aShapeCoverletMtpInline",
            "Sy11aShapeCoverletMtpVersion",
        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    // #923 (ruling of spec 0001, session 2026-10-27): liveLogger says the build
    // ran with the live logger (the dotnet build tool, profile or not), so the
    // record carries the build-time trust-path answers and every trust decision
    // below uses ONLY them - a missing entry, a null dictionary, or false keeps
    // the raw spelling, with no fallback to TrustPathPrefixes.Agree. False is
    // msbuild mode (BuildTool.Msbuild: the evidence is replayed from a binlog
    // after the build, no record), which keeps the lint-time probe - the
    // ruling's documented residual. The parameter is required (#923) so no
    // gate caller can silently fall into the probing mode.
    public static IReadOnlyList<CompiledProject> Build(
        BuildEvidence evidence,
        ICollection<ToolProblem> problems,
        bool liveLogger)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(problems);

        List<CompiledProject> projects = [];
        foreach (BuildEvidenceProject entry in evidence.Projects)
        {
            CompiledProject? project = BuildOne(entry, problems, liveLogger);
            if (project is not null)
            {
                projects.Add(project);
            }
        }

        projects.Sort(static (a, b) =>
        {
            int c = StringComparer.Ordinal.Compare(a.ProjectPath ?? string.Empty, b.ProjectPath ?? string.Empty);
            if (c is not 0)
            {
                return c;
            }

            return StringComparer.Ordinal.Compare(a.TargetFramework, b.TargetFramework);
        });
        return projects;
    }

    private static CompiledProject? BuildOne(BuildEvidenceProject entry,
        ICollection<ToolProblem> problems, bool liveLogger)
    {
        List<BuildEvidenceTask> cscTasks = [];
        BuildEvidenceTask? editorConfigTask = null;
        foreach (BuildEvidenceTask task in entry.Tasks)
        {
            if (string.Equals(task.TaskName, CscTaskName, StringComparison.OrdinalIgnoreCase))
            {
                cscTasks.Add(task);
            }
            else if (task.TaskName.StartsWith("GenerateMSBuildEditorConfig", StringComparison.OrdinalIgnoreCase)
                && editorConfigTask is null)
            {
                editorConfigTask = task;
            }
        }

        if (cscTasks.Count is 0)
        {
            return null;
        }

        if (cscTasks.Count > 1)
        {
            problems.Add(new ToolProblem(BuildEvidenceReader.ProblemId,
                $"{UntrustedSpellingNote.Neutralise(entry.ProjectPath)}: {cscTasks.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)} Csc tasks; expected one per project context"));
            return null;
        }

        // #1246 ruling 1: every project that compiles imports at least the
        // SDK's C# targets, so an entry with a compile and no import means the
        // import events were off. The lint anchors its build-file findings at
        // the imported files, so it fails closed instead of reading "imports
        // nothing".
        if (entry.Imports.Count is 0)
        {
            problems.Add(new ToolProblem(BuildEvidenceReader.ProblemId,
                $"{UntrustedSpellingNote.Neutralise(entry.ProjectPath)}: the record names no imports for the project; the import events were off"));
            return null;
        }

        BuildEvidenceTask csc = cscTasks[0];
        return ToCompiledProject(entry, csc, editorConfigTask, liveLogger);
    }

    // #1246 ruling 1 follow-up: the entry as far as its imports go - the
    // project path, the imports and the intermediate and output directories,
    // derived from the trimmed evaluated properties as ToCompiledProject
    // derives them (CopyEvaluatedProperties, ApplyBasePaths, then
    // IntermediateDirectories / OutputDirectories; the other property steps
    // touch none of the path properties these read) - for a caller that holds
    // the record, not the compiled project, and runs ImportedBuildFiles on it
    // (ProfileImportedChange). It needs no Csc task, so it reads every entry.
    internal static CompiledProject ImportScopeOf(BuildEvidenceProject entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Dictionary<string, string> properties = [with(StringComparer.OrdinalIgnoreCase)];
        CopyEvaluatedProperties(entry, properties);
        string projectDirectory = PropertyOrEmpty(properties, "MSBuildProjectDirectory");
        ApplyBasePaths(properties, projectDirectory);
        return new CompiledProject(Path.GetFileNameWithoutExtension(entry.ProjectPath), entry.TargetFramework, string.Empty, entry.ProjectPath)
        {
            IntermediateDirectories = IntermediateDirectories(properties, projectDirectory),
            OutputDirectories = OutputDirectories(properties, projectDirectory),
            Imports = entry.Imports,
        };
    }

    private static CompiledProject ToCompiledProject(BuildEvidenceProject entry, BuildEvidenceTask csc,
        BuildEvidenceTask? editorConfigTask, bool liveLogger)
    {
        string projectName = Path.GetFileNameWithoutExtension(entry.ProjectPath);
        string sarifPath = SarifPathOf(csc);
        Dictionary<string, string> properties = BuildProperties(entry, editorConfigTask, liveLogger);
        // Per M7 (T74): every property used to build a path is read from the
        // trimmed `properties` dictionary. A project file with a multi-line
        // `<MSBuildProjectDirectory>` (or any other directory property) would
        // otherwise feed leading/trailing whitespace into the
        // BuildEvidencePaths.Normalize join and produce paths with embedded
        // newlines.
        string projectDirectory = PropertyOrEmpty(properties, "MSBuildProjectDirectory");
        // #963: true when the lint-side join directory above is not the
        // spelling the logger judged its recorded answers with - see
        // BuildDirectoryDiffers below.
        bool buildDirectoryDiffers = BuildDirectoryDiffers(entry, projectDirectory);
        // #867: one per-project map spec -> trust path: NormalizeTrustPath
        // decides once per spelling, and the same spec reaches the decision from
        // both the item lists (ItemPaths / ConfigFilePaths) and the
        // InputFileHashes keys (NormalizedHashes); the map gives every consumer
        // the one decision made for a spelling. #923: in gate mode the decision
        // is the recorded answer of THIS Csc task (BuildOne has already rejected
        // an entry with more than one Csc, so there is exactly one set of
        // answers); msbuild mode ignores the record and probes.
        Dictionary<string, string> trustPaths = [with(StringComparer.Ordinal)];
        IReadOnlyDictionary<string, bool>? agreement = csc.TrustPathAgreement;
        // #867: ConfigFiles stays collapsed (non-trust consumers compare collapsed
        // paths); RawConfigSpellings keeps the raw spelling the trust rule kept
        // raw, for the config trust refusals.
        (List<string> configFiles, Dictionary<string, string> rawConfigSpellings) = ConfigFilePaths(
            TryGetParameter(csc, "AnalyzerConfigFiles"), projectDirectory, trustPaths, agreement, liveLogger,
            buildDirectoryDiffers);

        return new CompiledProject(projectName, entry.TargetFramework, sarifPath, entry.ProjectPath)
        {
            Properties = properties,
            NoWarn = SplitList(SpecOf(TryGetParameter(csc, "DisabledWarnings"))),
            WarningsNotAsErrors = SplitList(SpecOf(TryGetParameter(csc, "WarningsNotAsErrors"))),
            ConfigFiles = configFiles,
            CompileFiles = ItemPaths(TryGetParameter(csc, "Sources"), projectDirectory, trustPath: false, trustPaths,
                agreement, liveLogger, buildDirectoryDiffers),
            PackageReferences = PackageIds(entry.PackageReferences),
            VersionOverrides = PackageOverrides(entry.PackageReferences),
            Analyzers = ItemPaths(TryGetParameter(csc, "Analyzers"), projectDirectory, trustPath: true, trustPaths,
                agreement, liveLogger, buildDirectoryDiffers),
            AdditionalFiles = ItemPaths(TryGetParameter(csc, "AdditionalFiles"), projectDirectory, trustPath: true,
                trustPaths, agreement, liveLogger, buildDirectoryDiffers),
            RawConfigSpellings = rawConfigSpellings,
            InputFileHashes = NormalizedHashes(csc.InputFileHashes, projectDirectory, trustPaths, agreement,
                liveLogger, buildDirectoryDiffers),
            CompilerVisibleProperties = EditorConfigCompilerVisibleProperties(editorConfigTask),
            IntermediateDirectories = IntermediateDirectories(properties, projectDirectory),
            OutputDirectories = OutputDirectories(properties, projectDirectory),
            Imports = entry.Imports,
        };
    }

    // #963: the directory the logger joined every recorded trust answer with
    // is Path.GetDirectoryName of the recorded ProjectPath, EXACTLY AS GIVEN
    // (TrustPathAgreements / CompileInputHashes judge by that join), while the
    // lint joins with the trimmed evaluated MSBuildProjectDirectory (M7/T74
    // reads every path-building property from the trimmed dictionary). A
    // project directory whose name starts or ends with whitespace, or an
    // overridden MSBuildProjectDirectory, makes the two joined spellings
    // differ, and since #923 the lint would apply the recorded keep/collapse
    // answer to a spelling the logger never judged. Gate mode therefore fails
    // closed when they differ: relative specs keep the raw spelling and the
    // HasUntrustedSpelling refusals reject them, exactly like the
    // empty-project-directory case (RecordedPrefixesAgree and the NetCoreRoot
    // mirror in ApplyNetCoreRootFromMsbuildBinPath); msbuild mode probes and
    // never reads the flag. Equal directories keep today's behavior: the
    // record applies exactly as before.
    private static bool BuildDirectoryDiffers(BuildEvidenceProject entry, string projectDirectory)
    {
        return !string.Equals(Path.GetDirectoryName(entry.ProjectPath) ?? string.Empty,
            projectDirectory, StringComparison.Ordinal);
    }

    // SarifPath is the file the Csc task got as its ErrorLog input, with any
    // trailing `,version=...` stripped. The targets file writes `...sarif,version=2.1`;
    // Csc stores the path including the suffix in ErrorLog, the command line shows
    // the full string, and the lint reads it from the Csc input. A path may contain
    // commas, so the suffix strip uses LastIndexOf(",version=", OrdinalIgnoreCase),
    // not everything after the first comma. A Csc that ran without an ErrorLog
    // returns "" (the ErrorLog check raises SY-BUILDPROP for it).
    private static string SarifPathOf(BuildEvidenceTask csc)
    {
        BuildEvidenceTaskParameter? errorLog = TryGetParameter(csc, "ErrorLog");
        if (errorLog is null || errorLog.Items.Count is 0)
        {
            return string.Empty;
        }

        string raw = errorLog.Items[0].Spec;
        int versionAt = raw.LastIndexOf(",version=", StringComparison.OrdinalIgnoreCase);
        return versionAt < 0 ? raw : raw[..versionAt];
    }

    // Properties dictionary: union of (a) evaluated values, (b) editorconfig
    // PropertyItems Value overrides for CompilerVisibleProperty names the SYT/SYG
    // analyzers depend on, (c) NetCoreRoot and Sy11aSdkDirVersion derived from the
    // recorded MSBuildBinPath, (d) GeneratedMSBuildEditorConfigFile as a full path
    // (editorconfig FileName or SDK default), (e) Sy11aGeneratedCodeConfigFile,
    // BaseIntermediateOutputPath, BaseOutputPath as full paths when set, (f) the
    // Sy11aEval* tier captures (round-6 review of 0002 M1, should-fix 2), and (g)
    // empty-string defaults for every expected name the consumers (BypassScanner,
    // RepositoryChecks) read.
    private static Dictionary<string, string> BuildProperties(BuildEvidenceProject entry,
        BuildEvidenceTask? editorConfigTask, bool liveLogger)
    {
        Dictionary<string, string> properties = [with(StringComparer.OrdinalIgnoreCase)];

        CopyEvaluatedProperties(entry, properties);
        ApplyEditorConfigOverrides(editorConfigTask, properties);
        ApplyTierCaptures(entry, properties);
        // Per M7 (T74): the path-building helpers below combine property values
        // (MSBuildProjectDirectory, MSBuildBinPath, IntermediateOutputPath, OutDir,
        // BaseIntermediateOutputPath, BaseOutputPath, Sy11aGeneratedCodeConfigFile,
        // the editorconfig FileName) into a full path. They read from `properties`
        // (the trimmed copy) so a multi-line element with leading/trailing
        // whitespace does not break a `directory + "/" + segment` join.
        string projectDirectory = PropertyOrEmpty(properties, "MSBuildProjectDirectory");
        ApplyNetCoreRootFromMsbuildBinPath(properties, projectDirectory, entry.MsBuildBinPathAgrees,
            liveLogger, BuildDirectoryDiffers(entry, projectDirectory));
        ApplyGeneratedEditorConfig(entry, editorConfigTask, properties, projectDirectory);
        ApplyGeneratedCodeConfig(properties, projectDirectory);
        ApplyBasePaths(properties, projectDirectory);
        ApplyExpectedDefaults(properties);

        return properties;
    }

    private static void CopyEvaluatedProperties(BuildEvidenceProject entry,
        Dictionary<string, string> properties)
    {
        // #1246 ruling 3: an MSBuild property written as a multi-line or padded
        // element (`<AnalysisMode>\n  Minimum\n</AnalysisMode>`) is recorded
        // verbatim, and it is kept verbatim: MSBuild compares the untrimmed
        // value in a Condition, so a padded `true` is not `true` there, and a
        // check that reads a padded safe value as safe would be a bypass. Raw
        // is the default, so a flag added later is strict by default; a check
        // whose match PRODUCES a finding trims on its own side.
        //
        // Per M7 (T74) the path-building properties stay trimmed: they are
        // joined into full paths, and a newline in a joined path is not a
        // safety decision, only a broken path.
        foreach ((string name, string value) in entry.Properties)
        {
            properties[name] = _trimmedPathPropertyNames.Contains(name) ? value.Trim() : value;
        }
    }

    private static void ApplyEditorConfigOverrides(BuildEvidenceTask? editorConfigTask,
        Dictionary<string, string> properties)
    {
        Dictionary<string, string>? editorConfigValues = EditorConfigPropertyValues(editorConfigTask);
        if (editorConfigValues is null)
        {
            return;
        }

        // #1246 ruling 3: the compiler-visible property values from the
        // editorconfig task are kept verbatim, as CopyEvaluatedProperties keeps
        // the evaluated ones: the test flags pick the lenient role, and MSBuild
        // compares them untrimmed. The tier is trimmed by its consumers (the
        // package reads `$(Sy11aTestTier.Trim())`); the shape facts are
        // package-computed.
        foreach (string name in _compilerVisiblePropertyValueSet)
        {
            if (editorConfigValues.TryGetValue(name, out string? value))
            {
                properties[name] = value;
            }
        }
    }

    private static void ApplyTierCaptures(BuildEvidenceProject entry,
        Dictionary<string, string> properties)
    {
        // The Sy11aEval* tier captures are recorded next to the run-time
        // CompilerVisibleProperty values: the lint compares them so a build
        // target that flips a tier input between evaluation and the editorconfig
        // task is reported (SY-TIERLIST). They must read the evaluated value,
        // not the PropertyItems override the editorconfig task feeds the
        // compiler, so the source is `entry.Properties` (the logger record),
        // not the post-override `properties` dict. The captured value is raw
        // (#1246 ruling 3), as the run-time value is: a target that re-pads a
        // flag between evaluation and the editorconfig task is a real
        // difference, and SY-TIERLIST trims only the tier, as the package does.
        // The test-support flag is captured the same way: SY-TIERROLE reads the
        // pair to tell a declared test-support project from a production one.
        properties["Sy11aEvalIsTestProject"] = PropertyOrEmpty(entry.Properties, "IsTestProject");
        properties["Sy11aEvalIsTestingPlatformApplication"] = PropertyOrEmpty(entry.Properties, "IsTestingPlatformApplication");
        properties["Sy11aEvalTestTier"] = PropertyOrEmpty(entry.Properties, "Sy11aTestTier");
        properties["Sy11aEvalTestSupport"] = PropertyOrEmpty(entry.Properties, "Sy11aTestSupport");
    }

    private static void ApplyNetCoreRootFromMsbuildBinPath(Dictionary<string, string> properties,
        string projectDirectory, bool? msBuildBinPathAgrees, bool liveLogger, bool buildDirectoryDiffers)
    {
        if (!properties.TryGetValue("MSBuildBinPath", out string? msbuildBinPath)
            || string.IsNullOrEmpty(msbuildBinPath))
        {
            return;
        }

        // MSBuildBinPath is recorded without a trailing separator
        // (`<sdkRoot>/<sdk version>`, e.g. `/usr/lib64/dotnet/sdk/10.0.106`).
        // Trim trailing separators so the algorithm works on both forms, then
        // the version is the file name and the SDK root is the parent's parent
        // plus a trailing separator - exactly what
        // `[MSBuild]::NormalizeDirectory('$(MSBuildBinPath)', '..', '..')`
        // produces. NetCoreRoot is derived from this value and is a trust root,
        // so it goes through the #867 trust rule: a spelling the rule kept raw
        // (a `.`/`..` segment a link or an unresolvable prefix came before, or
        // a `\` on Unix, #841) is recorded verbatim as NetCoreRoot with an
        // empty Sy11aSdkDirVersion - deriving from it would drop a trailing
        // `..` and fold to a wrong root - so the trust checks refuse it.
        // #923 (ruling of spec 0001, session 2026-10-27): in gate mode only the
        // recorded MsBuildBinPathAgrees answer may collapse it - `true`
        // collapses, null (no answer was recorded) or false keeps the raw
        // spelling for HasUntrustedSpelling to refuse, with no fallback to the
        // probe; msbuild mode (no record) keeps the lint-time probe.
        // #963: the same fail-closed guard as RecordedPrefixesAgree folds in
        // here (defence in depth - a real MSBuildBinPath is absolute, so a
        // legitimate record never trips it): a relative value with an empty
        // project directory or a lint-side directory the logger did not judge
        // by (BuildDirectoryDiffers) keeps the raw spelling, so the verbatim
        // NetCoreRoot branch below refuses it.
        Func<string, bool> prefixesAgree = liveLogger
            ? _ => msBuildBinPathAgrees is true
                && (Path.IsPathFullyQualified(msbuildBinPath)
                    || (!string.IsNullOrEmpty(projectDirectory) && !buildDirectoryDiffers))
            : joined => TrustPathPrefixes.Agree(joined);
        string fullPath = BuildEvidencePaths.NormalizeTrustPath(msbuildBinPath, projectDirectory, prefixesAgree);
        if (PathHelper.HasUntrustedSpelling(fullPath))
        {
            properties["NetCoreRoot"] = fullPath;
            properties["Sy11aSdkDirVersion"] = string.Empty;
            return;
        }

        string trimmed = fullPath.TrimEnd('/', '\\');
        string? sdkRootParent = Path.GetDirectoryName(trimmed);
        string? sdkRoot = sdkRootParent is null ? null : Path.GetDirectoryName(sdkRootParent);
        properties["NetCoreRoot"] = (sdkRoot ?? trimmed) + "/";
        properties["Sy11aSdkDirVersion"] = Path.GetFileName(trimmed);
    }

    private static void ApplyGeneratedEditorConfig(BuildEvidenceProject entry,
        BuildEvidenceTask? editorConfigTask,
        Dictionary<string, string> properties,
        string projectDirectory)
    {
        if (editorConfigTask is not null)
        {
            BuildEvidenceTaskParameter? fileName = TryGetParameter(editorConfigTask, "FileName");
            if (fileName is not null
                && fileName.Items.Count is not 0
                && !string.IsNullOrEmpty(fileName.Items[0].Spec))
            {
                string path = BuildEvidencePaths.Normalize(fileName.Items[0].Spec, projectDirectory);
                properties["GeneratedMSBuildEditorConfigFile"] = path;
                return;
            }
        }

        // Default: <MSBuildProjectDirectory>/<IntermediateOutputPath>/<MSBuildProjectName>.GeneratedMSBuildEditorConfig.editorconfig
        string intermediate = PropertyOrEmpty(properties, "IntermediateOutputPath");
        if (string.IsNullOrEmpty(projectDirectory) || string.IsNullOrEmpty(intermediate))
        {
            return;
        }

        string projectName = Path.GetFileNameWithoutExtension(entry.ProjectPath);
        properties["GeneratedMSBuildEditorConfigFile"] = BuildEvidencePaths.NormalizeEvaluatedProperty(
            "GeneratedMSBuildEditorConfigFile",
            projectName + ".GeneratedMSBuildEditorConfig.editorconfig",
            BuildEvidencePaths.NormalizeEvaluatedProperty("IntermediateOutputPath", intermediate, projectDirectory));
    }

    private static void ApplyGeneratedCodeConfig(Dictionary<string, string> properties,
        string projectDirectory)
    {
        if (!properties.TryGetValue("Sy11aGeneratedCodeConfigFile", out string? genCode)
            || string.IsNullOrEmpty(genCode))
        {
            return;
        }

        properties["Sy11aGeneratedCodeConfigFile"] = BuildEvidencePaths.NormalizeEvaluatedProperty("Sy11aGeneratedCodeConfigFile", genCode, projectDirectory);
    }

    private static void ApplyBasePaths(Dictionary<string, string> properties,
        string projectDirectory)
    {
        ApplyBasePath(properties, projectDirectory, "BaseIntermediateOutputPath");
        ApplyBasePath(properties, projectDirectory, "BaseOutputPath");
    }

    private static void ApplyBasePath(Dictionary<string, string> properties,
        string projectDirectory, string name)
    {
        if (!properties.TryGetValue(name, out string? value) || string.IsNullOrEmpty(value))
        {
            return;
        }

        properties[name] = BuildEvidencePaths.NormalizeEvaluatedProperty(name, value, projectDirectory);
    }

    private static void ApplyExpectedDefaults(Dictionary<string, string> properties)
    {
        foreach (string expected in ProjectPropertyNames.Expected)
        {
            if (!properties.ContainsKey(expected))
            {
                properties[expected] = string.Empty;
            }
        }
    }

    private static Dictionary<string, string>? EditorConfigPropertyValues(BuildEvidenceTask? task)
    {
        if (task is null)
        {
            return null;
        }

        BuildEvidenceTaskParameter? propertyItems = TryGetParameter(task, "PropertyItems");
        if (propertyItems is null)
        {
            return null;
        }

        Dictionary<string, string> values = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (BuildEvidenceItem item in propertyItems.Items)
        {
            if (item.Metadata.TryGetValue("Value", out string? v))
            {
                values[item.Spec] = v;
            }
        }

        return values.Count is 0 ? null : values;
    }

    private static List<string> EditorConfigCompilerVisibleProperties(BuildEvidenceTask? task)
    {
        if (task is null)
        {
            return [];
        }

        BuildEvidenceTaskParameter? propertyItems = TryGetParameter(task, "PropertyItems");
        if (propertyItems is null)
        {
            return [];
        }

        return [.. propertyItems.Items.Select(static item => item.Spec).Where(static name => !string.IsNullOrEmpty(name))];
    }

    private static List<string> IntermediateDirectories(Dictionary<string, string> properties,
        string projectDirectory)
    {
        List<string> result = [];
        foreach (string name in _intermediateDirectoryPropertyNames)
        {
            if (properties.TryGetValue(name, out string? value)
                && !string.IsNullOrEmpty(value))
            {
                result.Add(BuildEvidencePaths.NormalizeEvaluatedProperty(name, value, projectDirectory));
            }
        }
        return result;
    }

    // OutputDirectories is the full path of the evaluated `OutDir` property
    // (it is in BuildEvidence.EvaluatedPropertyNames; the Csc task's OutDir
    // input does not exist on the current SDK).
    private static List<string> OutputDirectories(Dictionary<string, string> properties,
        string projectDirectory)
    {
        if (!properties.TryGetValue("OutDir", out string? value)
            || string.IsNullOrEmpty(value))
        {
            return [];
        }

        return [BuildEvidencePaths.NormalizeEvaluatedProperty("OutDir", value, projectDirectory)];
    }

    // #867: the Analyzers / AdditionalFiles item specs take the spelling the
    // trust rule chose - kept raw where a link or an unresolvable prefix came
    // before a `.`/`..` segment, collapsed where lexical and kernel resolution
    // agree - so the trust checks refuse the spelling; every other item kind
    // collapses. The trust form comes from the per-project trustPaths map, so
    // the InputFileHashes keys see the same decision. #923: who answers the
    // keep/collapse question is the mode - the recorded agreement in gate mode,
    // the probe in msbuild mode (RecordedPrefixesAgree below).
    private static List<string> ItemPaths(BuildEvidenceTaskParameter? parameter,
        string projectDirectory, bool trustPath, Dictionary<string, string> trustPaths,
        IReadOnlyDictionary<string, bool>? agreement, bool liveLogger, bool buildDirectoryDiffers)
    {
        if (parameter is null)
        {
            return [];
        }

        List<string> result = [];
        foreach (BuildEvidenceItem item in parameter.Items)
        {
            if (string.IsNullOrEmpty(item.Spec))
            {
                continue;
            }

            result.Add(trustPath
                ? TrustPathOf(trustPaths, item.Spec, projectDirectory, agreement, liveLogger, buildDirectoryDiffers)
                : BuildEvidencePaths.Normalize(item.Spec, projectDirectory));
        }
        return result;
    }

    // #867: the one trust decision for a spec, from the per-project map: the
    // first sight computes it and every later sight - a hash key after the item
    // list, or an item after the hashes - reuses it, so one spelling cannot get
    // two answers. #923: the answer itself comes from the mode - the recorded
    // build-time agreement in gate mode, NormalizeTrustPath's disk probe in
    // msbuild mode.
    private static string TrustPathOf(Dictionary<string, string> trustPaths, string spec, string projectDirectory,
        IReadOnlyDictionary<string, bool>? agreement, bool liveLogger, bool buildDirectoryDiffers)
    {
        if (!trustPaths.TryGetValue(spec, out string? trust))
        {
            Func<string, bool> prefixesAgree = liveLogger
                ? RecordedPrefixesAgree(agreement, spec, projectDirectory, buildDirectoryDiffers)
                : joined => TrustPathPrefixes.Agree(joined);
            trust = BuildEvidencePaths.NormalizeTrustPath(spec, projectDirectory, prefixesAgree);
            trustPaths.Add(spec, trust);
        }

        return trust;
    }

    // #923 (ruling of spec 0001, session 2026-10-27): gate mode's collapse
    // decision for one item spec, from the answers the live logger recorded for
    // this Csc task. Only the record: a spec with a `.`/`..` segment collapses
    // when its recorded answer is true - a missing entry, a null dictionary, or
    // false keeps the raw spelling, which the existing HasUntrustedSpelling
    // refusals then reject - and there is no fallback to
    // TrustPathPrefixes.Agree. A spec with no such segment gets no entry by
    // design (the logger records none) and collapses like Normalize, nothing to
    // disagree about. The joined spelling NormalizeTrustPath hands the func is
    // left unused because the ruling keys the decision on the logged spec - the
    // raw spelling the logger keys its answers by; the answer itself was judged
    // on the spec joined with the build-time project directory
    // (TrustPathAgreements.JoinedTrustPath), the joined spelling
    // CompileInputHashes also judges and hashes by on the logger side.
    // #923: a relative spec with an empty project directory keeps the raw
    // spelling even when the record says true - the recorded answer judged a
    // joined path, and with no project directory NormalizeTrustPath's collapse
    // branch (Path.GetFullPath) would resolve against the lint's current
    // directory, a different path than the one judged (the mirror of
    // TrustPathAgreements.AgreeOnJoinedSpec's fail-closed).
    // #963: a relative spec keeps the raw spelling for the same reason when
    // the lint-side project directory differs from the build-time one: the
    // recorded answer was judged on the spec joined with the BUILD-time
    // directory (Path.GetDirectoryName of the recorded ProjectPath, as given -
    // see BuildDirectoryDiffers), which the trimmed or overridden lint-side
    // MSBuildProjectDirectory may not be, so collapsing the lint-side join
    // would apply the answer to a spelling the logger never judged.
    private static Func<string, bool> RecordedPrefixesAgree(IReadOnlyDictionary<string, bool>? agreement, string spec,
        string projectDirectory, bool buildDirectoryDiffers)
    {
        if (!Path.IsPathFullyQualified(spec) && (string.IsNullOrEmpty(projectDirectory) || buildDirectoryDiffers))
        {
            return _ => false;
        }

        return _ => !TrustPathPrefixes.HasRelativeSegment(spec)
            || (agreement is not null && agreement.TryGetValue(spec, out bool agree) && agree);
    }

    // #867: one pass over the configs: ConfigFiles keeps the collapsed form
    // (non-trust consumers compare collapsed paths), and RawSpellings records
    // collapsed -> raw only where the trust rule KEPT the raw spelling, for
    // the config trust refusals. The trust form comes from the per-project
    // trustPaths map (#923: the recorded answer decides it in gate mode).
    private static (List<string> Files, Dictionary<string, string> RawSpellings) ConfigFilePaths(
        BuildEvidenceTaskParameter? parameter, string projectDirectory, Dictionary<string, string> trustPaths,
        IReadOnlyDictionary<string, bool>? agreement, bool liveLogger, bool buildDirectoryDiffers)
    {
        List<string> files = [];
        Dictionary<string, string> raw = [with(StringComparer.Ordinal)];
        if (parameter is null)
        {
            return (files, raw);
        }

        foreach (BuildEvidenceItem item in parameter.Items)
        {
            if (string.IsNullOrEmpty(item.Spec))
            {
                continue;
            }

            string collapsed = BuildEvidencePaths.Normalize(item.Spec, projectDirectory);
            string trust = TrustPathOf(trustPaths, item.Spec, projectDirectory, agreement, liveLogger, buildDirectoryDiffers);
            files.Add(collapsed);
            if (!string.Equals(trust, collapsed, StringComparison.Ordinal))
            {
                raw[collapsed] = trust;
            }
        }

        return (files, raw);
    }

    private static Dictionary<string, string> NormalizedHashes(IReadOnlyDictionary<string, string>? hashes,
        string projectDirectory, Dictionary<string, string> trustPaths,
        IReadOnlyDictionary<string, bool>? agreement, bool liveLogger, bool buildDirectoryDiffers)
    {
        if (hashes is null)
        {
            return [with(StringComparer.Ordinal)];
        }

        Dictionary<string, string> result = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, string> entry in hashes)
        {
            string normalized = BuildEvidencePaths.Normalize(entry.Key, projectDirectory);
            if (!result.ContainsKey(normalized))
            {
                result[normalized] = entry.Value;
            }

            // #867: AdditionalFiles lookups arrive with the spelling the trust rule
            // chose (the same one the item lists got, from the per-project map);
            // key the hash under the kept raw spelling only when it was kept.
            string trust = TrustPathOf(trustPaths, entry.Key, projectDirectory, agreement, liveLogger, buildDirectoryDiffers);
            if (!string.Equals(trust, normalized, StringComparison.Ordinal) && !result.ContainsKey(trust))
            {
                result[trust] = entry.Value;
            }
        }
        return result;
    }

    private static BuildEvidenceTaskParameter? TryGetParameter(BuildEvidenceTask task, string name)
    {
        foreach (BuildEvidenceTaskParameter input in task.Inputs)
        {
            if (string.Equals(input.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return input;
            }
        }

        return null;
    }

    private static string? SpecOf(BuildEvidenceTaskParameter? parameter)
    {
        if (parameter is null || parameter.Items.Count is 0)
        {
            return null;
        }

        return parameter.Items[0].Spec;
    }

    private static List<string> SplitList(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return [];
        }

        List<string> result = [];
        foreach (string raw in value.Split(_listSeparatorChars, StringSplitOptions.None))
        {
            string trimmed = raw.Trim();
            if (trimmed.Length > 0)
            {
                result.Add(trimmed);
            }
        }

        return result;
    }

    private static string PropertyOrEmpty(IReadOnlyDictionary<string, string> properties, string name)
        => properties.TryGetValue(name, out string? value) ? value : string.Empty;

    private static List<string> PackageIds(IReadOnlyList<BuildEvidenceItem> items)
        => [.. items.Select(static item => item.Spec).Where(static spec => !string.IsNullOrEmpty(spec))];

    private static Dictionary<string, string> PackageOverrides(IReadOnlyList<BuildEvidenceItem> items)
    {
        Dictionary<string, string> result = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (BuildEvidenceItem item in items)
        {
            if (string.IsNullOrEmpty(item.Spec))
            {
                continue;
            }

            if (item.Metadata.TryGetValue("VersionOverride", out string? version)
                && !string.IsNullOrEmpty(version))
            {
                result[item.Spec] = version;
            }
        }

        return result;
    }

    // The exact prop names the consumers read are listed in
    // ProjectPropertyNames.Expected (the old manifest's contract; the logger
    // records everything in BuildEvidence.EvaluatedPropertyNames and the additional
    // derived names NetCoreRoot / Sy11aSdkDirVersion come from MSBuildBinPath).
    // The BuildProperties dictionary must contain a value for each; missing names
    // fall back to the empty string in ApplyExpectedDefaults.
}