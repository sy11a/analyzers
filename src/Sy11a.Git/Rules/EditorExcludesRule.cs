using Sy11a.Gate;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.Rules;

// SYG0116: the editor shows generated output (case 0010 R-070, C-13).
//
// A directory of the generated set that `.vscode/settings.json` of the head
// leaves visible floods the explorer and the search of every writer with
// build output. The rule reads the head blob, never the working tree.
//
// It is a warning: the run lists it and exits 0 when it is all the run
// found (C-13). A head without the settings file gets a note
// (`editor-settings-absent`) and no finding; a file that does not read as
// a JSON object ends the run (SYG-EDITOR, exit 2), since the rule cannot
// tell what it hides.
//
// The rule reads git only when the change touches what the answer depends
// on: the editor settings, a `.gitignore`, a project or a `package.json`.
// It is not bot-exempt (R-012).
internal sealed class EditorExcludesRule : GeneratedOutputCheck
{
    private const string RuleId = "SYG0116";

    // The id of the problem of a settings file the rule cannot read.
    private const string EditorProblemId = "SYG-EDITOR";

    // The kind of the note of a head without the settings file.
    private const string AbsentKind = "editor-settings-absent";

    public override RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "editor shows generated output",
        FullDescription: null,
        HelpUri: null,
        Why: "all 5 of the operator's repositories with a .vscode/settings.json hide **/bin and **/obj in files.exclude, which VS Code's search inherits (2026-11-21); a settings file without such globs fills the explorer and every search with build output",
        Do: "map a glob for each generated directory to true in files.exclude and search.exclude",
        Not: "do not exclude the whole source tree to pass");

    protected override bool IsTriggered(GitChange change) => GeneratedSet.TouchesEditorInputs(change);

    // The check of the head: its set directories, the settings file, and a
    // warning for each directory it leaves visible.
    protected override async Task<RuleOutcome> CheckHeadAsync(GeneratedHead head, CancellationToken ct)
    {
        IReadOnlyList<string> directories = head.PresentOrProducible();
        if (directories.Count is 0)
        {
            return RuleOutcome.Clean;
        }

        string? text = await head.Git.ReadFileAtAsync(head.Sha, GeneratedSet.EditorSettingsPath, ct).ConfigureAwait(false);
        if (text is null)
        {
            return new RuleOutcome([], [AbsentSignal()], GitHubUnavailable: null);
        }

        EditorExcludes excludes;
        try
        {
            excludes = EditorExcludes.Parse(text);
        }
        catch (FormatException error)
        {
            return RuleOutcome.ProblemOf(EditorProblemId, $"{RuleId} could not read {GeneratedSet.EditorSettingsPath}: {error.Message}");
        }

        List<Finding> findings = [];
        foreach (string directory in directories)
        {
            if (!excludes.FilesHides(directory))
            {
                findings.Add(Finding(directory, excludes.SearchHides(directory)));
            }
        }

        return new RuleOutcome(findings, [], GitHubUnavailable: null);
    }

    // The note of a head without the settings file.
    private static AdvisorySignal AbsentSignal()
    {
        return new AdvisorySignal(
            Kind: AbsentKind,
            Path: null,
            Line: 1,
            Message: $"no {GeneratedSet.EditorSettingsPath} at the head: the editor shows generated output",
            Detail: null);
    }

    // The warning of a directory the explorer shows: it names the keys that
    // leave it visible (search inherits files.exclude, so files.exclude is
    // always one of them) and the glob to map.
    private static Finding Finding(string directory, bool hiddenFromSearch)
    {
        string keys = hiddenFromSearch ? "files.exclude" : "files.exclude and search.exclude";
        string glob = "**/" + GeneratedSet.FileName(directory);
        string message = $"{directory}/ is generated output that {GeneratedSet.EditorSettingsPath} leaves visible in {keys}: map \"{glob}\": true there";
        return PathFinding.Create(RuleId, GeneratedSet.EditorSettingsPath, directory + "/", message, fixCommand: null, "warning");
    }
}
