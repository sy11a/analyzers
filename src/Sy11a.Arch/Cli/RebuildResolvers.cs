using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;

namespace Sy11a.Arch.Cli;

// The reference resolvers of a rebuilt project's compilation options
// (#1369 review M1, defence in depth next to the Regular-only parse kind):
// each resolves nothing and opens nothing, so no name a load result holds -
// a `#load` or `#r` of a script, a doc-comment `<include file=...>`, a
// PermissionSet attribute's File - makes the parent read a host file.
//
// Roslyn 5.12, read from the assemblies: ProjectState.FixProjectInfo fills
// in only missing compilation and parse options, never a resolver, and the
// serializer's defaults (XmlFileResolver, SourceFileResolver,
// DesktopStrongNameProvider) apply to the out-of-process workspace only.
// The explicit resolvers keep that so whatever a later Roslyn defaults.
//
// NormalizePath answers null, which Roslyn reads as "keep the path as it
// is" (SyntaxTree.GetNormalizedPath, GetDisplayPath), exactly what a null
// resolver gives: file-local type names, caller file paths and interceptor
// locations are unchanged.
internal static class RebuildResolvers
{
    public static SourceReferenceResolver Source { get; } = new NoSourceResolver();

    public static MetadataReferenceResolver Metadata { get; } = new NoMetadataResolver();

    public static XmlReferenceResolver Xml { get; } = new NoXmlResolver();

    private static IOException Refused(string resolvedPath)
        => new($"the rebuild reads no file through a reference resolver (#1369): {resolvedPath}");

    private sealed class NoSourceResolver : SourceReferenceResolver
    {
        public override bool Equals([NotNullWhen(true)] object? other) => other is NoSourceResolver;

        public override int GetHashCode() => typeof(NoSourceResolver).GetHashCode();

        public override string? NormalizePath(string path, string? baseFilePath) => null;

        public override string? ResolveReference(string path, string? baseFilePath) => null;

        public override Stream OpenRead(string resolvedPath) => throw Refused(resolvedPath);
    }

    private sealed class NoMetadataResolver : MetadataReferenceResolver
    {
        public override bool Equals([NotNullWhen(true)] object? other) => other is NoMetadataResolver;

        public override int GetHashCode() => typeof(NoMetadataResolver).GetHashCode();

        public override ImmutableArray<PortableExecutableReference> ResolveReference(string reference, string? baseFilePath, MetadataReferenceProperties properties) => [];
    }

    private sealed class NoXmlResolver : XmlReferenceResolver
    {
        public override bool Equals([NotNullWhen(true)] object? other) => other is NoXmlResolver;

        public override int GetHashCode() => typeof(NoXmlResolver).GetHashCode();

        public override string? ResolveReference(string path, string? baseFilePath) => null;

        public override Stream OpenRead(string resolvedPath) => throw Refused(resolvedPath);
    }
}
