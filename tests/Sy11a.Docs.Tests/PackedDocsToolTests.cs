using System.IO.Compression;
using System.Text.Json;
using Sy11a.Lint.Tests;

namespace Sy11a.Docs.Tests;

/// <summary>
/// The shipped package, not the build output: what <c>dotnet tool install Sy11a.Docs</c> puts on a consumer's machine (case 0009 slice 4).
/// </summary>
public sealed class PackedDocsToolTests(PackedTool tool) : IClassFixture<PackedTool>
{
    private const string ToolFolder = "tools/net11.0/any/";
    private const string SchemaFile = "sy11a-analyzers.schema.json";

    private static readonly string[] _requiredAssemblies = ["Sy11a.Docs.dll", "Sy11a.Gate.dll", "System.CommandLine.dll", "Markdig.dll"];

    [Fact]
    public void Nupkg_CarriesTheSettingsSchemaAtThePackageRootByteForByte()
    {
        using ZipArchive archive = ZipFile.OpenRead(tool.PackagePath);
        ZipArchiveEntry entry = Assert.Single(archive.Entries, e => string.Equals(e.FullName, SchemaFile, StringComparison.Ordinal));
        using MemoryStream packed = new();
        using (Stream stream = entry.Open())
        {
            stream.CopyTo(packed);
        }

        byte[] source = File.ReadAllBytes(Path.Combine(RepositoryRoot.Find(), "src", "Sy11a.Gate", "Settings", SchemaFile));

        Assert.Equal(source, packed.ToArray());
    }

    [Fact]
    public void Nupkg_CarriesTheAssembliesTheToolLoadsAtRunTime()
    {
        using ZipArchive archive = ZipFile.OpenRead(tool.PackagePath);
        string[] entries = [.. archive.Entries.Select(e => e.FullName)];

        Assert.All(_requiredAssemblies, required => Assert.Contains(ToolFolder + required, entries, StringComparer.Ordinal));
    }

    [Fact]
    public async Task InstalledTool_CheckFullOfACleanRepositoryExitsZeroAndWritesTheSarifAsync()
    {
        using GitFixture fixture = await GitFixture.CreateWithClaudePointerAsync();

        CommandRun run = await CommandRunner.RunAsync(tool.Executable, ["check", "--full"], fixture.Root, CommandRunner.NoEnvironment, TestContext.Current.CancellationToken);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.StartsWith("sy11a-docs: clean", run.Output, StringComparison.Ordinal);
        Assert.Equal(string.Empty, run.Error);
        string sarifPath = Path.Combine(fixture.Root, "artifacts", "sy11a-docs", "check.sarif");
        using JsonDocument sarif = JsonDocument.Parse(await File.ReadAllTextAsync(sarifPath, TestContext.Current.CancellationToken));
        Assert.Equal("sy11a-docs", DocsRun.DriverName(sarif));
    }

    [Fact]
    public async Task InstalledTool_CheckFullOutsideAGitRepositoryExitsTwoAsync()
    {
        using TempDirectory directory = new();

        CommandRun run = await CommandRunner.RunAsync(tool.Executable, ["check", "--full"], directory.Path, CommandRunner.NoEnvironment, TestContext.Current.CancellationToken);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-GIT", run.Error, StringComparison.Ordinal);
        // Issue #702: the root of the repository is unknown, so the installed tool writes no SARIF and creates nothing in the directory.
        Assert.EndsWith("sarif: none (the root of the repository is unknown)", run.Output.TrimEnd('\r', '\n'), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
    }

    [Fact]
    public async Task InstalledTool_ParsesMarkdownAndReportsABrokenImportOutsideCodeAsync()
    {
        // The import check reads the Markdown with Markdig: the installed tool must load it (a PrivateAssets="all" reference would not ship it).
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("AGENTS.md=# Agents\n\nSee `@in-code.md`.\n\n@missing.md\n");

        CommandRun run = await CommandRunner.RunAsync(tool.Executable, ["check", "--full"], fixture.Root, CommandRunner.NoEnvironment, TestContext.Current.CancellationToken);

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Contains("- `AGENTS.md`:5: @missing.md does not resolve to a tracked file", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("in-code.md", run.Output, StringComparison.Ordinal);
        Assert.Equal(string.Empty, run.Error);
    }

    // Program.Main is private, so the parse-error exit code is seen through the installed tool: System.CommandLine's default is 1.
    [Theory]
    [InlineData("bogus", "bogus")]
    [InlineData("two", "check", "--full", "one", "two")]
    public async Task InstalledTool_ACommandLineThatDoesNotParseExitsTwoNamingTheTokenOnStderrAsync(string token, params string[] arguments)
    {
        // In a repository, where a check that actually ran would exit 0: the exit 2 can only come from the parse errors.
        using GitFixture fixture = await GitFixture.CreateWithClaudePointerAsync();

        CommandRun run = await CommandRunner.RunAsync(tool.Executable, arguments, fixture.Root, CommandRunner.NoEnvironment, TestContext.Current.CancellationToken);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains(token, run.Error, StringComparison.Ordinal);
    }
}
