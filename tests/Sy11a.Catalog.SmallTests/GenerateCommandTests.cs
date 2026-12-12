using System.CommandLine;
using Sy11a.Catalog.Cli;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Catalog.SmallTests;

[Collection(ProcessStateGroup.Name)]
public sealed class GenerateCommandTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    // The command's action as the CLI builds it: the repository root is the temp directory, the output option comes from the parse.
    // Stderr is captured for the run and given back with the exit code.
    private async Task<(int Exit, string Error)> InvokeAsync(string? outputPath)
    {
        Option<string?> output = new("--output", "-o");
        Command command = new("generate") { output };
        string[] arguments = outputPath is null ? [] : ["--output", outputPath];
        Func<ParseResult, CancellationToken, Task<int>> invoke = GenerateCommand.Invocation(output, _ => GitProbeResult.Toplevel(_temp.Path));
        TextWriter previous = Console.Error;
        await using StringWriter error = new();
        Console.SetError(error);
        try
        {
            int exit = await invoke(command.Parse(arguments), TestContext.Current.CancellationToken);
            return (exit, error.ToString());
        }
        finally
        {
            Console.SetError(previous);
        }
    }

    // The probe project is refused FIRST: with nothing in the repository (no probe project, no global config, no packaging
    // project) the first stderr line is the probe refusal, and neither the global config nor the version is ever complained about.
    [Fact]
    public async Task No_probe_project_is_the_first_stderr_line_and_exits_2Async()
    {
        (int exit, string errorText) = await InvokeAsync(_temp.Combine("out", "rules.json"));

        string probePath = Path.Combine(_temp.Path, "src", "Sy11a.Catalog", "Probe", "Probe.csproj");
        string[] lines = errorText.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, exit);
        Assert.Equal([$"Sy11a.Catalog: probe project not found at '{probePath}'."], lines);
        Assert.False(File.Exists(_temp.Combine("out", "rules.json")));
    }

    // The same order with a version complaint available too: the packaging project is unreadable and the global config is
    // missing, yet the probe refusal still comes first and alone. (The packaging project's broken csproj is never read
    // on this path — the probe refusal fires first — so no file is set up for it.)
    [Fact]
    public async Task No_probe_project_is_refused_before_the_global_config_and_the_versionAsync()
    {
        (int exit, string text) = await InvokeAsync(outputPath: null);

        Assert.Equal(2, exit);
        Assert.StartsWith("Sy11a.Catalog: probe project not found at '", text, StringComparison.Ordinal);
        Assert.DoesNotContain("global config", text, StringComparison.Ordinal);
        Assert.DoesNotContain("package version", text, StringComparison.Ordinal);
    }

    // With the probe project present, the next refusal is the global config's, before the version's.
    [Fact]
    public async Task A_missing_global_config_is_refused_after_the_probe_project_and_before_the_versionAsync()
    {
        _ = _temp.WriteFile("src/Sy11a.Catalog/Probe/Probe.csproj", "<Project />");

        (int exit, string errorText) = await InvokeAsync(outputPath: null);

        string globalConfig = Path.Combine(_temp.Path, "src", "Sy11a.Analyzers", "buildTransitive", "Sy11a.Analyzers.globalconfig");
        Assert.Equal(2, exit);
        Assert.Equal([$"Sy11a.Catalog: global config not found at '{globalConfig}'."], errorText.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
    }

    [Theory]
    [InlineData("<Project><PropertyGroup><TargetFramework>netstandard2.0</TargetFramework></PropertyGroup></Project>")]
    [InlineData("<Project><PropertyGroup><Version>  </Version></PropertyGroup></Project>")]
    [InlineData("<Project><not closed>")]
    public async Task Unreadable_sy11a_analyzers_version_exits_2Async(string packagingProject)
    {
        _ = _temp.WriteFile("src/Sy11a.Catalog/Probe/Probe.csproj", "<Project />");
        _ = _temp.WriteFile("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.globalconfig", "is_global = true" + Environment.NewLine);
        _ = _temp.WriteFile("src/Sy11a.Analyzers/Sy11a.Analyzers.csproj", packagingProject);

        (int exit, _) = await InvokeAsync(_temp.Combine("out", "rules.json"));

        Assert.Equal(2, exit);
        Assert.False(File.Exists(_temp.Combine("out", "rules.json")));
    }

    [Fact]
    public async Task Missing_sy11a_analyzers_project_exits_2Async()
    {
        _ = _temp.WriteFile("src/Sy11a.Catalog/Probe/Probe.csproj", "<Project />");
        _ = _temp.WriteFile("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.globalconfig", "is_global = true" + Environment.NewLine);

        (int exit, _) = await InvokeAsync(_temp.Combine("out", "rules.json"));

        Assert.Equal(2, exit);
    }
}
