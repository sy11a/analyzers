using Microsoft.CodeAnalysis;

namespace Sy11a.Arch.Cli;

// The C# parse options of one project (#1369 S2b). LangVersion is the
// specified version's display form (LanguageVersionFacts round-trips it);
// Features carries e.g. InterceptorsNamespaces, without which the output of
// an interceptor generator does not compile.
internal sealed record LoadResultParseOptions(
    string LangVersion,
    IReadOnlyList<string> PreprocessorSymbols,
    DocumentationMode DocumentationMode,
    SourceCodeKind Kind,
    IReadOnlyDictionary<string, string> Features);
