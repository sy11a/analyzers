using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Arch.GeneratorReplay;

namespace Sy11a.Arch.Cli;

// The one analyzer reference a rebuilt project carries (#1369 S2b, #1377):
// the gate's own replay assembly (Sy11a.Arch.GeneratorReplay), holding no analyzer
// and one generator, ReplayGenerator, which emits the generated texts the
// load child recorded for this project. The generators of the repository
// and its packages ran in the sandboxed child only; the parent loads no
// assembly a load result names (ReplayAssemblyLoader refuses every other
// path). Their output comes back as real source-generated documents: in
// Compilation.SyntaxTrees (so SY-NOTBUILT sees hand-written code bind to
// generated members), not in Project.Documents (so JscpdSources and the
// test-on-test clone pass keep their meaning), and classified by
// GeneratedCodeDetector as before.
//
// A file reference, not an AnalyzerReference subclass of the gate's own:
// the workspace checksums every project's analyzer references
// (SymbolFinder's indexes: `refs`, the pack's references section), and its
// serializer accepts only a file reference outside tests. Each project gets
// its own reference and loader, so Roslyn creates one generator instance
// per project, which is handed that project's sources before the project is
// compiled.
internal static class GeneratorReplayReference
{
    public static AnalyzerReference Create(IReadOnlyList<ReplayedSource> sources)
    {
        AnalyzerFileReference reference = new(ReplayAssemblyLoader.ReplayAssemblyPath, new ReplayAssemblyLoader());
        KeyValuePair<string, string>[] recorded = [.. sources.Select(static source => new KeyValuePair<string, string>(source.HintName, source.Text))];
        foreach (ISourceGenerator generator in reference.GetGenerators(LanguageNames.CSharp).Concat(reference.GetGeneratorsForAllLanguages()))
        {
            ReplayOf(generator).Load(recorded);
        }

        return reference;
    }

    // The rebuild's invariant (SolutionRebuilder): a reference is the replay
    // when it is a file reference to the gate's replay assembly with no
    // analyzer and the one replay generator.
    public static bool IsReplay(AnalyzerReference reference)
    {
        return reference is AnalyzerFileReference file
            && ReplayAssemblyLoader.IsReplayAssembly(file.FullPath)
            && file.GetAnalyzersForAllLanguages().IsEmpty
            && file.GetGenerators(LanguageNames.CSharp) is [ISourceGenerator generator]
            && generator.GetGeneratorType() == typeof(ReplayGenerator);
    }

    private static ReplayGenerator ReplayOf(ISourceGenerator generator)
    {
        return generator.AsIncrementalGenerator() as ReplayGenerator
            ?? throw new InvalidOperationException($"the generator replay's assembly holds a generator other than the replay: {generator.GetGeneratorType().FullName} (#1369)");
    }
}
