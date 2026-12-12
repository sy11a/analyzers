using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The content checks of a load-result project (#1369 S2b, plan section 1.3) through <see cref="LoadResultReader"/>: the options
/// (<see cref="LoadResultOptions"/>: defined enum values also when given as a number, a known language version, identifier
/// symbols and aliases, diagnostic ids, a bounded hex key), the generated documents (<see cref="LoadResultGenerated"/>: the
/// "&lt;assembly&gt;|&lt;type&gt;" identity whose halves are names, never a path segment; hints unique per project as Roslyn compares
/// them; the replay hint) and the recorded evaluation (<see cref="LoadResultEvaluationCheck"/>: the fixed name table, honest
/// multi-line values, a failed evaluation that records nothing else).
/// </summary>
public sealed class LoadResultContentTests : IDisposable
{
    private const string Sandbox = LoadOutcome.SandboxRuleId;

    private const string Load = LoadOutcome.LoadRuleId;

    private static readonly string[] _honestAliases = ["global", "Legacy"];

    private readonly LoadResultLab _lab = new();

    public void Dispose() => _lab.Dispose();

    private JsonObject CompileOptions => _lab.App["compile"]!.AsObject();

    private JsonObject Parse => _lab.App["parse"]!.AsObject();

    private JsonObject Evaluation => _lab.App["evaluation"]!.AsObject();

    private void Generated(params (string Generator, string Hint)[] documents)
        => _lab.App["generated"] = new JsonArray([.. documents.Select(d => (JsonNode)new JsonObject { ["generator"] = d.Generator, ["hintName"] = d.Hint, ["text"] = "// " + d.Hint + "\n" })]);

    [Fact]
    public void TheOptions_AreBuiltFromTheResult()
    {
        ValidatedProject app = _lab.Accepted().Projects[0];

        Assert.Equal(LanguageVersion.Latest, app.ParseOptions.SpecifiedLanguageVersion);
        Assert.Equal(["DEBUG", "NET"], app.ParseOptions.PreprocessorSymbolNames, StringComparer.Ordinal);
        Assert.Equal(OutputKind.DynamicallyLinkedLibrary, app.CompilationOptions.OutputKind);
        Assert.Equal(NullableContextOptions.Enable, app.CompilationOptions.NullableContextOptions);
        Assert.Equal(ReportDiagnostic.Suppress, app.CompilationOptions.SpecificDiagnosticOptions["CS1591"]);
    }

    // An enum given as a number the enum does not define (or a flag combination of a plain enum) is refused, wherever it is.
    [Theory]
    [InlineData("compile", "outputKind", 99, "OutputKind")]
    [InlineData("compile", "platform", -1, "Platform")]
    [InlineData("compile", "optimization", 7, "OptimizationLevel")]
    [InlineData("compile", "nullable", 5, "NullableContextOptions")]
    [InlineData("compile", "generalDiagnosticOption", 42, "ReportDiagnostic")]
    [InlineData("parse", "documentationMode", 9, "DocumentationMode")]
    [InlineData("parse", "kind", 3, "SourceCodeKind")]
    public void AnUndefinedIntegerEnumValue_IsRefused(string options, string member, int value, string type)
    {
        _lab.App[options]![member] = value;

        _ = _lab.Refused(Sandbox, string.Create(CultureInfo.InvariantCulture, $"project App has the undefined {type} value {value}"));
    }

    // M1 (#1369 review): a defined source code kind other than Regular - Script (1) or Interactive (2), by number or by name -
    // would turn on `#load` and `#r` in every document of the project, so the rebuild could be made to read a host file the
    // result names. Refused; an undefined value keeps its own refusal above. On the base commit both were accepted.
    [Theory]
    [InlineData(1, "Script")]
    [InlineData(2, "Interactive")]
    public void ASourceCodeKindOtherThanRegular_IsRefused(int value, string name)
    {
        Parse["kind"] = value;

        _ = _lab.Refused(Sandbox, $"project App has the SourceCodeKind value {name}, which is not Regular: the rebuild parses no script");
    }

    [Fact]
    public void AScriptSourceCodeKindByName_IsRefused()
    {
        Parse["kind"] = "Script";

        _ = _lab.Refused(Sandbox, "project App has the SourceCodeKind value Script, which is not Regular: the rebuild parses no script");
    }

    // M1: the options are Regular, and the compilation options carry the gate's resolvers that resolve nothing and Roslyn's
    // in-memory identity comparer, so no name a result holds reaches the host's disk through a resolver.
    [Fact]
    public void TheOptions_AreRegularWithResolversThatResolveNothing()
    {
        ValidatedProject app = _lab.Accepted().Projects[0];
        CSharpCompilationOptions compile = app.CompilationOptions;

        Assert.Equal(SourceCodeKind.Regular, app.ParseOptions.Kind);
        Assert.Same(RebuildResolvers.Source, compile.SourceReferenceResolver);
        Assert.Same(RebuildResolvers.Metadata, compile.MetadataReferenceResolver);
        Assert.Same(RebuildResolvers.Xml, compile.XmlReferenceResolver);
        Assert.Same(AssemblyIdentityComparer.Default, compile.AssemblyIdentityComparer);
    }

    // Each resolver answers nothing: no path is resolved or normalized, no reference is found, and a read is refused.
    [Fact]
    public void TheResolvers_ResolveAndOpenNothing()
    {
        string planted = _lab.WriteFile("planted/Script.csx", "System.Console.WriteLine();\n");

        Assert.Null(RebuildResolvers.Source.ResolveReference(planted, baseFilePath: null));
        Assert.Null(RebuildResolvers.Source.NormalizePath(planted, baseFilePath: null));
        Assert.Null(RebuildResolvers.Xml.ResolveReference(planted, baseFilePath: null));
        Assert.Empty(RebuildResolvers.Metadata.ResolveReference(_lab.Reference, baseFilePath: null, MetadataReferenceProperties.Assembly));
        _ = Assert.Throws<IOException>(() => RebuildResolvers.Source.OpenRead(planted));
        _ = Assert.Throws<IOException>(() => RebuildResolvers.Xml.OpenRead(planted));
    }

    [Fact]
    public void AnUndefinedIntegerSeverity_IsRefused()
    {
        CompileOptions["specificDiagnosticOptions"] = new JsonObject { ["CS0168"] = 77 };

        _ = _lab.Refused(Sandbox, "project App has the undefined ReportDiagnostic value 77");
    }

    // A number that names a defined value is that value: no refusal, and no other meaning than its name's.
    [Fact]
    public void ADefinedIntegerEnumValue_IsThatValue()
    {
        CompileOptions["outputKind"] = (int)OutputKind.ConsoleApplication;

        Assert.Equal(OutputKind.ConsoleApplication, _lab.Accepted().Projects[0].CompilationOptions.OutputKind);
    }

    [Fact]
    public void AnUnknownEnumName_IsRefused()
    {
        CompileOptions["outputKind"] = "Kernel";

        _ = _lab.Refused(Sandbox, "the result file is not a schema v1 load result: ");
    }

    [Theory]
    [InlineData("99.9")]
    [InlineData("csharp")]
    public void AnUnknownLanguageVersion_IsRefused(string version)
    {
        Parse["langVersion"] = version;

        _ = _lab.Refused(Sandbox, $"project App names the unknown language version {version}");
    }

    [Theory]
    [InlineData("1BAD")]
    [InlineData("A-B")]
    [InlineData("A B")]
    public void APreprocessorSymbolThatIsNoIdentifier_IsRefused(string symbol)
    {
        Parse["preprocessorSymbols"] = new JsonArray(symbol);

        _ = _lab.Refused(Sandbox, $"project App names the preprocessor symbol {symbol}, which is not an identifier");
    }

    [Theory]
    [InlineData("CS 0168")]
    [InlineData("../x")]
    [InlineData("1CS")]
    [InlineData("")]
    public void ADiagnosticIdThatIsNoId_IsRefused(string id)
    {
        CompileOptions["specificDiagnosticOptions"] = new JsonObject { [id] = "Warn" };

        _ = _lab.Refused(Sandbox, "which is not an id");
    }

    [Fact]
    public void ADiagnosticIdOfSixtyFourChars_IsAccepted()
    {
        string id = "A" + new string('9', 63);
        CompileOptions["specificDiagnosticOptions"] = new JsonObject { [id] = "Error" };

        Assert.Equal(ReportDiagnostic.Error, _lab.Accepted().Projects[0].CompilationOptions.SpecificDiagnosticOptions[id]);
    }

    [Fact]
    public void ADiagnosticIdOfSixtyFiveChars_IsRefused()
    {
        CompileOptions["specificDiagnosticOptions"] = new JsonObject { ["A" + new string('9', 64)] = "Error" };

        _ = _lab.Refused(Sandbox, "which is not an id");
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("zz")]
    [InlineData("0x00")]
    public void APublicKeyThatIsNotHex_IsRefused(string key)
    {
        CompileOptions["cryptoPublicKey"] = key;

        _ = _lab.Refused(Sandbox, "project App has a public key that is not bounded hex");
    }

    [Fact]
    public void APublicKey_PublicSigns()
    {
        CompileOptions["cryptoPublicKey"] = "0024000004800000";

        CSharpCompilationOptions compile = _lab.Accepted().Projects[0].CompilationOptions;

        Assert.True(compile.PublicSign);
        Assert.Equal(new byte[] { 0x00, 0x24, 0x00, 0x00, 0x04, 0x80, 0x00, 0x00 }, compile.CryptoPublicKey);
    }

    [Theory]
    [InlineData("not-an-identifier")]
    [InlineData("1x")]
    public void AnAliasThatIsNoIdentifier_IsRefused(string alias)
    {
        _lab.App["metadataReferences"]![0]!["aliases"] = new JsonArray(alias);

        _ = _lab.Refused(Sandbox, $"a metadata reference of App has the alias {alias}, which is not an identifier");
    }

    [Fact]
    public void AProjectReferenceAliasThatIsNoIdentifier_IsRefused()
    {
        _lab.App["projectReferences"]![0]!["aliases"] = new JsonArray("a.b");

        _ = _lab.Refused(Sandbox, "a project reference of App has the alias a.b, which is not an identifier");
    }

    [Fact]
    public void AnAliasThatIsAnIdentifier_IsKept()
    {
        _lab.App["metadataReferences"]![0]!["aliases"] = new JsonArray([.. _honestAliases.Select(alias => (JsonNode)alias)]);

        Assert.Equal(_honestAliases, _lab.Accepted().Projects[0].MetadataReferences[0].Aliases, StringComparer.Ordinal);
    }

    [Fact]
    public void AParseFeatureWithABidiOverride_IsSyLoad()
    {
        Parse["features"] = new JsonObject { ["InterceptorsNamespaces"] = "App\u202eGen" };

        _ = _lab.Refused(Load, "the parse feature InterceptorsNamespaces of App holds a control, format or separator character: ");
    }

    // The replay hint: the original identity in front of the hint, so two generators with one hint name stay apart.
    [Fact]
    public void AGeneratedDocument_IsReplayedUnderItsIdentity()
    {
        Generated(("Gen.Assembly|Gen.Assembly.Generator", "sub/First.g.cs"), ("Other|Other.Generator", "sub/First.g.cs"));

        IReadOnlyList<ReplayedSource> replayed = _lab.Accepted().Projects[0].Generated;

        Assert.Equal(["Gen.Assembly/Gen.Assembly.Generator/sub/First.g.cs", "Other/Other.Generator/sub/First.g.cs"], replayed.Select(s => s.HintName), StringComparer.Ordinal);
        Assert.Equal("// sub/First.g.cs\n", replayed[0].Text);
    }

    // A nested and a generic generator type keep the spelling Roslyn gives them, and an assembly name may hold a space inside it
    // (#1369 review minor 6: "My Generators" is an honest assembly name; the base commit refused it).
    [Theory]
    [InlineData("Gen|Ns.Outer+Inner")]
    [InlineData("Gen|Ns.Generator`1")]
    [InlineData("My.Gen-1|Ns.Outer+Inner`2")]
    [InlineData("Gen_\u00e9|Ns.\u4e2d")]
    [InlineData("My Generators|Ns.G")]
    [InlineData("My Gen.Two-3|Ns.Outer+Inner`1")]
    [InlineData("A B C|Ns.G")]
    public void AnHonestGeneratorIdentity_IsAccepted(string generator)
    {
        Generated((generator, "h.cs"));

        Assert.Equal(generator.Replace('|', '/') + "/h.cs", Assert.Single(_lab.Accepted().Projects[0].Generated).HintName);
    }

    // A half that is a '.' or '..' segment, made of dots alone, empty, a separator, or more or fewer than two halves; an
    // assembly half with a leading or trailing space or made of dots and spaces alone, and a space in the type half.
    [Theory]
    [InlineData(".|Ns.G")]
    [InlineData("Gen|.")]
    [InlineData("..|Ns.G")]
    [InlineData("Gen|..")]
    [InlineData("...|Ns.G")]
    [InlineData("Gen|")]
    [InlineData("|Ns.G")]
    [InlineData("|")]
    [InlineData("Gen")]
    [InlineData("Gen|Ns.G|More")]
    [InlineData("Gen/X|Ns.G")]
    [InlineData("Gen|Ns/G")]
    [InlineData("Gen\\X|Ns.G")]
    [InlineData("Gen|Ns\\G")]
    [InlineData("/|Ns.G")]
    [InlineData("Gen|Ns G")]
    [InlineData("Gen:|Ns.G")]
    [InlineData(" Gen|Ns.G")]
    [InlineData("Gen |Ns.G")]
    [InlineData(" |Ns.G")]
    [InlineData("   |Ns.G")]
    [InlineData(". .|Ns.G")]
    [InlineData(".. ..|Ns.G")]
    [InlineData("My Gen/X|Ns.G")]
    [InlineData("My Gen\\X|Ns.G")]
    [InlineData("My Gen|Ns G")]
    [InlineData("My Gen| Ns.G")]
    public void AGeneratorIdentityThatIsNoName_IsRefused(string generator)
    {
        Generated((generator, "h.cs"));

        _ = _lab.Refused(Sandbox, "which is not \"<assembly>|<type>\"");
    }

    [Fact]
    public void AnEmptyGenerator_IsRefused()
    {
        Generated((string.Empty, "h.cs"));

        _ = _lab.Refused(Sandbox, "a generator of App is empty");
    }

    // A control or bidi character is refused by the name check first: SY-LOAD, quoted neutralised.
    [Theory]
    [InlineData("Gen\u0001|Ns.G")]
    [InlineData("Gen|Ns.\u202eG")]
    [InlineData("Gen|Ns.G\u2028")]
    public void AGeneratorIdentityWithAControlOrBidiCharacter_IsSyLoad(string generator)
    {
        Generated((generator, "h.cs"));

        _ = _lab.Refused(Load, "a generator of App holds a control, format or separator character: ");
    }

    [Theory]
    [InlineData("/rooted.cs")]
    [InlineData("a\\b.cs")]
    [InlineData("a/../b.cs")]
    [InlineData("./a.cs")]
    [InlineData("..")]
    [InlineData("a//b.cs")]
    [InlineData("a/")]
    public void AHintThatIsRootedOrHoldsADotSegment_IsRefused(string hint)
    {
        Generated(("Gen|Ns.G", hint));

        _ = _lab.Refused(Sandbox, "which is rooted or holds an empty, '.' or '..' segment");
    }

    [Fact]
    public void AHintWithABidiOverride_IsSyLoad()
    {
        Generated(("Gen|Ns.G", "h\u202e.cs"));

        _ = _lab.Refused(Load, "a generated hint name of App holds a control, format or separator character: ");
    }

    [Fact]
    public void AnEmptyHint_IsRefused()
    {
        Generated(("Gen|Ns.G", string.Empty));

        _ = _lab.Refused(Sandbox, "a generated hint name of App is empty");
    }

    // The same pair twice, and pairs Roslyn would collide (ignoring case, with ".cs" appended): refused, never one text dropped.
    [Theory]
    [InlineData("Gen|Ns.G", "h.cs", "Gen|Ns.G", "h.cs")]
    [InlineData("Gen|Ns.G", "A.cs", "Gen|Ns.G", "a.cs")]
    [InlineData("Gen|Ns.G", "h.cs", "Gen|Ns.G", "H.CS")]
    [InlineData("Gen|Ns.G", "h", "Gen|Ns.G", "h.cs")]
    [InlineData("Gen|Ns.G", "h", "Gen|Ns.G", "h.CS")]
    [InlineData("Gen|Ns.G", "h.cs", "gen|ns.g", "h.cs")]
    public void HintsThatCollide_AreRefused(string firstGenerator, string firstHint, string secondGenerator, string secondHint)
    {
        Generated((firstGenerator, firstHint), (secondGenerator, secondHint));

        _ = _lab.Refused(Sandbox, "has the generated document ");
    }

    // One hint in two projects is no collision: the bound is per project.
    [Fact]
    public void OneHintInTwoProjects_IsAccepted()
    {
        Generated(("Gen|Ns.G", "h.cs"));
        _lab.Core["generated"] = _lab.App["generated"]!.DeepClone();

        Assert.All(_lab.Accepted().Projects, project => Assert.Single(project.Generated));
    }

    [Fact]
    public void AnUnknownProperty_IsRefused()
    {
        Evaluation["properties"] = new JsonObject { ["TargetFramework"] = "net10.0" };

        _ = _lab.Refused(Sandbox, "the evaluation of App records the property TargetFramework, which is not in the recorded name table");
    }

    [Fact]
    public void AnUnknownItem_IsRefused()
    {
        Evaluation["items"] = new JsonObject { ["Compile"] = new JsonArray(1) };

        _ = _lab.Refused(Sandbox, "the evaluation of App records the item Compile, which is not in the recorded name table");
    }

    // A property written over several lines of XML is honest: TAB, CR and LF are kept as they are.
    [Fact]
    public void APropertyValueWithNewlines_IsAccepted()
    {
        const string patterns = "../../a/*;\r\n\t../../b/*\n";
        Evaluation["properties"] = new JsonObject { [RecordedEvaluation.RepositoryReadPatternsProperty] = patterns };

        Assert.Equal(patterns, _lab.Accepted().Evaluation.GetProperty(_lab.AppProject, RecordedEvaluation.RepositoryReadPatternsProperty));
    }

    [Theory]
    [InlineData("1.2.3\u0001")]
    [InlineData("1.2.3\u202e")]
    [InlineData("1.2.3\u2028")]
    [InlineData("1.2.3\u001b")]
    public void APropertyValueWithAnotherControlOrBidiCharacter_IsSyLoad(string value)
    {
        Evaluation["properties"] = new JsonObject { [RecordedEvaluation.AnalyzersVersionProperty] = value };

        _ = _lab.Refused(Load, "the property Sy11aAnalyzersVersion of App holds a control, format or separator character: ");
    }

    [Fact]
    public void AFailedEvaluationThatStillRecords_IsRefused()
    {
        Evaluation["error"] = "MSB4025";
        Evaluation["properties"] = new JsonObject { [RecordedEvaluation.AnalyzersVersionProperty] = "1.2.3" };

        _ = _lab.Refused(Sandbox, "the failed evaluation of App still records references, properties or items");
    }

    // A failed evaluation alone is accepted; every question about the project then raises it, neutralised.
    [Fact]
    public void AFailedEvaluation_IsRaisedWhenACheckAsks()
    {
        Evaluation["error"] = "MSB4025: the project file \u001b[2Jcould not be loaded";
        RecordedProjectEvaluation evaluation = _lab.Accepted().Evaluation;

        ProjectEvaluationException failure = Assert.Throws<ProjectEvaluationException>(() => evaluation.Read(_lab.AppProject));

        Assert.Contains("MSB4025: the project file ", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', failure.Message);
    }

    // The item paths are checked for their spelling only (SYA1004 compares them as text): one outside the roots is kept.
    [Fact]
    public void AnItemPath_IsCheckedForItsSpellingOnly()
    {
        string outside = _lab.Combine("outside", "read.txt");
        Evaluation["items"] = new JsonObject { [RecordedEvaluation.RepositoryReadsItem] = new JsonArray(_lab.AddPath(outside), 1) };

        Assert.Equal([outside, _lab.AppSource], _lab.Accepted().Evaluation.ReadItems(_lab.AppProject, RecordedEvaluation.RepositoryReadsItem), StringComparer.Ordinal);
    }

    [Fact]
    public void AnItemPathNotNormalized_IsSyLoad()
    {
        Evaluation["items"] = new JsonObject { [RecordedEvaluation.RepositoryReadsItem] = new JsonArray(_lab.AddPath(_lab.Repository + "/App/../App/Thing.cs")) };

        _ = _lab.Refused(Load, "is not an absolute, normalized path");
    }
}
