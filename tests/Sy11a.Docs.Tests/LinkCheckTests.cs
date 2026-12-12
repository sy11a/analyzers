using System.Globalization;
using System.Text.Json;

namespace Sy11a.Docs.Tests;

/// <summary>
/// SYD0006, the Markdown links of the AI items, through <c>check --full</c> on fixture repositories (case 0009 R-031, R-032, R-035 and the
/// clarification session 2026-10-26, slice 9): a link names a tracked file or directory, and a fragment names a heading of a Markdown
/// target. Links of the network and of other repositories are skipped; paths of the machine, backslashes and escapes from the repository
/// are findings. The assertions look at SYD0006 alone.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class LinkCheckTests
{
    private const string Rule = "SYD0006";
    private const string Agents = "AGENTS.md=# Agents\n";

    // The SYD0006 finding at a place, as "rule path:line: message".
    private static string At(string path, int line, string message)
        => Rule + " " + path + ":" + line.ToString(CultureInfo.InvariantCulture) + ": " + message;

    // The message of a link that names no tracked file or directory.
    private static string Dead(string url) => "the link " + url + " does not resolve to a tracked file or directory";

    // The message of a link that climbs out of the repository.
    private static string Leaves(string url) => "the link " + url + " leaves the repository; name another repository as <repo>:path";

    // The message of a link that names a path of the machine.
    private static string Machine(string url) => "the link " + url + " names a path of the machine, not of the repository";

    // The message of a link whose fragment names no heading of the file it names.
    private static string NoHeading(string url, string target) => "the link " + url + " names no heading of " + target;

    // Fixture repositories (tracked files, index-only symbolic links) and their SYD0006 findings. A link on line 2 of AGENTS.md is the
    // usual place.
    public static TheoryData<string[], string[], string[]> Findings { get; } = new()
    {
        // A target the repository does not hold, a wrong case, a file below a missing directory.
        { ["AGENTS.md=# Agents\n[d](gone.md)\n"], [], [At("AGENTS.md", 2, Dead("gone.md"))] },
        { ["AGENTS.md=# Agents\n[d](docs/b.md)\n", "docs/a.md=# A\n"], [], [At("AGENTS.md", 2, Dead("docs/b.md"))] },
        { ["AGENTS.md=# Agents\n[d](Docs/a.md)\n", "docs/a.md=# A\n"], [], [At("AGENTS.md", 2, Dead("Docs/a.md"))] },
        { ["AGENTS.md=# Agents\n[d](nodir/a.md)\n"], [], [At("AGENTS.md", 2, Dead("nodir/a.md"))] },
        // A link beside a comment is checked: the comment takes nothing away from the link next to it.
        { ["AGENTS.md=# Agents\n[dead](gone.md) <!-- c -->\n"], [], [At("AGENTS.md", 2, Dead("gone.md"))] },
        // Relative links resolve from the directory of the file, root links from the root of the repository.
        { ["AGENTS.md=# Agents\n", "docs/AGENTS.md=# Docs\n[d](a.md)\n", "a.md=# A\n"], [], [At("docs/AGENTS.md", 2, Dead("a.md"))] },
        { ["AGENTS.md=# Agents\n", "docs/AGENTS.md=# Docs\n[d](/docs/gone.md)\n"], [], [At("docs/AGENTS.md", 2, Dead("/docs/gone.md"))] },
        // A link in a heading, a list item, a block quote, a table.
        { ["AGENTS.md=# Agents [d](gone.md)\n"], [], [At("AGENTS.md", 1, Dead("gone.md"))] },
        { ["AGENTS.md=# Agents\n- [d](gone.md)\n> [e](gone2.md)\n"], [], [At("AGENTS.md", 2, Dead("gone.md")), At("AGENTS.md", 3, Dead("gone2.md"))] },
        // An image is checked like a link, and the message says so.
        { ["AGENTS.md=# Agents\n![i](img/gone.png)\n"], [], [At("AGENTS.md", 2, "the image img/gone.png does not resolve to a tracked file or directory")] },
        // A reference link: the finding sits on the use of the reference, and the definition is the URL.
        { ["AGENTS.md=# Agents\n[t][r]\n\n[r]: gone.md\n"], [], [At("AGENTS.md", 2, Dead("gone.md"))] },
        // The target in angle brackets, and an escape.
        { ["AGENTS.md=# Agents\n[d](<my gone.md>)\n"], [], [At("AGENTS.md", 2, Dead("my gone.md"))] },
        { ["AGENTS.md=# Agents\n[d](my%20gone.md)\n"], [], [At("AGENTS.md", 2, Dead("my%20gone.md"))] },
        // A path that leaves the repository: above the root, from the root, the home of the machine.
        { ["AGENTS.md=# Agents\n[x](../other/x.md)\n"], [], [At("AGENTS.md", 2, Leaves("../other/x.md"))] },
        { ["AGENTS.md=# Agents\n", "docs/AGENTS.md=# Docs\n[x](../../other/x.md)\n"], [], [At("docs/AGENTS.md", 2, Leaves("../../other/x.md"))] },
        { ["AGENTS.md=# Agents\n[x](/../x)\n"], [], [At("AGENTS.md", 2, Leaves("/../x"))] },
        { ["AGENTS.md=# Agents\n", "docs/AGENTS.md=# Docs\n[x](/../x.md)\n"], [], [At("docs/AGENTS.md", 2, Leaves("/../x.md"))] },
        { ["AGENTS.md=# Agents\n[x](~/notes.md)\n"], [], [At("AGENTS.md", 2, Leaves("~/notes.md"))] },
        // A path of the machine: a file URL, a drive, an escaped file scheme, an escaped UNC path.
        { ["AGENTS.md=# Agents\n[x](file:///etc/x)\n"], [], [At("AGENTS.md", 2, Machine("file:///etc/x"))] },
        { ["AGENTS.md=# Agents\n[x](file:/etc/x)\n"], [], [At("AGENTS.md", 2, Machine("file:/etc/x"))] },
        { ["AGENTS.md=# Agents\n[x](C:/Users/x.md)\n"], [], [At("AGENTS.md", 2, Machine("C:/Users/x.md"))] },
        { ["AGENTS.md=# Agents\n[x](file%3A/x)\n"], [], [At("AGENTS.md", 2, Machine("file%3A/x"))] },
        { ["AGENTS.md=# Agents\n[x](%5C%5Chost/share/x)\n"], [], [At("AGENTS.md", 2, Machine("%5C%5Chost/share/x"))] },
        { ["AGENTS.md=# Agents\n[x](%5C/host/x)\n"], [], [At("AGENTS.md", 2, Machine("%5C/host/x"))] },
        // A '\' as a separator, also escaped.
        { ["AGENTS.md=# Agents\n[x](docs\\a.md)\n", "docs/a.md=# A\n"], [], [At("AGENTS.md", 2, "the link docs\\a.md uses '\\' as a separator; Markdown links take '/'")] },
        { ["AGENTS.md=# Agents\n[x](docs%5Ca.md)\n", "docs/a.md=# A\n"], [], [At("AGENTS.md", 2, "the link docs%5Ca.md uses '\\' as a separator; Markdown links take '/'")] },
        // A fragment that names no heading: of another file, of this file.
        { ["AGENTS.md=# Agents\n[x](a.md#nope)\n", "a.md=# Real\n"], [], [At("AGENTS.md", 2, NoHeading("a.md#nope", "a.md"))] },
        { ["AGENTS.md=# Agents\n[x](docs/a.md#nope)\n", "docs/a.md=# Real\n"], [], [At("AGENTS.md", 2, NoHeading("docs/a.md#nope", "docs/a.md"))] },
        { ["AGENTS.md=# Agents\n[x](#nope)\n"], [], [At("AGENTS.md", 2, NoHeading("#nope", "this file"))] },
        { ["AGENTS.md=# Agents\n[x](a.md#real-2)\n", "a.md=# Real\n"], [], [At("AGENTS.md", 2, NoHeading("a.md#real-2", "a.md"))] },
        { ["AGENTS.md=# Agents\n[x](a.md#a%20b)\n", "a.md=# Real\n"], [], [At("AGENTS.md", 2, NoHeading("a.md#a%20b", "a.md"))] },
        { ["AGENTS.md=# Agents\n[x](a.markdown#nope)\n", "a.markdown=# Real\n"], [], [At("AGENTS.md", 2, NoHeading("a.markdown#nope", "a.markdown"))] },
        { ["AGENTS.md=# Agents\n[x](A.MD#nope)\n", "A.MD=# Real\n"], [], [At("AGENTS.md", 2, NoHeading("A.MD#nope", "A.MD"))] },
        // An attribute that only ends in `id` or `name` is no anchor: data-id and aria-name.
        { ["AGENTS.md=# Agents\n[x](a.md#x)\n", "a.md=<a data-id=\"x\"></a>\n"], [], [At("AGENTS.md", 2, NoHeading("a.md#x", "a.md"))] },
        { ["AGENTS.md=# Agents\n[x](a.md#x)\n", "a.md=<a aria-name=\"x\"></a>\n"], [], [At("AGENTS.md", 2, NoHeading("a.md#x", "a.md"))] },
        // An anchor tag inside an HTML comment, as a block or inline, is no anchor.
        { ["AGENTS.md=# Agents\n[x](a.md#c)\n", "a.md=<!-- <a id=\"c\"></a> -->\n"], [], [At("AGENTS.md", 2, NoHeading("a.md#c", "a.md"))] },
        { ["AGENTS.md=# Agents\n[x](a.md#c)\n", "a.md=text <!-- <a id=\"c\"> --> more\n"], [], [At("AGENTS.md", 2, NoHeading("a.md#c", "a.md"))] },
        // A comment in a div hides the anchor it holds.
        { ["AGENTS.md=# Agents\n[x](a.md#c)\n", "a.md=<div>\n<!-- <a id=\"c\"> -->\n</div>\n"], [], [At("AGENTS.md", 2, NoHeading("a.md#c", "a.md"))] },
        // A heading in code is no anchor.
        { ["AGENTS.md=# Agents\n[x](a.md#fenced)\n", "a.md=# Real\n\n```\n# Fenced\n```\n"], [], [At("AGENTS.md", 2, NoHeading("a.md#fenced", "a.md"))] },
        // A heading that is only emoji has no anchor to name.
        { ["AGENTS.md=# Agents\n[x](a.md#)\n[y](a.md#-)\n", "a.md=# \U0001F600\n"], [], [At("AGENTS.md", 3, NoHeading("a.md#-", "a.md"))] },
        // A link through the root of the repository to a file, with a fragment that is wrong.
        { ["AGENTS.md=# Agents\n", "docs/AGENTS.md=# Docs\n[x](/a.md#nope)\n", "a.md=# Real\n"], [], [At("docs/AGENTS.md", 2, NoHeading("/a.md#nope", "a.md"))] },
        // Several links of a line, in the order of the line.
        { ["AGENTS.md=# Agents\n[a](x.md) ok [b](y.md)\n", "x.md=# X\n"], [], [At("AGENTS.md", 2, Dead("y.md"))] },
        { ["AGENTS.md=# Agents\n[a](x.md) [b](y.md)\n"], [], [At("AGENTS.md", 2, Dead("x.md")), At("AGENTS.md", 2, Dead("y.md"))] },
        // A dangling link, a link that leaves the repository and a loop of links named by a link: the message names the reason.
        { ["AGENTS.md=# Agents\n[x](l.md)\n"], ["l.md=missing.md"], [At("AGENTS.md", 2, Dead("l.md"))] },
        { ["AGENTS.md=# Agents\n[x](l.md)\n"], ["l.md=../../out.md"], [At("AGENTS.md", 2, "the link l.md: the symlink target '../../out.md' leaves the repository")] },
        { ["AGENTS.md=# Agents\n[x](l1.md)\n"], ["l1.md=l2.md", "l2.md=l1.md"], [At("AGENTS.md", 2, "the link l1.md: the symlinks from 'l1.md' form a loop")] },
        // A `CONTEXT.md` next to a dangling `AGENTS.md`: the link names no file, opencode falls through it and loads the `CONTEXT.md`,
        // so its links are read (ruling of the review 2026-10-28, #949).
        { ["CONTEXT.md=# C\n[x](gone.md)\n"], ["AGENTS.md=missing.md"], [At("CONTEXT.md", 2, Dead("gone.md"))] },
        // A level with a dangling `AGENTS.md`, a regular `CLAUDE.md` and a `CONTEXT.md`: opencode falls through the dangling link and
        // loads the `CLAUDE.md`, so the `CONTEXT.md` is no item and no source, and its dead link is not read (ruling of the maintainer,
        // 2026-10-28, #949).
        { ["CLAUDE.md=# Claude\n", "CONTEXT.md=# C\n[dead](gone.md)\n"], ["AGENTS.md=missing.md"], [] },
    };

    [Theory]
    [MemberData(nameof(Findings))]
    public async Task ALinkThatNamesNothingIsAFindingAsync(IEnumerable<string> files, IEnumerable<string> links, IEnumerable<string> findings)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(files, links);

        outcome.AssertRuleMessages(Rule, findings);
    }

    // Fixture repositories with links that name something, or that the rule does not check: no SYD0006.
    public static TheoryData<string[], string[]> Silent { get; } = new()
    {
        // Files and directories of the repository.
        { ["AGENTS.md=# Agents\n[a](docs/a.md) [b](./docs/a.md) [c](docs/../docs/a.md)\n", "docs/a.md=# A\n"], [] },
        { ["AGENTS.md=# Agents\n[d](docs) [e](docs/) [f](/docs) [g](/docs/)\n", "docs/a.md=# A\n"], [] },
        { ["AGENTS.md=# Agents\n[r](/) [s](.) [t](./)\n"], [] },
        { ["AGENTS.md=# Agents\n", "docs/AGENTS.md=# Docs\n[up](../AGENTS.md) [root](/AGENTS.md) [d](..)\n"], [] },
        { ["AGENTS.md=# Agents\n![i](img/a.png)\n", "img/a.png=x\n"], [] },
        { ["AGENTS.md=# Agents\n[a](my%20file.md) [b](<my file.md>) [c](caf%C3%A9.md)\n", "my file.md=# M\n", "caf\u00e9.md=# C\n"], [] },
        { ["AGENTS.md=# Agents\n[a](a.md?plain=1) [b](a.md?x=1)\n", "a.md=# A\n"], [] },
        // A directory that only links hold, and a file behind a link to a directory.
        { ["AGENTS.md=# Agents\n[d](linkdir) [e](linkdir/) [f](linkdir/x.md)\n", "docs/x.md=# X\n"], ["linkdir=docs"] },
        { ["AGENTS.md=# Agents\n[f](l.md)\n", "docs/x.md=# X\n"], ["l.md=docs/x.md"] },
        // `<!-->` and `<!--->` are whole comments: the anchor after them is one.
        { ["AGENTS.md=# Agents\n[x](a.md#x)\n", "a.md=<div>\n<!-->\n<a id=\"x\"></a>\n</div>\n"], [] },
        { ["AGENTS.md=# Agents\n[x](a.md#x)\n", "a.md=<div>\n<!--->\n<a id=\"x\"></a>\n</div>\n"], [] },
        // An email autolink names no file.
        { ["AGENTS.md=# Agents\n<ops@example.org>\n"], [] },
        // The prefix of a user content anchor is dropped after the fragment is lower-cased.
        { ["AGENTS.md=# Agents\n[a](a.md#User-Content-X) [b](a.md#USER-CONTENT-x)\n", "a.md=# x\n"], [] },
        // The network, other schemes, another repository.
        { ["AGENTS.md=# Agents\n[a](http://example.org/x) [b](https://example.org/x#y) [c](mailto:a@example.org)\n"], [] },
        { ["AGENTS.md=# Agents\n[a](ftp://host/f) [b](vscode://file/x) [c](//host/x) [d](tel:+123)\n"], [] },
        { ["AGENTS.md=# Agents\n<https://example.org/auto> <mailto:a@example.org>\n"], [] },
        { ["AGENTS.md=# Agents\n[other-repo:docs/a.md](x/y.md)\n"], [] },
        { ["AGENTS.md=# Agents\n[text](other-repo:docs/a.md)\n"], [] },
        { ["AGENTS.md=# Agents\n[`other-repo:docs/a.md`](nowhere.md)\n"], [] },
        { ["AGENTS.md=# Agents\n[line](x.md:12)\n"], [] },
        // Fragments that name a heading: its slug, any case, the user-content prefix, a duplicate, an <a> tag, this file.
        { ["AGENTS.md=# Agents\n[a](a.md#real-title) [b](a.md#REAL-TITLE) [c](a.md#user-content-real-title)\n", "a.md=# Real Title\n"], [] },
        { ["AGENTS.md=# Agents\n[a](a.md#same) [b](a.md#same-1) [c](a.md#same-2)\n", "a.md=# Same\n\n# Same\n\n# Same\n"], [] },
        { ["AGENTS.md=# Agents\n[a](a.md#top) [b](a.md#named) [c](a.md#inline)\n", "a.md=<a id=\"top\"></a>\n\n<a name=\"named\"></a>\n\ntext <a id=\"inline\">t</a>\n"], [] },
        { ["AGENTS.md=# Agents\n[a](#agents) [b](#agents-1) [c](#details)\n\n# Agents\n\n<a id=\"details\"></a>\n"], [] },
        { ["AGENTS.md=# Agents\n[a](a.md#caf%C3%A9-menu) [b](a.md#what-is-it)\n", "a.md=# Caf\u00e9 menu\n\n## What is it?\n"], [] },
        { ["AGENTS.md=# Agents\n[a](a.md#setext)\n", "a.md=Setext\n======\n"], [] },
        // A fragment is not checked on a directory, on another type of file, on the plain view or on an empty fragment.
        { ["AGENTS.md=# Agents\n[a](docs#nope) [b](docs/#nope)\n", "docs/a.md=# A\n"], [] },
        { ["AGENTS.md=# Agents\n[a](x.cs#L3) [b](x.cs#nope)\n", "x.cs=class X;\n"], [] },
        { ["AGENTS.md=# Agents\n[a](a.md?plain=1#nope) [b](a.md#)\n", "a.md=# A\n"], [] },
        // Not links: code spans, fenced and indented code, HTML, a comment, the frontmatter, unused or undefined references, an @ import path.
        { ["AGENTS.md=# Agents\n`[a](gone.md)` and ``[b](gone.md)``\n"], [] },
        { ["AGENTS.md=# Agents\n```\n[a](gone.md)\n```\n\n~~~\n[b](gone.md)\n~~~\n\n    [c](gone.md)\n"], [] },
        { ["AGENTS.md=# Agents\n<a href=\"gone.md\">x</a> <img src=\"gone.png\">\n\n<div>\n[d](gone.md)\n</div>\n"], [] },
        { ["AGENTS.md=---\nlink: [a](gone.md)\n---\n# Agents\n"], [] },
        { ["AGENTS.md=# Agents\n[u]: gone.md\n"], [] },
        { ["AGENTS.md=# Agents\n[text][undefined]\n"], [] },
        { ["AGENTS.md=# Agents\n<gone.md>\n"], [] },
        // A link inside a comment is no link of the document: the comment is raw text.
        { ["AGENTS.md=# Agents\n<!-- [dead](gone.md) -->\n"], [] },
    };

    [Theory]
    [MemberData(nameof(Silent))]
    public async Task ALinkThatNamesSomethingOrIsNotCheckedIsSilentAsync(IEnumerable<string> files, IEnumerable<string> links)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(files, links);

        outcome.AssertRuleMessages(Rule, []);
    }

    // The path of a file of each checked collection (R-035), with the dead link it holds on line 2: one finding on the file.
    public static TheoryData<string, string[]> CheckedCollections { get; } = new()
    {
        { "CLAUDE.md", [Agents] },
        // The `CONTEXT.md` is the entry file of opencode alone, and it is a source only when no other name of the directory is a file: an
        // `AGENTS.md` next to it would be loaded instead of it (ruling of the review 2026-10-28, #949).
        { "CONTEXT.md", [] },
        { "docs/AGENTS.md", [Agents] },
        { ".claude/rules/r.md", [Agents] },
        { ".claude/rules/sub/r.md", [Agents] },
        { ".claude/agents/a.md", [Agents] },
        { ".claude/commands/c.md", [Agents] },
        { ".lean-worker/project.md", [Agents] },
        { "docs/okf/k.md", [Agents, "docs/okf/index.md=# Index\n"] },
        { "docs/okf/index.md", [Agents] },
        { "docs/decisions/0001-x.md", [Agents] },
        { "docs/cases/0001-x/spec.md", [Agents] },
        { "docs/cases/0001-x/plan.md", [Agents] },
        { "docs/handoff/current.md", [Agents] },
        { ".claude/skills/s/SKILL.md", [Agents] },
        { ".claude/skills/s/reference.md", [Agents, ".claude/skills/s/SKILL.md=# Skill\n"] },
    };

    [Theory]
    [MemberData(nameof(CheckedCollections))]
    public async Task ADeadLinkInEveryCheckedCollectionIsAFindingAsync(string path, IEnumerable<string> others)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([.. others, path + "=# Item\n[d](gone.md)\n"]);

        outcome.AssertRuleMessages(Rule, [At(path, 2, Dead("gone.md"))]);
    }

    // The same dead link in files of the collections the rule does not read: no SYD0006.
    public static TheoryData<string, string[]> UncheckedCollections { get; } = new()
    {
        { "MEMORY.md", [Agents] },
        { "docs/MEMORY.md", [Agents] },
        { "docs/journal/2026-10-26.md", [Agents] },
        { "CLAUDE.local.md", [Agents] },
        { "README.md", [Agents] },
        { "docs/other.md", [Agents] },
        { ".claude/skills/s/notes.txt", [Agents, ".claude/skills/s/SKILL.md=# Skill\n"] },
        // A file that only the opencode instructions name is not read.
        { "notes/n.md", [Agents, "opencode.json={\"instructions\": [\"notes/*.md\"]}"] },
        // A `CONTEXT.md` next to an `AGENTS.md` is no item of the inventory: no harness loads it, and its links are not read (ruling of
        // the review 2026-10-28, #949).
        { "CONTEXT.md", [Agents] },
    };

    [Theory]
    [MemberData(nameof(UncheckedCollections))]
    public async Task ADeadLinkOutsideTheCheckedCollectionsIsNoFindingAsync(string path, IEnumerable<string> others)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([.. others, path + "=# Item\n[d](gone.md)\n"]);

        outcome.AssertRuleMessages(Rule, []);
    }

    // A file the harness loads with an entry file is a source too, whatever its collection: the closure of the imports.
    [Fact]
    public async Task AFileOfTheImportClosureOfAnEntryFileIsCheckedAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(["AGENTS.md=@docs/imp.md\n", "docs/imp.md=# Imp\n[d](gone.md)\n"]);

        outcome.AssertRuleMessages(Rule, [At("docs/imp.md", 2, Dead("gone.md"))]);
    }

    // The `CONTEXT.md` is the entry file of opencode alone, and opencode has no import syntax: an `@` line in it is no import, and no
    // finding of a closure (ruling of the review 2026-10-28, #949).
    [Fact]
    public async Task AnImportInAContextFileIsNoImportAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(["CONTEXT.md=# Context\n@gone.md\n"]);

        outcome.AssertRuleMessages("SYD0005", []);
        outcome.AssertRuleMessages(Rule, []);
    }

    // A link in a nested level of an entry file resolves from the directory of that level.
    [Fact]
    public async Task ALinkOfANestedEntryFileIsCheckedFromItsDirectoryAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([Agents, "a/b/AGENTS.md=# B\n[ok](../c.md) [bad](c.md)\n", "a/c.md=# C\n"]);

        outcome.AssertRuleMessages(Rule, [At("a/b/AGENTS.md", 2, Dead("c.md"))]);
    }

    // A file reached under two names (a link to a directory, #781) is read once, by its resolved path: one finding, on that path, and its
    // relative links resolve from it.
    [Fact]
    public async Task AFileReachedUnderTwoNamesIsOneFindingOnTheResolvedPathAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            [Agents, "docs/decisions/0001-a.md=# A\n[d](gone.md)\n[s](#nope)\n[up](../x.md)\n", "docs/x.md=# X\n"],
            [".claude/rules=../docs/decisions"]);

        outcome.AssertRuleMessages(Rule, [At("docs/decisions/0001-a.md", 2, Dead("gone.md")), At("docs/decisions/0001-a.md", 3, NoHeading("#nope", "this file"))]);
    }

    // The same file named by a file link and by its own path, and by an entry file that imports it: still one finding.
    [Fact]
    public async Task AFileNamedByALinkAndByItsOwnPathIsOneFindingAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(["AGENTS.md=@docs/k.md\n", "docs/k.md=# K\n[d](gone.md)\n"], [".claude/rules/k.md=../../docs/k.md"]);

        outcome.AssertRuleMessages(Rule, [At("docs/k.md", 2, Dead("gone.md"))]);
    }

    // A link to a submodule directory (an exact gitlink entry) resolves, and its fragment is not checked.
    [Fact]
    public async Task ALinkToASubmoduleDirectoryResolvesAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            ["AGENTS.md=# Agents\n[a](vendor/lib) [b](vendor/lib/) [c](vendor/lib#frag)\n"],
            gitlinks: ["vendor/lib"]);

        outcome.AssertRuleMessages(Rule, []);
    }

    // A link to a target below a submodule resolves (the gate cannot see into it), and its fragment is not checked; a path beside the
    // submodule is still checked.
    [Fact]
    public async Task ALinkBelowASubmoduleResolvesAndASiblingPathDoesNotAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            [
                "AGENTS.md=# Agents\n[a](vendor/lib/README.md) [b](vendor/lib/README.md#x) [c](vendor/lib/deep/x.md) [d](vendor/lib/#frag)\n[e](vendor/other/x.md)\n[f](vendor/libx/y.md)\n",
            ],
            gitlinks: ["vendor/lib"]);

        outcome.AssertRuleMessages(Rule, [At("AGENTS.md", 3, Dead("vendor/other/x.md")), At("AGENTS.md", 4, Dead("vendor/libx/y.md"))]);
    }

    // A link that reaches a submodule through a tracked symlink resolves, as the direct path below the
    // gitlink does, and its fragment is not checked (#940).
    [Fact]
    public async Task ALinkThroughASymlinkToASubmoduleResolvesAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            ["AGENTS.md=# Agents\n[a](docs/lib/README.md) [b](docs/lib) [c](docs/lib/README.md#frag)\n"],
            ["docs/lib=../vendor/lib"],
            gitlinks: ["vendor/lib"]);

        outcome.AssertRuleMessages(Rule, []);
    }

    // A chain of two links to the submodule resolves too: the walk of the chain follows the second hop
    // as the first (#940).
    [Fact]
    public async Task AChainOfTwoLinksToASubmoduleResolvesAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            ["AGENTS.md=# Agents\n[a](docs/l1/README.md) [b](docs/l1) [c](docs/l2#frag)\n"],
            ["docs/l1=l2", "docs/l2=../vendor/lib"],
            gitlinks: ["vendor/lib"]);

        outcome.AssertRuleMessages(Rule, []);
    }

    // A symlink that misses the gitlink is still a link to no tracked file: the fix resolves only what
    // reaches a submodule (#940).
    [Fact]
    public async Task ALinkThroughASymlinkThatMissesTheSubmoduleIsStillDeadAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            ["AGENTS.md=# Agents\n[a](docs/lib/other/x.md)\n"],
            ["docs/lib=../vendor/other"],
            gitlinks: ["vendor/lib"]);

        outcome.AssertRuleMessages(Rule, [At("AGENTS.md", 2, Dead("docs/lib/other/x.md"))]);
    }

    // A link to a symlink whose target is empty names no file: the chain of the links of the path
    // ends nowhere at the link, and the link is dead (#940).
    [Fact]
    public async Task ALinkToASymlinkWithAnEmptyTargetIsDeadAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            ["AGENTS.md=# Agents\n[a](docs/empty)\n"],
            ["docs/empty="]);

        outcome.AssertRuleMessages(Rule, [At("AGENTS.md", 2, Dead("docs/empty"))]);
    }

    // A dead link below a symlink whose target is empty is dead too: the chain of the links of the
    // path ends nowhere at the link of the directory (#940).
    [Fact]
    public async Task ADeadLinkBelowASymlinkWithAnEmptyTargetIsDeadAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            ["AGENTS.md=# Agents\n[a](docs/empty/gone.md)\n"],
            ["docs/empty="]);

        outcome.AssertRuleMessages(Rule, [At("AGENTS.md", 2, Dead("docs/empty/gone.md"))]);
    }

    // A dead link below a symlink whose target is longer than the bound of a target is dangling: the
    // target is no text the resolver reads, and the resolver names the bound.
    [Fact]
    public async Task ADeadLinkBelowASymlinkWithAnOversizedTargetIsDanglingAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            ["AGENTS.md=# Agents\n[a](big/inner.md)\n"],
            ["big=" + new string('x', 5000)]);

        outcome.AssertRuleMessages(Rule, [At("AGENTS.md", 2, "the link big/inner.md: the symlink target is longer than 4,096 bytes or is no blob, and counts as dangling")]);
    }

    // A dead link below a symlink whose target leaves the repository is dangling: the resolver names
    // the target that leaves, and the chain of the links ends nowhere.
    [Fact]
    public async Task ADeadLinkBelowASymlinkThatLeavesTheRepositoryIsDanglingAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            ["AGENTS.md=# Agents\n[a](docs/out/inner.md)\n"],
            ["docs/out=../../outside"]);

        outcome.AssertRuleMessages(Rule, [At("AGENTS.md", 2, "the link docs/out/inner.md: the symlink target '../../outside' leaves the repository")]);
    }

    // A chain of nine links is past the bound of the resolver: the resolver calls it a loop, and the
    // walk of the chain never answers it (#940).
    [Fact]
    public async Task AChainOfNineLinksIsALoopAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            ["AGENTS.md=# Agents\n[a](l1.md)\n"],
            ["l1.md=l2.md", "l2.md=l3.md", "l3.md=l4.md", "l4.md=l5.md", "l5.md=l6.md", "l6.md=l7.md", "l7.md=l8.md", "l8.md=l9.md", "l9.md=nowhere.md"]);

        outcome.AssertRuleMessages(Rule, [At("AGENTS.md", 2, "the link l1.md: the symlinks from 'l1.md' form a loop")]);
    }

    // The findings come in the order of the report: by path, then by line and column.
    [Fact]
    public async Task TheFindingsComeInTheOrderOfTheReportAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            ["AGENTS.md=# Agents\n[a](b-gone.md) [b](a-gone.md)\n", "docs/decisions/0001-z.md=# Z\n[d](gone.md)\n", ".claude/rules/r.md=# R\n[d](gone.md)\n"]);

        outcome.AssertRuleMessages(
            Rule,
            [At(".claude/rules/r.md", 2, Dead("gone.md")), At("AGENTS.md", 2, Dead("b-gone.md")), At("AGENTS.md", 2, Dead("a-gone.md")), At("docs/decisions/0001-z.md", 2, Dead("gone.md"))]);
    }

    // The exit code is one, the SARIF holds the rule and the column of the link, and the Markdown report lists the rule.
    [Fact]
    public async Task AFindingExitsOneAndHasTheRuleAndTheColumnInTheSarifAsync()
    {
        using CheckedRepository checkedFile = await RepositoryChecks.CheckAsync(["AGENTS.md=# Agents\nsome text [d](gone.md) and ![i](gone.png)\n[r][ref]\n\n[ref]: gone.md\n"]);

        checkedFile.Run.AssertExit(1);
        JsonElement[] results = [.. DocsRun.Results(checkedFile.Sarif).EnumerateArray().Where(result => result.GetProperty("ruleId").GetString() == Rule)];
        Assert.Equal(3, results.Length);
        Assert.All(results, result => Assert.Equal("error", result.GetProperty("level").GetString()));
        Assert.Equal(
            ["2:11", "2:28", "3:1"],
            results.Select(result => Position(result)),
            StringComparer.Ordinal);
        Assert.Contains("## `SYD0006`", checkedFile.Run.Output, StringComparison.Ordinal);
        Assert.Contains("- `AGENTS.md`:2: the link gone.md does not resolve", checkedFile.Run.Output, StringComparison.Ordinal);
    }

    // A repository with no dead link has no SYD0006 and exits zero.
    [Fact]
    public async Task ARepositoryWithoutDeadLinksIsCleanAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(["AGENTS.md=# Agents\n[a](docs/a.md#a) [b](https://example.org)\n", "docs/a.md=# A\n"]);

        outcome.AssertMessages([]);
    }

    // "line:column" of a result.
    private static string Position(JsonElement result)
    {
        JsonElement region = result.GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("region");
        return region.GetProperty("startLine").GetInt32().ToString(CultureInfo.InvariantCulture)
            + ":" + region.GetProperty("startColumn").GetInt32().ToString(CultureInfo.InvariantCulture);
    }
}
