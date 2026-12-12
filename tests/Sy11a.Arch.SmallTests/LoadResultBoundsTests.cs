using System.Globalization;
using System.Text.Json.Nodes;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The bounds of a load result (#1369 S2b, plan section 1.3, <see cref="LoadResultBounds"/>): one entry or char past each bound
/// is a refusal (SY-SANDBOX) naming the bound, never a truncation. The lists are filled with copies of a valid entry, so the
/// bound is the first check that fails. The file bound is in <see cref="LoadResultReaderFileTests"/>; the all-generated-text
/// bound (64 Mi chars, above a 16 Mi single-text bound) needs more than 64 MiB of JSON and is not a small row.
/// </summary>
public sealed class LoadResultBoundsTests : IDisposable
{
    private const string Sandbox = LoadOutcome.SandboxRuleId;

    private readonly LoadResultLab _lab = new();

    public void Dispose() => _lab.Dispose();

    private static string Past(int bound) => "more than the bound of " + bound.ToString(CultureInfo.InvariantCulture);

    private static JsonArray Copies(JsonNode node, int count)
    {
        JsonArray copies = [];
        for (int i = 0; i < count; i++)
        {
            copies.Add(node.DeepClone());
        }

        return copies;
    }

    private static JsonObject Keys(int count, Func<int, string> key, JsonNode value)
    {
        JsonObject map = [];
        for (int i = 0; i < count; i++)
        {
            map[key(i)] = value.DeepClone();
        }

        return map;
    }

    private static string Id(int i) => "ID" + i.ToString(CultureInfo.InvariantCulture);

    [Fact]
    public void ThePathTable_IsBounded()
    {
        _lab.Json["paths"] = Copies(JsonValue.Create("x"), LoadResultBounds.MaxPaths + 1);

        _ = _lab.Refused(Sandbox, "the path table has 1048577 entries, " + Past(LoadResultBounds.MaxPaths));
    }

    [Fact]
    public void TheProjects_AreBounded()
    {
        _lab.Json["projects"] = Copies(_lab.Core, LoadResultBounds.MaxProjects + 1);

        _ = _lab.Refused(Sandbox, "the project list has 4097 entries, " + Past(LoadResultBounds.MaxProjects));
    }

    [Theory]
    [InlineData("documents", "a document of App list")]
    [InlineData("additionalDocuments", "an additional document of App list")]
    [InlineData("analyzerConfigDocuments", "an analyzer config document of App list")]
    public void TheDocumentsOfAProject_AreBounded(string member, string what)
    {
        _lab.App[member] = Copies(_lab.App["documents"]![0]!, LoadResultBounds.MaxDocumentsPerProject + 1);

        _ = _lab.Refused(Sandbox, what + " has 100001 entries, " + Past(LoadResultBounds.MaxDocumentsPerProject));
    }

    [Fact]
    public void TheMetadataReferencesOfAProject_AreBounded()
    {
        _lab.App["metadataReferences"] = Copies(_lab.App["metadataReferences"]![0]!, LoadResultBounds.MaxMetadataReferencesPerProject + 1);

        _ = _lab.Refused(Sandbox, "the metadata references of App has 4097 entries, " + Past(LoadResultBounds.MaxMetadataReferencesPerProject));
    }

    [Fact]
    public void TheProjectReferencesOfAProject_AreBounded()
    {
        _lab.App["projectReferences"] = Copies(_lab.App["projectReferences"]![0]!, LoadResultBounds.MaxProjectReferencesPerProject + 1);

        _ = _lab.Refused(Sandbox, "the project references of App has 4097 entries, " + Past(LoadResultBounds.MaxProjectReferencesPerProject));
    }

    [Fact]
    public void TheGeneratedDocumentsOfAProject_AreBounded()
    {
        JsonObject generated = new() { ["generator"] = "Gen|Gen.G", ["hintName"] = "h.cs", ["text"] = string.Empty };
        _lab.App["generated"] = Copies(generated, LoadResultBounds.MaxGeneratedPerProject + 1);

        _ = _lab.Refused(Sandbox, "the generated documents of App has 10001 entries, " + Past(LoadResultBounds.MaxGeneratedPerProject));
    }

    [Fact]
    public void OneGeneratedText_IsBounded()
    {
        _lab.App["generated"] = new JsonArray(new JsonObject { ["generator"] = "Gen|Gen.G", ["hintName"] = "h.cs", ["text"] = new string('a', LoadResultBounds.MaxGeneratedTextChars + 1) });

        _ = _lab.Refused(Sandbox, "a generated document of App is past the bound of 16777216 chars");
    }

    [Fact]
    public void ThePathBytes_AreBounded()
    {
        // A path of 4097 UTF-8 bytes: two-byte characters, so the bound is in bytes, not chars.
        string path = _lab.Repository + "/" + new string('\u00e9', ((LoadResultBounds.MaxPathBytes - _lab.Repository.Length) / 2) + 1);
        _lab.Paths[1] = path;

        _ = _lab.Refused(Sandbox, "a document of App is longer than 4096 bytes");
    }

    [Fact]
    public void AName_IsBounded()
    {
        _lab.App["name"] = new string('n', LoadResultBounds.MaxNameLength + 1);

        _ = _lab.Refused(Sandbox, "a project name has 513 chars, " + Past(LoadResultBounds.MaxNameLength));
    }

    [Fact]
    public void APropertyValue_IsBounded()
    {
        _lab.App["evaluation"]!["properties"] = new JsonObject { [RecordedEvaluation.AnalyzersVersionProperty] = new string('v', LoadResultBounds.MaxPropertyValueLength + 1) };

        _ = _lab.Refused(Sandbox, "the property Sy11aAnalyzersVersion of App has 65537 chars, " + Past(LoadResultBounds.MaxPropertyValueLength));
    }

    [Fact]
    public void ADiagnosticMessage_IsBounded()
    {
        _lab.Json["diagnostics"] = new JsonArray(new JsonObject { ["kind"] = "Warning", ["message"] = new string('m', LoadResultBounds.MaxMessageLength + 1), ["project"] = null });

        _ = _lab.Refused(Sandbox, "a load diagnostic message has 8193 chars, " + Past(LoadResultBounds.MaxMessageLength));
    }

    [Fact]
    public void TheDiagnostics_AreBounded()
    {
        _lab.Json["diagnostics"] = Copies(new JsonObject { ["kind"] = "Warning", ["message"] = "m", ["project"] = null }, LoadResultBounds.MaxDiagnostics + 1);

        _ = _lab.Refused(Sandbox, "the load diagnostics has 10001 entries, " + Past(LoadResultBounds.MaxDiagnostics));
    }

    [Fact]
    public void TheEvaluationsOutsideTheLoad_AreBounded()
    {
        JsonObject outside = new() { ["projectFile"] = 0, ["evaluation"] = _lab.App["evaluation"]!.DeepClone() };
        _lab.Json["evaluatedOutsideLoad"] = Copies(outside, LoadResultBounds.MaxEvaluationEntries + 1);

        _ = _lab.Refused(Sandbox, "the evaluations outside the load has 10001 entries, " + Past(LoadResultBounds.MaxEvaluationEntries));
    }

    [Fact]
    public void TheEvaluatedReferences_AreBounded()
    {
        JsonObject reference = new() { ["target"] = 2, ["sourceFile"] = 0, ["line"] = 1, ["column"] = 1 };
        _lab.App["evaluation"]!["references"] = Copies(reference, LoadResultBounds.MaxProjectReferencesPerProject + 1);

        _ = _lab.Refused(Sandbox, "the evaluated references of App has 4097 entries, " + Past(LoadResultBounds.MaxProjectReferencesPerProject));
    }

    [Fact]
    public void TheItemsOfOneName_AreBounded()
    {
        _lab.App["evaluation"]!["items"] = new JsonObject { [RecordedEvaluation.RepositoryReadsItem] = Copies(JsonValue.Create(1)!, LoadResultBounds.MaxItemsPerName + 1) };

        _ = _lab.Refused(Sandbox, "the Sy11aTestRepositoryReads items of App has 100001 entries, " + Past(LoadResultBounds.MaxItemsPerName));
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(1, -1)]
    [InlineData(LoadResultBounds.MaxLineOrColumn + 1, 1)]
    [InlineData(1, LoadResultBounds.MaxLineOrColumn + 1)]
    public void ALineOrColumn_IsBounded(int line, int column)
    {
        _lab.App["evaluation"]!["references"] = new JsonArray(new JsonObject { ["target"] = 2, ["sourceFile"] = 0, ["line"] = line, ["column"] = column });

        _ = _lab.Refused(Sandbox, "an evaluated reference of App is missing or has a line or column outside 0 to 10000000");
    }

    [Fact]
    public void TheEdgesOfLineAndColumn_AreAccepted()
    {
        _lab.App["evaluation"]!["references"] = new JsonArray(
            new JsonObject { ["target"] = 2, ["sourceFile"] = 0, ["line"] = 0, ["column"] = LoadResultBounds.MaxLineOrColumn });

        EvaluatedProjectReference reference = Assert.Single(_lab.Accepted().Evaluation.Read(_lab.AppProject));

        Assert.Equal((_lab.CoreProject, _lab.AppProject, 0, LoadResultBounds.MaxLineOrColumn), (reference.TargetPath, reference.SourceFile, reference.Line, reference.Column));
    }

    [Fact]
    public void TheFoldersOfADocument_AreBounded()
    {
        _lab.App["documents"]![0]!["folders"] = Copies(JsonValue.Create("f")!, LoadResultBounds.MaxFolders + 1);

        _ = _lab.Refused(Sandbox, "the folders of a document of App has 65 entries, " + Past(LoadResultBounds.MaxFolders));
    }

    [Fact]
    public void TheAliasesOfAReference_AreBounded()
    {
        _lab.App["metadataReferences"]![0]!["aliases"] = Copies(JsonValue.Create("alias")!, LoadResultBounds.MaxAliases + 1);

        _ = _lab.Refused(Sandbox, "the aliases of a metadata reference of App has 65 entries, " + Past(LoadResultBounds.MaxAliases));
    }

    [Fact]
    public void ThePreprocessorSymbols_AreBounded()
    {
        _lab.App["parse"]!["preprocessorSymbols"] = Copies(JsonValue.Create("S")!, LoadResultBounds.MaxPreprocessorSymbols + 1);

        _ = _lab.Refused(Sandbox, "the preprocessor symbols of App has 4097 entries, " + Past(LoadResultBounds.MaxPreprocessorSymbols));
    }

    [Fact]
    public void TheParseFeatures_AreBounded()
    {
        _lab.App["parse"]!["features"] = Keys(LoadResultBounds.MaxFeatures + 1, i => Id(i), JsonValue.Create("v")!);

        _ = _lab.Refused(Sandbox, "the parse features of App has 257 entries, " + Past(LoadResultBounds.MaxFeatures));
    }

    [Fact]
    public void TheSpecificDiagnosticOptions_AreBounded()
    {
        _lab.App["compile"]!["specificDiagnosticOptions"] = Keys(LoadResultBounds.MaxSpecificDiagnosticOptions + 1, i => Id(i), JsonValue.Create("Warn")!);

        _ = _lab.Refused(Sandbox, "the specific diagnostic options of App has 65537 entries, " + Past(LoadResultBounds.MaxSpecificDiagnosticOptions));
    }

    [Fact]
    public void ThePublicKey_IsBounded()
    {
        _lab.App["compile"]!["cryptoPublicKey"] = new string('a', LoadResultBounds.MaxPublicKeyHexChars + 2);

        _ = _lab.Refused(Sandbox, "project App has a public key that is not bounded hex");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(LoadResultBounds.MaxWarningLevel + 1)]
    public void TheWarningLevel_IsBounded(int level)
    {
        _lab.App["compile"]!["warningLevel"] = level;

        _ = _lab.Refused(Sandbox, string.Create(CultureInfo.InvariantCulture, $"project App has the warning level {level}, outside 0 to 9999"));
    }
}
