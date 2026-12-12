using System.Text.Json;
using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// The SARIF log of one compiled project, read from disk. The reading lives
// here so the report builder keeps its coupling under the SYA0103 ceiling:
// the JSON and IO types are the reader's, not the builder's.
internal static class SarifLogReader
{
    private static readonly JsonSerializerOptions _readerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public static SarifRoot? Read(CompiledProject project, List<ToolProblem> problems)
    {
        // An empty SarifPath means the Csc ran without an ErrorLog. The compiler
        // check has already emitted SY-BUILDPROP for it; nothing to read here.
        if (string.IsNullOrEmpty(project.SarifPath))
        {
            return null;
        }

        SarifRoot? root;
        try
        {
            using FileStream stream = File.OpenRead(project.SarifPath);
            root = JsonSerializer.Deserialize<SarifRoot>(stream, _readerOptions);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            problems.Add(new ToolProblem("SY-NOSARIF",
                UntrustedSpellingNote.Neutralise($"{project.ProjectName} ({project.TargetFramework}): {ex.Message}")));
            return null;
        }
        catch (JsonException ex)
        {
            problems.Add(new ToolProblem("SY-NOSARIF",
                UntrustedSpellingNote.Neutralise($"{project.ProjectName} ({project.TargetFramework}): invalid SARIF: {ex.Message}")));
            return null;
        }

        if (root is null)
        {
            problems.Add(new ToolProblem("SY-NOSARIF",
                UntrustedSpellingNote.Neutralise($"{project.ProjectName} ({project.TargetFramework}): empty SARIF log")));
        }

        return root;
    }
}
