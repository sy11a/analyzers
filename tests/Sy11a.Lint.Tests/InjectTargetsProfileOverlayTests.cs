using System.Diagnostics;
using System.Globalization;
using System.Xml.Linq;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The profile overlay and the real <c>sy11a.inject.targets</c> (#516): the targets add the overlay to the compiler's
/// config files only through the explicit <c>Sy11aInjectProfileGlobalConfig</c> property, which the gate passes when a profile
/// is named. A file that merely lies at the overlay's usual path next to the inject file is never loaded. A real MSBuild runs
/// the targets' <c>_Sy11aInjectFinal</c> against a probe project that stubs the two targets the generated props and the
/// policy targets supply.
/// </summary>
public sealed class InjectTargetsProfileOverlayTests : IDisposable
{
    private const string OverlayText = "is_global = true\nglobal_level = 150\ndotnet_diagnostic.IDE0008.severity = warning\n";

    private const string ConfigPrefix = "EDITORCONFIG=";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-inject-overlay-").FullName;

    public InjectTargetsProfileOverlayTests()
    {
        _ = Directory.CreateDirectory(OverlayDirectory);
        File.WriteAllText(OverlayFile, OverlayText);
        File.WriteAllText(InjectFile, "<Project />");
    }

    private string OverlayDirectory => Path.Combine(_root, "profile");

    private string OverlayFile => Path.Combine(OverlayDirectory, ProfileOverlayWriter.OverlayFileName);

    private string InjectFile => Path.Combine(_root, "sy11a.inject.props");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task WithNoProfileNamed_AnOverlayFilePlantedAtTheUsualPathIsNotLoadedAsync()
    {
        string[] loaded = await EditorConfigFilesAsync(profileGlobalConfig: null);

        Assert.Empty(loaded);
    }

    [Fact]
    public async Task WithTheOverlayNamedByTheProperty_ItIsLoadedAsync()
    {
        string[] loaded = await EditorConfigFilesAsync(profileGlobalConfig: OverlayFile);

        Assert.Equal([OverlayFile], loaded);
    }

    [Fact]
    public async Task WithThePropertyNamingAMissingFile_NothingIsLoadedAsync()
    {
        string[] loaded = await EditorConfigFilesAsync(profileGlobalConfig: Path.Combine(OverlayDirectory, "missing.globalconfig"));

        Assert.Empty(loaded);
    }

    // The gate passes the property empty when it names no profile; a global property beats the same name in the environment.
    [Fact]
    public async Task WithTheEmptyGlobalProperty_AnEnvironmentVariableNamingTheOverlayLoadsNothingAsync()
    {
        string[] loaded = await EditorConfigFilesAsync(profileGlobalConfig: string.Empty, environmentOverlay: OverlayFile);

        Assert.Empty(loaded);
    }

    // The escaped form the gate passes for a temp root that carries ';': MSBuild reads it back as one path, one item.
    [Fact]
    public async Task WithTheOverlayPathEscaped_ItLoadsAsOneItemAsync()
    {
        string odd = Path.Combine(_root, "a;b");
        _ = Directory.CreateDirectory(odd);
        string overlay = Path.Combine(odd, ProfileOverlayWriter.OverlayFileName);
        await File.WriteAllTextAsync(overlay, OverlayText, TestContext.Current.CancellationToken);

        string[] loaded = await EditorConfigFilesAsync(profileGlobalConfig: WorkspaceDefaults.EscapeBuildPropertyValue(overlay));

        Assert.Equal([overlay], loaded);
    }

    private async Task<string[]> EditorConfigFilesAsync(string? profileGlobalConfig, string? environmentOverlay = null)
    {
        string targets = Path.Combine(AppContext.BaseDirectory, "sy11a.inject.targets");
        Assert.True(File.Exists(targets), "the test output carries no sy11a.inject.targets: " + targets);
        string project = Path.Combine(_root, "probe.proj");
        await File.WriteAllTextAsync(project, ProbeProject(targets), TestContext.Current.CancellationToken);

        List<string> arguments = ["msbuild", project, "-target:Probe", "-nologo", "-verbosity:minimal", "-nodeReuse:false", "-p:Sy11aLintRunDir=" + _root];
        if (profileGlobalConfig is not null)
        {
            arguments.Add("-p:Sy11aInjectProfileGlobalConfig=" + profileGlobalConfig);
        }

        ProcessStartInfo startInfo = ChildProcess.DotnetStartInfo(_root, arguments);
        ChildProcess.SetDotnetEnvironment(startInfo, environment: null);
        if (environmentOverlay is not null)
        {
            startInfo.Environment["Sy11aInjectProfileGlobalConfig"] = environmentOverlay;
        }

        (int exitCode, string output, string errors) = await ChildProcess.RunToEndAsync(
            startInfo,
            "dotnet msbuild " + project,
            TierTimeout.CommandBound,
            TestContext.Current.CancellationToken);
        Assert.True(
            exitCode is 0,
            string.Create(CultureInfo.InvariantCulture, $"dotnet msbuild failed ({exitCode}):") + Environment.NewLine + output + Environment.NewLine + errors);

        string line = output.Split('\n')
            .Select(static raw => raw.TrimEnd('\r').TrimStart())
            .Single(static candidate => candidate.StartsWith(ConfigPrefix, StringComparison.Ordinal));
        return [.. line[ConfigPrefix.Length..].Split('|', StringSplitOptions.RemoveEmptyEntries)];
    }

    private string ProbeProject(string targets)
    {
        XElement project = new("Project",
            new XElement("PropertyGroup",
                new XElement("Language", "C#"),
                new XElement("Sy11aInjectFile", InjectFile)),
            new XElement("Target", new XAttribute("Name", "_Sy11aInjectSelectAnalyzers")),
            new XElement("Target", new XAttribute("Name", "Sy11aAddTestProjectsGlobalConfig")),
            new XElement("Import", new XAttribute("Project", targets)),
            new XElement("Target",
                new XAttribute("Name", "Probe"),
                new XAttribute("DependsOnTargets", "_Sy11aInjectFinal"),
                new XElement("Message", new XAttribute("Importance", "high"), new XAttribute("Text", ConfigPrefix + "@(EditorConfigFiles, '|')"))));
        return project.ToString();
    }
}
