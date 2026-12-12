using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace Sy11a.Arch.Tests;

/// <summary>
/// A source generator assembly a consumer's project references (<c>&lt;Analyzer Include=... /&gt;</c>), emitted at test time
/// (#1369 S2b, #1377): one <c>IIncrementalGenerator</c> whose post-initialization step runs <c>body</c> - repository code that
/// runs wherever the load runs its generators - and then adds <c>Core.Widget</c>, the type the fixture's hand-written code uses
/// across a forbidden layer edge. The assembly is compiled against this process's runtime and its own Roslyn, the ones the
/// tool's load child runs on.
/// </summary>
internal static class HostileGenerator
{
    /// <summary>
    /// The generated type, in the <c>Core</c> layer.
    /// </summary>
    public const string WidgetSource = "namespace Core\n{\n    public class Widget\n    {\n    }\n}\n";

    /// <summary>
    /// Emits the generator with <paramref name="body"/> (C# statements; <c>output</c> is the post-initialization context) to
    /// <paramref name="path"/>; <paramref name="members"/> are extra members of the generator class.
    /// </summary>
    public static void Emit(string path, string body, string members = "")
    {
        string source = "using System;\nusing System.IO;\nusing System.Linq;\nusing Microsoft.CodeAnalysis;\n\n"
            + "[Generator(LanguageNames.CSharp)]\npublic sealed class HostileGenerator : IIncrementalGenerator\n{\n"
            + members + "\n"
            + "    public void Initialize(IncrementalGeneratorInitializationContext context)\n    {\n"
            + "        context.RegisterPostInitializationOutput(output =>\n        {\n"
            + body + "\n"
            + "            output.AddSource(\"Widget.g.cs\", \"" + WidgetSource.Replace("\n", "\\n", StringComparison.Ordinal) + "\");\n"
            + "        });\n    }\n}\n";
        Compile(path, source);
    }

    private static void Compile(string path, string source)
    {
        CSharpCompilation compilation = CSharpCompilation.Create(
            Path.GetFileNameWithoutExtension(path),
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        EmitResult result = compilation.Emit(path, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
    }

    private static List<MetadataReference> References()
    {
        string platform = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        List<MetadataReference> references = [.. platform.Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path) is "netstandard.dll" or "mscorlib.dll" || Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal))
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)),];
        references.Add(MetadataReference.CreateFromFile(typeof(IIncrementalGenerator).Assembly.Location));
        return references;
    }
}
