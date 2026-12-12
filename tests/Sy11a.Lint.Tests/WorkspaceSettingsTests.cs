using System.Text;
using System.Text.Json.Nodes;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.Tests;

public sealed class WorkspaceSettingsTests : IAsyncLifetime
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-ws-repo-").FullName;
    private readonly string _workspace = Directory.CreateTempSubdirectory("sy11a-ws-").FullName;
    private readonly string _engine = WorkspaceEngine.VersionOf(typeof(InjectPackages).Assembly);

    public async ValueTask InitializeAsync()
    {
        await Git.InitAsync(_root);
        await File.WriteAllTextAsync(Path.Combine(_root, "Sol.slnx"), "<Solution />", TestContext.Current.CancellationToken);
        _ = Directory.CreateDirectory(Path.Combine(_root, "sub"));
    }

    public ValueTask DisposeAsync()
    {
        foreach (string directory in new[] { _root, _workspace })
        {
            Directory.Delete(directory, recursive: true);
        }

        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ValidGateJson_LoadsAsync()
    {
        WorkspaceSettings settings = await LoadGateAsync(Gate());

        Assert.Equal(Path.GetFullPath(_root), settings.Repository);
        Assert.Equal("base", settings.TargetBranch);
        Assert.Equal(Path.Combine(Path.GetFullPath(_root), "Sol.slnx"), settings.SolutionFullPath);
        Assert.Null(settings.BuildProperties);
        Assert.Null(settings.Profile);
    }

    [Fact]
    public async Task BuildPropertiesAndProfile_AreReadAsync()
    {
        WorkspaceSettings settings = await LoadGateAsync(Gate(gate =>
        {
            gate["build"]!["properties"] = new JsonObject { ["Configuration"] = "Release" };
            gate["profile"] = new JsonObject { ["id"] = "Some.Profile", ["version"] = "1.2.3" };
        }));

        Assert.Equal("Release", Assert.Single(settings.BuildProperties!).Value);
        Assert.Equal(new WorkspaceProfile("Some.Profile", "1.2.3"), settings.Profile);
    }

    [Fact]
    public async Task ANullProfile_IsNoProfileAsync()
    {
        WorkspaceSettings settings = await LoadGateAsync(Gate(gate => gate["profile"] = null));

        Assert.Null(settings.Profile);
    }

    [Theory]
    [InlineData("Some\"Profile", "1.2.3", "profile.id")]
    [InlineData("../Profile", "1.2.3", "profile.id")]
    [InlineData("Some.Profile", "[1.2.3]", "profile.version")]
    [InlineData("Some.Profile", "1.*", "profile.version")]
    [InlineData("Some.Profile", "v1.2.3", "profile.version")]
    [InlineData("Some.Profile", "1.2.3+meta", "profile.version")]
    public async Task AProfileIdOrVersionOutsideTheGrammar_IsAWorkspaceExceptionAsync(string id, string version, string member)
    {
        WorkspaceException ex = await RefusedGateAsync(Gate(gate => gate["profile"] = new JsonObject { ["id"] = id, ["version"] = version }));

        Assert.Contains("gate.json: " + member, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunningEngineVersion_IsWhatTheLoaderRequiresAsync()
    {
        await File.WriteAllBytesAsync(GatePath, Gate(), TestContext.Current.CancellationToken);

        _ = await WorkspaceSettings.LoadAsync(_workspace, _engine, "sy11a-lint", TestContext.Current.CancellationToken);
        _ = await Assert.ThrowsAsync<WorkspaceException>(async () => await WorkspaceSettings.LoadAsync(_workspace, _engine + "-other", "sy11a-lint", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MissingFile_IsAWorkspaceExceptionAsync()
    {
        WorkspaceException ex = await Assert.ThrowsAsync<WorkspaceException>(
            async () => await WorkspaceSettings.LoadAsync(_workspace, _engine, "sy11a-lint", TestContext.Current.CancellationToken));

        Assert.Contains("gate.json not found", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidJson_IsAWorkspaceExceptionAsync()
    {
        WorkspaceException ex = await RefusedGateAsync(Encoding.UTF8.GetBytes("{ not json"));

        Assert.Contains("invalid gate.json", ex.Message, StringComparison.Ordinal);
    }

    // gate.json is UTF-8 in every gate (#844): a BOM of another encoding is a workspace error naming the
    // encoding, refused by the same decode the settings file's own reader uses.
    public static IEnumerable<TheoryDataRow<string, string>> ABomOfAnotherEncoding_IsAWorkspaceExceptionNamingItRows()
    {
        yield return new TheoryDataRow<string, string>("utf-16-le", "UTF-16") { TestDisplayName = "a UTF-16 LE BOM (FF FE) gate.json is a workspace error naming UTF-16" };
        yield return new TheoryDataRow<string, string>("utf-16-be", "UTF-16") { TestDisplayName = "a UTF-16 BE BOM (FE FF) gate.json is a workspace error naming UTF-16" };
        yield return new TheoryDataRow<string, string>("utf-32-le", "UTF-32") { TestDisplayName = "a UTF-32 BOM (FF FE 00 00) gate.json is a workspace error naming UTF-32" };
        yield return new TheoryDataRow<string, string>("utf-32-be", "UTF-32") { TestDisplayName = "a UTF-32 BE BOM (00 00 FE FF) gate.json is a workspace error naming UTF-32" };
    }

    [Theory]
    [MemberData(nameof(ABomOfAnotherEncoding_IsAWorkspaceExceptionNamingItRows))]
    public async Task ABomOfAnotherEncoding_IsAWorkspaceExceptionNamingItAsync(string encodingName, string name)
    {
        WorkspaceException ex = await RefusedGateAsync(GateIn(EncodingOf(encodingName)));

        Assert.Contains("gate.json is not UTF-8 (its first bytes are a " + name + " BOM); save it as UTF-8", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AUtf8BomGateJson_IsStillReadAsync()
    {
        WorkspaceSettings settings = await LoadGateAsync(GateIn(Encoding.UTF8));

        Assert.Equal("base", settings.TargetBranch);
    }

    [Theory]
    [InlineData("", "extra")]
    [InlineData("build", "extra")]
    [InlineData("engine", "extra")]
    public async Task UnknownKey_IsAWorkspaceExceptionAsync(string parent, string key)
    {
        WorkspaceException ex = await RefusedGateAsync(Gate(gate => (parent.Length is 0 ? gate : gate[parent]!.AsObject())[key] = "x"));

        Assert.Contains($"'{key}' is unknown", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "repository")]
    [InlineData("", "targetBranch")]
    [InlineData("", "build")]
    [InlineData("", "engine")]
    [InlineData("build", "tool")]
    [InlineData("build", "solution")]
    [InlineData("engine", "version")]
    public async Task MissingRequiredKey_IsAWorkspaceExceptionAsync(string parent, string key)
    {
        WorkspaceException ex = await RefusedGateAsync(Gate(gate => _ = (parent.Length is 0 ? gate : gate[parent]!.AsObject()).Remove(key)));

        Assert.Contains($"'{key}' is required", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProfileWithoutVersion_IsAWorkspaceExceptionAsync()
    {
        WorkspaceException ex = await RefusedGateAsync(Gate(gate => gate["profile"] = new JsonObject { ["id"] = "Some.Profile" }));

        Assert.Contains("'version' is required", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValueOfTheWrongKind_IsAWorkspaceExceptionAsync()
    {
        WorkspaceException ex = await RefusedGateAsync(Gate(gate => gate["targetBranch"] = 7));

        Assert.Contains("'targetBranch' must be a string", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MsBuildTool_IsAcceptedAndExposedAsMsBuildAsync()
    {
        WorkspaceSettings settings = await LoadGateAsync(Gate(gate => gate["build"]!["tool"] = "msbuild"));

        Assert.Equal(BuildTool.MsBuild, settings.BuildTool);
    }

    [Fact]
    public async Task DotnetTool_IsExposedAsDotnetAsync()
    {
        WorkspaceSettings settings = await LoadGateAsync(Gate(gate => gate["build"]!["tool"] = "dotnet"));

        Assert.Equal(BuildTool.Dotnet, settings.BuildTool);
    }

    [Theory]
    [InlineData("MSBuild")]
    [InlineData("Dotnet")]
    [InlineData("msbuild ")]
    public async Task BuildToolInTheWrongCase_IsRefusedAsync(string tool)
    {
        WorkspaceException ex = await RefusedGateAsync(Gate(gate => gate["build"]!["tool"] = tool));

        Assert.Contains("is not supported", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnknownBuildTool_IsRefusedAsync()
    {
        WorkspaceException ex = await RefusedGateAsync(Gate(gate => gate["build"]!["tool"] = "make"));

        Assert.Contains("'make' is not supported", ex.Message, StringComparison.Ordinal);
        Assert.Contains("'dotnet'", ex.Message, StringComparison.Ordinal);
        Assert.Contains("'msbuild'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EngineVersionMismatch_IsRefusedAsync()
    {
        WorkspaceException ex = await RefusedGateAsync(Gate(gate => gate["engine"]!["version"] = "0.0.0-other"));

        Assert.Contains("does not match the running sy11a-lint", ex.Message, StringComparison.Ordinal);
        Assert.Contains(_engine, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SolutionThatDoesNotExist_IsRefusedAsync()
    {
        WorkspaceException ex = await RefusedGateAsync(Gate(gate => gate["build"]!["solution"] = "Missing.slnx"));

        Assert.Contains("does not exist", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AbsoluteSolutionPath_IsRefusedAsync()
    {
        WorkspaceException ex = await RefusedGateAsync(Gate(gate => gate["build"]!["solution"] = Path.Combine(_root, "Sol.slnx")));

        Assert.Contains("relative to the repository", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RepositoryThatIsNotAWorkTreeRoot_IsRefusedAsync()
    {
        WorkspaceException ex = await RefusedGateAsync(Gate(gate => gate["repository"] = Path.Combine(_root, "sub")));

        Assert.Contains("not the git work-tree root", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RelativeRepository_IsRefusedAsync()
    {
        WorkspaceException ex = await RefusedGateAsync(Gate(gate => gate["repository"] = "relative/repo"));

        Assert.Contains("must be an absolute path", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildPropertyWithAnInvalidName_IsRefusedAsync()
    {
        WorkspaceException ex = await RefusedGateAsync(Gate(gate => gate["build"]!["properties"] = new JsonObject { ["Bad Name;x"] = "1" }));

        Assert.Contains("not a valid MSBuild property name", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("NoWarn")]
    [InlineData("RunAnalyzers")]
    [InlineData("CustomAfterDirectoryBuildTargets")]
    [InlineData("ImportDirectoryBuildProps")]
    [InlineData("TargetFramework")]
    [InlineData("RuntimeIdentifier")]
    [InlineData("targetframework")]
    public async Task BuildPropertyNotOnTheAllowList_IsRefusedAndNamedAsync(string name)
    {
        WorkspaceException ex = await RefusedGateAsync(Gate(gate => gate["build"]!["properties"] = new JsonObject { [name] = "1" }));

        Assert.Contains("not on the build.properties allow-list", ex.Message, StringComparison.Ordinal);
        Assert.Contains(name, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildPropertyOnTheAllowList_IsMatchedCaseInsensitivelyAsync()
    {
        WorkspaceSettings settings = await LoadGateAsync(Gate(gate => gate["build"]!["properties"] = new JsonObject { ["configuration"] = "Release" }));

        Assert.Equal("Release", Assert.Single(settings.BuildProperties!).Value);
    }

    [Theory]
    [InlineData("Configuration")]
    [InlineData("Platform")]
    [InlineData("ContinuousIntegrationBuild")]
    [InlineData("Deterministic")]
    [InlineData("Version")]
    [InlineData("VersionPrefix")]
    [InlineData("VersionSuffix")]
    public async Task BuildPropertyOnTheNarrowedAllowList_IsAcceptedAsync(string name)
    {
        WorkspaceSettings settings = await LoadGateAsync(Gate(gate => gate["build"]!["properties"] = new JsonObject { [name] = "1" }));

        Assert.Equal("1", Assert.Single(settings.BuildProperties!).Value);
    }

    private string GatePath => Path.Combine(_workspace, "gate.json");

    // Writes gate.json with the bytes and loads the workspace settings from it.
    private async Task<WorkspaceSettings> LoadGateAsync(byte[] gateJson)
    {
        await File.WriteAllBytesAsync(GatePath, gateJson, TestContext.Current.CancellationToken);
        return await WorkspaceSettings.LoadAsync(_workspace, _engine, "sy11a-lint", TestContext.Current.CancellationToken);
    }

    // Writes gate.json with the bytes and returns the refusal the load of it throws.
    private async Task<WorkspaceException> RefusedGateAsync(byte[] gateJson)
    {
        await File.WriteAllBytesAsync(GatePath, gateJson, TestContext.Current.CancellationToken);
        return await Assert.ThrowsAsync<WorkspaceException>(
            async () => await WorkspaceSettings.LoadAsync(_workspace, _engine, "sy11a-lint", TestContext.Current.CancellationToken));
    }

    // A valid gate.json, changed by the mutation, in UTF-8 without a BOM.
    private byte[] Gate(Action<JsonObject>? mutate = null)
    {
        JsonObject gate = ProfileRepoFixture.ValidGateJson(_root);
        gate["build"]!["solution"] = "Sol.slnx";
        mutate?.Invoke(gate);
        return Encoding.UTF8.GetBytes(gate.ToJsonString());
    }

    // The whole of a valid gate.json in the encoding, BOM first (#844): the rows of the BOM theory.
    private byte[] GateIn(Encoding encoding)
    {
        JsonObject gate = ProfileRepoFixture.ValidGateJson(_root);
        gate["build"]!["solution"] = "Sol.slnx";
        return [.. encoding.GetPreamble(), .. encoding.GetBytes(gate.ToJsonString())];
    }

    private static Encoding EncodingOf(string name)
    {
        return name switch
        {
            "utf-16-le" => Encoding.Unicode,
            "utf-16-be" => Encoding.BigEndianUnicode,
            "utf-32-le" => Encoding.UTF32,
            "utf-32-be" => new UTF32Encoding(bigEndian: true, byteOrderMark: true),
            _ => throw new ArgumentException("unknown encoding " + name, nameof(name)),
        };
    }
}
