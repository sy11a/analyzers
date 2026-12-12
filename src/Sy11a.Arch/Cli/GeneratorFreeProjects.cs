using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Sy11a.Arch.Cli;

// The projects of the load child's solution whose compilation the load
// result does not need (#1369 S2b, plan section 4's second performance
// fallback; #1368: consumer gate speed is first-class). The child compiles
// a project for two outputs only: its generators' documents and the public
// key of its assembly identity. A project is left uncompiled when both are
// known without compiling it:
//   - no analyzer reference yields a C# source generator (read from the
//     references, no compilation: GetGenerators / GetGeneratorsForAllLanguages),
//     so the compilation would add no generated document;
//   - its options name no key (file, container, public key, delay or public
//     sign) and no document's text spells `AssemblyKey` or a `\u`/`\U`
//     escape, so no [assembly: AssemblyKeyFile/AssemblyKeyName] can give the
//     identity a key: the compiled public key would be empty;
//   - no compiled project depends on it (a dependent's compilation compiles
//     its references anyway, so skipping it there saves nothing).
// Fail closed: a detection that throws, a non-C# project or one Roslyn
// cannot compile is compiled as before. The result is the one a compile
// would have written: the same options, no public key, no generated document.
internal static class GeneratorFreeProjects
{
    private static readonly string[] _keyMarkers = ["AssemblyKey", "\\u", "\\U"];

    public static async Task<HashSet<ProjectId>> FindAsync(Solution solution, CancellationToken cancellationToken)
    {
        // Each project is judged on its own (its options, references and
        // texts), so the projects are judged concurrently.
        Project[] projects = [.. solution.Projects];
        bool[] judged = new bool[projects.Length];
        await Parallel.ForAsync(0, projects.Length, cancellationToken, async (index, token) => judged[index] = await IsCandidateAsync(projects[index], token).ConfigureAwait(false)).ConfigureAwait(false);
        HashSet<ProjectId> candidates = [];
        for (int index = 0; index < projects.Length; index++)
        {
            if (judged[index])
            {
                _ = candidates.Add(projects[index].Id);
            }
        }

        ProjectDependencyGraph graph = solution.GetProjectDependencyGraph();
        foreach (Project project in solution.Projects.Where(project => !candidates.Contains(project.Id)))
        {
            candidates.ExceptWith(graph.GetProjectsThatThisProjectTransitivelyDependsOn(project.Id));
        }

        return candidates;
    }

    private static async Task<bool> IsCandidateAsync(Project project, CancellationToken cancellationToken)
    {
        if (!project.SupportsCompilation
            || !string.Equals(project.Language, LanguageNames.CSharp, StringComparison.Ordinal)
            || project.ParseOptions is not CSharpParseOptions
            || project.CompilationOptions is not CSharpCompilationOptions options
            || NamesKey(options)
            || YieldsGenerator(project.AnalyzerReferences))
        {
            return false;
        }

        return !await SpellsKeyAttributeAsync(project, cancellationToken).ConfigureAwait(false);
    }

    private static bool NamesKey(CSharpCompilationOptions options)
    {
        return !string.IsNullOrEmpty(options.CryptoKeyFile)
            || !string.IsNullOrEmpty(options.CryptoKeyContainer)
            || !options.CryptoPublicKey.IsDefaultOrEmpty
            || options.DelaySign is not null
            || options.PublicSign;
    }

    // A reference whose generators cannot be read counts as yielding one.
    private static bool YieldsGenerator(IReadOnlyList<AnalyzerReference> references)
    {
        try
        {
            return references.Any(static reference => !reference.GetGenerators(LanguageNames.CSharp).IsEmpty || !reference.GetGeneratorsForAllLanguages().IsEmpty);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return true;
        }
    }

    // A document that cannot be read counts as spelling the attribute: the
    // compile reports the read as before.
    private static async Task<bool> SpellsKeyAttributeAsync(Project project, CancellationToken cancellationToken)
    {
        foreach (Document document in project.Documents)
        {
            string text;
            try
            {
                text = (await document.GetTextAsync(cancellationToken).ConfigureAwait(false)).ToString();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return true;
            }

            if (_keyMarkers.Any(marker => text.Contains(marker, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }
}
