using Microsoft.CodeAnalysis;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The metadata references of one rebuild (#1369 S2b; #1368: consumer gate
// speed is first-class): each validated path is read once, as metadata
// only (MetadataReference.CreateFromFile), and the one image is shared by
// every project referencing it, with that project's aliases and embed flag
// (PortableExecutableReference.WithProperties keeps the image), as
// MSBuildWorkspace shares one reference per file. The compilations of the
// rebuilt solution then share the image's decoded assembly too. A path that
// cannot be read is SY-LOAD naming the project that asked first, as before.
internal sealed class RebuildMetadataReferences
{
    private readonly Dictionary<string, PortableExecutableReference> _byPath = [with(StringComparer.Ordinal)];

    public MetadataReference Get(ValidatedMetadataReference reference, string projectName)
    {
        ArgumentNullException.ThrowIfNull(reference);
        MetadataReferenceProperties properties = MetadataReferenceProperties.Assembly.WithAliases(reference.Aliases).WithEmbedInteropTypes(reference.EmbedInteropTypes);
        if (_byPath.TryGetValue(reference.Path, out PortableExecutableReference? image))
        {
            return image.Properties.Equals(properties) ? image : image.WithProperties(properties);
        }

        image = Read(reference.Path, properties, projectName);
        _byPath[reference.Path] = image;
        return image;
    }

    private static PortableExecutableReference Read(string path, MetadataReferenceProperties properties, string projectName)
    {
        try
        {
            return MetadataReference.CreateFromFile(path, properties);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            throw LoadResultRefusedException.Load($"project {ShownText.Neutralise(projectName)}: could not read the metadata reference {ShownText.Neutralise(path)}: {ShownText.Neutralise(ex.Message)}");
        }
    }
}
