namespace Sy11a.Arch.Cli;

// `architecture.yaml` could not be located or read. Surfaces a SY-MANIFEST
// tool problem with the file-system reason, distinct from a parse failure.
internal sealed class ManifestMissingException : Exception
{
    public ManifestMissingException(string message)
        : base(message)
    {
    }
}
