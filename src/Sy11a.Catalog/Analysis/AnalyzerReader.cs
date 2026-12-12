using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Security;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Sy11a.Catalog.Analysis;

internal static class AnalyzerReader
{
    private static readonly PropertyInfo _supportedDiagnosticsProperty =
        typeof(DiagnosticAnalyzer).GetProperty(nameof(DiagnosticAnalyzer.SupportedDiagnostics))!;
    private static readonly PropertyInfo _fixableDiagnosticIdsProperty =
        typeof(CodeFixProvider).GetProperty(nameof(CodeFixProvider.FixableDiagnosticIds))!;
    private static readonly MethodInfo _getFixAllProviderMethod =
        typeof(CodeFixProvider).GetMethod(nameof(CodeFixProvider.GetFixAllProvider))!;

    public static LoadOutcome Load(string assemblyPath, CancellationToken cancellationToken)
    {
        List<string> warnings = [];
        List<string> skipped = [];
        List<AnalyzerInfo> analyzers = [];
        List<CodeFixInfo> codeFixes = [];

        if (!TryLoadAssembly(assemblyPath, out Assembly? assembly, out string? assemblyError))
        {
            return new LoadOutcome(assemblyPath, analyzers, codeFixes, new[] { assemblyError! }, skipped);
        }

        Type[] types = EnumerateTypes(assembly!, assemblyPath, warnings, skipped);

        foreach (Type? type in types)
        {
            if (type is null)
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            AccumulateType(type, analyzers, codeFixes, warnings, skipped);
        }

        return new LoadOutcome(assemblyPath, analyzers, codeFixes, warnings, skipped);
    }

    private static bool TryLoadAssembly(string assemblyPath, out Assembly? assembly, out string? error)
    {
        try
        {
            AnalyzerLoadContext alc = new(assemblyPath);
            assembly = alc.LoadFromAssemblyPath(assemblyPath);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException
            or ArgumentException or NotSupportedException or SecurityException)
        {
            assembly = null;
            error = $"Failed to load '{assemblyPath}': {ex.Message}";
            return false;
        }
    }

    private static Type[] EnumerateTypes(Assembly assembly, string assemblyPath, List<string> warnings, List<string> skipped)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            Type[] types = [.. ex.Types.OfType<Type>()];
            int failedCount = ex.Types.Count(t => t is null);
            if (failedCount > 0)
            {
                skipped.Add(string.Create(CultureInfo.InvariantCulture, $"<{failedCount} unresolved types in '{Path.GetFileName(assemblyPath)}'>"));
                warnings.Add(BuildReflectionTypeLoadWarning(assemblyPath, failedCount, ex.LoaderExceptions));
            }
            return types;
        }
        catch (Exception ex) when (ex is TypeLoadException or SecurityException)
        {
            warnings.Add($"Failed to enumerate types in '{assemblyPath}': {ex.Message}");
            Type[] empty = [];
            return empty;
        }
    }

    private static void AccumulateType(
        Type type,
        List<AnalyzerInfo> analyzers,
        List<CodeFixInfo> codeFixes,
        List<string> warnings,
        List<string> skipped)
    {
        if (TryReadAnalyzer(type, out AnalyzerInfo? analyzerInfo, out string? warning))
        {
            analyzers.Add(analyzerInfo!);
        }
        else if (warning is not null)
        {
            warnings.Add(warning);
            skipped.Add(type.FullName ?? type.Name);
        }

        if (TryReadCodeFix(type, out CodeFixInfo? codeFixInfo, out string? cfWarning))
        {
            codeFixes.Add(codeFixInfo!);
        }
        else if (cfWarning is not null)
        {
            warnings.Add(cfWarning);
            if (!skipped.Contains(type.FullName ?? type.Name))
            {
                skipped.Add(type.FullName ?? type.Name);
            }
        }
    }

    private static string BuildReflectionTypeLoadWarning(
        string assemblyPath,
        int failedCount,
        Exception?[] loaderExceptions)
    {
        string fileName = Path.GetFileName(assemblyPath);
        SortedSet<string> distinctMessages = [with(StringComparer.Ordinal)];
        foreach (Exception? exception in loaderExceptions)
        {
            if (exception is null)
            {
                continue;
            }

            string message = exception.Message;
            if (string.IsNullOrEmpty(message))
            {
                continue;
            }

            _ = distinctMessages.Add(message);
        }

        int total = distinctMessages.Count;
        const int MaxShown = 3;
        SortedSet<string> shown = total <= MaxShown
            ? distinctMessages
            : new SortedSet<string>(distinctMessages.Take(MaxShown), StringComparer.Ordinal);

        string summary = string.Join("; ", shown);
        if (total > MaxShown)
        {
            summary += string.Create(CultureInfo.InvariantCulture, $" (+{total - MaxShown} more)");
        }

        return string.Create(CultureInfo.InvariantCulture, $"ReflectionTypeLoadException while reading '{fileName}': {failedCount} type(s) failed to load. {summary}");
    }

    private static bool TryReadAnalyzer(Type type, out AnalyzerInfo? info, out string? warning)
    {
        info = null;
        warning = null;

        if (!typeof(DiagnosticAnalyzer).IsAssignableFrom(type))
        {
            return false;
        }

        if (type.IsAbstract)
        {
            return false;
        }

        DiagnosticAnalyzerAttribute? attribute = type.GetCustomAttribute<DiagnosticAnalyzerAttribute>(inherit: false);
        if (attribute is null)
        {
            return false;
        }

        string[] languages = attribute.Languages ?? [];
        if (!languages.Any(l => string.Equals(l, LanguageNames.CSharp, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        DiagnosticAnalyzer? instance;
        try
        {
            instance = (DiagnosticAnalyzer)Activator.CreateInstance(type)!;
        }
        catch (Exception ex) when (IsConstructionFailure(ex))
        {
            warning = $"Failed to construct '{type.FullName}': {ex.Message}";
            return false;
        }

        ImmutableArray<DiagnosticDescriptor> supported;
        try
        {
            supported = (ImmutableArray<DiagnosticDescriptor>)_supportedDiagnosticsProperty.GetValue(instance)!;
        }
        catch (Exception ex) when (ex is TargetInvocationException)
        {
            warning = $"Failed to read SupportedDiagnostics of '{type.FullName}': {ex.InnerException?.Message ?? ex.Message}";
            return false;
        }

        info = new AnalyzerInfo(
            supported.Where(d => d is not null).ToList(),
            SupportsCSharp: true,
            TypeName: type.FullName ?? type.Name);
        return true;
    }

    private static bool TryReadCodeFix(Type type, out CodeFixInfo? info, out string? warning)
    {
        info = null;
        warning = null;

        if (!IsCSharpCodeFix(type))
        {
            return false;
        }

        CodeFixProvider? instance = TryConstructCodeFix(type, out string? constructError);
        if (instance is null)
        {
            warning = constructError;
            return false;
        }

        IReadOnlyList<string>? fixable = TryReadFixableIds(instance, type, out string? idsError);
        if (fixable is null)
        {
            warning = idsError;
            return false;
        }

        bool hasFixAll;
        try
        {
            hasFixAll = _getFixAllProviderMethod.Invoke(instance, parameters: null) is not null;
        }
        catch (Exception ex) when (ex is TargetInvocationException)
        {
            warning = $"Failed to call GetFixAllProvider() on '{type.FullName}': {ex.InnerException?.Message ?? ex.Message}";
            return false;
        }

        info = new CodeFixInfo(
            FixableDiagnosticIds: fixable,
            FixAllProvider: hasFixAll,
            TypeName: type.FullName ?? type.Name);
        return true;
    }

    private static bool IsCSharpCodeFix(Type type)
    {
        if (!typeof(CodeFixProvider).IsAssignableFrom(type))
        {
            return false;
        }

        if (type.IsAbstract)
        {
            return false;
        }

        ExportCodeFixProviderAttribute? attribute = type.GetCustomAttribute<ExportCodeFixProviderAttribute>(inherit: false);
        if (attribute is null)
        {
            return false;
        }

        string[] languages = attribute.Languages ?? [];
        return languages.Any(l => string.Equals(l, LanguageNames.CSharp, StringComparison.OrdinalIgnoreCase));
    }

    private static CodeFixProvider? TryConstructCodeFix(Type type, out string? error)
    {
        error = null;
        try
        {
            return (CodeFixProvider)Activator.CreateInstance(type)!;
        }
        catch (Exception ex) when (IsConstructionFailure(ex))
        {
            error = $"Failed to construct code-fix provider '{type.FullName}': {ex.Message}";
            return null;
        }
    }

    private static IReadOnlyList<string>? TryReadFixableIds(CodeFixProvider instance, Type type, out string? error)
    {
        error = null;
        try
        {
            return ((ImmutableArray<string>)_fixableDiagnosticIdsProperty.GetValue(instance)!).ToList();
        }
        catch (Exception ex) when (ex is TargetInvocationException or InvalidOperationException)
        {
            error = $"Failed to read FixableDiagnosticIds of '{type.FullName}': {ex.InnerException?.Message ?? ex.Message}";
            return null;
        }
    }

    private static bool IsConstructionFailure(Exception ex)
    {
        return ex is TargetInvocationException or TypeInitializationException
            or MemberAccessException or TypeLoadException or NotSupportedException
            or ArgumentException or InvalidCastException
            or FileNotFoundException or FileLoadException or BadImageFormatException;
    }
}
