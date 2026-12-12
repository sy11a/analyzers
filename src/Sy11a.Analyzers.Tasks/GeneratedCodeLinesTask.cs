using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Build.Framework;
using Sy11a.Metrics;

namespace Sy11a.Analyzers.Tasks;

// Sy11aComputeGeneratedCodeLines (R-038, #121): writes the per-file generated_code
// editorconfig of one project. The code is the package's former inline task
// (#186), moved with the same output (the section escaping is one loop instead of a
// Replace chain, the EF check is Sy11a.Metrics' class), so the file it writes is
// byte-identical: MSBuild has no
// expression for a per-item test like "the file name matches an EF migration
// pattern" or a per-item string rewrite like the glob escaping of a path, and the
// task writes the file itself instead of returning TaskItems for WriteLinesToFile:
// a TaskItem runs its ItemSpec through FileUtilities.FixFilePath (which on Linux
// turns every '\' into '/', turning the glob escapes into path separators) and
// through MSBuild's %-escaping on top, either of which mangles the content. The
// lint recomputes the same content (RepositoryChecks.GeneratedCodeConfigContentMatches)
// and refuses a file that differs.
public sealed class GeneratedCodeLinesTask : IGeneratedTask
{
    private const string CompileItemsName = "CompileItems";
    private const string ProjectDirectoryName = "ProjectDirectory";
    private const string BaseIntermediateOutputPathName = "BaseIntermediateOutputPath";
    private const string BaseOutputPathName = "BaseOutputPath";
    private const string FileName = "File";

    // The characters a section name escapes with a backslash: the glob
    // metacharacters of Roslyn's section matcher, and the backslash itself.
    private const string GlobMetacharacters = "\\*?[]{},#";

    // The parameter values MSBuild handed over, by parameter name.
    private readonly Dictionary<string, object?> _values = [with(StringComparer.Ordinal)];

    /// <inheritdoc />
    public IBuildEngine? BuildEngine { get; set; }

    /// <inheritdoc />
    public ITaskHost? HostObject { get; set; }

    // The inline task's ParameterGroup: every parameter is an input and required.
    internal static TaskPropertyInfo[] Parameters()
    {
        return
        [
            new TaskPropertyInfo(CompileItemsName, typeof(ITaskItem[]), output: false, required: true),
            new TaskPropertyInfo(ProjectDirectoryName, typeof(string), output: false, required: true),
            new TaskPropertyInfo(BaseIntermediateOutputPathName, typeof(string), output: false, required: true),
            new TaskPropertyInfo(BaseOutputPathName, typeof(string), output: false, required: true),
            new TaskPropertyInfo(FileName, typeof(string), output: false, required: true),
        ];
    }

    /// <inheritdoc />
    public void SetPropertyValue(TaskPropertyInfo property, object value)
        => _values[KnownName(property)] = value;

    /// <inheritdoc />
    public object? GetPropertyValue(TaskPropertyInfo property)
        => _values.TryGetValue(KnownName(property), out object? value) ? value : null;

    /// <inheritdoc />
    public bool Execute()
    {
        string projectDirectory = Path.GetFullPath(Text(ProjectDirectoryName) ?? string.Empty);
        string outputContent = ComputeContent(projectDirectory);

        // Written directly here, and only when the content differs so unchanged builds
        // stay incremental (the old WriteOnlyWhenDifferent behavior, in the task).
        string outputPath = Path.GetFullPath(Path.Combine(projectDirectory, Text(FileName)));
        if (File.Exists(outputPath) && string.Equals(File.ReadAllText(outputPath), outputContent, StringComparison.Ordinal))
        {
            return true;
        }

        _ = Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? projectDirectory);
        File.WriteAllText(outputPath, outputContent);
        return true;
    }

    private string ComputeContent(string projectDirectory)
    {
        StringBuilder content = new();
        _ = content.Append("is_global = true").Append('\n');

        string? baseIntermediateOutputPath = Text(BaseIntermediateOutputPathName);
        string? baseOutputPath = Text(BaseOutputPathName);
        string? objDirectory = string.IsNullOrEmpty(baseIntermediateOutputPath)
            ? null
            : AppendSeparator(Path.GetFullPath(Path.Combine(projectDirectory, baseIntermediateOutputPath)));
        string? outDirectory = string.IsNullOrEmpty(baseOutputPath)
            ? null
            : AppendSeparator(Path.GetFullPath(Path.Combine(projectDirectory, baseOutputPath)));

        if (!_values.TryGetValue(CompileItemsName, out object? items) || items is not ITaskItem[] compileItems)
        {
            return content.ToString();
        }

        foreach (ITaskItem? item in compileItems)
        {
            if (item is null)
            {
                continue;
            }

            // R-038's "repository's source tree", not only the project directory: a
            // linked file (Compile Include="../Shared/X.cs") is compiled yet lives
            // outside the project directory and still counts. What does not count is
            // the build's own output (the obj/bin roots) and a file straight from a
            // NuGet package (carrying NuGetPackageId metadata): neither is the
            // repository's source. An item whose package lacks that metadata is
            // analyzed - the list fails closed.
            string fullPath = Path.GetFullPath(Path.Combine(projectDirectory, item.ItemSpec));
            if ((objDirectory is not null && IsUnder(fullPath, objDirectory))
                || (outDirectory is not null && IsUnder(fullPath, outDirectory))
                || !string.IsNullOrEmpty(item.GetMetadata("NuGetPackageId")))
            {
                continue;
            }

            string value = EfMigrationFileName.IsMatch(Path.GetFileName(fullPath)) ? "true" : "false";
            _ = content.Append('[').Append(EscapeSectionName(fullPath)).Append(']').Append('\n');
            _ = content.Append("generated_code = ").Append(value).Append('\n');
        }

        return content.ToString();
    }

    // A parameter MSBuild handed over as a string; null when it was not set.
    private string? Text(string name)
        => _values.TryGetValue(name, out object? value) ? (string?)value : null;

    // The name of one of the task's parameters; any other is the caller's error.
    private static string KnownName(TaskPropertyInfo property)
    {
        if (property is null)
        {
            throw new ArgumentNullException(nameof(property));
        }

        if (Array.FindIndex(Parameters(), parameter => string.Equals(parameter.Name, property.Name, StringComparison.Ordinal)) < 0)
        {
            throw new ArgumentException($"Sy11aComputeGeneratedCodeLines has no parameter '{property.Name}'", nameof(property));
        }

        return property.Name;
    }

    // The comparison follows the platform's file system: ordinal where file names
    // are case-sensitive (Linux), case-insensitive where they are not (Windows,
    // macOS). A wrong comparison fails open in BOTH directions: ignoring case on
    // Linux makes a source folder 'Bin/' next to the output 'bin/' count as build
    // output, so it loses its `generated_code = false` and Roslyn's header
    // heuristic decides; matching case on Windows lets output directories spelled
    // in another casing count as source.
    private static bool IsUnder(string fullPath, string directory)
    {
        StringComparison comparison = Path.DirectorySeparatorChar is '\\'
            || RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return fullPath.StartsWith(AppendSeparator(directory), comparison);
    }

    private static string AppendSeparator(string path)
    {
        if (path.Length is 0
            || path[path.Length - 1] == Path.DirectorySeparatorChar
            || path[path.Length - 1] == Path.AltDirectorySeparatorChar)
        {
            return path;
        }

        return path + Path.DirectorySeparatorChar;
    }

    // Section names are globs in Roslyn, so a path must reach the section matcher as
    // a literal: every glob metacharacter is escaped with a backslash. A Windows
    // path separator is rewritten to '/' first, so nothing is left to escape there;
    // a literal '\' remains possible on Unix and is doubled like any other
    // metacharacter. The escaped names stay inside the section grammar the compiler
    // accepts (a backslash before a non-'#' character is read as a literal
    // character, `\#` is an escaped '#').
    private static string EscapeSectionName(string path)
    {
        if (Path.DirectorySeparatorChar is '\\')
        {
            path = path.Replace('\\', '/');
        }

        StringBuilder escaped = new(path.Length);
        foreach (char c in path)
        {
            if (GlobMetacharacters.IndexOf(c) >= 0)
            {
                _ = escaped.Append('\\');
            }

            _ = escaped.Append(c);
        }

        return escaped.ToString();
    }
}
