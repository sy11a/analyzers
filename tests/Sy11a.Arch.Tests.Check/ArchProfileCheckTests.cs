using System.Globalization;
using System.Text.Json.Nodes;
using static Sy11a.Arch.Tests.ReportJson;

namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>check --changed --workspace</c> (0006 R-001, R-004, R-005, R-010, R-011, R-052, R-053, scenario S-5): the uses on the changed lines of the
/// working tree against the base branch, judged by the workspace manifest. Run in this process through the command tree with the console captured
/// on small git repositories with a committed <c>base</c> branch and working-tree edits. The console is process wide, and the load enters the
/// process-wide build-host environment (#1369, <c>BuildHostEnvironment</c>: the whole environment is replaced for its duration): the class runs in
/// the non-parallel environment collection, which covers the console too.
/// </summary>
[Collection(EnvironmentCollection.Name)]
public sealed class ArchProfileCheckTests
{
    // Declares every namespace the manifests below talk about; none of the types uses anything.
    private const string Targets =
        "namespace Shop.DataAccess { public class Repo { } }\n"
        + "namespace Shop.Secret { public class Thing { } }\n"
        + "namespace Shop.Legacy { public class Widget { } }\n"
        + "namespace Shop.Data.Sql { public class Conn { } }\n"
        + "namespace Shop.Data.Cache { public class Store { } }\n";

    // Web -> DataAccess is debt; nothing else but the framework is allowed to Web.
    private const string DebtManifest =
        "version: 1\n"
        + "layers:\n"
        + "  Web:\n"
        + "    namespaces: [\"Shop.Web\"]\n"
        + "  DataAccess:\n"
        + "    namespaces: [\"Shop.DataAccess\"]\n"
        + "rules:\n"
        + "  - from: Web\n"
        + "    to: [\"@dotnet-core\"]\n"
        + "    principle: p\n"
        + "  - from: Web\n"
        + "    to: [DataAccess]\n"
        + "    principle: p\n"
        + "    debt: true\n"
        + "    reason: \"legacy\"\n";

    // One debt rule with two targets: Sql (a layer) and every namespace under Shop.Data (a pattern). Shop.Data.Sql is allowed by both.
    private const string TwoDebtEdgesManifest =
        "version: 1\n"
        + "layers:\n"
        + "  Web:\n"
        + "    namespaces: [\"Shop.Web\"]\n"
        + "  Sql:\n"
        + "    namespaces: [\"Shop.Data.Sql\"]\n"
        + "rules:\n"
        + "  - from: Web\n"
        + "    to: [\"@dotnet-core\"]\n"
        + "    principle: p\n"
        + "  - from: Web\n"
        + "    to: [Sql, \"N:Shop.Data.*\"]\n"
        + "    principle: p\n"
        + "    debt: true\n"
        + "    reason: \"legacy\"\n";

    private const string DenyManifest =
        "version: 1\n"
        + "layers:\n"
        + "  Web:\n"
        + "    namespaces: [\"Shop.Web\"]\n"
        + "    deny: [\"T:Shop.Legacy.Widget\"]\n"
        + "rules:\n"
        + "  - from: Web\n"
        + "    to: [\"@dotnet-core\", \"N:Shop.Legacy\"]\n"
        + "    principle: p\n";

    private const string DebtMessageTail = "', which this file did not use at base";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A class of namespace Shop.Web with six padding fields (so that a renamed file stays similar enough for git) and the given members, one per line.
    // Members start on line 11.
    private static string WebFile(string className, params string[] members)
    {
        string padding = string.Concat(Enumerable.Range(1, 6).Select(i => $"        public int P{i.ToString(CultureInfo.InvariantCulture)} = {i.ToString(CultureInfo.InvariantCulture)};\n"));
        return "namespace Shop.Web\n{\n    public class " + className + "\n    {\n" + padding + string.Concat(members.Select(member => "        " + member + "\n")) + "    }\n}\n";
    }

    private static async Task<ProfileWorkspaceFixture> BaseAsync(string manifest, params (string Path, string Content)[] files)
    {
        ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(ProfileWorkspaceFixture.DefaultProject, Targets, Token);
        fixture.WriteManifest(manifest);
        foreach ((string path, string content) in files)
        {
            fixture.WriteRepositoryFile(path, content);
        }

        await fixture.CommitBaseAsync(Token);
        return fixture;
    }

    // Runs check --changed and expects exit 2 with exactly one problem, of the given id. Returns the report.
    private static async Task<JsonNode> SingleProblemAsync(ProfileWorkspaceFixture fixture, string id, params string[] extraArguments)
    {
        (_, JsonNode report) = await fixture.CheckChangedAsync(2, Token, extraArguments);
        _ = OnlyProblem(report, id);
        return report;
    }

    // Runs check --changed on the working tree and expects a clean pass: exit 0, status clean, nothing failing. Returns the run and the report.
    private static async Task<(CommandRun Run, JsonNode Report)> CleanAsync(ProfileWorkspaceFixture fixture)
    {
        (CommandRun run, JsonNode report) = await fixture.CheckChangedAsync(0, Token);
        Assert.Equal("clean", Text(report, "status"));
        Assert.Empty(Findings(report, "failing"));
        return (run, report);
    }

    // Runs check --changed on the working tree and expects exit 1 with exactly one failing finding: ruleId, in the file at path,
    // on the line of marker in that file's content. Returns the finding and the report for the row's own asserts.
    private static async Task<(JsonNode Finding, JsonNode Report)> SingleFailingAsync(ProfileWorkspaceFixture fixture, string ruleId, string path, string content, string marker)
    {
        (_, JsonNode report) = await fixture.CheckChangedAsync(1, Token);
        JsonNode finding = Assert.Single(Findings(report, "failing"));
        Assert.Equal(ruleId, Text(finding, "ruleId"));
        Assert.Equal(path, Text(finding, "path"));
        Assert.Equal(CheckFixtures.LineIn(content, marker), Number(finding, "startLine"));
        return (finding, report);
    }

    // App/Web/<className>.cs holds a field Old of the given type at the base; the working tree adds a field New of it. Expects ruleId
    // failing on New (the changed line) and, the same rule, nearby on Old (the unchanged one). Returns the failing finding and the report.
    private static async Task<(JsonNode Failing, JsonNode Report)> FailingNewAndNearbyOldAsync(string manifest, string className, string type, string ruleId)
    {
        string path = "App/Web/" + className + ".cs";
        using ProfileWorkspaceFixture fixture = await BaseAsync(manifest, (path, WebFile(className, $"public {type} Old = null!;")));
        string head = WebFile(className, $"public {type} Old = null!;", $"public {type} New = null!;");
        fixture.WriteRepositoryFile(path, head);

        (JsonNode failing, JsonNode report) = await SingleFailingAsync(fixture, ruleId, path, head, "New");

        JsonNode nearby = Assert.Single(Findings(report, "nearby"));
        Assert.Equal(ruleId, Text(nearby, "ruleId"));
        Assert.Equal(CheckFixtures.LineIn(head, "Old"), Number(nearby, "startLine"));
        return (failing, report);
    }

    [Fact]
    public async Task S5_ADebtEdgeIsSya0005OnlyInTheFileThatDidNotUseItAtTheBaseAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(
            DebtManifest,
            ("App/Web/A.cs", WebFile("A", "public Shop.DataAccess.Repo Old = null!;")),
            ("App/Web/B.cs", WebFile("B")));
        string a = WebFile("A", "public Shop.DataAccess.Repo Old = null!;", "public Shop.DataAccess.Repo New = null!;");
        string b = WebFile("B", "public Shop.DataAccess.Repo New = null!;");
        fixture.WriteRepositoryFile("App/Web/A.cs", a);
        fixture.WriteRepositoryFile("App/Web/B.cs", b);

        (_, JsonNode report) = await SingleFailingAsync(fixture, "SYA0005", "App/Web/B.cs", b, "New");

        Assert.Empty(Findings(report, "nearby"));
    }

    [Fact]
    public async Task Sya0005_ADebtOnlyUsePassesWhenAnyOfItsDebtEdgesWasUsedAtTheBaseAsync()
    {
        // D.cs used Shop.Data.Cache at the base: only the pattern edge allows that. E.cs used no debt edge at the base.
        using ProfileWorkspaceFixture fixture = await BaseAsync(
            TwoDebtEdgesManifest,
            ("App/Web/D.cs", WebFile("D", "public Shop.Data.Cache.Store Old = null!;")),
            ("App/Web/E.cs", WebFile("E")));
        string e = WebFile("E", "public Shop.Data.Sql.Conn New = null!;");
        fixture.WriteRepositoryFile("App/Web/D.cs", WebFile("D", "public Shop.Data.Cache.Store Old = null!;", "public Shop.Data.Sql.Conn New = null!;"));
        fixture.WriteRepositoryFile("App/Web/E.cs", e);

        (JsonNode finding, _) = await SingleFailingAsync(fixture, "SYA0005", "App/Web/E.cs", e, "New");

        // The message names the use's first debt edge (the layer, in manifest order), not the one that is also allowed.
        Assert.Contains("through the debt edge 'Web' → 'Sql" + DebtMessageTail, Text(finding, "message"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sya0005_ADebtOnlyUseInANewFileIsFailingWhetherOrNotItIsStagedAsync(bool staged)
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(DebtManifest, ("App/Web/A.cs", WebFile("A", "public Shop.DataAccess.Repo Old = null!;")));
        string created = WebFile("C", "public Shop.DataAccess.Repo Fresh = null!;");
        fixture.WriteRepositoryFile("App/Web/C.cs", created);
        if (staged)
        {
            await fixture.GitAsync(Token, "add", "App/Web/C.cs");
        }

        _ = await SingleFailingAsync(fixture, "SYA0005", "App/Web/C.cs", created, "Fresh");
    }

    [Fact]
    public async Task Sya0005_ARenamedFileComparesWithItsOldPathAndPassesWhenItUsedTheEdgeThereAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(DebtManifest, ("App/Web/A.cs", WebFile("A", "public Shop.DataAccess.Repo Old = null!;")));
        await fixture.GitAsync(Token, "mv", "App/Web/A.cs", "App/Web/Renamed.cs");
        fixture.WriteRepositoryFile("App/Web/Renamed.cs", WebFile("A", "public Shop.DataAccess.Repo Old = null!;", "public Shop.DataAccess.Repo New = null!;"));

        (_, JsonNode report) = await CleanAsync(fixture);

        Assert.Empty(Findings(report, "nearby"));
    }

    [Fact]
    public async Task Sya0005_ARenamedFileThatDidNotUseTheEdgeAtItsOldPathIsFailingAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(DebtManifest, ("App/Web/B.cs", WebFile("B")));
        await fixture.GitAsync(Token, "mv", "App/Web/B.cs", "App/Web/Renamed.cs");
        string renamed = WebFile("B", "public Shop.DataAccess.Repo New = null!;");
        fixture.WriteRepositoryFile("App/Web/Renamed.cs", renamed);

        _ = await SingleFailingAsync(fixture, "SYA0005", "App/Web/Renamed.cs", renamed, "New");
    }

    [Fact]
    public async Task Sya0001_ANotAllowedUseIsFailingOnAChangedLineAndNearbyOnAnUnchangedOneAsync()
    {
        (JsonNode failing, JsonNode report) = await FailingNewAndNearbyOldAsync(DebtManifest, "F", "Shop.Secret.Thing", "SYA0001");

        Assert.Contains("which no rule in architecture.yaml allows", Text(failing, "message"), StringComparison.Ordinal);
        Assert.Equal(0, Number(report, "unchangedFileFindings"));
    }

    [Fact]
    public async Task Sya0001_AFindingOnlyOnUnchangedLinesIsNearbyAndTheExitCodeIsZeroAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(DebtManifest, ("App/Web/F.cs", WebFile("F", "public Shop.Secret.Thing Old = null!;")));
        fixture.WriteRepositoryFile("App/Web/F.cs", WebFile("F", "public Shop.Secret.Thing Old = null!;", "// only a comment was added"));

        (CommandRun run, JsonNode report) = await CleanAsync(fixture);

        _ = Assert.Single(Findings(report, "nearby"));
        Assert.Contains("0 failing, 1 nearby", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sya0002_AMemberDenyIsFailingOnAChangedLineAndNearbyOnAnUnchangedOneAsync()
    {
        (JsonNode failing, _) = await FailingNewAndNearbyOldAsync(DenyManifest, "G", "Shop.Legacy.Widget", "SYA0002");

        Assert.Equal("[layer-deny] 'Shop.Legacy.Widget' is denied for 'Shop.Web' by layer 'Web'", Text(failing, "message"));
    }

    [Theory]
    [InlineData("check --changed", "--changed needs --workspace")]
    [InlineData("check --workspace WS", "--workspace needs --changed")]
    [InlineData("check --changed --workspace WS --full", "--changed cannot be combined with --full")]
    [InlineData("check --changed --workspace WS --affected", "--changed cannot be combined with --affected")]
    [InlineData("check --base main", "--base needs --affected or --changed")]
    [InlineData("check --changed --workspace WS --output out.sarif", "--changed cannot be combined with --output")]
    [InlineData("check --changed --workspace WS Some.slnx", "--changed cannot be combined with a target; the target comes from gate.json")]
    public async Task Check_AFlagMistakeIsExitTwoWithOneStderrLineAsync(string commandLine, string message)
    {
        string workspace = Path.Combine(Path.GetTempPath(), "sy11a-arch-no-such-workspace");
        string[] arguments = [.. commandLine.Split(' ').Select(argument => argument is "WS" ? workspace : argument)];

        CommandRun run = await WorkspaceRunner.RunAsync(Token, arguments);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal("sy11a-arch: " + message + Environment.NewLine, run.Error);
        Assert.Empty(run.Output);
        Assert.False(Directory.Exists(workspace), run.Describe());
    }

    [Fact]
    public async Task Check_ACleanChangeIsExitZeroAndWritesTheReportPairAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(DebtManifest, ("App/Web/A.cs", WebFile("A", "public Shop.DataAccess.Repo Old = null!;")));
        fixture.WriteRepositoryFile("App/Web/A.cs", WebFile("A", "public Shop.DataAccess.Repo Old = null!;", "public int Extra = 1;"));

        (_, JsonNode report) = await CleanAsync(fixture);

        Assert.Equal(0, Number(report, "exitCode"));
    }

    [Fact]
    public async Task Check_TheReportJsonAndMarkdownCarryTheFindingsAndTheStdoutIsTheMarkdownPlusThePathAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(DebtManifest, ("App/Web/B.cs", WebFile("B")));
        string head = WebFile("B", "public Shop.DataAccess.Repo New = null!;");
        fixture.WriteRepositoryFile("App/Web/B.cs", head);
        IReadOnlyList<string> before = fixture.RepositoryListing();
        string baseSha = await fixture.GitOutputAsync(Token, "rev-parse", "base");

        (CommandRun run, JsonNode report) = await fixture.CheckChangedAsync(1, Token);

        Assert.Equal(before, fixture.RepositoryListing());
        string reports = Path.Combine(fixture.Workspace, "reports");
        string json = Assert.Single(Directory.GetFiles(reports, "*-arch.json"));
        string markdown = Assert.Single(Directory.GetFiles(reports, "*-arch.md"));
        Assert.Equal(Path.GetFileNameWithoutExtension(json), Path.GetFileNameWithoutExtension(markdown));
        Assert.Equal(2, Directory.GetFiles(reports).Length);
        Assert.Equal(await File.ReadAllTextAsync(markdown, Token) + "report: " + json + Environment.NewLine, run.Output);
        Assert.StartsWith("sy11a-arch: findings vs base (" + baseSha[..7] + "): 1 failing, 0 nearby, 0 unchanged-file findings", run.Output, StringComparison.Ordinal);
        Assert.Contains("- App/Web/B.cs:" + CheckFixtures.LineIn(head, "New").ToString(CultureInfo.InvariantCulture) + " SYA0005 ", run.Output, StringComparison.Ordinal);

        Assert.Equal(1, Number(report, "schemaVersion"));
        Assert.Equal("sy11a-arch", Text(report, "tool"));
        Assert.Equal("findings", Text(report, "status"));
        Assert.Equal(1, Number(report, "exitCode"));
        Assert.Equal("base", Text(report, "baseRef"));
        Assert.Equal(baseSha, Text(report, "baseSha"));
        Assert.Equal(1, Number(report, "changedFiles"));
        Assert.Equal(0, Number(report, "unchangedFileFindings"));
        Assert.Empty(Findings(report, "bypasses"));
        Assert.Empty(Findings(report, "problems"));
        Assert.Empty(Findings(report, "nearby"));
        JsonNode finding = Assert.Single(Findings(report, "failing"));
        Assert.Equal("SYA0005", Text(finding, "ruleId"));
        Assert.Equal("error", Text(finding, "level"));
        Assert.Equal(
            "'Shop.Web' uses 'Shop.DataAccess.Repo' (Shop.DataAccess) through the debt edge 'Web' → 'DataAccess" + DebtMessageTail,
            Text(finding, "message"));
        Assert.Equal(Number(finding, "startLine"), Number(finding, "endLine"));
    }

    [Fact]
    public async Task Check_ARunWritesNothingInTheRepositoryAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(DebtManifest, ("App/Web/B.cs", WebFile("B")));
        fixture.WriteRepositoryFile("App/Web/B.cs", WebFile("B", "public Shop.DataAccess.Repo New = null!;"));
        IReadOnlyList<string> before = fixture.RepositoryListing();

        (CommandRun run, _) = await fixture.CheckChangedAsync(1, Token);

        Assert.Equal(before, fixture.RepositoryListing());
        Assert.False(File.Exists(Path.Combine(fixture.Repository, "architecture.yaml")), run.Describe());
    }

    [Fact]
    public async Task Check_AWorkspaceInsideTheRepositoryIsExitTwoAndNothingIsWrittenAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(DebtManifest, ("App/Web/B.cs", WebFile("B")));
        string inside = Path.Combine(fixture.Repository, "ws");
        fixture.WriteGateJson(inside);
        await File.WriteAllTextAsync(Path.Combine(inside, "architecture.yaml"), DebtManifest, Token);
        IReadOnlyList<string> before = fixture.RepositoryListing();

        CommandRun run = await WorkspaceRunner.RunAsync(Token, "check", "--changed", "--workspace", inside);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-WORKSPACE", run.Error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(inside, "reports")), run.Describe());
        Assert.Equal(before, fixture.RepositoryListing());
    }

    [Fact]
    public async Task Check_AWorkspaceDirectoryThatDoesNotExistIsExitTwoAsync()
    {
        string missing = Path.Combine(Path.GetTempPath(), "sy11a-arch-missing-" + Guid.NewGuid().ToString("N"));

        CommandRun run = await WorkspaceRunner.RunAsync(Token, "check", "--changed", "--workspace", missing);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("workspace not found", run.Error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(missing), run.Describe());
    }

    [Fact]
    public async Task Check_AWorkspaceWithoutGateJsonIsExitTwoWithAWorkspaceProblemReportAsync()
    {
        using TempDirectory workspace = new();

        CommandRun run = await WorkspaceRunner.RunAsync(Token, "check", "--changed", "--workspace", workspace.Path);

        Assert.True(run.ExitCode is 2, run.Describe());
        string json = Assert.Single(Directory.GetFiles(workspace.Combine("reports"), "*-arch.json"));
        JsonNode report = JsonNode.Parse(await File.ReadAllTextAsync(json, Token))!;
        Assert.Equal("error", Text(report, "status"));
        Assert.Equal(2, Number(report, "exitCode"));
        Assert.Equal("sy11a-arch", Text(report, "tool"));
        _ = OnlyProblem(report, "SY-WORKSPACE");
    }

    [Fact]
    public async Task Check_AWorkspaceWithoutAManifestIsExitTwoWithAManifestProblemAsync()
    {
        using ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(ProfileWorkspaceFixture.DefaultProject, Targets, Token);
        await fixture.CommitBaseAsync(Token);

        JsonNode report = await SingleProblemAsync(fixture, "SY-MANIFEST");

        Assert.Empty(Findings(report, "failing"));
    }

    [Fact]
    public async Task Check_AnUnknownBaseRefIsExitTwoWithAGitProblemAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(DebtManifest, ("App/Web/B.cs", WebFile("B")));

        JsonNode report = await SingleProblemAsync(fixture, "SY-GIT", "--base", "no-such-ref");

        Assert.Equal("no-such-ref", Text(report, "baseRef"));
    }

    [Fact]
    public async Task Check_AChangedFileThatDoesNotCompileIsExitTwoWithANotBuiltProblemAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(DebtManifest, ("App/Web/B.cs", WebFile("B")));
        fixture.WriteRepositoryFile("App/Web/B.cs", WebFile("B", "public int Broken = \"text\";"));

        JsonNode report = await SingleProblemAsync(fixture, "SY-NOTBUILT");

        Assert.Equal("error", Text(report, "status"));
    }

    [Fact]
    public async Task Check_BaseOverridesTheTargetBranchOfGateJsonAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(DebtManifest, ("App/Web/A.cs", WebFile("A", "public Shop.DataAccess.Repo Old = null!;")));
        // A second commit that adds the new use; against it the working tree has no change, against `base` it has.
        string head = WebFile("A", "public Shop.DataAccess.Repo Old = null!;", "public Shop.DataAccess.Repo Newer = null!;");
        fixture.WriteRepositoryFile("App/Web/B.cs", WebFile("B"));
        fixture.WriteRepositoryFile("App/Web/A.cs", head);
        await fixture.GitAsync(Token, "add", "-A");
        await fixture.GitAsync(Token, "-c", "user.name=fixture", "-c", "user.email=fixture@example.com", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "second");

        (_, JsonNode report) = await fixture.CheckChangedAsync(0, Token, "--base", "HEAD");

        Assert.Equal("HEAD", Text(report, "baseRef"));
        Assert.Equal(0, Number(report, "changedFiles"));
    }

    // A namespace Acme.Orders split over Contracts and Orders closes a cycle with Acme.Shipping (SYA1003, 0004 R-022).
    // Shipping -> Orders is one use; Orders -> Shipping is two uses (Label and Stamp), so a rule can cover one and not the other.
    private static string CycleProject(string references = "")
    {
        string items = references.Length is 0 ? string.Empty : "  <ItemGroup>\n" + references + "  </ItemGroup>\n";
        return "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n    <Nullable>enable</Nullable>\n    <ImplicitUsings>disable</ImplicitUsings>\n  </PropertyGroup>\n"
            + items
            + "</Project>\n";
    }

    private static string ProjectReference(string name) => $"    <ProjectReference Include=\"../{name}/{name}.csproj\" />\n";

    private static string CycleRule(string from, string to, bool debt)
        => $"  - from: {from}\n    to: [\"{to}\"]\n    principle: p\n" + (debt ? "    debt: true\n    reason: \"legacy\"\n" : string.Empty);

    // How the manifest treats the Orders -> Shipping edge: "ordinary" and "debt" cover both uses with one layer rule;
    // "labelDebtStampOrdinary" covers Label by debt and Stamp by an ordinary rule; "labelDebtStampDenied" has no rule for Stamp.
    private static string CycleManifest(bool shippingToOrdersDebt, string ordersToShipping)
    {
        string orders = ordersToShipping switch
        {
            "ordinary" => CycleRule("Orders", "Shipping", debt: false),
            "debt" => CycleRule("Orders", "Shipping", debt: true),
            "labelDebtStampOrdinary" => CycleRule("Orders", "LabelType", debt: true) + CycleRule("Orders", "StampType", debt: false),
            "labelDebtStampDenied" => CycleRule("Orders", "LabelType", debt: true),
            "none" => string.Empty,
            _ => throw new ArgumentOutOfRangeException(nameof(ordersToShipping)),
        };
        return "version: 1\nlayers:\n  Orders:\n    namespaces: [\"Acme.Orders\"]\n  Shipping:\n    namespaces: [\"Acme.Shipping\"]\nsets:\n  LabelType:\n    allow: [\"T:Acme.Shipping.Label\"]\n  StampType:\n    allow: [\"T:Acme.Shipping.Stamp\"]\nrules:\n"
            + CycleRule("Shipping", "Orders", shippingToOrdersDebt)
            + orders;
    }

    // The cycle repository on top of the fixture's App project, committed as `base`. The working tree then changes only App/Code.cs,
    // a file that has nothing to do with the cycle. The manifest goes to the workspace (profile mode) and to the repository root (--full).
    private static async Task<ProfileWorkspaceFixture> CycleAsync(string manifest)
    {
        ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(ProfileWorkspaceFixture.DefaultProject, Targets, Token);
        fixture.WriteRepositoryFile("Contracts/Contracts.csproj", CycleProject());
        fixture.WriteRepositoryFile("Contracts/OrderId.cs", "namespace Acme.Orders\n{\n    public class OrderId\n    {\n    }\n}\n");
        fixture.WriteRepositoryFile("Shipping/Shipping.csproj", CycleProject(ProjectReference("Contracts")));
        fixture.WriteRepositoryFile(
            "Shipping/Label.cs",
            "namespace Acme.Shipping\n{\n    public class Label\n    {\n        public Acme.Orders.OrderId Id = new Acme.Orders.OrderId();\n    }\n\n    public class Stamp\n    {\n    }\n}\n");
        fixture.WriteRepositoryFile("Orders/Orders.csproj", CycleProject(ProjectReference("Shipping") + ProjectReference("Contracts")));
        fixture.WriteRepositoryFile(
            "Orders/Order.cs",
            "namespace Acme.Orders\n{\n    public class Order\n    {\n        public Acme.Shipping.Label Label = new Acme.Shipping.Label();\n        public Acme.Shipping.Stamp Stamp = new Acme.Shipping.Stamp();\n    }\n}\n");
        fixture.WriteRepositoryFile(
            "Fixture.slnx",
            "<Solution>\n  <Project Path=\"App/App.csproj\" />\n  <Project Path=\"Contracts/Contracts.csproj\" />\n  <Project Path=\"Shipping/Shipping.csproj\" />\n  <Project Path=\"Orders/Orders.csproj\" />\n</Solution>\n");
        fixture.WriteManifest(manifest);
        fixture.WriteRepositoryFile("architecture.yaml", manifest);
        await fixture.CommitBaseAsync(Token);
        return fixture;
    }

    // The cycle repository with a working-tree change only in App/Code.cs, a file that has nothing to do with the cycle.
    private static async Task<ProfileWorkspaceFixture> CycleWithUnrelatedChangeAsync(string manifest)
    {
        ProfileWorkspaceFixture fixture = await CycleAsync(manifest);
        fixture.WriteRepositoryFile("App/Code.cs", Targets + "// unrelated change\n");
        return fixture;
    }

    [Theory]
    [InlineData(false, "ordinary")]
    [InlineData(true, "ordinary")]
    [InlineData(false, "debt")]
    [InlineData(true, "labelDebtStampOrdinary")]
    [InlineData(true, "labelDebtStampDenied")]
    public async Task Sya1003_AnUncoveredEdgeOfACrossProjectCycleFailsEvenWhenTheChangeTouchesNoneOfItsLinesAsync(bool shippingToOrdersDebt, string ordersToShipping)
    {
        using ProfileWorkspaceFixture fixture = await CycleWithUnrelatedChangeAsync(CycleManifest(shippingToOrdersDebt, ordersToShipping));

        (_, JsonNode report) = await fixture.CheckChangedAsync(1, Token);

        JsonNode cycle = Assert.Single(Findings(report, "failing"), f => Text(f, "ruleId") is "SYA1003");
        Assert.Contains("Acme.Orders", Text(cycle, "message"), StringComparison.Ordinal);
        Assert.Contains("Acme.Shipping", Text(cycle, "message"), StringComparison.Ordinal);
        Assert.Equal(1, Number(report, "changedFiles"));
    }

    [Fact]
    public async Task Sya1003_ACrossProjectCycleWhoseEveryEdgeIsAllowedOnlyByDebtPassesInProfileModeAsync()
    {
        using ProfileWorkspaceFixture fixture = await CycleWithUnrelatedChangeAsync(CycleManifest(shippingToOrdersDebt: true, "debt"));

        _ = await CleanAsync(fixture);
    }

    // 0006 R-052: a cycle is recorded only through debt rules. A valid verdict on the member that holds the representative use accepts nothing.
    // No rule covers Orders -> Shipping, so both members of Order carry a failing SYA0001 finding (the change touches their lines); their real keys go into SYA1003 verdicts,
    // so whichever member holds the representative use (the last use walked) has a verdict that is Valid.
    [Fact]
    public async Task Sya1003_AValidVerdictOnTheMemberHoldingTheRepresentativeUseDoesNotAcceptTheCycleAsync()
    {
        using ProfileWorkspaceFixture fixture = await CycleAsync(CycleManifest(shippingToOrdersDebt: false, "none"));
        fixture.WriteRepositoryFile(
            "Orders/Order.cs",
            "namespace Acme.Orders\n{\n    public class Order\n    {\n        public Acme.Shipping.Label Label = new Acme.Shipping.Label(); // touched\n        public Acme.Shipping.Stamp Stamp = new Acme.Shipping.Stamp(); // touched\n    }\n}\n");

        (_, JsonNode firstReport) = await fixture.CheckChangedAsync(Token);

        List<JsonNode> uses = [.. Findings(firstReport, "failing").Where(f => Text(f, "ruleId") is "SYA0001" && f["symbol"] is not null)];
        Assert.True(uses.Count > 0, firstReport.ToJsonString());
        (string, string, string, string, string)[] entries =
        [
            .. uses.Select(f => Text(f, "symbol")).Distinct(StringComparer.Ordinal)
                .Select(symbol => ("SYA1003", symbol, Text(uses.First(f => Text(f, "symbol") == symbol), "bodyHash"), "recorded by hand", "2026-10-17")),
        ];
        Assert.Contains(entries, e => e.Item2 is "F:Acme.Orders.Order.Label");
        Assert.Contains(entries, e => e.Item2 is "F:Acme.Orders.Order.Stamp");
        await File.WriteAllTextAsync(Path.Combine(fixture.Workspace, "verdicts.yaml"), VerdictFixtures.Yaml(entries), Token);
        Directory.Delete(Path.Combine(fixture.Workspace, "reports"), recursive: true);

        (_, JsonNode report) = await fixture.CheckChangedAsync(1, Token);

        JsonNode cycle = Assert.Single(Findings(report, "failing"), f => Text(f, "ruleId") is "SYA1003");
        Assert.Null(cycle["symbol"]);
        Assert.Null(cycle["bodyHash"]);
        Assert.Null(report["accepted"]);
    }

    [Fact]
    public async Task Sya1003_TheSameFullyDebtCoveredCycleIsStillAFindingInFullModeAsync()
    {
        using ProfileWorkspaceFixture fixture = await CycleAsync(CycleManifest(shippingToOrdersDebt: true, "debt"));
        string sarifPath = Path.Combine(fixture.Workspace, "check.sarif");

        CommandRun run = await WorkspaceRunner.RunAsync(Token, "check", "--full", Path.Combine(fixture.Repository, "Fixture.slnx"), "-o", sarifPath);

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifReport sarif = await SarifReport.ReadAsync(sarifPath, Token);
        SarifResult cycle = Assert.Single(sarif.Of("SYA1003"));
        Assert.Contains("Acme.Orders", cycle.Message, StringComparison.Ordinal);
        Assert.Contains("Acme.Shipping", cycle.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckFull_TheSarifRulesListOnlyTheIdsOfItsFindingsNotSya0005Async()
    {
        using TempDirectory directory = new();
        string solution = CheckFixtures.ReferenceForLater(directory, CheckFixtures.AppDoesNotUseCore);

        CommandRun run = await WorkspaceRunner.RunAsync(Token, "check", "--full", solution);

        Assert.True(run.ExitCode is 1, run.Describe());
        using System.Text.Json.JsonDocument sarif = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(directory.Combine("artifacts", "sy11a-arch", "check.sarif"), Token));
        string[] ruleIds = [.. sarif.RootElement.GetProperty("runs")[0].GetProperty("tool").GetProperty("driver").GetProperty("rules").EnumerateArray().Select(rule => rule.GetProperty("id").GetString()!)];
        Assert.Equal(["SYA1001", "SYA1002"], ruleIds);
    }
}
