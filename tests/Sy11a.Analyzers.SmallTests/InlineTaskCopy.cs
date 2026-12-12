using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// The EF-migration file-name methods of the MSBuild inline task, cut out of the targets file and compiled (#645): the copy
/// the C# check cannot share, held to it by <see cref="EfMigrationFileNameTargetsParityTests"/>. Since #1368 the inline task
/// is this repository's own (Directory.Build.targets); the package ships the precompiled task.
/// </summary>
internal static class InlineTaskCopy
{
    private const string TargetsFile = "Shared/Directory.Build.targets";
    private const string FirstMethod = "bool IsEfMigrationFileName(string fileName)";
    private const string LastMethod = "bool IsIdentifierPart(char c)";
    private const string MethodEnd = "\n    }\n";

    /// <summary>
    /// The check of the inline task's copy, compiled from the targets file next to the test assembly.
    /// </summary>
    internal static Func<string, bool> Load(CancellationToken cancellationToken)
    {
        string targets = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, TargetsFile));
        return Instantiate(Emit(WrapMethods(targets), cancellationToken));
    }

    // Cuts the five helper methods out of the targets file and wraps them in a class with one public entry.
    private static string WrapMethods(string targets)
    {
        int start = targets.IndexOf(FirstMethod, StringComparison.Ordinal);
        int lastStart = targets.IndexOf(LastMethod, StringComparison.Ordinal);
        if (start < 0 || lastStart <= start)
        {
            throw new InvalidOperationException("the inline task no longer holds the EF-migration file-name methods");
        }

        int end = targets.IndexOf(MethodEnd, lastStart, StringComparison.Ordinal);
        if (end < 0)
        {
            throw new InvalidOperationException("the end of the inline task's last file-name method was not found");
        }

        string methods = targets[start..(end + MethodEnd.Length)];
        return "using System;\npublic sealed class InlineTaskCopy\n{\n    public bool Check(string fileName) => IsEfMigrationFileName(fileName);\n\n    "
            + methods + "}\n";
    }

    private static byte[] Emit(string source, CancellationToken cancellationToken)
    {
        CSharpCompilation compilation = CSharpCompilation.Create(
            "InlineTaskCopy",
            [CSharpSyntaxTree.ParseText(source, cancellationToken: cancellationToken)],
            TestGateAnalyzerHarness.CoreReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using MemoryStream stream = new();
        EmitResult emitted = compilation.Emit(stream, cancellationToken: cancellationToken);
        if (!emitted.Success)
        {
            throw new InvalidOperationException(string.Join('\n', emitted.Diagnostics));
        }

        return stream.ToArray();
    }

    private static Func<string, bool> Instantiate(byte[] image)
    {
        Assembly assembly = Assembly.Load(image);
        object instance = Activator.CreateInstance(assembly.GetType("InlineTaskCopy", throwOnError: true)!)!;
        MethodInfo check = instance.GetType().GetMethod("Check")!;
        return name => (bool)check.Invoke(instance, [name])!;
    }
}
