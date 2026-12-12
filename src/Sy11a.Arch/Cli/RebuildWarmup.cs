using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Arch.Cli;

// The parent's warm-up of the rebuild while the load child runs (#1369
// S2b; #1368: consumer gate speed is first-class). The parent waits idle on
// the child for seconds, then pays the first use of the workspace layer
// the rebuild needs: the AdhocWorkspace's host services, the parse, a
// metadata read, the compile and the generator replay. The warm-up does
// that work first on the gate's own input only: a fixed source text, the
// runtime's core library and the replay generator with a fixed source. It
// reads nothing the load result or the repository names and its workspace
// is gone before the result is read; the rebuild is the same afterwards,
// only its first use costs less.
internal static class RebuildWarmup
{
    private const string AssemblyName = "Sy11a.Warmup";

    private const string Source = """
        namespace Sy11a.Warmup;

        [System.Obsolete("warm-up")]
        internal sealed record Item(string Name, int Count)
        {
            public static System.Collections.Generic.IEnumerable<string> Names(System.Collections.Generic.IEnumerable<Item> items)
            {
                foreach (Item item in items)
                {
                    if (item is { Count: > 0 } && item.Name.Length is not 0)
                    {
                        yield return $"{item.Name}:{item.Count}";
                    }
                }
            }

            public async System.Threading.Tasks.Task<int> SumAsync(System.Func<int, System.Threading.Tasks.Task<int>> next)
            {
                int total = 0;
                for (int i = 0; i < Count; i++)
                {
                    total += await next(i).ConfigureAwait(false);
                }

                return total;
            }
        }
        """;

    private const string Generated = """
        namespace Sy11a.Warmup;

        internal static partial class GeneratedItems
        {
            public const string Name = "warm-up";
        }
        """;

    public static async Task RunAsync(CancellationToken cancellationToken)
    {
        using AdhocWorkspace workspace = new();
        Project project = workspace.AddProject(Info(ProjectId.CreateNewId(AssemblyName)));
        _ = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
        _ = await project.GetSourceGeneratedDocumentsAsync(cancellationToken).ConfigureAwait(false);
    }

    private static ProjectInfo Info(ProjectId id)
    {
        return ProjectInfo.Create(
            id,
            VersionStamp.Default,
            AssemblyName,
            AssemblyName,
            LanguageNames.CSharp,
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            parseOptions: CSharpParseOptions.Default,
            documents: [Document(id)],
            metadataReferences: [CoreLibrary()],
            analyzerReferences: [Replay()]);
    }

    private static MetadataReference CoreLibrary()
        => MetadataReference.CreateFromFile(typeof(object).Assembly.Location);

    private static AnalyzerReference Replay()
        => GeneratorReplayReference.Create([new ReplayedSource(AssemblyName + "/Replay/GeneratedItems.g.cs", Generated)]);

    private static DocumentInfo Document(ProjectId id)
        => DocumentInfo.Create(DocumentId.CreateNewId(id), "Item.cs", loader: TextLoader.From(TextAndVersion.Create(SourceText.From(Source), VersionStamp.Default)));
}
