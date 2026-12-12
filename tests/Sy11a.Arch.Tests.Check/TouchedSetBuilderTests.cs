using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Arch.Cli;
using Sy11a.Arch.Pack;
using Sy11a.Gate;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The touched set of <c>pack</c> (0005 Shape item 6): the namespaces and the documentation ids a file declares, and the layers they map to.
/// </summary>
public sealed class TouchedSetBuilderTests
{
    private const string TwoBlocks =
        "namespace App.Shared { public class Money { public int Other() { return 1; } } }\n"
        + "namespace App.Legacy { public class Old { } }\n";

    private const string Symbol = "T:App.Domain.Orders.Order";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Build_AFileScopedNamespaceMapsToItsLayerAndTouchesTheTypeAndTheMethodAsync()
    {
        using TempDirectory directory = new();
        using AdhocWorkspace workspace = new();
        Solution solution = AddFiles(workspace, directory, ("Code.cs", PackFixture.Code));

        TouchedSet set = await BuildAsync(solution, directory, "Code.cs");

        TouchedFile file = Assert.Single(set.Files);
        Assert.Equal("Code.cs", file.RepoRelativePath);
        Assert.Equal(["App"], file.ProjectNames, StringComparer.Ordinal);
        Assert.Equal(["App.Domain.Orders"], file.Namespaces, StringComparer.Ordinal);
        Assert.Contains("T:App.Domain.Orders.Order", file.SymbolIds, StringComparer.Ordinal);
        Assert.Contains("M:App.Domain.Orders.Order.Validate(System.Int32)", file.SymbolIds, StringComparer.Ordinal);
        Assert.DoesNotContain(file.SymbolIds, id => id.StartsWith("N:", StringComparison.Ordinal));
        Assert.Equal(["Domain"], LayersOf(set), StringComparer.Ordinal);
    }

    [Fact]
    public async Task Build_AFileWithTwoBlockNamespacesTouchesBothLayersAsync()
    {
        using TempDirectory directory = new();
        using AdhocWorkspace workspace = new();
        Solution solution = AddFiles(workspace, directory, ("Other.cs", TwoBlocks));

        TouchedSet set = await BuildAsync(solution, directory, "Other.cs");

        TouchedFile file = Assert.Single(set.Files);
        Assert.Equal(["App.Legacy", "App.Shared"], file.Namespaces, StringComparer.Ordinal);
        Assert.Contains("T:App.Shared.Money", file.SymbolIds, StringComparer.Ordinal);
        Assert.Contains("M:App.Shared.Money.Other", file.SymbolIds, StringComparer.Ordinal);
        Assert.Contains("T:App.Legacy.Old", file.SymbolIds, StringComparer.Ordinal);
        Assert.Equal(["Legacy", "Shared"], LayersOf(set), StringComparer.Ordinal);
    }

    [Fact]
    public async Task Build_ANamespaceArgumentIsTouchedWithNoFileAsync()
    {
        using TempDirectory directory = new();
        using AdhocWorkspace workspace = new();
        Solution solution = AddFiles(workspace, directory, ("Code.cs", PackFixture.Code));

        TouchedSet set = await BuildAsync(solution, directory, "App.Domain.Handlers");

        Assert.Empty(set.Files);
        Assert.Equal("App.Domain.Handlers", Assert.Single(set.Namespaces).Namespace);
        Assert.Equal(["Domain"], LayersOf(set), StringComparer.Ordinal);
    }

    [Fact]
    public async Task Build_AFileCompiledByTwoProjectsListsBothProjectsAsync()
    {
        using TempDirectory directory = new();
        using AdhocWorkspace workspace = new();
        Solution solution = await AddSecondProjectAsync(AddFiles(workspace, directory, ("Code.cs", PackFixture.Code)));

        TouchedSet set = await BuildAsync(solution, directory, "Code.cs");

        TouchedFile file = Assert.Single(set.Files);
        Assert.Equal(["App", "App.Alt"], [.. file.ProjectNames.Order(StringComparer.Ordinal)], StringComparer.Ordinal);
    }

    [Fact]
    public async Task Build_AMetricDebtEntryMatchesEitherProjectOfASharedFileButNotAThirdAsync()
    {
        using TempDirectory directory = new();
        using AdhocWorkspace workspace = new();
        Solution solution = await AddSecondProjectAsync(AddFiles(workspace, directory, ("Code.cs", PackFixture.Code)));
        TouchedSet set = await BuildAsync(solution, directory, "Code.cs");

        ArchitectureManifest manifest = MetricDebtManifest();
        PackSection debt = DebtSectionBuilder.Build(set, manifest, new RuleEngine(manifest), profileMode: false);

        Assert.Equal(["metric/App.Alt/" + Symbol, "metric/App/" + Symbol], debt.Items.Select(item => item.Name), StringComparer.Ordinal);
    }

    [Fact]
    public void BuildDocumentIndex_FindsADocumentOutsideTheRepositoryRootByItsAbsolutePath()
    {
        using TempDirectory root = new();
        using TempDirectory outside = new();
        using AdhocWorkspace workspace = new();
        string outsidePath = Path.Combine(outside.Path, "Out.cs");
        Project project = workspace.AddProject("App", LanguageNames.CSharp);
        Solution solution = project.Solution.AddDocument(DocumentId.CreateNewId(project.Id), "Out.cs", SourceText.From("class Out { }"), filePath: outsidePath);

        Dictionary<string, List<Document>> index = TouchedSetBuilder.BuildDocumentIndex(solution, Token);

        Document found = Assert.Single(index[PathHelper.NormalizeAbsolute(outsidePath)]);
        Assert.Equal("Out.cs", found.Name, StringComparer.Ordinal);
        string relativeToTheRoot = Path.GetRelativePath(root.Path, outsidePath).Replace('\\', '/');
        Assert.StartsWith("../", relativeToTheRoot, StringComparison.Ordinal);
        Assert.Equal(PathHelper.NormalizeAbsolute(outsidePath), TouchedSetBuilder.IndexKey(relativeToTheRoot, root.Path), StringComparer.Ordinal);
    }

    private static ArchitectureManifest MetricDebtManifest() =>
        RulePassHarness.ParseManifest("version: 1\nrules: []\nmetric_debt:\n" + EntryFor("App") + EntryFor("App.Alt") + EntryFor("App.Third"));

    private static string EntryFor(string project)
        => "  - project: \"" + project + "\"\n    symbol: \"" + Symbol + "\"\n    cyclomatic_complexity: 31\n";

    private static async Task<Solution> AddSecondProjectAsync(Solution solution)
    {
        Document first = solution.Projects.Single().Documents.Single();
        ProjectId second = ProjectId.CreateNewId("App.Alt");
        solution = solution.AddProject(ProjectInfo.Create(
            second,
            VersionStamp.Create(),
            "App.Alt",
            "App.Alt",
            LanguageNames.CSharp,
            compilationOptions: first.Project.CompilationOptions,
            metadataReferences: first.Project.MetadataReferences));
        return solution.AddDocument(DocumentId.CreateNewId(second), "Code.cs", await first.GetTextAsync(Token), filePath: first.FilePath);
    }

    private static Solution AddFiles(AdhocWorkspace workspace, TempDirectory directory, params (string Name, string Text)[] files)
        => OnDiskDocuments.Add(workspace, directory, files);

    private static async Task<TouchedSet> BuildAsync(Solution solution, TempDirectory directory, string argument)
    {
        BuildOutcome outcome = await TouchedSetBuilder.BuildAsync(solution, directory.Path, directory.Path, [argument], Token);
        return Assert.IsType<BuildOutcome.Ok>(outcome).Set;
    }

    private static string[] LayersOf(TouchedSet set)
    {
        ArchitectureManifest manifest = RulePassHarness.ParseManifest(PackFixture.Manifest);
        DiagramModel model = DiagramModel.Build(manifest);
        return [.. set.AllNamespaces.Select(ns => model.ResolveLayerOrModule(ns)).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }
}
