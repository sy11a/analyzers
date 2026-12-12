using System.Text.RegularExpressions;

namespace Sy11a.Test.Cli;

// Reads the errors of a base-tree build (#1120, R-103). Every `error <CODE>` line counts, of any prefix (CS,
// IDE, SYT, MSB, NU, ...), because the base build runs head test code against base production code and any
// diagnostic that stops it means the rows did not run. Warnings never count. Pure: the output is the only input.
internal static partial class BaseBuildErrorClassifier
{
    // MSBuild's canonical line: `<origin>: error <CODE>: <message>`; the origin is `path(line,col)` or a tool name.
    [GeneratedRegex(@"^(?<origin>.*?)\s*:\s*(?:[^:]*\s)?error\s*(?<code>[A-Za-z]+[0-9]+)?\s*:\s*(?<message>.*)$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ErrorLine { get; }

    [GeneratedRegex(@"^(?<file>.*)\((?<line>[0-9]+)(?:,[0-9]+){0,3}\)$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Origin { get; }

    // The project suffix MSBuild appends to a message: ` [/path/Project.csproj]`.
    [GeneratedRegex(@"\s*\[[^\]]*\.(?:csproj|vbproj|fsproj|proj)\]\s*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ProjectSuffix { get; }

    public static IReadOnlyList<BaseBuildError> Parse(string output)
    {
        ArgumentNullException.ThrowIfNull(output);

        List<BaseBuildError> errors = [];
        HashSet<(string?, int?, string, string)> seen = [];
        foreach (string rawLine in output.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (!line.Contains("error", StringComparison.Ordinal))
            {
                continue;
            }

            Match match = ErrorLine.Match(line);
            if (!match.Success)
            {
                continue;
            }

            string code = match.Groups["code"].Success ? match.Groups["code"].Value : "ERROR";
            string message = ProjectSuffix.Replace(match.Groups["message"].Value, string.Empty).Trim();
            (string? file, int? lineNumber) = ReadOrigin(match.Groups["origin"].Value.Trim());
            if (seen.Add((file, lineNumber, code, message)))
            {
                errors.Add(new BaseBuildError(file, lineNumber, code, message));
            }
        }

        return errors;
    }

    // The distinct files the errors name, in first-seen order; null when any error names no file (an error with
    // no file is not one a restored test file can cure).
    public static IReadOnlyList<string>? FilesOf(IReadOnlyList<BaseBuildError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);

        List<string> files = [];
        foreach (BaseBuildError error in errors)
        {
            if (error.File is not { } file)
            {
                return null;
            }

            if (!files.Contains(file, StringComparer.Ordinal))
            {
                files.Add(file);
            }
        }

        return files;
    }

    // "CS0103, CS1061: first message; ..." : the codes and the first three errors, for the UNRUN detail.
    public static string Describe(IReadOnlyList<BaseBuildError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);

        if (errors.Count is 0)
        {
            return "the build failed without a diagnostic";
        }

        string codes = string.Join(", ", errors.Select(static e => e.Code).Distinct(StringComparer.Ordinal));
        string first = string.Join("; ", errors.Take(3).Select(static e => e.File is null ? e.Message : $"{e.File}: {e.Message}"));
        return $"the base build failed ({codes}): {first}";
    }

    private static (string? File, int? Line) ReadOrigin(string origin)
    {
        Match match = Origin.Match(origin);
        if (match.Success)
        {
            return (match.Groups["file"].Value, int.Parse(match.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture));
        }

        return (null, null);
    }
}
