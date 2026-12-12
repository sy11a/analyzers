using Microsoft.CodeAnalysis;

namespace Sy11a.Arch.Cli;

// The C# compilation options of one project (#1369 S2b): the fields that
// change binding or the compiler's diagnostics (SY-NOTBUILT reads the CS
// errors). CryptoPublicKey is the assembly's public key as hex: a signed
// project's identity decides which InternalsVisibleTo grants reach it, and
// the parent sets the key itself (public sign) instead of reading a key file.
internal sealed record LoadResultCompileOptions(
    OutputKind OutputKind,
    string? ModuleName,
    string? MainTypeName,
    bool AllowUnsafe,
    bool CheckOverflow,
    Platform Platform,
    OptimizationLevel Optimization,
    NullableContextOptions Nullable,
    int WarningLevel,
    ReportDiagnostic GeneralDiagnosticOption,
    IReadOnlyDictionary<string, ReportDiagnostic> SpecificDiagnosticOptions,
    bool Deterministic,
    string? CryptoPublicKey);
