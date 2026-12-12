using System.Collections.Immutable;
using Sy11a.Gate.Settings;
using Sy11a.Git.Inputs;
using Sy11a.Git.Settings;

namespace Sy11a.Git.Rules;

// The generated set of the generated-output rules (case 0010 R-068 to
// R-070): the names of the directories a build, a restore or a test run
// writes, and where a head has them.
//
// A set directory is present where a path of the head runs through it, and
// producible where the head holds what writes it: `bin/` and `obj/` beside
// every project, `node_modules/` beside every `package.json`. Names compare
// ordinally: MSBuild and npm write the names in lower case, and a tree
// cased on Windows (`Bin/`) is out of scope.
internal static class GeneratedSet
{
    // The editor settings file SYG0116 reads (R-070).
    public const string EditorSettingsPath = ".vscode/settings.json";

    private const string GitIgnoreName = ".gitignore";
    private const string PackageJsonName = "package.json";

    // The built-in names (R-068); `git.generatedDirs` adds to them.
    public static ImmutableArray<string> BuiltIn { get; } = ["bin", "obj", "publish", "TestResults", "node_modules", ".vs", "packages"];

    // The names of the set: the built-in ones and the repository's own.
    public static IReadOnlySet<string> Names(GateSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        HashSet<string> names = [with(StringComparer.Ordinal), .. BuiltIn];
        names.UnionWith(settings.GetStrings(GitSettings.GeneratedDirsKey));
        return names;
    }

    // The present set directories of the head, in ordinal order. Only the
    // outermost one of a path counts: a set directory inside another is
    // inside one already present, and untracking or ignoring the outer one
    // covers it.
    public static IReadOnlyList<string> Present(IReadOnlyList<string> headFiles, IReadOnlySet<string> names)
    {
        ArgumentNullException.ThrowIfNull(headFiles);
        ArgumentNullException.ThrowIfNull(names);

        HashSet<string> present = [with(StringComparer.Ordinal)];
        foreach (string path in headFiles)
        {
            int end = OutermostSetDirectoryEnd(path, names);
            if (end > 0)
            {
                _ = present.Add(path[..end]);
            }
        }

        return Sorted(present);
    }

    // The producible set directories of the head, in ordinal order: `bin`
    // and `obj` beside each project, `node_modules` beside each
    // `package.json`. A producer inside a set directory (a `package.json`
    // under `node_modules/`) produces into a directory present already, so
    // it gives none.
    public static IReadOnlyList<string> Producible(IReadOnlyList<string> headFiles, IReadOnlySet<string> names)
    {
        ArgumentNullException.ThrowIfNull(headFiles);
        ArgumentNullException.ThrowIfNull(names);

        HashSet<string> producible = [with(StringComparer.Ordinal)];
        foreach (string path in headFiles)
        {
            if (OutermostSetDirectoryEnd(path, names) < 0)
            {
                producible.UnionWith(ProducedBy(path));
            }
        }

        return Sorted(producible);
    }

    // The present and the producible set directories, each once, in
    // ordinal order.
    public static IReadOnlyList<string> PresentOrProducible(IReadOnlyList<string> headFiles, IReadOnlySet<string> names)
    {
        HashSet<string> all = new(Present(headFiles, names), StringComparer.Ordinal);
        all.UnionWith(Producible(headFiles, names));
        return Sorted(all);
    }

    // The head paths under a directory, in ordinal order.
    public static IReadOnlyList<string> TrackedUnder(string directory, IReadOnlyList<string> headFiles)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(headFiles);

        string prefix = directory + "/";
        return Sorted(headFiles.Where(path => path.StartsWith(prefix, StringComparison.Ordinal)));
    }

    // The head path that writes a producible directory (the first project
    // beside `bin` or `obj`, the `package.json` beside `node_modules`), or
    // null for a directory nothing of the head writes.
    public static string? ProducerOf(string directory, IReadOnlyList<string> headFiles)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(headFiles);

        string parent = DirectoryOf(directory);
        return Sorted(headFiles.Where(path => string.Equals(DirectoryOf(path), parent, StringComparison.Ordinal)
                && ProducedBy(path).Contains(directory, StringComparer.Ordinal)))
            .FirstOrDefault();
    }

    // The SYG0114 trigger (R-068): the change touches a `.gitignore`, a
    // project, a `package.json` or the settings file at the root.
    public static bool TouchesIgnoreInputs(GitChange change)
    {
        ArgumentNullException.ThrowIfNull(change);

        return change.ChangedPaths.Any(static changed => IsProducerOrIgnore(changed.Path)
            || string.Equals(changed.Path, SettingsFile.FileName, StringComparison.Ordinal));
    }

    // The SYG0116 trigger (R-070): the change touches the editor settings,
    // a `.gitignore`, a project or a `package.json`.
    public static bool TouchesEditorInputs(GitChange change)
    {
        ArgumentNullException.ThrowIfNull(change);

        return change.ChangedPaths.Any(static changed => IsProducerOrIgnore(changed.Path)
            || string.Equals(changed.Path, EditorSettingsPath, StringComparison.Ordinal));
    }

    // Whether the path is a `.gitignore` file.
    public static bool IsGitIgnore(string path)
        => string.Equals(FileName(path), GitIgnoreName, StringComparison.Ordinal);

    // The directory of a path, empty at the root.
    public static string DirectoryOf(string path)
    {
        int slash = path.LastIndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? string.Empty : path[..slash];
    }

    // The last part of a path.
    public static string FileName(string path)
    {
        int slash = path.LastIndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? path : path[(slash + 1)..];
    }

    // Whether the path is a `.gitignore`, a project or a `package.json`.
    private static bool IsProducerOrIgnore(string path)
        => IsGitIgnore(path) || ProducedBy(path).Count > 0;

    // The set directories a head path writes: `bin` and `obj` for a
    // project, `node_modules` for a `package.json`, none for any other.
    private static IReadOnlyList<string> ProducedBy(string path)
    {
        string name = FileName(path);
        string directory = DirectoryOf(path);
        if (name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            return [Join(directory, "bin"), Join(directory, "obj")];
        }

        return string.Equals(name, PackageJsonName, StringComparison.Ordinal) ? [Join(directory, "node_modules")] : [];
    }

    // The length of the path up to the outermost of its directories that
    // the set names, or -1 when none does. The last part is the file, not
    // a directory.
    private static int OutermostSetDirectoryEnd(string path, IReadOnlySet<string> names)
    {
        int start = 0;
        int slash = path.IndexOf('/', StringComparison.Ordinal);
        while (slash >= 0)
        {
            if (names.Contains(path[start..slash]))
            {
                return slash;
            }

            start = slash + 1;
            slash = path.IndexOf('/', start, StringComparison.Ordinal);
        }

        return -1;
    }

    private static string Join(string directory, string name)
        => directory.Length is 0 ? name : directory + "/" + name;

    private static List<string> Sorted(IEnumerable<string> paths)
        => [.. paths.Order(StringComparer.Ordinal)];
}
