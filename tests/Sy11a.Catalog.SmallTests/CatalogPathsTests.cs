using Sy11a.Catalog.Cli;

namespace Sy11a.Catalog.SmallTests;

/// <summary>
/// The paths the catalog's commands share: a path made absolute against the repository root, and the probe project's
/// refusal (its words are the same for both commands that read it).
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class CatalogPathsTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void A_rooted_path_is_returned_as_it_is()
    {
        string rooted = Path.Combine(_temp.Path, "elsewhere", "..", "out.json");

        Assert.Equal(rooted, CatalogPaths.RootAgainstRepository(Path.Combine(_temp.Path, "repo"), rooted));
    }

    [Fact]
    public void A_relative_path_is_made_absolute_against_the_repository_root()
    {
        string root = Path.Combine(_temp.Path, "repo");

        Assert.Equal(
            Path.Combine(root, "catalog", "rules.json"),
            CatalogPaths.RootAgainstRepository(root, Path.Combine("catalog", "rules.json")));
    }

    [Fact]
    public void A_relative_path_with_dot_segments_is_normalised()
    {
        string root = Path.Combine(_temp.Path, "repo");

        Assert.Equal(
            Path.Combine(_temp.Path, "out.json"),
            CatalogPaths.RootAgainstRepository(root, Path.Combine("..", "out.json")));
        Assert.Equal(
            Path.Combine(root, "out.json"),
            CatalogPaths.RootAgainstRepository(root, Path.Combine(".", "a", "..", "out.json")));
    }

    [Fact]
    public async Task A_present_probe_project_is_accepted_and_nothing_is_writtenAsync()
    {
        _ = _temp.WriteFile("src/Sy11a.Catalog/Probe/Probe.csproj", "<Project />");
        (bool found, string text) = await RequireAsync(_temp.Path);

        Assert.True(found);
        Assert.Empty(text);
    }

    [Fact]
    public async Task A_missing_probe_project_is_refused_with_its_path_on_stderrAsync()
    {
        (bool found, string text) = await RequireAsync(_temp.Path);

        string probePath = Path.Combine(_temp.Path, "src", "Sy11a.Catalog", "Probe", "Probe.csproj");
        Assert.False(found);
        Assert.Equal($"Sy11a.Catalog: probe project not found at '{probePath}'." + Environment.NewLine, text);
    }

    private static async Task<(bool Found, string Text)> RequireAsync(string root)
    {
        TextWriter previous = Console.Error;
        await using StringWriter error = new();
        bool found;
        Console.SetError(error);
        try
        {
            found = await CatalogPaths.RequireProbeProjectAsync(root);
        }
        finally
        {
            Console.SetError(previous);
        }

        return (found, error.ToString());
    }
}
