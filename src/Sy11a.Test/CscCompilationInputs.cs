using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Gate;

namespace Sy11a.Test;

// Compiled Roslyn inputs of one project, derived from the recorded Csc inputs
// (plan 0002 M3, T25b, R-081 / R-082). Pure: no file system, no processes, no
// Roslyn compilation — every path is normalised relative to the project
// directory of the recorded CscEvidence, every Roslyn option is built from the
// items the Csc task was passed. ProjectCompilations (T25b-2) reads the source
// files and the metadata references; EvidenceCompilation.Create (T25b-2) then
// assembles the CSharpCompilation. The assembly name comes from OutputAssembly
// (the recorded Csc input) so InternalsVisibleTo resolves against the real
// assembly name; falling back to the project file name keeps the inputs usable
// when the Csc task ran without an OutputAssembly (a compile-only Csc).
internal sealed record CscCompilationInputs(
    string ProjectPath,
    string AssemblyName,
    IReadOnlyList<string> SourcePaths,
    IReadOnlyList<CscReference> References,
    CSharpParseOptions ParseOptions,
    CSharpCompilationOptions CompilationOptions)
{
    // Csc splits DefineConstants on `;`, `,` and space.
    private static readonly char[] _defineSeparatorChars = [';', ',', ' '];

    public static CscCompilationInputs From(CscEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);

        string projectDirectory = Path.GetDirectoryName(evidence.ProjectPath) ?? string.Empty;
        BuildEvidenceTask csc = evidence.Csc;

        return new CscCompilationInputs(
            evidence.ProjectPath,
            ResolveAssemblyName(csc, evidence.ProjectPath),
            ResolveSources(csc, projectDirectory),
            ResolveReferences(csc, projectDirectory),
            ResolveParseOptions(csc),
            ResolveCompilationOptions(csc));
    }

    private static BuildEvidenceTaskParameter? FindParameter(BuildEvidenceTask task, string name)
    {
        foreach (BuildEvidenceTaskParameter input in task.Inputs)
        {
            if (string.Equals(input.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return input;
            }
        }

        return null;
    }

    private static string? SpecOf(BuildEvidenceTaskParameter? parameter)
    {
        if (parameter is null || parameter.Items.Count is 0)
        {
            return null;
        }

        return parameter.Items[0].Spec;
    }

    private static string ResolveAssemblyName(BuildEvidenceTask csc, string projectPath)
    {
        BuildEvidenceTaskParameter? outputAssembly = FindParameter(csc, "OutputAssembly");
        string? spec = SpecOf(outputAssembly);
        if (!string.IsNullOrEmpty(spec))
        {
            string name = Path.GetFileNameWithoutExtension(spec);
            if (!string.IsNullOrEmpty(name))
            {
                return name;
            }
        }

        return Path.GetFileNameWithoutExtension(projectPath);
    }

    private static IReadOnlyList<string> ResolveSources(BuildEvidenceTask csc, string projectDirectory)
        => ResolvePaths(FindParameter(csc, "Sources"), projectDirectory);

    private static IReadOnlyList<CscReference> ResolveReferences(BuildEvidenceTask csc, string projectDirectory)
    {
        BuildEvidenceTaskParameter? parameter = FindParameter(csc, "References");
        if (parameter is null)
        {
            return [];
        }

        List<CscReference> result = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (BuildEvidenceItem item in parameter.Items)
        {
            string? path = ResolvePath(item.Spec, projectDirectory);
            if (path is null || !seen.Add(path))
            {
                continue;
            }

            result.Add(new CscReference(path, ResolveAliases(item)));
        }

        return result;
    }

    private static IReadOnlyList<string> ResolvePaths(BuildEvidenceTaskParameter? parameter, string projectDirectory)
    {
        if (parameter is null)
        {
            return [];
        }

        List<string> result = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (BuildEvidenceItem item in parameter.Items)
        {
            string? path = ResolvePath(item.Spec, projectDirectory);
            if (path is not null && seen.Add(path))
            {
                result.Add(path);
            }
        }

        return result;
    }

    // The path rule from the task: replace `\` with `/` (so a Windows-rooted
    // backslash path is still rooted), then either GetFullPath(spec) when
    // rooted or GetFullPath(Path.Combine(projectDirectory, spec)) otherwise;
    // the result is normalised to forward slashes so dedup is OS-canonical
    // (the gate is on Linux). Returns null for an empty spec so the caller can
    // skip the item.
    private static string? ResolvePath(string? spec, string projectDirectory)
    {
        if (string.IsNullOrEmpty(spec))
        {
            return null;
        }

        string slashed = spec.Replace('\\', '/');
        string combined = Path.IsPathFullyQualified(slashed)
            ? Path.GetFullPath(slashed)
            : Path.GetFullPath(Path.Combine(projectDirectory, slashed));
        return combined.Replace('\\', '/');
    }

    private static ImmutableArray<string> ResolveAliases(BuildEvidenceItem item)
    {
        if (!item.Metadata.TryGetValue("Aliases", out string? raw) || string.IsNullOrEmpty(raw))
        {
            return [];
        }

        List<string> result = [];
        foreach (string part in raw.Split(','))
        {
            string trimmed = part.Trim();
            if (trimmed.Length > 0)
            {
                result.Add(trimmed);
            }
        }

        return [.. result];
    }

    private static CSharpParseOptions ResolveParseOptions(BuildEvidenceTask csc)
    {
        LanguageVersion languageVersion = ResolveLanguageVersion(FindParameter(csc, "LangVersion"));
        IEnumerable<string> symbols = ResolveDefineConstants(FindParameter(csc, "DefineConstants"));
        CSharpParseOptions options = new(languageVersion, DocumentationMode.None, SourceCodeKind.Regular, symbols);
        return ApplyFeatures(options, FindParameter(csc, "Features"));
    }

    private static LanguageVersion ResolveLanguageVersion(BuildEvidenceTaskParameter? parameter)
    {
        string? spec = SpecOf(parameter);
        if (string.IsNullOrEmpty(spec))
        {
            return LanguageVersion.Default;
        }

        return LanguageVersionFacts.TryParse(spec, out LanguageVersion parsed)
            ? parsed
            : LanguageVersion.Default;
    }

    private static IEnumerable<string> ResolveDefineConstants(BuildEvidenceTaskParameter? parameter)
    {
        if (parameter is null)
        {
            return [];
        }

        List<string> result = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (BuildEvidenceItem item in parameter.Items)
        {
            if (string.IsNullOrEmpty(item.Spec))
            {
                continue;
            }

            foreach (string raw in item.Spec.Split(_defineSeparatorChars, StringSplitOptions.None))
            {
                string trimmed = raw.Trim();
                if (trimmed.Length > 0 && seen.Add(trimmed))
                {
                    result.Add(trimmed);
                }
            }
        }

        return result;
    }

    private static CSharpParseOptions ApplyFeatures(CSharpParseOptions options, BuildEvidenceTaskParameter? parameter)
    {
        if (parameter is null)
        {
            return options;
        }

        Dictionary<string, string> features = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (BuildEvidenceItem item in parameter.Items)
        {
            if (string.IsNullOrEmpty(item.Spec))
            {
                continue;
            }

            foreach (string raw in item.Spec.Split(';', StringSplitOptions.None))
            {
                if (raw.Length is 0)
                {
                    continue;
                }

                int eq = raw.IndexOf('=', StringComparison.Ordinal);
                if (eq < 0)
                {
                    features[raw] = "true";
                }
                else
                {
                    features[raw[..eq]] = raw[(eq + 1)..];
                }
            }
        }

        return features.Count is 0 ? options : options.WithFeatures(features);
    }

    private static CSharpCompilationOptions ResolveCompilationOptions(BuildEvidenceTask csc)
    {
        OutputKind outputKind = ResolveOutputKind(FindParameter(csc, "TargetType"));
        NullableContextOptions nullableContext = ResolveNullable(FindParameter(csc, "Nullable"));
        bool allowUnsafeBlocks = ResolveBool(FindParameter(csc, "AllowUnsafeBlocks"));
        bool overflowChecks = ResolveBool(FindParameter(csc, "CheckForOverflowUnderflow"));
        return new CSharpCompilationOptions(outputKind)
            .WithAllowUnsafe(allowUnsafeBlocks)
            .WithOverflowChecks(overflowChecks)
            .WithNullableContextOptions(nullableContext);
    }

    private static OutputKind ResolveOutputKind(BuildEvidenceTaskParameter? parameter)
    {
        string? spec = SpecOf(parameter);
        if (string.IsNullOrEmpty(spec))
        {
            return OutputKind.DynamicallyLinkedLibrary;
        }

        if (string.Equals(spec, "exe", StringComparison.OrdinalIgnoreCase))
        {
            return OutputKind.ConsoleApplication;
        }

        if (string.Equals(spec, "winexe", StringComparison.OrdinalIgnoreCase))
        {
            return OutputKind.WindowsApplication;
        }

        if (string.Equals(spec, "module", StringComparison.OrdinalIgnoreCase))
        {
            return OutputKind.NetModule;
        }

        if (string.Equals(spec, "appcontainerexe", StringComparison.OrdinalIgnoreCase))
        {
            return OutputKind.WindowsRuntimeApplication;
        }

        if (string.Equals(spec, "winmdobj", StringComparison.OrdinalIgnoreCase))
        {
            return OutputKind.WindowsRuntimeMetadata;
        }

        return OutputKind.DynamicallyLinkedLibrary;
    }

    private static NullableContextOptions ResolveNullable(BuildEvidenceTaskParameter? parameter)
    {
        string? spec = SpecOf(parameter);
        if (string.IsNullOrEmpty(spec))
        {
            return NullableContextOptions.Disable;
        }

        if (string.Equals(spec, "enable", StringComparison.OrdinalIgnoreCase))
        {
            return NullableContextOptions.Enable;
        }

        if (string.Equals(spec, "disable", StringComparison.OrdinalIgnoreCase))
        {
            return NullableContextOptions.Disable;
        }

        if (string.Equals(spec, "warnings", StringComparison.OrdinalIgnoreCase))
        {
            return NullableContextOptions.Warnings;
        }

        if (string.Equals(spec, "annotations", StringComparison.OrdinalIgnoreCase))
        {
            return NullableContextOptions.Annotations;
        }

        return NullableContextOptions.Disable;
    }

    private static bool ResolveBool(BuildEvidenceTaskParameter? parameter)
    {
        string? spec = SpecOf(parameter);
        return spec is not null && bool.TryParse(spec, out bool value) && value;
    }
}
