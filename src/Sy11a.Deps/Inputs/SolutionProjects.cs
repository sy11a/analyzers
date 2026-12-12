using System.Text.RegularExpressions;
using System.Xml;
using Sy11a.Gate;

namespace Sy11a.Deps.Inputs;

// Reads the projects one solution lists (case 0011 R-001, plan ruling
// "Which projects SYV0022 reads") from the solution file's text the
// caller holds — later a git object; no file is opened and no process
// started here. A `.sln` is its line format, a `.slnx` is XML through
// `SafeXml`, whose refusals name the solution file themselves; both
// formats are capped at `SafeXml`'s million characters before they are
// read, and each listed path is resolved against the solution's own
// directory, to forward slashes, `..` folded. Text that is neither
// format is a problem: the gate reads the solution whole or not at all.
// Partial because the GeneratedRegex source generator needs the partial
// declaration.
internal static partial class SolutionProjects
{
    public static SolutionProjectsResult ListedIn(string solutionPath, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(solutionPath);
        try
        {
            return Listed(solutionPath, text);
        }
        catch (RegexMatchTimeoutException)
        {
            // A pattern's belt timeout fired: the solution is not read
            // within it, which is the ordinary refusal naming the file,
            // never an exception that escapes.
            return SolutionProjectsResult.Refused($"{solutionPath}: a pattern timed out while reading");
        }
    }

    private static SolutionProjectsResult Listed(string solutionPath, string text)
    {
        if (text.Length > SafeXml.MaxTextLength)
        {
            return SolutionProjectsResult.Refused($"{solutionPath}: larger than 1 million characters");
        }

        if (solutionPath.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
        {
            return Slnx(solutionPath, text);
        }

        return solutionPath.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
            ? Sln(solutionPath, text)
            : SolutionProjectsResult.Refused($"{solutionPath}: not a .sln or .slnx solution");
    }

    // A `.sln`: its project entries, `Project("{guid}") = "name",
    // "path", "{guid}"`, one per line, the path ending in a project
    // extension — a solution folder entry has none. The header names the
    // format, so text without it is not a solution the gate can read, and
    // a `Project(` line that does not parse is not skipped: it may be the
    // line that lists a project.
    private static SolutionProjectsResult Sln(string solutionPath, string text)
    {
        if (!text.Contains("Microsoft Visual Studio Solution File", StringComparison.Ordinal))
        {
            return SolutionProjectsResult.Refused($"{solutionPath}: not a Visual Studio solution");
        }

        Projects projects = new(solutionPath);
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (!line.StartsWith("Project(", StringComparison.Ordinal))
            {
                continue;
            }

            Match match = EntryPattern.Match(line);
            if (!match.Success)
            {
                return SolutionProjectsResult.Refused($"{solutionPath}: a Project line that does not parse: {RepositoryText.Quoted(line)}");
            }

            projects.Entry(match.Groups["path"].Value, projectFilesOnly: true);
        }

        return projects.Result();
    }

    // A `.slnx`: every `Project` element's `Path` attribute, nested
    // `Folder`s included, through `SafeXml` — the one way XML is opened.
    // A `Project` without a `Path` is a problem, not a skip: it is the
    // element that lists a project.
    private static SolutionProjectsResult Slnx(string solutionPath, string text)
    {
        Projects projects = new(solutionPath);
        SafeXml.Read(text, solutionPath, reader => ReadSlnxNode(reader, projects));
        return projects.Result();
    }

    private static void ReadSlnxNode(XmlReader reader, Projects projects)
    {
        if (reader.NodeType is not XmlNodeType.Element || reader.LocalName is not "Project")
        {
            return;
        }

        projects.Entry(reader.GetAttribute("Path"), projectFilesOnly: false);
    }

    // Collects the listed projects of either format: every entry is
    // resolved against the solution's directory, and the first entry that
    // does not resolve is the one problem — a solution is read whole or
    // not at all.
    private sealed class Projects(string solutionPath)
    {
        private readonly List<string> _listed = [];

        private string? _problem;

        public void Entry(string? path, bool projectFilesOnly)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                _problem ??= $"{solutionPath}: a Project without a Path";
                return;
            }

            if (projectFilesOnly && !HasProjectExtension(path))
            {
                return;
            }

            if (Relative(solutionPath, path) is not { } relative)
            {
                _problem ??= $"{solutionPath}: lists '{RepositoryText.Quoted(path)}', which is not inside the repository";
                return;
            }

            _listed.Add(relative);
        }

        public SolutionProjectsResult Result()
        {
            return _problem is { } refusal
                ? SolutionProjectsResult.Refused(refusal)
                : SolutionProjectsResult.Listed(_listed);
        }
    }

    private static bool HasProjectExtension(string path)
    {
        return path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase);
    }

    // The entry's path resolved against the solution's directory, to
    // forward slashes, `..` folded: null when the path is absolute or
    // climbs out of the repository root — either way it names a file the
    // gate cannot read from the repository's own objects.
    private static string? Relative(string solutionPath, string entryPath)
    {
        string entry = entryPath.Replace('\\', '/');
        if (entry.Length is 0 || entry[0] == '/' || IsDriveRooted(entry))
        {
            return null;
        }

        return Fold(DirectoryOf(solutionPath.Replace('\\', '/')), entry);
    }

    // A `C:`-style root, the way a Windows solution may carry it.
    private static bool IsDriveRooted(string path)
        => path.Length >= 2 && path[1] == ':' && char.IsAsciiLetter(path[0]);

    // The solution's own directory, forward slashes, empty when the
    // solution sits in the repository root.
    private static string DirectoryOf(string path)
    {
        int at = path.LastIndexOf('/', StringComparison.Ordinal);
        return at <= 0 ? string.Empty : path[..at];
    }

    // The `..` segments folded away; an empty segment (`a//b`) and `.`
    // skip. Null when a `..` climbs past the root: the path leaves the
    // repository.
    private static string? Fold(string directory, string entry)
    {
        string joined = directory.Length is 0 ? entry : directory + '/' + entry;
        return RepositoryPath.Resolve(joined);
    }

    // One project entry line of a `.sln`: the type guid, the name, the
    // path, the project guid — the path is the second quoted string of
    // the three. Linear, but the timeout stays as the belt the mirror's
    // patterns carry.
    [GeneratedRegex(@"^Project\(""[^""]*""\)\s*=\s*""[^""]*""\s*,\s*""(?<path>[^""]*)""\s*,\s*""[^""]*""\s*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex EntryPattern { get; }
}
