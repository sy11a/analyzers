using Sy11a.Deps.Cli;
using Sy11a.Deps.Inputs;
using static Sy11a.Deps.Tests.CheckHarness;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The settings a refused run carries (issue #968): a run that refused after the settings of the head commit were read shows
/// the deviations it was refused under — the same section, the same lines, as the clean run of the same repository. A run that
/// refused before the settings were read — the command line, the directory, the settings file with a problem — carries none:
/// there were no deviations to show of a file that would not read.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class CheckRefusedSettingsTests
{
    private const string SettingsFileName = "sy11a-analyzers.json";

    // The header line of the one deviation the settings of the fixtures below carry, as the report shows it: the label and
    // the two values, escaped as Markdown.
    private const string SettingsLine = "- setting: tfm exclude projects \\[\\] → \\[tests/\\*\\*\\] (sy11a-analyzers.json)";

    // The props whose import chains to a file no directory above carries: the head read refuses it (SYV-TFM).
    private const string ChainProps = "<Project>\n<Import Project=\"$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))\" />\n</Project>";

    private const string ChainProblem = "sy11a-deps: SYV-TFM: a.csproj: the Import at Directory.Build.props:2 chains to Directory.Build.props, which no directory above carries";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Tf(string frameworks, string name = "TargetFramework")
        => $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <{name}>{frameworks}</{name}>\n  </PropertyGroup>\n</Project>\n";

    private static string Settings(params string[] globs)
        => "{\"schemaVersion\":1,\"deps\":{\"tfm\":{\"excludeProjects\":[" + string.Join(',', globs.Select(g => "\"" + g + "\"")) + "]}}}";

    // The deviation lines of a run's report: the settings section of its stdout.
    private static string[] SettingLines(DepsRun run)
    {
        return
        [
            .. run.Output
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(line => line.StartsWith("- setting:", StringComparison.Ordinal)),
        ];
    }

    // The last line of stdout, without its line break.
    private static string LastLine(string output)
        => output.TrimEnd('\r', '\n').Split('\n')[^1].TrimEnd('\r');

    // The two heads of one repository: the head whose props refuse the read and the head of the same repository without the
    // props, whose run succeeds under the same settings.
    private static async Task<(string Refused, string Clean)> HeadsOfAsync(TempRepository repository)
    {
        string refused = await RepositoryFiles.HeadAsync(repository, Token);
        File.Delete(Path.Combine(repository.WorkDirectory, "Directory.Build.props"));
        await RepositoryFiles.CommitAsync(repository, "the props are gone", Token);
        return (refused, await RepositoryFiles.HeadAsync(repository, Token));
    }

    // ---- the head read refuses, the settings were read

    [Fact]
    public async Task A_refused_run_under_non_default_settings_shows_the_deviations_a_clean_run_showsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFileName, Settings("tests/**")),
            ("Directory.Build.props", ChainProps),
            ("a.csproj", Tf("net10.0")));
        (string refusedHead, string cleanHead) = await HeadsOfAsync(repository);

        DepsRun refused = await InProcessDeps.RunAsync(FullCheck(repository, "--head", refusedHead), Token);
        CheckSarif refusedSarif = Sarif(repository);

        DepsRun clean = await InProcessDeps.RunAsync(FullCheck(repository, "--head", cleanHead), Token);
        CheckSarif cleanSarif = Sarif(repository);

        Assert.True(refused.ExitCode is 2, refused.Describe());
        Assert.Equal([ChainProblem], ErrorLines(refused));
        Assert.True(clean.ExitCode is 0, clean.Describe());

        // The section of the refusal is the section of the clean run of the same repository: the same settings, the same lines.
        Assert.Equal(cleanSarif.Settings, refusedSarif.Settings);
        Assert.Equal(SettingLines(clean), SettingLines(refused));
        Assert.Equal(new SarifSetting("deps.tfm.excludeProjects", "[]", "[tests/**]"), Assert.Single(refusedSarif.Settings));
        Assert.Equal([SettingsLine], SettingLines(refused));
    }

    [Fact]
    public async Task The_same_refusal_under_default_settings_shows_no_deviationAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", ChainProps),
            ("a.csproj", Tf("net10.0")));
        (string refusedHead, string cleanHead) = await HeadsOfAsync(repository);

        DepsRun refused = await InProcessDeps.RunAsync(FullCheck(repository, "--head", refusedHead), Token);
        CheckSarif refusedSarif = Sarif(repository);

        DepsRun clean = await InProcessDeps.RunAsync(FullCheck(repository, "--head", cleanHead), Token);
        CheckSarif cleanSarif = Sarif(repository);

        Assert.True(refused.ExitCode is 2, refused.Describe());
        Assert.Equal([ChainProblem], ErrorLines(refused));
        Assert.True(clean.ExitCode is 0, clean.Describe());

        // No file means no deviations: the refusal lists none, and its section is the section of the clean run, which lists
        // none either.
        Assert.Contains("\"sy11a.settings\"", refusedSarif.Text, StringComparison.Ordinal);
        Assert.Empty(refusedSarif.Settings);
        Assert.Empty(SettingLines(refused));
        Assert.Empty(cleanSarif.Settings);
        Assert.Empty(SettingLines(clean));
        Assert.Equal(cleanSarif.Settings, refusedSarif.Settings);
    }

    // ---- the settings file itself has a problem

    [Fact]
    public async Task A_settings_file_with_a_problem_exits_2_with_no_settings_sectionAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFileName, "{ not json"),
            ("a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SY-SETTINGS: $: The settings file is not valid JSON at line 1, position 3."],
            ErrorLines(run));
        CheckSarif sarif = Sarif(repository);
        Assert.Empty(sarif.Settings);
        Assert.Empty(SettingLines(run));

        // There are no deviations to show of a file that would not read: the section is not in the report at all.
        Assert.DoesNotContain("sy11a.settings", sarif.Text, StringComparison.Ordinal);
    }

    // ---- the moniker of a project is not a legal one

    [Fact]
    public async Task An_illegal_moniker_under_non_default_settings_shows_the_deviationsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFileName, Settings("tests/**")),
            ("a.csproj", Tf("foo1.0;netstandard2.0;net48", "TargetFrameworks")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SYV-TFM: a.csproj: 'foo1.0' at a.csproj:3 is not a legal target framework moniker"],
            ErrorLines(run));
        CheckSarif sarif = Sarif(repository);
        Assert.Equal(new SarifSetting("deps.tfm.excludeProjects", "[]", "[tests/**]"), Assert.Single(sarif.Settings));
        Assert.Equal([SettingsLine], SettingLines(run));
    }

    // ---- the mirror is not there

    [Fact]
    public async Task A_mirror_refusal_under_non_default_settings_shows_the_deviationsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFileName, Settings("tests/**")),
            ("a.csproj", Tf("net10.0")));

        // The mirror directory is not there at all: the run refuses before it reads a rule.
        DepsRun run = await InProcessDeps.RunAsync(
            repository.WorkDirectory,
            new FixedTimeProvider(Clock),
            MirrorFixtures.ReadOnly(MirrorDirectory(repository)),
            PlatformFixtures.AtLatestSeam(),
            Token,
            "check",
            "--full");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            [
                "sy11a-deps: SYV-MIRROR: dotnet-releases-index: missing",
                "sy11a-deps: SYV-MIRROR: cisa-kev: missing",
            ],
            ErrorLines(run));
        CheckSarif sarif = Sarif(repository);
        Assert.Equal(new SarifSetting("deps.tfm.excludeProjects", "[]", "[tests/**]"), Assert.Single(sarif.Settings));
        Assert.Equal([SettingsLine], SettingLines(run));
    }

    // ---- the platform cannot be read

    [Fact]
    public async Task A_host_refusal_under_non_default_settings_shows_the_deviationsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFileName, Settings("tests/**")),
            ("a.csproj", Tf("net10.0")));
        MirrorFixtures.Seed(MirrorDirectory(repository), Clock);
        HostOptions seam = PlatformFixtures.Seam(
            () => throw new PlatformUnreadableException("'/x/dotnet --list-runtimes' answered nothing"));

        DepsRun run = await InProcessDeps.RunAsync(
            repository.WorkDirectory,
            new FixedTimeProvider(Clock),
            MirrorFixtures.ReadOnly(MirrorDirectory(repository)),
            seam,
            Token,
            "check",
            "--full");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SYV-HOST: '/x/dotnet --list-runtimes' answered nothing"],
            ErrorLines(run));
        CheckSarif sarif = Sarif(repository);
        Assert.Equal(new SarifSetting("deps.tfm.excludeProjects", "[]", "[tests/**]"), Assert.Single(sarif.Settings));
        Assert.Equal([SettingsLine], SettingLines(run));
    }

    // ---- the run refused before it read any settings

    [Fact]
    public async Task A_usage_failure_shows_no_settings_sectionAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFileName, Settings("tests/**")),
            ("a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(
            repository.WorkDirectory,
            new FixedTimeProvider(Clock),
            MirrorFixtures.ReadOnly(MirrorDirectory(repository)),
            PlatformFixtures.AtLatestSeam(),
            Token,
            "check");

        Assert.True(run.ExitCode is 2, run.Describe());
        SarifDocument document = SarifDocument.Read(repository.DefaultSarif);
        Assert.Equal(["SYV-USAGE"], document.ProblemIds);
        Assert.Equal(["exactly one of --full or --affected is required"], document.ProblemMessages);
        Assert.Contains("SYV-USAGE: exactly one of --full or --affected is required", run.Output, StringComparison.Ordinal);
        CheckSarif sarif = Sarif(repository);
        Assert.Empty(sarif.Settings);
        Assert.Empty(SettingLines(run));
        Assert.DoesNotContain("sy11a.settings", sarif.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_outside_a_work_tree_shows_no_settings_sectionAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await InProcessDeps.RunAsync(
            directory.WorkDirectory,
            new FixedTimeProvider(Clock),
            MirrorFixtures.ReadOnly(Path.Combine(directory.SideDirectory, "mirror")),
            PlatformFixtures.AtLatestSeam(),
            Token,
            "check",
            "--full");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYV-NOREPO: not a git work tree: ", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("sy11a.settings", run.Output, StringComparison.Ordinal);
        Assert.Empty(SettingLines(run));
        Assert.False(File.Exists(directory.DefaultSarif), run.Describe());
        Assert.Equal("sarif: none (the root of the repository is unknown)", LastLine(run.Output));
    }

    // ---- the `host` command has no settings of its own

    [Fact]
    public async Task The_host_command_refusal_carries_no_settingsAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        // The mirror is not there: the command refuses before it reads a rule.
        DepsRun run = await InProcessDeps.RunAsync(
            directory.WorkDirectory,
            new FixedTimeProvider(Clock),
            MirrorFixtures.ReadOnly(MirrorDirectory(directory)),
            PlatformFixtures.AtLatestSeam(),
            Token,
            "host");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            [
                "sy11a-deps: SYV-MIRROR: dotnet-releases-index: missing",
                "sy11a-deps: SYV-MIRROR: cisa-kev: missing",
            ],
            ErrorLines(run));
        CheckSarif sarif = CheckSarif.Read(Path.Combine(directory.WorkDirectory, "artifacts", "sy11a-deps", "host.sarif"));
        Assert.Empty(sarif.Settings);
        Assert.Empty(SettingLines(run));
        Assert.DoesNotContain("sy11a.settings", sarif.Text, StringComparison.Ordinal);
    }
}
