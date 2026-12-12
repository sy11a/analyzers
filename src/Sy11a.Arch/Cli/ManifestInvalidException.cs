namespace Sy11a.Arch.Cli;

// `architecture.yaml` was found but the parser rejected it. Surfaces a
// SY-MANIFEST tool problem with the parse errors.
internal sealed class ManifestInvalidException : Exception
{
    public ManifestInvalidException(string message)
        : base(message)
    {
    }
}
