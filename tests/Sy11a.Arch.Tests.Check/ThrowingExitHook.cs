using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace Sy11a.Arch.Tests;

/// <summary>
/// A startup hook assembly (<c>DOTNET_STARTUP_HOOKS</c>: the global-namespace <c>StartupHook</c> type the host calls before
/// Main), emitted at test time against this process's runtime (PR #1427): it adds a process-exit handler that throws
/// <see cref="InvalidOperationException"/> with <see cref="Message"/>, the way an instrumented assembly's exit hook fails in the
/// read-only load sandbox.
/// </summary>
internal static class ThrowingExitHook
{
    public const string Message = "the planted failure of a process-exit handler (PR #1427 test)";

    private const string Source = "public static class StartupHook\n{\n"
        + "    public static void Initialize()\n    {\n"
        + "        System.AppDomain.CurrentDomain.ProcessExit += (_, _) => throw new System.InvalidOperationException(\"" + Message + "\");\n"
        + "    }\n}\n";

    public static void Emit(string path)
    {
        CSharpCompilation compilation = CSharpCompilation.Create(
            Path.GetFileNameWithoutExtension(path),
            [CSharpSyntaxTree.ParseText(Source, cancellationToken: TestContext.Current.CancellationToken)],
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        EmitResult result = compilation.Emit(path, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
    }

    private static List<MetadataReference> References()
    {
        string platform = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return [.. platform.Split(Path.PathSeparator)
            .Where(static reference => Path.GetFileName(reference) is "netstandard.dll" or "System.Runtime.dll" or "System.Private.CoreLib.dll")
            .Select(static reference => (MetadataReference)MetadataReference.CreateFromFile(reference)),];
    }
}
