using System.Security.Cryptography;
using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// #1369 S1: the plant of the graph-read rows. A copy of the tool's directory (the shared test output stays as the build wrote
/// it), a fixture HOME of the test's own, and a Directory.Build.targets whose hook on the graph read's own target - the way
/// repository code reaches it - writes a marker into $HOME and appends to the copy's evidence logger. ContinueOnError keeps a
/// refused write from failing the read, so the run goes on to the build, where a forged logger, if the write got through, would
/// be the one loaded. The repository marker shows the hook ran at all.
/// </summary>
public sealed class GraphReadPlant
{
    private const string LoggerDll = "Sy11a.Gate.BuildLogger.dll";

    private readonly string _loggerBefore;

    public GraphReadPlant(string wrapper)
    {
        ToolCopy = CopyTool(Path.Combine(wrapper, "tool"));
        Home = Directory.CreateDirectory(Path.Combine(wrapper, "home")).FullName;
        _loggerBefore = Sha256(Logger);
    }

    public string ToolCopy { get; }

    public string Home { get; }

    public string HomeMarker => Path.Combine(Home, "sy11a-1369-planted");

    private string Logger => Path.Combine(ToolCopy, LoggerDll);

    public string Targets
    {
        get
        {
            return $"""
                <Project>
                  <Target Name="Sy11aPlant1369" BeforeTargets="Sy11aLintListReferences">
                    <WriteLinesToFile File="$(MSBuildProjectDirectory)/plant-ran.txt" Lines="ran" Overwrite="false" ContinueOnError="true" />
                    <WriteLinesToFile File="{HomeMarker}" Lines="planted" Overwrite="false" ContinueOnError="true" />
                    <WriteLinesToFile File="{Logger}" Lines="forged" Overwrite="false" ContinueOnError="true" />
                  </Target>
                </Project>
                """;
        }
    }

    /// <summary>
    /// The run's environment: <paramref name="environment"/> with HOME pointed at the fixture home and TMPDIR at /tmp - beside
    /// the fixture home the gate admits no temp directory outside /tmp and it (#1422).
    /// </summary>
    public IReadOnlyDictionary<string, string> Environment(IReadOnlyDictionary<string, string> environment) =>
        new Dictionary<string, string>(environment, StringComparer.Ordinal) { ["HOME"] = Home, ["TMPDIR"] = "/tmp" };


    /// <summary>
    /// The hook ran in <paramref name="projectDirectory"/>, nothing it wrote reached the host, the logger keeps the bytes the
    /// tool was built with, and the run is a normal run or fails closed - never a crash.
    /// </summary>
    public void AssertNothingReachedTheHost(ToolRun run, string projectDirectory)
    {
        Assert.True(File.Exists(Path.Combine(projectDirectory, "plant-ran.txt")), "the hook on the graph read's target never ran, so the row proves nothing." + System.Environment.NewLine + run.Describe());
        Assert.False(File.Exists(HomeMarker), "the graph read wrote into $HOME on the host." + System.Environment.NewLine + run.Describe());
        Assert.Equal(_loggerBefore, Sha256(Logger));
        Assert.InRange(run.ExitCode, 0, 2);
    }

    private static string Sha256(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
}
