using Sy11a.Docs.Repository;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The collection of a tracked path (case 0009 R-035, the plan's path tables): path patterns only, ordinal, the first matching pattern wins.
/// The expected collection is given by name so that the rows read like the plan's tables.
/// </summary>
public sealed class AiItemClassifierTests
{
    private const string KnowledgeIndex = "docs/reference/index.md";

    // The sections of the table are the plan's path tables: entry files and personal files, lean-worker, harness files, skill files, decisions, cases, handoff and journal.
    [Theory]
    // entry files and personal files
    [InlineData("AGENTS.md", nameof(AiCollection.EntryFile))]
    [InlineData("CLAUDE.md", nameof(AiCollection.EntryFile))]
    [InlineData("src/AGENTS.md", nameof(AiCollection.EntryFile))]
    [InlineData("src/app/deep/CLAUDE.md", nameof(AiCollection.EntryFile))]
    [InlineData("CLAUDE.local.md", nameof(AiCollection.ClaudeLocal))]
    [InlineData("src/app/CLAUDE.local.md", nameof(AiCollection.ClaudeLocal))]
    [InlineData(".claude/settings.local.json", nameof(AiCollection.PersonalConfig))]
    [InlineData("MEMORY.md", nameof(AiCollection.Memory))]
    [InlineData("memory/MEMORY.md", nameof(AiCollection.Memory))]
    // lean-worker runtime, notes and config
    [InlineData(".lean-worker/runs/20261023-221436-s2e/task.md", nameof(AiCollection.Runtime))]
    [InlineData(".lean-worker/runs/x/summary.json", nameof(AiCollection.Runtime))]
    [InlineData(".lean-worker/inbox/s2e/note.txt", nameof(AiCollection.Runtime))]
    [InlineData(".lean-worker/system/0123456789ab.md", nameof(AiCollection.Runtime))]
    [InlineData(".lean-worker/runs.jsonl", nameof(AiCollection.Runtime))]
    [InlineData(".lean-worker/runs/x/CLAUDE.md", nameof(AiCollection.Runtime))]
    [InlineData(".lean-worker/project.md", nameof(AiCollection.LeanWorkerNote))]
    [InlineData(".lean-worker/README.md", nameof(AiCollection.LeanWorkerNote))]
    [InlineData(".lean-worker/profiles.json", nameof(AiCollection.Config))]
    [InlineData(".lean-worker/prices.json", nameof(AiCollection.Config))]
    [InlineData(".lean-worker/nested/x.md", nameof(AiCollection.None))]
    [InlineData(".lean-worker/inboxes/x.md", nameof(AiCollection.None))]
    [InlineData(".lean-worker/runs.txt", nameof(AiCollection.None))]
    [InlineData(".lean-worker/notes.txt", nameof(AiCollection.None))]
    // harness files and committed config
    [InlineData(".claude/rules/style.md", nameof(AiCollection.Rule))]
    [InlineData(".claude/rules/csharp/naming/names.md", nameof(AiCollection.Rule))]
    [InlineData(".claude/rules/style.txt", nameof(AiCollection.None))]
    [InlineData(".claude/agents/reviewer.md", nameof(AiCollection.Agent))]
    [InlineData(".claude/agents/team/reviewer.md", nameof(AiCollection.None))]
    [InlineData(".claude/commands/ship.md", nameof(AiCollection.Command))]
    [InlineData(".claude/commands/team/ship.md", nameof(AiCollection.None))]
    [InlineData(".claude/settings.json", nameof(AiCollection.Config))]
    [InlineData(".mcp.json", nameof(AiCollection.Config))]
    [InlineData("opencode.json", nameof(AiCollection.Config))]
    // a skill file is a skill whatever the set holds
    [InlineData("SKILL.md", nameof(AiCollection.Skill))]
    [InlineData("pkg/review/SKILL.md", nameof(AiCollection.Skill))]
    [InlineData("skills/review/SKILL.md", nameof(AiCollection.Skill))]
    [InlineData(".claude/skills/review/SKILL.md", nameof(AiCollection.Skill))]
    [InlineData("skill.md", nameof(AiCollection.None))]
    [InlineData("Skill.md", nameof(AiCollection.None))]
    [InlineData("SKILL.MD", nameof(AiCollection.None))]
    // decisions, cases, handoff and journal
    [InlineData("docs/decisions/0010-settings.md", nameof(AiCollection.Decision))]
    [InlineData("docs/decisions/sub/0011-x.md", nameof(AiCollection.Decision))]
    [InlineData("docs/adr/0001-record.md", nameof(AiCollection.Decision))]
    [InlineData("docs/adr/nested/0002-x.md", nameof(AiCollection.Decision))]
    [InlineData("docs/decisions/diagram.png", nameof(AiCollection.None))]
    [InlineData("docs/cases/0009-docs-gate/spec.md", nameof(AiCollection.Case))]
    [InlineData("docs/cases/0009-docs-gate/sub/notes.md", nameof(AiCollection.Case))]
    [InlineData("docs/cases/0009-docs-gate/plan.md", nameof(AiCollection.CasePlan))]
    [InlineData("docs/cases/plan.md", nameof(AiCollection.CasePlan))]
    [InlineData("docs/cases/0009-docs-gate/sub/plan.md", nameof(AiCollection.CasePlan))]
    [InlineData("docs/cases/0009-docs-gate/data.json", nameof(AiCollection.None))]
    [InlineData("docs/plan.md", nameof(AiCollection.None))]
    [InlineData("docs/handoff/current.md", nameof(AiCollection.Handoff))]
    [InlineData("docs/handoff/old/2026-10.md", nameof(AiCollection.Handoff))]
    [InlineData("docs/handoff/current.txt", nameof(AiCollection.None))]
    [InlineData("docs/journal/2026-10-23.md", nameof(AiCollection.Journal))]
    [InlineData("docs/journal/2026/10/23.md", nameof(AiCollection.Journal))]
    [InlineData("CHANGELOG.md", nameof(AiCollection.None))]
    [InlineData("docs/backlog.md", nameof(AiCollection.None))]
    public void Classify_ThePathPatternsWithoutAKnowledgeRoot(string path, string expected)
        => AssertCollection(path, knowledgeRoot: null, expected);

    // A skill is the directory that holds a tracked SKILL.md: the name of the parent folder decides nothing.
    [Theory]
    [InlineData("skills/review/refs/checklist.md", nameof(AiCollection.None))]
    [InlineData("skills/review/scripts/run.sh", nameof(AiCollection.None))]
    [InlineData(".claude/skills/review/template.txt", nameof(AiCollection.None))]
    [InlineData("skills/README.md", nameof(AiCollection.None))]
    public void Classify_AProductFolderNamedSkillsWithoutASkillFileHoldsNoSkill(string path, string expected)
        => AssertCollection(path, knowledgeRoot: null, expected, skillDirectories: new HashSet<string>(StringComparer.Ordinal));

    [Theory]
    [InlineData("plugins/x/skills/y/SKILL.md", "plugins/x/skills/y", "plugins/x/skills/y/ref/a.md", nameof(AiCollection.Skill))]
    [InlineData("plugins/x/skills/y/SKILL.md", "plugins/x/skills/y", "plugins/x/skills/y/a/b/c/deep.txt", nameof(AiCollection.Skill))]
    [InlineData("plugins/x/skills/y/SKILL.md", "plugins/x/skills/y", "plugins/x/skills/y/script.sh", nameof(AiCollection.Skill))]
    [InlineData(".opencode/skills/z/SKILL.md", ".opencode/skills/z", ".opencode/skills/z/ref/b.md", nameof(AiCollection.Skill))]
    [InlineData(".opencode/skills/z/SKILL.md", ".opencode/skills/z", ".opencode/skills/z/template.txt", nameof(AiCollection.Skill))]
    [InlineData("plugins/x/skills/y/SKILL.md", "plugins/x/skills/y", "plugins/x/skills/other/ref/a.md", nameof(AiCollection.None))]
    [InlineData("plugins/x/skills/y/SKILL.md", "plugins/x/skills/y", "plugins/x/skills/yy/ref/a.md", nameof(AiCollection.None))]
    [InlineData("plugins/x/skills/y/SKILL.md", "plugins/x/skills/y", "plugins/x/skills/README.md", nameof(AiCollection.None))]
    [InlineData("plugins/x/skills/y/SKILL.md", "plugins/x/skills/y", "plugins/x/skills/Y/ref/a.md", nameof(AiCollection.None))]
    public void Classify_TheFilesUnderADirectoryThatHoldsASkillFileAreTheSkillAtAnyDepth(string skillFile, string directory, string path, string expected)
    {
        Assert.Contains(directory, AiItemClassifier.SkillDirectories([skillFile]));
        AssertCollection(path, knowledgeRoot: null, expected, skillDirectories: new HashSet<string>(StringComparer.Ordinal) { directory });
    }

    [Theory]
    [InlineData("notes.md")]
    [InlineData("src/Program.cs")]
    [InlineData("README.md")]
    public void Classify_ARootSkillFileMakesOnlyItselfASkill(string path)
    {
        IReadOnlySet<string> directories = AiItemClassifier.SkillDirectories(["SKILL.md", path]);

        Assert.Equal(nameof(AiCollection.Skill), AiItemClassifier.Classify("SKILL.md", knowledgeRoot: null, directories).ToString());
        Assert.NotEqual(AiCollection.Skill, AiItemClassifier.Classify(path, knowledgeRoot: null, directories));
        Assert.Equal(nameof(AiCollection.None), AiItemClassifier.Classify("docs/page.txt", knowledgeRoot: null, directories).ToString());
    }

    [Fact]
    public void SkillDirectories_AreTheDirectoriesOfTheTrackedSkillFiles()
    {
        IReadOnlySet<string> directories = AiItemClassifier.SkillDirectories(
        [
            "SKILL.md",
            "pkg/review/SKILL.md",
            "plugins/x/skills/y/SKILL.md",
            "plugins/x/skills/y/ref/a.md",
            "plugins/x/skills/y/SKILL.md",
            "skill.md",
            "other/NOT-SKILL.md",
            "skills/lonely/notes.md",
        ]);

        Assert.Equal([string.Empty, "pkg/review", "plugins/x/skills/y"], directories.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Empty(AiItemClassifier.SkillDirectories([]));
    }

    [Fact]
    public void SkillDirectories_AreComparedOrdinally()
    {
        IReadOnlySet<string> directories = AiItemClassifier.SkillDirectories(["Pkg/SKILL.md"]);

        Assert.Contains("Pkg", directories);
        Assert.DoesNotContain("pkg", directories);
    }

    [Fact]
    public void SkillDirectories_ANullListIsRefused()
        => Assert.Throws<ArgumentNullException>(() => AiItemClassifier.SkillDirectories(null!));

    [Theory]
    [InlineData("docs/reference/index.md", nameof(AiCollection.Knowledge))]
    [InlineData("docs/reference/check-report.md", nameof(AiCollection.Knowledge))]
    [InlineData("docs/reference/sub/deep/page.md", nameof(AiCollection.Knowledge))]
    [InlineData("docs/reference/diagram.png", nameof(AiCollection.None))]
    [InlineData("docs/other/page.md", nameof(AiCollection.None))]
    [InlineData("docs/reference-old/page.md", nameof(AiCollection.None))]
    [InlineData("docs/decisions/0001-x.md", nameof(AiCollection.Decision))]
    [InlineData("docs/cases/0001-x/plan.md", nameof(AiCollection.CasePlan))]
    [InlineData("docs/reference/AGENTS.md", nameof(AiCollection.EntryFile))]
    public void Classify_KnowledgeIsOnlyUnderTheDirectoryOfTheRoot(string path, string expected)
        => AssertCollection(path, KnowledgeIndex, expected);

    [Theory]
    [InlineData("docs/okf", "docs/okf/page.md", nameof(AiCollection.Knowledge))]
    [InlineData("docs/okf/", "docs/okf/page.md", nameof(AiCollection.Knowledge))]
    [InlineData("docs", "docs/anything/page.md", nameof(AiCollection.Knowledge))]
    [InlineData("docs", "docs/decisions/0001-x.md", nameof(AiCollection.Decision))]
    [InlineData("docs", "docs/handoff/current.md", nameof(AiCollection.Handoff))]
    [InlineData("docs", "docs/journal/today.md", nameof(AiCollection.Journal))]
    [InlineData("docs/okf", "docs/reference/page.md", nameof(AiCollection.None))]
    [InlineData(null, "docs/reference/page.md", nameof(AiCollection.None))]
    public void Classify_TheKnowledgeRootMayBeADirectoryOrAbsent(string? knowledgeRoot, string path, string expected)
        => AssertCollection(path, knowledgeRoot, expected);

    // An index file at the root of the repository makes the whole repository the knowledge directory; another formal collection keeps its own collection.
    [Theory]
    [InlineData("notes/a.md", nameof(AiCollection.Knowledge))]
    [InlineData("a/b/c/deep.md", nameof(AiCollection.Knowledge))]
    [InlineData("guide.md", nameof(AiCollection.Knowledge))]
    [InlineData("index.md", nameof(AiCollection.Knowledge))]
    [InlineData("README.md", nameof(AiCollection.Knowledge))]
    [InlineData("notes/a.txt", nameof(AiCollection.None))]
    [InlineData("data.json", nameof(AiCollection.None))]
    [InlineData("CLAUDE.md", nameof(AiCollection.EntryFile))]
    [InlineData("AGENTS.md", nameof(AiCollection.EntryFile))]
    [InlineData("sub/AGENTS.md", nameof(AiCollection.EntryFile))]
    [InlineData("MEMORY.md", nameof(AiCollection.Memory))]
    [InlineData("CLAUDE.local.md", nameof(AiCollection.ClaudeLocal))]
    [InlineData(".claude/rules/x.md", nameof(AiCollection.Rule))]
    [InlineData(".claude/agents/reviewer.md", nameof(AiCollection.Agent))]
    [InlineData(".claude/commands/ship.md", nameof(AiCollection.Command))]
    [InlineData(".lean-worker/project.md", nameof(AiCollection.LeanWorkerNote))]
    [InlineData(".lean-worker/runs/x/task.md", nameof(AiCollection.Runtime))]
    [InlineData("pkg/review/SKILL.md", nameof(AiCollection.Skill))]
    [InlineData("docs/decisions/0001-x.md", nameof(AiCollection.Decision))]
    [InlineData("docs/cases/0001-x/spec.md", nameof(AiCollection.Case))]
    [InlineData("docs/cases/0001-x/plan.md", nameof(AiCollection.CasePlan))]
    [InlineData("docs/handoff/current.md", nameof(AiCollection.Handoff))]
    [InlineData("docs/journal/2026-10-23.md", nameof(AiCollection.Journal))]
    public void Classify_ARootIndexMakesTheRepositoryTheKnowledgeDirectory(string path, string expected)
        => AssertCollection(path, "index.md", expected);

    // A knowledge root that is not at the root of the repository leaves a root Markdown file out of the collection.
    [Theory]
    [InlineData("guide.md")]
    [InlineData("index.md")]
    [InlineData("notes/a.md")]
    public void Classify_ANonRootKnowledgeRootLeavesTheRootFilesOut(string path)
        => AssertCollection(path, "docs/index.md", nameof(AiCollection.None));

    // The root is a knowledge directory but still not a skill directory: the root SKILL.md is a skill and its siblings are knowledge.
    [Theory]
    [InlineData("SKILL.md", nameof(AiCollection.Skill))]
    [InlineData("guide.md", nameof(AiCollection.Knowledge))]
    [InlineData("notes/a.md", nameof(AiCollection.Knowledge))]
    [InlineData("src/Program.cs", nameof(AiCollection.None))]
    public void Classify_ARootSkillFileWithARootIndexIsASkillAndItsSiblingsAreKnowledge(string path, string expected)
        => AssertCollection(path, "index.md", expected, AiItemClassifier.SkillDirectories(["SKILL.md", path]));

    [Theory]
    [InlineData("agents.md")]
    [InlineData("Agents.md")]
    [InlineData("AGENTS.MD")]
    [InlineData("claude.md")]
    [InlineData("Claude.md")]
    [InlineData("claude.local.md")]
    [InlineData("memory.md")]
    [InlineData("Docs/cases/x.md")]
    [InlineData("docs/Cases/x.md")]
    [InlineData("docs/Decisions/0001-x.md")]
    [InlineData("DOCS/handoff/current.md")]
    [InlineData(".Claude/rules/style.md")]
    [InlineData(".claude/Rules/style.md")]
    [InlineData(".Lean-Worker/project.md")]
    [InlineData("OpenCode.json")]
    [InlineData("README.md")]
    [InlineData("src/Program.cs")]
    [InlineData("AGENTS.md.bak")]
    [InlineData("")]
    public void Classify_ANameThatDiffersInCaseOrIsNoAiItemIsNone(string path)
        => AssertCollection(path, KnowledgeIndex, nameof(AiCollection.None));

    [Fact]
    public void Classify_ANullPathIsRefused()
        => Assert.Throws<ArgumentNullException>(() => AiItemClassifier.Classify(null!, knowledgeRoot: null, skillDirectories: new HashSet<string>(StringComparer.Ordinal)));

    [Fact]
    public void Classify_ANullSkillSetIsRefused()
        => Assert.Throws<ArgumentNullException>(() => AiItemClassifier.Classify("a.md", knowledgeRoot: null, skillDirectories: null!));

    [Theory]
    [InlineData("docs/reference/index.md", "docs/reference")]
    [InlineData("docs/okf/index.md", "docs/okf")]
    [InlineData("docs/okf", "docs/okf")]
    [InlineData("docs/okf/", "docs/okf")]
    [InlineData("index.md", "")]
    public void DirectoryOf_IsTheDirectoryOfAnIndexFileOrTheRootItself(string knowledgeRoot, string expected)
        => Assert.Equal(expected, KnowledgeRoot.DirectoryOf(knowledgeRoot));

    private static void AssertCollection(string path, string? knowledgeRoot, string expected, IReadOnlySet<string>? skillDirectories = null)
        => Assert.Equal(expected, AiItemClassifier.Classify(path, knowledgeRoot, skillDirectories ?? AiItemClassifier.SkillDirectories([path])).ToString());
}
