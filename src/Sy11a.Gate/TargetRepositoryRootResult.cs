using System.Diagnostics.CodeAnalysis;

namespace Sy11a.Gate;

// #881: the answer of `TargetRepositoryRoot.Resolve`: the repository
// root that owns the target, or the refusal message that replaces it.
// A refusal is a tool error (the calling CLI exits 2); every fallback
// root is decided inside the resolver, on the spelled path alone -
// the caller never invents one.
public sealed class TargetRepositoryRootResult
{
    private TargetRepositoryRootResult(string? root, string? refusal)
    {
        Root = root;
        Refusal = refusal;
    }

    // #881: private - callers go through TryResolve, which is the only
    // supported shape of the answer (exactly one of the two is set).
    private string? Root { get; }

    private string? Refusal { get; }

    public static TargetRepositoryRootResult Ok(string root) => new(root, refusal: null);

    public static TargetRepositoryRootResult Refuse(string refusal) => new(root: null, refusal);

    // Exactly one of the two is set: true with the root, false with the
    // refusal the CLI writes to stderr before exiting 2.
    public bool TryResolve([NotNullWhen(true)] out string? root, [NotNullWhen(false)] out string? refusal)
    {
        root = Root;
        refusal = Refusal;
        return Root is not null;
    }
}
