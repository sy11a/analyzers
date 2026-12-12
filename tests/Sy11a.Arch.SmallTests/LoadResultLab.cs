using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// A valid schema v1 load result over real files, for the rows of <see cref="LoadResultReader"/> (#1369 S2b, plan section 1.3):
/// under one temp folder a repository (<c>App</c> referencing <c>Core</c>, one source file each), the two packages roots of a
/// sandboxed load (#1369 S3: the run's packages folder <see cref="Packages"/> and the host packages root
/// <see cref="HostPackages"/>), a dotnet root with one reference assembly, and the child's run directory. <see cref="Json"/> is the result as a JSON tree,
/// which a row changes before <see cref="Read(int)"/> writes it to the run directory and reads it back as the parent does.
/// </summary>
internal sealed class LoadResultLab : IDisposable
{
    public const string Nonce = "00112233445566778899AABBCCDDEEFF";

    private readonly TempDirectory _temp = new();

    public LoadResultLab()
    {
        Repository = Directory.CreateDirectory(_temp.Combine("repo")).FullName;
        Packages = Directory.CreateDirectory(_temp.Combine("packages")).FullName;
        HostPackages = Directory.CreateDirectory(_temp.Combine("host-packages")).FullName;
        Dotnet = Directory.CreateDirectory(_temp.Combine("dotnet")).FullName;
        RunDirectory = Directory.CreateDirectory(_temp.Combine("run")).FullName;
        AppProject = _temp.WriteFile("repo/App/App.csproj", "<Project />\n");
        AppSource = _temp.WriteFile("repo/App/Thing.cs", "namespace App { public class Thing { } }\n");
        CoreProject = _temp.WriteFile("repo/Core/Core.csproj", "<Project />\n");
        CoreSource = _temp.WriteFile("repo/Core/Engine.cs", "namespace Core { public class Engine { } }\n");
        Reference = _temp.WriteFile("dotnet/ref.dll", "not an assembly; the reader checks only that it is a regular file\n");
        Json = JsonNode.Parse(JsonSerializer.SerializeToUtf8Bytes(Valid(), LoadResultJsonContext.Default.LoadResult))!.AsObject();
    }

    public string Repository { get; }

    public string Packages { get; }

    public string HostPackages { get; }

    public string Dotnet { get; }

    public string RunDirectory { get; }

    public string AppProject { get; }

    public string AppSource { get; }

    public string CoreProject { get; }

    public string CoreSource { get; }

    public string Reference { get; }

    public string ResultPath => Path.Combine(RunDirectory, "load-result-0.json");

    public JsonObject Json { get; }

    public JsonArray Paths => Json["paths"]!.AsArray();

    public JsonObject App => Json["projects"]![0]!.AsObject();

    public JsonObject Core => Json["projects"]![1]!.AsObject();

    /// <summary>
    /// The project files the parent found in the solution; by default both projects.
    /// </summary>
    public List<string> Expected { get; } = [];

    public string Combine(params string[] parts) => _temp.Combine(parts);

    public string WriteFile(string name, string content) => _temp.WriteFile(name, content);

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// Adds <paramref name="path"/> to the path table and answers its index.
    /// </summary>
    public int AddPath(string path)
    {
        Paths.Add(path);
        return Paths.Count - 1;
    }

    /// <summary>
    /// Writes <see cref="Json"/> as the result file and reads it back after a child exit of <paramref name="exitCode"/>.
    /// </summary>
    public LoadResultReadOutcome Read(int exitCode = 0)
    {
        File.WriteAllBytes(ResultPath, Encoding.UTF8.GetBytes(Json.ToJsonString()));
        return ReadAsWritten(exitCode);
    }

    /// <summary>
    /// Reads the result file as it is now (a row may have replaced it).
    /// </summary>
    public LoadResultReadOutcome ReadAsWritten(int exitCode = 0)
    {
        IReadOnlyCollection<string> expected = Expected.Count is 0 ? [AppProject, CoreProject] : Expected;
        return LoadResultReader.Read(new LoadResultReadRequest(ResultPath, RunDirectory, Nonce, exitCode, new LoadResultRoots(Repository, [Packages, HostPackages], Dotnet), expected));
    }

    public ValidatedLoadResult Accepted(int exitCode = 0)
    {
        LoadResultReadOutcome outcome = Read(exitCode);
        Assert.True(outcome is LoadResultReadOutcome.Accepted, Describe(outcome));
        return ((LoadResultReadOutcome.Accepted)outcome).Result;
    }

    /// <summary>
    /// Reads <see cref="Json"/> and asserts the refusal: <paramref name="ruleId"/> and a reason that holds <paramref name="words"/>.
    /// </summary>
    public LoadOutcome.Failed Refused(string ruleId, string words, int exitCode = 0)
        => AssertRefused(Read(exitCode), ruleId, words);

    public static LoadOutcome.Failed AssertRefused(LoadResultReadOutcome outcome, string ruleId, string words)
    {
        Assert.True(outcome is LoadResultReadOutcome.Refused, Describe(outcome));
        LoadOutcome.Failed failure = ((LoadResultReadOutcome.Refused)outcome).Failure;
        Assert.Contains(words, failure.Reason, StringComparison.Ordinal);
        Assert.True(string.Equals(ruleId, failure.RuleId, StringComparison.Ordinal), $"{failure.RuleId}: {failure.Reason}");
        return failure;
    }

    private static string Describe(LoadResultReadOutcome outcome)
        => outcome is LoadResultReadOutcome.Refused refused ? $"{refused.Failure.RuleId}: {refused.Failure.Reason}" : outcome.ToString() ?? string.Empty;

    // App (id 0) references Core (id 1); each has one document and the one metadata reference.
    private LoadResult Valid()
    {
        string[] paths = [AppProject, AppSource, CoreProject, CoreSource, Reference];
        return new LoadResult(
            LoadResult.CurrentSchema,
            Nonce,
            LoadResultStatus.Ok,
            Failure: null,
            paths,
            [],
            [Project(0, "App", 0, 1, [new LoadResultProjectReference(1, [], EmbedInteropTypes: false)]), Project(1, "Core", 2, 3, [])],
            []);
    }

    private static LoadResultProject Project(int id, string name, int projectFile, int document, IReadOnlyList<LoadResultProjectReference> references)
    {
        return new LoadResultProject(
            id,
            name,
            LanguageNames.CSharp,
            projectFile,
            name,
            OutputFile: null,
            GeneratedFilesDirectory: null,
            new LoadResultParseOptions("Latest", ["DEBUG", "NET"], DocumentationMode.Parse, SourceCodeKind.Regular, new Dictionary<string, string>(StringComparer.Ordinal)),
            new LoadResultCompileOptions(
                OutputKind.DynamicallyLinkedLibrary,
                ModuleName: null,
                MainTypeName: null,
                AllowUnsafe: false,
                CheckOverflow: false,
                Platform.AnyCpu,
                OptimizationLevel.Debug,
                NullableContextOptions.Enable,
                WarningLevel: 4,
                ReportDiagnostic.Default,
                new Dictionary<string, ReportDiagnostic>(StringComparer.Ordinal) { ["CS1591"] = ReportDiagnostic.Suppress },
                Deterministic: true,
                CryptoPublicKey: null),
            [new LoadResultDocument(document, [])],
            [],
            [],
            [new LoadResultMetadataReference(4, [], EmbedInteropTypes: false)],
            references,
            [],
            new LoadResultEvaluation(Error: null, [], new Dictionary<string, string>(StringComparer.Ordinal), new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal)));
    }
}
