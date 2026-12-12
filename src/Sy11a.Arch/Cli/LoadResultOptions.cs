using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Sy11a.Arch.Cli;

// The parse and compilation options of a load-result project, checked and
// built in one step (#1369 S2b, plan section 1.3): every enum must hold a
// defined value (the JSON reader accepts a number or a flag combination),
// the language version must parse (LanguageVersionFacts), a preprocessor
// symbol must be an identifier, a diagnostic id must match
// ^[A-Za-z][A-Za-z0-9_]{0,63}$, and the public key must be hex. Roslyn's own
// argument checks run here too, so a value Roslyn rejects is a refusal of
// the result, not a crash of the rebuild. Only the Regular source code kind
// is accepted (#1369 review M1), and the compilation options carry resolvers
// that resolve nothing (RebuildResolvers).
internal static partial class LoadResultOptions
{
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,63}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DiagnosticIdPattern { get; }

    public static CSharpParseOptions Parse(LoadResultParseOptions? options, string project)
    {
        LoadResultParseOptions parse = options ?? throw LoadResultRefusedException.Sandbox($"project {project} has no parse options");
        if (!LanguageVersionFacts.TryParse(LoadResultText.Name(parse.LangVersion, $"the language version of {project}"), out LanguageVersion version))
        {
            throw LoadResultRefusedException.Sandbox($"project {project} names the unknown language version {LoadResultText.Shown(parse.LangVersion, "a language version")}");
        }

        List<string> symbols = [];
        foreach (string symbol in LoadResultText.List(parse.PreprocessorSymbols, $"the preprocessor symbols of {project}", LoadResultBounds.MaxPreprocessorSymbols))
        {
            symbols.Add(SyntaxFacts.IsValidIdentifier(LoadResultText.Name(symbol, $"a preprocessor symbol of {project}"))
                ? symbol
                : throw LoadResultRefusedException.Sandbox($"project {project} names the preprocessor symbol {LoadResultText.Shown(symbol, "a symbol")}, which is not an identifier"));
        }

        // Only regular sources (#1369 review M1): a Script or Interactive kind
        // would turn on #load and #r in every document of the project, so the
        // rebuild could be made to read a host file the result names.
        if (Defined(parse.Kind, project) is not SourceCodeKind.Regular)
        {
            throw LoadResultRefusedException.Sandbox($"project {project} has the SourceCodeKind value {parse.Kind}, which is not Regular: the rebuild parses no script");
        }

        return Guarded(project, () => new CSharpParseOptions(version, Defined(parse.DocumentationMode, project), SourceCodeKind.Regular, symbols)
            .WithFeatures(Features(parse.Features, project)));
    }

    public static CSharpCompilationOptions Compile(LoadResultCompileOptions? options, string project)
    {
        LoadResultCompileOptions compile = options ?? throw LoadResultRefusedException.Sandbox($"project {project} has no compilation options");
        if (compile.WarningLevel is < 0 or > LoadResultBounds.MaxWarningLevel)
        {
            throw LoadResultRefusedException.Sandbox($"project {project} has the warning level {LoadResultText.Count(compile.WarningLevel)}, outside 0 to {LoadResultText.Count(LoadResultBounds.MaxWarningLevel)}");
        }

        // A signed project's identity carries its public key: the parent sets
        // the key itself and public-signs, so no key file is read. The
        // resolvers resolve nothing (RebuildResolvers): no #load, #r,
        // doc-comment include or PermissionSet file reaches the host's disk.
        // The built options carry a null StrongNameProvider and neither a key
        // file nor a key container, so Roslyn has no provider to read a key
        // through (#1369); Unsigned refuses options that carry any of them.
        // The identity comparer is Roslyn's default, in memory, which a null
        // comparer means too.
        ImmutableArray<byte> publicKey = PublicKey(compile.CryptoPublicKey, project);
        string? moduleName = LoadResultText.OptionalName(compile.ModuleName, $"the module name of {project}");
        string? mainTypeName = LoadResultText.OptionalName(compile.MainTypeName, $"the main type name of {project}");
        Dictionary<string, ReportDiagnostic> specific = SpecificOptions(compile.SpecificDiagnosticOptions, project);
        return Unsigned(project, Guarded(project, () => new CSharpCompilationOptions(
            outputKind: Defined(compile.OutputKind, project),
            moduleName: moduleName,
            mainTypeName: mainTypeName,
            optimizationLevel: Defined(compile.Optimization, project),
            checkOverflow: compile.CheckOverflow,
            allowUnsafe: compile.AllowUnsafe,
            cryptoPublicKey: publicKey,
            platform: Defined(compile.Platform, project),
            generalDiagnosticOption: Defined(compile.GeneralDiagnosticOption, project),
            warningLevel: compile.WarningLevel,
            specificDiagnosticOptions: specific,
            deterministic: compile.Deterministic,
            xmlReferenceResolver: RebuildResolvers.Xml,
            sourceReferenceResolver: RebuildResolvers.Source,
            metadataReferenceResolver: RebuildResolvers.Metadata,
            assemblyIdentityComparer: AssemblyIdentityComparer.Default,
            publicSign: !publicKey.IsEmpty,
            nullableContextOptions: Defined(compile.Nullable, project))));
    }

    // No strong-name route out of the rebuild (#1369): a provider, a key file
    // or a key container would let Roslyn read a key from the host's disk.
    private static CSharpCompilationOptions Unsigned(string project, CSharpCompilationOptions built)
    {
        return built.StrongNameProvider is null && built.CryptoKeyFile is null && built.CryptoKeyContainer is null
            ? built
            : throw LoadResultRefusedException.Sandbox($"project {project} has compilation options with a strong-name provider, key file or key container: the rebuild reads no key");
    }

    private static Dictionary<string, ReportDiagnostic> SpecificOptions(IReadOnlyDictionary<string, ReportDiagnostic>? options, string project)
    {
        return LoadResultText.EachEntry(options, $"the specific diagnostic options of {project}", LoadResultBounds.MaxSpecificDiagnosticOptions, option => DiagnosticIdPattern.IsMatch(option.Key)
            ? new KeyValuePair<string, ReportDiagnostic>(option.Key, Defined(option.Value, project))
            : throw LoadResultRefusedException.Sandbox($"project {project} names the diagnostic id {LoadResultText.Shown(option.Key, "a diagnostic id")}, which is not an id"));
    }

    private static Dictionary<string, string> Features(IReadOnlyDictionary<string, string>? features, string project)
    {
        return LoadResultText.EachEntry(features, $"the parse features of {project}", LoadResultBounds.MaxFeatures, feature => new KeyValuePair<string, string>(
            LoadResultText.Name(feature.Key, $"a parse feature of {project}"),
            LoadResultText.PropertyValue(feature.Value, $"the parse feature {feature.Key} of {project}")));
    }

    private static ImmutableArray<byte> PublicKey(string? hex, string project)
    {
        if (hex is null)
        {
            return [];
        }

        if (hex.Length > LoadResultBounds.MaxPublicKeyHexChars || hex.Length % 2 is not 0 || !hex.All(c => char.IsAsciiHexDigit(c)))
        {
            throw LoadResultRefusedException.Sandbox($"project {project} has a public key that is not bounded hex");
        }

        return [.. Convert.FromHexString(hex)];
    }

    private static T Defined<T>(T value, string project)
        where T : struct, Enum
    {
        return Enum.IsDefined(value)
            ? value
            : throw LoadResultRefusedException.Sandbox($"project {project} has the undefined {typeof(T).Name} value {Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)}");
    }

    // Roslyn's own checks of an option (an out-of-range value, a bad name)
    // become a refusal naming the project.
    private static T Guarded<T>(string project, Func<T> build)
    {
        try
        {
            return build();
        }
        catch (ArgumentException ex)
        {
            throw LoadResultRefusedException.Sandbox($"Roslyn rejects an option of project {project}: {LoadResultText.Shown(ex.Message, "a message")}");
        }
    }
}
