using Microsoft.CodeAnalysis;

namespace Sy11a.Arch.Cli;

// The seam between the walk and a changed file's base text (case 0006
// R-060 / R-061): the source reads the file as it was at the base ref
// and hands back the base tree with its semantic model, or null for a
// file that did not exist there. The walk's per-file loader is the
// production implementation (it memoises the read, so the base is read
// at most once per file and the metric pass and the SYA0005 pass share
// it); the two passes that need the base take the source as this
// interface, so neither of them builds a delegate.
internal interface IBaseTreeSource
{
    Task<(SyntaxTree Tree, SemanticModel Model)?> LoadAsync(CancellationToken ct);
}
