using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using Microsoft.CodeAnalysis;

namespace Sy11a.Metrics;

/// <summary>
/// The boundary of the repository: the directory that holds <c>architecture.yaml</c> and everything under it.
/// A type that comes from a package or from the framework is outside the repository, while a packages folder or a
/// vendored DLL inside the repository is inside it: the boundary is stricter than the set of the repository's own
/// sources and never looser. The root is canonical, and a reference is inside when its spelled path is under it,
/// when its canonical path is under it, or when a spelled ancestor of it resolves to it: an in-repository link that
/// points outside stays inside, as for the analyzer, and a workspace reached through a symlink still matches. A
/// project reference that was built outside the repository is inside when its path is in the project-reference set.
/// </summary>
public static class RepositoryBoundary
{
    /// <summary>
    /// The repository root of a manifest: the directory that holds <c>architecture.yaml</c>, normalized and with a
    /// trailing <c>/</c>, so that only a path under that directory matches.
    /// </summary>
    /// <param name="manifestPath">The path of the manifest.</param>
    /// <returns>The root, with a trailing <c>/</c>; empty when the manifest path carries no directory.</returns>
    public static string RootFromManifestPath(string manifestPath)
    {
        if (string.IsNullOrEmpty(manifestPath))
        {
            return string.Empty;
        }

        string? directory = Path.GetDirectoryName(manifestPath);
        return string.IsNullOrEmpty(directory) ? string.Empty : RootFromDirectory(directory);
    }

    /// <summary>
    /// The repository root of a directory: the normalized path of the directory with a trailing <c>/</c>, so that
    /// only a path under that directory matches.
    /// </summary>
    /// <param name="repositoryDirectory">The directory of the repository.</param>
    /// <param name="canonicalize">
    /// The function that resolves the links of a path, applied to the directory before it is normalized; null when
    /// the caller compares the paths as they are spelled.
    /// </param>
    /// <returns>The root, with a trailing <c>/</c>; empty when the directory is empty.</returns>
    public static string RootFromDirectory(string repositoryDirectory, Func<string, string>? canonicalize = null)
    {
        if (string.IsNullOrEmpty(repositoryDirectory))
        {
            return string.Empty;
        }

        string? canonical = canonicalize?.Invoke(repositoryDirectory);
        string directory = canonical is { Length: > 0 } ? canonical : repositoryDirectory;
        string normalized = NormalizePath(directory);
        return normalized.EndsWith("/", StringComparison.Ordinal) ? normalized : normalized + "/";
    }

    /// <summary>
    /// A delegate that tells whether a type comes from outside the repository. A type declared in source is inside,
    /// a type from a project reference (a <see cref="CompilationReference"/>, the repository's own code in
    /// MSBuildWorkspace and in the IDE) is inside, and a type from an assembly under the repository root is inside;
    /// every other type is outside.
    /// </summary>
    /// <param name="compilation">The compilation the types belong to.</param>
    /// <param name="repositoryRoot">The root, as <see cref="RootFromManifestPath"/> or <see cref="RootFromDirectory"/> returns it.</param>
    /// <param name="canonicalize">
    /// The function that resolves the links of a path: it is applied to the path of a reference and to each of its
    /// parent directories before they are compared with the root. With a canonicalizer the root must be canonical
    /// too, as <see cref="RootFromDirectory"/> with the same canonicalizer returns it; null when both sides already
    /// carry the same spelling. The function itself may answer null, which means that the path cannot be resolved:
    /// such a reference is outside unless its spelling is under the root.
    /// </param>
    /// <param name="projectReferencePaths">
    /// The paths of the project references of the compilation, as the MSBuild property
    /// <c>Sy11aProjectReferenceAssemblies</c> spells them and <see cref="ParseProjectReferencePaths"/> decodes
    /// them. A reference whose path is in the set is inside, even when it was built outside the repository. Null
    /// when the caller has no such set.
    /// </param>
    /// <returns>The delegate that answers the question for a type.</returns>
    public static Func<INamedTypeSymbol, bool> IsOutside(
        Compilation compilation,
        string repositoryRoot,
        Func<string, string?>? canonicalize = null,
        IReadOnlyCollection<string>? projectReferencePaths = null)
    {
        // The set is built once, not per type: the delegate below is called for every type.
        HashSet<string>? projectReferences = projectReferencePaths is null ? null : ToPathSet(projectReferencePaths);
        // The answer for a reference path is computed once: every type of one assembly shares it.
        ConcurrentDictionary<string, bool> outsideByPath = new(PathComparer);
        return type => IsOutsideType(compilation, repositoryRoot, outsideByPath, canonicalize, projectReferences, type);
    }

    /// <summary>
    /// The paths of the project references of a compilation, as the MSBuild property
    /// <c>Sy11aProjectReferenceAssemblies</c> spells them: the value holds the paths of the assemblies that the
    /// project references contributed, separated by <c>|</c> and wrapped in a <c>|</c> on both ends, each path
    /// percent-encoded by the MSBuild side and decoded here. The wrappers and the empty entries they leave are
    /// skipped, so that the whitespace at the end of the first or the last path survives the trim the editorconfig
    /// makes. A null or blank value means that the property is not set, and the caller has no project-reference
    /// set.
    /// </summary>
    /// <param name="value">The value of the MSBuild property.</param>
    /// <returns>The normalized paths, or null when the value carries no path.</returns>
    public static IReadOnlyCollection<string>? ParseProjectReferencePaths(string? value)
    {
        if (value is null)
        {
            return null;
        }

        List<string> paths = NormalizePaths(DecodeEntries(value.Split('|')));
        return paths.Count is 0 ? null : paths;
    }

    private static bool IsOutsideType(
        Compilation compilation,
        string repositoryRoot,
        ConcurrentDictionary<string, bool> outsideByPath,
        Func<string, string?>? canonicalize,
        HashSet<string>? projectReferences,
        INamedTypeSymbol type)
    {
        foreach (Location location in type.Locations)
        {
            if (location.IsInSource)
            {
                return false;
            }
        }

        // The reference is looked up by path only: no file is read.
        MetadataReference? reference = compilation.GetMetadataReference(type.ContainingAssembly);
        if (reference is CompilationReference)
        {
            // A project reference: the code of the repository itself.
            return false;
        }

        if (reference is not PortableExecutableReference { FilePath.Length: > 0 } executable)
        {
            return true;
        }

        string filePath = executable.FilePath;
        string normalized = NormalizePath(filePath);
        if (outsideByPath.TryGetValue(normalized, out bool known))
        {
            return known;
        }

        bool outside = IsPathOutside(filePath, normalized, repositoryRoot, canonicalize, projectReferences);
        outsideByPath[normalized] = outside;
        return outside;
    }

    // The answer for one normalized reference path of a metadata reference.
    private static bool IsPathOutside(
        string filePath,
        string normalized,
        string repositoryRoot,
        Func<string, string?>? canonicalize,
        HashSet<string>? projectReferences)
    {
        // A project reference that was built outside the repository: MSBuild spelled its path, and the compiler
        // got that very spelling, so the path tells that the reference is one of ours.
        if (projectReferences?.Contains(normalized) is true)
        {
            return false;
        }

        if (normalized.StartsWith(repositoryRoot, PathComparison))
        {
            return false;
        }

        // The spelled check is the analyzer's rule, so sy11a-arch never counts as outside what the analyzer counts as
        // inside; the canonical check adds a workspace or a reference reached through a symlink.
        if (canonicalize is not { } resolve)
        {
            return true;
        }

        return IsOutsideByCanonical(filePath, normalized, repositoryRoot, resolve);
    }

    // IsOutsideByCanonical: the canonical path of the reference, and the ancestors of its spelling, decide.
    private static bool IsOutsideByCanonical(
        string filePath,
        string normalized,
        string repositoryRoot,
        Func<string, string?> resolve)
    {
        string? canonical = resolve(filePath);

        // Unresolvable -> only a spelled ancestor that resolves to the root makes it inside; otherwise
        // outside (#815); a reference spelled under the root was already answered above.
        if (canonical is null)
        {
            return !ResolvesToRoot(normalized, repositoryRoot, resolve);
        }

        string compared = canonical is { Length: > 0 } ? NormalizePath(canonical) : normalized;
        if (compared.StartsWith(repositoryRoot, PathComparison))
        {
            return false;
        }

        // The analyzer's spelled root is one of the spelled ancestors of the reference, so when the canonicalizer
        // returns the real path of that ancestor, it matches the canonical root the caller holds.
        return !ResolvesToRoot(normalized, repositoryRoot, resolve);
    }

    // The spelled ancestors of the reference, from its parent directory up to the root of the file system: one of
    // them that resolves to the root of the repository makes the reference inside it.
    private static bool ResolvesToRoot(
        string normalized,
        string repositoryRoot,
        Func<string, string?> resolve)
    {
        string? directory = Path.GetDirectoryName(normalized);
        while (!string.IsNullOrEmpty(directory))
        {
            string candidate = NormalizePath(directory);
            string? canonical = resolve(candidate);

            // An ancestor that cannot be resolved never matches the root (#815): the walk goes on to
            // the next ancestor, which may still resolve to it.
            if (canonical is not null)
            {
                string resolved = canonical is { Length: > 0 } ? NormalizePath(canonical) : candidate;
                string withSeparator = resolved.EndsWith("/", StringComparison.Ordinal) ? resolved : resolved + "/";
                if (string.Equals(withSeparator, repositoryRoot, PathComparison))
                {
                    return true;
                }
            }

            string? parent = Path.GetDirectoryName(candidate);
            if (parent is null || string.Equals(parent, candidate, PathComparison))
            {
                break;
            }

            directory = parent;
        }

        return false;
    }

    private static HashSet<string> ToPathSet(IReadOnlyCollection<string> paths) => new(NormalizePaths(paths), PathComparer);

    // The MSBuild side percent-encodes '%' and every character that cannot occur in the value ('|' the
    // separator, '#' and ';' where the generated editorconfig cuts a value, CR, LF, U+0085, U+2028 and
    // U+2029, the line breaks of the text the generated editorconfig is read as), so that
    // Uri.UnescapeDataString restores the path exactly and no entry is lost. The entries are decoded
    // here, before they are normalized.
    private static IEnumerable<string> DecodeEntries(IEnumerable<string> entries)
    {
        foreach (string entry in entries)
        {
            yield return Uri.UnescapeDataString(entry);
        }
    }

    private static List<string> NormalizePaths(IEnumerable<string> paths)
    {
        List<string> normalized = [];
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            normalized.Add(NormalizePath(path));
        }

        return normalized;
    }

    private static string NormalizePath(string path) => TrimTrailingSeparators(Path.GetFullPath(path).Replace('\\', '/'));

    private static string TrimTrailingSeparators(string path)
    {
        int end = path.Length;
        while (end > 0 && path[end - 1] == '/')
        {
            end--;
        }

        if (end is 0)
        {
            // The root of a file system ("/") keeps its separator.
            return path.Length is 0 ? string.Empty : "/";
        }

        if (end is 2 && path[1] is ':' && path.Length > 2)
        {
            // A drive root ("C:/") keeps its separator.
            return path.Substring(0, 3);
        }

        return path.Substring(0, end);
    }

    private static StringComparison PathComparison =>
        Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// The comparer of normalized paths on this platform, for the caches that key on them.
    /// </summary>
    public static StringComparer PathComparer =>
        Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}
