// Port of release-please 17.11.2 (Apache License 2.0, Copyright 2021 Google
// LLC), src/util/commit.ts, the function `toConventionalChangelogFormat`.
// The full licence text is in THIRD-PARTY-NOTICES.md.

namespace Sy11a.Git.ReleasePlease;

// The conversion of the parse tree of a commit message into the format of
// conventional-changelog, the way release-please does it. Every helper is the
// port of one block of the JavaScript function, in the order of the
// JavaScript.
internal static class ReleasePleaseConversion
{
    // The test of no type: the walk visits every node, as the JavaScript
    // does when the test is null.
    private const IReadOnlyCollection<string>? EveryNode = null;

    // `toConventionalChangelogFormat`: the commits of a message: the commits
    // of the footers that look like commits, and the commit of the message
    // itself, last.
    public static List<ChangelogCommit> ToConventionalChangelogFormat(AstNode ast)
    {
        List<ChangelogCommit> commits = [];
        ChangelogCommit headerCommit = new();

        // Separate the body and summary nodes, this simplifies the subsequent
        // tree walking logic:
        (AstNode? body, AstNode? summary) = SeparateBodyAndSummary(ast);

        // <type>, "(", <scope>, ")", ["!"], ":", <whitespace>*, <text>
        WalkSummary(summary, headerCommit);

        // [<any body-text except pre-footer>]
        CollectBodyText(body, headerCommit);

        // Extract BREAKING CHANGE notes, regardless of whether they fall in
        // summary, body, or footer:
        ChangelogNote breaking = new("BREAKING CHANGE", string.Empty);
        CollectBreakingNotes(ast, headerCommit, breaking);

        // Add additional breaking change detection from commit body
        //
        // The JavaScript reads `String(body)` and matches
        // `/BREAKING-CHANGE:\s*(.*)/` against it. The string of an object is
        // "[object Object]", so the match never holds: the block is dead and
        // the port does not carry it.

        if (breaking.Text.Length > 0)
        {
            headerCommit.Notes.Add(breaking);
        }

        // Populates references array from footers:
        CollectReferences(ast, headerCommit);

        // Split footers that resemble commits into additional commits:
        CollectFooterCommits(ast, headerCommit, commits);

        commits.Add(headerCommit);
        return commits;
    }

    // Separate the body and summary nodes, this simplifies the subsequent
    // tree walking logic:
    private static (AstNode? Body, AstNode? Summary) SeparateBodyAndSummary(AstNode ast)
    {
        AstNode? body = null;
        AstNode? summary = null;
        AstVisit.Visit(ast, ["body", "summary"], node =>
        {
            switch (node.Type)
            {
                case "body":
                    {
                        body = node;
                        break;
                    }

                case "summary":
                    {
                        summary = node;
                        break;
                    }
            }
        });

        return (Body: body, Summary: summary);
    }

    // <type>, "(", <scope>, ")", ["!"], ":", <whitespace>*, <text>
    private static void WalkSummary(AstNode? summary, ChangelogCommit headerCommit)
    {
        AstVisit.Visit(summary, EveryNode, node =>
        {
            switch (node.Type)
            {
                case "type":
                    {
                        headerCommit.Type = Value(node);
                        headerCommit.Header += Value(node);
                        break;
                    }

                case "scope":
                    {
                        headerCommit.Scope = Value(node);
                        headerCommit.Header += $"({Value(node)})";
                        break;
                    }

                case "breaking-change":
                    {
                        headerCommit.Header += "!";
                        break;
                    }

                case "text":
                    {
                        headerCommit.Subject = Value(node);
                        headerCommit.Header += $": {Value(node)}";
                        break;
                    }
            }
        });
    }

    // [<any body-text except pre-footer>]
    private static void CollectBodyText(AstNode? body, ChangelogCommit headerCommit)
    {
        if (body is null)
        {
            return;
        }

        AstVisit.Visit(body, ["text", "newline"], node => headerCommit.Body += Value(node));
    }

    // Extract BREAKING CHANGE notes, regardless of whether they fall in
    // summary, body, or footer:
    private static void CollectBreakingNotes(AstNode ast, ChangelogCommit headerCommit, ChangelogNote breaking)
    {
        AstVisit.VisitParents(ast, ["breaking-change"], (node, ancestors) =>
        {
            AstNode? parent = Pop(ancestors);
            if (parent is null)
            {
                return;
            }

            switch (parent.Type)
            {
                case "summary":
                    {
                        breaking.Text = headerCommit.Subject;
                        break;
                    }

                case "body":
                    {
                        breaking.Text = string.Empty;
                        // We treat text from the BREAKING CHANGE marker forward as
                        // the breaking change notes:
                        CollectBreakingTextOfBody(parent, breaking);
                        break;
                    }

                case "token":
                    {
                        // If the '!' breaking change marker is used, the breaking change
                        // will be identified when the footer is parsed as a commit:
                        if (!Value(node).Contains("BREAKING", StringComparison.Ordinal))
                        {
                            return;
                        }

                        AstNode? footer = Pop(ancestors);
                        AstVisit.Visit(footer, ["text", "newline"], text => breaking.Text = Value(text));
                        break;
                    }
            }
        });
    }

    // The text of the body from the BREAKING CHANGE marker forward.
    private static void CollectBreakingTextOfBody(AstNode body, ChangelogNote breaking)
    {
        bool hitBreakingMarker = false;
        AstVisit.Visit(body, ["breaking-change", "text", "newline"], node =>
        {
            if (node.Type is "breaking-change")
            {
                hitBreakingMarker = true;
                return;
            }

            if (!hitBreakingMarker)
            {
                return;
            }

            breaking.Text += Value(node);
        });
    }

    // Populates references array from footers:
    private static void CollectReferences(AstNode ast, ChangelogCommit headerCommit)
        => AstVisit.Visit(ast, ["footer"], node => AddReference(node, headerCommit));

    // The reference of one footer.
    private static void AddReference(AstNode footer, ChangelogCommit headerCommit)
    {
        ChangelogReference reference = new();
        bool hasRefSeparator = false;
        AstVisit.Visit(footer, ["type", "separator", "text"], node =>
        {
            switch (node.Type)
            {
                case "type":
                    {
                        // refs, closes, etc:
                        reference.Action = Value(node);
                        break;
                    }

                case "separator":
                    {
                        // Footer of the form "Refs #99":
                        if (Value(node).Contains('#', StringComparison.Ordinal))
                        {
                            hasRefSeparator = true;
                        }

                        break;
                    }

                case "text":
                    {
                        // Footer of the form "Refs: #99"
                        string text = Value(node);
                        if (JsText.CharAt(text, 0) is "#")
                        {
                            hasRefSeparator = true;
                            reference.Issue = JsText.Substring(text, 1, text.Length);
                        }
                        else
                        {
                            reference.Issue = text;
                        }

                        break;
                    }
            }
        });

        if (!hasRefSeparator || !IsNumber(reference.Issue))
        {
            return;
        }

        headerCommit.References.Add(reference);
    }

    // Split footers that resemble commits into additional commits, e.g.,
    // chore: multiple commits
    // chore(recaptchaenterprise): migrate recaptchaenterprise to the Java microgenerator
    //   Committer: @miraleung
    //   PiperOrigin-RevId: 345559154
    // ...
    private static void CollectFooterCommits(AstNode ast, ChangelogCommit headerCommit, List<ChangelogCommit> commits)
    {
        AstVisit.VisitParents(ast, ["type"], (node, ancestors) =>
        {
            AstNode? parent = Pop(ancestors);
            if (parent is null)
            {
                return;
            }

            if (parent.Type is not "token")
            {
                return;
            }

            AstNode? footer = Pop(ancestors);
            string footerText = FooterText(footer);
            // The JavaScript reads `node.value.toLowerCase() === 'release-as'`.
            // The lower-cased text is compared with an ordinal comparison:
            // `OrdinalIgnoreCase` would map the U+017F of `releaſe-as` to an
            // `S`, which the JavaScript does not do.
            bool semanticFooter = string.Equals(JsText.ToLowerCase(Value(node)), "release-as", StringComparison.Ordinal);

            // Any footers that carry semantic meaning, e.g., Release-As, should
            // be added to the footer field, for the benefits of post-processing:
            if (semanticFooter)
            {
                string releaseAs = string.Empty;
                AstVisit.Visit(footer, ["text"], text => releaseAs = Value(text));

                // record Release-As footer as a note
                headerCommit.Notes.Add(new ChangelogNote("RELEASE AS", releaseAs));
                headerCommit.Footer = (headerCommit.Footer ?? string.Empty) + JsText.TrimStart("\n" + footerText.ToLowerInvariant());
            }

            try
            {
                commits.AddRange(ToConventionalChangelogFormat(CommitParser.Parse(footerText)));
            }
            catch (ConventionalCommitParseException)
            {
                // Footer does not appear to be an additional commit.
            }
        });
    }

    // The text of a footer that looks like a commit.
    private static string FooterText(AstNode? footer)
    {
        string footerText = string.Empty;
        AstVisit.Visit(footer, ["type", "scope", "breaking-change", "separator", "text", "newline"], node =>
        {
            switch (node.Type)
            {
                case "scope":
                    {
                        footerText += $"({Value(node)})";
                        break;
                    }

                case "separator":
                    {
                        // Footers of the form Fixes #99, should not be parsed.
                        if (Value(node).Contains('#', StringComparison.Ordinal))
                        {
                            return;
                        }

                        footerText += $"{Value(node)} ";
                        break;
                    }

                case "type":
                case "breaking-change":
                case "text":
                case "newline":
                    {
                        footerText += Value(node);
                        break;
                    }
            }
        });

        return footerText;
    }

    // `Array.prototype.pop`: the last element of the list of the ancestors,
    // and the list loses it. The JavaScript hands that list to the visitor,
    // so a pop shortens the list the later siblings see.
    private static AstNode? Pop(List<AstNode> ancestors)
    {
        if (ancestors.Count is 0)
        {
            return null;
        }

        AstNode last = ancestors[^1];
        ancestors.RemoveAt(ancestors.Count - 1);
        return last;
    }

    // `node.value`: the text of a node. A node without a value reads as
    // "undefined" in JavaScript.
    private static string Value(AstNode node)
        => node.Value ?? "undefined";

    // `NUMBER_REGEX = /^[0-9]+$/`: the text is one or more ASCII digits. The
    // `$` of the JavaScript matches the end of the text only, and `[0-9]` is
    // the ASCII range only.
    private static bool IsNumber(string text)
    {
        if (text.Length is 0)
        {
            return false;
        }

        foreach (char character in text)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }
}
