using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Sy11a.Gate;

namespace Sy11a.Git.Rules;

// The projects a solution file lists (case 0010 R-066).
//
// A solution names its projects in two ways: a `.slnx` names them in the
// `Path` attribute of a `Project` element, a `.sln` names them in a
// `Project("{...}") = "name", "path"` line. The paths are relative to the
// directory of the solution, and a solution folder (a `.sln` entry that
// names no project) is not one.
internal static partial class SolutionProjects
{
    [GeneratedRegex(
        "^Project\\(\"\\{[^}]+\\}\"\\)\\s*=\\s*\"[^\"]*\",\\s*\"(?<path>[^\"]+)\"",
        RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex ProjectLinePattern { get; }

    // The character budget of a solution: 4 Mi characters, far above any
    // real solution (the `.slnx` of this repository is a few KiB).
    //
    // The solution is read from the head of the pull request, which is
    // untrusted input: a solution that is larger than the budget is
    // refused before it reaches the parser, so a planted file cannot make
    // the rule parse megabytes of text (R-005).
    //
    // The budget bounds the parse (the regex of a `.sln` and the XML
    // reader of a `.slnx`), not the read: `ReadFileAtAsync` reads the
    // whole blob of the solution first, so a planted file can still make
    // the rule hold a body of megabytes in memory. The reads move onto
    // the bounded runner with the other git reads (issue #889).
    private const int MaxSolutionChars = 4 * 1024 * 1024;

    // The projects the solution lists: their paths, repository-relative and
    // with '/' as the separator.
    //
    // A solution that does not parse is a FormatException: the caller turns
    // it into the problem that ends the run.
    public static IReadOnlyList<string> Parse(string solutionPath, string text)
    {
        ArgumentNullException.ThrowIfNull(solutionPath);
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length > MaxSolutionChars)
        {
            throw new FormatException(
                $"the solution is larger than {MaxSolutionChars.ToString(CultureInfo.InvariantCulture)} characters");
        }

        string directory = DirectoryOf(solutionPath);
        List<string> projects = [];
        foreach (string path in PathsOf(solutionPath, text))
        {
            string? normalized = Normalize(directory, path);
            if (normalized is not null)
            {
                projects.Add(normalized);
            }
        }

        return projects;
    }

    // The solution the fix names: the one whose directory holds the
    // project, the deepest of them. A repository whose solutions all sit in
    // a directory the project is not in falls back to the first solution at
    // the root of the repository, and then to the first of them.
    public static string? TargetFor(string project, IReadOnlyList<string> solutions)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(solutions);

        if (solutions.Count is 0)
        {
            return null;
        }

        string? deepest = null;
        int deepestLength = -1;
        foreach (string solution in solutions)
        {
            string directory = DirectoryOf(solution);
            if (directory.Length is 0 || !IsUnder(project, directory))
            {
                continue;
            }

            if (directory.Length > deepestLength)
            {
                deepest = solution;
                deepestLength = directory.Length;
            }
        }

        if (deepest is not null)
        {
            return deepest;
        }

        foreach (string solution in solutions)
        {
            if (DirectoryOf(solution).Length is 0)
            {
                return solution;
            }
        }

        return solutions[0];
    }

    // The paths the solution names, as they are written: the `Path`
    // attribute of every `Project` element of a `.slnx`, at any depth, and
    // the path of every project line of a `.sln`.
    private static IReadOnlyList<string> PathsOf(string solutionPath, string text)
    {
        if (solutionPath.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
        {
            return SlnxPaths(text);
        }

        return SlnPaths(text);
    }

    // The paths of a `.slnx`: the `Path` attribute of every `Project`
    // element, the ones inside a `Folder` element too.
    //
    // A DTD is prohibited and no resolver is set, so a solution that names
    // an entity expands nothing (R-005).
    //
    // The reader holds the same character budget as `Parse` as a
    // backstop: `Parse` refuses a longer text first, so the reader's own
    // bound trips only if that check is ever removed. The head tree is
    // untrusted input (R-005).
    //
    // The bound is on the parse, not on the read: the blob of the solution
    // is read whole before the reader sees it, and that read is unbounded
    // until the git reads move onto the bounded runner (issue #889).
    private static IReadOnlyList<string> SlnxPaths(string text)
    {
        XmlReaderSettings settings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxSolutionChars,
        };

        try
        {
            using XmlReader reader = XmlReader.Create(new StringReader(text), settings);
            XDocument document = XDocument.Load(reader);
            List<string> paths = [];
            foreach (XElement project in document.Descendants("Project"))
            {
                string? path = project.Attribute("Path")?.Value;
                if (!string.IsNullOrWhiteSpace(path))
                {
                    paths.Add(path);
                }
            }

            return paths;
        }
        catch (XmlException error)
        {
            throw new FormatException($"the solution does not parse: {error.Message}", error);
        }
    }

    // The paths of a `.sln`: the second path of every project line. A
    // solution folder names no project, and a line whose path does not end
    // in `proj` is one.
    //
    // The pattern has a timeout, and a solution whose lines take longer
    // than it to match is a solution that does not parse: the caller turns
    // it into the problem that ends the run.
    private static IReadOnlyList<string> SlnPaths(string text)
    {
        List<string> paths = [];
        try
        {
            foreach (Match match in ProjectLinePattern.Matches(text))
            {
                string path = match.Groups["path"].Value;
                if (path.EndsWith("proj", StringComparison.OrdinalIgnoreCase))
                {
                    paths.Add(path);
                }
            }
        }
        catch (RegexMatchTimeoutException error)
        {
            throw new FormatException($"the solution does not parse: {error.Message}", error);
        }

        return paths;
    }

    // The path as the repository holds it: the separators are '/', the
    // `.` and the `..` of the path are resolved (`RepositoryPath.Resolve`,
    // the one way the repository holds a path), and a path that leaves the
    // root of the repository is dropped.
    private static string? Normalize(string directory, string path)
    {
        string combined = path.Replace('\\', '/');
        if (directory.Length > 0)
        {
            combined = directory + "/" + combined;
        }

        return RepositoryPath.Resolve(combined);
    }

    // The directory of a path: the part before its last separator, and
    // nothing at all for a path at the root of the repository.
    private static string DirectoryOf(string path)
    {
        int slash = path.LastIndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? string.Empty : path[..slash];
    }

    // Whether the path is in the directory: the directory is a whole
    // directory of it, so a sibling whose name starts with the same text is
    // not in it.
    private static bool IsUnder(string path, string directory)
        => path.StartsWith(directory + "/", StringComparison.OrdinalIgnoreCase);
}
