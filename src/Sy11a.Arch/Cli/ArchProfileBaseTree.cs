using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Cli;

// Returns the base syntax tree for a changed file, swapped into the head
// project's compilation, and the swapped SemanticModel. The base tree
// keeps the head tree's path and parse options; a new file returns null.
// Serves SYA0005 (R-052) and the metric no-growth comparison (R-061).
internal static class ArchProfileBaseTree
{
    public static async Task<(SyntaxTree Tree, SemanticModel Model)?> LoadAsync(
        LoadedProject project,
        SyntaxTree headTree,
        string repositoryRoot,
        WorkingTreeChange change,
        string normalisedPath,
        CancellationToken ct)
    {
        // New file (whole-file, or a collapsed rename pair whose GetBasePath
        // is null): no base text to read, the result is null.
        string? basePath = change.GetBasePath(normalisedPath);
        if (basePath is null)
        {
            return null;
        }

        string? baseText = await GitChanges.ReadAtAsync(repositoryRoot, change.BaseSha, basePath, ct).ConfigureAwait(false);
        if (baseText is null)
        {
            return null;
        }

        SyntaxTree baseTree = ParseBaseTree(headTree, baseText, ct);
        Compilation baseCompilation = project.Compilation.ReplaceSyntaxTree(headTree, baseTree);
        SemanticModel model = baseCompilation.GetSemanticModel(baseTree);
        return (baseTree, model);
    }

    // The base tree keeps the head tree's path (every location is anchored
    // to where the file lives at the head; comments/lines the diff added on
    // top of the base text only exist at the head and the walk never reads
    // them) and its ParseOptions (the C# language version the project pins,
    // which a base file from years ago cannot override). ParseText with the
    // head tree's options and file path rebuilds a green-node tree the
    // compilation will accept through ReplaceSyntaxTree.
    private static SyntaxTree ParseBaseTree(SyntaxTree headTree, string baseText, CancellationToken ct)
    {
        SourceText text = SourceText.From(baseText, Encoding.UTF8);
        return CSharpSyntaxTree.ParseText(text, (CSharpParseOptions)headTree.Options, headTree.FilePath, cancellationToken: ct);
    }
}
