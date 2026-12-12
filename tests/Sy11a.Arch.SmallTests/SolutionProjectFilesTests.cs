using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The project files a load entry names (#1369 S2b, <see cref="SolutionProjectFiles"/>), read with no MSBuild by the parent for
/// the completeness check and by the load child for its SDK query: a project file names itself; a .slnx and a .slnf list their
/// code projects (C#, VB, F#) as full paths, a '\' in a listed path read as a separator; and a solution or filter that cannot
/// be read is SY-LOAD.
/// </summary>
public sealed class SolutionProjectFilesTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AProjectFile_NamesItselfAsAFullPathAsync()
    {
        string project = _temp.Combine("App", "App.csproj");

        IReadOnlyList<string> listed = await SolutionProjectFiles.ListAsync(project, Token);

        Assert.Equal([project], listed);
    }

    [Fact]
    public async Task ASolution_ListsItsCodeProjectsOnlyAsync()
    {
        string solution = _temp.WriteFile(
            "repo/All.slnx",
            "<Solution>\n  <Project Path=\"App/App.csproj\" />\n  <Project Path=\"Vb/Vb.vbproj\" />\n  <Project Path=\"Fs/Fs.fsproj\" />\n  <Project Path=\"Shared/Shared.shproj\" />\n  <Project Path=\"Db/Db.sqlproj\" />\n</Solution>\n");

        IReadOnlyList<string> listed = await SolutionProjectFiles.ListAsync(solution, Token);

        Assert.Equal(
            [_temp.Combine("repo", "App", "App.csproj"), _temp.Combine("repo", "Fs", "Fs.fsproj"), _temp.Combine("repo", "Vb", "Vb.vbproj")],
            listed.Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
    }

    // A filter's projects are relative to the solution it filters, with '\' as their separator on every platform.
    [Fact]
    public async Task ASolutionFilter_ListsItsCodeProjectsRelativeToTheSolutionAsync()
    {
        _ = _temp.WriteFile("repo/src/All.slnx", "<Solution>\n  <Project Path=\"App/App.csproj\" />\n  <Project Path=\"Core/Core.csproj\" />\n</Solution>\n");
        string filter = _temp.WriteFile("repo/Some.slnf", "{ \"solution\": { \"path\": \"src/All.slnx\", \"projects\": [ \"Core\\\\Core.csproj\", \"Docs\\\\Docs.shproj\" ] } }\n");

        IReadOnlyList<string> listed = await SolutionProjectFiles.ListAsync(filter, Token);

        Assert.Equal([_temp.Combine("repo", "src", "Core", "Core.csproj")], listed);
    }

    // The filter's own `solution.path` is written with '\' too (`sub\All.slnx`, as `dotnet` and Visual Studio write it): the
    // projects resolve against that solution's directory, not the filter's.
    [Fact]
    public async Task AFilterWhoseSolutionPathUsesBackslashes_ResolvesAgainstThatSolutionsDirectoryAsync()
    {
        _ = _temp.WriteFile("repo/sub/All.slnx", "<Solution>\n  <Project Path=\"Core/Core.csproj\" />\n</Solution>\n");
        string filter = _temp.WriteFile("repo/Some.slnf", "{ \"solution\": { \"path\": \"sub\\\\All.slnx\", \"projects\": [ \"Core\\\\Core.csproj\" ] } }\n");

        IReadOnlyList<string> listed = await SolutionProjectFiles.ListAsync(filter, Token);

        Assert.Equal([_temp.Combine("repo", "sub", "Core", "Core.csproj")], listed);
    }

    [Theory]
    [InlineData("Broken.sln", "this is not a solution file\n")]
    [InlineData("Broken.slnx", "<Solution>\n  <Project />\n</Solution>\n")]
    public async Task ASolutionThatCannotBeParsed_IsSyLoadAsync(string name, string content)
    {
        string solution = _temp.WriteFile("repo/" + name, content);

        LoadResultRefusedException refused = await Assert.ThrowsAsync<LoadResultRefusedException>(async () => await SolutionProjectFiles.ListAsync(solution, Token));

        Assert.Equal(LoadOutcome.LoadRuleId, refused.RuleId);
        Assert.StartsWith($"could not read the solution {solution}: ", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{ \"projects\": [] }")]
    [InlineData("{ \"solution\": { \"path\": \"All.slnx\" } }")]
    [InlineData("{ \"solution\": { \"path\": \"All.slnx\", \"projects\": 3 } }")]
    public async Task AFilterThatCannotBeRead_IsSyLoadAsync(string json)
    {
        string filter = _temp.WriteFile("repo/Some.slnf", json);

        LoadResultRefusedException refused = await Assert.ThrowsAsync<LoadResultRefusedException>(async () => await SolutionProjectFiles.ListAsync(filter, Token));

        Assert.Equal(LoadOutcome.LoadRuleId, refused.RuleId);
        Assert.StartsWith($"could not read the solution filter {filter}: ", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMissingFilter_IsSyLoadAsync()
    {
        string filter = _temp.Combine("repo", "Gone.slnf");

        LoadResultRefusedException refused = await Assert.ThrowsAsync<LoadResultRefusedException>(async () => await SolutionProjectFiles.ListAsync(filter, Token));

        Assert.StartsWith($"could not read the solution filter {filter}: ", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFilterPastTheBound_IsSyLoadBeforeItIsReadAsync()
    {
        string filter = _temp.WriteFile("repo/Big.slnf", "{ \"solution\": { \"path\": \"All.slnx\", \"projects\": [] } }" + new string(' ', 4 * 1024 * 1024));

        LoadResultRefusedException refused = await Assert.ThrowsAsync<LoadResultRefusedException>(async () => await SolutionProjectFiles.ListAsync(filter, Token));

        Assert.Equal(LoadOutcome.LoadRuleId, refused.RuleId);
        Assert.Equal($"the solution filter {filter} is larger than 4194304 bytes", refused.Message);
    }
}
