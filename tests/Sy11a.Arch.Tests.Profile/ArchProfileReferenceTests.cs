using System.Text.Json.Nodes;
using static Sy11a.Arch.Tests.ReportJson;

namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>check --changed --workspace</c> and added project references (0006 R-054, R-011): a <c>ProjectReference</c> on a changed line of a project file
/// or of an imported <c>Directory.Build.props</c> is judged as SYA1002 / SYA1001; references that already exist are not. The rows run in this
/// process with the console captured, and the load enters the process-wide build-host environment (#1369, <c>BuildHostEnvironment</c>): the class
/// runs in the non-parallel environment collection, which covers the console too.
/// </summary>
[Collection(EnvironmentCollection.Name)]
public sealed class ArchProfileReferenceTests
{
    // Web may use the framework and Lib; nothing allows Web to use Secret.
    private const string Manifest =
        "version: 1\n"
        + "layers:\n"
        + "  Web:\n"
        + "    namespaces: [\"Shop.Web\"]\n"
        + "  Lib:\n"
        + "    namespaces: [\"Shop.Lib\"]\n"
        + "  Secret:\n"
        + "    namespaces: [\"Shop.Secret\"]\n"
        + "rules:\n"
        + "  - from: Web\n"
        + "    to: [\"@dotnet-core\", Lib]\n"
        + "    principle: p\n";

    private const string WebCode = "namespace Shop.Web\n{\n    public class W\n    {\n        public int X = 1;\n    }\n}\n";

    private const string WebCodeUsingLib = "namespace Shop.Web\n{\n    public class W\n    {\n        public int X = 1;\n        public Shop.Lib.L Used = new Shop.Lib.L();\n    }\n}\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Reference(string include) => CheckFixtures.ProjectReferences(include);

    private static string Solution(params string[] projects)
        => "<Solution>\n" + string.Concat(projects.Select(p => "  <Project Path=\"" + p + "\" />\n")) + "</Solution>\n";

    // App (Shop.Web), Lib (Shop.Lib) and Secret (Shop.Secret) in the solution, committed as the base; App.csproj has the given body.
    private static async Task<ProfileWorkspaceFixture> BaseAsync(string appBody, string appCode = WebCode)
    {
        ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(CheckFixtures.Csproj(appBody), appCode, Token);
        fixture.WriteManifest(Manifest);
        fixture.WriteRepositoryFile("Lib/Lib.csproj", CheckFixtures.Csproj(string.Empty));
        fixture.WriteRepositoryFile("Lib/Code.cs", "namespace Shop.Lib\n{\n    public class L\n    {\n    }\n}\n");
        fixture.WriteRepositoryFile("Secret/Secret.csproj", CheckFixtures.Csproj(string.Empty));
        fixture.WriteRepositoryFile("Secret/Code.cs", "namespace Shop.Secret\n{\n    public class S\n    {\n    }\n}\n");
        fixture.WriteRepositoryFile("Fixture.slnx", Solution("App/App.csproj", "Lib/Lib.csproj", "Secret/Secret.csproj"));
        await fixture.CommitBaseAsync(Token);
        return fixture;
    }

    private static List<JsonNode> References(JsonNode report)
        => [.. Findings(report, "failing").Where(f => Text(f, "ruleId") is "SYA1001" or "SYA1002")];

    // Runs check --changed and expects exit 1 with reference findings (SYA1001 / SYA1002) all on the ProjectReference line of content,
    // the file at path. Returns those findings.
    private static async Task<List<JsonNode>> ReferenceFindingsAsync(ProfileWorkspaceFixture fixture, string path, string content)
    {
        List<JsonNode> findings = References((await fixture.CheckChangedAsync(1, Token)).Report);
        Assert.NotEmpty(findings);
        foreach (JsonNode finding in findings)
        {
            Assert.Equal(path, Text(finding, "path"));
            Assert.Equal(CheckFixtures.LineIn(content, "ProjectReference"), finding["startLine"]!.GetValue<int>());
        }

        return findings;
    }

    // Stages the file at path when staged, then expects reference findings on its ProjectReference line, SYA1002 among them.
    private static async Task AssertSya1002OnTheReferenceLineAsync(ProfileWorkspaceFixture fixture, bool staged, string path, string content)
    {
        if (staged)
        {
            await fixture.GitAsync(Token, "add", path);
        }

        List<JsonNode> findings = await ReferenceFindingsAsync(fixture, path, content);
        Assert.Contains(findings, f => Text(f, "ruleId") is "SYA1002");
    }

    [Fact]
    public async Task Check_AnAddedForbiddenUnusedReferenceInAProjectFileIsSya1002AndSya1001OnTheAddedLineAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(string.Empty);
        string changed = CheckFixtures.Csproj(Reference("../Secret/Secret.csproj"));
        fixture.WriteRepositoryFile("App/App.csproj", changed);

        List<JsonNode> findings = await ReferenceFindingsAsync(fixture, "App/App.csproj", changed);

        Assert.Equal("SYA1001,SYA1002", string.Join(',', findings.Select(f => Text(f, "ruleId")).Order(StringComparer.Ordinal)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Check_AnAddedForbiddenReferenceInDirectoryBuildPropsIsJudgedAtTheLineInThatFileAsync(bool staged)
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(string.Empty);
        const string props = "<Project>\n  <ItemGroup Condition=\"'$(MSBuildProjectName)' == 'App'\">\n"
            + "    <ProjectReference Include=\"$(MSBuildThisFileDirectory)Secret/Secret.csproj\" />\n  </ItemGroup>\n</Project>\n";
        fixture.WriteRepositoryFile("Directory.Build.props", props);

        await AssertSya1002OnTheReferenceLineAsync(fixture, staged, "Directory.Build.props", props);
    }

    [Fact]
    public async Task Check_AnAddedAllowedReferenceWhoseTypesAreUsedHasNoFindingAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(string.Empty);
        fixture.WriteRepositoryFile("App/App.csproj", CheckFixtures.Csproj(Reference("../Lib/Lib.csproj")));
        fixture.WriteRepositoryFile("App/Code.cs", WebCodeUsingLib);

        Assert.Empty(Findings((await fixture.CheckChangedAsync(0, Token)).Report, "failing"));
    }

    [Theory]
    [InlineData("project-file")]
    [InlineData("csharp-files")]
    public async Task Check_AnExistingBadReferenceIsNotJudgedWhenOnlyAnotherLineChangesAsync(string changed)
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(Reference("../Secret/Secret.csproj"));
        if (changed is "project-file")
        {
            fixture.WriteRepositoryFile("App/App.csproj", CheckFixtures.Csproj(Reference("../Secret/Secret.csproj")).Replace("<Nullable>enable", "<Nullable>disable", StringComparison.Ordinal));
        }
        else
        {
            fixture.WriteRepositoryFile("App/Code.cs", WebCode.Replace("X = 1", "X = 2", StringComparison.Ordinal));
        }

        Assert.Empty(References((await fixture.CheckChangedAsync(0, Token)).Report));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Check_ABadReferenceInANewProjectFileIsJudgedAsync(bool staged)
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(string.Empty);
        string project = CheckFixtures.Csproj(Reference("../Secret/Secret.csproj"));
        fixture.WriteRepositoryFile("Extra/Extra.csproj", project);
        fixture.WriteRepositoryFile("Extra/Code.cs", WebCode.Replace("class W", "class E", StringComparison.Ordinal));
        fixture.WriteRepositoryFile("Fixture.slnx", Solution("App/App.csproj", "Lib/Lib.csproj", "Secret/Secret.csproj", "Extra/Extra.csproj"));

        await AssertSya1002OnTheReferenceLineAsync(fixture, staged, "Extra/Extra.csproj", project);
    }
}
