using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using static Sy11a.Lint.Tests.EvidenceBuilder;

namespace Sy11a.Gate.Tests;

/// <summary>
/// A record the lint cannot trust is a SY-BUILDLOG tool problem and no evidence at all, never a partial read.
/// </summary>
public sealed class BuildEvidenceReaderTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("sy11a-record-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string Write(string content)
    {
        string path = Path.Combine(_directory, "build-evidence.json");
        File.WriteAllText(path, content);
        return path;
    }

    private static string Serialize(BuildEvidence evidence) => JsonSerializer.Serialize(evidence, BuildEvidence.SerializerOptions);

    private static ToolProblem OneProblem(string path, out BuildEvidence? evidence)
    {
        List<ToolProblem> problems = [];
        evidence = BuildEvidenceReader.Read(path, problems);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SY-BUILDLOG", problem.Id);
        return problem;
    }

    [Fact]
    public void ARecordTheLoggerWrote_IsReadBackWithoutProblems()
    {
        BuildEvidence written = Record(
            [Project("/work/App/App.csproj", "net10.0", [Csc("/sdk/t.dll", "/sdk/csc /noconfig", Parameter("ErrorLog", "/run/a.sarif,version=2.1"))])],
            [Diagnostic("error", "CS0103", "/work/App/A.cs", 3, 5, "/work/App/App.csproj", "net10.0")],
            succeeded: false);
        string path = Write(Serialize(written));
        List<ToolProblem> problems = [];

        BuildEvidence? read = BuildEvidenceReader.Read(path, problems);

        Assert.Empty(problems);
        Assert.NotNull(read);
        Assert.False(read.Succeeded);
        Assert.Equal("/work/App/App.csproj", Assert.Single(read.Projects).ProjectPath);
        Assert.Equal("CS0103", Assert.Single(read.Diagnostics).Code);
        Assert.Equal("Csc", Assert.Single(read.Diagnostics).TaskName);
    }

    [Fact]
    public void RecordWithLoggerErrors_IsABuildLogProblemNamingTheErrorAndNoEvidence()
    {
        string path = Write(Serialize(Record([], loggerErrors: ["handler failed: boom"])));

        ToolProblem problem = OneProblem(path, out BuildEvidence? evidence);

        Assert.Null(evidence);
        Assert.Contains("logger error", problem.Message, StringComparison.Ordinal);
        Assert.Contains("handler failed: boom", problem.Message, StringComparison.Ordinal);
    }

    // #1282: a logger error can quote consumer text (a project path, a task name); its control, line and format
    // characters and its backticks are escaped, and its backslashes doubled, so it cannot forge a line of the report.
    [Theory]
    [InlineData("project '/w/A\nSY-FAKE: forged'", "project '/w/A\\u000ASY-FAKE: forged'")]
    [InlineData("a\r\nb", "a\\u000D\\u000Ab")]
    [InlineData("tab\there", "tab\\u0009here")]
    [InlineData("nul\0end", "nul\\u0000end")]
    [InlineData("code `span` close", "code \\u0060span\\u0060 close")]
    [InlineData("bidi \u202E reversed", "bidi \\u202E reversed")]
    [InlineData("line\u2028sep", "line\\u2028sep")]
    [InlineData("C:\\path\\u000A", "C:\\\\path\\\\u000A")]
    public void ALoggerError_IsShownNeutralised(string error, string shown)
    {
        string path = Write(Serialize(Record([], loggerErrors: [error])));

        ToolProblem problem = OneProblem(path, out BuildEvidence? evidence);

        Assert.Null(evidence);
        Assert.Equal("build-evidence.json: logger error: " + shown, problem.Message);
    }

    // Opus batch 92985711 minor 3: an overlong logger error is cut to its first 400 characters at the sink, marked as
    // cut, then neutralised once - every newline of the kept part escaped, no raw one left.
    [Fact]
    public void AnOverlongLoggerError_IsCutTo400Characters_MarkedThenNeutralised()
    {
        string error = string.Concat(Enumerable.Repeat("x\n", 5_000));

        ToolProblem problem = OneProblem(Write(Serialize(Record([], loggerErrors: [error]))), out _);

        Assert.DoesNotContain('\n', problem.Message);
        Assert.Equal("build-evidence.json: logger error: " + string.Concat(Enumerable.Repeat("x\\u000A", 200)) + " [cut]", problem.Message);
    }

    // Opus batch 92985711 minor 3: the cap is 400 characters - an error of exactly 400 is shown whole and unmarked,
    // one of 401 is cut and marked.
    [Fact]
    public void ALoggerErrorOf400Characters_IsShownWhole_AndOneOf401_IsCut()
    {
        string whole = new('w', 400);
        string longer = new('l', 401);

        List<ToolProblem> problems = [];
        Assert.Null(BuildEvidenceReader.Read(Write(Serialize(Record([], loggerErrors: [whole, longer]))), problems));

        Assert.Equal(
            ["build-evidence.json: logger error: " + whole, "build-evidence.json: logger error: " + new string('l', 400) + " [cut]"],
            [.. problems.Select(static p => p.Message)]);
    }

    // Opus batch 92985711 minor 3: the cut never splits a surrogate pair - a pair that straddles the 400th character is
    // dropped whole, a pair that ends on it is kept whole.
    [Theory]
    [InlineData(399, "")]
    [InlineData(398, "\U0001F600")]
    public void TheCutOfALoggerError_NeverSplitsASurrogatePair(int before, string keptPair)
    {
        string error = new string('a', before) + "\U0001F600tail";

        ToolProblem problem = OneProblem(Write(Serialize(Record([], loggerErrors: [error]))), out _);

        Assert.Equal("build-evidence.json: logger error: " + new string('a', before) + keptPair + " [cut]", problem.Message);
    }

    // Opus fix f1f2 minor 5: a consumer text that spells the cut marker itself is shown with its bracket escaped, so only
    // a real cut ends in " [cut]" - whether the spelled marker is the whole tail of a short error or sits inside the part
    // a real cut keeps.
    [Theory]
    [InlineData("boom [cut]", "boom \\u005Bcut]")]
    [InlineData("a [cut] b [cut]", "a \\u005Bcut] b \\u005Bcut]")]
    public void ACutMarkerSpelledByTheConsumer_IsShownEscaped_NotAsACut(string error, string shown)
    {
        ToolProblem problem = OneProblem(Write(Serialize(Record([], loggerErrors: [error]))), out _);

        Assert.Equal("build-evidence.json: logger error: " + shown, problem.Message);
    }

    [Fact]
    public void ARealCutAfterASpelledMarker_StillEndsInTheMarker()
    {
        string error = new string('a', 390) + " [cut]" + new string('b', 20);

        ToolProblem problem = OneProblem(Write(Serialize(Record([], loggerErrors: [error]))), out _);

        Assert.Equal("build-evidence.json: logger error: " + new string('a', 390) + " \\u005Bcut]bbbb [cut]", problem.Message);
    }

    [Fact]
    public void EachLoggerError_IsItsOwnProblem()
    {
        string path = Write(Serialize(Record([], loggerErrors: ["one", "two"])));
        List<ToolProblem> problems = [];

        BuildEvidence? evidence = BuildEvidenceReader.Read(path, problems);

        Assert.Null(evidence);
        Assert.Equal(2, problems.Count);
        Assert.All(problems, p => Assert.Equal("SY-BUILDLOG", p.Id));
    }

    [Fact]
    public void MissingRecord_IsABuildLogProblemNamingThePath()
    {
        string path = Path.Combine(_directory, "missing.json");

        ToolProblem problem = OneProblem(path, out BuildEvidence? evidence);

        Assert.Null(evidence);
        Assert.Contains(path, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void UnreadableRecord_IsABuildLogProblem()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "File permissions do not stop this user from reading.");
        string path = Write(Serialize(Record([])));
        File.SetUnixFileMode(path, UnixFileMode.None);

        ToolProblem problem = OneProblem(path, out BuildEvidence? evidence);

        Assert.Null(evidence);
        Assert.Contains("cannot read", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json {")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void RecordThatIsNotValidJsonOfTheRightShape_IsABuildLogProblem(string content)
    {
        ToolProblem problem = OneProblem(Write(content), out BuildEvidence? evidence);

        Assert.Null(evidence);
        Assert.Contains("build-evidence.json", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NullRecord_IsABuildLogProblem()
    {
        ToolProblem problem = OneProblem(Write("null"), out BuildEvidence? evidence);

        Assert.Null(evidence);
        Assert.Contains("empty", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownSchemaVersion_IsABuildLogProblem()
    {
        string current = BuildEvidence.CurrentSchemaVersion.ToString(CultureInfo.InvariantCulture);
        string unknown = (BuildEvidence.CurrentSchemaVersion + 1).ToString(CultureInfo.InvariantCulture);
        string json = Serialize(Record([])).Replace(
            "\"schemaVersion\": " + current, "\"schemaVersion\": " + unknown, StringComparison.Ordinal);

        ToolProblem problem = OneProblem(Write(json), out BuildEvidence? evidence);

        Assert.Null(evidence);
        Assert.Contains("schema version " + unknown, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACurrentRecord_WithSkippedImports_RoundTripsThroughTheReader()
    {
        BuildEvidenceSkippedImport skipped = new("FalseCondition", "/work/App/App.csproj", 4, 3, "/tmp/shared/policy.props");
        BuildEvidence written = Record([]) with { SkippedImports = [skipped] };
        List<ToolProblem> problems = [];

        BuildEvidence? read = BuildEvidenceReader.Read(Write(Serialize(written)), problems);

        Assert.Empty(problems);
        Assert.NotNull(read);
        Assert.Equal(6, read.SchemaVersion);
        Assert.Equal(skipped, Assert.Single(read.SkippedImports));
    }

    [Fact]
    public void ACurrentRecord_WithoutTheSkippedImportsKey_IsABuildLogProblem()
    {
        string json = Serialize(Record([]));
        Assert.Contains("\"skippedImports\": []", json, StringComparison.Ordinal);
        string without = json.Replace("\"skippedImports\": []", "\"unrelated\": []", StringComparison.Ordinal);

        _ = OneProblem(Write(without), out BuildEvidence? evidence);

        Assert.Null(evidence);
    }

    // #923: a v3 record was written without the build-time trust-path answers; trusting it would force the gate back to
    // probing the disk at lint time, so the reader refuses it, like any other version that is not the current one.
    // #1246 ruling 1 (R1): a v4 record names no imports, so it is refused too rather than read as "imports nothing".
    [Theory]
    [InlineData(5)]
    [InlineData(4)]
    [InlineData(3)]
    [InlineData(2)]
    public void AnOlderSchemaVersionRecord_IsABuildLogProblemAndNoEvidence(int version)
    {
        Assert.Equal(6, BuildEvidence.CurrentSchemaVersion);
        string stamp = "\"schemaVersion\": " + version.ToString(CultureInfo.InvariantCulture);
        string json = Serialize(Record([])).Replace("\"schemaVersion\": 6", stamp, StringComparison.Ordinal);
        Assert.Contains(stamp, json, StringComparison.Ordinal);

        ToolProblem problem = OneProblem(Write(json), out BuildEvidence? evidence);

        Assert.Null(evidence);
        Assert.Contains("schema version " + version.ToString(CultureInfo.InvariantCulture), problem.Message, StringComparison.Ordinal);
    }

    // #1246 ruling 1 (R2): Imports is a required parameter of a v5 project entry, so an entry written without the
    // key is refused, never read as a project that imported nothing. The row passes because the required key is missing,
    // not because the unknown `unrelated` key is rejected: the reader's options allow unknown members, which is wanted.
    // Do not "fix" it with UnmappedMemberHandling; that would hide why it fails.
    [Fact]
    public void ACurrentRecord_WhoseProjectLacksTheImportsKey_IsABuildLogProblemAndNoEvidence()
    {
        string json = Serialize(Record([Project("/work/App/App.csproj", "net10.0", [Csc("/sdk/t.dll", "/sdk/csc")], imports: ["/sdk/a.targets"])]));
        Assert.Contains("\"imports\": [", json, StringComparison.Ordinal);
        string without = json.Replace("\"imports\": [", "\"unrelated\": [", StringComparison.Ordinal);

        ToolProblem problem = OneProblem(Write(without), out BuildEvidence? evidence);

        Assert.Null(evidence);
        Assert.Contains("build-evidence.json", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AProjectsImports_RoundTripThroughTheRecordInOrder()
    {
        string[] imports = ["/work/Directory.Build.props", "/work/eng/tier.props", "/sdk/Microsoft.CSharp.targets"];
        string json = Serialize(Record([Project("/work/App/App.csproj", "net10.0", [], imports: imports)]));
        List<ToolProblem> problems = [];

        BuildEvidence? read = BuildEvidenceReader.Read(Write(json), problems);

        Assert.Empty(problems);
        Assert.NotNull(read);
        Assert.Equal(imports, ImportPaths(Assert.Single(read.Projects).Imports));
    }

    // Schema v6 (T2b): each import carries the file, line and column of its <Import> element, and all of them survive
    // the write and the strict read.
    [Fact]
    public void ASchema6Record_TheImportElementLocations_RoundTripThroughTheReader()
    {
        BuildEvidenceImport[] imports =
        [
            Import("/work/eng/tier.props", "/work/App/App.csproj", 7, 5),
            Import("/outside/shared.props", "/work/eng/tier.props", 12, 9),
            Import("/sdk/Microsoft.CSharp.targets"),
        ];
        string json = Serialize(Record([Project("/work/App/App.csproj", "net10.0", [], importRecords: imports)]));
        Assert.Contains("\"schemaVersion\": 6", json, StringComparison.Ordinal);
        List<ToolProblem> problems = [];

        BuildEvidence? read = BuildEvidenceReader.Read(Write(json), problems);

        Assert.Empty(problems);
        Assert.NotNull(read);
        Assert.Equal(6, read.SchemaVersion);
        Assert.Equal(imports, Assert.Single(read.Projects).Imports);
    }

    // Schema v6: every field of an import is required, so a record that claims v6 but has an import without one (a v5
    // writer's bare path promoted to an object, or a hand edit) is refused, never read with a guessed location. The
    // missing key is renamed to an unknown one, which the reader allows, so the row fails for the missing key only.
    [Theory]
    [InlineData("path")]
    [InlineData("importingFile")]
    [InlineData("line")]
    [InlineData("column")]
    public void ASchema6Record_WhoseImportLacksAField_IsABuildLogProblemAndNoEvidence(string field)
    {
        string json = Serialize(Record(
        [
            Project("/work/App/App.csproj", "net10.0", [], importRecords: [Import("/work/eng/tier.props", "/work/App/App.csproj", 7, 5)]),
        ]));
        string key = "\"" + field + "\": ";
        Assert.Contains(key, json, StringComparison.Ordinal);
        string without = json.Replace(key, "\"unrelated\": ", StringComparison.Ordinal);

        ToolProblem problem = OneProblem(Write(without), out BuildEvidence? evidence);

        Assert.Null(evidence);
        Assert.Contains("build-evidence.json", problem.Message, StringComparison.Ordinal);
    }

    // Schema v6: a v5-shaped import list (bare path strings) under a v6 stamp is refused too.
    [Fact]
    public void ASchema6Record_WithV5BarePathImports_IsABuildLogProblemAndNoEvidence()
    {
        string json = Serialize(Record(
        [
            Project("/work/App/App.csproj", "net10.0", [], importRecords: [Import("/work/eng/tier.props", "/work/App/App.csproj", 7, 5)]),
        ]));
        int start = json.IndexOf("\"imports\": [", StringComparison.Ordinal);
        int end = json.IndexOf(']', start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        string bare = $"{json[..start]}\"imports\": [\"/work/eng/tier.props\"{json[end..]}";

        ToolProblem problem = OneProblem(Write(bare), out BuildEvidence? evidence);

        Assert.Null(evidence);
        Assert.Contains("build-evidence.json", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTrustPathAnswers_RoundTripThroughTheReader_AndAreAbsentFromTheJsonWhenNull()
    {
        BuildEvidenceTask csc = Csc("/sdk/t.dll", "/sdk/csc", Parameter("Analyzers", "/p/../a.dll")) with
        {
            TrustPathAgreement = new Dictionary<string, bool>(StringComparer.Ordinal) { ["/p/../a.dll"] = true, ["/q/../b.dll"] = false },
        };
        BuildEvidence written = Record([Project("/work/App/App.csproj", "net10.0", [csc]) with { MsBuildBinPathAgrees = false }]);
        List<ToolProblem> problems = [];

        BuildEvidence? read = BuildEvidenceReader.Read(Write(Serialize(written)), problems);

        Assert.Empty(problems);
        Assert.NotNull(read);
        BuildEvidenceProject project = Assert.Single(read.Projects);
        Assert.False(project.MsBuildBinPathAgrees);
        IReadOnlyDictionary<string, bool>? answers = Assert.Single(project.Tasks).TrustPathAgreement;
        Assert.NotNull(answers);
        Assert.True(answers["/p/../a.dll"]);
        Assert.False(answers["/q/../b.dll"]);
        string bare = Serialize(Record([Project("/work/App/App.csproj", "net10.0", [Csc("/sdk/t.dll", "/sdk/csc")])]));
        Assert.DoesNotContain("trustPathAgreement", bare, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("msBuildBinPathAgrees", bare, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OuterConfigurationAndOtherConfigurations_RoundTripThroughTheRecord()
    {
        const string app = "/work/App/App.csproj";
        const string lib = "/work/Lib/Lib.csproj";
        const string debug = "Debug";
        const string release = "Release";
        const string target = "net10.0";
        BuildEvidence written = Record(
            [Project(app, target, [])],
            [Diagnostic("warning", "CA1014", "/work/Lib/A.cs", 1, 1, lib, target, configuration: release)],
            outerConfiguration: debug,
            otherConfigurations: [OtherConfiguration(lib, release, compiled: true, target)]);
        List<ToolProblem> problems = [];

        BuildEvidence? read = BuildEvidenceReader.Read(Write(Serialize(written)), problems);

        Assert.Empty(problems);
        Assert.NotNull(read);
        Assert.Equal(debug, read.OuterConfiguration);
        BuildEvidenceOtherConfiguration other = Assert.Single(read.OtherConfigurations);
        Assert.Equal((lib, release, true), (other.ProjectPath, other.Configuration, other.Compiled));
        Assert.Equal([target], other.TargetFrameworks);
        Assert.Equal(release, Assert.Single(read.Diagnostics).Configuration);
    }

    // Issue #478: a record without compile-time hashes (hashing off, a binlog replay) has no key and reads as null.
    [Fact]
    public void ATaskWithoutInputFileHashes_IsWrittenWithoutTheKey_AndReadsAsNull()
    {
        BuildEvidence written = Record([Project("/work/App/App.csproj", "net10.0", [Csc("/sdk/t.dll", commandLine: null, Parameter("AdditionalFiles", "a.txt"))])]);
        string json = Serialize(written);
        List<ToolProblem> problems = [];

        BuildEvidence? read = BuildEvidenceReader.Read(Write(json), problems);

        Assert.DoesNotContain("inputFileHashes", json, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(problems);
        Assert.NotNull(read);
        Assert.Null(Assert.Single(Assert.Single(read.Projects).Tasks).InputFileHashes);
    }

    [Fact]
    public void InputFileHashes_RoundTripThroughTheRecord()
    {
        BuildEvidenceTask csc = Csc("/sdk/t.dll", commandLine: null, Parameter("AdditionalFiles", "a.txt", "/run/house-rules/BannedSymbols.txt")) with
        {
            InputFileHashes = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["a.txt"] = "unstable",
                ["/run/house-rules/BannedSymbols.txt"] = "0123abcd",
            },
        };
        string json = Serialize(Record([Project("/work/App/App.csproj", "net10.0", [csc])]));
        List<ToolProblem> problems = [];

        BuildEvidence? read = BuildEvidenceReader.Read(Write(json), problems);

        Assert.Contains("inputFileHashes", json, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(problems);
        Assert.NotNull(read);
        IReadOnlyDictionary<string, string>? hashes = Assert.Single(Assert.Single(read.Projects).Tasks).InputFileHashes;
        Assert.NotNull(hashes);
        Assert.Equal(2, hashes.Count);
        Assert.Equal("unstable", hashes["a.txt"]);
        Assert.Equal("0123abcd", hashes["/run/house-rules/BannedSymbols.txt"]);
    }
}
