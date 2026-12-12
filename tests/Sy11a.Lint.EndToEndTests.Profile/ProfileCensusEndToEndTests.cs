using System.Text.Json.Nodes;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// Runs the real <c>sy11a-lint check --census --workspace</c> (R-030) against the shared git repository (App -> Lib), reset
/// between tests. App/Legacy.cs has three CA1822 findings; App and Lib build for net11.0. The tests that read a census of the
/// unchanged tree share one pair of runs (<see cref="ScenarioRuns"/>).
/// </summary>
public sealed class ProfileCensusEndToEndTests : IClassFixture<ProfileRepoFixture>, IAsyncLifetime
{
    // CA1822 x3 in App/Legacy.cs (First, Second, Third); MA0182 x1 (Legacy is an internal type nothing uses); Lib and App
    // are unremarkable. Both projects compile with the net11.0 default language version, C# 15.0. The repository holds
    // three C# files (Legacy.cs, Runner.cs, Calculator.cs), all file-scoped namespaces; Legacy has three block-bodied
    // methods, Runner.Run and Calculator.Add are expression-bodied; no braces, fields, `this.` or `var` sites. Three
    // plain usings (Runner: System, Fixture.Core; Calculator: System) sit above the namespace, but both files also carry
    // [assembly: CLSCompliant(false)] beside it, so the counter (like IDE0065) gives no site: using-placement is 0 / 0.
    // accessibility-modifiers: Legacy is `internal sealed class` at top level (one explicit site); its three `internal`
    // methods are not the nested default (private), and the two `public static` classes are not the top-level default,
    // so there are no other sites and no implicit one.
    // The `int` keyword appears seven times (Legacy 3, Runner 1, Calculator 3), no framework type names.
    private const string GoldenCensus = """
        {
          "rules": [
            {
              "ruleId": "CA1822",
              "findings": 3,
              "files": 1
            },
            {
              "ruleId": "MA0182",
              "findings": 1,
              "files": 1
            }
          ],
          "projects": [
            {
              "name": "App",
              "targetFramework": "",
              "languageVersion": "15.0"
            },
            {
              "name": "Lib",
              "targetFramework": "",
              "languageVersion": "15.0"
            }
          ],
          "cSharpFiles": 3,
          "variants": [
            {
              "family": "accessibility-modifiers",
              "ruleIds": [
                "IDE0040",
                "RCS1018"
              ],
              "counts": [
                {
                  "variant": "explicit",
                  "sites": 1
                },
                {
                  "variant": "implicit",
                  "sites": 0
                }
              ]
            },
            {
              "family": "braces",
              "ruleIds": [
                "IDE0011",
                "RCS1002",
                "RCS1002FadeOut",
                "RCS1004",
                "RCS1004FadeOut"
              ],
              "counts": [
                {
                  "variant": "always",
                  "sites": 0
                },
                {
                  "variant": "omitted",
                  "sites": 0
                }
              ]
            },
            {
              "family": "expression-bodies",
              "ruleIds": [
                "RCS1016"
              ],
              "counts": [
                {
                  "variant": "block",
                  "sites": 3
                },
                {
                  "variant": "expression",
                  "sites": 2
                }
              ]
            },
            {
              "family": "field-prefix",
              "ruleIds": [
                "IDE1006"
              ],
              "counts": [
                {
                  "variant": "none",
                  "sites": 0
                },
                {
                  "variant": "underscore",
                  "sites": 0
                }
              ]
            },
            {
              "family": "namespace-style",
              "ruleIds": [
                "IDE0161"
              ],
              "counts": [
                {
                  "variant": "block-scoped",
                  "sites": 0
                },
                {
                  "variant": "file-scoped",
                  "sites": 3
                }
              ]
            },
            {
              "family": "predefined-types",
              "ruleIds": [
                "RCS1013"
              ],
              "counts": [
                {
                  "variant": "framework",
                  "sites": 0
                },
                {
                  "variant": "predefined",
                  "sites": 7
                }
              ]
            },
            {
              "family": "this-qualification",
              "ruleIds": [],
              "counts": [
                {
                  "variant": "none",
                  "sites": 0
                },
                {
                  "variant": "this",
                  "sites": 0
                }
              ]
            },
            {
              "family": "using-placement",
              "ruleIds": [
                "IDE0065"
              ],
              "counts": [
                {
                  "variant": "inside-namespace",
                  "sites": 0
                },
                {
                  "variant": "outside-namespace",
                  "sites": 0
                }
              ]
            },
            {
              "family": "var-vs-explicit",
              "ruleIds": [
                "IDE0007",
                "IDE0008"
              ],
              "counts": [
                {
                  "variant": "explicit",
                  "sites": 0
                },
                {
                  "variant": "var",
                  "sites": 0
                }
              ]
            }
          ]
        }
        """;

    // A profile id that is valid in gate.json but published on no feed.
    private const string UnloadableProfileId = "Sy11a.Tests.NoSuchProfile";

    private const string UnloadableProfileVersion = "1.0.0";

    private const string CensusTwice = "census twice on the reset tree";

    private readonly ProfileRepoFixture _repo;

    public ProfileCensusEndToEndTests(ProfileRepoFixture repo)
        => _repo = repo;

    public async ValueTask InitializeAsync()
    {
        await _repo.ResetAsync();
        DeleteCensusDirectory();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Census_WritesTheDaysFileWithGoldenCountsAndProjectRowsAsync()
    {
        CensusSnapshot run = (await _repo.Runs.GetAsync(CensusTwice, TwoCensusRunsScenario())).First;

        run.Run.AssertExit(0);
        string file = Assert.Single(run.Files);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}\.json$", Path.GetFileName(file));
        // #1229: the success line names the command line that ran the census and the day's file.
        Assert.Contains("sy11a-lint check --census: " + file, StdoutLines(run.Run), StringComparer.Ordinal);
        string text = run.Text(file);
        Assert.Equal(GoldenCensus, text, StringComparer.Ordinal);
        JsonNode census = JsonNode.Parse(text)!;

        JsonNode ca1822 = Assert.Single(census["rules"]!.AsArray(), r => (string)r!["ruleId"]! is "CA1822")!;
        Assert.Equal((3, 1), ((int)ca1822["findings"]!, (int)ca1822["files"]!));
        string[] ids = [.. census["rules"]!.AsArray().Select(r => (string)r!["ruleId"]!)];
        Assert.Equal(ids.Order(StringComparer.Ordinal), ids, StringComparer.Ordinal);
        Assert.Equal(ids.Distinct(StringComparer.Ordinal), ids, StringComparer.Ordinal);
        Assert.All(census["rules"]!.AsArray(), r => Assert.True((int)r!["files"]! >= 1 && (int)r["findings"]! >= (int)r["files"]!));
    }

    [Fact]
    public async Task Census_AlsoWritesTheDraftProfileFolder_WithAHeaderNamingTheCensusFileTheCommitAndTheEngineAsync()
    {
        CensusTwiceOutcome outcome = await _repo.Runs.GetAsync(CensusTwice, TwoCensusRunsScenario());
        CensusSnapshot run = outcome.First;

        run.Run.AssertExit(0);
        string censusFile = Assert.Single(run.Files);
        string draftDirectory = Assert.Single(run.Directories);
        Assert.Equal(Path.GetFileNameWithoutExtension(censusFile) + "-profile", Path.GetFileName(draftDirectory));
        Assert.Contains("sy11a-lint check --census: draft profile: " + draftDirectory, StdoutLines(run.Run), StringComparer.Ordinal);
        Assert.Equal(["profile.globalconfig", "sy11a-profile.json"], run.FilesIn(draftDirectory).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal), StringComparer.Ordinal);
        string head = outcome.Head;
        string engine = WorkspaceEngine.VersionOf(typeof(InjectPackages).Assembly);

        string draft = run.Text(Path.Combine(draftDirectory, "profile.globalconfig"));

        string[] lines = draft.Split('\n');
        Assert.Equal("# census: " + Path.GetFileName(censusFile), lines[1]);
        Assert.Equal("# commit: " + head, lines[2]);
        Assert.Equal("# engine: " + engine, lines[3]);
        JsonNode sidecar = JsonNode.Parse(run.Text(Path.Combine(draftDirectory, "sy11a-profile.json")))!;
        Assert.Equal(1, (int)sidecar["schemaVersion"]!);
        Assert.Equal(engine, (string)sidecar["policyVersion"]!);
        // The fixture: namespace-style is 100% file-scoped, which is the house policy, so the draft writes no option for
        // it; expression-bodies is 3 block to 2 expression (60%, below the line), so its rule is turned off with the
        // shares in the reason.
        // using-placement is 100% outside-namespace, also the house value, so it writes no option either.
        // predefined-types is 100% keywords, which is also the house policy, so it writes nothing.
        Assert.DoesNotContain("csharp_style_namespace_declarations", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("csharp_using_directive_placement", draft, StringComparison.Ordinal);
        // accessibility-modifiers is 1 explicit to 0 implicit: explicit wins, the house value is the implicit one
        // (for_non_interface_members), so the draft writes the winning variant's option.
        Assert.Contains("dotnet_style_require_accessibility_modifiers = always", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("roslynator_accessibility_modifiers", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("predefined", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("RCS1013", draft, StringComparison.Ordinal);
        Assert.Contains("# expression-bodies: block 60%, expression 40%\ndotnet_diagnostic.RCS1016.severity = none\n", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("is_global", draft, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Census_TwoRunsOnTheSameTree_WriteByteIdenticalDraftsAsync()
    {
        (CensusSnapshot first, CensusSnapshot second, _, _) = await _repo.Runs.GetAsync(CensusTwice, TwoCensusRunsScenario());
        first.Run.AssertExit(0);
        string draftPath = Path.Combine(Assert.Single(first.Directories), "profile.globalconfig");
        byte[] firstDraft = first.Bytes(draftPath);
        Assert.NotEmpty(firstDraft);

        second.Run.AssertExit(0);

        Assert.Equal(draftPath, Path.Combine(Assert.Single(second.Directories), "profile.globalconfig"));
        Assert.Equal(firstDraft, second.Bytes(draftPath));
    }

    [Fact]
    public async Task Census_SingleTargetProjectRows_CarryEmptyTargetFrameworkAsync()
    {
        // K1 keeps "" = the project's only framework; follow-up in issue #494 item 6.
        CensusSnapshot run = (await _repo.Runs.GetAsync(CensusTwice, TwoCensusRunsScenario())).First;
        run.Run.AssertExit(0);

        JsonNode census = JsonNode.Parse(run.Text(Assert.Single(run.Files)))!;
        Assert.Equal(
            ["App||15.0", "Lib||15.0"],
            census["projects"]!.AsArray().Select(p => $"{(string)p!["name"]!}|{(string)p["targetFramework"]!}|{(string)p["languageVersion"]!}"),
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task Census_SecondRunTheSameDay_IsByteIdenticalAsync()
    {
        (CensusSnapshot first, CensusSnapshot second, _, _) = await _repo.Runs.GetAsync(CensusTwice, TwoCensusRunsScenario());
        first.Run.AssertExit(0);
        string file = Assert.Single(first.Files);
        byte[] firstCensus = first.Bytes(file);

        second.Run.AssertExit(0);

        Assert.Equal(file, Assert.Single(second.Files));
        Assert.Equal(firstCensus, second.Bytes(file));
    }

    // review 2026-10-19 (0006 step 4 S3l): the census measures the bare policy and never restores, guards or
    // reads the profile; only `check` loads it. The profile here passes the gate.json validation but can never be loaded:
    // no such package is on the sy11a feed, so its restore fails (SY-PACKAGES), and any run that reaches the profile step
    // stops there with exit 2 and writes no census. The `check` on the same workspace shows that step is reached and
    // fatal; the census, which exits 0 with the bytes of the bare-policy census, never reached it. The bare census is the
    // class's shared first run on the same reset tree.
    [Fact]
    public async Task Census_GateJsonNamingAnUnloadableProfile_IsByteIdenticalToTheBareCensusAndOnlyCheckRestoresItAsync()
    {
        CensusSnapshot bareRun = (await _repo.Runs.GetAsync(CensusTwice, TwoCensusRunsScenario())).First;
        bareRun.Run.AssertExit(0);
        byte[] bare = bareRun.Bytes(Assert.Single(bareRun.Files));
        DeleteCensusDirectory();
        _repo.WriteGateJson(gate => gate["profile"] = new JsonObject { ["id"] = UnloadableProfileId, ["version"] = UnloadableProfileVersion });

        ToolRun census = await ToolHarness.RunAsync(["check", "--census", "--workspace", _repo.Workspace], _repo.ToolEnvironment());

        census.AssertExit(0);
        Assert.DoesNotContain(UnloadableProfileId, census.Stdout + census.Stderr, StringComparison.Ordinal);
        string file = Assert.Single(Directory.GetFiles(_repo.CensusDirectory));
        Assert.Equal(bare, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
        Assert.Equal(GoldenCensus, await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken), StringComparer.Ordinal);

        ProfileRun check = await _repo.CheckAsync();

        check.AssertErrorWithProblem("SY-PACKAGES", UnloadableProfileId + " " + UnloadableProfileVersion + ": ");
    }

    [Fact]
    public async Task Census_FileHoldsNoPathMessageSymbolOrSourceAsync()
    {
        CensusSnapshot run = (await _repo.Runs.GetAsync(CensusTwice, TwoCensusRunsScenario())).First;
        run.Run.AssertExit(0);
        string text = run.Text(Assert.Single(run.Files));

        // Path separators, the source extension, and the repository's and the workspace's paths.
        foreach (string path in new[] { "/", "\\", ".cs", _repo.Root, _repo.Workspace })
        {
            Assert.DoesNotContain(path, text, StringComparison.Ordinal);
        }

        // Symbol, type and namespace names from the fixture sources.
        // ("namespace" is not listed: the variant family id `namespace-style` is part of the census by design.)
        foreach (string symbol in new[] { "Legacy", "First", "Second", "Third", "Runner", "Calculator", "Fixture", "Add", "return", "class" })
        {
            Assert.DoesNotContain(symbol, text, StringComparison.Ordinal);
        }

        // Finding message text (CA1822: "Member 'X' does not access instance data and can be marked as static").
        foreach (string message in new[] { "Member", "instance", "marked", "static", "does not" })
        {
            Assert.DoesNotContain(message, text, StringComparison.Ordinal);
        }

        JsonNode census = JsonNode.Parse(text)!;
        Assert.Equal(["cSharpFiles", "projects", "rules", "variants"], census.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.All(census["rules"]!.AsArray(), r => Assert.Equal(["files", "findings", "ruleId"], r!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal), StringComparer.Ordinal));
        Assert.All(census["projects"]!.AsArray(), p => Assert.Equal(["languageVersion", "name", "targetFramework"], p!.AsObject().Select(x => x.Key).Order(StringComparer.Ordinal), StringComparer.Ordinal));
    }

    [Fact]
    public async Task Census_ProjectWithAnExplicitLangVersion_ShowsThatVersionNotTheFrameworkDefaultAsync()
    {
        string project = _repo.Read("Lib/Lib.csproj");
        _repo.Write("Lib/Lib.csproj", project.Replace("</PropertyGroup>", "  <LangVersion>12.0</LangVersion>\n  </PropertyGroup>", StringComparison.Ordinal));

        (await ToolHarness.RunAsync(["check", "--census", "--workspace", _repo.Workspace], _repo.ToolEnvironment())).AssertExit(0);

        JsonNode census = JsonNode.Parse(await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(_repo.CensusDirectory)), TestContext.Current.CancellationToken))!;
        Assert.Equal(
            ["App|15.0", "Lib|12.0"],
            census["projects"]!.AsArray().Select(p => $"{(string)p!["name"]!}|{(string)p["languageVersion"]!}"),
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task Census_WorkspaceWithoutGateJson_IsExitTwoAndWritesNoCensusAsync()
    {
        File.Delete(Path.Combine(_repo.Workspace, "gate.json"));

        ToolRun run = await ToolHarness.RunAsync(["check", "--census", "--workspace", _repo.Workspace], _repo.ToolEnvironment());

        run.AssertExit(2);
        Assert.False(Directory.Exists(_repo.CensusDirectory), "a census directory was created." + Environment.NewLine + run.Describe());
        Assert.False(File.Exists(Path.Combine(_repo.Workspace, "census")));
    }

    [Fact]
    public async Task Census_ProjectThatDoesNotCompile_IsExitTwoAndWritesNoCensusAsync()
    {
        _repo.Write("Lib/Broken.cs", "namespace Fixture.Core; public static class Broken { public static int Value => missing; }\n");

        ToolRun run = await ToolHarness.RunAsync(["check", "--census", "--workspace", _repo.Workspace], _repo.ToolEnvironment());

        run.AssertExit(2);
        Assert.False(Directory.Exists(_repo.CensusDirectory), "a census directory was created." + Environment.NewLine + run.Describe());
    }

    [Fact]
    public async Task Census_WorkspaceInsideTheRepository_IsExitTwoWritesNothingAndSaysSoOnStdoutAsync()
    {
        string inside = Path.Combine(_repo.Root, "ws-inside");
        _ = Directory.CreateDirectory(inside);
        File.Copy(Path.Combine(_repo.Workspace, "gate.json"), Path.Combine(inside, "gate.json"));

        ToolRun run = await ToolHarness.RunAsync(["check", "--census", "--workspace", inside], _repo.ToolEnvironment());

        run.AssertExit(2);
        Assert.Contains("must not be inside the repository", run.Stdout, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(inside, "census")), run.Describe());
        Assert.Equal(["gate.json"], Directory.GetFileSystemEntries(inside).Select(e => Path.GetFileName(e)), StringComparer.Ordinal);
        Assert.False(Directory.Exists(_repo.CensusDirectory));
    }

    [Fact]
    public async Task Census_LeavesTheRepositoryTreeUnchangedAsync()
    {
        CensusTwiceOutcome outcome = await _repo.Runs.GetAsync(CensusTwice, TwoCensusRunsScenario());
        outcome.First.Run.AssertExit(0);

        Assert.Equal(string.Empty, outcome.StatusAfterFirst);
    }

    [Fact]
    public async Task Census_WithoutWorkspace_IsExitTwoWithTheValidationLineAsync()
    {
        ToolRun run = await ToolHarness.RunAsync(["check", "--census"], _repo.ToolEnvironment());

        run.AssertExit(2);
        Assert.Contains("sy11a-lint: --census needs --workspace", run.Stderr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_repo.CensusDirectory));
    }

    [Fact]
    public async Task TheDeletedCensusVerb_IsRefusedAndWritesNoCensusAsync()
    {
        ToolRun run = await ToolHarness.RunAsync(["census", "--workspace", _repo.Workspace], _repo.ToolEnvironment());

        Assert.Equal(1, run.ExitCode);
        Assert.False(Directory.Exists(_repo.CensusDirectory), "a census directory was created." + Environment.NewLine + run.Describe());
    }

    private void DeleteCensusDirectory()
    {
        if (!Directory.Exists(_repo.CensusDirectory))
        {
            return;
        }

        Directory.Delete(_repo.CensusDirectory, recursive: true);
    }

    // The class's shared scenario (#864): on the reset tree, one census, then a second one on the same tree the same day. Each run's
    // census folder is captured right after it; so are the commit it measured and the repository's status after the first run.
    private Func<Task<CensusTwiceOutcome>> TwoCensusRunsScenario()
    {
        return async () =>
        {
            string head = (await Git.RunAsync(_repo.Root, "rev-parse", "HEAD")).Trim();
            CensusSnapshot first = CensusSnapshot.Take(await ToolHarness.RunAsync(["check", "--census", "--workspace", _repo.Workspace], _repo.ToolEnvironment()), _repo.CensusDirectory);
            string status = await Git.RunAsync(_repo.Root, "status", "--porcelain");
            CensusSnapshot second = CensusSnapshot.Take(await ToolHarness.RunAsync(["check", "--census", "--workspace", _repo.Workspace], _repo.ToolEnvironment()), _repo.CensusDirectory);
            return new CensusTwiceOutcome(first, second, head, status);
        };
    }

    private sealed record CensusTwiceOutcome(CensusSnapshot First, CensusSnapshot Second, string Head, string StatusAfterFirst);

    // One census run and what its census folder held right after it: the top-level files and folders, and every file's bytes.
    private static string[] StdoutLines(ToolRun run) => [.. run.Stdout.Split('\n').Select(line => line.TrimEnd('\r'))];

    private sealed record CensusSnapshot(ToolRun Run, string[] Files, string[] Directories, IReadOnlyDictionary<string, byte[]> Contents)
    {
        public static CensusSnapshot Take(ToolRun run, string censusDirectory)
        {
            if (!Directory.Exists(censusDirectory))
            {
                return new CensusSnapshot(run, [], [], new Dictionary<string, byte[]>(StringComparer.Ordinal));
            }

            return new CensusSnapshot(
                run,
                Directory.GetFiles(censusDirectory),
                Directory.GetDirectories(censusDirectory),
                Directory.GetFiles(censusDirectory, "*", SearchOption.AllDirectories).ToDictionary(f => f, f => File.ReadAllBytes(f), StringComparer.Ordinal));
        }

        public string[] FilesIn(string directory) =>
            [.. Contents.Keys.Where(f => string.Equals(Path.GetDirectoryName(f), directory, StringComparison.Ordinal))];

        public byte[] Bytes(string path)
        {
            Assert.True(Contents.TryGetValue(path, out byte[]? bytes), $"{path} was not in the census folder after the run.");
            return bytes;
        }

        public string Text(string path) => System.Text.Encoding.UTF8.GetString(Bytes(path));
    }
}
