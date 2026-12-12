using Microsoft.CodeAnalysis;

namespace Sy11a.Arch.Cli;

// The references and documents of one project, as the child writes them
// (#1369 S2b): metadata references by file (the parent reads them as
// metadata only), project references by the target's result id, documents
// by path with their folders.
internal static class LoadResultReferenceWriter
{
    public static List<LoadResultMetadataReference> Metadata(Project project, LoadResultPathInterner paths)
    {
        List<LoadResultMetadataReference> written = [];
        foreach (PortableExecutableReference reference in project.MetadataReferences.OfType<PortableExecutableReference>())
        {
            string path = reference.FilePath ?? throw new InvalidOperationException($"a metadata reference of {project.Name} has no file path (#1369)");
            written.Add(new LoadResultMetadataReference(paths.Add(path), [.. reference.Properties.Aliases], reference.Properties.EmbedInteropTypes));
        }

        return written;
    }

    public static List<LoadResultProjectReference> Projects(Project project, IReadOnlyDictionary<ProjectId, int> ids)
    {
        List<LoadResultProjectReference> written = [];
        foreach (ProjectReference reference in project.ProjectReferences)
        {
            if (ids.TryGetValue(reference.ProjectId, out int id))
            {
                written.Add(new LoadResultProjectReference(id, [.. reference.Aliases], reference.EmbedInteropTypes));
            }
        }

        return written;
    }

    public static List<LoadResultDocument> Documents(IEnumerable<TextDocument> documents, LoadResultPathInterner paths)
    {
        List<LoadResultDocument> written = [];
        foreach (TextDocument document in documents)
        {
            if (document.FilePath is { } path)
            {
                written.Add(new LoadResultDocument(paths.Add(path), [.. document.Folders]));
            }
        }

        return written;
    }
}
