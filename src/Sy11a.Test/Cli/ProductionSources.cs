using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// The recursive walk of one production project's directory tree
// (R-091). Reads every `.cs` file under the project, excluding
// `bin/` and `obj/` and any nested directory that holds its own
// `*.csproj` (a child project's source is not the parent's
// compilation input). I/O failures throw `SourceReadException`;
// the caller maps them to a labelled stderr line and exit 2.
internal static class ProductionSources
{
    private static readonly char[] _pathSeparators = ['/', '\\'];

    // Reads every `.cs` file under `productionProjectDirectory` (a
    // repository-relative forward-slash path; "" is the repository root).
    public static IReadOnlyList<(string AbsolutePath, string Text)> Read(
        string productionProjectDirectory,
        string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(productionProjectDirectory);

        string rootAbsolute = PathHelper.CombineUnderRoot(repositoryRoot, productionProjectDirectory);
        if (!Directory.Exists(rootAbsolute))
        {
            return [];
        }

        HashSet<string> nestedProjectDirectories = CollectNestedProjectDirectories(rootAbsolute);
        List<(string AbsolutePath, string Text)> sources = [];
        WalkTree(rootAbsolute, rootAbsolute, nestedProjectDirectories, sources);
        sources.Sort(static (a, b) => string.CompareOrdinal(a.AbsolutePath, b.AbsolutePath));
        return sources;
    }

    private static HashSet<string> CollectNestedProjectDirectories(string rootAbsolute)
    {
        HashSet<string> nested = [with(StringComparer.Ordinal)];
        try
        {
            foreach (string projectFile in Directory.EnumerateFiles(rootAbsolute, "*.csproj", SearchOption.AllDirectories))
            {
                string? directory = Path.GetDirectoryName(projectFile);
                if (string.IsNullOrEmpty(directory) || PathHelper.PathsEqual(directory, rootAbsolute))
                {
                    continue;
                }

                _ = nested.Add(NormaliseForCompare(directory));
            }
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return nested;
    }

    // A `Directory.Build.props` can ship nested build outputs
    // (`bin/Debug/net10.0/`); the walk enters them, finds no `.cs`
    // files, and returns.
    private static void WalkTree(
        string rootAbsolute,
        string directory,
        HashSet<string> nestedProjectDirectories,
        List<(string AbsolutePath, string Text)> sources)
    {
        if (ShouldSkip(directory, rootAbsolute, nestedProjectDirectories))
        {
            return;
        }

        AppendSourceFiles(directory, sources);
        WalkSubdirectories(rootAbsolute, directory, nestedProjectDirectories, sources);
    }

    private static bool ShouldSkip(
        string directory,
        string rootAbsolute,
        HashSet<string> nestedProjectDirectories)
    {
        if (directory == rootAbsolute)
        {
            return false;
        }

        if (IsExcludedDirectory(directory))
        {
            return true;
        }

        string normalised = NormaliseForCompare(directory);
        return nestedProjectDirectories.Contains(normalised);
    }

    private static void AppendSourceFiles(string directory, List<(string AbsolutePath, string Text)> sources)
    {
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(directory, "*.cs", SearchOption.TopDirectoryOnly);
        }
        catch (DirectoryNotFoundException)
        {
            return;
        }
        catch (IOException ex)
        {
            throw new SourceReadException($"could not enumerate {directory}: {ex.Message}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new SourceReadException($"could not enumerate {directory}: {ex.Message}", ex);
        }

        foreach (string file in files)
        {
            sources.Add(ReadSourceFile(file));
        }
    }

    private static (string AbsolutePath, string Text) ReadSourceFile(string file)
    {
        try
        {
            return (file, File.ReadAllText(file));
        }
        catch (IOException ex)
        {
            throw new SourceReadException($"could not read {file}: {ex.Message}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new SourceReadException($"could not read {file}: {ex.Message}", ex);
        }
    }

    private static void WalkSubdirectories(
        string rootAbsolute,
        string directory,
        HashSet<string> nestedProjectDirectories,
        List<(string AbsolutePath, string Text)> sources)
    {
        IEnumerable<string> subdirectories;
        try
        {
            subdirectories = Directory.EnumerateDirectories(directory);
        }
        catch (DirectoryNotFoundException)
        {
            return;
        }
        catch (IOException ex)
        {
            throw new SourceReadException(
                $"could not enumerate subdirectories of {directory}: {ex.Message}",
                ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new SourceReadException(
                $"could not enumerate subdirectories of {directory}: {ex.Message}",
                ex);
        }

        foreach (string subdirectory in subdirectories)
        {
            WalkTree(rootAbsolute, subdirectory, nestedProjectDirectories, sources);
        }
    }

    // The shared `bin` / `obj` segment predicate the walk applies per
    // directory and `IsUnderExcludedDirectory` applies per segment of
    // the repo-relative path: one predicate, so the two checks stay in
    // lock-step (#345 review 2).
    private static bool IsExcludedDirectorySegment(string segment) =>
        segment is "bin" or "obj";

    private static bool IsExcludedDirectory(string directory)
    {
        ReadOnlySpan<char> span = directory.AsSpan().TrimEnd(_pathSeparators);
        int lastSlash = span.LastIndexOfAny(_pathSeparators);
        string last = lastSlash < 0 ? new string(span) : new string(span[(lastSlash + 1)..]);
        return IsExcludedDirectorySegment(last);
    }

    // True when any segment of the REPO-RELATIVE path of `absolutePath`
    // is `bin` or `obj` (the same segment predicate
    // `IsExcludedDirectory` applies per directory in the walk, so a
    // Csc-recorded source like `<project>/obj/Debug/net10.0/*.g.cs` is
    // filtered the same way `ProductionSources.Read` filters it out of
    // the hand-walked source set). Checking the full repo-relative
    // path also drops a project whose path below the repository root
    // contains a `bin` or `obj` folder (e.g. `src/bin/Foo/`); the walk
    // keeps that one because `ShouldSkip` only inspects the last
    // segment of the directory itself. The repo-relative form is
    // required: matching against the absolute path drops every source
    // file when the repository sits under any parent folder named
    // `bin` or `obj` (`/home/u/bin/repo`), the same bug
    // `JscpdSources.IsUnderExcludedDirectory` was hit by (measured,
    // 5.4.1). Used by `AffectedRunInputsBuilder.BuildForFull` to drop
    // the compiler-generated `*.AssemblyInfo.cs`, `GlobalUsings.g.cs`
    // and source-generator output from the Csc `Sources` list before
    // they become WholeFile entries (#345).
    // Expects `absolutePath` to be inside the repository; the caller
    // filters with `PathHelper.IsUnder` first, so `ToRepoRelative`
    // does not return a fallback absolute path here.
    internal static bool IsUnderExcludedDirectory(string absolutePath, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        string repoRelative = PathHelper.ToRepoRelative(absolutePath, repositoryRoot);
        foreach (string segment in repoRelative.Split('/'))
        {
            if (IsExcludedDirectorySegment(segment))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormaliseForCompare(string directory) =>
        directory.Replace('\\', '/').TrimEnd('/');
}
