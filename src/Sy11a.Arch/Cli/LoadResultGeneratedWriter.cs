using Microsoft.CodeAnalysis;

namespace Sy11a.Arch.Cli;

// The generated documents of one project, as the child records them (#1369
// S2b, #1377): the compilation ran the generators (in the child, and only
// there), and each output is recorded with its generator's identity, which
// Roslyn spells as the two folders above the hint in the generated
// document's path ("<base>/<assembly>/<type>/<hint>").
internal static class LoadResultGeneratedWriter
{
    public static async Task<List<LoadResultGeneratedDocument>> CollectAsync(Project project, CancellationToken cancellationToken)
    {
        List<LoadResultGeneratedDocument> generated = [];
        foreach (SourceGeneratedDocument document in await project.GetSourceGeneratedDocumentsAsync(cancellationToken).ConfigureAwait(false))
        {
            string text = (await document.GetTextAsync(cancellationToken).ConfigureAwait(false)).ToString();
            generated.Add(new LoadResultGeneratedDocument(GeneratorIdentity(document), document.HintName, text));
        }

        return generated;
    }

    // "<assembly>|<type>" from "<base>/<assembly>/<type>/<hint>".
    private static string GeneratorIdentity(SourceGeneratedDocument document)
    {
        string path = document.FilePath ?? string.Empty;
        string hint = document.HintName.Replace('/', Path.DirectorySeparatorChar);
        string prefix = path.EndsWith(Path.DirectorySeparatorChar + hint, StringComparison.Ordinal) ? path[..^(hint.Length + 1)] : string.Empty;
        string[] folders = prefix.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        return folders.Length >= 2
            ? $"{folders[^2]}|{folders[^1]}"
            : throw new InvalidOperationException($"the generated document {document.HintName} of {document.Project.Name} has no generator identity in its path (#1369)");
    }
}
