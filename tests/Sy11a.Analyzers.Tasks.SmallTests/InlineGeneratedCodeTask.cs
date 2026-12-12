using System.Reflection;
using System.Xml.Linq;
using Microsoft.Build.Framework;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace Sy11a.Analyzers.Tasks.SmallTests;

/// <summary>
/// The in-tree inline Sy11aComputeGeneratedCodeLines of Directory.Build.targets (#1368: this repository's own build keeps
/// it, the package ships the precompiled task), compiled the way RoslynCodeTaskFactory compiles a <c>Fragment</c>: a class
/// derived from <c>Microsoft.Build.Utilities.Task</c> with one public property per <c>ParameterGroup</c> entry, the
/// <c>Using</c> namespaces on top and the code as the body of <c>Execute</c>.
/// </summary>
internal static class InlineGeneratedCodeTask
{
    internal const string TaskName = "Sy11aComputeGeneratedCodeLines";

    private const string TargetsFile = "Shared/Directory.Build.targets";

    private static readonly Lazy<Type> _taskType = new(() => Compile());

    /// <summary>
    /// The <c>ParameterGroup</c> of the inline task: name, parameter type and the Required flag, in declaration order.
    /// </summary>
    internal static IReadOnlyList<(string Name, string Type, bool Required)> Parameters()
        => [.. UsingTask().Element("ParameterGroup")!.Elements().Select(p => Parameter(p))];

    private static (string Name, string Type, bool Required) Parameter(XElement parameter)
    {
        return (
            parameter.Name.LocalName,
            (string)parameter.Attribute("ParameterType")!,
            string.Equals((string?)parameter.Attribute("Required"), "true", StringComparison.Ordinal));
    }

    /// <summary>
    /// Runs the inline task once with the five inputs and returns what Execute returned.
    /// </summary>
    internal static bool Execute(ITaskItem[] compileItems, string projectDirectory, string baseIntermediateOutputPath, string baseOutputPath, string file)
    {
        object task = Activator.CreateInstance(_taskType.Value)!;
        Set(task, "CompileItems", compileItems);
        Set(task, "ProjectDirectory", projectDirectory);
        Set(task, "BaseIntermediateOutputPath", baseIntermediateOutputPath);
        Set(task, "BaseOutputPath", baseOutputPath);
        Set(task, "File", file);
        return ((ITask)task).Execute();
    }

    private static void Set(object task, string name, object value)
        => task.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)!.SetValue(task, value);

    private static XElement UsingTask()
    {
        XDocument targets = XDocument.Load(Path.Combine(AppContext.BaseDirectory, TargetsFile));
        return targets.Root!.Elements("UsingTask").Single(e => string.Equals((string?)e.Attribute("TaskName"), TaskName, StringComparison.Ordinal));
    }

    private static Type Compile() => Assembly.Load(Emit(Source(UsingTask()))).GetType(TaskName, throwOnError: true)!;

    // The class RoslynCodeTaskFactory wraps a Fragment in.
    private static string Source(XElement usingTask)
    {
        XElement task = usingTask.Element("Task")!;
        string usings = string.Concat(task.Elements("Using").Select(u => $"using {(string)u.Attribute("Namespace")!};\n"));
        string properties = string.Concat(Parameters().Select(p => $"    public {p.Type} {p.Name} {{ get; set; }}\n"));
        string code = task.Element("Code")!.Value;
        return usings
            + $"public sealed class {TaskName} : Microsoft.Build.Utilities.Task\n{{\n"
            + properties
            + "    public override bool Execute()\n    {\n"
            + code
            + "\n        return !Log.HasLoggedErrors;\n    }\n}\n";
    }

    private static byte[] Emit(string source)
    {
        CSharpCompilation compilation = CSharpCompilation.Create(
            "InlineGeneratedCodeTask",
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using MemoryStream stream = new();
        EmitResult emitted = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        if (!emitted.Success)
        {
            throw new InvalidOperationException(string.Join('\n', emitted.Diagnostics));
        }

        return stream.ToArray();
    }

    // The runtime's own assemblies and the two MSBuild assemblies the inline task's Reference items name.
    private static MetadataReference[] References()
    {
        string[] platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        string[] msbuild = [typeof(ITaskItem).Assembly.Location, typeof(Microsoft.Build.Utilities.Task).Assembly.Location];
        return [.. platform.Concat(msbuild).Distinct(StringComparer.Ordinal).Select(path => MetadataReference.CreateFromFile(path))];
    }
}
