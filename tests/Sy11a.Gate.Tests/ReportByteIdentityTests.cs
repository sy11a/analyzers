namespace Sy11a.Gate.Tests;

/// <summary>
/// A report built with none of the optional additions renders what it rendered before them. The expected texts are
/// written from the renderer as it was on origin/master (the Markdown and SARIF writers before finding details and
/// report sections), not from running the current code; the Markdown text then took the code spans of #754 (paths,
/// names and rule ids between backticks).
/// </summary>
public sealed class ReportByteIdentityTests
{
    private const string Root = "/repo";

    private static readonly RuleInfo _rule = new(
        "MA0001",
        "Title of MA0001",
        FullDescription: null,
        HelpUri: null,
        Why: "because",
        Do: "do this",
        Not: "not that");

    private static CheckReport Representative(CheckReportSections? sections = null, FindingDetails? details = null)
    {
        Finding first = new("MA0001", "error", "first message", "src/A.cs", 3, 5, 3, 9, ["App"], ["net10.0"], details);
        Finding second = new("MA0001", "error", "second message", "src/B.cs", 8, 0, 0, 0, ["App", "Lib"], ["net10.0", "net9.0"], details);
        Finding third = new("MA0001", "error", "third message", "src/C.cs", 1, 0, 0, 0, [], [], details);
        Finding projectOnly = new("MA0002", "warning", "project message", string.Empty, 0, 0, 0, 0, ["Lib"], ["net10.0"], details);
        Finding bare = new("MA0003", "error", "bare message", string.Empty, 0, 0, 0, 0, [], [], details);
        Finding note = new("SYT-DELETED", "note", "a note", "src/D.cs", 2, 0, 0, 0, ["App"], [], details);
        CheckRunInfo run = new(
            "affected",
            BaseRef: "origin/master",
            BaseSha: "0123456789abcdef",
            ChangedFiles: ["src/A.cs"],
            FullReason: null,
            SelectedProjects: [new RunProject(Name: "App", Path: "App/App.csproj", Reason: "changed", Via: null)],
            BuildSeconds: 2.5);
        return new CheckReport(
            CheckStatus.Findings,
            ExitCode: 1,
            Rules: [_rule],
            Findings: [first, second, third, projectOnly, bare, note],
            Problems: [new ToolProblem(Id: "SY-X", Message: "a problem")],
            SourceLogs: ["artifacts/App.net10.0.sarif"],
            Run: run,
            Sections: sections);
    }

    private static readonly string _expectedMarkdown = """
    sy11a-lint: 6 findings in 1 rule
    affected: 1 project(s) vs `origin/master` (0123456), 1 changed file
    - `App` (changed)
    build: 2.5 s

    SY-X: a problem

    ## `MA0001`: Title of MA0001
    Why: because
    Not: `not that`
    Do: `do this`
    - `src/A.cs`:3: first message
    - `src/B.cs`:8: second message
    +1 more in `src/C.cs`

    ## `MA0002`: MA0002
    - `Lib` (project): project message

    ## `MA0003`: MA0003
    - bare message

    ## Report only (does not fail the gate)

    ## `SYT-DELETED`: SYT-DELETED
    - `src/D.cs`:2: a note
    """.ReplaceLineEndings("\n") + "\n";

    private static string Normalized(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string RenderMarkdown(CheckReport report) => Normalized(MarkdownReport.Render(report, Root, maxLocationsPerRule: 2));

    private static string RenderSarif(CheckReport report)
    {
        using MemoryStream stream = new();
        SarifReportWriter.Write(report, Root, "1.2.3", stream);
        return Normalized(System.Text.Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public void Markdown_WithNoOptionalValue_RendersTheMasterOutput()
        => Assert.Equal(_expectedMarkdown, RenderMarkdown(Representative()));

    [Fact]
    public void Markdown_WithEmptyDetailsAndNullSections_RendersTheMasterOutput()
        => Assert.Equal(_expectedMarkdown, RenderMarkdown(Representative(new CheckReportSections(Settings: null, NotChecked: null, Advisory: null), new FindingDetails(Subject: null, FixSafety: null, FixCommand: null, FixSharedRef: null))));

    [Fact]
    public void Markdown_WithEmptyLists_RendersTheMasterOutput()
        => Assert.Equal(_expectedMarkdown, RenderMarkdown(Representative(new CheckReportSections(Settings: [], NotChecked: [], Advisory: []))));

    private const string ExpectedSarif = """
        {
          "$schema": "https://json.schemastore.org/sarif-2.1.0.json",
          "version": "2.1.0",
          "runs": [
            {
              "tool": {
                "driver": {
                  "name": "sy11a-lint",
                  "version": "1.2.3",
                  "rules": [
                    {
                      "id": "MA0001",
                      "shortDescription": {
                        "text": "Title of MA0001"
                      },
                      "properties": {
                        "sy11a.why": "because",
                        "sy11a.do": "do this",
                        "sy11a.not": "not that"
                      }
                    }
                  ]
                }
              },
              "originalUriBaseIds": {
                "SRCROOT": {
                  "uri": "file:///repo/"
                }
              },
              "invocations": [
                {
                  "executionSuccessful": true,
                  "toolExecutionNotifications": [
                    {
                      "descriptor": {
                        "id": "SY-X"
                      },
                      "message": {
                        "text": "a problem"
                      },
                      "level": "error"
                    }
                  ],
                  "properties": {
                    "sy11a.status": "findings",
                    "sy11a.exitCode": 1,
                    "sy11a.mode": "affected",
                    "sy11a.sourceLogs": [
                      "artifacts/App.net10.0.sarif"
                    ],
                    "sy11a.base": {
                      "ref": "origin/master",
                      "sha": "0123456789abcdef"
                    },
                    "sy11a.changedFiles": [
                      "src/A.cs"
                    ],
                    "sy11a.selectedProjects": [
                      {
                        "project": "App",
                        "path": "App/App.csproj",
                        "reason": "changed"
                      }
                    ],
                    "sy11a.buildSeconds": 2.5
                  }
                }
              ],
              "results": [
                {
                  "ruleId": "MA0001",
                  "level": "error",
                  "message": {
                    "text": "first message"
                  },
                  "locations": [
                    {
                      "physicalLocation": {
                        "artifactLocation": {
                          "uri": "src/A.cs",
                          "uriBaseId": "SRCROOT"
                        },
                        "region": {
                          "startLine": 3,
                          "startColumn": 5,
                          "endLine": 3,
                          "endColumn": 9
                        }
                      }
                    }
                  ],
                  "properties": {
                    "sy11a.projects": [
                      "App"
                    ],
                    "sy11a.targetFrameworks": [
                      "net10.0"
                    ]
                  }
                },
                {
                  "ruleId": "MA0003",
                  "level": "error",
                  "message": {
                    "text": "bare message"
                  },
                  "properties": {
                    "sy11a.projects": [],
                    "sy11a.targetFrameworks": []
                  }
                }
              ]
            }
          ]
        }
        """;

    private static CheckReport SmallForSarif(CheckReportSections? sections, FindingDetails? details)
    {
        CheckReport full = Representative(sections, details);
        Finding first = full.Findings[0];
        Finding bare = full.Findings[4];
        return full with { Findings = [first, bare] };
    }

    [Fact]
    public void Sarif_WithNoOptionalValue_RendersTheMasterOutput()
        => Assert.Equal(Normalized(ExpectedSarif), RenderSarif(SmallForSarif(sections: null, details: null)));

    [Fact]
    public void Sarif_WithEmptyDetailsAndNullSections_RendersTheMasterOutput()
        => Assert.Equal(Normalized(ExpectedSarif), RenderSarif(SmallForSarif(new CheckReportSections(Settings: null, NotChecked: null, Advisory: null), new FindingDetails(Subject: null, FixSafety: null, FixCommand: null, FixSharedRef: null))));
}
