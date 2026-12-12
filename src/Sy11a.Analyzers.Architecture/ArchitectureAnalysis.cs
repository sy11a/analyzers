using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Analyzers.Architecture;

// Parses and validates the architecture manifest once per compilation and shares the
// result with every SYA rule: a rule reads ManifestIsValid and runs only when the
// manifest is valid (R-031, while SYA0901 stands no other SYA rule runs).
public static class ArchitectureAnalysis
{
    private const string NoManifestMessage =
        "no architecture.yaml found above the project; every repository needs one (0003 R-036)";

    private static readonly char[] _pathSeparators = ['/', '\\'];
    private static readonly ConditionalWeakTable<Compilation, ArchitectureAnalysisResult> _results = new();

    public static ArchitectureAnalysisResult Get(Compilation compilation, ImmutableArray<AdditionalText> additionalFiles, CancellationToken cancellationToken)
        => _results.GetValue(compilation, _ => Analyze(additionalFiles, cancellationToken));

    private static ArchitectureAnalysisResult Analyze(ImmutableArray<AdditionalText> additionalFiles, CancellationToken cancellationToken)
    {
        List<AdditionalText> manifests = [];
        foreach (AdditionalText file in additionalFiles)
        {
            if (file.Path is { Length: > 0 } path && HasFileName(path, ArchitectureManifestAnalyzer.ManifestFileName))
            {
                manifests.Add(file);
            }
        }

        if (manifests.Count is 0)
        {
            return Problem(NoManifestMessage);
        }

        if (manifests.Count > 1)
        {
            List<string> paths = [with(manifests.Count)];
            foreach (AdditionalText file in manifests)
            {
                paths.Add("'" + file.Path + "'");
            }

            return Problem("more than one architecture.yaml was passed to the compiler: " + string.Join(", ", paths));
        }

        AdditionalText manifestFile = manifests[0];
        SourceText text = manifestFile.GetText(cancellationToken) ?? SourceText.From(string.Empty);
        ManifestParseResult parsed = ManifestParser.Parse(manifestFile.Path, text);
        if (parsed.Success)
        {
            return new ArchitectureAnalysisResult(parsed.Manifest, []);
        }

        ImmutableArray<Diagnostic>.Builder diagnostics = ImmutableArray.CreateBuilder<Diagnostic>(parsed.Problems.Length);
        foreach (ManifestProblem problem in parsed.Problems)
        {
            diagnostics.Add(Diagnostic.Create(ArchitectureManifestAnalyzer.ManifestRule, LocationOf(manifestFile.Path, text, problem.Span), problem.Message));
        }

        return new ArchitectureAnalysisResult(manifest: null, diagnostics.MoveToImmutable());
    }

    private static ArchitectureAnalysisResult Problem(string message) =>
        new(manifest: null, [Diagnostic.Create(ArchitectureManifestAnalyzer.ManifestRule, Location.None, message)]);

    private static bool HasFileName(string path, string fileName)
    {
        int index = path.LastIndexOfAny(_pathSeparators);
        string name = index < 0 ? path : path.Substring(index + 1);
        return string.Equals(name, fileName, StringComparison.Ordinal);
    }

    internal static Location LocationOf(string path, SourceText text, LinePositionSpan span)
    {
        LinePosition start = Clamp(span.Start, text);
        LinePosition end = Clamp(span.End, text);
        if (end < start)
        {
            end = start;
        }

        LinePositionSpan clamped = new(start, end);
        return Location.Create(path, text.Lines.GetTextSpan(clamped), clamped);
    }

    // The manifest's `SourceText` (case 0005 step 4 D2): the analyzer
    // passes the manifest as an `AdditionalFile`, but the `AdditionalFiles`
    // list is the only place that holds the path. `DependencyAnalyzer`,
    // `MetricAnalyzer` and `ShapeAnalyzer` all report a stale-debt
    // diagnostic at the entry's span in the manifest, so the lookup
    // lives here once.
    internal static SourceText ManifestTextOf(ImmutableArray<AdditionalText> additionalFiles, string manifestPath, CancellationToken cancellationToken)
    {
        foreach (AdditionalText file in additionalFiles)
        {
            if (string.Equals(file.Path, manifestPath, StringComparison.Ordinal))
            {
                return file.GetText(cancellationToken) ?? SourceText.From(string.Empty);
            }
        }

        return SourceText.From(string.Empty);
    }

    // The gate every analyzer's `RegisterCompilationStartAction` runs:
    // resolve the manifest, return null when the manifest is invalid
    // (a SYA0901 already stands, S-5) or when the project is a test
    // project (R-021). SYA00xx, SYA02xx and any future SYA analyzer
    // share this check, so the helper lives here once.
    internal static ArchitectureManifest? TryGetManifest(
        Compilation compilation,
        AnalyzerOptions options,
        CancellationToken cancellationToken)
    {
        ArchitectureAnalysisResult gate = Get(compilation, options.AdditionalFiles, cancellationToken);
        if (gate.Manifest is not { } manifest)
        {
            return null;
        }

        return TestProjectDetector.IsTestProject(compilation, options) ? null : manifest;
    }

    // The scaffold every architecture analyzer that runs at compilation
    // start shares (case 0005 step 4, R-031): register the
    // compilation-start action and gate it on a non-null
    // `TryGetManifest` result. The `ConfigureGeneratedCodeAnalysis`
    // and `EnableConcurrentExecution` calls stay in each analyzer's
    // `Initialize` so RS1025 and RS1026 see them on the
    // `AnalysisContext` directly. SYA0001..SYA0004 (`DependencyAnalyzer`)
    // and SYA0201..SYA0205 (`ShapeAnalyzer`) both go through this
    // entry point, so the gate lives here once.
    internal static void RegisterGated(
        AnalysisContext context,
        Action<CompilationStartAnalysisContext, ArchitectureManifest> action)
    {
        context.RegisterCompilationStartAction(startContext =>
        {
            if (TryGetManifest(startContext.Compilation, startContext.Options, startContext.CancellationToken) is not { } manifest)
            {
                return;
            }

            action(startContext, manifest);
        });
    }

    private static LinePosition Clamp(LinePosition position, SourceText text)
    {
        int line = Math.Min(Math.Max(position.Line, 0), text.Lines.Count - 1);
        TextLine textLine = text.Lines[line];
        int character = Math.Min(Math.Max(position.Character, 0), textLine.EndIncludingLineBreak - textLine.Start);
        return new LinePosition(line, character);
    }
}
