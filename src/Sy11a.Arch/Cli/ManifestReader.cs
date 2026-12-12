using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Arch.Cli;

// Reads `architecture.yaml` from the repository root for `diagram`, which
// needs the manifest without going through the SYA rule passes. Surface
// errors specific to the two failure shapes (missing vs invalid) so the
// command can emit a SY-MANIFEST tool problem with the right message.
internal static class ManifestReader
{
    public static ManifestLoad Read(string repositoryRoot)
        => ReadFile(Path.Combine(repositoryRoot, "architecture.yaml"));

    // The root manifest of a load that passed the pin (#1419): parsed from
    // the pin's one read, or its SY-MANIFEST problem thrown, never read
    // again. The pin is required (#1419 review minor 2): a null used to fall
    // back to a fresh read of the disk after the sandboxed load, the read the
    // pin exists to avoid; a caller with no pin calls Read(root).
    public static ManifestLoad Read(string repositoryRoot, PinnedManifest pinned)
    {
        ArgumentNullException.ThrowIfNull(pinned);

        return pinned.Parse(Path.Combine(repositoryRoot, "architecture.yaml"));
    }

    public static ManifestLoad ReadFile(string manifestPath)
        => Parse(manifestPath, ReadText(manifestPath));

    // The manifest's text, read and not yet parsed (#1419): profile mode
    // reads the workspace's manifest before the sandboxed load and judges
    // with these bytes (ArchLoader). The failures are ReadFile's.
    public static string ReadText(string manifestPath)
    {
        try
        {
            return File.ReadAllText(manifestPath);
        }
        catch (FileNotFoundException)
        {
            throw new ManifestMissingException($"architecture.yaml not found at {manifestPath}; every repository needs one");
        }
        catch (DirectoryNotFoundException)
        {
            throw new ManifestMissingException($"the directory of architecture.yaml does not exist: {manifestPath}");
        }
        catch (IOException ioEx)
        {
            throw new ManifestMissingException($"could not read architecture.yaml at {manifestPath}: {ioEx.Message}");
        }
        catch (UnauthorizedAccessException accessEx)
        {
            throw new ManifestMissingException($"could not read architecture.yaml at {manifestPath}: {accessEx.Message}");
        }
        catch (System.Security.SecurityException securityEx)
        {
            throw new ManifestMissingException($"could not read architecture.yaml at {manifestPath}: {securityEx.Message}");
        }
    }

    // The manifest parsed from text the caller read (ReadText); an invalid
    // one throws ManifestInvalidException, as ReadFile does.
    public static ManifestLoad Parse(string manifestPath, string text)
    {
        ManifestParseResult parsed = ManifestParser.Parse(manifestPath, SourceText.From(text));
        if (parsed.Success && parsed.Manifest is not null)
        {
            return new ManifestLoad(parsed.Manifest);
        }

        string problemText = parsed.Problems.Length is 0
            ? $"{manifestPath}: the manifest is invalid"
            : FormatProblems(parsed.Problems, manifestPath);
        throw new ManifestInvalidException(problemText);
    }

    private static string FormatProblems(ImmutableArray<ManifestProblem> problems, string manifestPath)
    {
        const int maxReported = 20;
        int reported = Math.Min(problems.Length, maxReported);
        List<string> lines = [];
        for (int i = 0; i < reported; i++)
        {
            ManifestProblem problem = problems[i];
            int startLine = problem.Span.Start.Line + 1;
            int startColumn = problem.Span.Start.Character + 1;
            lines.Add(startLine.ToString(CultureInfo.InvariantCulture) + ":" + startColumn.ToString(CultureInfo.InvariantCulture) + " " + problem.Message);
        }

        string joined = string.Join(Environment.NewLine, lines);
        if (problems.Length > maxReported)
        {
            int more = problems.Length - maxReported;
            joined += Environment.NewLine + "and " + more.ToString(CultureInfo.InvariantCulture) + " more";
        }

        return $"{manifestPath}: {joined}";
    }
}
