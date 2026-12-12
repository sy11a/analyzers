using Microsoft.CodeAnalysis;

namespace Sy11a.Arch.Cli;

// One read: the node that builds the path, the source file it sits in
// (absolute) and the repository path it builds.
internal sealed record RepositoryRead(SyntaxNode Node, string FilePath, RepositoryReadPath Path);
