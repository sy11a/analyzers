using System.Xml;
using System.Xml.Linq;
using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// The Include patterns a test project declares its repository reads with
// (#1233).
//
// MSBuild expands a wildcard in an item's Include at evaluation, so the item
// list of a project that declares `src/*/Cli/CliRoot.cs` holds the files the
// glob matched - and nothing else. A file the change set DELETED is not among
// them, so the declared read of that file is invisible to the selection: the
// change reaches no test project (the #1206 miss class, for the declarations
// that hold a glob).
//
// The pattern survives only in the project file, so it is read there: the
// Include attributes of the project's own `Sy11aTestRepositoryReads` items,
// with the properties a declaration uses resolved against the project's
// directory (the shared helper, `ProjectItemPatterns`). The selection matches
// the changed files against the pattern segment by segment.
internal static class DeclaredReadPatterns
{
    // The item the reading project declares its reads in (#1233); the same
    // name the test gate's targets file and the arch rule read.
    internal const string ItemName = "Sy11aTestRepositoryReads";

    // The patterns of the project's own declarations.
    public static IReadOnlyList<string> Read(string projectPath)
    {
        ArgumentNullException.ThrowIfNull(projectPath);

        XDocument document;
        try
        {
            document = XDocument.Load(projectPath);
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
        catch (XmlException)
        {
            return [];
        }

        List<string> patterns = [];
        foreach (XElement element in document.Descendants())
        {
            if (!string.Equals(element.Name.LocalName, ItemName, StringComparison.Ordinal))
            {
                continue;
            }

            string? include = element.Attribute("Include")?.Value;
            if (include is null)
            {
                continue;
            }

            patterns.AddRange(ProjectItemPatterns.Split(include, projectPath));
        }

        return patterns;
    }
}
