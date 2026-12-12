using Sy11a.Gate;

namespace Sy11a.Test.Tests;

// Builds the recorded build evidence the Csc tests read, in memory.
internal static class EvidenceFactory
{
    public static BuildEvidenceItem Item(string spec, params (string Key, string Value)[] metadata)
    {
        Dictionary<string, string> map = [with(StringComparer.Ordinal)];
        foreach ((string key, string value) in metadata)
        {
            map[key] = value;
        }

        return new BuildEvidenceItem(spec, map);
    }

    public static BuildEvidenceTaskParameter Param(string name, params string[] specs)
        => new(name, [.. specs.Select(static s => Item(s))]);

    public static BuildEvidenceTaskParameter Param(string name, params BuildEvidenceItem[] items)
        => new(name, items);

    public static BuildEvidenceTask Csc(string? commandLine, params BuildEvidenceTaskParameter[] inputs)
        => new("Csc", "CoreCompile", string.Empty, commandLine, inputs);

    public static BuildEvidenceTask Task(string name)
        => new(name, "Build", string.Empty, CommandLine: null, []);

    public static BuildEvidenceProject Project(string path, string targetFramework, params BuildEvidenceTask[] tasks)
        => new(path, targetFramework, new Dictionary<string, string>(StringComparer.Ordinal), [], tasks, [new BuildEvidenceImport("/sdk/Microsoft.CSharp.targets", string.Empty, 0, 0)]);

    public static BuildEvidence Record(params BuildEvidenceProject[] projects)
        => new(BuildEvidence.CurrentSchemaVersion, Succeeded: true, OuterConfiguration: string.Empty, projects, [], [], [], SkippedImports: []);

    public static BuildEvidence RecordWithOtherConfigurations(params BuildEvidenceOtherConfiguration[] otherConfigurations)
        => new(BuildEvidence.CurrentSchemaVersion, Succeeded: true, OuterConfiguration: "Debug", [], otherConfigurations, [], [], SkippedImports: []);

    // A project whose Csc task compiles `sources` (relative to the project directory)
    // against the runtime's core library.
    public static BuildEvidenceProject CompiledProject(string projectPath, params string[] sources)
    {
        BuildEvidenceTask csc = Csc(commandLine: null, Param("Sources", sources), Param("References", typeof(object).Assembly.Location));
        return Project(projectPath, "net10.0", csc);
    }

    public static CscEvidence CscOf(string projectPath, params BuildEvidenceTaskParameter[] inputs)
        => new(projectPath, "net10.0", new Dictionary<string, string>(StringComparer.Ordinal), Csc(commandLine: null, inputs));

    public static CscCompilationInputs InputsOf(params BuildEvidenceTaskParameter[] inputs)
        => CscCompilationInputs.From(CscOf("/work/App/App.csproj", inputs));
}
