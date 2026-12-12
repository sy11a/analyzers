using Sy11a.Gate;

namespace Sy11a.Lint.Tests;

/// <summary>
/// Builds the build logger's record in code, the way the unit tests of the lint's evidence types need it.
/// </summary>
internal static class EvidenceBuilder
{
    public static BuildEvidenceItem Item(string spec, params (string Name, string Value)[] metadata) =>
        new(spec, metadata.ToDictionary(m => m.Name, m => m.Value, StringComparer.Ordinal));

    /// <summary>
    /// A task input whose items have no metadata.
    /// </summary>
    public static BuildEvidenceTaskParameter Parameter(string name, params string[] specs) =>
        new(name, [.. specs.Select(s => Item(s))]);

    public static BuildEvidenceTaskParameter Parameter(string name, params BuildEvidenceItem[] items) =>
        new(name, items);

    public static BuildEvidenceTask Csc(string assemblyLocation, string? commandLine, params BuildEvidenceTaskParameter[] inputs) =>
        new("Csc", "CoreCompile", assemblyLocation, commandLine, inputs);

    public static BuildEvidenceTask EditorConfig(params BuildEvidenceTaskParameter[] inputs) =>
        new("GenerateMSBuildEditorConfigFileCore", "GenerateMSBuildEditorConfigFileCore", string.Empty, CommandLine: null, inputs);

    /// <summary>
    /// The one import every hand-built entry records unless a row names its own: a project that
    /// compiles always imports the SDK's C# targets (schema v5, the lint refuses a compile with none).
    /// </summary>
    public const string SdkImport = "/sdk/Microsoft.CSharp.targets";

    /// <summary>
    /// One recorded import (schema v6): the imported file and the file, line and column of the <c>&lt;Import&gt;</c>
    /// element that pulled it in. A row that does not care where the element is leaves the location empty and 0, the
    /// shape the logger writes when MSBuild names no location.
    /// </summary>
    public static BuildEvidenceImport Import(string path, string importingFile = "", int line = 0, int column = 0) =>
        new(path, importingFile, line, column);

    /// <summary>
    /// Imports with no element location, in the order given.
    /// </summary>
    public static IReadOnlyList<BuildEvidenceImport> Imports(IEnumerable<string> paths) =>
        [.. paths.Select(static p => Import(p))];

    /// <summary>
    /// The imported paths of a recorded import list, in order.
    /// </summary>
    public static IReadOnlyList<string> ImportPaths(IEnumerable<BuildEvidenceImport> imports) =>
        [.. imports.Select(static i => i.Path)];

    public static BuildEvidenceProject Project(
        string path,
        string targetFramework,
        IEnumerable<BuildEvidenceTask> tasks,
        IReadOnlyDictionary<string, string>? properties = null,
        IReadOnlyList<BuildEvidenceItem>? packageReferences = null,
        IReadOnlyList<string>? imports = null,
        IReadOnlyList<BuildEvidenceImport>? importRecords = null)
    {
        return new(
            path,
            targetFramework,
            properties ?? new Dictionary<string, string>(StringComparer.Ordinal),
            packageReferences ?? [],
            [.. tasks],
            importRecords ?? Imports(imports ?? [SdkImport]));
    }

    public static BuildEvidenceDiagnostic Diagnostic(
        string severity,
        string code,
        string file,
        int line,
        int column,
        string? projectPath,
        string targetFramework,
        string taskName = "Csc",
        string message = "m",
        string configuration = "") =>
        new(severity, code, file, line, column, message, string.Empty, projectPath, targetFramework, taskName, configuration);

    public static BuildEvidenceOtherConfiguration OtherConfiguration(
        string projectPath,
        string configuration,
        bool compiled = true,
        params string[] targetFrameworks) =>
        new(projectPath, configuration, targetFrameworks, compiled);

    public static BuildEvidence Record(
        IEnumerable<BuildEvidenceProject> projects,
        IEnumerable<BuildEvidenceDiagnostic>? diagnostics = null,
        bool succeeded = true,
        IEnumerable<string>? loggerErrors = null,
        string outerConfiguration = "",
        IEnumerable<BuildEvidenceOtherConfiguration>? otherConfigurations = null)
    {
        return new(
            BuildEvidence.CurrentSchemaVersion,
            succeeded,
            outerConfiguration,
            [.. projects],
            [.. otherConfigurations ?? []],
            [.. diagnostics ?? []],
            [.. loggerErrors ?? []],
            SkippedImports: []);
    }
}
