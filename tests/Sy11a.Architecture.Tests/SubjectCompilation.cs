using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// The in-memory compilation both sides measure. Loaded twice: by the tests (Roslyn 4.8, with <c>Sy11a.Metrics</c>) and
/// by the isolated runner (the SDK's Roslyn, with NetAnalyzers). It must not touch xunit.
/// </summary>
internal static class SubjectCompilation
{
    public static readonly string[] RuleIds = ["CA1501", "CA1502", "CA1505", "CA1506"];

    private static readonly string[] _referenceNames =
    [
        "System.Private.CoreLib",
        "System.Private.Uri",
        "System.Runtime",
        "System.Collections",
        "System.Linq",
        "System.Console",
        "System.Threading",
        "System.Collections.Concurrent",
    ];

    // Created once per loaded copy of this class (each load context has its own Roslyn): the files are read into native memory.
    private static readonly MetadataReference[] _references = CreateReferences();

    public static CSharpCompilation Create(string[] sources, CancellationToken cancellationToken)
    {
        CSharpCompilation compilation = CreateUnchecked(sources, cancellationToken);

        Diagnostic[] errors = [.. compilation.GetDiagnostics(cancellationToken).Where(d => d.Severity is DiagnosticSeverity.Error)];
        if (errors.Length > 0)
        {
            throw new InvalidOperationException("The subject sources do not compile: " + string.Join("; ", errors.Select(e => e.ToString())));
        }

        return compilation;
    }

    public static string LocationKey(Location location)
        => location.IsInSource ? $"{location.SourceTree.FilePath}:{location.SourceSpan}" : "-";

    public static CSharpCompilation CreateUnchecked(string[] sources, CancellationToken cancellationToken)
    {
        return CSharpCompilation.Create(
            "Subject",
            sources.Select((source, index) => CSharpSyntaxTree.ParseText(source, path: string.Create(CultureInfo.InvariantCulture, $"File{index}.cs"), cancellationToken: cancellationToken)),
            _references,
            CreateOptions());
    }

    private static MetadataReference[] CreateReferences()
    {
        string directory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        return [.. _referenceNames.Select(name => MetadataReference.CreateFromFile(Path.Combine(directory, name + ".dll")))];
    }

    private static CSharpCompilationOptions CreateOptions()
    {
        // The four rules are off by default; a specific diagnostic option turns each one on.
        Dictionary<string, ReportDiagnostic> enabled = RuleIds.ToDictionary(id => id, _ => ReportDiagnostic.Warn, StringComparer.Ordinal);
        return new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary).WithSpecificDiagnosticOptions(enabled);
    }
}
