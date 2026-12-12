using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Sy11a.Arch.Cli;

// The options half of LoadResultWriter (#1369 S2b): the C# parse and
// compilation option fields LoadResultOptions rebuilds. The language version
// is the SPECIFIED one, so the parent's options map it to the same effective
// version; the public key is the compiled assembly's identity key (the key
// file the project names is not carried).
internal static class LoadResultOptionsWriter
{
    public static LoadResultParseOptions Parse(CSharpParseOptions options)
    {
        return new(
            options.SpecifiedLanguageVersion.ToDisplayString(),
            [.. options.PreprocessorSymbolNames],
            options.DocumentationMode,
            options.SpecifiedKind,
            options.Features.ToDictionary(feature => feature.Key, feature => feature.Value, StringComparer.Ordinal));
    }

    public static LoadResultCompileOptions Compile(CSharpCompilationOptions options, ImmutableArray<byte> publicKey)
    {
        return new(
            options.OutputKind,
            options.ModuleName,
            options.MainTypeName,
            options.AllowUnsafe,
            options.CheckOverflow,
            options.Platform,
            options.OptimizationLevel,
            options.NullableContextOptions,
            options.WarningLevel,
            options.GeneralDiagnosticOption,
            options.SpecificDiagnosticOptions.ToDictionary(option => option.Key, option => option.Value, StringComparer.Ordinal),
            options.Deterministic,
            publicKey.IsDefaultOrEmpty ? null : Convert.ToHexString(publicKey.AsSpan()));
    }
}
