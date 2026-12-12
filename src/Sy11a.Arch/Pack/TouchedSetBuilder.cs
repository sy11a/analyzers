using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Gate;

namespace Sy11a.Arch.Pack;

// Builds the touched set (case 0005 Shape item 6) from command-line
// arguments and the loaded `Microsoft.CodeAnalysis.Solution`.
//
// Each argument is one of:
//   - a path to an existing file (relative to the working directory or
//     absolute): it MUST be a Document of a loaded project (match by
//     `PathHelper.NormalizeAbsolute`'s form - absolute, OS-native, `\\`
//     folded only on Windows - the same key the `BuildDocumentIndex`
//     build uses, including documents that live outside the repository
//     root); the command exits 2 with
//     `sy11a-arch: not a document of the solution: <arg>` if nothing in
//     the loaded solution has that path. A file that is part of several
//     projects (multi-target: linked source, or multi-targeted
//     compilation) maps to several documents under one key. The file
//     gives its project name(s), the namespaces declared in its syntax
//     tree (file-scoped and block `BaseNamespaceDeclarationSyntax`; a
//     file with top-level types outside any namespace gives ""), and
//     the touched symbols (documentation ids of every type, member,
//     field and field-like event declared in the file);
//   - a parseable namespace without a `*` segment (a file that does not
//     exist yet, S-1): it gives that namespace only;
//   - anything else (including the empty string): exit 2 with
//     `sy11a-arch: not a file or namespace: <arg>` and the hint line.
//
// Files are stored as repo-relative paths with `/`
// (`PathHelper.ToRepoRelative`); the document index is keyed by
// absolute path so callers that already hold a repo-relative path
// (`UnmarkedShapeBuilder`, `PackDiff.FilterToSolutionDocuments`) can
// look the document up through `IndexKey`.
internal static class TouchedSetBuilder
{
    public static async Task<BuildOutcome> BuildAsync(
        Solution solution,
        string repositoryRoot,
        string workingDirectory,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(solution);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        ArgumentNullException.ThrowIfNull(arguments);

        Dictionary<string, TouchedFileAccumulator> filesByRepoPath = [with(StringComparer.Ordinal)];
        Dictionary<string, TouchedNamespace> namespaces = [with(StringComparer.Ordinal)];
        Dictionary<string, List<Document>> documentsByPath = BuildDocumentIndex(solution, cancellationToken);

        foreach (string argument in arguments)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string? absolute = TryResolveExistingPath(argument, workingDirectory);
            if (absolute is not null)
            {
                if (!documentsByPath.TryGetValue(absolute, out List<Document>? documents))
                {
                    return new BuildOutcome.Failure(
                        $"sy11a-arch: not a document of the solution: {argument}",
                        Hint: null);
                }

                foreach (Document document in documents)
                {
                    await AccumulateFileAsync(document, solution, repositoryRoot, filesByRepoPath, cancellationToken).ConfigureAwait(false);
                }

                continue;
            }

            if (IsPlainNamespace(argument))
            {
                _ = namespaces.TryAdd(argument, new TouchedNamespace(argument));
                continue;
            }

            return new BuildOutcome.Failure(
                $"sy11a-arch: not a file or namespace: {argument}",
                "hint: give an existing .cs path of the solution, or the target namespace of a new file");
        }

        List<TouchedFile> files = [with(filesByRepoPath.Count)];
        foreach (TouchedFileAccumulator acc in filesByRepoPath.Values)
        {
            files.Add(acc.ToTouchedFile());
        }

        files.Sort(static (x, y) => string.CompareOrdinal(x.RepoRelativePath, y.RepoRelativePath));

        List<TouchedNamespace> namespacesOut = [.. namespaces.Values];
        namespacesOut.Sort(static (x, y) => string.CompareOrdinal(x.Namespace, y.Namespace));

        return new BuildOutcome.Ok(new TouchedSet(files, namespacesOut));
    }

    // The shared absolute key used by `BuildDocumentIndex` and by every
    // caller that holds a repo-relative path (`UnmarkedShapeBuilder`,
    // `PackDiff.FilterToSolutionDocuments`): the combination of the
    // repository root and the repo-relative path, normalised to the same
    // absolute, OS-native form the document index stores (`\\` folded
    // only on Windows).
    internal static string IndexKey(string repoRelativePath, string repositoryRoot)
        => PathHelper.NormalizeAbsolute(Path.Combine(repositoryRoot, repoRelativePath));

    internal static Dictionary<string, List<Document>> BuildDocumentIndex(
        Solution solution,
        CancellationToken cancellationToken)
    {
        Dictionary<string, List<Document>> result = [with(StringComparer.Ordinal)];
        foreach (Project project in solution.Projects)
        {
            foreach (Document document in project.Documents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string? filePath = document.FilePath;
                if (string.IsNullOrEmpty(filePath))
                {
                    continue;
                }

                string key = PathHelper.NormalizeAbsolute(filePath);
                if (!result.TryGetValue(key, out List<Document>? list))
                {
                    list = [];
                    result[key] = list;
                }

                list.Add(document);
            }
        }

        return result;
    }

    private static string? TryResolveExistingPath(string argument, string workingDirectory)
    {
        string candidate;
        try
        {
            string rooted = Path.IsPathFullyQualified(argument)
                ? argument
                : Path.Combine(workingDirectory, argument);
            candidate = Path.GetFullPath(rooted);
        }
        catch (ArgumentException) { return null; }
        catch (PathTooLongException) { return null; }
        catch (NotSupportedException) { return null; }

        if (!File.Exists(candidate))
        {
            return null;
        }

        return PathHelper.NormalizeAbsolute(candidate);
    }

    // True when `text` parses as a namespace pattern with no `*` segment
    // (S-1, the case 0005 P1 plan, item 6). Used by `pack` to accept the
    // namespace of a file that does not exist yet. `rules` keeps the same
    // shape so the user sees the same wording for any invalid argument.
    public static bool IsPlainNamespace(string text)
    {
        if (!NamespacePattern.TryParse(text, out NamespacePattern? pattern) || pattern is null)
        {
            return false;
        }

        if (pattern.Pattern.Contains('*', StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    private static async Task AccumulateFileAsync(
        Document document,
        Solution solution,
        string repositoryRoot,
        Dictionary<string, TouchedFileAccumulator> filesByRepoPath,
        CancellationToken cancellationToken)
    {
        string? filePath = document.FilePath;
        if (string.IsNullOrEmpty(filePath))
        {
            return;
        }

        string normalized = PathHelper.NormalizeAbsolute(filePath);
        string repoRelative = PathHelper.ToRepoRelative(normalized, repositoryRoot);

        if (!filesByRepoPath.TryGetValue(repoRelative, out TouchedFileAccumulator? acc))
        {
            acc = new TouchedFileAccumulator(repoRelative);
            filesByRepoPath[repoRelative] = acc;
        }

        Project? project = solution.GetProject(document.Project.Id);
        _ = acc.ProjectNames.Add(project?.AssemblyName ?? string.Empty);

        SyntaxTree? tree = await document.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false);
        if (tree is null)
        {
            return;
        }

        SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (model is null)
        {
            return;
        }

        SyntaxNode root = await tree.GetRootAsync(cancellationToken).ConfigureAwait(false);
        CollectNamespaces(root, model, acc, cancellationToken);
        CollectSymbols(root, model, acc, cancellationToken);
        CollectDeclaredTypeNames(root, model, acc, cancellationToken);
    }

    private static void CollectNamespaces(
        SyntaxNode root,
        SemanticModel model,
        TouchedFileAccumulator acc,
        CancellationToken cancellationToken)
    {
        bool hasNamespaceDeclaration = false;
        foreach (SyntaxNode node in root.DescendantNodes())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node is not BaseNamespaceDeclarationSyntax and not FileScopedNamespaceDeclarationSyntax)
            {
                continue;
            }

            if (model.GetDeclaredSymbol(node, cancellationToken) is not INamespaceSymbol declared)
            {
                continue;
            }

            hasNamespaceDeclaration = true;
            _ = acc.Namespaces.Add(declared.IsGlobalNamespace ? string.Empty : declared.ToDisplayString());
        }

        // A file with top-level types outside any namespace: the
        // "global namespace" is a touched scope (case 0005 Shape item 6;
        // a top-level Program class is part of the user's working set
        // even though no `namespace` declaration names it). The early
        // exit avoids a second `DescendantNodes` walk when the file
        // already names a namespace.
        if (hasNamespaceDeclaration || !root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Any())
        {
            return;
        }

        _ = acc.Namespaces.Add(string.Empty);
    }

    private static void CollectSymbols(
        SyntaxNode root,
        SemanticModel model,
        TouchedFileAccumulator acc,
        CancellationToken cancellationToken)
    {
        foreach (MemberDeclarationSyntax member in root.DescendantNodes().OfType<MemberDeclarationSyntax>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (member is FieldDeclarationSyntax field)
            {
                AddFieldDeclarators(field.Declaration.Variables, model, acc, cancellationToken);
                continue;
            }

            if (member is EventFieldDeclarationSyntax eventField)
            {
                AddFieldDeclarators(eventField.Declaration.Variables, model, acc, cancellationToken);
                continue;
            }

            // Namespace declarations match `MemberDeclarationSyntax` too:
            // their `GetDocumentationCommentId` starts with "N:" and would
            // leak into the symbol set. Skip explicitly.
            if (member is BaseNamespaceDeclarationSyntax)
            {
                continue;
            }

            AddSymbol(member, model, acc, cancellationToken);
        }
    }

    private static void AddSymbol(
        SyntaxNode node,
        SemanticModel model,
        TouchedFileAccumulator acc,
        CancellationToken cancellationToken)
    {
        ISymbol? symbol = model.GetDeclaredSymbol(node, cancellationToken);
        if (symbol is null)
        {
            return;
        }

        string? id = symbol.GetDocumentationCommentId();
        if (string.IsNullOrEmpty(id))
        {
            return;
        }

        _ = acc.SymbolIds.Add(id);
    }

    private static void AddFieldDeclarators(
        SeparatedSyntaxList<VariableDeclaratorSyntax> declarators,
        SemanticModel model,
        TouchedFileAccumulator acc,
        CancellationToken cancellationToken)
    {
        foreach (VariableDeclaratorSyntax declarator in declarators)
        {
            ISymbol? symbol = model.GetDeclaredSymbol(declarator, cancellationToken);
            if (symbol is null)
            {
                continue;
            }

            string? id = symbol.GetDocumentationCommentId();
            if (string.IsNullOrEmpty(id))
            {
                continue;
            }

            _ = acc.SymbolIds.Add(id);
        }
    }

    // Collects the `ToDisplayString()` of every `BaseTypeDeclarationSyntax`
    // declared in the file: the same form `Lcom4Calculator.cs:193`
    // reports, so the structure section can match a touched type against
    // its own report without going back through the symbol model. Nested
    // types show up as `Outer.Inner`, which matches the calculator's
    // output for the same declarations. Sorting happens in
    // `TouchedFileAccumulator.ToTouchedFile` for the immutable
    // `DeclaredTypeFullNames` list the touched-set consumes.
    private static void CollectDeclaredTypeNames(
        SyntaxNode root,
        SemanticModel model,
        TouchedFileAccumulator acc,
        CancellationToken cancellationToken)
    {
        foreach (BaseTypeDeclarationSyntax typeDecl in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (model.GetDeclaredSymbol(typeDecl, cancellationToken) is not INamedTypeSymbol named)
            {
                continue;
            }

            _ = acc.DeclaredTypeNames.Add(named.ToDisplayString());
        }
    }

    private sealed class TouchedFileAccumulator
    {
        public TouchedFileAccumulator(string repoRelativePath) => RepoRelativePath = repoRelativePath;

        public string RepoRelativePath { get; }

        public HashSet<string> ProjectNames { get; } = [with(StringComparer.Ordinal)];

        public HashSet<string> Namespaces { get; } = [with(StringComparer.Ordinal)];

        public HashSet<string> SymbolIds { get; } = [with(StringComparer.Ordinal)];

        public HashSet<string> DeclaredTypeNames { get; } = [with(StringComparer.Ordinal)];

        public TouchedFile ToTouchedFile()
        {
            return new TouchedFile(
                RepoRelativePath: RepoRelativePath,
                ProjectNames: Sorted([.. ProjectNames]),
                NamespacesList: Sorted([.. Namespaces]),
                SymbolIdList: Sorted([.. SymbolIds]),
                DeclaredTypeFullNames: Sorted([.. DeclaredTypeNames]));
        }

        private static List<string> Sorted(List<string> values)
        {
            values.Sort(StringComparer.Ordinal);
            return values;
        }
    }
}
