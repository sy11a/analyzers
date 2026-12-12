using System.Text.Json;
using Microsoft.VisualStudio.SolutionPersistence;
using Microsoft.VisualStudio.SolutionPersistence.Model;
using Microsoft.VisualStudio.SolutionPersistence.Serializer;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The project files a load entry names, read by the parent itself (#1369
// S2b, plan section 1.3 "completeness"): the load result must hold every one
// of them. A .sln or .slnx is read with Microsoft.VisualStudio.
// SolutionPersistence, the pure parser Roslyn's MSBuildWorkspace reads
// solutions with (no MSBuild, nothing of the repository runs); a .slnf is its
// JSON (`solution.path`, `solution.projects`, relative to the .sln); a
// project file names itself. Only code projects count (.csproj, and .vbproj
// and .fsproj so a non-C# project cannot vanish from the result instead of
// being refused, #1317); shared, database, docker and other project kinds
// yield no compilation. A solution that cannot be read is SY-LOAD.
internal static class SolutionProjectFiles
{
    private const long MaxFilterBytes = 4L * 1024 * 1024;

    private static readonly string[] _codeProjectExtensions = [".csproj", ".vbproj", ".fsproj"];

    public static async Task<IReadOnlyList<string>> ListAsync(string entryFile, CancellationToken cancellationToken)
    {
        string extension = Path.GetExtension(entryFile);
        if (string.Equals(extension, ".slnf", StringComparison.OrdinalIgnoreCase))
        {
            return FilterProjects(entryFile);
        }

        if (!string.Equals(extension, ".sln", StringComparison.OrdinalIgnoreCase) && !string.Equals(extension, ".slnx", StringComparison.OrdinalIgnoreCase))
        {
            return [Path.GetFullPath(entryFile)];
        }

        ISolutionSerializer serializer = SolutionSerializers.GetSerializerByMoniker(entryFile)
            ?? throw LoadResultRefusedException.Load($"{ShownText.Neutralise(entryFile)} is not a solution file the gate can read");
        SolutionModel model;
        try
        {
            model = await serializer.OpenAsync(entryFile, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SolutionException or IOException or UnauthorizedAccessException)
        {
            throw LoadResultRefusedException.Load($"could not read the solution {ShownText.Neutralise(entryFile)}: {ShownText.Neutralise(ex.Message)}");
        }

        string directory = Path.GetDirectoryName(entryFile) ?? string.Empty;
        return CodeProjects(model.SolutionProjects.Select(project => project.FilePath), directory);
    }

    // A solution filter: the .sln it filters, and the projects it keeps,
    // relative to that .sln's directory (the format `dotnet` and Roslyn read).
    // The filter is the run's own target, read as text with a size bound.
    private static List<string> FilterProjects(string filterFile)
    {
        try
        {
            if (new FileInfo(filterFile).Length > MaxFilterBytes)
            {
                throw LoadResultRefusedException.Load($"the solution filter {ShownText.Neutralise(filterFile)} is larger than {MaxFilterBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)} bytes");
            }

            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(filterFile), new JsonDocumentOptions { MaxDepth = 8 });
            JsonElement solution = document.RootElement.GetProperty("solution");
            string solutionPath = Path.GetFullPath((solution.GetProperty("path").GetString() ?? string.Empty).Replace('\\', '/'), Path.GetDirectoryName(filterFile) ?? string.Empty);
            List<string> listed = [.. solution.GetProperty("projects").EnumerateArray().Select(project => project.GetString() ?? string.Empty)];
            return CodeProjects(listed, Path.GetDirectoryName(solutionPath) ?? string.Empty);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            throw LoadResultRefusedException.Load($"could not read the solution filter {ShownText.Neutralise(filterFile)}: {ShownText.Neutralise(ex.Message)}");
        }
    }

    // A listed path in a solution or filter uses '\' as its separator on
    // every platform (SolutionPersistence already converts; a filter does
    // not), as Roslyn's loader reads it.
    private static List<string> CodeProjects(IEnumerable<string> listed, string directory)
    {
        List<string> projects = [];
        foreach (string relative in listed)
        {
            string path = Path.GetFullPath(relative.Replace('\\', '/'), directory);
            if (_codeProjectExtensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
            {
                projects.Add(path);
            }
        }

        return projects;
    }
}
