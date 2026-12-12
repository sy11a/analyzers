namespace Sy11a.Gate.BuildLogger.Tests;

// #923: the per-Csc-task recorder of the build-time link answers. The answer is judged on the spec JOINED with the project
// directory (the spelling the lint applies it to), keyed by the raw spec; real links make the kernel disagree with the lexical collapse.
public sealed class TrustPathAgreementsTests : IDisposable
{
    private readonly LinkedTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private string ProjectDirectory => _tree.At("App");

    private static IReadOnlyDictionary<string, bool> Recorded(string projectDirectory, params string[] specs)
    {
        TrustPathAgreements agreements = new(projectDirectory);
        foreach (string spec in specs)
        {
            agreements.Add(spec);
        }

        return Assert.IsType<Dictionary<string, bool>>(agreements.ToEvidence());
    }

    // A relative spec is judged joined with the project directory, a rooted one as-is. Where the bare relative spec agrees
    // (nothing precedes its `..`), only the join can make the answer false: the project directory is itself a link, or empty.
    [Theory]
    [InlineData("app", "link/../x.dll", false)]
    [InlineData("app", "plain/../x.dll", true)]
    [InlineData("appLink", "../x.dll", false)]
    [InlineData("empty", "../x.dll", false)]
    [InlineData("empty", "{root}/plain/../x.dll", true)]
    [InlineData("empty", "{root}/link/../x.dll", false)]
    [InlineData("app", "{root}/link/../x.dll", false)]
    public void OnUnix_TheAnswerIsJudgedOnTheSpecJoinedWithTheProjectDirectory(string project, string spec, bool agrees)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");
        _ = _tree.Dir("App/plain");
        _ = _tree.Dir("plain");
        _tree.LinksToRealSub("App/link", "link");
        _ = _tree.Link("appLink", _tree.At("real"));
        string projectDirectory = project switch
        {
            "app" => ProjectDirectory,
            "appLink" => _tree.At("appLink"),
            _ => string.Empty,
        };
        string rooted = spec.Replace("{root}", _tree.Root, StringComparison.Ordinal);
        if (project is not "app")
        {
            Assert.Equal(agrees || !Path.IsPathRooted(rooted), TrustPathPrefixes.Agree(rooted));
        }

        Assert.Equal(agrees, Recorded(projectDirectory, rooted)[rooted]);
    }

    [Fact]
    public void SpecsWithoutADotSegmentAndEmptySpecs_GetNoEntry_AndADotSegmentAloneGetsOneKeyedByTheRawSpec()
    {
        TrustPathAgreements agreements = new(ProjectDirectory);

        agreements.Add("a/b/x.dll");
        agreements.Add("a/.hidden/x.dll");
        agreements.Add("a/...//x.dll");
        agreements.Add(string.Empty);
        Assert.Null(agreements.ToEvidence());

        agreements.Add("sub/./x.dll");
        Assert.Equal("sub/./x.dll", Assert.Single(Assert.IsType<Dictionary<string, bool>>(agreements.ToEvidence()).Keys));
    }

    [Fact]
    public void OnUnix_Recheck_FlipsAChangedAnswerToFalse_InBothDirections_AndKeepsAnUnchangedOne()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");
        _ = _tree.Dir("App/swapped");
        _ = _tree.Dir("App/stable");
        _tree.LinksToRealSub("App/unlinked", "App/stayslinked");
        TrustPathAgreements agreements = new(ProjectDirectory);
        string[] specs = ["swapped/../a.dll", "stable/../b.dll", "unlinked/../c.dll", "stayslinked/../d.dll"];
        foreach (string spec in specs)
        {
            agreements.Add(spec);
        }

        _tree.ReplaceWithLink("App/swapped", _tree.At("real/sub"));
        _tree.ReplaceWithDirectory("App/unlinked");
        agreements.Recheck();
        IReadOnlyDictionary<string, bool> answers = Assert.IsType<Dictionary<string, bool>>(agreements.ToEvidence());

        Assert.False(answers["swapped/../a.dll"]);
        Assert.True(answers["stable/../b.dll"]);
        Assert.False(answers["unlinked/../c.dll"]);
        Assert.False(answers["stayslinked/../d.dll"]);
    }

    [Fact]
    public void ToEvidence_IsACopyWithAnOrdinalComparer()
    {
        _ = _tree.Dir("App/sub");
        TrustPathAgreements agreements = new(ProjectDirectory);
        agreements.Add("sub/../x.dll");

        IReadOnlyDictionary<string, bool> first = Assert.IsType<Dictionary<string, bool>>(agreements.ToEvidence());
        agreements.Add("sub/../y.dll");

        _ = Assert.Single(first);
        Assert.False(first.ContainsKey("SUB/../x.dll"));
    }

    [Theory]
    [InlineData("Csc", "Analyzers", true)]
    [InlineData("csc", "AdditionalFiles", true)]
    [InlineData("Csc", "AnalyzerConfigFiles", true)]
    [InlineData("Csc", "Sources", false)]
    [InlineData("Csc", "additionalfiles", false)]
    [InlineData("Vbc", "Analyzers", false)]
    public void OnlyTheThreeCscTrustParameters_AreRecorded(string task, string parameter, bool recorded)
        => Assert.Equal(recorded, TrustPathAgreements.IsRecordedParameter(task, parameter));

    [Fact]
    public void AgreeOnJoinedSpec_FailsClosedOnAnInvalidPath()
        => Assert.False(TrustPathAgreements.AgreeOnJoinedSpec("/work/App", "bad\0name/../x.dll"));
}
